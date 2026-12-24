#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Nova.Tests.Editor")]

namespace Nova.Editor.Analyzers
{
    /// <summary>
    /// Static checker for the eight layers documented in Docs/01_分层设计.md.
    /// It checks both Unity asmdef references and source namespace references.
    /// Source checks are lexical because this project does not ship a Roslyn analyzer.
    /// </summary>
    public static class NovaLayerDependencyValidator
    {
        private const string RuntimeRoot = "Assets/Nova/Runtime";
        private const string NovaRoot = "Assets/Nova";
        private const string ReportPath = "Library/Nova/layer-dependency-report.json";

        public enum Severity { Info, Warning, Error }

        [Serializable]
        public sealed class Finding
        {
            public string severity;
            public string rule;
            public string file;
            public int line;
            public string fromLayer;
            public string toLayer;
            public string message;
        }

        [Serializable]
        public sealed class Report
        {
            public string checkedAtUtc;
            public int sourceFiles;
            public int skippedTestFiles;
            public int asmdefCount;
            public bool passed;
            public List<Finding> findings = new List<Finding>();
        }

        [Serializable]
        private sealed class Asmdef
        {
            public string name;
            public string[] references;
            public bool noEngineReferences;
            public string[] includePlatforms;
        }

        private sealed class AsmdefNode
        {
            public string Name;
            public string Path;
            public string[] References;
            public Asmdef Definition;
        }

        // Rule table transcribed from the dependency matrix at the end of Docs/01_分层设计.md.
        // Indexes are L1..L8, where L8 is Business as named in that matrix.
        private static readonly bool[,] Allowed =
        {
            // to:       L1      L2      L3      L4      L5      L6      L7      L8
            /* L1 */ { false,  false,  false,  false,  false,  false,  false,  false },
            /* L2 */ { true,   false,  false,  false,  false,  false,  false,  false },
            /* L3 */ { true,   false,  false,  true,   false,  false,  false,  false },
            /* L4 */ { true,   false,  false,  false,  false,  false,  false,  false },
            /* L5 */ { true,   false,  true,   true,   false,  false,  false,  false },
            /* L6 */ { true,   true,   true,   true,   true,   false,  false,  false },
            /* L7 */ { true,   true,   true,   true,   true,   false,  false,  false },
            /* L8 */ { true,   true,   true,   true,   true,   true,   true,   false },
        };

        private static readonly string[] LayerNames =
        {
            "L1 Core", "L2 Assets", "L3 Data", "L4 Events",
            "L5 Network", "L6 UI", "L7 Services", "L8 Business",
        };

        // Explicit composition-root exceptions. Each exception is narrow and appears in the report.
        // Other Services -> UI references (for example JumpService/PopupManager) remain violations.
        private static readonly Dictionary<string, (int Target, string Reason)> SourceExceptions = new(StringComparer.Ordinal)
        {
            ["Assets/Nova/Runtime/Framework/Data/LocalSaveStore.cs"] =
                (1, "Save storage uses the WebGL persistence bridge exposed by the asset layer."),
            ["Assets/Nova/Runtime/Framework/Services/StartupScreenBootStep.cs"] =
                (5, "The startup composition step owns the optional UI screen lifecycle."),
            ["Assets/Nova/Runtime/Framework/Services/GameBootstrap.cs"] =
                (5, "Composition root assembles all layers during startup and owns the Unity frame loop."),
            ["Assets/Nova/Runtime/Framework/Services/BootSteps.cs"] =
                (5, "Composition steps wire layer implementations in the startup pipeline."),
        };

        [MenuItem("Nova/AI/Validate Eight-Layer Dependencies")]
        public static void ValidateFromMenu() => ValidateCurrentProject(exitBatch: false);

        /// <summary>Batch entry point: -executeMethod Nova.Editor.Analyzers.NovaLayerDependencyValidator.ValidateBatch</summary>
        public static void ValidateBatch() => ValidateCurrentProject(exitBatch: true);

