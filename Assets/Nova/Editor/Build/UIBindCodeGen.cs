#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Editor.Build
{
    /// <summary>
    /// [UIBind] 绑定代码生成器（编辑器版）。
    ///
    /// 为什么不是 Roslyn Source Generator：
    /// Unity 2022 对 asmdef 引用的预编译 Roslyn DLL 版本校验很挑剔，
    /// 容易因 Microsoft.CodeAnalysis 版本不匹配导致整个程序集编译失败。
    /// 编辑器生成方案效果等价——生成 partial 类、路径不存在时编译报错——
    /// 且不引入脆弱的编译器依赖。
    ///
    /// 流程：
    ///   扫描 Runtime 下的 *.cs，找到含 [UIBind] 的窗口类
    ///   → 读取 Prefab 节点路径
    ///   → 生成 {Class}.UIBind.g.cs
    ///   路径不存在时生成 #error 指令，编译期即失败。
    ///
    /// 触发：菜单手动 + 资源导入后自动（见 AssetPostprocessor）。
    /// </summary>
    public static class UIBindCodeGen
    {
        /// <summary>
        /// 输出目录必须与窗口类处在同一个 asmdef 范围内。
        /// partial 类不能跨程序集：若生成到无 asmdef 的目录，会落到 Assembly-CSharp，
        /// 生成的只是一份同名独立类，编译报 CS0115「找不到可重写方法」。
        /// </summary>
        public const string OutputDir = "Assets/Nova/Runtime/Framework/Generated";
        public const string ScanRoot = "Assets/Nova/Runtime";

        [MenuItem("Nova/UI/Generate UIBind Code")]
        public static void GenerateAll()
        {
            Directory.CreateDirectory(ProjectAbsolutePath(OutputDir));

            var windows = ScanWindowClasses();
            var prefabIndex = BuildPrefabIndex();

            var written = 0;
            var missingTotal = 0;

            foreach (var window in windows)
            {
                var (code, missing) = Generate(window, prefabIndex);
                if (code == null) continue;

                var path = ProjectAbsolutePath(Path.Combine(OutputDir, window.ClassName + ".UIBind.g.cs"));
                File.WriteAllText(path, code, new UTF8Encoding(true));
                written++;
                missingTotal += missing.Count;

                if (missing.Count > 0)
                {
                    Debug.LogError(
                        $"[Nova] {window.ClassName} 的 [UIBind] 路径在 Prefab 中不存在：" +
                        string.Join("; ", missing) +
                        " —— 已生成 #error，编译会失败。");
                }
            }

            AssetDatabase.Refresh();

            Debug.Log($"[Nova] UIBind 生成完成：{written} 个窗口，{missingTotal} 处路径问题 → {ProjectAbsolutePath(OutputDir)}");
        }

        /// <summary>以当前 Unity 项目根路径解析磁盘文件，避免受进程工作目录影响。</summary>
        private static string ProjectAbsolutePath(string assetRelativePath)
        {
            var projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
            if (string.IsNullOrEmpty(projectRoot))
                throw new InvalidOperationException("无法从 Application.dataPath 确定 Unity 项目目录。");
            return Path.Combine(projectRoot, assetRelativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        // ── 扫描窗口类 ───────────────────────────────────────

        private sealed class BoundField
        {
            public string Type;
            public string Name;
            public string Path;
            public bool Required = true;
        }

        /// <summary>
        /// 生成「从某个 Transform 取到该字段值」的表达式。
        ///
        /// **GameObject 不是 Component** —— <c>GetComponent&lt;GameObject&gt;()</c> 永远返回 null。
        ///
        /// 这个坑实测踩过：把模板节点声明成
        /// <c>[UIBind("...ItemTemplate")] private GameObject _itemTemplate;</c>
        /// 时，生成器原样输出 <c>GetComponent&lt;GameObject&gt;()</c>，
        /// 结果绑定静默为 null，日志里只有一句 uibind.null，
        /// 完全看不出「路径是对的，是类型用错了」。
        ///
        /// 因此这里按类型分派：
        ///   GameObject   → target.gameObject
        ///   Transform    → target 本身
        ///   其它 Component → target.GetComponent&lt;T&gt;()
        /// </summary>
        private static string FieldAccessor(string typeName, string target)
        {
            if (typeName == "GameObject") return target + ".gameObject";
            if (typeName == "Transform") return target;
            return target + ".GetComponent<" + typeName + ">()";
        }

        private sealed class WindowInfo
        {
            public string ClassName;
            public string Namespace;
            public string SourcePath;
            public readonly List<BoundField> Fields = new List<BoundField>();
        }

        private static readonly Regex ClassRegex = new Regex(
            @"(?:namespace\s+([\w\.]+))|(?:(?:public|internal)\s+(?:sealed\s+)?(?:partial\s+)?class\s+(\w+))",
            RegexOptions.Compiled);

        private static readonly Regex WindowClassRegex = new Regex(
            @"(?:public|internal)\s+(?:sealed\s+)?partial\s+class\s+(\w+)\s*:\s*[\w\.]+",
            RegexOptions.Compiled);

        private static readonly Regex FieldRegex = new Regex(
            @"^[ \t]*\[UIBind\(\s*""([^""]*)""\s*(?:,\s*Required\s*=\s*(true|false))?\s*\)\]\s*" +
            @"(?:private|protected|internal|public)\s+(?:readonly\s+)?([\w\.<>]+)\s+(\w+)\s*;",
            RegexOptions.Compiled | RegexOptions.Multiline);

        private static List<WindowInfo> ScanWindowClasses()
        {
            var result = new List<WindowInfo>();

            var scanRoot = ProjectAbsolutePath(ScanRoot);
            if (!Directory.Exists(scanRoot)) return result;

            foreach (var file in Directory.GetFiles(scanRoot, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(file);
                // SpecToCode 窗口自行在所属程序集绑定，禁止再向 Framework 写入跨程序集 partial。
                if (text.StartsWith(SpecToCodeGenerator.Header, StringComparison.Ordinal)) continue;

                // Only treat a real attribute+field declaration as a binding. Raw text
                // matching also catches XML documentation examples in UIBindAttribute.cs.
                if (!FieldRegex.IsMatch(text)) continue;
                if (text.Contains(".g.cs")) continue;
                // 手动维护绑定的多窗口源文件可通过标记跳过自动生成。
                if (text.Contains("NOVA_UIBIND_MULTI_FILE_MANUAL")) continue;

                var ns = "";
                var nsMatch = Regex.Match(text, @"^\s*namespace\s+([\w\.]+)", RegexOptions.Multiline);
                if (nsMatch.Success) ns = nsMatch.Groups[1].Value;

                // 一个源文件可以包含多个 partial UIWindow 类。字段必须按类分组，
                // 否则生成器会把后续窗口的绑定字段全部写进第一个窗口的 partial 类。
                var classMatches = WindowClassRegex.Matches(text);
                if (classMatches.Count == 0)
                {
                    Debug.LogError(
                        $"[Nova] {Path.GetFileName(file)} 含 [UIBind] 但类声明不是 " +
                        "`public sealed partial class Xxx : UIWindowBase`，生成器无法扩展它。");
                    continue;
                }

                for (var classIndex = 0; classIndex < classMatches.Count; classIndex++)
                {
                    var classMatch = classMatches[classIndex];
                    var segmentStart = classMatch.Index;
                    var segmentEnd = classIndex + 1 < classMatches.Count
                        ? classMatches[classIndex + 1].Index
                        : text.Length;
                    var segment = text.Substring(segmentStart, segmentEnd - segmentStart);
                    var fieldMatches = FieldRegex.Matches(segment);
                    if (fieldMatches.Count == 0) continue;

                    var info = new WindowInfo
                    {
                        ClassName = classMatch.Groups[1].Value,
                        Namespace = ns,
                        SourcePath = file,
                    };

                    foreach (Match m in fieldMatches)
                    {
                        info.Fields.Add(new BoundField
                        {
                            Path = m.Groups[1].Value,
                            Required = m.Groups[2].Value != "false",
                            Type = m.Groups[3].Value,
                            Name = m.Groups[4].Value,
                        });
                    }

                    if (info.Fields.Count > 0) result.Add(info);
                }
            }

            return result;
        }

        // ── Prefab 节点索引 ──────────────────────────────────

        private sealed class PrefabNodes
        {
            public string FileName;
            public HashSet<string> Paths = new HashSet<string>(StringComparer.Ordinal);
            public readonly Dictionary<string, GameObject> Objects =
                new Dictionary<string, GameObject>(StringComparer.Ordinal);
        }

        private static List<PrefabNodes> BuildPrefabIndex()
        {
            var list = new List<PrefabNodes>();

            // Some projects keep UI prefabs outside the optional Bundles folder.
            // Avoid calling FindAssets with a missing search root, which emits a
            // warning on every asset refresh and obscures real editor diagnostics.
            if (!AssetDatabase.IsValidFolder("Assets/Bundles"))
                return list;

            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Bundles" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;

                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;

                var nodes = new PrefabNodes { FileName = Path.GetFileName(path) };
                Walk(prefab.transform, null, nodes);
                list.Add(nodes);
            }

            return list;
        }

        private static void Walk(Transform t, string parent, PrefabNodes nodes)
        {
            // 根节点自身不参与路径：UIBind 的路径是相对窗口根节点的，
            // 对应运行期 Root.transform.Find("Status")，不是 "LoadingScreen/Status"。
            var isRoot = parent == null;

            var path = isRoot
                ? string.Empty
                : (string.IsNullOrEmpty(parent) ? t.name : parent + "/" + t.name);

            if (!isRoot)
            {
                nodes.Paths.Add(path);
                nodes.Objects[path] = t.gameObject;
            }

            foreach (Transform child in t)
                Walk(child, path, nodes);
        }

        /// <summary>按约定匹配窗口对应的 Prefab。</summary>
        private static PrefabNodes MatchPrefab(WindowInfo window, List<PrefabNodes> index)
        {
            if (index.Count == 0) return null;

            var bare = window.ClassName;
            if (bare.StartsWith("UIWindow")) bare = bare.Substring("UIWindow".Length);
            else if (bare.StartsWith("UI")) bare = bare.Substring(2);

            var exact = index.FirstOrDefault(p =>
                string.Equals(p.FileName, window.ClassName + ".prefab", StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            var byBare = index.FirstOrDefault(p =>
                string.Equals(p.FileName, bare + ".prefab", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.FileName, bare + "Screen.prefab", StringComparison.OrdinalIgnoreCase));
            if (byBare != null) return byBare;

            return index.Count == 1 ? index[0] : null;
        }

        // ── 生成 ─────────────────────────────────────────────

        private static (string Code, List<string> Missing) Generate(
            WindowInfo window, List<PrefabNodes> prefabIndex)
        {
            var prefab = MatchPrefab(window, prefabIndex);

            var missing = new List<string>();

            if (prefab != null)
            {
                foreach (var f in window.Fields)
                {
                    if (!f.Required) continue;
                    if (string.IsNullOrEmpty(f.Path)) continue;
                    if (prefab.Paths.Contains(f.Path)) continue;

                    missing.Add($"{f.Name} → \"{f.Path}\"");
                }

            }

            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated /> 由 Nova.Editor.Build.UIBindCodeGen 生成，请勿手改");
            sb.AppendLine("// 重新生成：菜单 Nova → UI → Generate UIBind Code");
            sb.AppendLine("#pragma warning disable 0169, 0649, 0414");
            sb.AppendLine("using UnityEngine;");
            sb.AppendLine("using UnityEngine.UI;");
            sb.AppendLine();

            if (missing.Count > 0)
            {
                sb.AppendLine($"#error {window.ClassName} 的 [UIBind] 路径在")
                    .AppendLine($"#error Prefab({(prefab?.FileName ?? "unknown")}) 中不存在：")
                    .AppendLine($"#error {string.Join(" | ", missing)}");
                return (sb.ToString(), missing);
            }

            var hasNs = !string.IsNullOrEmpty(window.Namespace);

            if (hasNs) sb.AppendLine("namespace " + window.Namespace + " {");

            sb.AppendLine("    partial class " + window.ClassName + " {");
            sb.AppendLine("        protected override void OnBindWidgetsCore() {");
            sb.AppendLine("            var __root = Root != null ? Root.transform : null;");
            sb.AppendLine("            if (__root == null) return;");

            foreach (var f in window.Fields)
            {
                sb.AppendLine();
                sb.AppendLine($"            // {f.Name} ← \"{f.Path}\"");

                if (string.IsNullOrEmpty(f.Path))
                {
                    sb.AppendLine($"            {f.Name} = {FieldAccessor(f.Type, "__root")};");
                    continue;
                }

                sb.AppendLine("            {");
                sb.AppendLine($"                var __t = __root.Find(\"{f.Path}\");");
                sb.AppendLine($"                {f.Name} = __t != null ? {FieldAccessor(f.Type, "__t")} : null;");

                if (f.Required)
                {
                    sb.AppendLine($"                if ({f.Name} == null)");
                    sb.AppendLine($"                    Nova.Core.Logging.NovaLog.Error(" +
                                  $"Nova.Core.Logging.LogChannel.Ui, \"uibind.null\",");
                    sb.AppendLine($"                        new[] {{ " +
                                  $"new Nova.Core.Logging.LogField(\"field\", \"{f.Name}\"), " +
                                  $"new Nova.Core.Logging.LogField(\"path\", \"{f.Path}\") }});");
                }

                sb.AppendLine("            }");
            }

            sb.AppendLine("        }");
            sb.AppendLine("    }");

            if (hasNs) sb.AppendLine("}");

            return (sb.ToString(), missing);
        }

        /// <summary>
        /// 校验绑定字段的运行时取值是否成立。
        /// 路径存在并不代表 GetComponent&lt;T&gt;() 能取到组件，
        /// 这类错误过去会在运行时才表现为 null，生成阶段应直接阻断。
        /// </summary>
        private static bool CanBind(string typeName, GameObject target)
        {
            if (target == null) return false;
            if (string.Equals(typeName, "GameObject", StringComparison.Ordinal)) return true;
            if (string.Equals(typeName, "Transform", StringComparison.Ordinal)) return target.transform != null;

            var type = ResolveType(typeName);
            if (type != null && typeof(Component).IsAssignableFrom(type) && target.GetComponent(type) != null)
                return true;

            // AssetDatabase prefab objects can expose Unity UI components while the
            // editor assembly resolver returns an unrelated type with the same short
            // name (for example UnityEngine.TextCore.Text vs UnityEngine.UI.Text).
            // Fall back to the component's concrete name, which is exactly what the
            // generated GetComponent<T>() expression resolves at compile time.
            var components = target.GetComponents<Component>();
            for (var i = 0; i < components.Length; i++)
            {
                var component = components[i];
                if (component != null && string.Equals(component.GetType().Name, typeName, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private static Type ResolveType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return null;

            // UIBind 字段通常使用 UnityEngine.UI 的短类型名（Text、Image、Button）。
            // 这些类型在不同 Unity 版本的程序集载入时机可能无法通过
            // AppDomain.GetAssemblies().GetType(shortName) 解析，先走稳定别名表。
            switch (typeName)
            {
                case "Text": return typeof(Text);
                case "Image": return typeof(Image);
                case "RawImage": return typeof(RawImage);
                case "Button": return typeof(Button);
                case "Toggle": return typeof(Toggle);
                case "Slider": return typeof(Slider);
                case "ScrollRect": return typeof(ScrollRect);
                case "Mask": return typeof(Mask);
                case "RectMask2D": return typeof(RectMask2D);
                case "CanvasGroup": return typeof(CanvasGroup);
            }

            var type = Type.GetType(typeName);
            if (type != null) return type;

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = assembly.GetType(typeName);
                if (type != null) return type;

                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types;
                }

                var candidates = types.Where(t => t != null &&
                    string.Equals(t.Name, typeName, StringComparison.Ordinal)).ToArray();
                type = candidates.FirstOrDefault(t => typeof(Component).IsAssignableFrom(t))
                       ?? candidates.FirstOrDefault();
                if (type != null) return type;
            }

            return null;
        }
    }

    /// <summary>Prefab 改动后自动重生成绑定代码，避免手改路径后忘记重新生成。</summary>
    public sealed class UIBindAssetWatcher : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(
            string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            var needsRebuild = imported.Any(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                               || deleted.Any(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase));

            if (!needsRebuild) return;

            // 延迟到导入批次结束后执行，避免在 Postprocess 中触发二次导入。
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isCompiling) return;
                UIBindCodeGen.GenerateAll();
            };
        }
    }
}
#endif
