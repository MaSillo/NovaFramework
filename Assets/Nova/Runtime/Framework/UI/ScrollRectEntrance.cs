using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>Inspector-mountable lifecycle wrapper for ScrollRectAnimator.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ScrollRect))]
    [AddComponentMenu("Nova/UI/Scroll Rect Entrance")]
    public sealed class ScrollRectEntrance : MonoBehaviour
    {
        [SerializeField] private ScrollRect _scrollRect;
        [SerializeField] private bool _playOnEnable = true;
        [SerializeField] private bool _playOnFirstScroll;
        [SerializeField, Min(0f)] private float _delay = 0.1f;
        [SerializeField, Min(0.01f)] private float _duration = 0.25f;
        [SerializeField] private float _startAlpha;
        [SerializeField] private float _endAlpha = 1f;
        [SerializeField] private float _startScale = 0.92f;
        [SerializeField] private float _endScale = 1f;

        private ScrollRectAnimator _animator;
        private bool _waitingForScroll;

        public ScrollRect ScrollRect
        {
            get => _scrollRect;
            set
            {
                if (_scrollRect == value) return;
                DetachScrollListener();
                Stop();
                _scrollRect = value;
                AttachScrollListener();
            }
        }

        public bool PlayOnEnable { get => _playOnEnable; set => _playOnEnable = value; }
        public bool PlayOnFirstScroll
        {
            get => _playOnFirstScroll;
            set
            {
                if (_playOnFirstScroll == value) return;
                _playOnFirstScroll = value;
                AttachScrollListener();
            }
        }

        public float Delay { get => _delay; set => _delay = Mathf.Max(0f, value); }
        public float Duration { get => _duration; set => _duration = Mathf.Max(0.01f, value); }
        public float StartAlpha { get => _startAlpha; set => _startAlpha = value; }
        public float EndAlpha { get => _endAlpha; set => _endAlpha = value; }
        public float StartScale { get => _startScale; set => _startScale = value; }
        public float EndScale { get => _endScale; set => _endScale = value; }
        public bool IsRunning => _animator != null && _animator.IsRunning;

        private void Reset() => _scrollRect = GetComponent<ScrollRect>();

        private void OnValidate()
        {
            _delay = Mathf.Max(0f, _delay);
            _duration = Mathf.Max(0.01f, _duration);
        }

        private void OnEnable()
        {
            if (_scrollRect == null) _scrollRect = GetComponent<ScrollRect>();
            AttachScrollListener();
            if (_playOnEnable) Play();
        }

        private void OnDisable()
        {
            DetachScrollListener();
            Stop();
        }

        private void OnDestroy() => DetachScrollListener();

        public void Play()
        {
            if (_scrollRect == null) _scrollRect = GetComponent<ScrollRect>();
            if (_scrollRect == null || _scrollRect.content == null) return;

            _animator ??= ScrollRectAnimator.For(_scrollRect);
            _animator.Configure(_delay, _duration, _startAlpha, _endAlpha, _startScale, _endScale);
            _animator.Play();
            _waitingForScroll = false;
            if (_scrollRect != null) _scrollRect.onValueChanged.RemoveListener(OnScrollValueChanged);
        }

        public void Stop()
        {
            _waitingForScroll = false;
            _animator?.Stop();
        }

        private void AttachScrollListener()
        {
            DetachScrollListener();
            if (!isActiveAndEnabled || !_playOnFirstScroll || _scrollRect == null) return;
            _waitingForScroll = true;
            _scrollRect.onValueChanged.AddListener(OnScrollValueChanged);
        }

        private void DetachScrollListener()
        {
            if (_scrollRect != null)
                _scrollRect.onValueChanged.RemoveListener(OnScrollValueChanged);
            _waitingForScroll = false;
        }

        private void OnScrollValueChanged(Vector2 _)
        {
            if (!_waitingForScroll) return;
            Play();
        }
    }
}