        public static Report ValidateCurrentProject(bool exitBatch = false)
        {
            var report = new Report { checkedAtUtc = DateTime.UtcNow.ToString("o") };
            ScanSources(report);
            ScanAsmdefs(report);
            report.passed = report.findings.All(f => f.severity != Severity.Error.ToString());

            Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
            File.WriteAllText(ReportPath, ToJson(report), new UTF8Encoding(false));
            var errors = report.findings.Count(f => f.severity == Severity.Error.ToString());
            var warnings = report.findings.Count(f => f.severity == Severity.Warning.ToString());
            var summary = $"[NovaLayerDependencyValidator] {(report.passed ? "PASS" : "FAIL")} " +
                          $"sourceFiles={report.sourceFiles} skippedTestFiles={report.skippedTestFiles} " +
                          $"asmdefs={report.asmdefCount} errors={errors} warnings={warnings} report={ReportPath}";

            if (errors == 0 && warnings == 0) Debug.Log(summary);
            else if (errors > 0) Debug.LogError(summary + "\n" + FormatFindings(report));
            else Debug.LogWarning(summary + "\n" + FormatFindings(report));

            if (exitBatch && Application.isBatchMode)
                EditorApplication.Exit(errors == 0 ? 0 : 1);
            return report;
        }

        private static void ScanSources(Report report)
        {
            if (!Directory.Exists(RuntimeRoot))
            {
                Add(report, Severity.Error, "LAYER_ROOT_MISSING", RuntimeRoot, 0, null, null,
                    "Runtime source root was not found.");
                return;
            }

            foreach (var absolute in Directory.GetFiles(RuntimeRoot, "*.cs", SearchOption.AllDirectories))
            {
                var path = Normalize(absolute);
                if (path.Contains("/Generated/") || path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)) continue;

                var source = File.ReadAllText(absolute);
                if (IsTestOrProbe(path, source))
                {
                    report.skippedTestFiles++;
                    continue;
                }

                var from = LayerForPath(path);
                if (from < 0) continue;
                report.sourceFiles++;

                report.findings.AddRange(AnalyzeSourceFixture(path, source));
            }
        }

