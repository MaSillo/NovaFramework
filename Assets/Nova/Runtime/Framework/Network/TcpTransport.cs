using System;
using System.Net.Sockets;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;

namespace Nova.Framework.Network
{
    /// <summary>
    /// TCP 传输。面向 PC / Android / iOS。
    /// WebGL 与微信小程序不支持 System.Net.Sockets，需要 WebSocketTransport。
    /// </summary>
    public sealed class TcpTransport : ITransport, ITransportSession
    {
        private TcpClient _client;
        private NetworkStream _stream;
        private readonly SemaphoreSlim _writes = new SemaphoreSlim(1, 1);

        public bool IsConnected => _stream != null && _client?.Connected == true;

        public event Action<ReadOnlyMemory<byte>> Received;
        public event Action SessionStarted;

        public async UniTask ConnectAsync(string endpoint, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var idx = endpoint?.LastIndexOf(':') ?? -1;
            if (idx <= 0 || !int.TryParse(endpoint.Substring(idx + 1), out var port) ||
                port <= 0 || port > 65535)
                throw new ArgumentException("endpoint must be host:port", nameof(endpoint));

            Close();
            var client = new TcpClient { NoDelay = true };
            _client = client;
            try
            {
                await client.ConnectAsync(endpoint.Substring(0, idx), port).AsUniTask()
                    .AttachExternalCancellation(ct);
                ct.ThrowIfCancellationRequested();
                if (client != _client) throw new OperationCanceledException("connection replaced");
                var stream = _stream = client.GetStream();
                SessionStarted?.Invoke();
                ReceiveLoop(client, stream).Forget();
            }
            catch
            {
                if (client == _client) Close();
                throw;
            }
        }

        public async UniTask SendAsync(ReadOnlyMemory<byte> payload, CancellationToken ct)
        {
            var stream = _stream ?? throw new InvalidOperationException("transport is not connected");
            // 不允许并发写帧，等待中的旧帧也不应被写入刚重连的新流。
            await _writes.WaitAsync(ct);
            var writeStarted = false;
            try
            {
                ct.ThrowIfCancellationRequested();
                if (_stream != stream) throw new InvalidOperationException("connection replaced");
                var bytes = payload.ToArray();
                writeStarted = true;
                await stream.WriteAsync(bytes, 0, bytes.Length, ct).AsUniTask();
            }
            catch
            {
                // A cancelled in-progress TCP write may already have emitted a partial frame.
                // Close that exact stream to prevent the next message from corrupting framing.
                if (writeStarted && stream == _stream) Close();
                throw;
            }
            finally { _writes.Release(); }
        }

        private async UniTaskVoid ReceiveLoop(TcpClient owner, NetworkStream stream)
        {
            var buffer = new byte[8192];
            try
            {
                while (owner == _client)
                {
                    var read = await stream.ReadAsync(buffer, 0, buffer.Length).AsUniTask();
                    if (owner != _client || read <= 0) break;
                    var chunk = new byte[read];
                    Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                    Received?.Invoke(chunk);
                }
            }
            catch (Exception ex)
            {
                // Close 释放流会唤醒正在等待的 ReadAsync。
                if (owner == _client)
                    NovaLog.Warn(LogChannel.Net, "net.tcp.receive_failed",
                        new[] { new LogField("error", ex.GetType().Name) });
            }
            finally
            {
                if (owner == _client) Close();
            }
        }

        public void Close()
        {
            var client = _client;
            _client = null;
            _stream = null;
            client?.Close();
        }

        public void Dispose() => Close();
    }

    /// <summary>
    /// 回环传输：把发出的字节原样回送，用于协议与路由的本地测试。
    /// </summary>
    /// <remarks>
    /// 两种用法：
    ///   1. <see cref="AutoEcho"/> = true（默认）：发出即回送，用来测「最简链路能通」。
    ///      此时 Received 会同时收到自己发出的帧，所以只能用于不需要区分方向的场景。
    ///
    ///   2. <see cref="AutoEcho"/> = false：不自动回送，改为外部订阅 <see cref="Sent"/>
    ///      观察出站帧，再用 <see cref="Inject"/> 注入下行数据。
    ///      这样能完整模拟「客户端发 → 服务端解析 → 服务端答 → 客户端收」的双向链路，
    ///      是协议自测真正需要的形态。
    ///
    /// 加第二模式的原因：修复网络层时发现原实现只有一个方向，
    /// 无法验证「请求发出后收到应答」这条主链路——而那正是网络层存在的意义。
    /// </remarks>
    public sealed class LoopbackTransport : ITransport, ITransportSession
    {
        public event Action SessionStarted;
        public bool IsConnected { get; private set; }

        public event Action<ReadOnlyMemory<byte>> Received;

        /// <summary>出站帧通知。无论是否自动回送都会触发，供测试侧观察真实发包。</summary>
        public event Action<ReadOnlyMemory<byte>> Sent;

        /// <summary>是否把发出的字节自动回送给本端。模拟服务端时应设为 false。</summary>
        public bool AutoEcho { get; set; } = true;
        internal bool Disabled { get; set; }

        public UniTask ConnectAsync(string endpoint, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Disabled) throw new InvalidOperationException("network mode is disabled");
            IsConnected = true;
            SessionStarted?.Invoke();
            return UniTask.CompletedTask;
        }

        public UniTask SendAsync(ReadOnlyMemory<byte> payload, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Disabled) throw new InvalidOperationException("transport is not connected");
            var copy = payload.ToArray();

            Sent?.Invoke(copy);

            // 自动回送仅供最简链路测试；模拟服务端时由外部注入应答。
            if (AutoEcho) Received?.Invoke(copy);

            return UniTask.CompletedTask;
        }

        /// <summary>从外部注入一段下行数据，模拟服务端下发。</summary>
        public void Inject(ReadOnlyMemory<byte> data) => Received?.Invoke(data);

        public void Close() => IsConnected = false;

        public void Dispose() => Close();
    }
}
