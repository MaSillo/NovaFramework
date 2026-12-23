#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// AB 拆包构建器。相比"整目录丢进 StreamingAssets"的最小验证，这里做真正的资源拆分：
    ///
    /// 1. 规则驱动分包：按目录 + 扩展名 + 额外路径，把资源分配到命名 Bundle。
    /// 2. 依赖分析：用 AssetDatabase.GetDependencies 算每个 Bundle 的依赖集合。
    /// 3. 冗余检测：被 2 个以上 Bundle 引用的"未分配"资源，自动抽到共享包，
    ///    避免 Unity 把同一资源复制进多个包导致包体膨胀。
    /// 4. 版本化输出：{outputRoot}/{platform}/{version}/，含 Bundle + 清单 + 差异。
    /// 5. 增量 diff：与上一版本清单比对，产出 patch 列表（只列变化的包）。
    /// </summary>
    public static class AssetBundleSplitter
    {
        public const string RulePath = "Assets/Nova/Config/BundleRules.json";
        public const string ManifestName = "bundle-manifest.json";
        public const string CatalogName = "AssetBundleCatalog.json";
        public const string PatchName = "patch-manifest.json";

        [MenuItem("Nova/AssetBundle/Split Build (Current Platform)")]
        public static void SplitBuildCurrent()
            => SplitBuild(EditorUserBuildSettings.activeBuildTarget, RulePath);

        [MenuItem("Nova/AssetBundle/Split Build (Android)")]
        public static void SplitBuildAndroid()
            => SplitBuild(BuildTarget.Android, RulePath);

        [MenuItem("Nova/AssetBundle/Split Build (WebGL)")]
        public static void SplitBuildWebGL()
            => SplitBuild(BuildTarget.WebGL, RulePath);

        /// <summary>供 CI / batchmode 调用。</summary>
        public static void SplitBuild(BuildTarget target, string rulePath)
        {
            if (!File.Exists(rulePath))
            {
                Debug.LogError($"[Nova] 规则文件不存在: {rulePath}");
                if (Application.isBatchMode) EditorApplication.Exit(2);
                return;
            }

            var rules = BundleRuleSet.FromJson(File.ReadAllText(rulePath));

            // ── 1. 收集资源 ──────────────────────────────────────
            var assetToBundle = new Dictionary<string, string>(StringComparer.Ordinal);
            var bundleAssets = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            // 主路径：以资源的 assetBundleName 为准。
            //
            // Path-based bundle names keep the assignment beside the asset metadata.
            // The splitter consumes the normalized name and does not depend on a separate rule file.
            var namedBundles = AssetDatabase.GetAllAssetBundleNames();

            foreach (var bundleName in namedBundles)
            {
                if (string.IsNullOrEmpty(bundleName)) continue;

                var paths = AssetDatabase.GetAssetPathsFromAssetBundle(bundleName);

                if (paths == null || paths.Length == 0) continue;

                var list = new List<string>();

                foreach (var path in paths)
                {
                    var normalized = path.Replace('\\', '/');

                    if (!IsBundleable(normalized)) continue;

                    list.Add(normalized);
                    assetToBundle[normalized] = bundleName;
                }

                if (list.Count == 0) continue;

                bundleAssets[bundleName] = list;
            }

            if (bundleAssets.Count > 0)
            {
                Debug.Log($"[Nova] 按 assetBundleName 收集到 {bundleAssets.Count} 个包、" +
                          $"{assetToBundle.Count} 个资源");
            }

            // 补充路径：规则里显式声明的包（自动纳入、大图分片等场景）。
            // 已被 assetBundleName 覆盖的资源不重复分配。
            foreach (var rule in rules.bundles)
            {
                var collected = CollectAssets(rule).Where(a => !assetToBundle.ContainsKey(a)).ToList();

                if (collected.Count == 0)
                {
                    if (!bundleAssets.ContainsKey(rule.name))
                        Debug.LogWarning($"[Nova] 规则 '{rule.name}' 未匹配到新资源");

                    continue;
                }

                // 大图规则：每个资源单独一个包。
                // 目的：一张大图改动只影响它自己，不必重下整包。
                if (rule.oneAssetPerBundle)
                {
                    foreach (var asset in collected)
                    {
                        var bundleName = rule.name + "_" + MakeSafeName(asset);

                        if (bundleAssets.TryGetValue(bundleName, out var existing))
                        {
                            existing.Add(asset);
                        }
                        else
                        {
                            bundleAssets[bundleName] = new List<string> { asset };
                        }

                        assetToBundle[asset] = bundleName;
                    }

                    Debug.Log($"[Nova] 大图单独打包：{rule.name} → {collected.Count} 个独立包");

                    continue;
                }

                // 按大小上限拆分（用于大量大图均匀分布）
                if (rule.maxBundleSizeKB > 0 && collected.Count > 1)
                {
                    var chunks = SplitBySize(collected, rule.maxBundleSizeKB);

                    for (var i = 0; i < chunks.Count; i++)
                    {
                        var bundleName = chunks.Count == 1 ? rule.name : $"{rule.name}_{i}";

                        bundleAssets[bundleName] = chunks[i];

                        foreach (var asset in chunks[i]) assetToBundle[asset] = bundleName;
                    }

                    Debug.Log($"[Nova] 大图分片：{rule.name} → {chunks.Count} 个包");

                    continue;
                }

                if (bundleAssets.TryGetValue(rule.name, out var merged))
                {
                    merged.AddRange(collected);
                }
                else
                {
                    bundleAssets[rule.name] = collected;
                }

                foreach (var asset in collected) assetToBundle[asset] = rule.name;
            }

            // ── 2. 依赖分析与冗余抽取 ────────────────────────────
            var sharedAssignments = ExtractSharedAssets(bundleAssets, assetToBundle);
            foreach (var kv in sharedAssignments)
            {
                if (!bundleAssets.TryGetValue(kv.Value, out var list))
                {
                    list = new List<string>();
                    bundleAssets[kv.Value] = list;
                }
                list.Add(kv.Key);
                assetToBundle[kv.Key] = kv.Value;
            }

            // ── 3. 组装 AssetBundleBuild ─────────────────────────
            var builds = new List<AssetBundleBuild>();
            var logicalNamesByFileName = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in bundleAssets)
            {
                var fileName = BundleFileNameUtility.ForAssetBundle(kv.Key);
                if (logicalNamesByFileName.ContainsKey(fileName))
                {
                    Debug.LogError($"[Nova] Bundle 文件名冲突: '{fileName}'");
                    if (Application.isBatchMode) EditorApplication.Exit(2);
                    return;
                }

                logicalNamesByFileName.Add(fileName, kv.Key);
                builds.Add(new AssetBundleBuild
                {
                    assetBundleName = fileName,
                    assetNames = kv.Value.Distinct().ToArray(),
                });
            }

            if (builds.Count == 0)
            {
                Debug.LogError("[Nova] 没有任何资源被分配到 Bundle，检查规则");
                if (Application.isBatchMode) EditorApplication.Exit(2);
                return;
            }

            // ── 4. 输出目录 ──────────────────────────────────────
            var platformName = target.ToString();
            var outDir = Path.Combine(rules.outputRoot, platformName, rules.version);

            // 构建到临时目录，成功后才替换 outDir。
            //
            // 为什么不能"先清空 outDir 再构建"：
            // BuildAssetBundles 在脚本编译失败（例如路径含中文导致
            // Library/Bee/artifacts 写不进去）时直接返回 null，
            // 若此时 outDir 已被清空，上一次的成功产物会被白白删光，
            // 表现为「跑一次自测，CDN 目录就空了」这种极难排查的现象。
            var stagingDir = outDir + "_staging";

            Directory.CreateDirectory(stagingDir);

            var options = BuildAssetBundleOptions.ChunkBasedCompression |
                          BuildAssetBundleOptions.AppendHashToAssetBundleName;

            var manifest = BuildPipeline.BuildAssetBundles(stagingDir, builds.ToArray(), options, target);
            if (manifest == null)
            {
                // 最常见的两个原因，直接写进日志，避免只看到一行 "返回 null"：
                //   1. 工程路径含非 ASCII 字符（Bee/IL2CPP 产物路径会被截断）
                //   2. Player 脚本编译失败
                var pathHint = System.Text.Encoding.UTF8.GetByteCount(Application.dataPath) != Application.dataPath.Length
                    ? "工程路径含非 ASCII 字符，Unity 构建工具链不支持（请移到纯英文路径）"
                    : "Player 脚本编译失败或构建被中断";
                Debug.LogError("[Nova] BuildAssetBundles 返回 null。可能原因：" + pathHint +
                               $"；上一次产物已保留，失败现场在 {stagingDir}");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            // 构建成功：用新产物整体替换旧目录
            CleanOutputDir(outDir);
            Directory.CreateDirectory(outDir);
            CopyDirectory(stagingDir, outDir);
            CleanOutputDir(stagingDir);

            // ── 5. 生成清单 + Catalog ────────────────────────────
            var builtNames = manifest.GetAllAssetBundles();
            var logicalNamesByBuiltFileName = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var baseName in logicalNamesByFileName)
            {
                var builtName = BundleFileNameUtility.ResolveBuiltFileName(baseName.Key, builtNames);
                logicalNamesByBuiltFileName.Add(builtName, baseName.Value);
            }

            var bundleEntries = new List<BundleManifestEntry>();
            foreach (var name in builtNames)
            {
                var sourceBundleName = logicalNamesByBuiltFileName.TryGetValue(name, out var mappedName)
                    ? mappedName
                    : name;
                var file = Path.Combine(outDir, name);
                bundleEntries.Add(new BundleManifestEntry
                {
                    name = name,
                    logicalName = BundleFileNameUtility.ForAssetBundle(sourceBundleName),
                    hash = manifest.GetAssetBundleHash(name).ToString(),
                    size = File.Exists(file) ? new FileInfo(file).Length : 0,
                    crc = File.Exists(file) ? Crc32(file) : 0,
                    sha256 = File.Exists(file) ? Nova.Framework.Assets.AssetBundleIntegrity.Sha256File(file) : null,
                    deps = (manifest.GetAllDependencies(name) ?? Array.Empty<string>())
                        .OrderBy(dependency => dependency, StringComparer.Ordinal).ToArray(),
                    assets = bundleAssets.TryGetValue(sourceBundleName, out var list)
                        ? list.OrderBy(asset => asset, StringComparer.Ordinal).ToArray()
                        : Array.Empty<string>(),
                    inFirstBundle = rules.firstBundle.Contains(sourceBundleName),
                });
            }

            bundleEntries.Sort((left, right) => StringComparer.Ordinal.Compare(left.name, right.name));

            var bundleManifest = new BundleManifest
            {
                version = rules.version,
                platform = platformName,
                generatedAt = DateTime.UtcNow.ToString("o"),
                bundles = bundleEntries.ToArray(),
            };

            File.WriteAllText(Path.Combine(outDir, ManifestName), JsonUtility.ToJson(bundleManifest, true));

            // Catalog：运行期 key → bundle → asset
            var catalog = new Nova.Framework.Assets.AssetBundleCatalog
            {
                contentVersion = rules.version,
                platform = platformName,
            };
            catalog.bundles = bundleEntries.Select(b => new Nova.Framework.Assets.AssetBundleCatalog.BundleDesc
            {
                name = b.name,
                logicalName = b.logicalName,
                deps = b.deps,
                hash = b.hash,
                size = b.size,
                crc = b.crc,
                sha256 = b.sha256,
            }).ToArray();

            catalog.assets = bundleAssets
                .SelectMany(kv => kv.Value.Select(asset => new Nova.Framework.Assets.AssetBundleCatalog.AssetDesc
                {
                    key = asset,
                    bundle = BundleFileNameUtility.ResolveBuiltFileName(
                        BundleFileNameUtility.ForAssetBundle(kv.Key), builtNames),
                    asset = asset,
                }))
                .OrderBy(asset => asset.key, StringComparer.Ordinal)
                .ToArray();

            File.WriteAllText(Path.Combine(outDir, CatalogName), catalog.ToJson(true));

            // ── 6. 增量 diff ─────────────────────────────────────
            var patch = BuildPatch(rules, platformName, bundleManifest);
            File.WriteAllText(Path.Combine(outDir, PatchName), JsonUtility.ToJson(patch, true));

            // ── 7. 资源产物输出 ──────────────────────────────────
            //
            // 项目约定：**资源不进 StreamingAssets，全部走 CDN**。
            // 因此这里不做任何内嵌，只生成 CDN 上传清单。
            // 若历史版本内嵌过首包，一并清理，避免"本地能跑、线上没资源"的假象。
            CleanStreamingAssets();

            var totalSize = bundleEntries.Sum(b => b.size);
            Debug.Log($"[Nova] SplitBuild OK platform={platformName} version={rules.version} " +
                      $"bundles={bundleEntries.Count} size={totalSize / 1024}KB " +
                      $"changed={patch.changed.Length} added={patch.added.Length} removed={patch.removed.Length} " +
                      $"out={outDir}");

            // CDN 上传清单：只列需要上传的文件，供 CI / 上传脚本消费
            WriteCdnUploadList(outDir, bundleEntries);

            AssetDatabase.Refresh();

            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        /// <summary>
        /// 把 staging 目录的产物整体复制到正式目录。
        /// 只复制文件，跳过 Unity 生成的 .manifest 以外的临时件由 BuildAssetBundles 自己保证。
        /// </summary>
        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);

            foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            {
                var rel = dir.Substring(source.Length).TrimStart('\\', '/');
                Directory.CreateDirectory(Path.Combine(destination, rel));
            }

            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var rel = file.Substring(source.Length).TrimStart('\\', '/');
                var target = Path.Combine(destination, rel);
                var parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Copy(file, target, true);
            }
        }

        /// <summary>
        /// 清空输出目录。
        ///
        /// 必须做：构建器只覆盖"本次产出的文件"，
        /// 上一版存在但本版已删除的包会残留在目录里。
        /// 上传脚本按目录整体上传时，会把这些废弃包也传到 CDN，
        /// 造成包体虚增且难以察觉。
        /// </summary>
        private static void CleanOutputDir(string outDir)
        {
            if (!Directory.Exists(outDir)) return;

            try
            {
                Directory.Delete(outDir, true);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Nova] 清理输出目录失败 {outDir}: {ex.Message}");
            }
        }

        /// <summary>
        /// 清理 StreamingAssets/AB 下的历史内嵌包。
        ///
        /// 为什么需要：早期版本会把首包塞进 StreamingAssets。
        /// 若不清理，Editor 会优先读本地旧包，导致"改了资源但看不到变化"。
        /// </summary>
        private static void CleanStreamingAssets()
        {
            var dir = Path.Combine(Application.dataPath, "StreamingAssets/AB");

            if (!Directory.Exists(dir)) return;

            var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
            var directories = Directory.GetDirectories(dir, "*", SearchOption.AllDirectories)
                .OrderByDescending(path => path.Length)
                .ToArray();

            if (files.Length == 0 && directories.Length == 0) return;

            foreach (var file in files)
            {
                try { File.Delete(file); }
                catch (Exception ex) { Debug.LogWarning($"[Nova] 清理失败 {file}: {ex.Message}"); }
            }

            foreach (var directory in directories)
            {
                try { Directory.Delete(directory, false); }
                catch (Exception ex) { Debug.LogWarning($"[Nova] 清理目录失败 {directory}: {ex.Message}"); }
            }

            Debug.Log($"[Nova] 已递归清理 StreamingAssets/AB 下 {files.Length} 个历史内嵌文件和 {directories.Length} 个目录（资源全部走 CDN）");
        }

        /// <summary>
        /// 生成 CDN 上传清单。
        ///
        /// 产物：{outDir}/cdn-upload.txt，每行一个相对路径（相对 outDir）。
        /// 上传脚本（ossutil / aws s3 / 自研）直接读清单即可，
        /// 不需要猜"哪些文件要传"。
        /// </summary>
        private static void WriteCdnUploadList(string outDir, List<BundleManifestEntry> bundles)
        {
            var lines = new List<string>();

            foreach (var b in bundles) lines.Add(b.name);

            // 客户端靠这三个文件发现资源
            lines.Add(ManifestName);
            lines.Add(CatalogName);
            lines.Add(PatchName);

            lines.Sort(StringComparer.Ordinal);

            File.WriteAllLines(Path.Combine(outDir, "cdn-upload.txt"), lines);

            var totalBytes = bundles.Sum(b => b.size);

            Debug.Log($"[Nova] CDN 上传清单：{lines.Count} 个文件，" +
                      $"合计 {totalBytes / 1024}KB → {Path.Combine(outDir, "cdn-upload.txt")}");
        }

        // ────────────────────────────────────────────────────────

        private static List<string> CollectAssets(BundleRule rule)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);

            foreach (var dir in rule.include)
            {
                if (!Directory.Exists(dir)) continue;

                foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    var normalized = file.Replace('\\', '/');

                    if (rule.extensions != null && rule.extensions.Length > 0)
                    {
                        var ext = Path.GetExtension(normalized);
                        if (!rule.extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)))
                            continue;
                    }

                    // 跳过 Unity 元数据与目录占位
                    if (!IsBundleable(normalized)) continue;

                    result.Add(normalized);
                }
            }

            foreach (var extra in rule.extra ?? Array.Empty<string>())
                if (File.Exists(extra)) result.Add(extra);

            var list = result.ToList();

            // 大图规则：按纹理尺寸筛选（宽或高 ≥ minSize）。
            // 用尺寸而不是文件清单，新加的大图自动纳入，不会漏。
            if (rule.minSize > 0) list = FilterByMinSize(list, rule.minSize);

            return list;
        }

        /// <summary>按纹理尺寸下限筛选，只保留宽或高 ≥ minSize 的贴图。</summary>
        private static List<string> FilterByMinSize(List<string> assets, int minSize)
        {
            var result = new List<string>();

            foreach (var path in assets)
            {
                var ext = Path.GetExtension(path).ToLowerInvariant();

                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".tga")
                {
                    // 非图片资源不参与尺寸筛选
                    result.Add(path);
                    continue;
                }

                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);

                if (texture == null)
                {
                    Debug.LogWarning($"[Nova] 无法读取纹理尺寸，跳过：{path}");
                    continue;
                }

                if (texture.width >= minSize || texture.height >= minSize) result.Add(path);
            }

            return result;
        }

        /// <summary>把资源路径转为安全的包名片段（去掉扩展名与非法字符）。</summary>
        private static string MakeSafeName(string assetPath)
        {
            var name = Path.GetFileNameWithoutExtension(assetPath).ToLowerInvariant();

            var sb = new System.Text.StringBuilder(name.Length);

            foreach (var c in name)
            {
                if (char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
                else sb.Append('_');
            }

            return sb.ToString();
        }

        /// <summary>
        /// 按文件大小把资源分片，每片不超过 maxSizeKB。
        /// 用于把大量大图均匀分布到多个包，避免单包过大导致更新粒度粗。
        /// </summary>
        private static List<List<string>> SplitBySize(List<string> assets, int maxSizeKB)
        {
            var limitBytes = (long)maxSizeKB * 1024;
            var result = new List<List<string>>();

            var current = new List<string>();
            long currentBytes = 0;

            // 按大小降序，尽量填满每个包（首次适配）
            var ordered = assets
                .Select(a => new { Path = a, Size = new FileInfo(a).Length })
                .OrderByDescending(x => x.Size)
                .ToList();

            foreach (var item in ordered)
            {
                if (current.Count > 0 && currentBytes + item.Size > limitBytes)
                {
                    result.Add(current);
                    current = new List<string>();
                    currentBytes = 0;
                }

                current.Add(item.Path);
                currentBytes += item.Size;
            }

            if (current.Count > 0) result.Add(current);

            return result;
        }

        private static readonly HashSet<string> NonBundleExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".js", ".jslib", ".dll", ".asmdef", ".asmref", ".dot", ".md", ".unity", ".meta",
        };

        /// <summary>这些目录下的资源不参与打包（脚本、编辑器、生成物）。</summary>
        private static readonly string[] NonBundleFolders =
        {
            "/Editor/", "/Resources/", "/StreamingAssets/", "/Generated/",
            "/Nova/Docs/", "/Nova/Knowledge/", "/Nova/Specs/",
        };

        private static bool IsBundleable(string path)
        {
            var ext = Path.GetExtension(path);
            if (NonBundleExtensions.Contains(ext)) return false;
            if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) return false;

            var normalized = path.Replace('\\', '/');
            var isGeneratedRuntimeAtlas =
                ext.Equals(".spriteatlas", StringComparison.OrdinalIgnoreCase) &&
                normalized.IndexOf("/Nova/Generated/Atlases/", StringComparison.OrdinalIgnoreCase) >= 0;

            foreach (var folder in NonBundleFolders)
                if (!isGeneratedRuntimeAtlas && normalized.Contains(folder)) return false;

            return true;
        }

        /// <summary>
        /// 找出被多个 Bundle 引用、但自身未分配的资源，抽到共享包。
        /// 这是控制包体膨胀的关键：不抽，Unity 会把同一资源复制进每个引用它的包。
        /// </summary>
        private static Dictionary<string, string> ExtractSharedAssets(
            Dictionary<string, List<string>> bundleAssets,
            Dictionary<string, string> assetToBundle)
        {
            // 未分配资源 → 引用它的 Bundle 集合
            var refCount = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

            foreach (var kv in bundleAssets)
            {
                foreach (var asset in kv.Value)
                {
                    foreach (var dep in AssetDatabase.GetDependencies(asset, true))
                    {
                        if (assetToBundle.ContainsKey(dep)) continue;
                        if (dep == asset) continue;
                        if (!IsBundleable(dep)) continue;

                        if (!refCount.TryGetValue(dep, out var set))
                        {
                            set = new HashSet<string>(StringComparer.Ordinal);
                            refCount[dep] = set;
                        }
                        set.Add(kv.Key);
                    }
                }
            }

            var result = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var kv in refCount)
            {
                if (kv.Value.Count < 2) continue;

                // 按扩展名归组，避免所有共享资源挤进一个巨包。
                var group = SharedGroupName(kv.Key);
                result[kv.Key] = group;
            }

            if (result.Count > 0)
            {
                var summary = result.GroupBy(r => r.Value)
                    .Select(g => $"{g.Key}={g.Count()}")
                    .ToArray();

                Debug.Log($"[Nova] 冗余抽取：{result.Count} 个共享资源 → {string.Join(", ", summary)}");
            }

            return result;
        }

        private static string SharedGroupName(string asset)
        {
            var ext = Path.GetExtension(asset).ToLowerInvariant().TrimStart('.');

            switch (ext)
            {
                case "png":
                case "jpg":
                case "jpeg":
                case "tga":
                case "psd":
                    return "shared_texture";
                case "mat":
                    return "shared_material";
                case "shader":
                case "shadergraph":
                    return "shared_shader";
                case "anim":
                case "controller":
                    return "shared_animation";
                case "asset":
                    return "shared_asset";
                case "prefab":
                    return "shared_prefab";
                default:
                    return "shared_misc";
            }
        }

        private static BundlePatch BuildPatch(BundleRuleSet rules, string platform, BundleManifest current)
        {
            var patch = new BundlePatch
            {
                version = rules.version,
                platform = platform,
                baseVersion = null,
                changed = Array.Empty<string>(),
                added = current.bundles.Select(b => b.name).ToArray(),
                removed = Array.Empty<string>(),
                totalBytes = current.bundles.Sum(b => b.size),
            };

            // 找同平台上一个版本清单
            var platformDir = Path.Combine(rules.outputRoot, platform);
            if (!Directory.Exists(platformDir)) return patch;

            var previous = Directory.GetDirectories(platformDir)
                .Select(d => new { Dir = d, Version = Path.GetFileName(d) })
                .Where(x => x.Version != rules.version)
                .OrderByDescending(x => x.Version, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            if (previous == null) return patch;

            var prevManifestPath = Path.Combine(previous.Dir, ManifestName);
            if (!File.Exists(prevManifestPath)) return patch;

            BundleManifest prev;
            try { prev = JsonUtility.FromJson<BundleManifest>(File.ReadAllText(prevManifestPath)); }
            catch { return patch; }

            if (prev == null) return patch;

            var prevMap = prev.bundles.ToDictionary(b => b.name, b => b.hash, StringComparer.Ordinal);
            var curMap = current.bundles.ToDictionary(b => b.name, b => b.hash, StringComparer.Ordinal);

            var changed = new List<string>();
            var added = new List<string>();

            foreach (var kv in curMap)
            {
                if (!prevMap.TryGetValue(kv.Key, out var oldHash)) added.Add(kv.Key);
                else if (oldHash != kv.Value) changed.Add(kv.Key);
            }

            var removed = prevMap.Keys.Where(k => !curMap.ContainsKey(k)).ToList();

            patch.baseVersion = previous.Version;
            patch.changed = changed.ToArray();
            patch.added = added.ToArray();
            patch.removed = removed.ToArray();
            patch.totalBytes = current.bundles
                .Where(b => changed.Contains(b.name) || added.Contains(b.name))
                .Sum(b => b.size);

            return patch;
        }

        private static uint Crc32(string path)
            => Nova.Framework.Assets.AssetBundleIntegrity.Crc32File(path);
    }

    // ── 清单数据结构 ─────────────────────────────────────────

    [Serializable]
    public sealed class BundleManifest
    {
        public int schemaVersion = 1;
        public string version;
        public string platform;
        public string generatedAt;
        public BundleManifestEntry[] bundles = Array.Empty<BundleManifestEntry>();
    }

    [Serializable]
    public sealed class BundleManifestEntry
    {
        public string name;
        public string logicalName;
        public string hash;
        public long size;
        public uint crc;
        public string sha256;
        public string[] deps = Array.Empty<string>();
        public string[] assets = Array.Empty<string>();
        public bool inFirstBundle;
    }

    [Serializable]
    public sealed class BundlePatch
    {
        public string version;
        public string platform;
        public string baseVersion;
        public string[] changed = Array.Empty<string>();
        public string[] added = Array.Empty<string>();
        public string[] removed = Array.Empty<string>();
        public long totalBytes;
    }
}
#endif




