using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// AB 拆包规则。由策划/程序维护，构建器执行。
    /// 用规则目录 + 扩展名过滤描述「哪些资源进哪个包」，而不是手点 Inspector。
    /// </summary>
    [Serializable]
    public sealed class BundleRuleSet
    {
        /// <summary>资源版本号，输出目录与清单都带它。</summary>
        public string version = "1.0.0";

        /// <summary>输出根目录（相对工程）。实际产物在 {outputRoot}/{platform}/{version}。</summary>
        public string outputRoot = "ServerData";

        /// <summary>分包规则。</summary>
        public List<BundleRule> bundles = new List<BundleRule>();

        /// <summary>
        /// 首包包名列表。仅用于在 Bundle 清单里标记 <c>inFirstBundle</c>，
        /// 供运行期统计首包体积与做灰度决策；**不会**把文件拷进 StreamingAssets。
        /// </summary>
        public List<string> firstBundle = new List<string>();

        /// <summary>
        /// 【保留字段，当前不支持】
        ///
        /// 本项目约定：资源不进 StreamingAssets，全部走 CDN。
        /// 因此把首包 Bundle 内置到 Assets/StreamingAssets/AB 的行为已被移除：
        ///   - 与上述约定冲突
        ///   - 会让自测断言 build.no_streaming_embed 失败
        ///
        /// 字段保留是为了让旧的 BundleRules.json 仍能反序列化（否则会报格式错误）。
        /// 设为 true 不会生效；需要首包内置能力时，应先修改项目约定再实现。
        /// </summary>
        public bool embedFirstBundle = false;

        public static BundleRuleSet FromJson(string json)
        {
            var set = JsonUtility.FromJson<BundleRuleSet>(json);
            if (set == null) throw new FormatException("bundle rule json is invalid");
            return set;
        }
    }

    [Serializable]
    public sealed class BundleRule
    {
        /// <summary>包名，建议模块/类型前缀，如 ui_hero、atlas_common。</summary>
        public string name;

        /// <summary>纳入的目录（相对工程，如 Assets/Bundles/UI/Hero）。</summary>
        public string[] include = Array.Empty<string>();

        /// <summary>纳入的扩展名（含点，如 .prefab/.png）。为空表示不限。</summary>
        public string[] extensions = Array.Empty<string>();

        /// <summary>额外单独指定的资源路径。</summary>
        public string[] extra = Array.Empty<string>();

        /// <summary>压缩方式：lz4 / lzma / none。</summary>
        public string compression = "lz4";

        // ── 大图专用字段 ─────────────────────────────────────

        /// <summary>
        /// 每个资源单独打一个 AB（不与其他资源合并）。
        ///
        /// 用于大图：一张 2048x2048 的图和几百张小图打在一起，
        /// 改任何一张小图都要重下整个包。单独打包后按需下载，互不影响。
        /// </summary>
        public bool oneAssetPerBundle;

        /// <summary>
        /// 尺寸下限：只有宽或高 ≥ 该值的贴图才纳入本规则。
        ///
        /// 用于"大图"自动识别：规则只写尺寸阈值，不用手工维护文件清单。
        /// 0 表示不限制。
        /// </summary>
        public int minSize;

        /// <summary>
        /// 是否按尺寸升序拆分多个包（每包不超过 maxBundleSizeKB）。
        /// 用于把大量大图均匀分布，避免单包过大。
        /// </summary>
        public int maxBundleSizeKB;

        /// <summary>
        /// 是否为图片类规则（决定是否应用贴图导入约束）。
        /// </summary>
        public bool isImageRule;
    }
}