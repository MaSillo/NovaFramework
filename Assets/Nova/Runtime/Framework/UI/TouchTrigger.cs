using System;
using Nova.Core.Logging;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>
    /// 长按与连点触发器。
    ///
    /// 能力：
    /// - 长按（按住超过阈值触发，可重复）
    /// - 连点（N 秒内点 M 次触发）
    /// - 点击节流（防连点误触）
    ///
    /// 挂在任何带 Graphic 的物体上即可，不需要改动 Button。
    /// </summary>
    [RequireComponent(typeof(Graphic))]
    public sealed class TouchTrigger : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler, IPointerClickHandler
    {
        [Header("长按")]
        [SerializeField] private bool _enableLongPress = true;
        [SerializeField] private float _longPressSeconds = 0.6f;

        /// <summary>按住时是否持续触发（false 则只触发一次）。</summary>
        [SerializeField] private bool _repeatWhileHeld;

        [SerializeField] private float _repeatInterval = 0.12f;

        [Header("连点")]
        [SerializeField] private bool _enableMultiClick;
        [SerializeField] private int _mutiClickCount = 5;
        [SerializeField] private float _multiClickWindow = 2f;

        [Header("节流")]
        [SerializeField] private float _clickThrottle = 0f;

        public event Action OnClick;
        public event Action OnLongPress;
        public event Action<int> OnMultiClick;

        private bool _pressed;
        private float _pressStart;
        private float _nextRepeat;
        private bool _longPressFired;
        private float _lastClickTime = -999f;

        private readonly System.Collections.Generic.List<float> _clickTimes =
            new System.Collections.Generic.List<float>();

        private void Update()
        {
            if (!_pressed || !_enableLongPress) return;

            var held = Time.unscaledTime - _pressStart;

            if (held < _longPressSeconds) return;

            if (!_longPressFired)
            {
                _longPressFired = true;
                _nextRepeat = Time.unscaledTime + _repeatInterval;
                FireLongPress();
                return;
            }

            if (!_repeatWhileHeld) return;
            if (Time.unscaledTime < _nextRepeat) return;

            _nextRepeat = Time.unscaledTime + _repeatInterval;
            FireLongPress();
        }

        private void FireLongPress()
        {
            NovaLog.Info(LogChannel.Ui, "touch.long_press",
                new[] { new LogField("name", gameObject.name) });

            OnLongPress?.Invoke();
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            _pressed = true;
            _pressStart = Time.unscaledTime;
            _longPressFired = false;
        }

        public void OnPointerUp(PointerEventData eventData) => Reset();

        public void OnPointerExit(PointerEventData eventData) => Reset();

        private void Reset()
        {
            _pressed = false;
            _longPressFired = false;
        }

        private void OnDisable()
        {
            // A pointer-up callback is not guaranteed when a window hides or an item
            // is recycled while pressed. Prevent the old press from firing on re-enable.
            Reset();
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            var now = Time.unscaledTime;

            // 节流：连点过快直接丢弃
            if (_clickThrottle > 0f && now - _lastClickTime < _clickThrottle)
            {
                NovaLog.Info(LogChannel.Ui, "touch.throttled",
                    new[] { new LogField("name", gameObject.name) });
                return;
            }

            _lastClickTime = now;
            OnClick?.Invoke();

            if (!_enableMultiClick) return;

            _clickTimes.Add(now);

            // 清掉窗口期之外的
            var cutoff = now - _multiClickWindow;
            for (var i = _clickTimes.Count - 1; i >= 0; i--)
                if (_clickTimes[i] < cutoff) _clickTimes.RemoveAt(i);

            if (_clickTimes.Count < _mutiClickCount) return;

            _clickTimes.Clear();

            NovaLog.Info(LogChannel.Ui, "touch.multi_click",
                new[]
                {
                    new LogField("name", gameObject.name),
                    new LogField("count", _mutiClickCount),
                });

            OnMultiClick?.Invoke(_mutiClickCount);
        }

        /// <summary>静态便捷方法：给按钮加长按（无则自动添加）。</summary>
        public static TouchTrigger Ensure(GameObject target)
        {
            if (target == null) return null;

            var trigger = target.GetComponent<TouchTrigger>();
            if (trigger != null) return trigger;

            if (target.GetComponent<Graphic>() == null) return null;

            return target.AddComponent<TouchTrigger>();
        }
    }
}
