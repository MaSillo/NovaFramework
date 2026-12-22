using System;
using System.Collections.Generic;
using Nova.Core.DI;
using Nova.Core.Logging;
using Nova.Framework.Events;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.Services
{
    /// <summary>
    /// 按层级路径组织红点状态。
    ///
    /// 核心思想：红点是有层级的路径（如 "activity/spring/shop"），
    /// 子节点亮起时父节点自动亮。关闭父节点自身的状态不会清除子节点。
    ///
    /// 状态维护
    /// - _nodes 按路径索引节点状态。
    /// - 每个节点的 Bindings 持有界面绑定。
    /// - _dirty 收集受影响的节点，在 Set 完成向上传播后统一刷新。
    /// - 界面释放时应一并释放订阅。
    ///
    /// 使用建议
    /// 1. 用 RedDotPaths 常量引用常见路径。
    /// 2. 使用 IsOn 查询包含子节点传播结果的显示状态。
    /// 3. 通过 Snapshot 获取节点状态快照。
    /// </summary>
    public interface IRedDotService
    {
        /// <summary>设置某路径的红点状态（末端节点，true/false）。</summary>
        void Set(string path, bool on);

        /// <summary>查询某路径是否亮（含父节点传播的影响）。</summary>
        bool IsOn(string path);

        /// <summary>绑定 UI 物体：路径亮起时自动 SetActive(true)。</summary>
        IDisposable Bind(string path, GameObject target);

        /// <summary>绑定 UI 物体（Image 版，仅控制 enabled）。</summary>
        IDisposable Bind(string path, Image target);

        /// <summary>清空所有状态（切账号 / 场景销毁）。</summary>
        void Clear();

        /// <summary>整棵树快照，供 MCP / 调试面板读取。</summary>
        IReadOnlyList<RedDotSnapshot> Snapshot();
    }

    public readonly struct RedDotSnapshot
    {
        public RedDotSnapshot(string path, bool self, bool effective, int boundCount)
        {
            Path = path;
            Self = self;
            Effective = effective;
            BoundCount = boundCount;
        }

        /// <summary>节点路径。</summary>
        public readonly string Path;

        /// <summary>自身设置的值（不含子节点传播）。</summary>
        public readonly bool Self;

        /// <summary>最终显示值（自身或任一子节点亮）。</summary>
        public readonly bool Effective;

        /// <summary>绑定到该路径的 UI 物体数。</summary>
        public readonly int BoundCount;
    }

    [Service("redDot", After = new[] { "eventBus" })]
    public sealed class RedDotService : IRedDotService, IDisposable
    {
        private sealed class Node
        {
            public string Path;
            public bool Self;
            public bool Effective;
            public readonly List<Binding> Bindings = new List<Binding>();
        }

        private sealed class Binding : IDisposable
        {
            public string Path;
            public GameObject GameObject;
            public Image Image;
            public bool Disposed;

            public void Apply(bool on)
            {
                if (Disposed) return;

                if (GameObject != null) GameObject.SetActive(on);
                else if (Image != null) Image.enabled = on;
            }

            public void Dispose() => Disposed = true;
        }

        private readonly Dictionary<string, Node> _nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        private readonly HashSet<string> _dirty = new HashSet<string>(StringComparer.Ordinal);
        private readonly IEventBus _events;

        public RedDotService(IEventBus events = null)
        {
            _events = events;

            if (_events != null)
            {
                _events.Subscribe<GameEvents.DataReset>(OnDataReset);
            }
        }

        // ── 状态设置 ─────────────────────────────────────────

        [GameApi("设置某路径的红点状态；父路径会按子节点自动传播",
            Stability = ApiStability.Stable)]
        public void Set(string path, bool on)
        {
            if (string.IsNullOrEmpty(path)) return;

            var node = GetOrCreate(path);

            if (node.Self == on) return;

            node.Self = on;
            node.Effective = on || HasAnyChildOn(path);

            // 向上传播：父节点是否因这个变化而改变
            MarkDirtyAndPropagateUp(path);

            NovaLog.Info(LogChannel.Ui, "reddot.set",
                new[]
                {
                    new LogField("path", path),
                    new LogField("on", on),
                    new LogField("effective", node.Effective),
                });

            Flush();
        }

        [GameApi("查询红点的最终显示状态（含子节点传播结果）",
            Stability = ApiStability.Stable)]
        public bool IsOn(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;

            return _nodes.TryGetValue(path, out var node) && node.Effective;
        }

        // ── 绑定 ─────────────────────────────────────────────

        [GameApi("把红点绑定到 GameObject（整体显隐）；返回的 IDisposable 必须 Dispose 否则泄漏订阅",
            Stability = ApiStability.Stable)]
        public IDisposable Bind(string path, GameObject target)
        {
            if (string.IsNullOrEmpty(path) || target == null) return NoopDisposable.Instance;

            var node = GetOrCreate(path);
            var binding = new Binding { Path = path, GameObject = target };
            node.Bindings.Add(binding);

            binding.Apply(node.Effective);

            return binding;
        }

        [GameApi("把红点绑定到 Image（改 enabled）；返回的 IDisposable 必须 Dispose 否则泄漏订阅",
            Stability = ApiStability.Stable)]
        public IDisposable Bind(string path, Image target)
        {
            if (string.IsNullOrEmpty(path) || target == null) return NoopDisposable.Instance;

            var node = GetOrCreate(path);
            var binding = new Binding { Path = path, Image = target };
            node.Bindings.Add(binding);

            binding.Apply(node.Effective);

            return binding;
        }

        // ── 传播 ─────────────────────────────────────────────

        private void MarkDirtyAndPropagateUp(string path)
        {
            _dirty.Add(path);

            var current = path;

            while (true)
            {
                var slash = current.LastIndexOf('/');
                if (slash <= 0) break;

                var parentPath = current.Substring(0, slash);
                var parent = GetOrCreate(parentPath);

                var shouldBeOn = parent.Self || HasAnyChildOn(parentPath);

                if (parent.Effective == shouldBeOn) break; // 状态未变，不再向上

                parent.Effective = shouldBeOn;
                _dirty.Add(parentPath);

                current = parentPath;
            }
        }

        private bool HasAnyChildOn(string parentPath)
        {
            var prefix = parentPath + "/";
            var prefixLength = prefix.Length;

            foreach (var kv in _nodes)
            {
                if (kv.Key.Length <= prefixLength) continue;
                if (!kv.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;

                if (kv.Value.Self || kv.Value.Effective) return true;
            }

            return false;
        }

        /// <summary>刷新脏节点绑定的 UI。</summary>
        private void Flush()
        {
            if (_dirty.Count == 0) return;

            foreach (var path in _dirty)
            {
                if (!_nodes.TryGetValue(path, out var node)) continue;
                if (node.Bindings.Count == 0) continue;

                for (var i = node.Bindings.Count - 1; i >= 0; i--)
                {
                    var b = node.Bindings[i];

                    if (b.Disposed || (b.GameObject == null && b.Image == null))
                    {
                        node.Bindings.RemoveAt(i);
                        continue;
                    }

                    b.Apply(node.Effective);
                }
            }

            _dirty.Clear();
        }

        // ── 维护 ─────────────────────────────────────────────

        private Node GetOrCreate(string path)
        {
            if (_nodes.TryGetValue(path, out var node)) return node;

            node = new Node { Path = path };
            _nodes[path] = node;

            // 确保父节点存在，否则向上传播时创建时机不对
            var slash = path.LastIndexOf('/');
            if (slash > 0) GetOrCreate(path.Substring(0, slash));

            return node;
        }

        public void Clear()
        {
            foreach (var node in _nodes.Values)
            {
                node.Self = false;
                node.Effective = false;

                foreach (var b in node.Bindings) b.Apply(false);
            }

            _nodes.Clear();
            _dirty.Clear();

            NovaLog.Info(LogChannel.Ui, "reddot.cleared");
        }

        private void OnDataReset(GameEvents.DataReset e)
        {
            // 切账号必须清空；重连保留（服务器会重新下发）。
            if (e.Policy >= (int)Data.ResetPolicy.Full) Clear();
        }

        public IReadOnlyList<RedDotSnapshot> Snapshot()
        {
            var list = new List<RedDotSnapshot>(_nodes.Count);

            foreach (var kv in _nodes)
                list.Add(new RedDotSnapshot(kv.Key, kv.Value.Self, kv.Value.Effective, kv.Value.Bindings.Count));

            list.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
            return list;
        }

        public void Dispose() => Clear();

        private sealed class NoopDisposable : IDisposable
        {
            public static readonly NoopDisposable Instance = new NoopDisposable();
            public void Dispose() { }
        }
    }

    /// <summary>
    /// 红点路径常量。
    /// </summary>
    public static class RedDotPaths
    {
        public const string Activity = "activity";
        public const string ActivitySpring = "activity/spring";
        public const string ActivitySpringShop = "activity/spring/shop";

        public const string Hero = "hero";
        public const string HeroUpgrade = "hero/upgrade";

        public const string Mail = "mail";
        public const string Task = "task";
        public const string Package = "package";
    }
}
