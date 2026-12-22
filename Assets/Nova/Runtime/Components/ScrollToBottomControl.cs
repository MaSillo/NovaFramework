using UnityEngine;
using UnityEngine.UI;

namespace Nova.Components
{
    /// <summary>Shows a control while its ScrollRect is above the bottom and provides a button-callable scroll action.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    [AddComponentMenu("Nova/UI/Scroll To Bottom Control")]
    public sealed class ScrollToBottomControl : MonoBehaviour
    {
        [SerializeField] private ScrollRect _scrollRect;
        [SerializeField] private CanvasGroup _canvasGroup;
        [SerializeField, Min(0f)] private float _bottomThreshold = 0.001f;

        private ScrollRect _subscribedScrollRect;

        /// <summary>The ScrollRect whose vertical position controls visibility.</summary>
        public ScrollRect ScrollRect
        {
            get => _scrollRect;
            set
            {
                if (_scrollRect == value)
                    return;

                _scrollRect = value;
                RebindScrollRect();
                RefreshVisibility();
            }
        }

        /// <summary>The CanvasGroup used to show or hide this control.</summary>
        public CanvasGroup CanvasGroup
        {
            get => _canvasGroup;
            set
            {
                if (_canvasGroup == value)
                    return;

                _canvasGroup = value;
                RefreshVisibility();
            }
        }

        /// <summary>Normalized vertical distance from the bottom at which the control is hidden.</summary>
        public float BottomThreshold
        {
            get => _bottomThreshold;
            set
            {
                _bottomThreshold = Mathf.Clamp01(value);
                RefreshVisibility();
            }
        }

        private void Reset()
        {
            ResolveReferences();
        }

        private void OnValidate()
        {
            _bottomThreshold = Mathf.Clamp01(_bottomThreshold);
            RebindScrollRect();
            RefreshVisibility();
        }

        private void OnEnable()
        {
            ResolveReferences();
            RebindScrollRect();
            RefreshVisibility();
        }

        private void OnDisable()
        {
            UnsubscribeFromScrollRect();
        }

        /// <summary>Moves the assigned ScrollRect to its bottom while preserving its horizontal position.</summary>
        public void ScrollToBottom()
        {
            if (_scrollRect == null)
                ResolveReferences();

            if (_scrollRect == null)
                return;

            var position = _scrollRect.normalizedPosition;
            _scrollRect.normalizedPosition = new Vector2(position.x, 0f);
            RefreshVisibility();
        }

        private void OnScrollRectValueChanged(Vector2 position)
        {
            RefreshVisibility();
        }

        private void RefreshVisibility()
        {
            if (_scrollRect == null || _canvasGroup == null)
                return;

            SetVisible(_scrollRect.verticalNormalizedPosition >= _bottomThreshold);
        }

        private void SetVisible(bool visible)
        {
            _canvasGroup.alpha = visible ? 1f : 0f;
            _canvasGroup.interactable = visible;
            _canvasGroup.blocksRaycasts = visible;
        }

        private void ResolveReferences()
        {
            if (_scrollRect == null)
                _scrollRect = GetComponentInParent<ScrollRect>();

            if (_canvasGroup == null)
                _canvasGroup = GetComponent<CanvasGroup>();
        }

        private void RebindScrollRect()
        {
            if (!isActiveAndEnabled)
            {
                UnsubscribeFromScrollRect();
                return;
            }

            if (_subscribedScrollRect == _scrollRect)
                return;

            UnsubscribeFromScrollRect();
            if (_scrollRect == null)
                return;

            _subscribedScrollRect = _scrollRect;
            _subscribedScrollRect.onValueChanged.AddListener(OnScrollRectValueChanged);
        }

        private void UnsubscribeFromScrollRect()
        {
            if (_subscribedScrollRect != null)
                _subscribedScrollRect.onValueChanged.RemoveListener(OnScrollRectValueChanged);

            _subscribedScrollRect = null;
        }
    }
}