using System.Collections.Generic;
using Nova.Core.Logging;
using UnityEngine;

namespace Nova.Framework.UI
{
    /// <summary>
    /// 适配屏幕安全区域。
    ///
    /// 处理刘海屏、挖孔屏、圆角屏：把 Canvas 的 SafeArea 根节点
    /// 收缩到 Screen.safeArea 范围内，避免内容被遮挡。
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public sealed class SafeAreaAdapter : MonoBehaviour
    {
        private RectTransform _rect;
        private Rect _lastSafeArea;
        private Vector2Int _lastScreen;

        private static readonly List<SafeAreaAdapter> Active = new List<SafeAreaAdapter>();

        private void Awake()
        {
            _rect = GetComponent<RectTransform>();
            Apply();
        }

        private void OnEnable()
        {
            if (!Active.Contains(this)) Active.Add(this);
            Apply();
        }

        private void OnDisable() => Active.Remove(this);

        private void Update()
        {
            // 只在安全区或分辨率变化时重算，避免每帧开销
            if (Screen.safeArea == _lastSafeArea &&
                Screen.width == _lastScreen.x &&
                Screen.height == _lastScreen.y)
                return;

            Apply();
        }

        private void Apply()
        {
            if (_rect == null) _rect = GetComponent<RectTransform>();

            var safe = Screen.safeArea;
            _lastSafeArea = safe;
            _lastScreen = new Vector2Int(Screen.width, Screen.height);

            if (Screen.width <= 0 || Screen.height <= 0) return;

            var min = safe.position;
            var max = safe.position + safe.size;

            min.x /= Screen.width;
            min.y /= Screen.height;
            max.x /= Screen.width;
            max.y /= Screen.height;

            // 无刘海时保持铺满，避免浮点误差造成的 1px 缝隙
            var noNotch = Mathf.Approximately(min.x, 0f) && Mathf.Approximately(min.y, 0f)
                          && Mathf.Approximately(max.x, 1f) && Mathf.Approximately(max.y, 1f);

            _rect.anchorMin = noNotch ? Vector2.zero : min;
            _rect.anchorMax = noNotch ? Vector2.one : max;
            _rect.offsetMin = Vector2.zero;
            _rect.offsetMax = Vector2.zero;

            NovaLog.Info(LogChannel.Ui, "safe_area.applied",
                new[]
                {
                    new LogField("screen", $"{Screen.width}x{Screen.height}"),
                    new LogField("safe", $"{safe.width}x{safe.height}"),
                    new LogField("notch", !noNotch),
                });
        }

        /// <summary>给 UI 根节点挂上安全区适配（幂等）。</summary>
        public static SafeAreaAdapter Attach(RectTransform target)
        {
            if (target == null) return null;

            var existing = target.GetComponent<SafeAreaAdapter>();
            if (existing != null) return existing;

            return target.gameObject.AddComponent<SafeAreaAdapter>();
        }
    }
}