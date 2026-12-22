using System;

namespace Nova.Core.Contracts
{
    /// <summary>
    /// 对外公开的框架接口标记。这是 AI 识别契约的唯一依据（规则 NV2001）。
    /// 没有这个标记的 public 成员，视为内部实现，随时可改。
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Event,
                    AllowMultiple = false, Inherited = false)]
    public class GameApiAttribute : Attribute
    {
        public GameApiAttribute(string summary) => Summary = summary;

        public string Summary { get; }
        public string Since { get; set; } = "1.0";
        public ApiStability Stability { get; set; } = ApiStability.Evolving;
    }

    public enum ApiStability
    {
        /// <summary>稳定契约，破坏性变更需升主版本。</summary>
        Stable = 0,

        /// <summary>演进中，可加默认参数，不可删。</summary>
        Evolving = 1,

        /// <summary>内部但需暴露，随时可改。</summary>
        Internal = 2,
    }
}
