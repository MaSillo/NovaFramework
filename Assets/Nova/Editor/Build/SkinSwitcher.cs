#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Editor.Build
{
    /// <summary>
    /// UI 换肤工具。
    /// 一套 UI Prefab 可以通过规则表切换多套皮肤，批量替换 Image.sprite。
    ///
    /// 命名约定：皮肤资源放在 Assets/Nova/Art/Skin/{皮肤名}/ 下，
    /// 文件名与逻辑名一致（如 btn_ok.png）。
    /// </summary>
    public static class SkinSwitcher
    {
        public const string SkinRoot = "Assets/Nova/Art/Skin";
        public const string SkinConfigPath = "Assets/Nova/Config/Skins.json";

        [Serializable]
        public sealed class SkinDefinition
        {
            /// <summary>皮肤标识。</summary>
            public string id;

            /// <summary>显示名。</summary>
            public string displayName;

            /// <summary>该皮肤的根目录（相对 Assets）。</summary>
            public string root;
        }

        [Serializable]
        public sealed class SkinConfig
        {
            public SkinDefinition[] skins = Array.Empty<SkinDefinition>();
        }

        /// <summary>换肤结果。</summary>
        public sealed class SwitchResult
        {
            public int PrefabsScanned;
            public int ImagesReplaced;
            public int Missing;
            public readonly List<string> Details = new List<string>();
        }

        [MenuItem("Nova/Resources/Switch UI Skin...")]
        public static void SwitchSkinMenu()
        {
            var config = LoadConfig();

            if (config == null || config.skins.Length == 0)
            {
                Debug.LogError($"[Nova] 皮肤配置不存在或为空：{SkinConfigPath}");
                return;
            }

            var menu = new GenericMenu();

            foreach (var skin in config.skins)
            {
                menu.AddItem(new GUIContent(skin.displayName ?? skin.id), false,
                    () => SwitchSkin(skin.id, config));
            }

            menu.ShowAsContext();
        }

        public static SkinConfig LoadConfig()
        {
            if (!File.Exists(SkinConfigPath)) return null;

            try
            {
                return JsonUtility.FromJson<SkinConfig>(File.ReadAllText(SkinConfigPath));
            }
            catch (Exception ex)
            {
                Debug.LogError($"[Nova] 皮肤配置解析失败：{ex.Message}");
                return null;
            }
        }

        /// <summary>切换到指定皮肤（替换选中 Prefab 或整个 UI 目录下的 Prefab）。</summary>
        public static SwitchResult SwitchSkin(string skinId, SkinConfig config)
        {
            var result = new SwitchResult();

            var skin = config?.skins?.FirstOrDefault(s => s.id == skinId);

            if (skin == null)
            {
                Debug.LogError($"[Nova] 未找到皮肤：{skinId}");
                return result;
            }

            // 建立 逻辑名 → 皮肤资源 的映射
            var skinAssets = IndexSkinAssets(skin.root);

            if (skinAssets.Count == 0)
            {
                Debug.LogError($"[Nova] 皮肤目录为空：{skin.root}");
                return result;
            }

            var prefabs = GetTargetPrefabs();

            foreach (var prefabPath in prefabs)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);

                if (prefab == null) continue;

                result.PrefabsScanned++;

                var modified = false;

                foreach (var image in prefab.GetComponentsInChildren<Image>(true))
                {
                    if (image == null || image.sprite == null) continue;

                    var logicalName = image.sprite.name;

                    if (!skinAssets.TryGetValue(logicalName, out var skinSpritePath))
                    {
                        result.Missing++;
                        continue;
                    }

                    var newSprite = LoadSprite(skinSpritePath);

                    if (newSprite == null) continue;

                    image.sprite = newSprite;
                    result.ImagesReplaced++;
                    modified = true;
                }

                if (!modified) continue;

                EditorUtility.SetDirty(prefab);
                result.Details.Add(prefabPath);
            }

            AssetDatabase.SaveAssets();

            Debug.Log($"[Nova] 换肤完成：皮肤 {skinId}，扫描 {result.PrefabsScanned} 个 Prefab，" +
                      $"替换 {result.ImagesReplaced} 张图，未匹配 {result.Missing} 张");

            foreach (var d in result.Details) Debug.Log("  " + d);

            return result;
        }

        private static Dictionary<string, string> IndexSkinAssets(string skinRoot)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);

            if (!Directory.Exists(skinRoot)) return map;

            foreach (var file in Directory.GetFiles(skinRoot, "*.png", SearchOption.AllDirectories))
            {
                var normalized = file.Replace('\\', '/');
                var name = Path.GetFileNameWithoutExtension(normalized);

                if (!map.ContainsKey(name)) map[name] = normalized;
            }

            return map;
        }

        private static Sprite LoadSprite(string path)
        {
            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);

            if (sprite != null) return sprite;

            // PNG 默认导入类型可能不是 Sprite，退回取第一个子资源
            var assets = AssetDatabase.LoadAllAssetsAtPath(path);

            foreach (var asset in assets)
                if (asset is Sprite s) return s;

            return null;
        }

        private static List<string> GetTargetPrefabs()
        {
            var result = new List<string>();

            // 优先：选中的 Prefab
            var selected = Selection.GetFiltered<GameObject>(SelectionMode.Assets);

            if (selected.Length > 0)
            {
                foreach (var go in selected)
                {
                    var path = AssetDatabase.GetAssetPath(go);

                    if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                        result.Add(path);
                }

                return result;
            }

            // 否则：整个 UI 目录
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Nova" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);

                if (path.Contains("/UI/") || path.Contains("ui")) result.Add(path);
            }

            return result;
        }

        /// <summary>
        /// 检查皮肤完整性：每个皮肤是否覆盖了基础皮肤的所有逻辑名。
        /// 检查每个皮肤是否覆盖基础皮肤的全部逻辑资源。
        /// </summary>
        [MenuItem("Nova/Resources/Validate Skin Coverage")]
        public static void ValidateCoverage()
        {
            var config = LoadConfig();

            if (config == null || config.skins.Length < 2)
            {
                Debug.LogWarning("[Nova] 至少需要两套皮肤才能比对覆盖率");
                return;
            }

            var baseline = IndexSkinAssets(config.skins[0].root);
            var sb = new StringBuilder();
            var problems = 0;

            sb.AppendLine($"[Nova] 皮肤覆盖率检查（基准：{config.skins[0].id}，{baseline.Count} 个资源）");

            foreach (var skin in config.skins.Skip(1))
            {
                var target = IndexSkinAssets(skin.root);
                var missing = baseline.Keys.Where(k => !target.ContainsKey(k)).ToList();

                if (missing.Count == 0)
                {
                    sb.AppendLine($"  ✓ {skin.id} — 完整覆盖");
                    continue;
                }

                problems++;
                sb.AppendLine($"  ✗ {skin.id} — 缺 {missing.Count} 个：{string.Join(", ", missing.Take(20))}");
            }

            if (problems > 0) Debug.LogWarning(sb.ToString());
            else Debug.Log(sb.ToString());
        }
    }
}
#endif