using UnityEngine;
using UnityEngine.UI;

namespace Nova.Components
{
    /// <summary>Copies a source RectTransform's dimensions into this object's layout constraints.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    [AddComponentMenu("Nova/UI/Layout Element Size Source")]
    public sealed class LayoutElementSizeSource : LayoutElement
    {
        [SerializeField] private RectTransform _copySource;
        [SerializeField] private bool _copyPreferredSize;
        [SerializeField] private bool _copyMinimumSize;
        [SerializeField] private float _paddingWidth;
        [SerializeField] private float _paddingHeight;

        private Vector2 _lastSourceSize;
        private bool _hasLastSourceSize;

        public RectTransform CopySource
        {
            get => _copySource;
            set
            {
                if (_copySource == value) return;
                _copySource = value;
                _hasLastSourceSize = false;
                RefreshLayout();
            }
        }

        public bool CopyPreferredSize
        {
            get => _copyPreferredSize;
            set { if (_copyPreferredSize != value) { _copyPreferredSize = value; RefreshLayout(); } }
        }

        public bool CopyMinimumSize
        {
            get => _copyMinimumSize;
            set { if (_copyMinimumSize != value) { _copyMinimumSize = value; RefreshLayout(); } }
        }

        public float PaddingWidth
        {
            get => _paddingWidth;
            set { if (!Mathf.Approximately(_paddingWidth, value)) { _paddingWidth = value; RefreshLayout(); } }
        }

        public float PaddingHeight
        {
            get => _paddingHeight;
            set { if (!Mathf.Approximately(_paddingHeight, value)) { _paddingHeight = value; RefreshLayout(); } }
        }

        public override float preferredWidth => IsActive() && _copyPreferredSize && _copySource != null
            ? _copySource.rect.width + _paddingWidth
            : -1f;

        public override float preferredHeight => IsActive() && _copyPreferredSize && _copySource != null
            ? _copySource.rect.height + _paddingHeight
            : -1f;

        public override float minWidth => IsActive() && _copyMinimumSize && _copySource != null
            ? _copySource.rect.width + _paddingWidth
            : -1f;

        public override float minHeight => IsActive() && _copyMinimumSize && _copySource != null
            ? _copySource.rect.height + _paddingHeight
            : -1f;

        public override int layoutPriority => 2;

        protected override void OnEnable()
        {
            base.OnEnable();
            _hasLastSourceSize = false;
            RefreshLayout();
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            RefreshLayout();
        }

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            base.OnValidate();
            _hasLastSourceSize = false;
            RefreshLayout();
        }
#endif

        private void LateUpdate()
        {
            if (_copySource == null)
            {
                if (!_hasLastSourceSize) return;
                _hasLastSourceSize = false;
                RefreshLayout();
                return;
            }

            var sourceSize = _copySource.rect.size;
            if (_hasLastSourceSize && sourceSize == _lastSourceSize) return;

            _lastSourceSize = sourceSize;
            _hasLastSourceSize = true;
            RefreshLayout();
        }

        /// <summary>Requests a layout rebuild after a source or padding value changes.</summary>
        public void RefreshLayout()
        {
            var rectTransform = transform as RectTransform;
            if (rectTransform != null)
                LayoutRebuilder.MarkLayoutForRebuild(rectTransform);
        }
    }
}
