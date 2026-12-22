#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Nova.Core.Diagnostics;
using Nova.Framework.Data;
using Nova.Framework.Services;
using Nova.Framework.UI;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Mcp
{
    /// <summary>
    /// Nova MCP 工具的查询实现。
    ///
    /// 这一层不绑定传输协议：既可以被本地 HTTP server 调用，
    /// 也可以被编辑器脚本 / 测试直接调用。
    ///
    /// 所有方法返回 JSON 字符串，字段命名与 Knowledge/api/manifest.json 保持一致，
    /// 这样 AI 读离线清单和在线查询看到的是同一套结构。
    /// </summary>
    public static class NovaMcpTools
    {
        // ── 认知类 ───────────────────────────────────────────

        /// <summary>nova.list_modules：列出所有窗口 / 数据分片 / 模块。</summary>
        public static string ListModules()
        {
            var sb = new StringBuilder();
            sb.Append("{\"windows\":[");

            var windows = TypeCache.GetTypesWithAttribute<UIWindowAttribute>();
            var first = true;

            foreach (var t in windows)
            {
                if (t.Assembly == typeof(NovaMcpTools).Assembly) continue;
                var attr = t.GetCustomAttribute<UIWindowAttribute>();
                if (attr == null) continue;

                if (!first) sb.Append(',');
                first = false;

                sb.Append("{\"module\":\"").Append(Esc(attr.ModuleName))
                  .Append("\",\"class\":\"").Append(Esc(t.Name)).Append("\"}");
            }

            sb.Append("],\"parts\":[");

            first = true;
            foreach (var t in TypeCache.GetTypesWithAttribute<PartAttribute>())
            {
                var attr = t.GetCustomAttribute<PartAttribute>();
                if (attr == null) continue;

                if (!first) sb.Append(',');
                first = false;

                sb.Append("{\"key\":\"").Append(Esc(attr.Key))
                  .Append("\",\"class\":\"").Append(Esc(t.Name)).Append("\"}");
            }

            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>nova.search_api：按关键字搜索接口 / 窗口 / 分片。</summary>
        public static string SearchApi(string keyword)
        {
            if (string.IsNullOrEmpty(keyword)) return "{\"error\":\"keyword required\"}";

            var hits = new List<string>();
            var lower = keyword.ToLowerInvariant();

            foreach (var t in TypeCache.GetTypesWithAttribute<UIWindowAttribute>())
            {
                if (t.Assembly == typeof(NovaMcpTools).Assembly) continue;
                var attr = t.GetCustomAttribute<UIWindowAttribute>();
                if (attr != null && attr.ModuleName.ToLowerInvariant().Contains(lower))
                    hits.Add($"{{\"kind\":\"window\",\"id\":\"{Esc(attr.ModuleName)}\"}}");
            }

            foreach (var t in TypeCache.GetTypesWithAttribute<PartAttribute>())
            {
                var attr = t.GetCustomAttribute<PartAttribute>();
                if (attr != null && attr.Key.ToLowerInvariant().Contains(lower))
                    hits.Add($"{{\"kind\":\"part\",\"id\":\"{Esc(attr.Key)}\"}}");
            }

            foreach (var t in TypeCache.GetTypesDerivedFrom<object>())
            {
                // 只扫 Nova 自己的程序集。
                // GetTypesDerivedFrom<object>() 会遍历整个 AppDomain（含 Unity 编辑器程序集），
                // 每次搜索都全量反射，慢且容易命中第三方类型。
                var ns = t.Namespace ?? string.Empty;
                if (!ns.StartsWith("Nova.", StringComparison.Ordinal)) continue;

                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Public |
                                               System.Reflection.BindingFlags.Instance |
                                               System.Reflection.BindingFlags.Static))
                {
                    var api = m.GetCustomAttributes(typeof(Nova.Core.Contracts.GameApiAttribute), false)
                        .OfType<Nova.Core.Contracts.GameApiAttribute>().FirstOrDefault();
                    if (api == null) continue;

                    if (!m.Name.ToLowerInvariant().Contains(lower) &&
                        !api.Summary.ToLowerInvariant().Contains(lower)) continue;

                    hits.Add($"{{\"kind\":\"api\",\"id\":\"{Esc(t.Name)}.{Esc(m.Name)}\"," +
                             $"\"summary\":\"{Esc(api.Summary)}\"}}");
                }
            }

            return $"{{\"keyword\":\"{Esc(keyword)}\",\"count\":{hits.Count},\"hits\":[{string.Join(",", hits)}]}}";
        }

        /// <summary>nova.describe_api：读离线 manifest 里某个模块的完整契约。</summary>
        public static string DescribeApi(string id)
        {
            if (string.IsNullOrEmpty(id))
                return "{\"error\":\"id required\",\"hint\":\"传窗口模块名（如 ui_loading）或分片 key\"}";

            var manifestPath = Nova.Editor.Build.ApiManifestGenerator.ApiDir + "/manifest.json";
            if (!File.Exists(manifestPath))
                return "{\"error\":\"manifest 不存在，先执行 Nova → AI → Generate API Manifest\"}";

            var manifest = File.ReadAllText(manifestPath);

            // 按 id 精确匹配对应段落，而不是只做全文 Contains。
            // 之前只返回「完整内容见 manifest.json」，AI 拿到等于没拿到。
            var section = FindManifestSection(manifest, id);
            if (section == null)
                return $"{{\"error\":\"未找到 '{Esc(id)}'\",\"hint\":\"用 nova.search_api 搜索\"}}";

            return $"{{\"found\":true,\"id\":\"{Esc(id)}\",\"manifestPath\":\"{Esc(manifestPath)}\"," +
                   $"\"contract\":{section}}}";
        }

        /// <summary>
        /// 从 manifest.json 里切出指定 id 所属的对象段落。
        /// 不做完整 JSON 解析（避免依赖 Newtonsoft），按 "module"/"key" 字段定位对象边界。
        /// </summary>
        private static string FindManifestSection(string manifest, string id)
        {
            var needle = "\"" + id + "\"";

            var at = manifest.IndexOf(needle, StringComparison.Ordinal);
            if (at < 0) return null;

            // 向前找所在对象的起始 '{'，向后按括号配平找到结束 '}'
            var start = manifest.LastIndexOf('{', at);
            if (start < 0) return null;

            var depth = 0;
            var inString = false;
            var escape = false;

            for (var i = start; i < manifest.Length; i++)
            {
                var c = manifest[i];

                if (escape) { escape = false; continue; }
                if (c == '\\' && inString) { escape = true; continue; }
                if (c == '"') { inString = !inString; continue; }
                if (inString) continue;

                if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0) return manifest.Substring(start, i - start + 1);
                }
            }

            return null;
        }

        // ── 状态类（运行期） ─────────────────────────────────

        /// <summary>nova.ui_stack：当前所有窗口的真实三层状态。</summary>
        public static string UiStack()
        {
            var bootstrap = UnityEngine.Object.FindObjectOfType<GameBootstrap>();
            if (bootstrap == null) return "{\"error\":\"GameBootstrap 不在场景中\"}";
            if (!bootstrap.IsBooted) return "{\"error\":\"尚未启动完成\"}";

            var ui = bootstrap.UI;
            if (ui == null) return "{\"error\":\"UIManager 未就绪\"}";

            var snapshot = ui.GetSnapshot();
            var sb = new StringBuilder();

            sb.Append("{\"live\":").Append(ui.LiveWindowCount)
              .Append(",\"requested\":").Append(ui.RequestedCount)
              .Append(",\"windows\":[");

            var first = true;

            foreach (var w in snapshot)
            {
                if (!first) sb.Append(',');
                first = false;

                sb.Append("{\"module\":\"").Append(Esc(w.Module))
                  .Append("\",\"desired\":\"").Append(Esc(w.Desired))
                  .Append("\",\"instance\":").Append(w.Instance ? "true" : "false")
                  .Append(",\"visible\":").Append(w.Visible ? "true" : "false")
                  .Append(",\"state\":\"").Append(Esc(w.State))
                  .Append("\",\"order\":").Append(w.Order)
                  .Append('}');
            }

            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>nova.data_snapshot：当前已注册 Part 与加载状态。</summary>
        public static string DataSnapshot()
        {
            var bootstrap = UnityEngine.Object.FindObjectOfType<GameBootstrap>();
            if (bootstrap == null) return "{\"error\":\"GameBootstrap 不在场景中\"}";

            var store = bootstrap.Data;
            if (store == null) return "{\"error\":\"PlayerStore 未就绪\"}";

            var sb = new StringBuilder();
            sb.Append("{\"parts\":").Append(store.PartCount)
              .Append(",\"loaded\":").Append(store.LoadedCount)
              .Append(",\"dirty\":").Append(store.HasDirty ? "true" : "false")
              .Append(",\"detail\":[");

            var first = true;

            foreach (var t in TypeCache.GetTypesWithAttribute<PartAttribute>())
            {
                var attr = t.GetCustomAttribute<PartAttribute>();
                if (attr == null) continue;

                string loaded = "unknown";
                string policy = "Full";

                try
                {
                    var part = ResolvePart(store, t);
                    loaded = part.IsLoaded ? "true" : "false";
                    policy = part.ResetPolicy.ToString();
                }
                catch
                {
                    // Part 未注册时保持 unknown，不阻断整个查询
                }

                if (!first) sb.Append(',');
                first = false;

                sb.Append("{\"key\":\"").Append(Esc(attr.Key))
                  .Append("\",\"class\":\"").Append(Esc(t.Name))
                  .Append("\",\"policy\":\"").Append(policy)
                  .Append("\",\"loaded\":\"").Append(loaded).Append("\"}");
            }

            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>
        /// nova.trace_tail：读取最近的 Trace 记录。
        ///
        /// 对应 Docs/03 §1.3 Trace Model。没有这个工具，AI 只能看日志文本猜链路，
        /// 有了它能直接按 traceId 拿到「谁调了谁、各自耗时」。
        ///
        /// 参数：traceId（可选）。给了就返回该链路的完整 span 列表；
        /// 不给就返回最近的 traceId 列表。
        /// </summary>
        public static string TraceTail(string traceId)
        {
            var bootstrap = UnityEngine.Object.FindObjectOfType<GameBootstrap>();
            if (bootstrap == null) return "{\"error\":\"GameBootstrap 不在场景中\"}";

            var sink = bootstrap.TraceSink;
            if (sink == null)
                return "{\"error\":\"Trace sink 未配置\",\"hint\":\"检查 GameBootstrap 的 _traceEnabled\"}";

            var sb = new StringBuilder();

            if (string.IsNullOrEmpty(traceId))
            {
                var ids = sink.RecentTraceIds;
                sb.Append("{\"totalSpans\":").Append(sink.TotalSpans)
                  .Append(",\"retainedTraces\":").Append(ids.Count)
                  .Append(",\"traceIds\":[");

                for (var i = 0; i < ids.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('"').Append(Esc(ids[i])).Append('"');
                }

                sb.Append("],\"hint\":\"把 traceId 作为参数再调一次，拿到该链路的 span 树\"}");
                return sb.ToString();
            }

            var spans = sink.Get(traceId);
            if (spans == null)
                return $"{{\"error\":\"未找到 trace '{Esc(traceId)}'\",\"hint\":\"先不带参数调用，看有哪些 traceId\"}}";

            sb.Append("{\"traceId\":\"").Append(Esc(traceId))
              .Append("\",\"spanCount\":").Append(spans.Count)
              .Append(",\"spans\":[");

            for (var i = 0; i < spans.Count; i++)
            {
                var s = spans[i];
                if (i > 0) sb.Append(',');

                sb.Append("{\"name\":\"").Append(Esc(s.Name))
                  .Append("\",\"module\":\"").Append(Esc(s.Module))
                  .Append("\",\"id\":\"").Append(Esc(s.Id))
                  .Append("\",\"parent\":\"").Append(Esc(s.ParentId))
                  .Append("\",\"ms\":").Append(s.DurationMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture))
                  .Append('}');
            }

            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>
        /// nova.network_state：网络层当前状态。
        ///
        /// 回答三个排查网络问题时最先要问的东西：
        ///   1. 连上了没有（state）
        ///   2. 有多少请求还在等应答（pending）——长期不降说明对端不回包
        ///   3. 有多少请求等着重连后重放（replay）——>0 说明发生过断线
        /// </summary>
        public static string NetworkState()
        {
            var bootstrap = UnityEngine.Object.FindObjectOfType<GameBootstrap>();
            if (bootstrap == null) return "{\"error\":\"GameBootstrap 不在场景中\"}";

            var services = bootstrap.Services;

            if (services == null)
                return "{\"error\":\"服务容器未初始化\",\"hint\":\"等待启动完成\"}";

            services.TryResolve<Nova.Framework.Network.IConnectionSupervisor>(out var supervisor);
            services.TryResolve<Nova.Framework.Network.IMessageRouter>(out var router);
            services.TryResolve<Nova.Framework.Network.IReplayQueue>(out var replay);

            var sb = new StringBuilder();
            sb.Append("{\"wired\":").Append(supervisor != null && router != null ? "true" : "false")
              .Append(",\"state\":\"").Append(supervisor != null ? supervisor.State.ToString() : "None")
              .Append("\",\"pending\":").Append(router != null ? router.PendingCount : 0)
              .Append(",\"replayQueued\":").Append(replay != null ? replay.Count : 0)
              .Append(",\"codec\":\"").Append(Esc(Nova.Framework.Network.MessageCodecCapabilities.List))
              .Append("\"}");

            return sb.ToString();
        }

        /// <summary>nova.asset_state：资源层当前状态。</summary>
        public static string AssetState()
        {
            var bootstrap = UnityEngine.Object.FindObjectOfType<GameBootstrap>();
            if (bootstrap == null) return "{\"error\":\"GameBootstrap 不在场景中\"}";

            var sb = new StringBuilder();
            sb.Append("{\"ready\":").Append(Nova.Framework.Assets.NovaAssets.IsReady ? "true" : "false")
              .Append(",\"version\":\"").Append(Esc(Nova.Framework.Assets.NovaAssets.Version))
              .Append("\",\"loadedBundles\":").Append(Nova.Framework.Assets.NovaAssets.LoadedBundleCount)
              .Append(",\"pendingUnload\":").Append(Nova.Framework.Assets.NovaAssets.PendingUnloadCount)
              .Append(",\"cacheRoot\":\"")
              .Append(Esc(Nova.Framework.Assets.AssetBundlePathResolver.CacheRoot))
              .Append("\"}");

            return sb.ToString();
        }

        // ── 操作类（写入，需显式开关） ───────────────────────
        /// <summary>nova.open_ui：打开窗口。</summary>
        public static string OpenUi(string module)
        {
            var bootstrap = UnityEngine.Object.FindObjectOfType<GameBootstrap>();
            if (bootstrap == null) return "{\"error\":\"GameBootstrap 不在场景中\"}";
            if (bootstrap.UI == null) return "{\"error\":\"UIManager 未就绪\"}";

            bootstrap.UI.Open(module);
            return $"{{\"opened\":\"{Esc(module)}\",\"hint\":\"异步加载，用 nova.ui_stack 确认\"}}";
        }

        /// <summary>nova.close_ui：关闭窗口。</summary>
        public static string CloseUi(string module)
        {
            var bootstrap = UnityEngine.Object.FindObjectOfType<GameBootstrap>();
            if (bootstrap == null) return "{\"error\":\"GameBootstrap 不在场景中\"}";
            if (bootstrap.UI == null) return "{\"error\":\"UIManager 未就绪\"}";

            bootstrap.UI.Close(module);
            return $"{{\"closed\":\"{Esc(module)}\"}}";
        }

        // ── 生成类（写入，需显式开关） ───────────────────────

        /// <summary>nova.spec2code：从 spec JSON 生成窗口骨架。</summary>
        public static string SpecToCode(string specPath)
        {
            if (string.IsNullOrEmpty(specPath))
                return "{\"error\":\"需要 spec 路径，如 Assets/Nova/Specs/xxx.json\"}";

            if (!System.IO.File.Exists(specPath))
                return $"{{\"error\":\"spec 不存在：{Esc(specPath)}\"}}";

            var result = Nova.Editor.Build.SpecToCodeGenerator.GenerateAsset(specPath);
            return Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                generated = result.Success, spec = specPath, state = result.State.ToString(),
                output = result.OutputPath, candidate = result.CandidatePath, reason = result.Message,
                hint = "绑定已生成。编译后在业务装配处调用窗口的 Register(uiManager, events)。"
            });
        }

        /// <summary>nova.validate_change：对当前工程做规则校验，返回违规清单。</summary>
        public static string ValidateChange(string scope)
        {
            var root = string.IsNullOrEmpty(scope) ? "Assets/Nova/Runtime" : scope;

            var violations = Nova.Editor.Build.RuleValidator.Scan(root);

            return Nova.Editor.Build.RuleValidator.ToJson(violations);
        }

        /// <summary>nova.call_graph：返回类级调用图的统计与关键边。</summary>
        public static string CallGraph(string limit)
        {
            var path = Nova.Editor.Build.CallGraphBuilder.OutputDir + "/calls.json";

            if (!System.IO.File.Exists(path))
                return "{\"error\":\"调用图不存在，先执行 Nova → AI → Generate Call Graph\"}";

            var json = System.IO.File.ReadAllText(path);

            // 文件可能很大，只回传统计与头部，避免撑爆上下文。
            var max = 2000;
            var head = json.Length <= max ? json : json.Substring(0, max) + "…";

            return $"{{\"path\":\"{Esc(path)}\",\"bytes\":{json.Length}," +
                   $"\"preview\":\"{Esc(head)}\"," +
                   $"\"hint\":\"完整内容用文件读取；改接口前查 who-calls\"}}";
        }

        /// <summary>nova.rebuild_knowledge：一次重建 Manifest + 调用图。</summary>
        public static string RebuildKnowledge()
        {
            Nova.Editor.Build.ApiManifestGenerator.Generate();
            Nova.Editor.Build.CallGraphBuilder.Generate();

            return "{\"rebuilt\":[\"manifest.json\",\"manifest.md\",\"deps.json\",\"calls.json\",\"calls.dot\"]}";
        }

        // ── 工具清单（供 MCP tools/list 返回） ───────────────

        public readonly struct ToolSpec
        {
            public readonly string Name;
            public readonly string Description;
            public readonly bool Mutating;

            public ToolSpec(string name, string description, bool mutating)
            {
                Name = name;
                Description = description;
                Mutating = mutating;
            }
        }

        public static readonly ToolSpec[] Tools =
        {
            new ToolSpec("nova.list_modules", "列出所有 UI 窗口、数据分片、业务模块", false),
            new ToolSpec("nova.search_api", "按关键字搜索接口 / 窗口 / 分片", false),
            new ToolSpec("nova.describe_api", "读取某个模块的完整契约（来自 manifest）", false),
            new ToolSpec("nova.ui_stack", "当前 UI 栈的三层状态（期望/实例/可见）", false),
            new ToolSpec("nova.data_snapshot", "当前数据分片的注册与加载状态", false),
            new ToolSpec("nova.asset_state", "资源层状态（版本/已加载 Bundle/缓存路径）", false),
            new ToolSpec("nova.network_state", "网络层状态（连接状态/待应答/重放队列）", false),
            new ToolSpec("nova.trace_tail", "读取 Trace 链（不传参→最近 traceId 列表；传 traceId→span 明细）", false),
            new ToolSpec("nova.open_ui", "打开指定窗口模块（写入）", true),
            new ToolSpec("nova.close_ui", "关闭指定窗口模块（写入）", true),
            new ToolSpec("nova.spec2code", "从 spec JSON 生成窗口骨架（写入）", true),
            new ToolSpec("nova.validate_change", "按 NV 规则校验工程，返回违规清单", false),
            new ToolSpec("nova.call_graph", "类级调用图统计与预览（查影响面）", false),
            new ToolSpec("nova.rebuild_knowledge", "重建 Manifest 与调用图（写入）", true),
        };

        /// <summary>按名字分发调用。mutating 由调用方决定是否放行。</summary>
        public static string Invoke(string tool, string arg)
        {
            switch (tool)
            {
                case "nova.list_modules": return ListModules();
                case "nova.search_api": return SearchApi(arg);
                case "nova.describe_api": return DescribeApi(arg);
                case "nova.ui_stack": return UiStack();
                case "nova.data_snapshot": return DataSnapshot();
                case "nova.asset_state": return AssetState();
                case "nova.network_state": return NetworkState();
                case "nova.trace_tail": return TraceTail(arg);
                case "nova.open_ui": return OpenUi(arg);
                case "nova.close_ui": return CloseUi(arg);
                case "nova.spec2code": return SpecToCode(arg);
                case "nova.validate_change": return ValidateChange(arg);
                case "nova.call_graph": return CallGraph(arg);
                case "nova.rebuild_knowledge": return RebuildKnowledge();
                default: return $"{{\"error\":\"unknown tool '{Esc(tool)}'\"}}";
            }
        }

        private static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "");
        }

        /// <summary>
        /// IPlayerStore 只提供泛型 Part&lt;T&gt;()，而这里是按 Type 查。
        /// 用反射调用泛型方法，避免每个 Part 硬编码一个分支。
        /// </summary>
        private static IPartData ResolvePart(IPlayerStore store, Type partType)
        {
            var method = typeof(IPlayerStore).GetMethod(nameof(IPlayerStore.Part));
            if (method == null) return null;

            try
            {
                return method.MakeGenericMethod(partType).Invoke(store, null) as IPartData;
            }
            catch
            {
                return null;
            }
        }
    }
}
#endif
