using System;
using System.Text;
using UnityEngine;

namespace Nova.Framework.Network
{
    /// <summary>
    /// JSON 编解码 + 长度前缀帧。
    /// 骨架阶段替代 Protobuf：接入 com.google.protobuf 后新增 ProtobufCodec，
    /// 实现同一 IMessageCodec，路由器无需改动。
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
        {
            body ??= Array.Empty<byte>();

            var frame = new byte[HeaderSize + body.Length];
            var total = HeaderSize + body.Length;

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

            // 校验帧头里的长度字段。
            //
            // 之前这里直接从 frame.Length 反推 body 长度，**完全不看声明长度**，
            // 于是三类坏帧都会被当成合法帧吞下去：
            //   1. 声明长度与缓冲区不符（对端发错 / 流未对齐）
            //   2. 声明长度小于头长（畸形帧）
            //   3. 声明长度超过 MaxFrameSize（恶意或失控帧，会撑爆内存）
            // 路由器自己有一层长度校验，但那是**路由层**的防线；
            // 任何直接使用 codec 的调用方（单测、工具、未来别的传输）都绕不过这里。
            // 编解码器必须能独立拒绝坏帧。
            var declared = BitConverter.ToInt32(frame.Span.Slice(0, 4));

            if (declared < HeaderSize || declared > MaxFrameSize) return false;

            // 要求声明长度与实际缓冲一致：路由器已按 total 精确切帧，
            // 不一致说明流已错位，继续解析只会产出一连串错位垃圾。
            if (declared != frame.Length) return false;

            messageId = BitConverter.ToUInt32(frame.Span.Slice(4, 4));
            seq = BitConverter.ToInt32(frame.Span.Slice(8, 4));

            var bodyLen = declared - HeaderSize;

            body = bodyLen == 0 ? Array.Empty<byte>() : frame.Span.Slice(HeaderSize, bodyLen).ToArray();
            return true;
        }
    }
}