        private static void ScanAsmdefs(Report report)
        {
            var nodes = new Dictionary<string, AsmdefNode>(StringComparer.Ordinal);
            foreach (var file in Directory.GetFiles(NovaRoot, "*.asmdef", SearchOption.AllDirectories))
            {
                Asmdef definition;
                try { definition = JsonUtility.FromJson<Asmdef>(File.ReadAllText(file)); }
                catch (Exception ex)
                {
                    Add(report, Severity.Error, "ASMDEF_INVALID", Normalize(file), 0, null, null,
                        "Could not parse asmdef: " + ex.Message);
                    continue;
                }

                if (definition == null || string.IsNullOrEmpty(definition.name))
                {
                    Add(report, Severity.Error, "ASMDEF_INVALID", Normalize(file), 0, null, null,
                        "Asmdef has no assembly name.");
                    continue;
                }

                if (nodes.ContainsKey(definition.name))
                {
                    Add(report, Severity.Error, "ASMDEF_DUPLICATE", Normalize(file), 0, null, null,
                        "Duplicate assembly name " + definition.name);
                    continue;
                }

                nodes.Add(definition.name, new AsmdefNode
                {
                    Name = definition.name,
                    Path = Normalize(file),
                    References = definition.references ?? Array.Empty<string>(),
                    Definition = definition,
                });
            }

            report.asmdefCount = nodes.Count;
            foreach (var node in nodes.Values)
            {
                foreach (var rawReference in node.References)
                {
                    var reference = rawReference.StartsWith("GUID:", StringComparison.Ordinal)
                        ? ResolveGuidReference(rawReference.Substring(5), nodes)
                        : rawReference;

                    if (string.IsNullOrEmpty(reference) || !reference.StartsWith("Nova.", StringComparison.Ordinal)) continue;
                    if (!nodes.ContainsKey(reference))
                        Add(report, Severity.Error, "ASMDEF_REFERENCE_MISSING", node.Path, 0, node.Name, reference,
                            "Assembly references a Nova asmdef that was not found.");
                    else if (!AssemblyDependencyAllowed(node.Name, reference))
                        Add(report, Severity.Error, "ASMDEF_LAYER_DEPENDENCY", node.Path, 0, node.Name, reference,
                            "Asmdef reference crosses the documented layer matrix in a forbidden direction.");
                }
            }

            var cycle = FindCycle(nodes.Keys, name =>
            {
                var dependencies = new List<string>();
                foreach (var reference in nodes[name].References)
                {
                    var resolved = reference.StartsWith("GUID:", StringComparison.Ordinal)
                        ? ResolveGuidReference(reference.Substring(5), nodes)
                        : reference;
                    if (!string.IsNullOrEmpty(resolved) && nodes.ContainsKey(resolved)) dependencies.Add(resolved);
                }
                return dependencies;
            });
            if (!string.IsNullOrEmpty(cycle))
                Add(report, Severity.Error, "ASMDEF_CYCLE", RuntimeRoot, 0, null, null,
                    "Assembly dependency cycle: " + cycle);

            // The code has eight logical layers but L2-L7 currently share Nova.Framework.asmdef.
            // This prevents assembly references alone from enforcing their layer boundaries.
            var framework = nodes.Values.FirstOrDefault(n => n.Name == "Nova.Framework");
            if (framework != null)
                Add(report, Severity.Warning, "ASMDEF_LAYER_COLLAPSE", framework.Path, 0,
                    "L2-L7", "Nova.Framework",
                    "Assets, Data, Events, Network, UI, and Services share one asmdef. Source-level checks are required until these layers are split into assemblies.");

            var core = nodes.Values.FirstOrDefault(n => n.Name == "Nova.Core");
            if (core != null && !core.Definition.noEngineReferences)
                Add(report, Severity.Error, "ASMDEF_CORE_ENGINE", core.Path, 0, "L1 Core", "UnityEngine",
                    "Nova.Core.asmdef must set noEngineReferences=true.");
        }

        internal static string FindCycle(IEnumerable<string> names, Func<string, IEnumerable<string>> dependencies)
        {
            var state = new Dictionary<string, int>(StringComparer.Ordinal);
            var stack = new List<string>();

            string Visit(string name)
            {
                state.TryGetValue(name, out var value);
                if (value == 2) return null;
                if (value == 1)
                {
                    var start = stack.IndexOf(name);
                    return string.Join(" -> ", stack.Skip(Math.Max(start, 0)).Concat(new[] { name }));
                }

                state[name] = 1;
                stack.Add(name);
                foreach (var dependency in dependencies(name))
                {
                    var cycle = Visit(dependency);
                    if (!string.IsNullOrEmpty(cycle)) return cycle;
                }
                stack.RemoveAt(stack.Count - 1);
                state[name] = 2;
                return null;
            }

            foreach (var name in names.OrderBy(x => x, StringComparer.Ordinal))
            {
                var cycle = Visit(name);
                if (!string.IsNullOrEmpty(cycle)) return cycle;
            }
            return null;
        }

        private static string ResolveGuidReference(string guid, Dictionary<string, AsmdefNode> nodes)
        {
            foreach (var node in nodes.Values)
            {
                var meta = node.Path + ".meta";
                if (!File.Exists(meta)) continue;
                if (Regex.IsMatch(File.ReadAllText(meta), @"(?m)^guid:\s*" + Regex.Escape(guid) + @"\s*$"))
                    return node.Name;
            }
            return null;
        }

        private sealed class NamespaceRef
        {
            public string Namespace;
        }

