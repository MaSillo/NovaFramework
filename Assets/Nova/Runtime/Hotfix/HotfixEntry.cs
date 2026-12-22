using Nova.Business;
using Nova.Core.Logging;
using Nova.Framework.Services;

namespace Nova.Hotfix
{
    /// <summary>
    /// 热更入口。
    ///
    /// HybridCLR 加载完热更 dll 后，由 HotUpdateLoader 反射调用
    /// <see cref="Run"/>，业务的热更逻辑从这里开始执行。
    ///
    /// 约束（HybridCLR 的硬性限制）：
    /// 1. **不能继承 MonoBehaviour**。解释执行的类型挂不到 GameObject 上，
    ///    Unity 的序列化系统需要 AOT 类型信息。
    /// 2. 应用入口必须是 public static，返回框架定义的 INovaApplication。
    /// 3. **不能引用 AOT 侧没有的类型**，否则 IL 转换会失败。
    ///
    /// 设计意图：热更层只放"业务逻辑"，不放框架代码。
    /// 框架（Nova.Core / Nova.Framework）留在 AOT 侧，
    /// 保证热更包损坏时游戏仍能启动并提示玩家更新。
    /// </summary>
    public static class HotfixEntry
    {
        /// <summary>热更入口。由 HotUpdateLoader 反射调用。</summary>
        public static INovaApplication Run()
        {
            NovaLog.Info(LogChannel.Ai, "hotfix.entry.run",
                new[] { new LogField("assembly", "Nova.Hotfix") });

            return new ProjectApplication();
        }

        /// <summary>热更版本号，用于灰度与问题定位。</summary>
        public const string Version = "1.0.0";

        /// <summary>
        /// 热更自检：返回当前热更层的状态摘要。
        ///
        /// 用于验证热更链路是否真的跑起来了——
        /// 如果这个方法能被调用并返回内容，说明 dll 加载 + 反射调用都成功。
        /// </summary>
        public static string SelfCheck()
        {
            return $"HotfixEntry v{Version} loaded";
        }
    }
}
