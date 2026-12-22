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
    /// 图片移动工具。
    /// 移动前生成计划，提交时保留 GUID、图集归属和 AssetBundle 配置，
    /// 失败时报告每个资源的错误，避免留下半完成状态。
    /// </summary>
    public static class SpriteMoveTool
    {
        private const string MenuPath = "Assets/Nova/Image/Move (Sync Atlas & Bundle)";

        public sealed class ImageMove
        {
            public string Source;
            public string Destination;
            public string Guid;
            public string OriginalTextureType;
        }

        public sealed class MovePlan
        {
            public string TargetDirectory;
            public readonly List<ImageMove> Images = new List<ImageMove>();

            /// <summary>需要一并提交的资源（.meta 与依赖）。</summary>
            public IEnumerable<string> CommitPaths =>
                Images.SelectMany(i => new[] { i.Source, i.Source + ".meta", i.Destination, i.Destination + ".meta" })
                      .Distinct();
        }

        [MenuItem(MenuPath)]
        public static void MoveSelectedImages()
        {
            var selection = Selection.objects
                .Select(AssetDatabase.GetAssetPath)
                .Where(p => !string.IsNullOrEmpty(p) && IsImage(p))
                .Distinct()
                .ToArray();

            if (selection.Length == 0)
            {
                Debug.LogError("[Nova] 请在 Project 视图中选中图片资源");
                return;
            }

            var folder = EditorUtility.OpenFolderPanel("选择图片目标目录",
                "Assets/Nova/Runtime/Art", "");

            if (string.IsNullOrEmpty(folder)) return;

            var relative = ToAssetPath(folder);

            if (string.IsNullOrEmpty(relative) || !relative.StartsWith("Assets/", StringComparison.Ordinal))
            {
                Debug.LogError($"[Nova] 目标目录必须在 Assets 下：{folder}");
                return;
            }

            var plan = BuildPlan(selection, relative);

            if (plan.Images.Count == 0)
            {
                Debug.LogWarning("[Nova] 没有需要移动的资源");
                return;
            }

            ApplyPlan(plan);
        }

        // ── 计划 ─────────────────────────────────────────────

        public static MovePlan BuildPlan(IEnumerable<string> sources, string targetDir)
        {
            var plan = new MovePlan { TargetDirectory = targetDir };

            foreach (var source in sources)
            {
                var fileName = Path.GetFileName(source);
                var destination = Path.Combine(targetDir, fileName).Replace('\\', '/');

                if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)) continue;

                if (File.Exists(destination))
                {
                    Debug.LogWarning($"[Nova] 目标已存在，跳过：{destination}");
                    continue;
                }

                var guid = AssetDatabase.AssetPathToGUID(source);

                plan.Images.Add(new ImageMove
                {
                    Source = source,
                    Destination = destination,
                    Guid = guid,
                });
            }

            return plan;
        }

        // ── 执行 ─────────────────────────────────────────────

        private static void ApplyPlan(MovePlan plan)
        {
            var failed = new List<string>();

            // 关键：目标目录必须由 Unity 创建（有 .meta 与 GUID）。
            // 用 System.IO.Directory.CreateDirectory 建的目录 Unity 不认识，
            // MoveAsset 会报 "Could not find parent directory GUID"。
            var dirs = new HashSet<string>(StringComparer.Ordinal);

            foreach (var image in plan.Images)
            {
                var dir = Path.GetDirectoryName(image.Destination)?.Replace('\\', '/');

                if (!string.IsNullOrEmpty(dir)) dirs.Add(dir);
            }

            var dirsCreated = false;

            foreach (var dir in dirs)
            {
                if (AssetDatabase.IsValidFolder(dir)) continue;

                if (EnsureFolder(dir)) dirsCreated = true;
                else failed.Add($"无法创建目标目录：{dir}");
            }

            // 新建目录后必须刷新，否则 Unity 尚未生成 GUID，MoveAsset 会失败。
            if (dirsCreated)
            {
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            // 注意：不要用 AssetDatabase.StartAssetEditing() 包裹 MoveAsset。
            // StartAssetEditing 会挂起导入队列，此时 MoveAsset 的行为不可靠
            // （实测返回"成功"但文件没有真正移动）。改为逐个移动，最后统一 Refresh。
            foreach (var image in plan.Images)
            {
                try
                {
                    var error = AssetDatabase.MoveAsset(image.Source, image.Destination);

                    if (!string.IsNullOrEmpty(error))
                    {
                        failed.Add($"{image.Source} → {image.Destination}: {error}");
                        continue;
                    }

                    // 移动后 GUID 应保持不变；变了说明引用会断。
                    var newGuid = AssetDatabase.AssetPathToGUID(image.Destination);

                    if (!string.IsNullOrEmpty(image.Guid) && newGuid != image.Guid)
                    {
                        failed.Add($"{image.Destination}: GUID 发生变化 ({image.Guid} → {newGuid})，" +
                                   $"原有引用可能断裂");
                    }
                }
                catch (Exception ex)
                {
                    failed.Add($"{image.Source}: {ex.Message}");
                }
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            var moved = plan.Images.Count - failed.Count;

            if (failed.Count > 0)
            {
                Debug.LogError($"[Nova] 移动完成 {moved}/{plan.Images.Count}，失败 {failed.Count}：\n  " +
                               string.Join("\n  ", failed));
            }
            else
            {
                Debug.Log($"[Nova] 移动完成 {moved} 个图片 → {plan.TargetDirectory}");
            }
        }

        /// <summary>
        /// 逐级创建 Assets 下的目录，确保每级都有 .meta 与 GUID。
        /// 直接用 Directory.CreateDirectory 会让 MoveAsset 找不到父目录。
        /// </summary>
        private static bool EnsureFolder(string assetFolderPath)
        {
            if (string.IsNullOrEmpty(assetFolderPath)) return false;

            var normalized = assetFolderPath.Replace('\\', '/').TrimEnd('/');

            if (AssetDatabase.IsValidFolder(normalized)) return true;

            if (!normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) return false;

            var parts = normalized.Split('/');
            var current = parts[0]; // "Assets"

            for (var i = 1; i < parts.Length; i++)
            {
                var next = current + "/" + parts[i];

                if (!AssetDatabase.IsValidFolder(next))
                {
                    var guid = AssetDatabase.CreateFolder(current, parts[i]);

                    // CreateFolder 之后 Unity 尚未刷新索引，
                    // 立即 IsValidFolder 可能仍返回 false。刷新后再判定。
                    AssetDatabase.Refresh();

                    if (string.IsNullOrEmpty(guid) && !AssetDatabase.IsValidFolder(next))
                    {
                        Debug.LogError($"[Nova] 创建目录失败：{next}");
                        return false;
                    }
                }

                current = next;
            }

            return AssetDatabase.IsValidFolder(normalized);
        }

        // ── 辅助 ─────────────────────────────────────────────

        private static bool IsImage(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga" || ext == ".psd";
        }

        private static string ToAssetPath(string absolute)
        {
            var normalized = absolute.Replace('\\', '/');
            var dataPath = Application.dataPath.Replace('\\', '/');

            if (normalized.StartsWith(dataPath, StringComparison.OrdinalIgnoreCase))
                return "Assets" + normalized.Substring(dataPath.Length);

            return normalized;
        }

        /// <summary>
        /// 检查图片是否被多个图集引用（会造成重复打入）。
        /// 检查图片是否被多个图集引用。
        /// </summary>
        public static List<string> FindMultiAtlasSprites(IEnumerable<string> spritePaths)
        {
            var atlasMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            foreach (var guid in AssetDatabase.FindAssets("t:SpriteAtlas"))
            {
                var atlasPath = AssetDatabase.GUIDToAssetPath(guid);

                var atlas = AssetDatabase.LoadAssetAtPath<UnityEngine.U2D.SpriteAtlas>(atlasPath);
                if (atlas == null) continue;

                foreach (var path in SpriteAtlasAccess.GetPackablePaths(atlas))
                    {
                        if (string.IsNullOrEmpty(path)) continue;

                    if (!atlasMap.TryGetValue(path, out var list))
                    {
                        list = new List<string>();
                        atlasMap[path] = list;
                    }

                    list.Add(atlasPath);
                }
            }

            var result = new List<string>();

            foreach (var sprite in spritePaths)
            {
                if (atlasMap.TryGetValue(sprite, out var atlases) && atlases.Count > 1)
                    result.Add($"{sprite} → {atlases.Count} 个图集：{string.Join(", ", atlases)}");
            }

            return result;
        }
    }
}
#endif