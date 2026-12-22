using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Nova.Components
{
    /// <summary>Steps a bounded integer on tap and accelerates while a single pointer is held.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Button))]
    [AddComponentMenu("Nova/UI/Range Value Button")]
    public sealed class RangeValueButton : MonoBehaviour,
        IPointerDownHandler, IPointerUpHandler, IPointerExitHandler, ICancelHandler, ISubmitHandler
    {
        private const float FallbackDragThreshold = 10f;

        [SerializeField] private int _minValue;
        [SerializeField] private int _maxValue = 99;
        [SerializeField] private int _value;
        [SerializeField, Tooltip("Signed amount per step. Use -1 for a decrement button.")]
        private int _step = 1;

        [SerializeField, Min(0f)] private float _holdDelay = 0.1f;
        [SerializeField, Min(0f)] private float _stepsPerSecond = 8f;
        [SerializeField, Min(0f)] private float _acceleration = 50f;
        [SerializeField, Tooltip("Repeat multiplier. Negative reverses direction, zero allows taps only.")]
        private float _speed = 1f;

        private Button _button;
        private int _pointerId;
        private double _pressedAt;
        private long _appliedSteps;

        public int MinValue => _minValue;
        public int MaxValue => _maxValue;
        public int Value => _value;
        public int Step => _step;
        public bool IsPressed { get; private set; }

        public event Action<int> ValueChanged;
        public event Action<int> Released;

        private void OnValidate()
        {
            SetBounds(_minValue, _maxValue);
            _value = Mathf.Clamp(_value, _minValue, _maxValue);
            _holdDelay = Mathf.Max(0f, _holdDelay);
            _stepsPerSecond = Mathf.Max(0f, _stepsPerSecond);
            _acceleration = Mathf.Max(0f, _acceleration);
        }

        /// <summary>Silently initializes or rebinds a button, cancelling any previous press.</summary>
        public void Configure(int minValue, int maxValue, int value, int step = 1)
        {
            CancelPress();
            SetBounds(minValue, maxValue);
            _step = step;
            SetValue(value, false);
        }

        public void SetRange(int minValue, int maxValue)
        {
            SetBounds(minValue, maxValue);
            SetValue(_value);
        }

        private void SetBounds(int minValue, int maxValue)
        {
            _minValue = Mathf.Min(minValue, maxValue);
            _maxValue = Mathf.Max(minValue, maxValue);
        }

        public void SetValue(int value, bool notify = true)
        {
            int next = Mathf.Clamp(value, _minValue, _maxValue);
            if (_value == next) return;

            _value = next;
            if (notify) ValueChanged?.Invoke(next);
        }

        /// <summary>A negative multiplier reverses both taps and repeats. Zero disables repeats.</summary>
        public void SetSpeed(float speed)
        {
            if (float.IsNaN(speed) || float.IsInfinity(speed) || _speed == speed) return;
            CancelPress();
            _speed = speed;
        }

        public void StepOnce() => ApplySteps(1);

        private void ApplySteps(long count)
        {
            long step = _speed < 0f ? -(long)_step : _step;
            long next = _value + step * count;
            SetValue((int)Math.Max(_minValue, Math.Min(next, _maxValue)));
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData == null || eventData.button != PointerEventData.InputButton.Left ||
                IsPressed || !CanPress()) return;

            IsPressed = true;
            _pointerId = eventData.pointerId;
            _pressedAt = Time.unscaledTimeAsDouble;
            _appliedSteps = 0;
        }

        private void Update()
        {
            if (!IsPressed) return;
            if (!CanPress())
            {
                CancelPress();
                return;
            }

            long steps = GetRepeatSteps();
            if (steps <= _appliedSteps) return;

            long difference = steps - _appliedSteps;
            _appliedSteps = steps;
            ApplySteps(difference);
        }

        private long GetRepeatSteps()
        {
            double seconds = Time.unscaledTimeAsDouble - _pressedAt - _holdDelay;
            if (seconds <= 0d || _speed == 0f) return 0;

            // Integrate from the end of the delay. Apply only the new whole steps per frame.
            double distance = Math.Abs(_speed) * seconds * (_stepsPerSecond + 0.5d * _acceleration * seconds);
            return (long)Math.Min(distance, uint.MaxValue);
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (!IsActivePointer(eventData) || eventData.button != PointerEventData.InputButton.Left) return;
            // ScrollRect also sends a pointer-up when it takes over a drag.
            bool dragCandidate = IsScrollDragCandidate(eventData);
            CancelPress();
            if (eventData.dragging || dragCandidate || !CanPress()) return;
            if (eventData.pointerPressRaycast.gameObject != null && !IsOverButton(eventData)) return;

            long remaining = Math.Max(1L, GetRepeatSteps()) - _appliedSteps;
            if (remaining > 0) ApplySteps(remaining);
            Released?.Invoke(_value);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            if (IsActivePointer(eventData) && !IsOverButton(eventData)) CancelPress();
        }

        public void OnSubmit(BaseEventData eventData)
        {
            if (IsPressed || !CanPress()) return;
            StepOnce();
            Released?.Invoke(_value);
        }

        private bool CanPress()
        {
            if (!isActiveAndEnabled) return false;
            if (_button == null) _button = GetComponent<Button>();
            return _button != null && _button.isActiveAndEnabled && _button.IsInteractable();
        }

        private bool IsActivePointer(PointerEventData eventData) =>
            IsPressed && eventData != null && eventData.pointerId == _pointerId;

        private bool IsOverButton(PointerEventData eventData)
        {
            var hit = eventData.pointerCurrentRaycast.gameObject;
            return hit != null && hit.transform.IsChildOf(transform);
        }

        private bool IsScrollDragCandidate(PointerEventData eventData)
        {
            if (eventData.dragging || eventData.pointerDrag == null ||
                eventData.pointerDrag.GetComponentInParent<ScrollRect>() == null)
                return false;

            var eventSystem = EventSystem.current;
            float threshold = eventData.useDragThreshold
                ? eventSystem != null ? eventSystem.pixelDragThreshold : FallbackDragThreshold
                : 0f;
            float distanceSquared = (eventData.position - eventData.pressPosition).sqrMagnitude;
            return threshold > 0f
                ? distanceSquared >= threshold * threshold
                : distanceSquared > 0f;
        }

        public void CancelPress() => IsPressed = false;
        public void OnCancel(BaseEventData eventData) => CancelPress();
        private void OnDisable() => CancelPress();
        private void OnApplicationFocus(bool focused) { if (!focused) CancelPress(); }
        private void OnApplicationPause(bool paused) { if (paused) CancelPress(); }
    }
}
