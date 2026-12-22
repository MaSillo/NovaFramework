#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.U2D;

namespace Nova.Editor.Build
{
    /// <summary>
    /// Nova 资源检查器。
    /// 检查图集归属、尺寸、重复资源、Prefab 依赖、丢失脚本、Animator 控制器
    /// 和纹理导入设置，并输出结构化 JSON 报告供编辑器和 CI 使用。
    /// </summary>
    public static class AssetValidator
    {
        public const string ReportPath = "Assets/Nova/Generated/asset-report.json";
        public const string AnimatorControllerReportPath = "Assets/Nova/Generated/animator-controller-report.json";
        public const string TextureImportValidationProfilePath = "Assets/Nova/Config/TextureImportValidationProfile.asset";
        public const string TextureImportReportPath = "Assets/Nova/Generated/texture-import-report.json";

        public enum Severity { Info, Warning, Error }

        public sealed class Finding
        {
            public string Rule;
            public Severity Level;
            public string Target;
            public string Message;
        }

        public sealed class Report
        {
            public readonly List<Finding> Findings = new List<Finding>();

            public int Errors => Findings.Count(f => f.Level == Severity.Error);
            public int Warnings => Findings.Count(f => f.Level == Severity.Warning);

            public void Add(string rule, Severity level, string target, string message)
                => Findings.Add(new Finding { Rule = rule, Level = level, Target = target, Message = message });
        }

        /// <summary>大图尺寸阈值（超过即告警）。</summary>
        public static int OversizeThreshold { get; set; } = 2048;

        /// <summary>单个 Prefab 允许依赖的最大图集数。</summary>
        public static int MaxAtlasPerPrefab { get; set; } = 4;

        [MenuItem("Nova/Resources/Validate Assets")]
        public static void ValidateAll()
        {
            ValidateAllReport();
        }

        /// <summary>
        /// Runs the project asset checks, writes the diagnostic report, and returns the
        /// exact result from this invocation so callers do not need to infer success
        /// from a report file left behind by an earlier run.
        /// </summary>
        public static Report ValidateAllReport()
        {
            var report = new Report();
            CheckOversize(report);
            CheckDuplicates(report);
            CheckMultiAtlasSprites(report);
            CheckEmptyAtlases(report);
            CheckPrefabAtlasDeps(report);
            CheckMissingBundleNames(report);
            CheckMissingPrefabScripts(report, new[] { "Assets" });

            WriteReport(report);
            PrintReport(report);
            return report;
        }

        /// <summary>
        /// 独立扫描 Prefab 中没有 RuntimeAnimatorController 的 Animator。
        /// Playables 或代码驱动的 Animator 可能有意不使用控制器，因此该规则保持可选并输出告警。
        /// </summary>
        [MenuItem("Nova/Resources/Validate Animator Controllers")]
        public static void ValidateAnimatorControllersInProject()
        {
            var report = ValidateAnimatorControllers("Assets");
            WriteReport(report, AnimatorControllerReportPath);
            PrintReport(report);
        }

        /// <summary>扫描指定 Assets 文件夹中的 Prefab Animator 控制器引用。</summary>
        public static Report ValidateAnimatorControllers(params string[] searchRoots)
        {
            var report = new Report();
            CheckMissingAnimatorControllers(report, searchRoots);
            return report;
        }

        /// <summary>
        /// Creates the project-local profile used by the read-only texture import settings check.
        /// </summary>
        [MenuItem("Nova/Resources/Create Texture Import Validation Profile")]
        public static void CreateTextureImportValidationProfile()
        {
            var existing = AssetDatabase.LoadAssetAtPath<TextureImportValidationProfile>(TextureImportValidationProfilePath);
            if (existing != null)
            {
                Selection.activeObject = existing;
                EditorGUIUtility.PingObject(existing);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(TextureImportValidationProfilePath) ?? "Assets/Nova/Config");
            var profile = ScriptableObject.CreateInstance<TextureImportValidationProfile>();
            AssetDatabase.CreateAsset(profile, TextureImportValidationProfilePath);
            AssetDatabase.SaveAssets();
            Selection.activeObject = profile;
            EditorGUIUtility.PingObject(profile);
        }

        /// <summary>
        /// Runs the configured texture import settings rules without changing any importer settings.
        /// </summary>
        [MenuItem("Nova/Resources/Validate Texture Import Settings")]
        public static void ValidateTextureImportSettingsInProject()
        {
            var profile = AssetDatabase.LoadAssetAtPath<TextureImportValidationProfile>(TextureImportValidationProfilePath);
            var report = ValidateTextureImportSettings(profile);
            WriteReport(report, TextureImportReportPath);
            PrintReport(report);
        }

