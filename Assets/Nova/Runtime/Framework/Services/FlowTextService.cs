using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.Services
{
    public enum FlowTextStyle
    {
        /// <summary>普通提示（白字）。</summary>
        Normal = 0,

        /// <summary>错误/警告（红字）。</summary>
        Error = 1,

        /// <summary>成功（绿字）。</summary>
        Success = 2,

        /// <summary>金色，用于奖励提示。</summary>
        Reward = 3,
    }

    public readonly struct FlowTextRequest
    {
        public FlowTextRequest(string text, FlowTextStyle style = FlowTextStyle.Normal, float duration = 2f)
        {
            Text = text;
            Style = style;
            Duration = duration;
        }

        public readonly string Text;
        public readonly FlowTextStyle Style;
        public readonly float Duration;
    }

    /// <summary>
    /// 飘字和短时提示服务。
    ///
    /// 通过 CreateItem 创建提示节点。
    /// 默认使用代码构建 UI，不依赖 Prefab 或资源包。
    /// 需要自定义表现时可调整节点构建和样式映射。
    ///
    /// 队列语义：同一条消息不重复叠加（避免连点刷屏），
    /// 且限制同屏数量，超出则挤掉最旧的。
    /// </summary>
    public interface IFlowTextService
    {
        void Show(string text, FlowTextStyle style = FlowTextStyle.Normal, float duration = 2f);

        void ShowError(string text);

        void ShowSuccess(string text);

        void Clear();
    }

    public sealed class FlowTextService : IFlowTextService, IDisposable
    {
        /// <summary>同屏最大条数，超出挤掉最旧的。</summary>
        public int MaxVisible { get; set; } = 5;

        /// <summary>是否对相同文案去重（防连点刷屏）。</summary>
        public bool Deduplicate { get; set; } = true;

        private readonly Transform _parent;
        private readonly List<Entry> _visible = new List<Entry>();
        private readonly HashSet<string> _activeTexts = new HashSet<string>(StringComparer.Ordinal);
        private bool _disposed;

        private sealed class Entry
        {
            public GameObject Root;
            public string Text;
            public float ExpireAt;
        }

        public FlowTextService(Transform parent) => _parent = parent;

        [GameApi("飘字提示；Deduplicate=true 时相同文案在存活期内只显示一次",
            Stability = ApiStability.Stable)]
        public void Show(string text, FlowTextStyle style = FlowTextStyle.Normal, float duration = 2f)
        {
            if (_disposed || string.IsNullOrEmpty(text)) return;

            if (Deduplicate && _activeTexts.Contains(text))
            {
                NovaLog.Info(LogChannel.Ui, "flow_text.duplicated",
                    new[] { new LogField("text", text) });
                return;
            }

            // 超出上限先挤掉最旧的
            while (_visible.Count >= MaxVisible) RemoveAt(0);

            var go = CreateItem(text, style);
            var entry = new Entry
            {
                Root = go,
                Text = text,
                ExpireAt = Time.realtimeSinceStartup + Mathf.Max(0.5f, duration),
            };

            _visible.Add(entry);
            _activeTexts.Add(text);

            NovaLog.Info(LogChannel.Ui, "flow_text.show",
                new[]
                {
                    new LogField("text", text),
                    new LogField("style", style.ToString()),
                    new LogField("visible", _visible.Count),
                });

            ExpireAsync(entry).Forget();
        }

        [GameApi("成功样式飘字；等价于 Show(text, Success)",
            Stability = ApiStability.Stable)]
        public void ShowSuccess(string text) => Show(text, FlowTextStyle.Success);

        [GameApi("错误样式飘字；等价于 Show(text, Error)",
            Stability = ApiStability.Stable)]
        public void ShowError(string text) => Show(text, FlowTextStyle.Error);

        private async UniTaskVoid ExpireAsync(Entry entry)
        {
            var token = entry.Root.GetInstanceID();

            while (!_disposed && entry.Root != null)
            {
                if (Time.realtimeSinceStartup >= entry.ExpireAt) break;
                await UniTask.Yield();
            }

            var index = _visible.IndexOf(entry);
            if (index >= 0) RemoveAt(index);
        }

        private void RemoveAt(int index)
        {
            if (index < 0 || index >= _visible.Count) return;

            var entry = _visible[index];
            _visible.RemoveAt(index);
            _activeTexts.Remove(entry.Text);

            if (entry.Root != null) UnityEngine.Object.Destroy(entry.Root);
        }

        // ── 视图构建 ─────────────────────────────────────────

        private GameObject CreateItem(string text, FlowTextStyle style)
        {
            var go = new GameObject("FlowText");
            go.transform.SetParent(_parent != null ? _parent : null, false);

            var rt = go.AddComponent<RectTransform>();
            rt.sizeDelta = new Vector2(800f, 60f);
            rt.anchoredPosition = new Vector2(0f, 120f + _visible.Count * 66f);

            var label = go.AddComponent<Text>();
            label.text = text;
            label.font = LoadFont();
            label.fontSize = 28;
            label.alignment = TextAnchor.MiddleCenter;
            label.color = StyleColor(style);
            label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;

            return go;
        }

        private static Color StyleColor(FlowTextStyle style)
        {
            switch (style)
            {
                case FlowTextStyle.Error: return new Color(1f, 0.35f, 0.35f);
                case FlowTextStyle.Success: return new Color(0.4f, 0.9f, 0.5f);
                case FlowTextStyle.Reward: return new Color(1f, 0.85f, 0.3f);
                default: return Color.white;
            }
        }

        private static Font LoadFont()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font != null) return font;

            return Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        public void Clear()
        {
            for (var i = _visible.Count - 1; i >= 0; i--) RemoveAt(i);

            _visible.Clear();
            _activeTexts.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
        }
    }
}