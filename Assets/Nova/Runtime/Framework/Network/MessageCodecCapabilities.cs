using System;

namespace Nova.Framework.Network
{
    /// <summary>
    /// 编解码能力探测：报告当前构建实际编进了哪些 codec。
    ///
    /// 为什么需要这个类：
    ///
    /// <see cref="ProtoMessageCodec"/> 整个文件包在 <c>#if NOVA_HAS_PROTOBUF</c> 里，
    /// 而这个宏默认不定义——也就是说该类在常规构建里**根本不存在**。
    /// 这带来一个隐性问题：读代码的人不知道 protobuf 支持是「没做」还是「做了但没开」，
    /// 排查网络问题时也没法判断「是不是因为没编进去才走 json」。
    ///
    /// 这个类把编译期事实暴露成运行期可查询的常量，
    /// 于是日志、诊断面板、AI 运维都能直接回答「本包的编解码能力是什么」。
    ///
    /// 启用 protobuf 的步骤：
    ///   1. 安装 Google.Protobuf（或 protobuf-net 桥接）
    ///   2. 在 Nova.Framework.asmdef 的 defineConstraints 或
    ///      Player Settings → Scripting Define Symbols 里加 NOVA_HAS_PROTOBUF
    ///   3. 重新编译；本类的 <see cref="ProtobufAvailable"/> 会自动变 true
    /// </summary>
    public static class MessageCodecCapabilities
    {
        /// <summary>本构建是否包含 Protobuf 编解码器。</summary>
        public const bool ProtobufAvailable =
#if NOVA_HAS_PROTOBUF
            true;
#else
            false;
#endif

        /// <summary>JSON 编解码器始终可用（无外部依赖）。</summary>
        public const bool JsonAvailable = true;

        /// <summary>可用编解码器列表，逗号分隔，供日志与 manifest 使用。</summary>
        public static string List => ProtobufAvailable ? "json,protobuf" : "json";

        /// <summary>
        /// 按当前能力创建默认 codec。
        ///
        /// 有 protobuf 就用 protobuf，否则用 json——调用方不需要自己写 #if。
        /// </summary>
        public static IMessageCodec CreateDefault()
        {
#if NOVA_HAS_PROTOBUF
            return new ProtoMessageCodec();
#else
            return new JsonMessageCodec();
#endif
        }
    }
}