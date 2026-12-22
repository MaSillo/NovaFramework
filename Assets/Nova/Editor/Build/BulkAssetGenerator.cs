#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 生成并发/限速测试用的体积素材：4 个各约 1.5MB 的二进制包。
    /// 数据不可压缩（随机），保证测的是真实网络吞吐。
    /// </summary>
    public static class BulkAssetGenerator
    {
        private const int SizeKb = 1500;

        [MenuItem("Nova/AssetBundle/Generate Bulk Assets (4x1.5MB)")]
        public static void Generate()
        {
            var seed = 12345u;

            foreach (var group in new[] { "A", "B", "C", "D" })
            {
                var dir = $"Assets/Bundles/Bulk/{group}";
                EnsureFolder(dir);

                var path = $"{dir}/bulk_{group.ToLowerInvariant()}.bytes";

                if (File.Exists(path) && new FileInfo(path).Length >= SizeKb * 1024)
                {
                    Debug.Log($"[Nova] {path} 已存在，跳过");
                    continue;
                }

                var data = new byte[SizeKb * 1024];
                for (var i = 0; i < data.Length; i++)
                {
                    seed = seed * 1664525u + 1013904223u;
                    data[i] = (byte)(seed >> 24);
                }

                File.WriteAllBytes(path, data);
                Debug.Log($"[Nova] wrote {path} ({data.Length} bytes)");
            }

            AssetDatabase.Refresh();
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;

            var parent = Path.GetDirectoryName(path).Replace('\\', '/');
            var name = Path.GetFileName(path);

            if (!AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, name);
        }
    }
}
#endif