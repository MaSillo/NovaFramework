using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;

namespace Nova.Framework.Network
{
    /// <summary>连接状态机的当前状态。</summary>
    public enum ConnectionState
    {
        /// <summary>未连接。</summary>
        Disconnected = 0,

        /// <summary>连接中。</summary>
        Connecting = 1,

        /// <summary>已连接，可收发。</summary>
        Connected = 2,

        /// <summary>断线，正在按退避策略重连。</summary>
        Reconnecting = 3,

        /// <summary>已关闭（主动断开，不再重连）。</summary>
        Closed = 4,
    }

    /// <summary>
    /// 连接监管器负责心跳、超时判定和重连。
    ///
    /// 解决的问题：Transport 只管收发字节，不知道"连接是否健康"。
    /// 弱网下连接可能假死（socket 没断但对端已不响应），
    /// 必须靠心跳探测 + 超时判定 + 指数退避重连。
    ///
    /// 设计要点：
    /// 1. 指数退避带上限，避免服务端雪崩时被重连风暴打死。
    /// 2. 心跳只在 Connected 状态发送，重连中不发。
    /// 3. 状态变化通过事件通知，UI 可据此显示"重连中"。
    /// </summary>
    public interface IConnectionSupervisor
    {
        ConnectionState State { get; }

        /// <summary>状态变化通知。</summary>
        event Action<ConnectionState, ConnectionState> StateChanged;

        /// <summary>启动并保持连接（断线自动重连）。</summary>
        UniTask StartAsync(string endpoint, CancellationToken ct = default);

        /// <summary>主动断开，不再重连。</summary>
        void Stop();

        /// <summary>立即重连一次（用于"点击重试"）。</summary>
        UniTask ReconnectNowAsync(CancellationToken ct = default);

        /// <summary>收到任意数据时调用，用于刷新心跳超时计时。</summary>
        void NotifyActivity();
    }

    public sealed class ConnectionSupervisor : IConnectionSupervisor, IDisposable
    {
        private readonly ITransport _transport;

        private ConnectionState _state = ConnectionState.Disconnected;
        private string _endpoint;
        private CancellationTokenSource _loopCts;

        private double _lastActivityAt;
        private double _nextHeartbeat;
        private double _retryAt;
        private int _generation;
        private bool _disposed;
        private int _attempt;

        /// <summary>心跳发送间隔（秒）。</summary>
        public float HeartbeatInterval { get; set; } = 10f;

        /// <summary>多久没收到数据判定为断线（秒）。</summary>
        public float IdleTimeout { get; set; } = 30f;

        /// <summary>退避起始秒数。</summary>
        public float BackoffBase { get; set; } = 1f;

        /// <summary>退避上限秒数。</summary>
        public float BackoffMax { get; set; } = 30f;

        /// <summary>心跳发送回调。由上层提供（需要协议 id）。</summary>
        public Func<UniTask> HeartbeatSender { get; set; }

        /// <summary>建连后、发布 Connected 前的会话准备。失败时关闭本次连接。</summary>
        public Func<CancellationToken, UniTask> PrepareSessionAsync { get; set; }
        public Func<CancellationToken, UniTask> SendHeartbeatAsync { get; set; }
        public float ConnectTimeout { get; set; } = 15f;

        /// <summary>是否允许自动重连。</summary>
        public bool AutoReconnect { get; set; } = true;

        public ConnectionState State => _state;

        public event Action<ConnectionState, ConnectionState> StateChanged;

        public ConnectionSupervisor(ITransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        // ── 生命周期 ─────────────────────────────────────────

        public async UniTask StartAsync(string endpoint, CancellationToken ct = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ConnectionSupervisor));
            if (string.IsNullOrWhiteSpace(endpoint)) throw new ArgumentException(nameof(endpoint));
            ct.ThrowIfCancellationRequested();
            if (_loopCts != null) Stop();
            _endpoint = endpoint;
            _attempt = 0;
            var lifetime = _loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = lifetime.Token;
            try
            {
                await ConnectOnceAsync(false, token);
                if (lifetime == _loopCts) MaintainAsync(lifetime, token).Forget();
            }
            catch
            {
                if (lifetime == _loopCts) Stop();
                throw;
            }
        }

        public void Stop()
        {
            ++_generation;
            var lifetime = _loopCts;
            _loopCts = null;
            lifetime?.Cancel();
            lifetime?.Dispose();
            _transport.Close();
            SetState(ConnectionState.Closed);
        }