        /// <summary>Checks the texture import settings described by a profile without modifying assets.</summary>
        public static Report ValidateTextureImportSettings(TextureImportValidationProfile profile)
        {
            var report = new Report();
            if (profile == null)
            {
                report.Add("NV-A09", Severity.Warning, TextureImportValidationProfilePath,
                    "找不到纹理导入检查配置，请先创建 Texture Import Validation Profile");
                return report;
            }

            if (profile.Rules == null || profile.Rules.Count == 0)
            {
                report.Add("NV-A09", Severity.Warning, TextureImportValidationProfilePath,
                    "纹理导入检查配置没有规则");
                return report;
            }

            for (var i = 0; i < profile.Rules.Count; i++)
            {
                var rule = profile.Rules[i];
                if (rule == null)
                {
                    report.Add("NV-A09", Severity.Warning, TextureImportValidationProfilePath,
                        $"第 {i + 1} 条纹理导入规则为空");
                    continue;
                }

                CheckTextureImportRule(report, rule, i);
            }

            return report;
        }

        private static void CheckTextureImportRule(Report report, TextureImportValidationRule rule, int ruleIndex)
        {
            var root = string.IsNullOrWhiteSpace(rule.SearchRoot)
                ? string.Empty
                : rule.SearchRoot.Replace('\\', '/').TrimEnd('/');
            var ruleName = string.IsNullOrWhiteSpace(rule.Name) ? $"Rule {ruleIndex + 1}" : rule.Name.Trim();

            if (!IsAssetsRelativePath(root))
            {
                report.Add("NV-A09", Severity.Warning, rule.SearchRoot ?? string.Empty,
                    $"{ruleName} 的路径必须是项目内 Assets 相对目录");
                return;
            }

            if (!AssetDatabase.IsValidFolder(root))
            {
                report.Add("NV-A09", Severity.Warning, root,
                    $"{ruleName} 的扫描目录不存在或不是 Assets 文件夹");
                return;
            }

            if (!rule.CheckTextureType && !rule.CheckMipmapEnabled && !rule.CheckReadable &&
                (rule.PlatformRules == null || rule.PlatformRules.Count == 0))
            {
                report.Add("NV-A09", Severity.Warning, root,
                    $"{ruleName} 没有启用任何检查项");
                return;
            }

            var guids = AssetDatabase.FindAssets("t:Texture2D", new[] { root });
            var paths = guids
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => !string.IsNullOrEmpty(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var matched = 0;

            foreach (var path in paths)
            {
                if (!string.IsNullOrEmpty(rule.FileNameSuffix) &&
                    !Path.GetFileNameWithoutExtension(path).EndsWith(rule.FileNameSuffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer == null)
                    continue;

                matched++;
                var differences = new List<string>();
                if (rule.CheckTextureType && importer.textureType != rule.ExpectedTextureType)
                    differences.Add($"Texture Type 应为 {rule.ExpectedTextureType}，当前为 {importer.textureType}");
                if (rule.CheckMipmapEnabled && importer.mipmapEnabled != rule.ExpectedMipmapEnabled)
                    differences.Add($"Mipmap 应为 {rule.ExpectedMipmapEnabled}，当前为 {importer.mipmapEnabled}");
                if (rule.CheckReadable && importer.isReadable != rule.ExpectedReadable)
                    differences.Add($"Read/Write 应为 {rule.ExpectedReadable}，当前为 {importer.isReadable}");

                if (differences.Count > 0)
                    report.Add("NV-A09", Severity.Warning, path,
                        $"{ruleName}：{string.Join("；", differences)}");

                CheckPlatformTextureRules(report, path, rule, ruleName, importer);
            }

            if (matched == 0)
            {
                var suffix = string.IsNullOrEmpty(rule.FileNameSuffix) ? string.Empty : $" 且文件名以后缀 {rule.FileNameSuffix} 结尾";
                report.Add("NV-A09", Severity.Warning, root,
                    $"{ruleName} 没有找到匹配的纹理{suffix}");
            }
        }

        private static void CheckPlatformTextureRules(
            Report report,
            string assetPath,
            TextureImportValidationRule rule,
            string ruleName,
            TextureImporter importer)
        {
            if (rule.PlatformRules == null)
                return;

            for (var i = 0; i < rule.PlatformRules.Count; i++)
            {
                var platformRule = rule.PlatformRules[i];
                var platformRuleName = platformRule == null || string.IsNullOrWhiteSpace(platformRule.Name)
                    ? $"Platform rule {i + 1}"
                    : platformRule.Name.Trim();

                if (platformRule == null)
                {
                    report.Add("NV-A09", Severity.Warning, assetPath,
                        $"{ruleName}：第 {i + 1} 条平台导入规则为空");
                    continue;
                }

                var platform = string.IsNullOrWhiteSpace(platformRule.PlatformName)
                    ? string.Empty
                    : platformRule.PlatformName.Trim();
                if (string.IsNullOrEmpty(platform))
                {
                    report.Add("NV-A09", Severity.Warning, assetPath,
                        $"{ruleName} / {platformRuleName}：Platform Name 不能为空");
                    continue;
                }

                if (!platformRule.CheckOverride && !platformRule.CheckMaxTextureSize &&
                    !platformRule.CheckCompression && !platformRule.CheckFormat)
                {
                    report.Add("NV-A09", Severity.Warning, assetPath,
                        $"{ruleName} / {platformRuleName}：没有启用任何平台检查项");
                    continue;
                }

                var settings = importer.GetPlatformTextureSettings(platform);
                if (settings == null)
                {
                    report.Add("NV-A09", Severity.Warning, assetPath,
                        $"{ruleName} / {platformRuleName}：Unity 未返回 {platform} 平台设置");
                    continue;
                }

                var differences = new List<string>();
                if (platformRule.CheckOverride && settings.overridden != platformRule.ExpectedOverride)
                    differences.Add($"平台覆盖应为 {platformRule.ExpectedOverride}，当前为 {settings.overridden}");
                if (platformRule.CheckMaxTextureSize && settings.maxTextureSize != platformRule.ExpectedMaxTextureSize)
                    differences.Add($"Max Size 应为 {platformRule.ExpectedMaxTextureSize}，当前为 {settings.maxTextureSize}");
                if (platformRule.CheckCompression && settings.textureCompression != platformRule.ExpectedCompression)
                    differences.Add($"Compression 应为 {platformRule.ExpectedCompression}，当前为 {settings.textureCompression}");
                if (platformRule.CheckFormat && settings.format != platformRule.ExpectedFormat)
                    differences.Add($"Format 应为 {platformRule.ExpectedFormat}，当前为 {settings.format}");

                if (differences.Count > 0)
                    report.Add("NV-A09", Severity.Warning, assetPath,
                        $"{ruleName} / {platformRuleName} ({platform})：{string.Join("；", differences)}");
            }
        }

        private static bool IsAssetsRelativePath(string path)
        {
            if (string.IsNullOrEmpty(path) ||
                (path != "Assets" && !path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)))
                return false;

            var segments = path.Split('/');
            for (var i = 0; i < segments.Length; i++)
            {
                if (segments[i] == "." || segments[i] == ".." || string.IsNullOrEmpty(segments[i]))
                    return false;
            }

            return true;
        }

        // ── NV-A01 大图超尺寸 ────────────────────────────────

        private static void CheckOversize(Report report)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:Texture2D"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);

                if (!IsUiTexture(path)) continue;

                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                if (texture == null) continue;

                if (texture.width <= OversizeThreshold && texture.height <= OversizeThreshold) continue;

                report.Add("NV-A01", Severity.Warning, path,
                    $"{texture.width}x{texture.height} 超过 {OversizeThreshold}，建议拆分或降尺寸");
            }
        }

