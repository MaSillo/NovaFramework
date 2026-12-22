using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>
    /// 加载遮罩。
    ///
    /// 支持：
    /// - 确定性进度（有真实进度值时调 SetProgress）
    /// - 不确定进度（只显示转圈/提示文字）
    /// - 引用计数：多层同时请求时不会提前关闭（防止 A 关掉 B 还需要的那层）
    /// </summary>
    [UIWindow("ui_loading")]
    public sealed class UILoading : UIWindowBase
    {
        private static int _refCount;
        private static UILoading _instance;
        private static UIManager _ui;

        private Text _tipText;
        private Image _progressFill;
        private float _progress;

        public override UILayer Layer => UILayer.Top;
        public override bool IsFullScreen => true;
        public override bool IsCached => true;

        protected override string PrefabPath => "ui/common/loading";
        protected override bool UsesPrefab => false;

        // ── 静态入口（引用计数） ─────────────────────────────

        public static void Show(UIManager ui, string tip = "加载中…")
        {
            if (ui == null) return;

            _ui = ui;
            _refCount++;

            if (_refCount == 1) ui.Open("ui_loading");

            if (_instance != null) _instance.SetTip(tip);

            NovaLog.Info(LogChannel.Ui, "loading.show",
                new[] { new LogField("tip", tip), new LogField("refCount", _refCount) });
        }

        public static void HideLoading()
        {
            if (_refCount <= 0) return;

            _refCount--;

            NovaLog.Info(LogChannel.Ui, "loading.hide",
                new[] { new LogField("refCount", _refCount) });

            if (_refCount > 0) return;

            _refCount = 0;
            _ui?.Close("ui_loading");
            _ui = null;
        }

        /// <summary>强制关闭并清零（切场景 / 异常恢复时用）。</summary>
        public static void ForceHide()
        {
            _refCount = 0;
            _ui?.Close("ui_loading");
            _ui = null;
        }

        public static void SetProgress(float value)
        {
            if (_instance != null) _instance.ApplyProgress(value);
        }

        // ── 生命周期 ─────────────────────────────────────────

        protected override void OnBuildRoot(GameObject root)
        {
            var rt = root.GetComponent<RectTransform>();
            if (rt == null) rt = root.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            // 全屏半透明遮罩，阻挡点击
            var bg = root.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.75f);

            var font = UIMessageBox.LoadFont();

            _tipText = UIMessageBox.MakeText(root.transform, "Tip", "加载中…",
                new Vector2(0f, 60f), new Vector2(600f, 60f), 30, font, TextAnchor.MiddleCenter);

            var barBgGo = new GameObject("ProgressBg", typeof(RectTransform), typeof(Image));
            barBgGo.transform.SetParent(root.transform, false);

            var barBgRt = barBgGo.GetComponent<RectTransform>();
            barBgRt.sizeDelta = new Vector2(560f, 20f);
            barBgRt.anchoredPosition = new Vector2(0f, -20f);
            barBgGo.GetComponent<Image>().color = new Color(0.18f, 0.20f, 0.25f);

            var fillGo = new GameObject("ProgressFill", typeof(RectTransform), typeof(Image));
            fillGo.transform.SetParent(barBgGo.transform, false);

            var fillRt = fillGo.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;

            _progressFill = fillGo.GetComponent<Image>();
            _progressFill.color = new Color(0.32f, 0.72f, 0.98f);
            _progressFill.type = Image.Type.Filled;
            _progressFill.fillMethod = Image.FillMethod.Horizontal;
            _progressFill.fillAmount = 0f;
        }

        protected override void OnInit() => _instance = this;

        protected override void OnDispose()
        {
            if (ReferenceEquals(_instance, this)) _instance = null;
        }

        public void SetTip(string tip)
        {
            if (_tipText != null) _tipText.text = tip;
        }

        public void ApplyProgress(float value)
        {
            _progress = Mathf.Clamp01(value);

            if (_progressFill != null) _progressFill.fillAmount = _progress;
        }
    }
}