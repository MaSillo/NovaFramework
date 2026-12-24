using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Diagnostics;
using Nova.Core.Logging;

namespace Nova.Framework.Network
{
    /// <summary>
    /// 请求应答路由实现。
    /// 职责：帧切分、按 messageId 分发、按 seq 关联应答、超时控制。
    /// 不含任何业务语义。
    /// </summary>
    public sealed class MessageRouter : IMessageRouter, IDisposable
    {
        private sealed class PendingRequest
        {
            public readonly UniTaskCompletionSource<byte[]> Completion;
            public readonly uint? ExpectedMessageId;
            public PendingRequest(UniTaskCompletionSource<byte[]> completion, uint? expectedMessageId)
            {
                Completion = completion;
                ExpectedMessageId = expectedMessageId;
            }
        }
        private readonly ITransport _transport;
        private readonly IMessageCodec _codec;
        private readonly IReplayQueue _replay;
        private readonly Dictionary<uint, List<Action<byte[]>>> _handlers =
            new Dictionary<uint, List<Action<byte[]>>>();
        private readonly Dictionary<int, PendingRequest> _pending =
            new Dictionary<int, PendingRequest>();
        private readonly List<byte> _buffer = new List<byte>(8192);
        private readonly object _bufferGate = new object();
        private readonly SemaphoreSlim _flushGate = new SemaphoreSlim(1, 1);
        private readonly PrioritySendGate _sendGate = new PrioritySendGate();
        private volatile bool _disposed;
        private int _seq;
        private bool _started;

        public MessageRouter(ITransport transport, IMessageCodec codec, IReplayQueue replay = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _codec = codec ?? throw new ArgumentNullException(nameof(codec));

            // replay 可选：不带它也能正常收发，只是断线补偿不可用。
            // 这样测试可以只关心收发链路，不必构造队列。
            _replay = replay;

            _transport.Received += OnReceived;
            if (_transport is ITransportSession session) session.SessionStarted += ResetConnection;
        }

        public int PendingCount
        {
            get { lock (_pending) return _pending.Count; }
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            NovaLog.Info(LogChannel.Net, "net.router.started");
        }

        // ── 发送 ────────────────────────────────────────────────

        public async UniTask SendAsync<TMessage>(uint messageId, TMessage message, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            ct.ThrowIfCancellationRequested();
            var body = _codec.Serialize(message);
            var frame = _codec.EncodeFrame(messageId, 0, body);
            await _sendGate.EnterAsync(MessagePriority.Normal, ct);
            try
            {
                ThrowIfDisposed();
                ct.ThrowIfCancellationRequested();
                await _transport.SendAsync(frame, ct);
            }
            finally { _sendGate.Exit(); }
        }

        public async UniTask<TResponse> RequestAsync<TRequest, TResponse>(
            uint messageId,
            TRequest request,
            float timeoutSeconds = 5f,
            MessagePriority priority = MessagePriority.Normal,
            CancellationToken ct = default,
            bool idempotent = false,
            uint? expectedResponseMessageId = null)
        {
            ThrowIfDisposed();
            ct.ThrowIfCancellationRequested();
            if (!(timeoutSeconds > 0) || timeoutSeconds > int.MaxValue / 1000f)
                throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));

            var seq = Interlocked.Increment(ref _seq);
            if (seq == 0) seq = Interlocked.Increment(ref _seq);
            var frame = _codec.EncodeFrame(messageId, seq, _codec.Serialize(request));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            var tcs = new UniTaskCompletionSource<byte[]>();

