#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 右键设置 AssetBundle 路径的工具。
    ///
    /// 核心约定：**AB 名 = Assets 下的完整相对路径（含扩展名）**
    ///
    ///   Assets/UI/image/ui_test_atlas.spriteatlas
    ///   → assetBundleName = "ui/image/ui_test_atlas.spriteatlas"
    ///
    /// 说明：Unity 强制 assetBundleName 全小写，所以设置后会自动转小写。
    /// 加载时按同一规则归一化即可命中（见 NovaAssets.LoadAsync）。
    ///
    /// 每个资源独立成包（一个文件一个 AB）。
    /// 好处：改任何一张图只重下它自己，不会连带整个目录。
    ///
    /// 打包器只认 assetBundleName，全部产物走 CDN，不进 StreamingAssets。
    /// </summary>
    public static class SetABByPathTool
    {
        /// <summary>路径根。AB 名从这之后开始算。</summary>
        public const string PathRoot = "Assets/";

        /// <summary>不参与打包的路径片段。</summary>
        private static readonly string[] ExcludeSegments =
        {
            "/Editor/",
            "/Resources/",
            "/StreamingAssets/",
            "/Generated/",
        };

        /// <summary>不参与打包的扩展名。</summary>
        private static readonly string[] ExcludeExtensions =
        {
            ".cs", ".js", ".dll", ".asmdef", ".asmref", ".meta",
        };

        // ── 主菜单 ───────────────────────────────────────────

        /// <summary>
        /// 右键 → UI/SetABByPath
        /// 把选中资源（Prefab / 图集 / 特效 / 贴图等）的 AB 路径设为 Assets 下的相对路径。
        /// </summary>
        [MenuItem("Assets/UI/SetABByPath", false, 100)]
        public static void SetABByPath()
        {
            var selection = GetSelectedAssets();

            if (selection.IsEmpty)
            {
                ReportNoAssets(selection);
                return;
            }

            var assets = selection.Assets;

            var changed = 0;
            var unchanged = 0;
            var skipped = 0;
            var details = new List<string>();

            AssetDatabase.StartAssetEditing();

            try
            {
                foreach (var path in assets)
                {
                    var bundleName = GetBundleName(path);

                    if (string.IsNullOrEmpty(bundleName))
                    {
                        skipped++;
                        continue;
                    }

                    if (ApplyBundleName(path, bundleName))
                    {
                        changed++;
                        details.Add($"  {path}\n    → {bundleName}");
                    }
                    else
                    {
                        unchanged++;
                    }
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            var sb = new StringBuilder();
            sb.AppendLine($"[Nova] SetABByPath：设置 {changed} 个，未变 {unchanged} 个，跳过 {skipped} 个");

            foreach (var d in details.Take(50)) sb.AppendLine(d);

            if (details.Count > 50) sb.AppendLine($"  ... 还有 {details.Count - 50} 个");

            if (changed > 0) Debug.Log(sb.ToString());
            else Debug.Log($"[Nova] SetABByPath：没有变化（{unchanged} 个已是正确路径，{skipped} 个不可打包）");
        }

        /// <summary>右键 → UI/ClearABPath。清除选中资源的 AB 路径。</summary>
        [MenuItem("Assets/UI/ClearABPath", false, 101)]
        public static void ClearABPath()
        {
            // 清除要宽松：连已排除目录里的资源也允许清（历史遗留的 AB 名要能清掉）
            var assets = GetAllSelectedPaths();

            if (assets.Count == 0)
            {
                Debug.LogError("[Nova] 未选中任何资源");
                return;
            }

            var cleared = 0;

            AssetDatabase.StartAssetEditing();

            try
            {
                foreach (var path in assets)
                {
                    var importer = AssetImporter.GetAtPath(path);

                    if (importer == null) continue;
                    if (string.IsNullOrEmpty(importer.assetBundleName)) continue;

                    // 必须先清 variant 再清 name。
                    // Unity 在 name 为空时设置 variant 会报
                    // "Cannot set the AssetBundle variant ... as the AssetBundle name hasn't been set"。
                    if (!string.IsNullOrEmpty(importer.assetBundleVariant))
                        importer.assetBundleVariant = "";

                    importer.assetBundleName = "";
                    cleared++;
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            Debug.Log($"[Nova] ClearABPath：已清除 {cleared} 个资源的 AB 路径");
        }

        /// <summary>右键 → UI/InspectABPath。查看选中资源当前的 AB 路径。</summary>
        [MenuItem("Assets/UI/InspectABPath", false, 102)]
        public static void InspectABPath()
        {
            // 查看也要宽松：任何选中项都要能看到当前 AB 名
            var assets = GetAllSelectedPaths();

            if (assets.Count == 0)
            {
                Debug.LogError("[Nova] 未选中任何资源");
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine($"[Nova] 选中 {assets.Count} 个资源：");

            foreach (var path in assets.Take(60))
            {
                var importer = AssetImporter.GetAtPath(path);

                var name = importer != null && !string.IsNullOrEmpty(importer.assetBundleName)
                    ? importer.assetBundleName
                    : "(未设置)";

                var expected = GetBundleName(path);

                var flag = string.Equals(name, expected, StringComparison.OrdinalIgnoreCase)
                    ? "OK  "
                    : "DIFF";

                sb.AppendLine($"  [{flag}] {path}");
                sb.AppendLine($"         当前: {name}");
                sb.AppendLine($"         应为: {expected ?? "(不可打包)"}");
            }

            if (assets.Count > 60) sb.AppendLine($"  ... 还有 {assets.Count - 60} 个");

            Debug.Log(sb.ToString());
        }

        // ── 批量 ─────────────────────────────────────────────

        /// <summary>
        /// 批量：扫描全工程，为所有可打包但未设 AB 路径的资源设名。
        /// 这是"所有 Assets 下的资源只要设了 AB 路径就要进 CDN"的落地入口。
        /// </summary>
        [MenuItem("Nova/AssetBundle/批量设 AB 路径（预览）", false, 200)]
        public static void BatchPreview()
        {
            var pending = ScanUnassigned();

            var sb = new StringBuilder();
            sb.AppendLine($"[Nova] 待设 AB 路径的资源：{pending.Count} 个（预览，未改动）");

            var byExt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var p in pending)
            {
                var ext = Path.GetExtension(p).ToLowerInvariant();
                byExt[ext] = byExt.TryGetValue(ext, out var c) ? c + 1 : 1;
            }

            foreach (var kv in byExt.OrderByDescending(k => k.Value))
                sb.AppendLine($"  {kv.Key}: {kv.Value} 个");

            sb.AppendLine();
            sb.AppendLine("前 20 个示例：");

            foreach (var p in pending.Take(20))
                sb.AppendLine($"  {p} → {GetBundleName(p)}");

            Debug.Log(sb.ToString());
        }

        /// <summary>批量执行。</summary>
        [MenuItem("Nova/AssetBundle/批量设 AB 路径（执行）", false, 201)]
        public static void BatchExecute()
        {
            var pending = ScanUnassigned();

            if (pending.Count == 0)
            {
                Debug.Log("[Nova] 没有需要设 AB 路径的资源");
                return;
            }

            if (!EditorUtility.DisplayDialog("批量设 AB 路径",
                    $"将为 {pending.Count} 个资源设置 AB 路径（= Assets 下的相对路径）。\n\n" +
                    "这会修改资源的导入设置，之后打包会全部上传 CDN。",
                    "执行", "取消"))
                return;

            var changed = 0;

            AssetDatabase.StartAssetEditing();

            try
            {
                foreach (var path in pending)
                {
                    var name = GetBundleName(path);

                    if (string.IsNullOrEmpty(name)) continue;

                    if (ApplyBundleName(path, name)) changed++;
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            Debug.Log($"[Nova] 批量设置完成：{changed} 个资源");
        }

        /// <summary>列出全工程已设 AB 路径的资源。</summary>
        [MenuItem("Nova/AssetBundle/列出已设 AB 路径", false, 202)]
        public static void ListAssigned()
        {
            var names = AssetDatabase.GetAllAssetBundleNames();

            var sb = new StringBuilder();
            sb.AppendLine($"[Nova] 已设 AB 路径的包：{names.Length} 个");

            var total = 0;

            foreach (var name in names.OrderBy(n => n, StringComparer.Ordinal).Take(60))
            {
                var paths = AssetDatabase.GetAssetPathsFromAssetBundle(name);

                total += paths.Length;

                sb.AppendLine($"  [{name}]");

                foreach (var p in paths.Take(3)) sb.AppendLine($"    {p}");
            }

            if (names.Length > 60) sb.AppendLine($"  ... 还有 {names.Length - 60} 个包");

            sb.AppendLine($"合计 {total} 个资源");

            Debug.Log(sb.ToString());
        }

        // ── 命名规则（唯一入口） ─────────────────────────────

        /// <summary>
        /// 由资源路径算出 AB 名。
        ///
        ///   Assets/UI/image/ui_test_atlas.spriteatlas
        ///   → "ui/image/ui_test_atlas.spriteatlas"
        ///
        /// 规则：去掉 "Assets/" 前缀，整体转小写（Unity 强制小写）。
        /// </summary>
        public static string GetBundleName(string assetPath)
        {
            if (!IsBundleable(assetPath)) return null;

            var normalized = assetPath.Replace('\\', '/');

            var name = normalized.StartsWith(PathRoot, StringComparison.OrdinalIgnoreCase)
                ? normalized.Substring(PathRoot.Length)
                : normalized;

            name = name.Trim('/');

            if (string.IsNullOrEmpty(name)) return null;

            // Unity 要求 assetBundleName 全小写，这里统一转换，
            // 保证"设进去的"和"读出来的"一致，避免反复判定为变更。
            return name.ToLowerInvariant();
        }

        // ── 应用 ─────────────────────────────────────────────

        private static bool ApplyBundleName(string assetPath, string bundleName)
        {
            var importer = AssetImporter.GetAtPath(assetPath);

            if (importer == null) return false;

            var current = importer.assetBundleName ?? "";

            if (string.Equals(current, bundleName, StringComparison.Ordinal)
                && string.IsNullOrEmpty(importer.assetBundleVariant))
                return false;

            importer.assetBundleName = bundleName;

            // 变体名必须清空，否则会生成 name.variant 形式的包
            if (!string.IsNullOrEmpty(importer.assetBundleVariant)) importer.assetBundleVariant = "";

            return true;
        }

        // ── 采集 ─────────────────────────────────────────────

        /// <summary>选择结果：可打包的资源 + 被跳过的资源及原因。</summary>
        public sealed class SelectionResult
        {
            public readonly List<string> Assets = new List<string>();
            public readonly List<string> Skipped = new List<string>();

            public bool IsEmpty => Assets.Count == 0;
        }

        /// <summary>
        /// 采集当前选中项。
        ///
        /// 同时用 Selection.objects 与 Selection.assetGUIDs：
        /// - 右键菜单在某些布局下 assetGUIDs 可能滞后
        /// - Selection.objects 更直接
        /// 两者合并去重，保证不因其中一个为空而误判"没选中"。
        ///
        /// 被排除的资源会记录原因（Skipped），用于给出可读的错误提示，
        /// 而不是笼统的"请先选中资源"。
        /// </summary>
        public static SelectionResult GetSelectedAssets()
        {
            var result = new SelectionResult();

            var paths = new List<string>();

            // 1. Selection.objects（更可靠）
            foreach (var obj in Selection.objects)
            {
                if (obj == null) continue;

                var path = AssetDatabase.GetAssetPath(obj);

                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }

            // 2. Selection.assetGUIDs（补充）
            foreach (var guid in Selection.assetGUIDs)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);

                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }

            // 3. 兜底：activeObject
            if (paths.Count == 0 && Selection.activeObject != null)
            {
                var path = AssetDatabase.GetAssetPath(Selection.activeObject);

                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }

            foreach (var path in paths.Distinct(StringComparer.Ordinal))
            {
                if (AssetDatabase.IsValidFolder(path))
                {
                    var files = Directory.GetFiles(path, "*", SearchOption.AllDirectories);

                    var added = 0;

                    foreach (var file in files)
                    {
                        var normalized = file.Replace('\\', '/');

                        if (IsBundleable(normalized))
                        {
                            result.Assets.Add(normalized);
                            added++;
                        }
                    }

                    if (added == 0)
                        result.Skipped.Add($"{path}（目录内没有可打包资源）");

                    continue;
                }

                if (IsBundleable(path))
                {
                    result.Assets.Add(path);
                    continue;
                }

                // 记录被排除的具体原因
                result.Skipped.Add($"{path}（{DescribeRejection(path)}）");
            }

            result.Assets.Sort(StringComparer.Ordinal);

            // 去重
            for (var i = result.Assets.Count - 1; i > 0; i--)
                if (result.Assets[i] == result.Assets[i - 1]) result.Assets.RemoveAt(i);

            return result;
        }

        /// <summary>说明某个资源为什么不可打包，用于错误提示。</summary>
        private static string DescribeRejection(string path)
        {
            var normalized = path.Replace('\\', '/');

            if (!normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                return "不在 Assets 目录下";

            foreach (var seg in ExcludeSegments)
                if (normalized.Contains(seg))
                    return $"位于 {seg} 目录，不参与打包";

            var ext = Path.GetExtension(normalized).ToLowerInvariant();

            if (string.IsNullOrEmpty(ext)) return "没有扩展名（可能是目录）";

            foreach (var e in ExcludeExtensions)
                if (ext == e) return $"{ext} 是代码/配置文件，不参与打包";

            return "不可打包";
        }

        /// <summary>兼容旧调用：只取可打包的资源列表。</summary>
        private static List<string> GetSelectedAssetPaths() => GetSelectedAssets().Assets;

        /// <summary>
        /// 取选中项的全部路径，**不做可打包过滤**。
        ///
        /// 用于「查看」和「清除」：即使资源位于排除目录，
        /// 用户也应该能看到并清除它历史上设过的 AB 名。
        /// </summary>
        public static List<string> GetAllSelectedPaths()
        {
            var result = new List<string>();

            foreach (var obj in Selection.objects)
            {
                if (obj == null) continue;

                var path = AssetDatabase.GetAssetPath(obj);

                if (!string.IsNullOrEmpty(path)) result.Add(path);
            }

            foreach (var guid in Selection.assetGUIDs)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);

                if (!string.IsNullOrEmpty(path)) result.Add(path);
            }

            if (result.Count == 0 && Selection.activeObject != null)
            {
                var path = AssetDatabase.GetAssetPath(Selection.activeObject);

                if (!string.IsNullOrEmpty(path)) result.Add(path);
            }

            // 目录递归展开
            var expanded = new List<string>();

            foreach (var path in result.Distinct(StringComparer.Ordinal))
            {
                if (!AssetDatabase.IsValidFolder(path))
                {
                    expanded.Add(path);
                    continue;
                }

                foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                {
                    var normalized = file.Replace('\\', '/');

                    if (normalized.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;

                    expanded.Add(normalized);
                }
            }

            expanded.Sort(StringComparer.Ordinal);
            return expanded;
        }

        /// <summary>产出统一的错误提示：区分"没选中"与"选中的都不可打包"。</summary>
        private static void ReportNoAssets(SelectionResult selection)
        {
            if (selection.Skipped.Count == 0)
            {
                Debug.LogError("[Nova] 未选中任何资源。请在 Project 窗口选中资源或目录后再执行。");
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine("[Nova] 选中的资源都不参与打包：");

            foreach (var s in selection.Skipped.Take(20)) sb.AppendLine("  " + s);

            if (selection.Skipped.Count > 20)
                sb.AppendLine($"  ... 还有 {selection.Skipped.Count - 20} 个");

            Debug.LogError(sb.ToString());
        }

        private static List<string> ScanUnassigned()
        {
            var result = new List<string>();

            foreach (var guid in AssetDatabase.FindAssets("", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);

                if (!IsBundleable(path)) continue;

                var importer = AssetImporter.GetAtPath(path);

                if (importer == null) continue;
                if (!string.IsNullOrEmpty(importer.assetBundleName)) continue;

                result.Add(path);
            }

            return result;
        }

        public static bool IsBundleable(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;

            var normalized = path.Replace('\\', '/');

            if (!normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) return false;

            foreach (var seg in ExcludeSegments)
                if (normalized.Contains(seg)) return false;

            var ext = Path.GetExtension(normalized).ToLowerInvariant();

            if (string.IsNullOrEmpty(ext)) return false;

            foreach (var e in ExcludeExtensions)
                if (ext == e) return false;

            return true;
        }
    }
}
#endif