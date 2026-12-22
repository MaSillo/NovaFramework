#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Mcp
{
    /// <summary>
    /// Nova MCP Server：把 <see cref="NovaMcpTools"/> 暴露成标准 MCP 端点。
    ///
    /// 实现范围（MCP 2024-11-05 的 HTTP 传输）：
    ///   POST /mcp  ← JSON-RPC 2.0
    ///   - initialize           返回协议版本与能力
    ///   - tools/list           返回工具清单
    ///   - tools/call           执行工具
    ///   - notifications/*      返回 202（无响应体）
    ///
    /// 为什么用自己的 HttpListener 而不是引入依赖：
    /// 工具逻辑已经与传输解耦，宿主只是一个薄壳；自己实现能让调试路径可控，
    /// 且不引入第三方包版本风险（Roslyn 那次的教训）。
    ///
    /// 安全：默认只监听 127.0.0.1；写入型工具需显式打开 AllowMutating。
    /// </summary>
    [InitializeOnLoad]
    public static class NovaMcpServer
    {
        public const string DefaultUrl = "http://127.0.0.1:18765/";

        private static HttpListener _listener;
        private static Thread _thread;
        private static volatile bool _running;

        /// <summary>是否允许写入型工具（open_ui / close_ui）。默认关闭，防止误操作运行态。</summary>
        public static bool AllowMutating
        {
            get => EditorPrefs.GetBool("Nova.Mcp.AllowMutating", false);
            set => EditorPrefs.SetBool("Nova.Mcp.AllowMutating", value);
        }

        public static bool IsRunning => _running;

        static NovaMcpServer()
        {
            // 主线程任务泵：无论编辑器是否刷新，update 都会持续触发。
            EditorApplication.update += PumpMainThreadJobs;

            // 编译/域重载后自动恢复上次的运行状态。
            if (!Application.isBatchMode && EditorPrefs.GetBool("Nova.Mcp.AutoStart", false))
                EditorApplication.delayCall += () => { if (!_running) Start(); };
        }

        [MenuItem("Nova/AI/MCP Server/Start")]
        public static void Start()
        {
            if (_running) { Debug.Log("[Nova] MCP server 已在运行"); return; }

            try
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add(DefaultUrl);
                _listener.Start();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[Nova] MCP server 启动失败（端口可能被占用）：{ex.Message}");
                _listener = null;
                return;
            }

            _running = true;

            _thread = new Thread(Loop) { IsBackground = true, Name = "NovaMcpServer" };
            _thread.Start();

            EditorPrefs.SetBool("Nova.Mcp.AutoStart", true);

            Debug.Log($"[Nova] MCP server 已启动：{DefaultUrl}mcp  " +
                      $"(mutating={(AllowMutating ? "on" : "off")})");
        }

        [MenuItem("Nova/AI/MCP Server/Stop")]
        public static void Stop()
        {
            if (!_running) return;

            _running = false;

            try { _listener?.Stop(); } catch { /* ignore */ }
            try { _listener?.Close(); } catch { /* ignore */ }

            _listener = null;
            _thread = null;

            EditorPrefs.SetBool("Nova.Mcp.AutoStart", false);

            Debug.Log("[Nova] MCP server 已停止");
        }

        [MenuItem("Nova/AI/MCP Server/Allow Mutating Tools")]
        public static void ToggleMutating()
        {
            AllowMutating = !AllowMutating;
            Debug.Log($"[Nova] 写入型工具：{(AllowMutating ? "已开启" : "已关闭")}");
        }

        // ── 事件循环 ─────────────────────────────────────────

        private static void Loop()
        {
            while (_running)
            {
                HttpListenerContext ctx;

                try
                {
                    ctx = _listener.GetContext();
                }
                catch (Exception)
                {
                    // Stop() 之后 GetContext 会抛，正常退出。
                    break;
                }

                try
                {
                    Handle(ctx);
                }
                catch (Exception ex)
                {
                    TryWrite(ctx, 500, ErrorJson(null, -32603, "internal error: " + ex.Message));
                }
            }
        }

        private static void Handle(HttpListenerContext ctx)
        {
            var req = ctx.Request;

            if (!string.Equals(req.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                // MCP 客户端可能先探活，GET 返回 405 而非 500。
                TryWrite(ctx, 405, "{\"error\":\"use POST /mcp\"}");
                return;
            }

            string body;
            using (var reader = new StreamReader(req.InputStream, Encoding.UTF8))
                body = reader.ReadToEnd();

            if (string.IsNullOrEmpty(body))
            {
                TryWrite(ctx, 400, ErrorJson(null, -32700, "empty body"));
                return;
            }

            var response = Dispatch(body);
            TryWrite(ctx, response == null ? 202 : 200, response);
        }

        /// <summary>处理一条 JSON-RPC 消息。返回 null 表示通知类消息，无需响应体。</summary>
        private static string Dispatch(string json)
        {
            var id = Json.GetRaw(json, "id");
            var method = Json.GetString(json, "method");

            if (method == null)
                return ErrorJson(id, -32600, "missing method");

            switch (method)
            {
                case "initialize":
                    return OkJson(id, InitializeResult());

                case "notifications/initialized":
                case "notifications/cancelled":
                    return null;

                case "ping":
                    return OkJson(id, "{}");

                case "tools/list":
                    return OkJson(id, ToolsListResult());

                case "tools/call":
                    return HandleToolCall(id, json);

                default:
                    return ErrorJson(id, -32601, $"method not found: {method}");
            }
        }

        /// <summary>
        /// 从一段 JSON 里按优先级取工具的单值参数。
        /// Nova MCP 的工具都是「一个字符串参数」的形态，因此这里按参数名白名单依次尝试，
        /// 取到第一个非空值即可。
        /// </summary>
        private static string PickArg(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;

            return Json.GetString(json, "module")
                   ?? Json.GetString(json, "keyword")
                   ?? Json.GetString(json, "traceId")
                   ?? Json.GetString(json, "id")
                   ?? Json.GetString(json, "spec")
                   ?? Json.GetString(json, "specPath")
                   ?? Json.GetString(json, "scope")
                   ?? Json.GetString(json, "path")
                   ?? Json.GetString(json, "limit");
        }

        /// <summary>
        /// 顶层兼容取值。与 <see cref="PickArg"/> 相同，但**排除 "id"**——
        /// 顶层 id 是 JSON-RPC 的请求标识，不是工具参数。
        /// </summary>
        private static string PickArgCompat(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;

            return Json.GetString(json, "module")
                   ?? Json.GetString(json, "keyword")
                   ?? Json.GetString(json, "traceId")
                   ?? Json.GetString(json, "spec")
                   ?? Json.GetString(json, "specPath")
                   ?? Json.GetString(json, "scope")
                   ?? Json.GetString(json, "path")
                   ?? Json.GetString(json, "limit");
        }

        private static string HandleToolCall(string id, string json)
        {
            var toolName = Json.GetString(json, "name");

            if (string.IsNullOrEmpty(toolName))
            {
                var paramsRaw = Json.GetObject(json, "params");
                if (paramsRaw != null) toolName = Json.GetString(paramsRaw, "name");
            }

            if (string.IsNullOrEmpty(toolName))
                return ErrorJson(id, -32602, "missing tool name");

            // 参数优先从 params.arguments（MCP 标准位置）取。
            //
            // 曾经只读顶层，导致标准 MCP 客户端传 { params: { arguments: { keyword } } }
            // 时永远取不到参数——search_api 会把 keyword 当成空串处理。
            //
            // 注意：顶层只作为「非 MCP 标准调用」的兼容回落，且必须排除 "id"。
            // JSON-RPC 的 id 就在顶层，如果把它算进来，无参调用会拿到 id 当参数
            // （trace_tail 就因此变成「未找到 trace '1'」）。
            var argsRaw = Json.GetObject(json, "params");
            var argumentsRaw = argsRaw != null ? Json.GetObject(argsRaw, "arguments") : null;

            var arg = PickArg(argumentsRaw)
                      ?? PickArgCompat(json)
                      ?? "";

            var spec = FindSpec(toolName);

            if (!spec.HasValue)
                return ErrorJson(id, -32602, $"unknown tool: {toolName}");

            // 关键：HTTP 请求跑在后台线程，而 NovaMcpTools 会访问 Unity API
            // （FindObjectOfType / EditorPrefs / Application），必须在主线程执行。
            // AllowMutating 读 EditorPrefs 同样只能在主线程，所以一并放进任务体。
            var output = RunOnMainThread(() =>
            {
                if (spec.Value.Mutating && !AllowMutating)
                    return "{\"error\":\"写入型工具已禁用\"," +
                           "\"hint\":\"菜单 Nova → AI → MCP Server → Allow Mutating Tools\"}";

                return NovaMcpTools.Invoke(toolName, arg);
            });

            if (output == null)
                return OkJson(id, ToolResult("{\"error\":\"主线程执行超时（编辑器可能被阻塞）\"}", true));

            var isError = output.StartsWith("{\"error\"", StringComparison.Ordinal);
            return OkJson(id, ToolResult(output, isError));
        }

        /// <summary>
        /// 把调用派发到 Unity 主线程并等待结果。
        ///
        /// 直接用 EditorApplication.delayCall 不可靠：编辑器不刷新时它不会被调用。
        /// 这里用一个「待执行队列」+ update 轮询，update 在编辑器空闲时也会持续触发。
        /// </summary>
        private static string RunOnMainThread(Func<string> action, int timeoutMs = 15000)
        {
            var job = new MainThreadJob { Action = action };

            lock (MainThreadJobs) MainThreadJobs.Enqueue(job);

            if (!job.Done.Wait(timeoutMs))
            {
                job.Cancelled = true;
                return null;
            }

            if (job.Error != null)
                return $"{{\"error\":\"{Json.Escape(job.Error.GetType().Name + ":" + job.Error.Message)}\"}}";

            return job.Result;
        }

        private sealed class MainThreadJob
        {
            public Func<string> Action;
            public string Result;
            public Exception Error;
            public volatile bool Cancelled;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        }

        private static readonly Queue<MainThreadJob> MainThreadJobs = new Queue<MainThreadJob>();

        /// <summary>由 update 钩子驱动：每帧排空待执行任务。</summary>
        private static void PumpMainThreadJobs()
        {
            while (true)
            {
                MainThreadJob job;

                lock (MainThreadJobs)
                {
                    if (MainThreadJobs.Count == 0) return;
                    job = MainThreadJobs.Dequeue();
                }

                if (job.Cancelled) { job.Done.Set(); continue; }

                try { job.Result = job.Action(); }
                catch (Exception ex) { job.Error = ex; }
                finally { job.Done.Set(); }
            }
        }

        private static NovaMcpTools.ToolSpec? FindSpec(string name)
        {
            foreach (var spec in NovaMcpTools.Tools)
                if (spec.Name == name) return spec;

            return null;
        }

        // ── MCP 响应体 ───────────────────────────────────────

        private static string InitializeResult()
        {
            return "{" +
                   "\"protocolVersion\":\"2024-11-05\"," +
                   "\"capabilities\":{\"tools\":{}}," +
                   "\"serverInfo\":{\"name\":\"nova\",\"version\":\"0.1.0\"}" +
                   "}";
        }

        private static string ToolsListResult()
        {
            var sb = new StringBuilder();
            sb.Append("{\"tools\":[");

            var first = true;

            foreach (var spec in NovaMcpTools.Tools)
            {
                if (!first) sb.Append(',');
                first = false;

                sb.Append("{\"name\":\"").Append(Json.Escape(spec.Name)).Append("\",");
                sb.Append("\"description\":\"").Append(Json.Escape(spec.Description)).Append("\",");
                sb.Append("\"inputSchema\":{\"type\":\"object\",\"properties\":{");

                if (spec.Mutating)
                {
                    sb.Append("\"module\":{\"type\":\"string\",\"description\":\"窗口模块名，如 ui_loading\"}");
                }
                else if (spec.Name.Contains("search"))
                {
                    sb.Append("\"keyword\":{\"type\":\"string\",\"description\":\"搜索关键字\"}");
                }
                else if (spec.Name.Contains("describe"))
                {
                    sb.Append("\"id\":{\"type\":\"string\",\"description\":\"模块名或接口名\"}");
                }

                sb.Append("},\"additionalProperties\":true}}");
            }

            sb.Append("]}");
            return sb.ToString();
        }

        private static string ToolResult(string json, bool isError)
        {
            return "{\"content\":[{\"type\":\"text\",\"text\":\"" + Json.Escape(json) + "\"}]," +
                   "\"isError\":" + (isError ? "true" : "false") + "}";
        }

        private static string OkJson(string id, string result) =>
            "{\"jsonrpc\":\"2.0\",\"id\":" + (id ?? "null") + ",\"result\":" + result + "}";

        private static string ErrorJson(string id, int code, string message) =>
            "{\"jsonrpc\":\"2.0\",\"id\":" + (id ?? "null") + ",\"error\":{\"code\":" + code +
            ",\"message\":\"" + Json.Escape(message) + "\"}}";

        private static void TryWrite(HttpListenerContext ctx, int status, string body)
        {
            try
            {
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json; charset=utf-8";

                if (string.IsNullOrEmpty(body))
                {
                    ctx.Response.ContentLength64 = 0;
                    ctx.Response.Close();
                    return;
                }

                var bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.Close();
            }
            catch
            {
                // 客户端提前断开时忽略
            }
        }
    }

    /// <summary>
    /// 极简 JSON 取值工具。
    /// 不引第三方库：这里只需要读几个固定字段，手写比引依赖更可控。
    /// </summary>
    internal static class Json
    {
        /// <summary>取字符串字段（支持嵌套在 params 内的一层）。</summary>
        public static string GetString(string json, string key)
        {
            var raw = GetRaw(json, key);
            if (raw == null) return null;

            raw = raw.Trim();
            if (raw.Length == 0) return null;

            if (raw[0] == '"')
            {
                var end = raw.LastIndexOf('"');
                return end > 0 ? Unescape(raw.Substring(1, end - 1)) : null;
            }

            return raw;
        }

        /// <summary>取字段原始文本（字符串带引号，对象/数组为原样）。</summary>
        public static string GetRaw(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return null;

            var token = "\"" + key + "\"";
            var idx = json.IndexOf(token, StringComparison.Ordinal);
            if (idx < 0) return null;

            var colon = json.IndexOf(':', idx + token.Length);
            if (colon < 0) return null;

            var start = colon + 1;
            while (start < json.Length && char.IsWhiteSpace(json[start])) start++;
            if (start >= json.Length) return null;

            var c = json[start];

            if (c == '"')
            {
                var i = start + 1;
                while (i < json.Length)
                {
                    if (json[i] == '\\') { i += 2; continue; }
                    if (json[i] == '"') break;
                    i++;
                }
                return json.Substring(start, Math.Min(i - start + 1, json.Length - start));
            }

            if (c == '{' || c == '[')
            {
                var close = c == '{' ? '}' : ']';
                var depth = 0;
                var i = start;

                while (i < json.Length)
                {
                    if (json[i] == c) depth++;
                    else if (json[i] == close) { depth--; if (depth == 0) return json.Substring(start, i - start + 1); }
                    i++;
                }

                return json.Substring(start);
            }

            var endIdx = start;
            while (endIdx < json.Length && json[endIdx] != ',' && json[endIdx] != '}' && json[endIdx] != ']')
                endIdx++;

            return json.Substring(start, endIdx - start).Trim();
        }

        public static string GetObject(string json, string key) => GetRaw(json, key);

        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";

            var sb = new StringBuilder(s.Length + 8);

            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }

            return sb.ToString();
        }

        private static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;

            var sb = new StringBuilder(s.Length);

            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] != '\\' || i + 1 >= s.Length) { sb.Append(s[i]); continue; }

                i++;
                switch (s[i])
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    default: sb.Append(s[i]); break;
                }
            }

            return sb.ToString();
        }
    }
}
#endif