            try
            {
                await _sendGate.EnterAsync(priority, timeout.Token);
                try
                {
                    // Register only at the first write. A request canceled while queued must never replay.
                    lock (_pending)
                    {
                        ThrowIfDisposed();
                        timeout.Token.ThrowIfCancellationRequested();
                        _pending.Add(seq, new PendingRequest(tcs, expectedResponseMessageId));
                        if (_replay is IResponseAwareReplayQueue aware)
                            aware.Track(messageId, seq, frame, idempotent, expectedResponseMessageId);
                        else
                            _replay?.Track(messageId, seq, frame, idempotent);
                    }
                    await _transport.SendAsync(frame, timeout.Token);
                }
                finally { _sendGate.Exit(); }
                var response = await tcs.Task.AttachExternalCancellation(timeout.Token);
                return _codec.Deserialize<TResponse>(response);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new TimeoutException($"request timeout: messageId={messageId} seq={seq} after {timeoutSeconds}s");
            }
            finally
            {
                lock (_pending) _pending.Remove(seq);
                // 调用方取消时终止补偿。仅超时或传输失败仍允许幂等补发。
                if (ct.IsCancellationRequested) _replay?.Remove(seq);
            }
        }

        /// <summary>按原顺序重发。写入成功并不确认请求，只有回填同一 seq 的应答才确认。</summary>
        public async UniTask<int> FlushReplayAsync(CancellationToken ct = default)
        {
            ThrowIfDisposed();
            if (_replay == null) return 0;
            await _flushGate.WaitAsync(ct);
            try
            {
                var resent = 0;
                foreach (var entry in _replay.TakeReplayable())
                {
                    await _sendGate.EnterAsync(MessagePriority.Normal, ct);
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        ThrowIfDisposed();
                        // A late ACK may have arrived while this retry was queued.
                        if (_replay is ReplayQueue queue)
                        {
                            if (!queue.TryBeginRetry(entry)) continue;
                        }
                        else
                        {
                            var live = false;
                            foreach (var candidate in _replay.TakeReplayable())
                                if (candidate.Seq == entry.Seq) { live = true; break; }
                            if (!live) continue;
                            entry.Retries++;
                        }

                        await _transport.SendAsync(entry.Frame, ct);
                        resent++;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        NovaLog.Warn(LogChannel.Net, "replay.send_failed",
                            new[] { new LogField("seq", entry.Seq), new LogField("error", ex.GetType().Name) });
                        // 连接故障时不让后续请求越过失败的帧。
                        break;
                    }
                    finally { _sendGate.Exit(); }
                }
                return resent;
            }
            finally { _flushGate.Release(); }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MessageRouter));
        }

        private void ResetConnection()
        {
            lock (_bufferGate) _buffer.Clear();
            _sendGate.CancelQueued();
        }

        /// <summary>仅显式结束会话时调用。断网重连保留等待中的请求与幂等记录。</summary>
        internal void EndSession()
        {
            ResetConnection();
            List<PendingRequest> waiting;
            lock (_pending)
            {
                waiting = new List<PendingRequest>(_pending.Values);
                _pending.Clear();
                _replay?.Clear();
            }
            foreach (var pending in waiting) pending.Completion.TrySetCanceled();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _transport.Received -= OnReceived;
            if (_transport is ITransportSession session) session.SessionStarted -= ResetConnection;
            lock (_handlers) _handlers.Clear();
            EndSession();
        }

        // ── 接收与分发 ──────────────────────────────────────────

        private void OnReceived(ReadOnlyMemory<byte> chunk)
        {
            lock (_bufferGate)
            {
                if (_disposed) return;
                _buffer.AddRange(chunk.ToArray());

            while (_buffer.Count >= 4)
            {
                var lengthBytes = new byte[4];
                _buffer.CopyTo(0, lengthBytes, 0, 4);
                var total = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);

                if (total < JsonMessageCodec.HeaderSize || total > JsonMessageCodec.MaxFrameSize)
                {
                    NovaLog.Error(LogChannel.Net, "net.frame.invalid_length",
                        new[] { new LogField("length", total), new LogField("buffered", _buffer.Count) });
                    _buffer.Clear();
                    return;
                }

                if (_buffer.Count < total) return;

                var frame = new byte[total];
                _buffer.CopyTo(0, frame, 0, total);
                _buffer.RemoveRange(0, total);

                if (!_codec.TryDecodeFrame(frame, out var messageId, out var seq, out var body))
                {
                    NovaLog.Warn(LogChannel.Net, "net.frame.decode_failed",
                        new[] { new LogField("messageId", messageId) });
                    continue;
                }

                DispatchFrame(messageId, seq, body);
                }
            }
        }

        private void DispatchFrame(uint messageId, int seq, byte[] body)
        {
            if (seq != 0)
            {
                PendingRequest pending;
                lock (_pending)
                {
                    _pending.TryGetValue(seq, out pending);
                    if (pending != null && pending.ExpectedMessageId.HasValue &&
                        pending.ExpectedMessageId.Value != messageId)
                    {
                        NovaLog.Warn(LogChannel.Net, "net.response.unexpected_id",
                            new[] { new LogField("seq", seq),
                                new LogField("expected", pending.ExpectedMessageId.Value),
                                new LogField("received", messageId) });
                        return;
                    }
                    if (pending != null) _pending.Remove(seq);
                }

                // 非零 seq 即应答。即使原调用已超时，迟到的应答仍能阻止下一次补发。
                if (_replay is IResponseAwareReplayQueue aware)
                    aware.TryAcknowledge(seq, messageId);
                else
                    _replay?.Acknowledge(seq);
                pending?.Completion.TrySetResult(body);
                return;
            }

            List<Action<byte[]>> handlers;
            lock (_handlers)
            {
                if (!_handlers.TryGetValue(messageId, out handlers)) return;
                handlers = new List<Action<byte[]>>(handlers);
            }

            foreach (var handler in handlers)
            {
                var captured = handler;
                SafeCall.Run(() => captured(body), $"net.dispatch:{messageId}", LogChannel.Net);
            }
        }

        public IDisposable Register<TMessage>(uint messageId, Action<TMessage> handler)
        {
            ThrowIfDisposed();
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            Action<byte[]> wrapper = body =>
            {
                var message = _codec.Deserialize<TMessage>(body);
                handler(message);
            };

            lock (_handlers)
            {
                if (!_handlers.TryGetValue(messageId, out var list))
                {
                    list = new List<Action<byte[]>>();
                    _handlers[messageId] = list;
                }
                list.Add(wrapper);
            }

            return new HandlerToken(this, messageId, wrapper);
        }

        private sealed class HandlerToken : IDisposable
        {
            private readonly MessageRouter _router;
            private readonly uint _messageId;
            private readonly Action<byte[]> _handler;

            public HandlerToken(MessageRouter router, uint messageId, Action<byte[]> handler)
            {
                _router = router;
                _messageId = messageId;
                _handler = handler;
            }

            public void Dispose()
            {
                lock (_router._handlers)
                {
                    if (_router._handlers.TryGetValue(_messageId, out var list))
                        list.Remove(_handler);
                }
            }
        }
    }
}