        private static List<NamespaceRef> ExtractNovaNamespaces(string source)
        {
            var found = new Dictionary<string, NamespaceRef>(StringComparer.Ordinal);
            foreach (Match match in Regex.Matches(source,
                @"(?m)^\s*using\s+(?:static\s+)?(Nova\.(?:Core|Framework|Business|Hotfix|Components)(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\s*;"))
                found[match.Groups[1].Value] = new NamespaceRef { Namespace = match.Groups[1].Value };

            foreach (Match match in Regex.Matches(source,
                @"\b(Nova\.(?:Core|Framework|Business|Hotfix|Components)(?:\.[A-Za-z_][A-Za-z0-9_]*)+)") )
                found[match.Groups[1].Value] = new NamespaceRef { Namespace = match.Groups[1].Value };

            return found.Values.ToList();
        }

        private static int LayerForNamespace(string ns)
        {
            if (ns == "Nova.Core" || ns.StartsWith("Nova.Core.", StringComparison.Ordinal)) return 0;
            if (ns.StartsWith("Nova.Framework.Assets", StringComparison.Ordinal)) return 1;
            if (ns.StartsWith("Nova.Framework.Data", StringComparison.Ordinal)) return 2;
            if (ns.StartsWith("Nova.Framework.Events", StringComparison.Ordinal)) return 3;
            if (ns.StartsWith("Nova.Framework.Network", StringComparison.Ordinal)) return 4;
            if (ns.StartsWith("Nova.Framework.UI", StringComparison.Ordinal)) return 5;
            if (ns.StartsWith("Nova.Framework.Services", StringComparison.Ordinal)) return 6;
            if (ns.StartsWith("Nova.Business", StringComparison.Ordinal) || ns.StartsWith("Nova.Hotfix", StringComparison.Ordinal)) return 7;
            return -1;
        }

        internal static bool IsDependencyAllowed(int fromLayer, int toLayer)
        {
            if (fromLayer < 0 || fromLayer >= LayerNames.Length || toLayer < 0 || toLayer >= LayerNames.Length)
                return false;
            return Allowed[fromLayer, toLayer];
        }

        private static int[] AssemblyLayers(string assemblyName)
        {
            switch (assemblyName)
            {
                case "Nova.Core": return new[] { 0 };
                case "Nova.Framework": return new[] { 1, 2, 3, 4, 5, 6 };
                case "Nova.Business":
                case "Nova.Hotfix": return new[] { 7 };
                default: return null; // Editor tooling is outside the runtime layer graph.
            }
        }

        internal static bool AssemblyDependencyAllowed(string fromAssembly, string toAssembly)
        {
            // Runtime code must not depend on tooling, test fixtures or optional adapters.
            // Applications may explicitly opt into an adapter.
            bool IsTooling(string name) => name == "Nova.Editor" ||
                name.StartsWith("Nova.Editor.", StringComparison.Ordinal) ||
                name.StartsWith("Nova.Tests.", StringComparison.Ordinal) ||
                name.EndsWith(".Tests", StringComparison.Ordinal);
            if (!IsTooling(fromAssembly) && IsTooling(toAssembly)) return false;
            if ((fromAssembly == "Nova.Core" || fromAssembly == "Nova.Framework") &&
                toAssembly.StartsWith("Nova.", StringComparison.Ordinal) &&
                toAssembly != "Nova.Components" && AssemblyLayers(toAssembly) == null)
                return false;
            if ((fromAssembly.StartsWith("Nova.Rendering.", StringComparison.Ordinal) ||
                 fromAssembly.StartsWith("Nova.ReleaseCrypto.", StringComparison.Ordinal)) &&
                (toAssembly == "Nova.Business" || toAssembly == "Nova.Hotfix"))
                return false;
            // The hotfix entry is the application factory and intentionally constructs
            // the project application. This is the one Business dependency owned by Hotfix.
            if (fromAssembly == "Nova.Hotfix" && toAssembly == "Nova.Business")
                return true;
            // Nova.Components is a Unity-based leaf assembly. It cannot depend on Nova runtime assemblies.
            // Core is engine-independent, while higher runtime layers may consume the leaf components.
            if (fromAssembly == "Nova.Components")
                return false;
            if (toAssembly == "Nova.Components")
            {
                var sourceLayers = AssemblyLayers(fromAssembly);
                return sourceLayers == null || fromAssembly == "Nova.Framework" ||
                       fromAssembly == "Nova.Business" || fromAssembly == "Nova.Hotfix";
            }

            var fromLayers = AssemblyLayers(fromAssembly);
            var toLayers = AssemblyLayers(toAssembly);
            if (fromLayers == null || toLayers == null) return true;

            foreach (var from in fromLayers)
                foreach (var to in toLayers)
                    if (!IsDependencyAllowed(from, to)) return false;
            return true;
        }

