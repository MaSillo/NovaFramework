#if UNITY_2021_3_OR_NEWER
using System;
using Nova.Framework.Events;
using Nova.Core.Contracts;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>
    /// 将语言 Key 绑定到 UGUI Text 或 TextMeshPro 文本，并在 LangChanged 事件后刷新。
    ///
    /// 窗口或模块显式注入 ITextLookup 和 IEventBus，
    /// 分别用于查找译文和订阅语言切换事件。
    /// </summary>
    [AddComponentMenu("Nova/UI/Localized Text")]
    [DisallowMultipleComponent]
    public sealed class UILocalizedText : MonoBehaviour
    {
        [SerializeField]
        private string _key;

        private Text _text;
        private TextMeshProUGUI _tmpText;
        private ITextLookup _language;
        private IEventBus _events;
        private IDisposable _languageChangedToken;

        /// <summary>当前语言表中的文本 Key。</summary>
        public string Key
        {
            get => _key;
            set
            {
                _key = value;
                RefreshText();
            }
        }

        private void Awake() => EnsureText();

        private void OnEnable()
        {
            EnsureText();
            BindLanguageChanged();
            RefreshText();
        }

        /// <summary>注入语言服务和事件总线。可在窗口 OnInit 中调用。</summary>
        public void Initialize(ITextLookup language, IEventBus events)
        {
            if (language == null) throw new ArgumentNullException(nameof(language));
            if (events == null) throw new ArgumentNullException(nameof(events));
            ReleaseSubscription();
            _language = language;
            _events = events;
            EnsureText();

            if (isActiveAndEnabled) BindLanguageChanged();
            RefreshText();
        }

        /// <summary>按当前语言重绘绑定文本。</summary>
        public void RefreshText()
        {
            EnsureText();
            if (_text == null && _tmpText == null) return;

            var value = string.IsNullOrEmpty(_key)
                ? string.Empty
                : _language == null ? _key : _language.Get(_key);

            if (_text != null)
                _text.text = value;
            else
                _tmpText.text = value;
        }

        private void BindLanguageChanged()
        {
            if (_languageChangedToken != null || _events == null) return;
            _languageChangedToken = _events.Subscribe<GameEvents.LangChanged>(OnLanguageChanged);
        }

        private void OnLanguageChanged(GameEvents.LangChanged _) => RefreshText();

        private void EnsureText()
        {
            if (_text == null && _tmpText == null)
            {
                _text = GetComponent<Text>();
                if (_text == null)
                    _tmpText = GetComponent<TextMeshProUGUI>();
            }
        }

        private void OnDisable() => ReleaseSubscription();

        private void OnDestroy() => ReleaseSubscription();

        private void ReleaseSubscription()
        {
            _languageChangedToken?.Dispose();
            _languageChangedToken = null;
        }
    }
}
#endif
