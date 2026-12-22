#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.U2D;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 图集规则。
    ///
    /// 使用声明式 JSON 规则描述目录、格式、尺寸和筛选条件，
    /// 使图集构建可以重复执行并纳入 CI。
    /// </summary>
    [Serializable]
    public sealed class AtlasRule
    {
        /// <summary>图集名（同时作为输出文件名）。</summary>
        public string name;

        /// <summary>参与合图的源目录（相对 Assets）。</summary>
        public string[] folders = Array.Empty<string>();

        /// <summary>打包时的最大图集尺寸。</summary>
        public int maxSize = 2048;

        /// <summary>是否允许旋转。</summary>
        public bool allowRotation = false;

        /// <summary>是否开启 Tight Packing（非矩形裁剪）。</summary>
        public bool tightPacking = true;

        /// <summary>压缩质量 0-100。</summary>
        public int quality = 50;

        /// <summary>筛选：只收文件名匹配该模式的文件（空则全收）。</summary>
        public string namePattern = "";
    }

    [Serializable]
    public sealed class AtlasRuleSet
    {
        public AtlasRule[] atlases = Array.Empty<AtlasRule>();
    }

    /// <summary>
    /// 图集构建器。按规则创建或更新 SpriteAtlas，并用 MD5 指纹跳过未变化的输入。
    /// 通知和外部流程编排由调用方负责。
    /// </summary>
    public static class SpriteAtlasBuilder
    {
        public const string AtlasOutputDir = "Assets/Nova/Generated/Atlases";
        public const string HashFile = "Assets/Nova/Generated/AtlasHashes.txt";
        public const string DefaultRulePath = "Assets/Nova/Config/AtlasRules.json";

        [MenuItem("Nova/Resources/Build Sprite Atlases")]
        public static void BuildAllFromDefault()
        {
            var rules = LoadRules(DefaultRulePath);

            if (rules == null || rules.atlases.Length == 0)
            {
                Debug.LogError($"[Nova] 未找到图集规则：{DefaultRulePath}");
                return;
            }

            BuildAll(rules);
        }

        public static AtlasRuleSet LoadRules(string path)
        {
            if (!File.Exists(path)) return null;

            try
            {
                return JsonUtility.FromJson<AtlasRuleSet>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Debug.LogError($"[Nova] 规则解析失败 {path}: {ex.Message}");
                return null;
            }
        }

        public static void BuildAll(AtlasRuleSet rules)
        {
            Directory.CreateDirectory(AtlasOutputDir);

            var report = new AtlasBuildReport();

            foreach (var rule in rules.atlases)
            {
                if (string.IsNullOrEmpty(rule.name))
                {
                    Debug.LogWarning("[Nova] 跳过无名图集规则");
                    continue;
                }

                BuildOne(rule, report);
            }

            WriteHashes(report);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log($"[Nova] 图集构建完成：{report.Built.Count} 构建，{report.Skipped.Count} 跳过，{report.Empty.Count} 空集");

            foreach (var line in report.Lines)
                Debug.Log("  " + line);
        }

        // ── 单个图集 ─────────────────────────────────────────

        private static void BuildOne(AtlasRule rule, AtlasBuildReport report)
        {
            var sources = CollectSprites(rule);

            if (sources.Count == 0)
            {
                report.Empty.Add(rule.name);
                report.Lines.Add($"[空] {rule.name} — 没有匹配的精灵");
                return;
            }

            var sourceHash = ComputeSourceHash(sources);

            if (IsUnchanged(rule.name, sourceHash))
            {
                report.Skipped.Add(rule.name);
                report.Lines.Add($"[跳过] {rule.name} — 源资源未变化 ({sources.Count} 张)");
                return;
            }

            var atlasPath = $"{AtlasOutputDir}/{rule.name}.spriteatlas";

            var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(atlasPath);

            if (atlas == null)
            {
                atlas = new SpriteAtlas();
                AssetDatabase.CreateAsset(atlas, atlasPath);
            }

            ConfigurePacking(atlas, rule, sources);

            EditorUtility.SetDirty(atlas);

            report.Built.Add(rule.name);
            report.Hashes[rule.name] = sourceHash;
            report.Lines.Add($"[构建] {rule.name} — {sources.Count} 张 → {atlasPath}");
        }

        private static void ConfigurePacking(SpriteAtlas atlas, AtlasRule rule, List<string> sources)
        {
            var packing = atlas.GetPackingSettings();
            packing.enableRotation = rule.allowRotation;
            packing.enableTightPacking = rule.tightPacking;
            atlas.SetPackingSettings(packing);

            var texture = atlas.GetTextureSettings();
            texture.readable = false;
            texture.generateMipMaps = false;
            texture.sRGB = true;
            atlas.SetTextureSettings(texture);

            var platform = atlas.GetPlatformSettings("DefaultTexturePlatform");
            platform.maxTextureSize = rule.maxSize;
            platform.compressionQuality = rule.quality;
            atlas.SetPlatformSettings(platform);

            // 重建 source 列表。
            // ResetPackables 是幂等增量操作（已在图集里的不重复 Add），
            // 所以不需要"先清空再添加"两步：直接传目标集合即可。
            var objects = new List<UnityEngine.Object>(sources.Count);

            foreach (var source in sources)
            {
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(source);

                if (tex != null) objects.Add(tex);
            }

            SpriteAtlasAccess.ResetPackables(atlas, objects);

            // Add/Remove 需要 Save + Refresh 才真正落盘并可被 GetDependencies 读到
            EditorUtility.SetDirty(atlas);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        private static List<string> CollectSprites(AtlasRule rule)
        {
            var result = new List<string>();

            foreach (var folder in rule.folders ?? Array.Empty<string>())
            {
                if (!Directory.Exists(folder)) continue;

                foreach (var file in Directory.GetFiles(folder, "*.png", SearchOption.AllDirectories))
                {
                    var normalized = file.Replace('\\', '/');

                    if (!string.IsNullOrEmpty(rule.namePattern) &&
                        normalized.IndexOf(rule.namePattern, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    result.Add(normalized);
                }
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        // ── MD5 差分 ─────────────────────────────────────────

        /// <summary>
        /// 源资源指纹：按资源路径和文件大小列表计算 MD5。
        ///
        /// 此指纹不读取文件内容。同路径、同大小的内容替换无法识别，
        /// 如需强制重建，请清空图集哈希缓存。
        /// </summary>
        private static string ComputeSourceHash(List<string> sources)
        {
            using var md5 = MD5.Create();
            var sb = new StringBuilder();

            foreach (var path in sources)
            {
                var info = new FileInfo(path);
                sb.Append(path).Append('|').Append(info.Length).Append('\n');
            }

            var bytes = Encoding.UTF8.GetBytes(sb.ToString());
            var hash = md5.ComputeHash(bytes);

            return ToHex(hash);
        }

        private static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);

            foreach (var b in bytes) sb.Append(b.ToString("x2"));

            return sb.ToString();
        }

        private static Dictionary<string, string> _hashCache;

        private static bool IsUnchanged(string atlasName, string hash)
        {
            if (_hashCache == null) _hashCache = LoadHashes();

            return _hashCache.TryGetValue(atlasName, out var existing) && existing == hash;
        }

        private static Dictionary<string, string> LoadHashes()
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);

            if (!File.Exists(HashFile)) return result;

            foreach (var line in File.ReadAllLines(HashFile))
            {
                var parts = line.Split('\t');
                if (parts.Length == 2) result[parts[0]] = parts[1];
            }

            return result;
        }

        private static void WriteHashes(AtlasBuildReport report)
        {
            _hashCache ??= LoadHashes();

            foreach (var kv in report.Hashes) _hashCache[kv.Key] = kv.Value;

            var sb = new StringBuilder();

            foreach (var kv in _hashCache.OrderBy(k => k.Key, StringComparer.Ordinal))
                sb.Append(kv.Key).Append('\t').Append(kv.Value).Append('\n');

            Directory.CreateDirectory(Path.GetDirectoryName(HashFile) ?? "Assets/Nova/Generated");
            File.WriteAllText(HashFile, sb.ToString());
        }

        /// <summary>清空哈希缓存，强制下次全量重建。</summary>
        [MenuItem("Nova/Resources/Clear Atlas Hash Cache")]
        public static void ClearHashCache()
        {
            if (File.Exists(HashFile)) File.Delete(HashFile);

            _hashCache = null;
            Debug.Log("[Nova] 图集哈希缓存已清空，下次构建将全量重建");
        }

        private sealed class AtlasBuildReport
        {
            public readonly List<string> Built = new List<string>();
            public readonly List<string> Skipped = new List<string>();
            public readonly List<string> Empty = new List<string>();
            public readonly List<string> Lines = new List<string>();
            public readonly Dictionary<string, string> Hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
#endif
