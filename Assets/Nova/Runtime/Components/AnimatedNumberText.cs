using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Nova.Components
{
    /// <summary>Integer counter for rewards, currency and combat power. Retargets from the visible value.</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Nova/UI/Animated Number Text")]
    public sealed class AnimatedNumberText : MonoBehaviour
    {
        [SerializeField, Min(0f)] private float _duration = 1f;
        [SerializeField] private bool _useUnscaledTime = true;
        [SerializeField] private bool _compactAtRest;
        [SerializeField] private bool _animateScale;
        [SerializeField, Min(0f)] private float _scaleFactor = 1.2f;
        [SerializeField, Min(0f)] private float _scaleDuration = 0.1f;
        [Tooltip("Optional formatted output, e.g. bind a TMP label's dynamic string setter.")]
        [SerializeField] private UnityEvent<string> _onTextChanged = new UnityEvent<string>();

        private Text _text;
        private long _start;
        private float _elapsed;
        private float _scaleElapsed;
        private Vector3 _originalScale;
        private bool _ownsScale;

        public long DisplayNumber { get; private set; }
        public long TargetNumber { get; private set; }
        public bool IsAnimating { get; private set; }
        public float Duration { get => _duration; set => _duration = Mathf.Max(0f, value); }
        public bool UseUnscaledTime { get => _useUnscaledTime; set => _useUnscaledTime = value; }
        public bool CompactAtRest { get => _compactAtRest; set => _compactAtRest = value; }
        public bool AnimateScale { get => _animateScale; set => _animateScale = value; }
        public UnityEvent<string> OnTextChanged => _onTextChanged;
        public event Action<long> DisplayChanged;

        public void SetNumber(long number, bool immediate = false)
        {
            if (_text == null) _text = GetComponent<Text>();
            if (immediate || !isActiveAndEnabled || _duration <= 0f || number == DisplayNumber)
            {
                TargetNumber = number;
                Finish();
                return;
            }

            if (IsAnimating && TargetNumber == number) return;
            if (!IsAnimating && _animateScale)
            {
                _originalScale = transform.localScale;
                _ownsScale = true;
                _scaleElapsed = 0f;
            }

            _start = DisplayNumber;
            TargetNumber = number;
            _elapsed = 0f;
            IsAnimating = true;
            Render(false);
        }

        private void Update() => Advance(_useUnscaledTime ? Time.unscaledDeltaTime : Time.deltaTime);

        /// <summary>Advance by seconds. Update does this automatically in Play Mode.</summary>
        public void Advance(float seconds)
        {
            if (!IsAnimating || !(seconds > 0f)) return;
            _elapsed += seconds;
            if (_elapsed >= _duration)
            {
                Finish();
                return;
            }

            if (_ownsScale)
            {
                _scaleElapsed += seconds;
                float t = _scaleDuration <= 0f ? 1f : _scaleElapsed / _scaleDuration;
                transform.localScale = _originalScale * Mathf.Lerp(1f, _scaleFactor, t);
            }

            // Decimal keeps large Int64 counters precise and prevents overflow across zero.
            decimal progress = (decimal)(_elapsed / _duration);
            long next = (long)(_start + ((decimal)TargetNumber - _start) * progress);
            if (next == DisplayNumber) return;
            DisplayNumber = next;
            Render(true);
        }

        public void Finish()
        {
            bool changed = DisplayNumber != TargetNumber;
            DisplayNumber = TargetNumber;
            IsAnimating = false;
            RestoreScale();
            Render(changed);
        }

        private void Render(bool changed)
        {
            long current = DisplayNumber;
            string value = FormatNumber(current, _compactAtRest && !IsAnimating);
            if (_text != null) _text.text = value;
            _onTextChanged.Invoke(value);
            if (changed && DisplayNumber == current) DisplayChanged?.Invoke(current);
        }

        // Use the compact display thresholds and keep negative values unabridged.
        public static string FormatNumber(long value, bool compact)
        {
            if (compact && value >= 100000000) return (value / 1000000).ToString(CultureInfo.InvariantCulture) + "M";
            if (compact && value >= 100000) return (value / 1000).ToString(CultureInfo.InvariantCulture) + "K";
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private void RestoreScale()
        {
            if (!_ownsScale) return;
            transform.localScale = _originalScale;
            _ownsScale = false;
        }

        private void OnDisable()
        {
            // Do not dispatch callbacks during teardown. Pooled labels resume from their displayed value.
            IsAnimating = false;
            TargetNumber = DisplayNumber;
            RestoreScale();
        }
    }
}
