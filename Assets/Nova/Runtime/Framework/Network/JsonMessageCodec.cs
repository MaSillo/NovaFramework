using System;
using System.Buffers.Binary;
using System.Text;
using UnityEngine;

namespace Nova.Framework.Network
{
    /// <summary>
    /// UTF-8 JSON body with Nova's little-endian length-prefixed frame.
    /// </summary>
    public sealed class JsonMessageCodec : IMessageCodec
    {
        public const int HeaderSize = 12;      // 4 len + 4 id + 4 seq
        public const int MaxFrameSize = 4 * 1024 * 1024;

        public byte[] Serialize(object message)
        {
            if (message == null) return Array.Empty<byte>();
            return Encoding.UTF8.GetBytes(JsonUtility.ToJson(message));
        }

        public T Deserialize<T>(ReadOnlyMemory<byte> body)
        {
            var json = Encoding.UTF8.GetString(body.Span);
            return JsonUtility.FromJson<T>(json);
        }

        public byte[] EncodeFrame(uint messageId, int seq, byte[] body)
            => NovaMessageFrame.Encode(messageId, seq, body);

        public bool TryDecodeFrame(ReadOnlyMemory<byte> frame, out uint messageId, out int seq, out byte[] body)
            => NovaMessageFrame.TryDecode(frame, out messageId, out seq, out body);
    }

    internal static class NovaMessageFrame
    {
        private const int HeaderSize = JsonMessageCodec.HeaderSize;
        private const int MaxFrameSize = JsonMessageCodec.MaxFrameSize;

        public static byte[] Encode(uint messageId, int seq, byte[] body)
        {
            body ??= Array.Empty<byte>();

            if (body.Length > MaxFrameSize - HeaderSize)
                throw new ArgumentOutOfRangeException(nameof(body), "Nova frame exceeds 4 MiB.");
            var frame = new byte[HeaderSize + body.Length];
            BinaryPrimitives.WriteInt32LittleEndian(frame, frame.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), messageId);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(8), seq);

            if (body.Length > 0) Buffer.BlockCopy(body, 0, frame, HeaderSize, body.Length);
            return frame;
        }

        public static bool TryDecode(ReadOnlyMemory<byte> frame, out uint messageId, out int seq, out byte[] body)
        {
            messageId = 0;
            seq = 0;
            body = null;

            if (frame.Length < HeaderSize || frame.Length > MaxFrameSize) return false;
            if (BinaryPrimitives.ReadInt32LittleEndian(frame.Span) != frame.Length) return false;
            messageId = BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(4));
            seq = BinaryPrimitives.ReadInt32LittleEndian(frame.Span.Slice(8));
            var bodyLen = frame.Length - HeaderSize;

            body = bodyLen == 0 ? Array.Empty<byte>() : frame.Span.Slice(HeaderSize, bodyLen).ToArray();
            return true;
        }
    }
}
