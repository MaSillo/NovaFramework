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
        public const int HeaderSize = 12;
        public const int MaxFrameSize = 4 * 1024 * 1024;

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
        {
            body ??= Array.Empty<byte>();

            var total = HeaderSize + body.Length;
            var frame = new byte[total];

            Buffer.BlockCopy(BitConverter.GetBytes(total), 0, frame, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(messageId), 0, frame, 4, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(seq), 0, frame, 8, 4);

            if (body.Length > 0) Buffer.BlockCopy(body, 0, frame, HeaderSize, body.Length);
            return frame;
        }

        public bool TryDecodeFrame(ReadOnlyMemory<byte> frame, out uint messageId, out int seq, out byte[] body)
        {
            messageId = 0;
            seq = 0;
            body = null;

            if (frame.Length < HeaderSize) return false;

            // 与 JsonMessageCodec 保持同一套校验：声明长度必须落在 [HeaderSize, MaxFrameSize]
            // 且与实际缓冲一致。两个 codec 的帧格式完全相同，校验也必须相同，
            // 否则换个 codec 就换了安全边界。
            var declared = BitConverter.ToInt32(frame.Span.Slice(0, 4));

            if (declared < HeaderSize || declared > MaxFrameSize) return false;
            if (declared != frame.Length) return false;

            messageId = BitConverter.ToUInt32(frame.Span.Slice(4, 4));
            seq = BitConverter.ToInt32(frame.Span.Slice(8, 4));

            var bodyLen = declared - HeaderSize;
            body = bodyLen == 0 ? Array.Empty<byte>() : frame.Span.Slice(HeaderSize, bodyLen).ToArray();
            return true;
        }
    }
}
#endif