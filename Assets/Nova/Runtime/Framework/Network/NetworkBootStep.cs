using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Core.Logging;

namespace Nova.Framework.Network
{
    /// <summary>网络接入模式。</summary>
    public enum NetworkMode
    {
        /// <summary>不建连，但整套组件仍会创建并注册，业务可 Resolve 到（默认）。</summary>
        Disabled = 0,

        /// <summary>回环传输：发出的字节原样回送，用于协议自测。</summary>
        Loopback = 1,

        /// <summary>TCP 长连接。</summary>
        Tcp = 2,

        /// <summary>WebSocket（WebGL / 小程序）。</summary>
        WebSocket = 3,
    }

    /// <summary>游戏协议适配。每次连接先完成登录/恢复，再补发幂等请求。</summary>
    public interface INetworkSessionProtocol
    {
        UniTask PrepareAsync(IMessageRouter router, CancellationToken ct);
        UniTask HeartbeatAsync(IMessageRouter router, CancellationToken ct);
    }

    /// <summary>装配网络服务。未配置协议时不给正式服务器发送任何假定的业务帧。</summary>
    public sealed class NetworkBootStep : IBootStep
    {
        private readonly NetworkMode _mode;
        private readonly string _endpoint;
        private readonly bool _connectOnBoot;

        private readonly INetworkSessionProtocol _protocol;

        public NetworkBootStep(NetworkMode mode, string endpoint, bool connectOnBoot,
            INetworkSessionProtocol protocol = null)
        {
            _mode = mode;
            _endpoint = endpoint;
            _connectOnBoot = connectOnBoot;
            _protocol = protocol;
        }

        public string Name => "net.init";
        public BootStage Stage => BootStage.Network;

        /// <summary>网络不可用不应让单机界面起不来。</summary>
        public BootPolicy Policy => BootPolicy.Continue;

        public async UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            var transport = CreateTransport(_mode);
            var codec = MessageCodecCapabilities.CreateDefault();
            var replay = new ReplayQueue();
            var router = new MessageRouter(transport, codec, replay);
            var supervisor = new ConnectionSupervisor(transport);

            ctx.Services.Register<ITransport>(transport);
            ctx.Services.Register<IMessageCodec>(codec);
            ctx.Services.Register<IReplayQueue>(replay);
            ctx.Services.Register<IMessageRouter>(router);
            ctx.Services.Register<IConnectionSupervisor>(supervisor);

            var protocol = _protocol;
            if (protocol == null) ctx.Services.TryResolve(out protocol);

            transport.Received += _ => supervisor.NotifyActivity();
            supervisor.PrepareSessionAsync = async token =>
            {
                if (protocol != null) await protocol.PrepareAsync(router, token);
                token.ThrowIfCancellationRequested();
                await router.FlushReplayAsync(token);
            };
            if (protocol != null)
                supervisor.SendHeartbeatAsync = token => protocol.HeartbeatAsync(router, token);

            supervisor.StateChanged += (_, state) =>
            {
                if (state == ConnectionState.Closed) router.EndSession();
            };

            router.Start();

            ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Net, "net.ready",
                new[]
                {
                    new LogField("mode", _mode.ToString()),
                    new LogField("codec", MessageCodecCapabilities.List),

                    new LogField("connectOnBoot", _connectOnBoot),
                },
                null, null, null));

            if (_mode == NetworkMode.Disabled || !_connectOnBoot || string.IsNullOrEmpty(_endpoint))
            {
                ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Net, "net.idle",
                    new[] { new LogField("reason", "disabled / connectOnBoot=false / no endpoint") },
                    null, null, null));
                return;
            }

            try
            {
                await supervisor.StartAsync(_endpoint, ct);

                ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Net, "net.start_finished",
                    new[]
                    {

                        new LogField("state", supervisor.State.ToString()),
                    },
                    null, null, null));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 连不上不阻断启动：界面要能起来，玩家可以点重试。
                NovaLog.Warn(LogChannel.Net, "net.connect_on_boot.failed",
                    new[]
                    {

                        new LogField("error", ex.GetType().Name + ":" + ex.Message),
                    });
            }
        }

        private static ITransport CreateTransport(NetworkMode mode)
        {
            switch (mode)
            {
                case NetworkMode.Tcp:
                    return new TcpTransport();
                case NetworkMode.WebSocket:
                    return new WebSocketTransport();
                case NetworkMode.Loopback:
                    return new LoopbackTransport();
                default:
                    return new LoopbackTransport { AutoEcho = false, Disabled = true };
            }
        }
    }
}