        internal static List<Finding> AnalyzeSourceFixture(string path, string source)
        {
            var result = new List<Finding>();
            var normalized = Normalize(path);
            var from = LayerForPath(normalized);
            if (from < 0 || string.IsNullOrEmpty(source)) return result;

            var visible = StripCommentsAndStrings(source);
            foreach (var reference in ExtractNovaNamespaces(visible))
            {
                if (reference.Namespace == "Nova.Components" ||
                    reference.Namespace.StartsWith("Nova.Components.", StringComparison.Ordinal))
                {
                    if (from == 0)
                    {
                        result.Add(new Finding
                        {
                            severity = Severity.Error.ToString(),
                            rule = "LAYER_DEPENDENCY",
                            file = normalized,
                            line = FindUsingLine(source, reference.Namespace),
                            fromLayer = "L1 Core",
                            toLayer = "Nova.Components",
                            message = "Nova.Core cannot depend on the Unity-based Nova.Components assembly.",
                        });
                    }
                    continue;
                }

                var to = LayerForNamespace(reference.Namespace);
                if (to < 0 || from == to || IsDependencyAllowed(from, to)) continue;

                if (SourceExceptions.TryGetValue(normalized, out var exception) && exception.Target == to)
                {
                    result.Add(new Finding
                    {
                        severity = Severity.Info.ToString(),
                        rule = "LAYER_EXCEPTION",
                        file = normalized,
                        line = FindUsingLine(source, reference.Namespace),
                        fromLayer = LayerNames[from],
                        toLayer = LayerNames[to],
                        message = $"Explicitly allowed composition-root dependency on {reference.Namespace}. {exception.Reason}",
                    });
                    continue;
                }

                result.Add(new Finding
                {
                    severity = Severity.Error.ToString(),
                    rule = "LAYER_DEPENDENCY",
                    file = normalized,
                    line = FindUsingLine(source, reference.Namespace),
                    fromLayer = LayerNames[from],
                    toLayer = LayerNames[to],
                    message = $"Dependency on {reference.Namespace} is forbidden by the Docs/01 layer matrix.",
                });
            }

            return result;
        }

        private static int LayerForPath(string path)
        {
            var p = path.Replace('\\', '/');
            if (p.Contains("/Core/")) return 0;
            if (p.Contains("/Framework/Assets/")) return 1;
            if (p.Contains("/Framework/Data/")) return 2;
            if (p.Contains("/Framework/Events/")) return 3;
            if (p.Contains("/Framework/Network/")) return 4;
            if (p.Contains("/Framework/UI/")) return 5;
            if (p.Contains("/Framework/Services/")) return 6;
            if (p.Contains("/Business/") || p.Contains("/Hotfix/")) return 7;
            return -1;
        }