        public async UniTask ReconnectNowAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (_loopCts == null || _state == ConnectionState.Closed)
                throw new InvalidOperationException("Call StartAsync before reconnecting.");
            if (_state == ConnectionState.Connecting || _state == ConnectionState.Reconnecting) return;
            _attempt = 0;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_loopCts.Token, ct);
            await ConnectOnceAsync(true, linked.Token);
        }

        public void NotifyActivity() => _lastActivityAt = Now();

        private async UniTask ConnectOnceAsync(bool reconnect, CancellationToken ct)
        {
            var generation = ++_generation;
            _transport.Close();
            SetState(reconnect ? ConnectionState.Reconnecting : ConnectionState.Connecting);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (ConnectTimeout > 0) attempt.CancelAfter(TimeSpan.FromSeconds(ConnectTimeout));
            try
            {
                attempt.Token.ThrowIfCancellationRequested();
                await _transport.ConnectAsync(_endpoint, attempt.Token);
                attempt.Token.ThrowIfCancellationRequested();
                if (PrepareSessionAsync != null)
                    await PrepareSessionAsync(attempt.Token).AttachExternalCancellation(attempt.Token);
                await UniTask.SwitchToMainThread();
                attempt.Token.ThrowIfCancellationRequested();
                if (generation != _generation) return;
                if (!_transport.IsConnected) throw new InvalidOperationException("connection lost during setup");
                _lastActivityAt = Now();
                _nextHeartbeat = _lastActivityAt + HeartbeatInterval;
                _attempt = 0;
                SetState(ConnectionState.Connected);
            }
            catch (Exception ex)
            {
                await UniTask.SwitchToMainThread();
                if (generation == _generation)
                {
                    if (!ct.IsCancellationRequested)
                        NovaLog.Warn(LogChannel.Net, "conn.connect_failed",
                            new[] { new LogField("error", ex.GetType().Name) });
                    Disconnect();
                }
                ct.ThrowIfCancellationRequested();
            }
        }

        private void Disconnect()
        {
            ++_generation;
            _transport.Close();
            _retryAt = Now() + Math.Max(0, Math.Min(BackoffMax,
                BackoffBase * Math.Pow(2, Math.Min(_attempt++, 10))));
            SetState(ConnectionState.Disconnected);
        }

        // 单调时钟控制退避，暂停游戏或手动重试时没有旧的 Delay 回调再发起连接。
        private async UniTaskVoid MaintainAsync(CancellationTokenSource owner, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await UniTask.Yield();
                    if (ct.IsCancellationRequested) break;
                    var now = Now();
                    if (_state == ConnectionState.Disconnected && AutoReconnect && now >= _retryAt)
                    {
                        await ConnectOnceAsync(true, ct);
                        continue;
                    }
                    if (_state != ConnectionState.Connected)
                    {
                        // Avoid waking once per frame while reconnect is disabled or backoff is pending.
                        await UniTask.Delay(TimeSpan.FromMilliseconds(100), cancellationToken: ct);
                        continue;
                    }
                    if (!_transport.IsConnected || (IdleTimeout > 0 && now - _lastActivityAt >= IdleTimeout))
                    {
                        Disconnect();
                        continue;
                    }
                    if (HeartbeatInterval <= 0 || now < _nextHeartbeat ||
                        (SendHeartbeatAsync == null && HeartbeatSender == null)) continue;

                    _nextHeartbeat = now + HeartbeatInterval;
                    var generation = _generation;
                    using var pulse = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    if (IdleTimeout > 0)
                        pulse.CancelAfter(TimeSpan.FromSeconds(Math.Max(0.001, IdleTimeout - (now - _lastActivityAt))));
                    try
                    {
                        var task = SendHeartbeatAsync != null ? SendHeartbeatAsync(pulse.Token) : HeartbeatSender();
                        await task.AttachExternalCancellation(pulse.Token);
                        await UniTask.SwitchToMainThread();
                    }
                    catch (Exception ex)
                    {
                        await UniTask.SwitchToMainThread();
                        if (generation != _generation || ct.IsCancellationRequested) continue;
                        NovaLog.Warn(LogChannel.Net, "conn.heartbeat_failed",
                            new[] { new LogField("error", ex.GetType().Name) });
                        Disconnect();
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            finally
            {
                if (_loopCts == owner) Stop();
            }
        }

        private void SetState(ConnectionState next)
        {
            if (_state == next) return;

            var previous = _state;
            _state = next;

            NovaLog.Info(LogChannel.Net, "conn.state",
                new[]
                {
                    new LogField("from", previous.ToString()),
                    new LogField("to", next.ToString()),
                });

            try { StateChanged?.Invoke(previous, next); }
            catch (Exception ex)
            {
                NovaLog.Error(LogChannel.Net, "conn.state_handler_failed",
                    new[] { new LogField("error", ex.Message) });
            }
        }

        /// <summary>
        /// 单调时钟（秒）。用 Stopwatch 而非 DateTime：
        /// 系统时间可能被用户或 NTP 调整，会导致超时判定瞬间失效。
        /// </summary>
        private static readonly System.Diagnostics.Stopwatch Clock =
            System.Diagnostics.Stopwatch.StartNew();

        private static double Now() => Clock.Elapsed.TotalSeconds;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }
    }
}
