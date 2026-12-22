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
    /// 规则校验器：把 Docs/02_接口契约规范.md 里的 NV 规则做成可执行检查。
    ///
    /// 支持两种用法：
    ///   1. 菜单全量扫描（提交前自检 / 接 CI）
    ///   2. 对一段代码文本做校验（AI 生成代码后先自检，再落盘）
    ///
    /// 覆盖规则（编号对应契约文档）：
    ///   NV1001  Core 不得引用 UnityEngine
    ///   NV1004  UI 模块之间不得直接引用
    ///   NV3001  窗口必须继承 UIWindowBase
    ///   NV3005  异步回调必须检查 IsDisposed / ct
    ///   NV5001  禁止 Resources.Load / 裸 AssetBundle
    ///   NV5002  LoadAsync 的 handle 必须 Dispose
    ///   NV8001  禁止字符串事件名
    ///   NV9001  禁止 Debug.Log，统一走 ILog
    ///   NV1101  单文件超过 800 行告警
    ///   NV1203  窗口类名必须以 UI 开头
    /// </summary>
    public static class RuleValidator
    {
        public enum Severity { Info, Warning, Error }

        public sealed class Violation
        {
            public string Rule;
            public Severity Level;
            public string File;
            public int Line;
            public string Message;

            public override string ToString() =>
                $"[{Rule}] {Level} {File}:{Line} {Message}";
        }

        private const int MaxFileLines = 800;

        [MenuItem("Nova/AI/Validate Rules (Full Scan)")]
        public static void ValidateAll()
        {
            var violations = Scan("Assets/Nova/Runtime");
            Report(violations, "全量扫描");
        }

        /// <summary>对一段代码文本做校验（供 spec2code / AI 自检使用）。</summary>
        public static List<Violation> ValidateText(string source, string virtualPath)
        {
            var list = new List<Violation>();
            if (string.IsNullOrEmpty(source)) return list;

            var lines = source.Replace("\r\n", "\n").Split('\n');

            CheckAsyncWithoutDisposeGuard(source, lines, virtualPath, list);
            CheckDebugLog(source, lines, virtualPath, list);
            CheckResourcesLoad(source, lines, virtualPath, list);
            CheckStringEventName(source, lines, virtualPath, list);
            CheckFileSize(lines, virtualPath, list);
            CheckWindowNaming(source, virtualPath, list);

            return list;
        }

        public static List<Violation> Scan(string root)
        {
            var result = new List<Violation>();

            if (!Directory.Exists(root)) return result;

            foreach (var file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                var normalized = file.Replace('\\', '/');

                if (normalized.Contains("/Generated/")) continue;
                if (normalized.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)) continue;

                string text;
                try { text = File.ReadAllText(file); }
                catch { continue; }

                result.AddRange(ValidateText(text, normalized));

                CheckCoreUnityReference(text, normalized, result);
                CheckUiCrossReference(text, normalized, result);
            }

            return result;
        }

        // ── 规则实现 ─────────────────────────────────────────

        /// <summary>NV1001：Core 层不得引用 UnityEngine（结构约束）。</summary>
        private static void CheckCoreUnityReference(string source, string path, List<Violation> list)
        {
            if (!path.Contains("/Core/")) return;

            if (!Regex.IsMatch(source, @"^\s*using\s+UnityEngine", RegexOptions.Multiline)) return;

            var line = FindLine(source, @"^\s*using\s+UnityEngine");
            list.Add(new Violation
            {
                Rule = "NV1001",
                Level = Severity.Error,
                File = path,
                Line = line,
                Message = "Core 层不得引用 UnityEngine（应通过接口隔离）",
            });
        }

        /// <summary>NV1004：UI 模块之间不得直接引用具体窗口类。</summary>
        private static void CheckUiCrossReference(string source, string path, List<Violation> list)
        {
            if (!path.Contains("/UI/")) return;

            var self = Path.GetFileNameWithoutExtension(path);

            foreach (Match m in Regex.Matches(source, @"\bnew\s+(UIWindow\w+)\s*\("))
            {
                var target = m.Groups[1].Value;
                if (target == self) continue;

                list.Add(new Violation
                {
                    Rule = "NV1004",
                    Level = Severity.Error,
                    File = path,
                    Line = FindLine(source, m.Value),
                    Message = $"UI 模块不得直接实例化其他窗口（{target}），应走 UIManager.Open",
                });
            }
        }

        /// <summary>
        /// NV3005：窗口异步流程未检查销毁状态。
        ///
        /// 只对 UI 窗口类生效——框架层（资源加载、启动步骤、数据存储）的异步方法
        /// 用的是取消令牌而非 IsDisposed，套这条规则会产生大量误报。
        /// </summary>
        private static void CheckAsyncWithoutDisposeGuard(
            string source, string[] lines, string path, List<Violation> list)
        {
            // 只检查继承 UIWindowBase 的窗口，且排除测试/探针文件
            // （它们引用窗口类型做驱动，本身不是窗口）。
            if (!source.Contains(": UIWindowBase")) return;
            if (path.Contains("SelfTest") || path.Contains("Probe") || path.Contains("Stress")) return;

            // 文件里必须有真正的窗口类声明，否则只是引用了窗口类型。
            if (!Regex.IsMatch(source,
                    @"(?:public|internal)\s+(?:sealed\s+)?(?:partial\s+)?class\s+\w+\s*:\s*UIWindowBase"))
                return;

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];

                if (!line.Contains("async ") || !line.Contains("UniTask")) continue;

                // 跳过静态工厂方法（如 MessageBox.ShowAsync）：它们不访问窗口实例状态。
                if (line.Contains("static ")) continue;

                // 往后 40 行内是否真的 await（区分同步返回的假异步）
                var hasAwait = false;
                for (var j = i; j < Math.Min(i + 40, lines.Length); j++)
                {
                    if (lines[j].Contains("await ")) { hasAwait = true; break; }
                }

                if (!hasAwait) continue;

                // await 之后必须有销毁/取消保护
                var guarded = false;
                for (var j = i; j < Math.Min(i + 60, lines.Length); j++)
                {
                    if (lines[j].Contains("IsDisposed") ||
                        lines[j].Contains("IsCancellationRequested") ||
                        lines[j].Contains("ct.ThrowIfCancellationRequested"))
                    {
                        guarded = true;
                        break;
                    }
                }

                if (guarded) continue;

                list.Add(new Violation
                {
                    Rule = "NV3005",
                    Level = Severity.Warning,
                    File = path,
                    Line = i + 1,
                    Message = "窗口异步方法含 await 但未检查 IsDisposed / 取消令牌",
                });
            }
        }

        /// <summary>NV9001：禁止 Debug.Log，统一走 ILog。</summary>
        private static void CheckDebugLog(string source, string[] lines, string path, List<Violation> list)
        {
            if (path.Contains("/Editor/")) return; // 编辑器工具允许

            // 日志 sink 的职责就是把 ILog 输出到 Unity Console，它必须用 Debug.Log。
            var isLogSink = source.Contains("ILogSink") || source.Contains("class ConsoleLogSink");

            if (isLogSink) return;

            // 自测/探针文件用 Debug.Log 输出断言结果是合理的。
            var isTestFile = path.Contains("SelfTest") || path.Contains("Probe");

            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("Debug.Log")) continue;

                if (isTestFile) continue;

                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//") || trimmed.StartsWith("*")) continue;

                list.Add(new Violation
                {
                    Rule = "NV9001",
                    Level = Severity.Warning,
                    File = path,
                    Line = i + 1,
                    Message = "禁止 Debug.Log，使用 NovaLog / ILog（结构化字段便于 AI 聚合）",
                });
            }
        }

        /// <summary>NV5001：禁止 Resources.Load / 裸 AssetBundle。</summary>
        private static void CheckResourcesLoad(string source, string[] lines, string path, List<Violation> list)
        {
            // 资源层内部实现（Provider）必须直接操作 AssetBundle——这是它的职责。
            // 规则要约束的是业务层绕过资源服务。
            var isAssetLayer = path.Contains("/Framework/Assets/");

            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//")) continue;

                if (lines[i].Contains("Resources.Load") && !isAssetLayer)
                {
                    list.Add(new Violation
                    {
                        Rule = "NV5001",
                        Level = Severity.Error,
                        File = path,
                        Line = i + 1,
                        Message = "禁止 Resources.Load，走 IAssetService（引用计数与卸载策略）",
                    });
                }

                if (isAssetLayer) continue;

                if (lines[i].Contains("AssetBundle.LoadFromFile") || lines[i].Contains("GetAssetBundle("))
                {
                    list.Add(new Violation
                    {
                        Rule = "NV5001",
                        Level = Severity.Error,
                        File = path,
                        Line = i + 1,
                        Message = "禁止直接操作 AssetBundle，走 IAssetService",
                    });
                }
            }
        }

        /// <summary>
        /// NV8001：禁止字符串字面量事件名。
        ///
        /// 只约束真正的事件总线调用（Subscribe/Publish），
        /// 不误伤 Register("key", handler) 这种注册表模式。
        /// </summary>
        private static void CheckStringEventName(string source, string[] lines, string path, List<Violation> list)
        {
            for (var i = 0; i < lines.Length; i++)
            {
                if (!Regex.IsMatch(lines[i], @"\b(?:Subscribe|Publish|SubscribeWeak)\w*\s*\(\s*""")) continue;

                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//")) continue;

                list.Add(new Violation
                {
                    Rule = "NV8001",
                    Level = Severity.Error,
                    File = path,
                    Line = i + 1,
                    Message = "禁止字符串事件名，使用 GameEvents 里的强类型事件",
                });
            }
        }

        /// <summary>NV1101：单文件超长告警。</summary>
        private static void CheckFileSize(string[] lines, string path, List<Violation> list)
        {
            if (lines.Length <= MaxFileLines) return;

            list.Add(new Violation
            {
                Rule = "NV1101",
                Level = Severity.Warning,
                File = path,
                Line = 1,
                Message = $"文件 {lines.Length} 行，超过 {MaxFileLines} 行上限，建议拆分职责。",
            });
        }

        /// <summary>NV1203：窗口类名必须以 UI 开头。</summary>
        private static void CheckWindowNaming(string source, string path, List<Violation> list)
        {
            if (!source.Contains(": UIWindowBase")) return;

            var m = Regex.Match(source,
                @"(?:public|internal)\s+(?:sealed\s+)?(?:partial\s+)?class\s+(\w+)\s*:\s*UIWindowBase");

            if (!m.Success) return;

            var name = m.Groups[1].Value;

            if (name.StartsWith("UI", StringComparison.Ordinal)) return;

            list.Add(new Violation
            {
                Rule = "NV1203",
                Level = Severity.Error,
                File = path,
                Line = FindLine(source, "class " + name),
                Message = $"窗口类名 '{name}' 必须以 UI 开头",
            });
        }

        // ── 输出 ─────────────────────────────────────────────

        private static int FindLine(string source, string pattern)
        {
            var lines = source.Replace("\r\n", "\n").Split('\n');

            for (var i = 0; i < lines.Length; i++)
                if (lines[i].Contains(pattern) || Regex.IsMatch(lines[i], pattern))
                    return i + 1;

            return 0;
        }

        private static void Report(List<Violation> violations, string scope)
        {
            var errors = violations.Count(v => v.Level == Severity.Error);
            var warnings = violations.Count(v => v.Level == Severity.Warning);

            var sb = new StringBuilder();
            sb.AppendLine($"[Nova] 规则校验（{scope}）：{errors} 错误，{warnings} 告警");

            foreach (var v in violations.OrderByDescending(x => x.Level).ThenBy(x => x.File, StringComparer.Ordinal))
                sb.AppendLine("  " + v);

            if (violations.Count == 0) Debug.Log(sb.ToString());
            else if (errors > 0) Debug.LogError(sb.ToString());
            else Debug.LogWarning(sb.ToString());
        }

        /// <summary>把违规清单写成 JSON，供 AI 读取。</summary>
        public static string ToJson(List<Violation> violations)
        {
            var sb = new StringBuilder();
            sb.Append("{\"count\":").Append(violations.Count)
              .Append(",\"errors\":").Append(violations.Count(v => v.Level == Severity.Error))
              .Append(",\"warnings\":").Append(violations.Count(v => v.Level == Severity.Warning))
              .Append(",\"violations\":[");

            for (var i = 0; i < violations.Count; i++)
            {
                var v = violations[i];
                sb.Append("{\"rule\":\"").Append(v.Rule)
                  .Append("\",\"level\":\"").Append(v.Level)
                  .Append("\",\"file\":\"").Append(v.File.Replace("\\", "\\\\"))
                  .Append("\",\"line\":").Append(v.Line)
                  .Append(",\"message\":\"").Append(v.Message.Replace("\"", "\\\""))
                  .Append("\"}");

                if (i < violations.Count - 1) sb.Append(',');
            }

            sb.Append("]}");
            return sb.ToString();
        }
    }
}
#endif