        private static bool IsTestOrProbe(string path, string source)
        {
            var name = Path.GetFileName(path);
            if (name.IndexOf("SelfTest", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Probe", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Smoke", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Stress", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            // Editor-only test harness files are outside the player dependency surface.
            return source.TrimStart().StartsWith("#if UNITY_EDITOR", StringComparison.Ordinal) &&
                   source.TrimEnd().EndsWith("#endif", StringComparison.Ordinal);
        }

        private static string StripCommentsAndStrings(string source)
        {
            // Preserve newlines so the reported line still maps to the source.
            return Regex.Replace(source,
                @"//[^\r\n]*|/\*[\s\S]*?\*/|@?""(?:""""|\\.|[^""\\])*""|''(?:\\.|[^'\\])*''",
                match => Regex.Replace(match.Value, @"[^\r\n]", " "));
        }

        private static int FindUsingLine(string source, string ns)
        {
            var index = source.IndexOf(ns, StringComparison.Ordinal);
            if (index < 0) return 0;
            var line = 1;
            for (var i = 0; i < index; i++) if (source[i] == '\n') line++;
            return line;
        }

        private static void Add(Report report, Severity severity, string rule, string file, int line,
            string from, string to, string message)
        {
            report.findings.Add(new Finding
            {
                severity = severity.ToString(), rule = rule, file = file, line = line,
                fromLayer = from, toLayer = to, message = message,
            });
        }

        private static string Normalize(string path) => path.Replace('\\', '/');

        private static string FormatFindings(Report report)
        {
            var sb = new StringBuilder();
            foreach (var f in report.findings.OrderByDescending(f => f.severity, StringComparer.Ordinal)
                         .ThenBy(f => f.file, StringComparer.Ordinal).ThenBy(f => f.line))
                sb.AppendLine($"  [{f.severity}] {f.rule} {f.file}:{f.line} {f.fromLayer} -> {f.toLayer} {f.message}");
            return sb.ToString();
        }

        private static string ToJson(Report report)
        {
            var json = JsonUtility.ToJson(report, true);
            return json;
        }
    }

    /// <summary>Pure fixture tests for the layer map, allowed matrix, exceptions, and cycle detector.</summary>
    public static class NovaLayerDependencyValidatorSelfTest
    {
        [MenuItem("Nova/AI/Self-Test Eight-Layer Dependency Validator")]
        public static void RunFromMenu() => Run(batch: false);

        /// <summary>Batch entry point: -executeMethod Nova.Editor.Analyzers.NovaLayerDependencyValidatorSelfTest.RunBatch</summary>
        public static void RunBatch() => Run(batch: true);

        private static void Run(bool batch)
        {
            var failures = new List<string>();
            Check("fixture exists", File.Exists("Assets/Nova/Editor/Analyzers/NovaLayerDependencyValidator.cs"), failures);
            Check("eight layers documented", File.Exists("Assets/Nova/Docs/01_分层设计.md"), failures);
            Check("acyclic asmdef fixture accepted", NovaLayerDependencyValidator.FindCycle(
                new[] { "Core", "Framework", "Business" },
                name => name == "Framework" ? new[] { "Core" } : name == "Business" ? new[] { "Framework" } : Array.Empty<string>()) == null, failures);
            Check("cyclic asmdef fixture rejected", NovaLayerDependencyValidator.FindCycle(
                new[] { "A", "B" }, name => name == "A" ? new[] { "B" } : new[] { "A" }) == "A -> B -> A", failures);
            Check("Core to Assets forbidden", !NovaLayerDependencyValidator.IsDependencyAllowed(0, 1), failures);
            Check("Data to Events allowed", NovaLayerDependencyValidator.IsDependencyAllowed(2, 3), failures);
            Check("Services to UI forbidden", !NovaLayerDependencyValidator.IsDependencyAllowed(6, 5), failures);
            Check("Business to UI allowed", NovaLayerDependencyValidator.IsDependencyAllowed(7, 5), failures);
            Check("Framework asmdef to Core allowed", NovaLayerDependencyValidator.AssemblyDependencyAllowed("Nova.Framework", "Nova.Core"), failures);
            Check("Core asmdef to Framework forbidden", !NovaLayerDependencyValidator.AssemblyDependencyAllowed("Nova.Core", "Nova.Framework"), failures);
            Check("Framework asmdef to Components allowed", NovaLayerDependencyValidator.AssemblyDependencyAllowed("Nova.Framework", "Nova.Components"), failures);
            Check("Business asmdef to Components allowed", NovaLayerDependencyValidator.AssemblyDependencyAllowed("Nova.Business", "Nova.Components"), failures);
            Check("Hotfix asmdef to Components allowed", NovaLayerDependencyValidator.AssemblyDependencyAllowed("Nova.Hotfix", "Nova.Components"), failures);
            Check("Editor asmdef to Components allowed", NovaLayerDependencyValidator.AssemblyDependencyAllowed("Nova.Editor", "Nova.Components"), failures);
            Check("Component test asmdef to Components allowed", NovaLayerDependencyValidator.AssemblyDependencyAllowed("Nova.Components.Tests", "Nova.Components"), failures);
            Check("Core asmdef to Components forbidden", !NovaLayerDependencyValidator.AssemblyDependencyAllowed("Nova.Core", "Nova.Components"), failures);
            Check("Components asmdef has no Nova runtime dependency", !NovaLayerDependencyValidator.AssemblyDependencyAllowed("Nova.Components", "Nova.Framework"), failures);
            Check("composition-root exceptions explicit", File.ReadAllText("Assets/Nova/Editor/Analyzers/NovaLayerDependencyValidator.cs").Contains("GameBootstrap.cs"), failures);
            Check("validator reports collapsed framework asmdef", File.ReadAllText("Assets/Nova/Editor/Analyzers/NovaLayerDependencyValidator.cs").Contains("ASMDEF_LAYER_COLLAPSE"), failures);

            var result = NovaLayerDependencyValidator.ValidateCurrentProject(exitBatch: false);
            Check("project scan produced source files", result.sourceFiles > 20, failures);
            Check("project scan produced asmdefs", result.asmdefCount >= 4, failures);
            Check("project report records explicit exceptions", result.findings.Any(f => f.rule == "LAYER_EXCEPTION"), failures);
            Check("project scan passes source dependency gate", result.passed && !result.findings.Any(f => f.rule == "LAYER_DEPENDENCY"), failures);
            Check("independent forbidden fixture rejected", NovaLayerDependencyValidator.AnalyzeSourceFixture(
                "Assets/Nova/Runtime/Framework/Services/Fixture.cs", "using Nova.Framework.UI;").Any(f => f.rule == "LAYER_DEPENDENCY"), failures);
            Check("Core source cannot use Unity Components", NovaLayerDependencyValidator.AnalyzeSourceFixture(
                "Assets/Nova/Runtime/Core/Fixture.cs", "using Nova.Components;").Any(f => f.toLayer == "Nova.Components"), failures);
            Check("Business source can use Unity Components", !NovaLayerDependencyValidator.AnalyzeSourceFixture(
                "Assets/Nova/Runtime/Business/Fixture.cs", "using Nova.Components;").Any(f => f.rule == "LAYER_DEPENDENCY"), failures);
            Check("project report detects combined layer assembly", result.findings.Any(f => f.rule == "ASMDEF_LAYER_COLLAPSE"), failures);
            Check("composition root cannot depend on Business", NovaLayerDependencyValidator.AnalyzeSourceFixture(
                "Assets/Nova/Runtime/Framework/Services/GameBootstrap.cs", "using Nova.Business;")
                .Any(f => f.rule == "LAYER_DEPENDENCY"), failures);

            const int assertionCount = 28;
            var summary = $"[NovaLayerDependencyValidatorSelfTest] {(failures.Count == 0 ? "PASS" : "FAIL")} " +
                          $"assertions={assertionCount - failures.Count}/{assertionCount}";
            if (failures.Count == 0) Debug.Log(summary);
            else Debug.LogError(summary + "\n  " + string.Join("\n  ", failures));

            if (batch && Application.isBatchMode)
                EditorApplication.Exit(failures.Count == 0 ? 0 : 1);
        }

        private static void Check(string name, bool condition, List<string> failures)
        {
            if (!condition) failures.Add(name);
        }
    }
}
#endif