        // ── NV-A02 重复资源 ──────────────────────────────────

        /// <summary>
        /// 内容相同的资源（不同文件名）会造成包体浪费。
        /// 比文件字节数 + 内容哈希，只对同名尺寸的候选做全量比对，避免全盘读文件。
        /// </summary>
        private static void CheckDuplicates(Report report)
        {
            // 只比较同一目录内的资源。
            // 跨目录的同名资源通常是皮肤 / 多语言版本，内容相同是设计预期，不算问题。
            var bySize = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            foreach (var guid in AssetDatabase.FindAssets("t:Texture2D"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);

                if (!IsUiTexture(path)) continue;

                var info = new FileInfo(path);
                if (!info.Exists) continue;

                var dir = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
                var key = $"{dir}|{info.Length}";

                if (!bySize.TryGetValue(key, out var list))
                {
                    list = new List<string>();
                    bySize[key] = list;
                }

                list.Add(path);
            }

            foreach (var kv in bySize)
            {
                if (kv.Value.Count < 2) continue;

                var byHash = new Dictionary<string, List<string>>(StringComparer.Ordinal);

                foreach (var path in kv.Value)
                {
                    var hash = ComputeFileMd5(path);

                    if (!byHash.TryGetValue(hash, out var group))
                    {
                        group = new List<string>();
                        byHash[hash] = group;
                    }

                    group.Add(path);
                }

                foreach (var group in byHash.Values)
                {
                    if (group.Count < 2) continue;

                    report.Add("NV-A02", Severity.Warning, group[0],
                        $"同目录内容重复 {group.Count} 份：{string.Join(", ", group.Skip(1).Select(Path.GetFileName))}");
                }
            }
        }

