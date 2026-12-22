using System;
using System.Collections.Generic;
using System.Text;

namespace Nova.Framework.Services
{
    /// <summary>
    /// 配置需要热更的程序集和补充元数据。
    ///
    /// Unity 的 IL2CPP 会把所有托管代码 AOT 编译成原生代码，
    /// 原生代码无法热更。HybridCLR 的做法是：
    ///   1. 一部分程序集 AOT 编译进包（启动必需）
    ///   2. 另一部分程序集保持 dll，运行时解释执行（可热更）
    ///
    /// 本类定义哪些是热更程序集、加载顺序、来源目录。
    ///
    /// 设计约束（踩坑总结）：
    /// 1. **热更程序集之间不能有循环引用**，否则加载顺序无从确定。
    /// 2. **热更程序集不能引用 MonoBehaviour**（含 UIWindowBase 派生类）——
    ///    Unity 的序列化系统需要 AOT 类型信息，解释执行的类型挂不到 GameObject 上。
    /// 3. 启动代码（BootPipeline 等）必须在 AOT 侧，否则热更失败时游戏起不来。
    /// </summary>
    public static class HotUpdateAssemblyList
    {
        /// <summary>
        /// 热更程序集名（按加载顺序，被依赖的在前）。
        ///
        /// 当前只有业务层参与热更：框架层（Nova.Core / Nova.Framework）
        /// 属于 AOT，保证热更包出问题时游戏仍能启动并提示更新。
        /// </summary>
        public static readonly string[] HotUpdateAssemblies =
        {
            "Nova.Business",
            "Nova.Hotfix",
        };

        /// <summary>AOT 补充元数据程序集（用于泛型实例化）。</summary>
        public static readonly string[] AotMetaAssemblies =
        {
            "mscorlib",
            "System",
            "System.Core",
            "Nova.Core",
            "Nova.Framework",
            "UniTask",
            "UnityEngine.CoreModule",
            "UnityEngine.JSONSerializeModule",
        };

        /// <summary>热更 dll 相对路径（相对 AB 根目录）。</summary>
        public const string HotUpdateDllDir = "hotfix/dll";

        /// <summary>AOT 元数据 dll 相对路径。</summary>
        public const string AotMetaDllDir = "hotfix/aot";

        /// <summary>
        /// 校验清单配置是否合理。
        ///
        /// 这条检查在启动期跑，把"热更程序集配错"这种致命问题
        /// 提前到进游戏前暴露，而不是等玩家点了某个功能才崩。
        /// </summary>
        public static string Validate()
        {
            var errors = new List<string>();

            if (HotUpdateAssemblies == null || HotUpdateAssemblies.Length == 0)
                errors.Add("热更程序集清单为空");

            // 框架层不能进热更
            foreach (var name in HotUpdateAssemblies ?? Array.Empty<string>())
            {
                if (name == "Nova.Core" || name == "Nova.Framework")
                    errors.Add($"{name} 属于框架层，不应参与热更（热更失败会导致游戏无法启动）");
            }

            // 重复项
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var name in HotUpdateAssemblies ?? Array.Empty<string>())
            {
                if (!seen.Add(name)) errors.Add($"热更程序集重复：{name}");
            }

            if (errors.Count == 0) return null;

            var sb = new StringBuilder();
            sb.AppendLine("HotUpdateAssemblyList 配置有误：");

            foreach (var e in errors) sb.AppendLine("  - " + e);

            return sb.ToString();
        }
    }
}
