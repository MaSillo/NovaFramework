#if NOVA_HAS_PROTOBUF
using System;
using Google.Protobuf;

namespace Nova.Framework.Network
{
    /// <summary>
    /// Protobuf 编解码。帧头与 <see cref="JsonMessageCodec"/> 完全一致，
    /// 仅 body 的序列化方式不同，路由器可无缝替换。
    ///
    /// 启用条件：
    /// 1. 工程安装 com.google.protobuf（或 protobuf-net 桥接层）；
    /// 2. 在 asmdef 或 Player Settings 定义编译符号 NOVA_HAS_PROTOBUF。
    /// </summary>
    public sealed class ProtoMessageCodec : IMessageCodec
    {
        public const int HeaderSize = JsonMessageCodec.HeaderSize;
        public const int MaxFrameSize = JsonMessageCodec.MaxFrameSize;

        public byte[] Serialize(object message)
        {
            if (message is IMessage protobuf) return protobuf.ToByteArray();
            throw new ArgumentException("message must implement Google.Protobuf.IMessage", nameof(message));
        }

        public T Deserialize<T>(ReadOnlyMemory<byte> body)
        {
            if (Activator.CreateInstance<T>() is not IMessage protobuf)
                throw new ArgumentException("T must implement Google.Protobuf.IMessage", nameof(T));

            protobuf.MergeFrom(body.ToArray());
            return (T)protobuf;
        }

        public byte[] EncodeFrame(uint messageId, int seq, byte[] body)
            => NovaMessageFrame.Encode(messageId, seq, body);

        public bool TryDecodeFrame(ReadOnlyMemory<byte> frame, out uint messageId, out int seq, out byte[] body)
            => NovaMessageFrame.TryDecode(frame, out messageId, out seq, out body);
    }
}
#endif
