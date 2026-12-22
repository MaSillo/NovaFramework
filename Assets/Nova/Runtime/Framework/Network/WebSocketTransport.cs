using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;

#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#else
using System.Net.WebSockets;
#endif

namespace Nova.Framework.Network
{
    /// <summary>
    /// WebGL / 微信小游戏通过 jslib 接收，编辑器和桌面使用 ClientWebSocket。
    /// 接收的是字节流，WebSocket 分片与 Nova 帧边界无关。
    /// </summary>
    public sealed class WebSocketTransport : ITransport, ITransportSession
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern int NovaWSConnect(string url);
        [DllImport("__Internal")] private static extern int NovaWSSend(int handle, byte[] data, int length);
        [DllImport("__Internal")] private static extern int NovaWSState(int handle);
        [DllImport("__Internal")] private static extern int NovaWSPoll(int handle, [Out] byte[] buffer, int maxLength);
        [DllImport("__Internal")] private static extern void NovaWSClose(int handle);
#endif

        // 每次连接独占接收循环、发送队列和底层句柄。旧任务只能释放自己所属的连接。
        private sealed class Session : IDisposable
        {
            private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
            public readonly CancellationToken Token;
            public bool Ready;

#if UNITY_WEBGL && !UNITY_EDITOR
            public readonly int Handle;
#else
            public readonly ClientWebSocket Socket = new ClientWebSocket();
            public readonly SemaphoreSlim SendGate = new SemaphoreSlim(1, 1);
#endif

            public Session(string endpoint)
            {
                Token = _lifetime.Token;
#if UNITY_WEBGL && !UNITY_EDITOR
                Handle = NovaWSConnect(endpoint);
#endif
            }

            public void Dispose()
            {
                try { _lifetime.Cancel(); }
                finally
                {
                    _lifetime.Dispose();
#if UNITY_WEBGL && !UNITY_EDITOR
                    NovaWSClose(Handle);
#else
                    // 在途写入仍需在 finally 中 Release，不能在这里并发 Dispose SendGate。
                    Socket.Dispose();
#endif
                }
            }
        }

        private readonly object _gate = new object();
        private Session _current;

        public bool IsConnected { get { lock (_gate) return _current?.Ready == true; } }

        public event Action SessionStarted;
        public event Action<ReadOnlyMemory<byte>> Received;

        public async UniTask ConnectAsync(string endpoint, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(endpoint))
                throw new ArgumentException("endpoint is empty", nameof(endpoint));
            ct.ThrowIfCancellationRequested();

            var session = new Session(endpoint);
            Session previous;
            lock (_gate)
            {
                previous = _current;
                _current = session;
            }

            try
            {
                previous?.Dispose();
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct, session.Token);
#if UNITY_WEBGL && !UNITY_EDITOR
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (true)
                {
                    handshake.Token.ThrowIfCancellationRequested();
                    var state = NovaWSState(session.Handle);
                    if (state == 1) break;
                    if (state < 0) throw new InvalidOperationException("websocket connection failed");
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("websocket connect timeout");
                    await UniTask.Yield();
                }
#else
                await session.Socket.ConnectAsync(new Uri(endpoint), handshake.Token);
#endif
                lock (_gate)
                {
                    handshake.Token.ThrowIfCancellationRequested();
                    if (_current != session) throw new OperationCanceledException(session.Token);
                    session.Ready = true;
                    SessionStarted?.Invoke();
                    if (_current != session) throw new OperationCanceledException(session.Token);
                }

                ReceiveLoop(session).Forget();
                NovaLog.Info(LogChannel.Net, "net.ws.connected",
                    new[] { new LogField("endpoint", endpoint) });
            }
            catch
            {
                EndSession(session);
                throw;
            }
        }

        public async UniTask SendAsync(ReadOnlyMemory<byte> payload, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Session session;
            lock (_gate)
            {
                session = _current;
                if (session?.Ready != true) throw new InvalidOperationException("websocket is not connected");
            }

            var bytes = payload.ToArray();
#if UNITY_WEBGL && !UNITY_EDITOR
            // JS 桥在同一调用中复制并排队整条消息。异步失败由连接状态通知接收循环。
            if (NovaWSSend(session.Handle, bytes, bytes.Length) != 1)
            {
                EndSession(session);
                throw new InvalidOperationException("websocket send failed");
            }
            await UniTask.CompletedTask;
#else
            using var write = CancellationTokenSource.CreateLinkedTokenSource(ct, session.Token);
            await session.SendGate.WaitAsync(write.Token);
            var sendStarted = false;
            try
            {
                write.Token.ThrowIfCancellationRequested();
                sendStarted = true;
                await session.Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Binary,
                    true, write.Token);
            }
            catch
            {
                // Cancellation after a WebSocket send starts may abort the message.
                // End only this session so the next send cannot continue a partial frame.
                if (sendStarted && !session.Token.IsCancellationRequested)
                    EndSession(session);
                throw;
            }
            finally
            {
                session.SendGate.Release();
            }
#endif
        }

        private async UniTaskVoid ReceiveLoop(Session session)
        {
            var buffer = new byte[8192];
            try
            {
                while (!session.Token.IsCancellationRequested)
                {
#if UNITY_WEBGL && !UNITY_EDITOR
                    var read = NovaWSPoll(session.Handle, buffer, buffer.Length);
                    if (read <= 0)
                    {
                        if (NovaWSState(session.Handle) != 1) break;
                        await UniTask.Yield();
                        continue;
                    }
#else
                    var result = await session.Socket.ReceiveAsync(new ArraySegment<byte>(buffer), session.Token);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    var read = result.Count;
                    if (read <= 0) continue;
#endif
                    var chunk = new byte[read];
                    Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                    lock (_gate)
                    {
                        if (_current != session) break;
                        Received?.Invoke(chunk);
                    }
                }
            }
            catch (Exception ex) when (session.Token.IsCancellationRequested || ex is OperationCanceledException)
            {
                // 显式关闭或重连可同时中断底层读取。
            }
            catch (Exception ex)
            {
                NovaLog.SafeError(LogChannel.Net, "net.ws.receive_failed",
                    new[] { new LogField("error", ex.Message) });
            }
            finally
            {
                EndSession(session);
            }
        }

        private void EndSession(Session expected)
        {
            Session closing;
            lock (_gate)
            {
                if (expected != null && expected != _current) return;
                closing = _current;
                _current = null;
            }
            closing?.Dispose();
        }

        public void Close() => EndSession(null);

        public void Dispose() => Close();
    }
}
