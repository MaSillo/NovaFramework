#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Nova.Framework.Data;
using Nova.Framework.Services;
using Nova.Framework.UI;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 接口清单生成器。
    ///
    /// 从代码里的特性反射生成 AI 可读的契约文件，而不是手写文档——
    /// 手写文档必然与代码漂移，漂移的文档比没有文档更危险。
    ///
    /// 产物：
    ///   Knowledge/api/manifest.json    全量接口契约（AI 主入口）
    ///   Knowledge/api/manifest.md      人读版
    ///   Knowledge/graph/deps.json      模块依赖图
    ///
    /// 数据来源：
    ///   [UIWindow("ui_xxx")]  → 窗口模块
    ///   [Part("key")]         → 数据分片
    ///   [GameApi]             → 公开接口
    ///   [GameModule]          → 业务模块
    /// </summary>
    public static class ApiManifestGenerator
    {
        public const string KnowledgeRoot = "Assets/Nova/Knowledge";
        public const string ApiDir = KnowledgeRoot + "/api";
        public const string GraphDir = KnowledgeRoot + "/graph";

        private const string SchemaVersion = "1.0";

        [MenuItem("Nova/AI/Generate API Manifest")]
        public static void Generate()
        {
            Directory.CreateDirectory(ApiDir);
            Directory.CreateDirectory(GraphDir);

            SourceCache.Clear();
            var windows = CollectWindows();
            var parts = CollectParts();
            var apis = CollectApis();
            var modules = CollectModules();

            WriteManifestJson(windows, parts, apis, modules);
            WriteManifestMarkdown(windows, parts, apis, modules);
            WriteDependencyGraph(windows, parts);

            AssetDatabase.Refresh();

            Debug.Log($"[Nova] AI 产物已更新 → {KnowledgeRoot} " +
                      $"(windows={windows.Count} parts={parts.Count} apis={apis.Count} modules={modules.Count})");
        }

        // ── 采集 ─────────────────────────────────────────────

        private sealed class WindowInfo
        {
            public string Module;
            public string ClassName;
            public string Namespace;
            public string Layer;
            public bool FullScreen;
            public string PrefabPath;
            public bool UsesPrefab;
            public readonly List<string> Binds = new List<string>();
            public readonly List<string> Events = new List<string>();
            public readonly List<string> Apis = new List<string>();
        }

        private sealed class PartInfo
        {
            public string Key;
            public string ClassName;
            public string ResetPolicy;
            public readonly List<string> PublicMembers = new List<string>();
        }

        private sealed class ApiInfo
        {
            public string Name;
            public string Owner;
            public string Summary;
            public string Returns;
            public string Parameters;
            public string Stability;

            /// <summary>
            /// 调用前置条件。AI 最容易踩的坑：不知道要先 Boot 才能 Load。
            /// 从 XML 文档注释的「前置 / 必须先 / 要求」句子 + 硬编码规则提取。
            /// </summary>
            public readonly List<string> Preconditions = new List<string>();

            /// <summary>
            /// 谁调用了这个接口（反向索引）。改接口前先查这里，能立刻知道影响面。
            /// 从调用图 calls.json 反查得到。
            /// </summary>
            public readonly List<string> Callers = new List<string>();

            /// <summary>
            /// 可编译的调用示例。AI 拿到就能直接用，不用猜参数顺序。
            /// </summary>
            public string Example;
        }

        private sealed class ModuleInfo
        {
            public string Name;
            public string ClassName;
            public bool HotUpdate;
            public readonly List<string> Depends = new List<string>();
        }

        private static List<WindowInfo> CollectWindows()
        {
            var result = new List<WindowInfo>();

            foreach (var type in TypeCache.GetTypesWithAttribute<UIWindowAttribute>())
            {
                // 编辑器自测窗口在 Player 中不存在，不应出现在应用契约里。
                if (type.Assembly == typeof(ApiManifestGenerator).Assembly) continue;
                var attr = type.GetCustomAttribute<UIWindowAttribute>();
                if (attr == null) continue;

                var info = new WindowInfo
                {
                    Module = attr.ModuleName,
                    ClassName = type.Name,
                    Namespace = type.Namespace ?? "",
                };

                info.Layer = "Module";
                info.FullScreen = false;
                info.UsesPrefab = true;

                var source = FindSource(type);
                if (source != null) source = ExtractClassBody(source, type.Name) ?? source;

                if (!string.IsNullOrEmpty(source))
                {
                    // Layer：取本类自己声明的 UILayer.xxx（不取基类默认）
                    info.Layer = ExtractMember(source, @"override\s+UILayer\s+Layer\s*=>\s*UILayer\.(\w+)")
                                 ?? ExtractMember(source, @"UILayer\s+Layer\s*=>\s*UILayer\.(\w+)")
                                 ?? "Module";

                    var full = ExtractMember(source, @"override\s+bool\s+IsFullScreen\s*=>\s*(true|false)")
                               ?? ExtractMember(source, @"bool\s+IsFullScreen\s*=>\s*(true|false)");
                    info.FullScreen = full == "true";

                    var usesPrefab = ExtractMember(source, @"override\s+bool\s+UsesPrefab\s*=>\s*(true|false)")
                                     ?? ExtractMember(source, @"bool\s+UsesPrefab\s*=>\s*(true|false)");
                    info.UsesPrefab = usesPrefab != "false";

                    // PrefabPath 常写成 `=> PrefabAssetPath` 这种常量引用，需要再解一层
                    var prefab = ExtractMember(source, @"override\s+string\s+PrefabPath\s*=>\s*""([^""]+)""");
                    if (prefab == null)
                    {
                        var constName = ExtractMember(source, @"override\s+string\s+PrefabPath\s*=>\s*(\w+)\s*;");
                        if (!string.IsNullOrEmpty(constName))
                            prefab = ExtractMember(source, "const\\s+string\\s+" + constName + @"\s*=\s*""([^""]+)""");
                    }
                    info.PrefabPath = prefab ?? "";

                    // [UIBind("path")] 或 [UIBind("path", Required = false)]
                    foreach (System.Text.RegularExpressions.Match m in
                             System.Text.RegularExpressions.Regex.Matches(source, @"\[UIBind\(""([^""]*)"""))
                        info.Binds.Add(m.Groups[1].Value);

                    foreach (System.Text.RegularExpressions.Match m in
                             System.Text.RegularExpressions.Regex.Matches(source, @"GameEvents\.(\w+)"))
                        if (!info.Events.Contains(m.Groups[1].Value)) info.Events.Add(m.Groups[1].Value);
                }

                result.Add(info);
            }

            return result.OrderBy(w => w.Module, StringComparer.Ordinal).ToList();
        }

        private static List<PartInfo> CollectParts()
        {
            var result = new List<PartInfo>();

            foreach (var type in TypeCache.GetTypesWithAttribute<PartAttribute>())
            {
                var attr = type.GetCustomAttribute<PartAttribute>();
                if (attr == null) continue;

                var info = new PartInfo { Key = attr.Key, ClassName = type.Name };

                // ResetPolicy 优先取本类重写的值；未重写则用基类默认 Full。
                var source = FindSource(type);
                if (source != null) source = ExtractClassBody(source, type.Name) ?? source;

                info.ResetPolicy = (source != null
                    ? ExtractMember(source, @"override\s+ResetPolicy\s+ResetPolicy\s*=>\s*ResetPolicy\.(\w+)")
                    : null) ?? "Full";

                // 只列本类自己声明的公开成员，不含基类的 ResetPolicy/IsLoaded 等。
                foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    if (prop.DeclaringType == type && prop.Name != "ResetPolicy")
                        info.PublicMembers.Add($"{prop.Name}:{prop.PropertyType.Name}");

                result.Add(info);
            }

            return result.OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        }

        private static List<ApiInfo> CollectApis()
        {
            var result = new List<ApiInfo>();

            foreach (var type in TypeCache.GetTypesDerivedFrom<object>())
            {
                // 只扫 Nova 自己的程序集，避免全量反射 Unity 编辑器类型。
                var ns = type.Namespace ?? string.Empty;
                if (!ns.StartsWith("Nova.", StringComparison.Ordinal)) continue;

                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                {
                    var attr = method.GetCustomAttributes(typeof(Nova.Core.Contracts.GameApiAttribute), false)
                        .OfType<Nova.Core.Contracts.GameApiAttribute>().FirstOrDefault();
                    if (attr == null) continue;

                    var info = new ApiInfo
                    {
                        Name = method.Name,
                        Owner = type.Name,
                        Summary = attr.Summary,
                        Returns = method.ReturnType.Name,
                        Parameters = string.Join(", ", method.GetParameters()
                            .Select(p => $"{p.ParameterType.Name} {p.Name}")),
                        Stability = attr.Stability.ToString(),
                    };

                    info.Preconditions.AddRange(DerivePreconditions(type, method, attr));
                    info.Example = BuildExample(type, method);

                    result.Add(info);
                }
            }

            var ordered = result.OrderBy(a => a.Owner, StringComparer.Ordinal)
                                .ThenBy(a => a.Name, StringComparer.Ordinal)
                                .ToList();

            // 反向索引必须在全部收集完之后做——callers 可能来自任意类。
            AttachCallers(ordered);

            return ordered;
        }

        // ── preconditions：AI 最容易踩的坑 ────────────────────

        /// <summary>
        /// 推导调用前置条件。
        ///
        /// 来源优先级：
        ///   1. 源码里紧邻的 XML/注释里含「前置 / 必须先 / 要求 / 需先 / before」的句子
        ///   2. 方法名与所属类的固有约定（LoadAsync 必须先 InitializeAsync 之类）
        ///
        /// 为什么要专门做这个：Docs/03 说「preconditions 是 AI 最容易踩的坑，必须有」，
        /// 但如果完全靠手写，必然与代码漂移。这里从注释抽取 + 少量硬规则，
        /// 覆盖高频错误即可。
        /// </summary>
        private static IEnumerable<string> DerivePreconditions(Type owner, MethodInfo method, Nova.Core.Contracts.GameApiAttribute attr)
        {
            var result = new List<string>();

            // ① 从源码注释里抽
            var source = FindSource(owner);
            if (!string.IsNullOrEmpty(source))
            {
                foreach (var line in source.Split('\n'))
                {
                    var text = line.Trim();

                    if (!text.StartsWith("///") && !text.StartsWith("//") &&
                        !text.StartsWith("*") && !text.StartsWith("/*")) continue;

                    if (text.IndexOf("前置", StringComparison.Ordinal) >= 0 ||
                        text.IndexOf("必须先", StringComparison.Ordinal) >= 0 ||
                        text.IndexOf("需先", StringComparison.Ordinal) >= 0 ||
                        text.IndexOf("调用前", StringComparison.Ordinal) >= 0)
                    {
                        var clean = CleanComment(text);
                        if (clean.Length > 4) result.Add(clean);
                    }
                }
            }

            // ② 硬约定：NovaAssets 的三个方法有严格先后顺序
            if (owner.Name == "NovaAssets")
            {
                if (method.Name == "LoadAsync" || method.Name == "PreloadAsync")
                    result.Add("必须先 await NovaAssets.InitializeAsync() 完成");

                if (method.Name == "InitializeAsync")
                    result.Add("若需要远端更新，应先 await NovaAssets.UpdateAsync()");
            }

            // ③ UI 相关：必须先启动完成，否则 UIManager 为 null
            if (owner.Name == "UIManager" && !result.Any(p => p.Contains("启动")))
                result.Add("GameBootstrap 启动完成（IsBooted=true）后调用");

            return result.Distinct(StringComparer.Ordinal);
        }

        private static string CleanComment(string line)
        {
            var s = line.Trim();

            while (s.StartsWith("///") || s.StartsWith("//") || s.StartsWith("*") || s.StartsWith("/*"))
                s = s.Substring(s.StartsWith("/*") ? 2 : (s.StartsWith("///") || s.StartsWith("//") ? 2 : 1)).Trim();

            return s.TrimEnd('*', '/', ' ').Trim();
        }

        // ── example：可编译即可用 ────────────────────────────

        /// <summary>
        /// 生成调用示例。
        ///
        /// 关键约束：**示例必须是真能编译的调用形态**。
        /// 之前 Specs 里写的 `await windowMgr.OpenAsync("ui_hero_awaken", heroId)`
        /// 引用了不存在的 API，比没有示例更糟——AI 会照抄然后编译失败。
        /// </summary>
        private static string BuildExample(Type owner, MethodInfo method)
        {
            var ps = method.GetParameters();

            // 静态类（NovaAssets）直接类名调用；实例方法写成 Svc 占位。
            var receiver = method.IsStatic ? owner.Name : "svc_" + owner.Name;

            var args = ps.Select(p =>
            {
                // 可选参数直接省略，示例更短且必定合法
                if (p.HasDefaultValue) return null;

                // out/ref 参数不能用普通占位值。out discard 在 Unity C# 版本中可编译，
                // 也避免生成示例依赖额外的局部变量声明。
                if (p.IsOut || p.ParameterType.IsByRef) return "out _";

                var n = p.ParameterType.Name;

                if (n == "String") return "\"example\"";
                if (n == "Int32") return "0";
                if (n == "Single") return "0f";
                if (n == "Boolean") return "false";
                if (n == "CancellationToken") return "ct";
                if (p.ParameterType.IsEnum) return p.ParameterType.Name + "." + Enum.GetNames(p.ParameterType)[0];
                if (p.ParameterType.IsValueType) return "default";

                return "null";
            }).Where(a => a != null).ToList();

            // 去掉尾部被省略的可选参数留下的空洞（HasDefaultValue 的返回 null 已经过滤）
            var call = $"{receiver}.{method.Name}({string.Join(", ", args)})";

            var isAsync = method.ReturnType.Name == "UniTask"
                          || (method.ReturnType.IsGenericType && method.ReturnType.Name.StartsWith("UniTask", StringComparison.Ordinal));

            return isAsync ? $"await {call};" : call + ";";
        }

        // ── callers：反向索引 ────────────────────────────────

        /// <summary>
        /// 从调用图 calls.json 反查「谁调用了这个接口」。
        /// 调用图不存在时跳过，不阻断 manifest 生成。
        /// </summary>
        private static void AttachCallers(List<ApiInfo> apis)
        {
            var callsPath = Path.Combine(GraphDir, "calls.json");
            if (!File.Exists(callsPath)) return;

            string json;
            try { json = File.ReadAllText(callsPath); }
            catch { return; }

            // calls.json 结构：{ "edges": [ { "from": "Class", "to": "Class", "kind": "..." } ] }
            // 这里按「方法名出现在边的目标类里」做近似归属：
            // 精度取决于调用图粒度（当前是类级），足以回答「改这个接口影响哪些类」。
            foreach (var api in apis)
            {
                var token = "\"" + api.Owner + "\"";

                var idx = 0;
                while ((idx = json.IndexOf(token, idx, StringComparison.Ordinal)) >= 0)
                {
                    // 往前找这条边所属的 from 字段
                    var fromIdx = json.LastIndexOf("\"from\"", idx, StringComparison.Ordinal);
                    if (fromIdx < 0) { idx += token.Length; continue; }

                    var colon = json.IndexOf(':', fromIdx);
                    if (colon < 0) { idx += token.Length; continue; }

                    var q1 = json.IndexOf('"', colon + 1);
                    if (q1 < 0) { break; }

                    var q2 = json.IndexOf('"', q1 + 1);
                    if (q2 < 0) { break; }

                    var caller = json.Substring(q1 + 1, q2 - q1 - 1);

                    if (!string.Equals(caller, api.Owner, StringComparison.Ordinal) &&
                        !api.Callers.Contains(caller))
                    {
                        api.Callers.Add(caller);
                    }

                    idx += token.Length;
                }
            }
        }

        private static List<ModuleInfo> CollectModules()
        {
            var result = new List<ModuleInfo>();

            foreach (var type in TypeCache.GetTypesWithAttribute<GameModuleAttribute>())
            {
                var attr = type.GetCustomAttribute<GameModuleAttribute>();
                if (attr == null) continue;

                var info = new ModuleInfo
                {
                    Name = attr.Name,
                    ClassName = type.Name,
                    HotUpdate = attr.HotUpdate,
                };

                info.Depends.AddRange(attr.Depends ?? Array.Empty<string>());
                result.Add(info);
            }

            return result;
        }

        // ── 源码辅助（Layer / PrefabPath 等是表达式体，反射拿不到值） ──

        private static readonly Dictionary<string, string> SourceCache = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// 找到声明该类型的源码。
        ///
        /// 注意：AssetDatabase.FindAssets 按**文件名**匹配，不是内容。
        /// 所以 "PacketPart t:MonoScript" 找不到 PlayerParts.cs（一个文件写了多个类）。
        /// 这里改为遍历 Runtime 下的 .cs 全量扫描一次并缓存，避免每个类型都扫盘。
        /// </summary>
        private static string FindSource(Type type)
        {
            if (SourceCache.TryGetValue(type.Name, out var cached)) return cached;

            if (SourceCache.Count == 0) IndexSources();

            return SourceCache.TryGetValue(type.Name, out var found) ? found : null;
        }

        private static void IndexSources()
        {
            var roots = new[]
            {
                "Assets/Nova/Runtime",
                "Assets/Nova/Editor",
            };

            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;

                foreach (var path in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
                {
                    var normalized = path.Replace('\\', '/');

                    if (normalized.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)) continue;
                    if (normalized.Contains("/Generated/") &&
                        !normalized.StartsWith(SpecToCodeGenerator.BusinessOutputDir + "/", StringComparison.Ordinal) &&
                        !normalized.StartsWith(SpecToCodeGenerator.OutputDir + "/", StringComparison.Ordinal)) continue;

                    string text;
                    try { text = File.ReadAllText(path); }
                    catch { continue; }

                    foreach (System.Text.RegularExpressions.Match m in
                             System.Text.RegularExpressions.Regex.Matches(
                                 text, @"(?:public|internal)\s+(?:sealed\s+)?(?:partial\s+)?class\s+(\w+)"))
                    {
                        var name = m.Groups[1].Value;
                        if (!SourceCache.ContainsKey(name) || text.StartsWith(SpecToCodeGenerator.Header, StringComparison.Ordinal))
                            SourceCache[name] = text;
                    }
                }
            }
        }

        /// <summary>按类名取缓存源码（同类型重载，供 Name 查询）。</summary>
        private static string FindSourceByName(string className)
        {
            if (SourceCache.Count == 0) IndexSources();
            return SourceCache.TryGetValue(className, out var found) ? found : null;
        }

        private static string ExtractMember(string source, string pattern)
        {
            var m = System.Text.RegularExpressions.Regex.Match(source, pattern);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>
        /// 截取指定类的类体。
        ///
        /// 必要原因：多个类常写在同一个 .cs 里（如 HeroPart + PacketPart），
        /// 直接在整文件上匹配会持续命中第一个类，导致后者的属性被错读。
        /// </summary>
        private static string ExtractClassBody(string source, string className)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(className)) return null;

            var decl = System.Text.RegularExpressions.Regex.Match(
                source, @"(?:public|internal)\s+(?:sealed\s+)?(?:partial\s+)?class\s+" + className + @"\b");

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

        // ── 输出 ─────────────────────────────────────────────

        private static void WriteManifestJson(
            List<WindowInfo> windows,
            List<PartInfo> parts,
            List<ApiInfo> apis,
            List<ModuleInfo> modules)
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"schemaVersion\": \"{SchemaVersion}\",");
            sb.AppendLine($"  \"generatedAt\": \"{DateTime.UtcNow:o}\",");
            sb.AppendLine($"  \"unityVersion\": \"{Application.unityVersion}\",");

            sb.AppendLine("  \"windows\": [");
            WriteArray(sb, windows, (w, last) =>
            {
                sb.AppendLine("    {");
                sb.AppendLine($"      \"module\": \"{Esc(w.Module)}\",");
                sb.AppendLine($"      \"class\": \"{Esc(w.ClassName)}\",");
                sb.AppendLine($"      \"namespace\": \"{Esc(w.Namespace)}\",");
                sb.AppendLine($"      \"layer\": \"{Esc(w.Layer)}\",");
                sb.AppendLine($"      \"fullScreen\": {Bool(w.FullScreen)},");
                sb.AppendLine($"      \"usesPrefab\": {Bool(w.UsesPrefab)},");
                sb.AppendLine($"      \"prefab\": \"{Esc(w.PrefabPath)}\",");
                sb.Append($"      \"binds\": {StrArray(w.Binds)},").AppendLine();
                sb.Append($"      \"events\": {StrArray(w.Events)}").AppendLine();
                sb.Append("    }").AppendLine(last ? "" : ",");
            });
            sb.AppendLine("  ],");

            sb.AppendLine("  \"parts\": [");
            WriteArray(sb, parts, (p, last) =>
            {
                sb.AppendLine("    {");
                sb.AppendLine($"      \"key\": \"{Esc(p.Key)}\",");
                sb.AppendLine($"      \"class\": \"{Esc(p.ClassName)}\",");
                sb.AppendLine($"      \"resetPolicy\": \"{Esc(p.ResetPolicy)}\",");
                sb.Append($"      \"members\": {StrArray(p.PublicMembers)}").AppendLine();
                sb.Append("    }").AppendLine(last ? "" : ",");
            });
            sb.AppendLine("  ],");

            sb.AppendLine("  \"apis\": [");
            WriteArray(sb, apis, (a, last) =>
            {
                sb.AppendLine("    {");
                sb.AppendLine($"      \"name\": \"{Esc(a.Name)}\",");
                sb.AppendLine($"      \"owner\": \"{Esc(a.Owner)}\",");
                sb.AppendLine($"      \"summary\": \"{Esc(a.Summary)}\",");
                sb.AppendLine($"      \"parameters\": \"{Esc(a.Parameters)}\",");
                sb.AppendLine($"      \"returns\": \"{Esc(a.Returns)}\",");
                sb.AppendLine($"      \"stability\": \"{Esc(a.Stability)}\",");
                sb.Append($"      \"preconditions\": {StrArray(a.Preconditions)},").AppendLine();
                sb.Append($"      \"callers\": {StrArray(a.Callers)},").AppendLine();
                sb.AppendLine($"      \"example\": \"{Esc(a.Example)}\"");
                sb.Append("    }").AppendLine(last ? "" : ",");
            });
            sb.AppendLine("  ],");

            sb.AppendLine("  \"modules\": [");
            WriteArray(sb, modules, (m, last) =>
            {
                sb.AppendLine("    {");
                sb.AppendLine($"      \"name\": \"{Esc(m.Name)}\",");
                sb.AppendLine($"      \"class\": \"{Esc(m.ClassName)}\",");
                sb.AppendLine($"      \"hotUpdate\": {Bool(m.HotUpdate)},");
                sb.Append($"      \"depends\": {StrArray(m.Depends)}").AppendLine();
                sb.Append("    }").AppendLine(last ? "" : ",");
            });
            sb.AppendLine("  ]");

            sb.AppendLine("}");

            File.WriteAllText(Path.Combine(ApiDir, "manifest.json"), sb.ToString());
        }

        private static void WriteArray<T>(StringBuilder sb, List<T> items, Action<T, bool> write)
        {
            for (var i = 0; i < items.Count; i++)
                write(items[i], i == items.Count - 1);
        }

        private static void WriteManifestMarkdown(
            List<WindowInfo> windows,
            List<PartInfo> parts,
            List<ApiInfo> apis,
            List<ModuleInfo> modules)
        {
            var sb = new StringBuilder();

            sb.AppendLine("# Nova 接口清单");
            sb.AppendLine();
            sb.AppendLine($"> 自动生成于 {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC，**请勿手改**。");
            sb.AppendLine($"> 重新生成：菜单 `Nova → AI → Generate API Manifest`");
            sb.AppendLine();
            sb.AppendLine("## 统计");
            sb.AppendLine();
            sb.AppendLine("| 类别 | 数量 |");
            sb.AppendLine("|---|---|");
            sb.AppendLine($"| UI 窗口 | {windows.Count} |");
            sb.AppendLine($"| 数据分片 | {parts.Count} |");
            sb.AppendLine($"| 公开接口 | {apis.Count} |");
            sb.AppendLine($"| 业务模块 | {modules.Count} |");
            sb.AppendLine();

            sb.AppendLine("## UI 窗口");
            sb.AppendLine();
            sb.AppendLine("| 模块 | 类 | 层级 | 全屏 | Prefab | 绑定控件 |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var w in windows)
                sb.AppendLine($"| `{w.Module}` | `{w.ClassName}` | {w.Layer} | {Bool(w.FullScreen)} | " +
                              $"`{w.PrefabPath}` | {w.Binds.Count} |");
            sb.AppendLine();

            sb.AppendLine("## 数据分片");
            sb.AppendLine();
            sb.AppendLine("| Key | 类 | 重置策略 | 成员 |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var p in parts)
                sb.AppendLine($"| `{p.Key}` | `{p.ClassName}` | {p.ResetPolicy} | {string.Join(", ", p.PublicMembers)} |");
            sb.AppendLine();

            sb.AppendLine("## 公开接口");
            sb.AppendLine();
            if (apis.Count == 0)
            {
                sb.AppendLine("_暂无 `[GameApi]` 标注的方法。_");
            }
            else
            {
                sb.AppendLine("| 接口 | 所属 | 说明 | 返回 | 被调用方 |");
                sb.AppendLine("|---|---|---|---|---|");
                foreach (var a in apis)
                {
                    var callers = a.Callers.Count == 0 ? "—" : string.Join(", ", a.Callers);
                    sb.AppendLine($"| `{a.Name}` | `{a.Owner}` | {a.Summary} | `{a.Returns}` | {callers} |");
                }

                sb.AppendLine();
                sb.AppendLine("### 调用前置条件与示例");
                sb.AppendLine();

                foreach (var a in apis)
                {
                    sb.AppendLine($"#### `{a.Owner}.{a.Name}`");
                    sb.AppendLine();

                    if (a.Preconditions.Count > 0)
                    {
                        sb.AppendLine("前置条件：");
                        foreach (var p in a.Preconditions) sb.AppendLine($"- {p}");
                        sb.AppendLine();
                    }
                    else
                    {
                        sb.AppendLine("前置条件：无");
                        sb.AppendLine();
                    }

                    sb.AppendLine("```csharp");
                    sb.AppendLine(a.Example);
                    sb.AppendLine("```");
                    sb.AppendLine();
                }
            }

            File.WriteAllText(Path.Combine(ApiDir, "manifest.md"), sb.ToString());
        }

        private static void WriteDependencyGraph(List<WindowInfo> windows, List<PartInfo> parts)
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"generatedAt\": \"{DateTime.UtcNow:o}\",");

            sb.AppendLine("  \"windowToEvent\": [");
            var pairs = new List<string>();

            foreach (var w in windows)
                foreach (var e in w.Events)
                    pairs.Add($"    {{ \"from\": \"{Esc(w.Module)}\", \"to\": \"{Esc(e)}\", \"kind\": \"event\" }}");

            sb.AppendLine(string.Join(",\n", pairs));
            sb.AppendLine("  ],");

            sb.AppendLine("  \"summary\": {");
            sb.AppendLine($"    \"windows\": {windows.Count},");
            sb.AppendLine($"    \"parts\": {parts.Count}");
            sb.AppendLine("  }");
            sb.AppendLine("}");

            File.WriteAllText(Path.Combine(GraphDir, "deps.json"), sb.ToString());
        }

        // ── 小工具 ───────────────────────────────────────────

        private static string Bool(bool v) => v ? "true" : "false";

        private static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
        }

        private static string StrArray(IEnumerable<string> items)
        {
            var arr = items?.ToArray() ?? Array.Empty<string>();
            return "[" + string.Join(", ", arr.Select(i => "\"" + Esc(i) + "\"")) + "]";
        }
    }
}
#endif
