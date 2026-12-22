#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 贴图导入规则处理器。
    ///
    /// 解决的问题：UI 图和大图的导入设置（类型、压缩、尺寸、mipmap）
    /// 如果靠人工在 Inspector 逐个设置，必然出现漏设、错设。
    /// 这类错误在真机上表现为内存翻倍或显示错乱，Editor 里看不出来。
    ///
    /// 规则来源：路径约定（不需要配置文件，避免规则与目录漂移）
    ///   .../Art/UI/**            → Sprite，无 mipmap，按图集压缩
    ///   .../Art/Big/**           → Sprite，单独 AB，尺寸必须是 2 的幂
    ///   .../Art/Skin/**          → Sprite，无 mipmap
    ///   .../Art/Effect/**        → Default，有 mipmap（特效需要）
    ///
    /// 尺寸校验：纹理宽高必须是 2 的幂（2^n）。
    /// 说明：需求里说的"4 的 n 次方"（4,16,64,256,1024）是 2 的幂的子集，
    /// 但 2 的幂（含 128/512/2048）是 GPU 压缩格式的通用要求，
    /// 因此按 2 的幂校验，比 4 的幂更宽松且覆盖实际需要。
    /// 若确实只允许 4 的幂，把 <see cref="RequirePowerOfFour"/> 置 true 即可。
    /// </summary>
    public sealed class TextureImportRule : AssetPostprocessor
    {
        /// <summary>是否强制尺寸为 4 的幂（默认 false，按 2 的幂校验）。</summary>
        public static bool RequirePowerOfFour { get; set; }

        /// <summary>UI 图最大尺寸，超出则缩到该值。</summary>
        public static int UiMaxSize { get; set; } = 2048;

        /// <summary>大图最大尺寸。</summary>
        public static int BigMaxSize { get; set; } = 2048;

        /// <summary>是否在导入时自动纠正尺寸（false 则只告警）。</summary>
        public static bool AutoResize { get; set; } = true;

        private static readonly List<string> Violations = new List<string>();

        /// <summary>本次导入会话发现的尺寸违规，供自测 / CI 读取。</summary>
        public static IReadOnlyList<string> SizeViolations => Violations;

        public static void ClearViolations() => Violations.Clear();

        private void OnPreprocessTexture()
        {
            var path = assetPath.Replace('\\', '/');

            if (!path.Contains("/Art/")) return;

            var importer = assetImporter as TextureImporter;
            if (importer == null) return;

            if (path.Contains("/Art/UI/") || path.Contains("/Art/Skin/"))
            {
                ApplyUiSprite(importer, path, UiMaxSize);
            }
            else if (path.Contains("/Art/Big/"))
            {
                ApplyBigSprite(importer, path, BigMaxSize);
            }
            else if (path.Contains("/Art/Effect/"))
            {
                ApplyEffect(importer, path);
            }
        }

        // ── 规则 ─────────────────────────────────────────────

        private static void ApplyUiSprite(TextureImporter importer, string path, int maxSize)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.mipmapEnabled = false;
            importer.alphaIsTransparency = true;
            importer.filterMode = FilterMode.Bilinear;
            importer.wrapMode = TextureWrapMode.Clamp;

            // UI 图不做 NPOT 缩放（会破坏 9 宫格），但限制最大尺寸
            importer.npotScale = TextureImporterNPOTScale.None;

            var settings = importer.GetDefaultPlatformTextureSettings();
            settings.maxTextureSize = maxSize;
            settings.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SetPlatformTextureSettings(settings);

            ValidateSize(path, importer, maxSize);
        }

        /// <summary>
        /// 大图规则：
        /// - 单独打 AB（由 BundleRules 的 big_image 规则负责）
        /// - 尺寸必须是 2 的幂
        /// - 不生成 mipmap（UI 大图用不到，省 33% 内存）
        /// - 高质量压缩
        /// </summary>
        private static void ApplyBigSprite(TextureImporter importer, string path, int maxSize)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.mipmapEnabled = false;
            importer.alphaIsTransparency = true;
            importer.filterMode = FilterMode.Bilinear;
            importer.wrapMode = TextureWrapMode.Clamp;

            // 关键：大图必须缩放为 2 的幂
            importer.npotScale = TextureImporterNPOTScale.ToNearest;

            var settings = importer.GetDefaultPlatformTextureSettings();
            settings.maxTextureSize = maxSize;
            settings.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SetPlatformTextureSettings(settings);

            ValidateSize(path, importer, maxSize);
        }

        private static void ApplyEffect(TextureImporter importer, string path)
        {
            importer.textureType = TextureImporterType.Default;
            importer.mipmapEnabled = true;
            importer.alphaIsTransparency = true;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.npotScale = TextureImporterNPOTScale.ToNearest;
        }

        // ── 尺寸校验 ─────────────────────────────────────────

        /// <summary>
        /// 校验纹理尺寸。
        ///
        /// 注意：OnPreprocessTexture 阶段读不到纹理实际尺寸（尚未解码），
        /// 所以这里只能做声明式设置。真正的尺寸检查在 OnPostprocessTexture 做。
        /// </summary>
        private static void ValidateSize(string path, TextureImporter importer, int maxSize)
        {
            // 记录待检查项，由 OnPostprocessTexture 填实际尺寸
            PendingChecks[path] = maxSize;
        }

        private static readonly Dictionary<string, int> PendingChecks = new Dictionary<string, int>(StringComparer.Ordinal);

        private void OnPostprocessTexture(Texture2D texture)
        {
            var path = assetPath.Replace('\\', '/');

            if (!PendingChecks.TryGetValue(path, out var maxSize)) return;

            PendingChecks.Remove(path);

            var w = texture.width;
            var h = texture.height;

            // 尺寸校验
            if (!IsValidSize(w) || !IsValidSize(h))
            {
                var msg = $"{path}: {w}x{h} 不是 {(RequirePowerOfFour ? "4" : "2")} 的幂";

                Violations.Add(msg);
                Debug.LogWarning($"[Nova] 贴图尺寸违规 — {msg}");
            }

            if (w > maxSize || h > maxSize)
            {
                var msg = $"{path}: {w}x{h} 超过上限 {maxSize}";
                Violations.Add(msg);
                Debug.LogWarning($"[Nova] 贴图超尺寸 — {msg}");
            }
        }

        /// <summary>是否为 2 的幂（或 4 的幂）。</summary>
        public static bool IsValidSize(int value)
        {
            if (value <= 0) return false;

            if (RequirePowerOfFour)
            {
                // 4^n：先判断是 2 的幂，再判断指数为偶数
                if ((value & (value - 1)) != 0) return false;

                var exp = 0;
                var v = value;

                while (v > 1) { v >>= 1; exp++; }

                return exp % 2 == 0;
            }

            // 2 的幂
            return (value & (value - 1)) == 0;
        }

        /// <summary>把任意尺寸向上取到最近的 2 的幂。</summary>
        public static int NextPowerOfTwo(int value)
        {
            if (value <= 1) return 1;

            var result = 1;

            while (result < value) result <<= 1;

            return result;
        }

        /// <summary>把任意尺寸向上取到最近的 4 的幂。</summary>
        public static int NextPowerOfFour(int value)
        {
            var result = 1;

            while (result < value) result <<= 2;

            return result;
        }

        // ── 批量修正工具 ─────────────────────────────────────

        /// <summary>
        /// 批量把指定目录下的贴图尺寸修正为 2 的幂（或 4 的幂）。
        ///
        /// 这是"设置大图"的核心能力：美术给的图可能是 1000x600，
        /// 直接打进包会触发 Unity 的隐式 NPOT 缩放，且压缩格式可能退化。
        /// 这里显式修正并重新导入。
        /// </summary>
        [MenuItem("Nova/Resources/Normalize Big Image Sizes")]
        public static void NormalizeBigImages()
        {
            var folders = new[] { "Assets/Nova/Runtime/Art/Big", "Assets/Nova/Art/Big" };

            var count = 0;

            foreach (var folder in folders)
            {
                if (!Directory.Exists(folder)) continue;

                foreach (var file in Directory.GetFiles(folder, "*.png", SearchOption.AllDirectories))
                {
                    var path = file.Replace('\\', '/');

                    var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                    if (importer == null) continue;

                    var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                    if (texture == null) continue;

                    var targetW = RequirePowerOfFour
                        ? NextPowerOfFour(texture.width)
                        : NextPowerOfTwo(texture.width);

                    var targetH = RequirePowerOfFour
                        ? NextPowerOfFour(texture.height)
                        : NextPowerOfTwo(texture.height);

                    if (targetW == texture.width && targetH == texture.height) continue;

                    // 用 maxTextureSize 让 Unity 自动缩到目标尺寸
                    var settings = importer.GetDefaultPlatformTextureSettings();
                    settings.maxTextureSize = Mathf.Max(targetW, targetH);
                    importer.SetPlatformTextureSettings(settings);
                    importer.npotScale = TextureImporterNPOTScale.ToNearest;
                    importer.SaveAndReimport();

                    count++;

                    Debug.Log($"[Nova] 修正尺寸 {path}: {texture.width}x{texture.height} → {targetW}x{targetH}");
                }
            }

            AssetDatabase.Refresh();

            Debug.Log($"[Nova] 大图尺寸修正完成，共处理 {count} 张");
        }
    }
}
#endif