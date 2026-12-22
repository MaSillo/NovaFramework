using System;

namespace Nova.Framework.UI
{
    /// <summary>
    /// 声明一个控件由 Prefab 节点绑定。
    ///
    /// 用法：
    /// <code>
    /// [UIBind("Status")]                      private Text _status;
    /// [UIBind("ProgressBg/ProgressFill")]     private Image _fill;
    /// [UIBind("BtnDownload", Required = false)] private Button _btn;
    /// </code>
    ///
    /// 生成器会在编译期校验路径是否存在于对应 Prefab：
    /// - 存在 → 生成赋值代码
    /// - 不存在且 Required = true → 编译报错并指出路径
    /// - 不存在且 Required = false → 只生成 null 检查
    ///
    /// 规则 NV3007：窗口控件必须用 [UIBind] 声明，禁止运行时字符串 Find。
    /// </summary>
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
    public sealed class UIBindAttribute : Attribute
    {
        public UIBindAttribute(string path) => Path = path;

        /// <summary>Prefab 内节点路径，用 / 分隔，从根节点算起。空字符串表示根节点本身。</summary>
        public string Path { get; }

        /// <summary>
        /// 缺失时是否视为错误。默认 true——路径写错应该在编译期暴露，
        /// 而不是运行时静默拿到 null。
        /// </summary>
        public bool Required { get; set; } = true;
    }
}