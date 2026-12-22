#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Nova.Editor.Build;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Ported
{
    public enum FlowAction
    {
        Start = 0,
        Layers = 1,
        Assets = 2,
        Build = 3,
        End = 4,
        ValidateAssets = 5,
        Bundles = 6,
    }

    [Serializable]
    public sealed class FlowNode
    {
        public int id;
        public FlowAction action;
        public int next;
        public Vector2 position;
    }

    public sealed class FlowRunResult
    {
        public bool Succeeded => Action == FlowAction.End && Error == null &&
            ActionResults.All(item => item != null && item.Succeeded);
        public FlowAction Action { get; internal set; } = FlowAction.Start;
        public string Error { get; internal set; }
        public AssetValidator.Report AssetReport { get; internal set; }
        public PlayerBuildResult Player { get; internal set; }
        public bool BundleBuilt { get; internal set; }
        public IReadOnlyList<FlowActionResult> ActionResults => _actionResults;

        private readonly List<FlowActionResult> _actionResults = new List<FlowActionResult>();

        internal void AddActionResult(FlowActionResult result) => _actionResults.Add(result);
    }

    /// <summary>一次流程调用中某个动作的结构化结果。</summary>
    public sealed class FlowActionResult
    {
        public FlowAction Action { get; internal set; }
        public bool Succeeded { get; internal set; }
        public double DurationMs { get; internal set; }
        public string Error { get; internal set; }
    }

    [Serializable]
    public sealed class NovaFlow
    {
        public List<FlowNode> nodes = new List<FlowNode>();

        public static NovaFlow Create()
        {
            var graph = new NovaFlow();
            graph.nodes.Add(new FlowNode { id = 1, action = FlowAction.Start, next = 2 });
            graph.nodes.Add(new FlowNode { id = 2, action = FlowAction.Assets, next = 3 });
            graph.nodes.Add(new FlowNode { id = 3, action = FlowAction.End });
            return graph;
        }

        public static NovaFlow Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) throw new InvalidDataException("流程内容为空");
            var graph = JsonUtility.FromJson<NovaFlow>(json);
            if (graph == null || graph.nodes == null) throw new InvalidDataException("流程格式无效");
            return graph;
        }

        public List<FlowAction> Plan()
        {
            var byId = nodes.Where(node => node != null).ToDictionary(node => node.id);
            var start = byId.Values.SingleOrDefault(node => node.action == FlowAction.Start);
            var end = byId.Values.SingleOrDefault(node => node.action == FlowAction.End);
            if (start == null || end == null) throw new InvalidDataException("流程必须包含唯一开始和结束节点");

            var actions = new List<FlowAction>();
            var seen = new HashSet<int>();
            var current = start;
            while (current != null)
            {
                if (!seen.Add(current.id)) throw new InvalidDataException("流程包含环");
                if (current.action == FlowAction.End) break;
                if (current.action != FlowAction.Start) actions.Add(current.action);
                if (current.next == 0 || !byId.TryGetValue(current.next, out current))
                    throw new InvalidDataException("流程存在不可达的后继节点");
            }

            if (current == null || current.action != FlowAction.End || seen.Count != byId.Count)
                throw new InvalidDataException("流程存在不可达节点");
            if (actions.GroupBy(action => action).Any(group => group.Count() > 1))
                throw new InvalidDataException("同一操作只能在流程中出现一次");
            if (actions.Any(action => action == FlowAction.Build) && actions.Last() != FlowAction.Build)
                throw new InvalidDataException("打包节点只能是流程中的最后一个操作");
            if (actions.Any(action => !Enum.IsDefined(typeof(FlowAction), action)))
                throw new InvalidDataException("流程包含不支持的操作");
            if (actions.SkipWhile(action => action != FlowAction.Bundles).Skip(1).Any(IsCheck))
                throw new InvalidDataException("校验节点必须在 AssetBundle 打包之前执行");

            return actions;
        }

        private static bool IsCheck(FlowAction action) =>
            action == FlowAction.Layers || action == FlowAction.Assets || action == FlowAction.ValidateAssets;

        public string Preview() => string.Join(" → ", Plan().Select(Describe));

        /// <summary>窗口插入时按校验、AB、Player 顺序排列。直接加载的旧图仍需通过 Plan 校验。</summary>
        public void InsertAction(FlowAction action)
        {
            var plan = Plan();
            if (action == FlowAction.Start || action == FlowAction.End || plan.Contains(action))
                throw new InvalidDataException($"流程已有操作：{Describe(action)}");

            var target = plan.FirstOrDefault(item =>
                (IsCheck(action) && (item == FlowAction.Bundles || item == FlowAction.Build)) ||
                (action == FlowAction.Bundles && item == FlowAction.Build) ||
                (action == FlowAction.Layers && (item == FlowAction.Assets || item == FlowAction.ValidateAssets)));
            if (target == default) target = FlowAction.End;
            var next = nodes.Single(node => node.action == target);
            Insert(nodes.Single(node => node.next == next.id).id, action);
        }

        public FlowNode Insert(int parentId, FlowAction action)
        {
            var parent = nodes.SingleOrDefault(node => node.id == parentId);
            if (parent == null) throw new InvalidDataException("找不到插入位置");
            var id = nodes.Count == 0 ? 1 : nodes.Max(node => node.id) + 1;
            var inserted = new FlowNode
            {
                id = id,
                action = action,
                next = parent.next,
                position = parent.position + new Vector2(180f, 0f),
            };
            parent.next = inserted.id;
            nodes.Add(inserted);
            return inserted;
        }

        public void Remove(FlowNode node)
        {
            if (node == null || node.action == FlowAction.Start || node.action == FlowAction.End) return;
            var parent = nodes.SingleOrDefault(candidate => candidate.next == node.id);
            if (parent != null) parent.next = node.next;
            nodes.Remove(node);
        }

        /// <summary>兼容旧宿主的布尔回调及失败抛异常约定。</summary>
        public void Run(BuildTarget target, Func<BuildTarget, bool> execute,
            Func<AssetValidator.Report> validateAssets = null, Func<BuildTarget, bool> buildBundles = null)
        {
            Execute(new FlowRunResult(), target, execute, validateAssets, buildBundles);
        }

        /// <summary>每次执行拥有独立结果。失败时保留出错节点和本次校验或 Player 报告。</summary>
        public FlowRunResult RunWithResult(BuildTarget target,
            Func<BuildTarget, PlayerBuildResult> buildPlayer = null,
            Func<AssetValidator.Report> validateAssets = null,
            Func<BuildTarget, bool> buildBundles = null)
        {
            var result = new FlowRunResult();
            try
            {
                Execute(result, target, requested =>
                {
                    result.Player = buildPlayer?.Invoke(requested);
                    if (result.Player == null || result.Player.Target != requested)
                        throw new InvalidDataException($"没有收到本次 {requested} 的 Player 构建结果");
                    if (!result.Player.Succeeded)
                        throw new InvalidDataException(result.Player.Error ?? $"BuildPlayer {result.Player.Status}");
                    return true;
                }, validateAssets, buildBundles);
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            return result;
        }

        private void Execute(FlowRunResult result, BuildTarget target, Func<BuildTarget, bool> execute,
            Func<AssetValidator.Report> validateAssets, Func<BuildTarget, bool> buildBundles)
        {
            foreach (var action in Plan())
            {
                result.Action = action;
                var actionResult = new FlowActionResult { Action = action };
                var started = DateTime.UtcNow;
                try
                {
                    switch (action)
                    {
                        case FlowAction.Layers:
                        {
                            var layers = Nova.Editor.Analyzers.NovaLayerDependencyValidator.ValidateCurrentProject(false);
                            if (!layers.passed) throw new InvalidDataException("八层依赖校验失败");
                            break;
                        }
                        case FlowAction.Assets:
                        case FlowAction.ValidateAssets:
                        {
                            // 资源检查是只读动作。它只能读取并返回本次报告，不能隐式重建 AB。
                            result.AssetReport = validateAssets != null
                                ? validateAssets()
                                : AssetValidator.ValidateAllReport();
                            var report = result.AssetReport;
                            if (report == null)
                                throw new InvalidDataException("资源校验没有返回本次执行结果");
                            if (report.Errors > 0)
                            {
                                var error = report.Findings.First(f => f.Level == AssetValidator.Severity.Error);
                                throw new InvalidDataException($"资源校验失败：{report.Errors} 个错误。" +
                                    $"[{error.Rule}] {error.Target} {error.Message}。报告 {AssetValidator.ReportPath}");
                            }
                            break;
                        }
                        case FlowAction.Bundles:
                        {
                            var built = buildBundles != null
                                ? buildBundles(target)
                                : AssetBundleBuilder.Build(target, NovaBuildProfile.LoadOrDefault()?.ContentVersion
                                    ?? PlayerSettings.bundleVersion);
                            if (!built) throw new InvalidDataException("AssetBundle 构建失败");
                            result.BundleBuilt = true;
                            break;
                        }
                        case FlowAction.Build:
                            if (execute == null || !execute(target))
                                throw new InvalidDataException("播放器构建失败，本次 PlayerBuilder 调用未返回成功结果");
                            break;
                        default:
                            throw new InvalidDataException($"不支持的流程操作：{action}");
                    }
                    actionResult.Succeeded = true;
                }
                catch (Exception ex)
                {
                    actionResult.Error = ex.Message;
                    throw;
                }
                finally
                {
                    actionResult.DurationMs = (DateTime.UtcNow - started).TotalMilliseconds;
                    result.AddActionResult(actionResult);
                }
            }
            result.Action = FlowAction.End;
        }

        public static string Describe(FlowAction action)
        {
            switch (action)
            {
                case FlowAction.Start: return "开始";
                case FlowAction.Layers: return "八层校验";
                case FlowAction.Assets: return "资源检查";
                case FlowAction.Build: return "播放器构建";
                case FlowAction.ValidateAssets: return "资源校验";
                case FlowAction.Bundles: return "AssetBundle 打包";
                case FlowAction.End: return "结束";
                default: return action.ToString();
            }
        }
    }
}
#endif
