using System.Collections.Generic;
using Nova.Core.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>
    /// 为单个 ScrollRect 管理列表项的进场动画。
    ///
    /// 每个列表可单独创建动画器，同时播放互不干扰。
    /// Play 收集 Content 下自身启用的直接子项，按顺序错开透明度和缩放动画。
    /// 默认延迟 0.1 秒，动画和延迟都使用 Time.unscaledDeltaTime，
    /// 在游戏暂停时仍可播放。
    ///
    /// 再次调用 Play 会开始新一轮动画，Stop 会立即将各项设为终态。
    /// 每轮播放都检查代际号，防止上一次播放覆盖新状态。
    /// </summary>
    public sealed class ScrollRectAnimator
    {
        private readonly RectTransform _content;
        private readonly ScrollRect _scroll;

        private float _delay = 0.1f;
        private float _duration = 0.25f;
        private float _startAlpha;
        private float _endAlpha = 1f;
        private float _startScale = 0.92f;
        private float _endScale = 1f;

        private int _generation;
        private bool _running;

        private readonly List<CanvasGroup> _groups = new List<CanvasGroup>();
        private readonly List<RectTransform> _items = new List<RectTransform>();

        public ScrollRectAnimator(ScrollRect scroll)
        {
            _scroll = scroll;
            _content = scroll != null ? scroll.content : null;
        }

        /// <summary>配置延迟、时长以及透明度和缩放的起止值。</summary>
        public ScrollRectAnimator Configure(
            float delay = 0.1f,
            float duration = 0.25f,
            float startAlpha = 0f,
            float endAlpha = 1f,
            float startScale = 0.92f,
            float endScale = 1f)
        {
            _delay = Mathf.Max(0f, delay);
            _duration = Mathf.Max(0.01f, duration);
            _startAlpha = startAlpha;
            _endAlpha = endAlpha;
            _startScale = startScale;
            _endScale = endScale;

            return this;
        }

        /// <summary>
        /// 启动进场动画。每次调用会递增代际号，
        /// 上一轮没跑完的动画会在下一帧检测到代际变化后自行退出。
        /// </summary>
        public void Play()
        {
            if (_content == null) return;

            _generation++;
            _running = true;

            Collect();

            var gen = _generation;
            _ = PlayAsync(gen);
        }

        private void Collect()
        {
            _groups.Clear();
            _items.Clear();

            for (var i = 0; i < _content.childCount; i++)
            {
                var child = _content.GetChild(i);
                if (!child.gameObject.activeSelf) continue;

                _items.Add(child as RectTransform);

                var group = child.GetComponent<CanvasGroup>();
                if (group == null) group = child.gameObject.AddComponent<CanvasGroup>();

                _groups.Add(group);
            }

            NovaLog.Info(LogChannel.Ui, "scroll_anim.collect",
                new[] { new LogField("items", _items.Count) });
        }

        private async Cysharp.Threading.Tasks.UniTaskVoid PlayAsync(int generation)
        {
            // 初始状态：隐藏 + 缩小
            for (var i = 0; i < _groups.Count; i++)
            {
                if (_groups[i] == null) continue;

                _groups[i].alpha = _startAlpha;
                if (_items[i] != null) _items[i].localScale = Vector3.one * _startScale;
            }

            // 延迟播放，让进场动画与列表实例化错开。
            var waited = 0f;

            while (waited < _delay)
            {
                if (generation != _generation) return;

                await Cysharp.Threading.Tasks.UniTask.Yield();
                waited += Time.unscaledDeltaTime;
            }

            // 依次淡入（每条错开一点，形成瀑布效果）
            var elapsed = 0f;
            var stagger = _items.Count > 0 ? _duration * 0.5f / _items.Count : 0f;

            while (elapsed < _duration + stagger * _items.Count)
            {
                if (generation != _generation) return;

                for (var i = 0; i < _groups.Count; i++)
                {
                    var itemStart = stagger * i;
                    var t = Mathf.Clamp01((elapsed - itemStart) / _duration);

                    if (_groups[i] != null)
                        _groups[i].alpha = Mathf.Lerp(_startAlpha, _endAlpha, EaseOut(t));

                    if (_items[i] != null)
                        _items[i].localScale = Vector3.one * Mathf.Lerp(_startScale, _endScale, EaseOut(t));
                }

                await Cysharp.Threading.Tasks.UniTask.Yield();
                elapsed += Time.unscaledDeltaTime;
            }

            // The loop can finish on the same frame another Play or Stop changes the
            // generation. Never let an outdated run overwrite the newer run's state.
            if (generation != _generation) return;

            // 收尾：确保终态
            FinishItems();
            _running = false;
        }

        private void FinishItems()
        {
            for (var i = 0; i < _groups.Count; i++)
            {
                if (_groups[i] != null) _groups[i].alpha = _endAlpha;
                if (_items[i] != null) _items[i].localScale = Vector3.one * _endScale;
            }
        }

        private static float EaseOut(float t)
        {
            if (t >= 1f) return 1f;
            return 1f - (1f - t) * (1f - t);
        }

        /// <summary>立即结束动画（切界面时用）。</summary>
        public void Stop()
        {
            _generation++;
            FinishItems();
            _running = false;
        }

        public bool IsRunning => _running;

        /// <summary>为 ScrollRect 创建动画器。</summary>
        public static ScrollRectAnimator For(ScrollRect scroll) => new ScrollRectAnimator(scroll);
    }
}
