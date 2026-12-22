using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Nova.Components
{
    /// <summary>Briefly changes a UI Graphic's color while it is pressed.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Nova/UI/Flash Graphic")]
    public sealed class FlashGraphic : MonoBehaviour,
        IPointerDownHandler, IPointerUpHandler, IPointerExitHandler, ICancelHandler
    {
        [SerializeField] private Graphic _target;
        [SerializeField, Min(0f)] private float _decayTime = 0.15f;
        [SerializeField] private Color _defaultColor = Color.white;
        [SerializeField] private Color _flashColor = Color.white;
        [SerializeField] private bool _captureTargetColorOnEnable = true;

        private Color _restingColor;
        private bool _hasRestingColor;
        private int _activePointerId;
        private bool _isPressed;

        public Graphic Target
        {
            get => _target;
            set
            {
                if (_target == value) return;
                RestoreImmediately();
                _target = value;
                if (!isActiveAndEnabled || _target == null) return;

                _restingColor = _captureTargetColorOnEnable ? _target.color : _defaultColor;
                _hasRestingColor = true;
                _target.color = _restingColor;
            }
        }

        public float DecayTime
        {
            get => _decayTime;
            set => _decayTime = Mathf.Max(0f, value);
        }

        public Color DefaultColor
        {
            get => _defaultColor;
            set
            {
                _defaultColor = value;
                if (!_captureTargetColorOnEnable && isActiveAndEnabled)
                {
                    _restingColor = value;
                    _hasRestingColor = true;
                    if (!_isPressed && _target != null)
                        _target.color = value;
                }
            }
        }

        public Color FlashColor
        {
            get => _flashColor;
            set => _flashColor = value;
        }

        public bool CaptureTargetColorOnEnable
        {
            get => _captureTargetColorOnEnable;
            set => _captureTargetColorOnEnable = value;
        }

        private void Reset() => ResolveTarget();

        private void OnValidate()
        {
            _decayTime = Mathf.Max(0f, _decayTime);
            ResolveTarget();
        }

        private void OnEnable()
        {
            ResolveTarget();
            _isPressed = false;
            if (_target == null) return;

            _restingColor = _captureTargetColorOnEnable ? _target.color : _defaultColor;
            _hasRestingColor = true;
            _target.color = _restingColor;
        }

        private void OnDisable() => RestoreImmediately();

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData == null || eventData.button != PointerEventData.InputButton.Left || _target == null || _isPressed)
                return;

            _isPressed = true;
            _activePointerId = eventData.pointerId;
            _target.color = _flashColor;
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (!IsActivePointer(eventData)) return;
            RestoreWithDecay();
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            if (!IsActivePointer(eventData)) return;
            RestoreWithDecay();
        }

        public void OnCancel(BaseEventData eventData) => RestoreImmediately();

        /// <summary>Plays the flash effect without requiring a pointer event.</summary>
        public void Flash()
        {
            if (_target == null) ResolveTarget();
            if (_target == null) return;
            if (!_hasRestingColor)
            {
                _restingColor = _captureTargetColorOnEnable ? _target.color : _defaultColor;
                _hasRestingColor = true;
            }

            _target.color = _flashColor;
            if (_decayTime <= 0f) _target.color = _restingColor;
            else _target.CrossFadeColor(_restingColor, _decayTime, true, true);
        }

        private bool IsActivePointer(PointerEventData eventData)
        {
            return eventData != null && _isPressed && eventData.pointerId == _activePointerId;
        }

        private void RestoreWithDecay()
        {
            _isPressed = false;
            if (_target == null) return;
            if (_decayTime <= 0f) _target.color = _restingColor;
            else _target.CrossFadeColor(_restingColor, _decayTime, true, true);
        }

        private void RestoreImmediately()
        {
            _isPressed = false;
            if (_target != null && _hasRestingColor)
                _target.color = _restingColor;
        }

        private void ResolveTarget()
        {
            if (_target == null)
                _target = GetComponent<Graphic>();
        }
    }
}
