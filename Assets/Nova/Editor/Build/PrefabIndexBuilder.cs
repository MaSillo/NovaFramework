#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 收集所有 Prefab 的节点路径，写成生成器可读的索引文件。
    ///
    /// 输出：Assets/Nova/Generated/PrefabIndex.novaprefabs
    /// 格式：每行 "PrefabName.prefab\t路径1|路径2|路径3"
    /// 由 AssetDatabase 解析，保证与实际资源一致。
    /// </summary>
    public static class PrefabIndexBuilder
    {
        public const string OutputDir = "Assets/Nova/Generated";
        public const string OutputFile = OutputDir + "/PrefabIndex.novaprefabs";

        [MenuItem("Nova/UI/Rebuild Prefab Index")]
        public static void Rebuild()
        {
            Directory.CreateDirectory(OutputDir);

            var sb = new StringBuilder();
            var prefabs = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" });

            var total = 0;

            foreach (var guid in prefabs)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;
                if (!path.StartsWith("Assets/Bundles")) continue;

                var nodePaths = CollectNodePaths(path);
                if (nodePaths.Count == 0) continue;

                var fileName = Path.GetFileName(path);

                sb.Append(fileName).Append('\t')
                  .Append(string.Join("|", nodePaths))
                  .Append('\n');

                total++;
            }

            File.WriteAllText(OutputFile, sb.ToString());
            AssetDatabase.Refresh();

            Debug.Log($"[Nova] Prefab 索引已更新：{total} 个 Prefab → {OutputFile}");
        }

        /// <summary>按场景层级收集 Transform 路径。</summary>
        private static List<string> CollectNodePaths(string prefabPath)
        {
            var result = new List<string>();
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (root == null) return result;

            Walk(root.transform, null, result);
            return result;
        }

        private static void Walk(Transform t, string parent, List<string> acc)
        {
            var path = string.IsNullOrEmpty(parent) ? t.name : parent + "/" + t.name;
            acc.Add(path);

            foreach (Transform child in t)
                Walk(child, path, acc);
        }
    }
}
#endif