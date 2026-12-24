using System;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace Nova.Framework.Network
{
    /// <summary>
    /// 字节流传输。只负责连接、收发原始字节，不含任何业务与协议语义。
    /// 实现：TcpTransport（PC/Android/iOS）、LoopbackTransport（测试）。
    /// WebGL/小程序需要 WebSocketTransport（依赖平台 WebSocket 能力）。
    /// </summary>
    public interface ITransport : IDisposable
    {
        bool IsConnected { get; }

        /// <summary>收到一段字节。帧边界由上层协议负责切分。</summary>
        event Action<ReadOnlyMemory<byte>> Received;

        UniTask ConnectAsync(string endpoint, CancellationToken ct);
        UniTask SendAsync(ReadOnlyMemory<byte> payload, CancellationToken ct);
        void Close();
    }

    /// <summary>同一传输实例可多次建连。新连接收包前通知路由丢弃上一条连接的半帧。</summary>
    public interface ITransportSession
    {
        event Action SessionStarted;
    }

    public enum MessagePriority
    {
        Normal = 0,
        High = 1,
    }

    /// <summary>
    /// 消息编解码。负责「业务对象 ↔ 帧字节」。
    /// 帧格式（小端）：[int32 总长][uint32 messageId][int32 seq][body]
    /// seq = 0 表示单向通知；seq != 0 表示请求，应答需回填同一 seq。
    /// </summary>
    public interface IMessageCodec
    {
        byte[] Serialize(object message);
        T Deserialize<T>(ReadOnlyMemory<byte> body);
        byte[] EncodeFrame(uint messageId, int seq, byte[] body);
        bool TryDecodeFrame(ReadOnlyMemory<byte> frame, out uint messageId, out int seq, out byte[] body);
    }

    /// <summary>
    /// 请求应答路由器。
    /// </summary>
    public interface IMessageRouter
    {
        /// <summary>发送请求并等待应答。可选声明服务端返回的独立应答 ID。</summary>
        /// <param name="priority">High 可越过尚未写入的 Normal 帧。同级先进先出，不抢占正在写入的帧。</param>
        /// <param name="idempotent">
        /// 该请求是否幂等。只有幂等请求会在断线重连后被重放。
        ///
        /// 必须显式传 true 才会重放：充值、抽卡这类操作若被重放会重复扣款/发货，
        /// 宁可让玩家看到一次失败，也不能静默重复执行。
        /// </param>
        UniTask<TResponse> RequestAsync<TRequest, TResponse>(
            uint messageId,
            TRequest request,
            float timeoutSeconds = 5f,
            MessagePriority priority = MessagePriority.Normal,
            CancellationToken ct = default,
            bool idempotent = false,
            uint? expectedResponseMessageId = null);

        /// <summary>发送单向消息（不需要应答）。</summary>
        UniTask SendAsync<TMessage>(uint messageId, TMessage message, CancellationToken ct = default);

        /// <summary>注册消息处理器。返回 token 用于反注册。</summary>
        IDisposable Register<TMessage>(uint messageId, Action<TMessage> handler);

        /// <summary>启动接收循环。</summary>
        void Start();

        /// <summary>
        /// 重放断线期间未确认的幂等请求。返回实际重发的条数。
        /// 重发成功只表示交给了传输层，收到同 seq 的应答才确认。
        /// </summary>
        UniTask<int> FlushReplayAsync(CancellationToken ct = default);

        int PendingCount { get; }
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
    public sealed class MessageHandlerAttribute : Attribute
    {
        public MessageHandlerAttribute(uint messageId) => MessageId = messageId;

        /// <summary>协议 id。必须来自集中定义的常量，禁止字面量。</summary>
        public uint MessageId { get; }
    }
}