        // ── NV-A03 一张图被多个图集引用 ──────────────────────

        private static void CheckMultiAtlasSprites(Report report)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            foreach (var guid in AssetDatabase.FindAssets("t:SpriteAtlas"))
            {
                var atlasPath = AssetDatabase.GUIDToAssetPath(guid);
                var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(atlasPath);

                if (atlas == null) continue;

                foreach (var path in SpriteAtlasAccess.GetPackablePaths(atlas))
                {
                    if (string.IsNullOrEmpty(path)) continue;

                    if (!map.TryGetValue(path, out var list))
                    {
                        list = new List<string>();
                        map[path] = list;
                    }

                    list.Add(atlasPath);
                }
            }

            foreach (var kv in map)
            {
                if (kv.Value.Count < 2) continue;

                report.Add("NV-A03", Severity.Error, kv.Key,
                    $"被 {kv.Value.Count} 个图集引用，会造成重复打入：{string.Join(", ", kv.Value)}");
            }
        }

        // ── NV-A04 空图集 ────────────────────────────────────

        private static void CheckEmptyAtlases(Report report)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:SpriteAtlas"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path);

                if (atlas == null) continue;

                var count = SpriteAtlasAccess.GetPackablePaths(atlas).Count;

                if (count == 0)
                    report.Add("NV-A04", Severity.Warning, path, "空图集：没有任何 packable 资源");
            }
        }

        // ── NV-A05 Prefab 依赖图集过多 ───────────────────────

        private static void CheckPrefabAtlasDeps(Report report)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);

                // 只检查 UI 相关 Prefab
                if (!path.Contains("/UI") && !path.Contains("ui")) continue;

                var deps = AssetDatabase.GetDependencies(path, true);
                var atlases = new HashSet<string>(StringComparer.Ordinal);

                foreach (var dep in deps)
                    if (dep.EndsWith(".spriteatlas", StringComparison.OrdinalIgnoreCase))
                        atlases.Add(dep);

                if (atlases.Count > MaxAtlasPerPrefab)
                {
                    report.Add("NV-A05", Severity.Warning, path,
                        $"依赖 {atlases.Count} 个图集（上限 {MaxAtlasPerPrefab}），会造成 DrawCall 与内存上升");
                }
            }
        }

        // ── NV-A06 Sprite/纹理缺少归属 ────────────────────────

        /// <summary>
        /// 检查 Sprite 或纹理是否具有稳定的图集或 AssetBundle 归属。
        /// UI/Art/Bundles 下的资源如果既没有 Sprite packing tag，也没有
        /// AssetBundle 名称，就无法被稳定地纳入资源管线。这里按资源类型
        /// 区分 Sprite 与普通纹理，避免把普通文件误判成图集成员。
        /// </summary>
        private static void CheckMissingBundleNames(Report report)
        {
            var atlasAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var atlasGuid in AssetDatabase.FindAssets("t:SpriteAtlas"))
            {
                var atlasPath = AssetDatabase.GUIDToAssetPath(atlasGuid);
                var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(atlasPath);
                if (atlas == null) continue;

                foreach (var packablePath in SpriteAtlasAccess.GetPackablePaths(atlas))
                {
                    if (!string.IsNullOrEmpty(packablePath)) atlasAssets.Add(packablePath);
                }
            }

            foreach (var guid in AssetDatabase.FindAssets("t:Texture2D"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!IsUiTexture(path)) continue;

                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer == null) continue;

                var isSprite = importer.textureType == TextureImporterType.Sprite;
                // spritePackingTag has been deprecated since modern Unity versions.
                // Inspect actual SpriteAtlas packables to avoid reporting legacy tags as valid ownership.
                var hasAtlas = atlasAssets.Contains(path);
                var hasBundle = !string.IsNullOrEmpty(importer.assetBundleName);

                if ((isSprite && (hasAtlas || hasBundle)) || (!isSprite && hasBundle))
                    continue;

                var detail = isSprite
                    ? "Sprite 未被 SpriteAtlas 收录且未设置 AssetBundle 名称"
                    : "纹理未设置 AssetBundle 名称";
                report.Add("NV-A06", Severity.Warning, path, detail);
            }
        }

        // ── NV-A07 Prefab 丢失脚本 ────────────────────────────

        /// <summary>
        /// 检查指定 Assets 文件夹中的 Prefab 层级是否包含丢失的 MonoBehaviour。
        /// 仅加载 Prefab Contents，不修改或保存资产。
        /// </summary>
        public static Report ValidatePrefabScripts(params string[] searchRoots)
        {
            var report = new Report();
            CheckMissingPrefabScripts(report, searchRoots);
            return report;
        }

        private static void CheckMissingPrefabScripts(Report report, string[] searchRoots)
        {
            var roots = searchRoots == null || searchRoots.Length == 0
                ? new[] { "Assets" }
                : searchRoots.Where(root => !string.IsNullOrWhiteSpace(root))
                    .Select(root => root.Replace('\\', '/').TrimEnd('/'))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

            var validRoots = new List<string>();
            foreach (var root in roots)
            {
                if (AssetDatabase.IsValidFolder(root))
                    validRoots.Add(root);
                else
                    report.Add("NV-A07", Severity.Warning, root, "Prefab 扫描目录不存在或不是 AssetDatabase 文件夹");
            }

            if (validRoots.Count == 0)
                return;

            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", validRoots.ToArray()))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || !seenPaths.Add(path))
                    continue;

                GameObject prefabRoot = null;
                try
                {
                    prefabRoot = PrefabUtility.LoadPrefabContents(path);
                    if (prefabRoot == null)
                    {
                        report.Add("NV-A07", Severity.Warning, path, "Unity 未能加载此 Prefab 进行脚本检查");
                        continue;
                    }

                    var missingCount = 0;
                    var locations = new List<string>();
                    foreach (var transform in prefabRoot.GetComponentsInChildren<Transform>(true))
                    {
                        var count = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(transform.gameObject);
                        if (count <= 0)
                            continue;

                        missingCount += count;
                        locations.Add($"{GetPrefabHierarchyPath(prefabRoot.transform, transform)} ({count})");
                    }

                    if (missingCount > 0)
                    {
                        report.Add("NV-A07", Severity.Error, path,
                            $"发现 {missingCount} 个丢失的 MonoBehaviour 脚本，节点：{string.Join(", ", locations)}");
                    }
                }
                catch (Exception exception)
                {
                    report.Add("NV-A07", Severity.Warning, path,
                        $"无法检查 Prefab 脚本状态：{exception.GetType().Name}: {exception.Message}");
                }
                finally
                {
                    if (prefabRoot != null)
                    {
                        try
                        {
                            PrefabUtility.UnloadPrefabContents(prefabRoot);
                        }
                        catch (Exception exception)
                        {
                            report.Add("NV-A07", Severity.Warning, path,
                                $"卸载 Prefab 扫描内容失败：{exception.GetType().Name}: {exception.Message}");
                        }
                    }
                }
            }
        }

        private static string GetPrefabHierarchyPath(Transform root, Transform target)
        {
            var names = new Stack<string>();
            for (var current = target; current != null; current = current.parent)
            {
                names.Push(current.name);
                if (current == root)
                    break;
            }

            return string.Join("/", names);
        }

        // ── NV-A08 Prefab Animator 缺少控制器 ─────────────────

        private static void CheckMissingAnimatorControllers(Report report, string[] searchRoots)
        {
            var roots = searchRoots == null || searchRoots.Length == 0
                ? new[] { "Assets" }
                : searchRoots.Where(root => !string.IsNullOrWhiteSpace(root))
                    .Select(root => root.Replace('\\', '/').TrimEnd('/'))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

            var validRoots = new List<string>();
            foreach (var root in roots)
            {
                if (AssetDatabase.IsValidFolder(root))
                    validRoots.Add(root);
                else
                    report.Add("NV-A08", Severity.Warning, root, "Animator 控制器扫描目录不存在或不是 AssetDatabase 文件夹");
            }

            if (validRoots.Count == 0)
                return;

            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", validRoots.ToArray()))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || !seenPaths.Add(path))
                    continue;

                GameObject prefabRoot = null;
                try
                {
                    prefabRoot = PrefabUtility.LoadPrefabContents(path);
                    if (prefabRoot == null)
                    {
                        report.Add("NV-A08", Severity.Warning, path, "Unity 未能加载此 Prefab 进行 Animator 控制器检查");
                        continue;
                    }

                    var missingControllers = prefabRoot.GetComponentsInChildren<Animator>(true)
                        .Where(animator => animator != null && animator.runtimeAnimatorController == null)
                        .Select(animator => GetPrefabHierarchyPath(prefabRoot.transform, animator.transform))
                        .ToArray();

                    if (missingControllers.Length > 0)
                    {
                        report.Add("NV-A08", Severity.Warning, path,
                            $"发现 {missingControllers.Length} 个未配置 RuntimeAnimatorController 的 Animator，节点：{string.Join(", ", missingControllers)}");
                    }
                }
                catch (Exception exception)
                {
                    report.Add("NV-A08", Severity.Warning, path,
                        $"无法检查 Prefab Animator 控制器：{exception.GetType().Name}: {exception.Message}");
                }
                finally
                {
                    if (prefabRoot != null)
                    {
                        try
                        {
                            PrefabUtility.UnloadPrefabContents(prefabRoot);
                        }
                        catch (Exception exception)
                        {
                            report.Add("NV-A08", Severity.Warning, path,
                                $"卸载 Prefab 扫描内容失败：{exception.GetType().Name}: {exception.Message}");
                        }
                    }
                }
            }
        }

        // ── 报告 ─────────────────────────────────────────────

        private static void WriteReport(Report report, string path = ReportPath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? "Assets/Nova/Generated");

            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"generatedAt\": \"{DateTime.UtcNow:o}\",");
            sb.AppendLine($"  \"errors\": {report.Errors},");
            sb.AppendLine($"  \"warnings\": {report.Warnings},");
            sb.AppendLine("  \"findings\": [");

            for (var i = 0; i < report.Findings.Count; i++)
            {
                var f = report.Findings[i];

                sb.Append($"    {{ \"rule\": \"{f.Rule}\", \"level\": \"{f.Level}\", ")
                  .Append($"\"target\": \"{Esc(f.Target)}\", \"message\": \"{Esc(f.Message)}\" }}")
                  .AppendLine(i == report.Findings.Count - 1 ? "" : ",");
            }

            sb.AppendLine("  ]");
            sb.AppendLine("}");

            File.WriteAllText(path, sb.ToString());
        }

        private static void PrintReport(Report report)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[Nova] 资源检查：{report.Errors} 错误，{report.Warnings} 告警");

            foreach (var f in report.Findings.OrderByDescending(x => x.Level))
                sb.AppendLine($"  [{f.Rule}] {f.Level} {f.Target} — {f.Message}");

            if (report.Errors > 0) Debug.LogError(sb.ToString());
            else if (report.Warnings > 0) Debug.LogWarning(sb.ToString());
            else Debug.Log("[Nova] 资源检查通过，未发现问题");
        }

        // ── 辅助 ─────────────────────────────────────────────

        private static bool IsUiTexture(string path)
        {
            // 资源校验只针对项目自身的业务资源。Unity 包、生成目录和缓存目录
            // 的调试贴图不属于交付资源，扫描它们会把报告污染成大量无关告警。
            if (path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("Assets/Nova/Generated/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("Library/", StringComparison.OrdinalIgnoreCase))
                return false;

            var ext = Path.GetExtension(path).ToLowerInvariant();

            if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".tga") return false;

            // 只检查 UI 与美术资源目录
            return path.Contains("/Art") || path.Contains("/UI") || path.Contains("/Bundles");
        }

        private static string ComputeFileMd5(string path)
        {
            try
            {
                using var md5 = System.Security.Cryptography.MD5.Create();
                using var stream = File.OpenRead(path);

                var hash = md5.ComputeHash(stream);
                var sb = new StringBuilder(hash.Length * 2);

                foreach (var b in hash) sb.Append(b.ToString("x2"));

                return sb.ToString();
            }
            catch
            {
                return "err:" + path;
            }
        }

        private static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";

            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ");
        }

        /// <summary>供 MCP 调用的 JSON 报告读取。</summary>
        public static string ReadReportJson()
        {
            if (!File.Exists(ReportPath))
                return "{\"error\":\"报告不存在，先执行 Nova → Resources → Validate Assets\"}";

            return File.ReadAllText(ReportPath);
        }
    }
}
#endif
