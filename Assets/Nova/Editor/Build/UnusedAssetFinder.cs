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
    /// 无用资源和无用代码扫描器。
    /// 报告场景、Prefab 和代码中无法追溯到引用的资源与脚本。
    ///
    /// 重要：**只报告，不自动删除**。
    /// 自动删除资产的风险远大于收益（动态加载的路径无法静态分析），
    /// 交给人工确认后手动处理。
    /// </summary>
    public static class UnusedAssetFinder
    {
        public const string ReportPath = "Assets/Nova/Generated/unused-report.json";

        public sealed class UnusedEntry
        {
            public string Path;
            public string Kind;
            public long Bytes;
        }

        public sealed class ScanResult
        {
            public readonly List<UnusedEntry> Assets = new List<UnusedEntry>();
            public readonly List<UnusedEntry> Scripts = new List<UnusedEntry>();
            public int ScannedAssets;
            public int ScannedScripts;
        }

        [MenuItem("Nova/Resources/Find Unused Assets")]
        public static void FindUnused()
        {
            var result = Scan();

            WriteReport(result);
            PrintReport(result);
        }

        public static ScanResult Scan()
        {
            var result = new ScanResult();

            // 存活集：所有被场景 / Prefab 直接或间接引用，以及被代码字符串引用的资源
            var alive = new HashSet<string>(StringComparer.Ordinal);

            CollectAliveFromScenesAndPrefabs(alive);
            CollectAliveFromAssetBundles(alive);

            // 扫描候选资源
            var candidates = new[]
            {
                "Assets/Nova/Runtime/Art",
                "Assets/Nova/Bundles",
                "Assets/Nova/Resources",
                "Assets/Bundles",
            };

            foreach (var dir in candidates)
            {
                if (!Directory.Exists(dir)) continue;

                foreach (var file in Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories))
                {
                    var normalized = file.Replace('\\', '/');

                    if (normalized.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!IsAssetFile(normalized)) continue;

                    result.ScannedAssets++;

                    if (alive.Contains(normalized)) continue;

                    // 代码里以字符串形式引用的路径也算存活（动态加载）
                    if (IsReferencedInCode(normalized)) continue;

                    result.Assets.Add(new UnusedEntry
                    {
                        Path = normalized,
                        Kind = Path.GetExtension(normalized).TrimStart('.').ToLowerInvariant(),
                        Bytes = new FileInfo(normalized).Length,
                    });
                }
            }

            // 脚本存活集：被场景 / Prefab 挂载的 MonoBehaviour
            var aliveScripts = new HashSet<string>(StringComparer.Ordinal);
            CollectAliveScripts(aliveScripts);

            var scriptDir = "Assets/Nova/Runtime";

            if (Directory.Exists(scriptDir))
            {
                foreach (var file in Directory.GetFiles(scriptDir, "*.cs", SearchOption.AllDirectories))
                {
                    var normalized = file.Replace('\\', '/');

                    if (normalized.Contains("/Editor/")) continue;

                    result.ScannedScripts++;

                    var name = Path.GetFileNameWithoutExtension(normalized);

                    // 接口 / 抽象类 / 静态工具类不会被挂载，跳过
                    if (IsNonMonoBehaviour(normalized)) continue;

                    if (aliveScripts.Contains(name)) continue;

                    result.Scripts.Add(new UnusedEntry
                    {
                        Path = normalized,
                        Kind = "cs",
                        Bytes = new FileInfo(normalized).Length,
                    });
                }
            }

            return result;
        }

        // ── 存活集收集 ───────────────────────────────────────

        private static void CollectAliveFromScenesAndPrefabs(HashSet<string> alive)
        {
            var roots = new List<string>();

            foreach (var guid in AssetDatabase.FindAssets("t:Scene")) roots.Add(AssetDatabase.GUIDToAssetPath(guid));
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab")) roots.Add(AssetDatabase.GUIDToAssetPath(guid));

            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root)) continue;

                var deps = AssetDatabase.GetDependencies(root, true);

                foreach (var dep in deps)
                {
                    if (string.IsNullOrEmpty(dep)) continue;
                    if (!dep.StartsWith("Assets/", StringComparison.Ordinal)) continue;

                    alive.Add(dep);
                }
            }
        }

        /// <summary>AB 配置里显式列出的资源也算存活（它们会被打进包）。</summary>
        private static void CollectAliveFromAssetBundles(HashSet<string> alive)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:AssetImporter"))
            {
                // 遍历所有资源的 assetBundleName，非空的说明被纳入打包
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;

                var importer = AssetImporter.GetAtPath(path);
                if (importer == null) continue;

                if (string.IsNullOrEmpty(importer.assetBundleName)) continue;

                alive.Add(path);
            }
        }

        private static void CollectAliveScripts(HashSet<string> aliveScripts)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);

                if (prefab == null) continue;

                foreach (var component in prefab.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (component == null) continue;

                    aliveScripts.Add(component.GetType().Name);
                }
            }
        }

        /// <summary>代码里是否以字符串形式引用了该资源（动态加载路径）。</summary>
        private static bool IsReferencedInCode(string assetPath)
        {
            var fileName = Path.GetFileNameWithoutExtension(assetPath);

            // 在脚本里搜文件名：命中说明可能被 Resources.Load / AB key 引用
            var guids = AssetDatabase.FindAssets($"{fileName} t:MonoScript", new[] { "Assets/Nova" });

            foreach (var guid in guids)
            {
                var scriptPath = AssetDatabase.GUIDToAssetPath(guid);

                if (!scriptPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    var text = File.ReadAllText(scriptPath);

                    if (text.Contains("\"" + fileName + "\"", StringComparison.Ordinal))
                        return true;
                }
                catch
                {
                    // 读失败当作未引用
                }
            }

            return false;
        }

        private static bool IsAssetFile(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();

            switch (ext)
            {
                case ".png":
                case ".jpg":
                case ".jpeg":
                case ".tga":
                case ".prefab":
                case ".mat":
                case ".anim":
                case ".controller":
                case ".asset":
                case ".spriteatlas":
                case ".shader":
                case ".fbx":
                case ".wav":
                case ".mp3":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>接口 / 抽象类 / 静态类不会被挂到 GameObject 上，不参与"无用脚本"判定。</summary>
        private static bool IsNonMonoBehaviour(string path)
        {
            try
            {
                var text = File.ReadAllText(path);

                if (text.Contains(" interface ")) return true;
                if (text.Contains("abstract class")) return true;
                if (text.Contains("static class")) return true;

                return false;
            }
            catch
            {
                return true;
            }
        }

        // ── 报告 ─────────────────────────────────────────────

        private static void WriteReport(ScanResult result)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ReportPath) ?? "Assets/Nova/Generated");

            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"generatedAt\": \"{DateTime.UtcNow:o}\",");
            sb.AppendLine($"  \"scannedAssets\": {result.ScannedAssets},");
            sb.AppendLine($"  \"scannedScripts\": {result.ScannedScripts},");
            sb.AppendLine($"  \"unusedAssets\": {result.Assets.Count},");
            sb.AppendLine($"  \"unusedScripts\": {result.Scripts.Count},");

            sb.AppendLine("  \"assets\": [");
            WriteEntries(sb, result.Assets.Select(a => (a.Path, a.Kind, a.Bytes)));
            sb.AppendLine("  ],");

            sb.AppendLine("  \"scripts\": [");
            WriteEntries(sb, result.Scripts.Select(a => (a.Path, a.Kind, a.Bytes)));
            sb.AppendLine("  ]");
            sb.AppendLine("}");

            File.WriteAllText(ReportPath, sb.ToString());
        }

        private static void WriteEntries(StringBuilder sb, IEnumerable<(string Path, string Kind, long Bytes)> entries)
        {
            var list = entries.ToList();

            for (var i = 0; i < list.Count; i++)
            {
                var (path, kind, bytes) = list[i];

                sb.Append($"    {{ \"path\": \"{path.Replace("\\", "\\\\")}\", \"kind\": \"{kind}\", \"bytes\": {bytes} }}")
                  .AppendLine(i == list.Count - 1 ? "" : ",");
            }
        }

        private static void PrintReport(ScanResult result)
        {
            var totalBytes = result.Assets.Sum(a => a.Bytes);

            var sb = new StringBuilder();
            sb.AppendLine($"[Nova] 无用资源扫描：扫描 {result.ScannedAssets} 个资源 / {result.ScannedScripts} 个脚本");
            sb.AppendLine($"  疑似无用资源 {result.Assets.Count} 个（{totalBytes / 1024} KB）");
            sb.AppendLine($"  疑似无用脚本 {result.Scripts.Count} 个");
            sb.AppendLine("  注意：动态加载路径无法静态分析，删除前请人工确认。");

            if (result.Assets.Count > 0)
            {
                sb.AppendLine("  --- 资源 ---");

                foreach (var a in result.Assets.OrderByDescending(x => x.Bytes).Take(30))
                    sb.AppendLine($"    {a.Path} ({a.Bytes / 1024} KB)");
            }

            if (result.Scripts.Count > 0)
            {
                sb.AppendLine("  --- 脚本 ---");

                foreach (var s in result.Scripts.Take(30))
                    sb.AppendLine($"    {s.Path}");
            }

            Debug.Log(sb.ToString());
        }

        public static string ReadReportJson()
        {
            if (!File.Exists(ReportPath))
                return "{\"error\":\"报告不存在，先执行 Nova → Resources → Find Unused Assets\"}";

            return File.ReadAllText(ReportPath);
        }
    }
}
#endif