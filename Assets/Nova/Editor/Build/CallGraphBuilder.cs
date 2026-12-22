#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 类级调用图生成器。
    ///
    /// 为什么不用 Roslyn：SourceGenerator 那次已经证明 Unity 对预编译 Roslyn DLL
    /// 的版本校验很脆。这里用轻量文本分析，足够回答 AI 最关心的问题：
    /// 「改这个接口会影响谁」。
    ///
    /// 产物：
    ///   Knowledge/graph/calls.json   类级依赖边
    ///   Knowledge/graph/calls.dot    Graphviz 可视化
    ///
    /// 分析范围：Assets/Nova/Runtime 下的 .cs（排除 Generated）
    /// 识别模式：
    ///   类型引用（字段/参数/局部变量的类型名）
    ///   Manager 调用（xxxMgr.Method / xyzService.Method）
    ///   事件发布/订阅（GameEvents.XxxEvent）
    /// </summary>
    public static class CallGraphBuilder
    {
        public const string OutputDir = "Assets/Nova/Knowledge/graph";
        private const string ScanRoot = "Assets/Nova/Runtime";

        [MenuItem("Nova/AI/Generate Call Graph")]
        public static void Generate()
        {
            Directory.CreateDirectory(OutputDir);

            var files = CollectSourceFiles();
            var classes = ParseClasses(files);

            var edges = BuildEdges(classes);

            WriteJson(classes, edges);
            WriteDot(edges);

            AssetDatabase.Refresh();

            Debug.Log($"[Nova] 调用图已更新：{classes.Count} 个类，{edges.Count} 条边 → {OutputDir}");
        }

        // ── 采集 ─────────────────────────────────────────────

        private sealed class ClassNode
        {
            public string Name;
            public string Namespace;
            public string FilePath;
            public readonly HashSet<string> ReferencedTypes = new HashSet<string>(StringComparer.Ordinal);
        }

        private struct Edge
        {
            public string From;
            public string To;
            public string Kind;
        }

        private static List<string> CollectSourceFiles()
        {
            var result = new List<string>();

            if (!Directory.Exists(ScanRoot)) return result;

            foreach (var file in Directory.GetFiles(ScanRoot, "*.cs", SearchOption.AllDirectories))
            {
                var normalized = file.Replace('\\', '/');

                if (normalized.Contains("/Generated/")) continue;
                if (normalized.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)) continue;

                result.Add(file);
            }

            return result;
        }

        private static List<ClassNode> ParseClasses(List<string> files)
        {
            var result = new List<ClassNode>();

            foreach (var file in files)
            {
                string text;

                try { text = File.ReadAllText(file); }
                catch { continue; }

                var ns = Regex.Match(text, @"^\s*namespace\s+([\w\.]+)", RegexOptions.Multiline);

                foreach (Match m in Regex.Matches(text,
                             @"(?:public|internal)\s+(?:sealed\s+)?(?:abstract\s+)?(?:partial\s+)?class\s+(\w+)"))
                {
                    var node = new ClassNode
                    {
                        Name = m.Groups[1].Value,
                        Namespace = ns.Success ? ns.Groups[1].Value : "",
                        FilePath = file.Replace('\\', '/'),
                    };

                    // 收集本类体里出现的其他类型名（启发式：PascalCase 标识符）
                    var body = ExtractClassBody(text, node.Name);
                    if (body != null) CollectReferencedTypes(body, node);

                    result.Add(node);
                }
            }

            return result;
        }

        private static void CollectReferencedTypes(string body, ClassNode node)
        {
            // 类型引用：new Xxx / Xxx.SomeMethod / Xxx 类型的字段
            foreach (Match m in Regex.Matches(body, @"\bnew\s+([A-Z]\w+)"))
                node.ReferencedTypes.Add(m.Groups[1].Value);

            // 静态/单例调用：XxxMgr. / XxxService. / XxxPart.
            foreach (Match m in Regex.Matches(body, @"\b([A-Z]\w*(?:Mgr|Manager|Service|Part|Store|Bus|Step))\s*\."))
                node.ReferencedTypes.Add(m.Groups[1].Value);

            // 事件
            foreach (Match m in Regex.Matches(body, @"GameEvents\.(\w+)"))
                node.ReferencedTypes.Add("GameEvents." + m.Groups[1].Value);
        }

        private static string ExtractClassBody(string source, string className)
        {
            var decl = Regex.Match(source,
                @"(?:public|internal)\s+(?:sealed\s+)?(?:abstract\s+)?(?:partial\s+)?class\s+" + className + @"\b");

            if (!decl.Success) return null;

            var start = source.IndexOf('{', decl.Index);
            if (start < 0) return null;

            var depth = 0;

            for (var i = start; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}')
                {
                    depth--;
                    if (depth == 0) return source.Substring(start, i - start + 1);
                }
            }

            return null;
        }

        // ── 建边 ─────────────────────────────────────────────

        private static List<Edge> BuildEdges(List<ClassNode> classes)
        {
            var byName = new Dictionary<string, ClassNode>(StringComparer.Ordinal);

            foreach (var c in classes)
                if (!byName.ContainsKey(c.Name)) byName[c.Name] = c;

            var edges = new List<Edge>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var from in classes)
            {
                foreach (var target in from.ReferencedTypes)
                {
                    if (target == from.Name) continue;

                    // 事件是虚拟节点，其余必须是已知类
                    var isEvent = target.StartsWith("GameEvents.", StringComparison.Ordinal);

                    if (!isEvent && !byName.ContainsKey(target)) continue;

                    var key = from.Name + "->" + target;

                    if (!seen.Add(key)) continue;

                    edges.Add(new Edge
                    {
                        From = from.Name,
                        To = target,
                        Kind = isEvent ? "event" : "type",
                    });
                }
            }

            return edges.OrderBy(e => e.From, StringComparer.Ordinal)
                        .ThenBy(e => e.To, StringComparer.Ordinal)
                        .ToList();
        }

        // ── 输出 ─────────────────────────────────────────────

        private static void WriteJson(List<ClassNode> classes, List<Edge> edges)
        {
            var sb = new StringBuilder();

            sb.AppendLine("{");
            sb.AppendLine($"  \"generatedAt\": \"{DateTime.UtcNow:o}\",");
            sb.AppendLine($"  \"classCount\": {classes.Count},");
            sb.AppendLine($"  \"edgeCount\": {edges.Count},");

            sb.AppendLine("  \"classes\": [");
            for (var i = 0; i < classes.Count; i++)
            {
                var c = classes[i];
                sb.Append($"    {{ \"name\": \"{Esc(c.Name)}\", \"namespace\": \"{Esc(c.Namespace)}\", ")
                  .Append($"\"file\": \"{Esc(c.FilePath)}\" }}")
                  .AppendLine(i == classes.Count - 1 ? "" : ",");
            }
            sb.AppendLine("  ],");

            sb.AppendLine("  \"edges\": [");
            for (var i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                sb.Append($"    {{ \"from\": \"{Esc(e.From)}\", \"to\": \"{Esc(e.To)}\", \"kind\": \"{e.Kind}\" }}")
                  .AppendLine(i == edges.Count - 1 ? "" : ",");
            }
            sb.AppendLine("  ]");
            sb.AppendLine("}");

            File.WriteAllText(Path.Combine(OutputDir, "calls.json"), sb.ToString());
        }

        private static void WriteDot(List<Edge> edges)
        {
            var sb = new StringBuilder();

            sb.AppendLine("digraph Nova {");
            sb.AppendLine("  rankdir=LR;");
            sb.AppendLine("  node [shape=box, fontname=\"Consolas\", fontsize=10];");
            sb.AppendLine("  edge [fontsize=8];");

            var nodes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in edges) { nodes.Add(e.From); nodes.Add(e.To); }

            foreach (var n in nodes.OrderBy(n => n, StringComparer.Ordinal))
                sb.AppendLine($"  \"{n}\";");

            foreach (var e in edges)
            {
                var style = e.Kind == "event" ? " style=dashed color=blue" : "";
                sb.AppendLine($"  \"{e.From}\" -> \"{e.To}\"[{style.Trim()}];");
            }

            sb.AppendLine("}");

            File.WriteAllText(Path.Combine(OutputDir, "calls.dot"), sb.ToString());
        }

        private static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}
#endif