using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace Nova.Editor.Mcp
{
    /// <summary>
    /// Nova MCP 工具契约。
    /// </summary>
    /// <remarks>
    /// 与 Unity MCP（第三方，负责操作编辑器）职责不同：
    /// 本服务让 AI 理解并驱动**框架本身**：模块契约、UI 三层状态、链路追踪、业务流程。
    /// 详见 Docs/03_AI就绪与MCP.md。
    /// </remarks>
    public interface IMcpTool
    {
        /// <summary>工具名，遵循 nova.verb_noun 命名。</summary>
        string Name { get; }

        /// <summary>给 AI 看的说明，必须写清前置条件与返回含义。</summary>
        string Description { get; }

        /// <summary>JSON Schema 形式的入参描述。</summary>
        string InputSchema { get; }

        /// <summary>只读工具不得修改运行态。</summary>
        bool Mutating { get; }

        UniTask<McpToolResult> InvokeAsync(McpToolRequest request, CancellationToken ct);
    }

    public sealed class McpToolRequest
    {
        public string JsonArguments { get; set; }
    }

    public sealed class McpToolResult
    {
        public bool IsError { get; set; }
        public string Content { get; set; }

        public static McpToolResult Ok(string content)
            => new() { Content = content };

        public static McpToolResult Error(string message)
            => new() { IsError = true, Content = message };
    }

    /// <summary>
    /// 工具注册表。所有工具必须显式注册，不做反射扫描猜名字（与框架「显式优于隐式」一致）。
    /// </summary>
    public sealed class McpToolRegistry
    {
        private readonly Dictionary<string, IMcpTool> _tools = new(StringComparer.Ordinal);

        /// <summary>写入型工具是否允许（默认关闭，防止 AI 误操作运行态）。</summary>
        public bool AllowMutating { get; set; }

        public void Register(IMcpTool tool)
        {
            if (tool == null) throw new ArgumentNullException(nameof(tool));
            if (_tools.ContainsKey(tool.Name))
                throw new InvalidOperationException($"mcp tool '{tool.Name}' duplicated");

            _tools.Add(tool.Name, tool);
        }

        public IReadOnlyCollection<IMcpTool> Tools => _tools.Values;

        public bool TryGet(string name, out IMcpTool tool) => _tools.TryGetValue(name, out tool);

        public async UniTask<McpToolResult> InvokeAsync(string name, McpToolRequest request, CancellationToken ct)
        {
            if (!_tools.TryGetValue(name, out var tool))
                return McpToolResult.Error($"unknown tool: {name}");

            if (tool.Mutating && !AllowMutating)
                return McpToolResult.Error("mutating tools disabled: enable mcp.allowMutating first");

            try
            {
                return await tool.InvokeAsync(request, ct);
            }
            catch (Exception ex)
            {
                return McpToolResult.Error($"{ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}