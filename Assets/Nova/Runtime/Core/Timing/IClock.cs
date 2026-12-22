using System;

namespace Nova.Core.Timing
{
    /// <summary>
    /// 时间源抽象。业务禁止直接使用 UnityEngine.Time / DateTime.Now：
    /// 测试需要快进、暂停需要冻结、回放需要确定性。
    /// </summary>
    public interface IClock
    {
        /// <summary>本帧缩放后时间（受 TimeScale 与暂停影响）。</summary>
        float DeltaTime { get; }

        /// <summary>本帧真实时间（不受暂停影响，用于 UI 动画兜底）。</summary>
        float UnscaledDeltaTime { get; }

        /// <summary>启动至今的缩放时间（秒）。</summary>
        double Time { get; }

        /// <summary>启动至今的真实时间（秒）。</summary>
        double UnscaledTime { get; }

        bool IsPaused { get; }

        void Pause();
        void Resume();
    }

    /// <summary>
    /// 可手动驱动的时间源。用于单测与离线模拟，让“等 3 秒”变成一次调用。
    /// </summary>
    public sealed class ManualClock : IClock
    {
        private double _time;
        private bool _paused;
        private float _timeScale = 1f;
        private float _deltaTime;

        public ManualClock(float frameDelta = 1f / 60f) => DeltaTime = frameDelta;

        /// <summary>模拟帧长，必须为有限正数。</summary>
        public float DeltaTime
        {
            get => _deltaTime;
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
                    throw new ArgumentOutOfRangeException(nameof(value), "DeltaTime must be a finite positive value.");
                _deltaTime = value;
            }
        }
        public float UnscaledDeltaTime => DeltaTime;
        public double Time => _time;
        public double UnscaledTime => _time;
        public bool IsPaused => _paused;

        public float TimeScale
        {
            get => _timeScale;
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value) || value < 0f)
                    throw new ArgumentOutOfRangeException(nameof(value), "TimeScale must be finite and non-negative.");
                _timeScale = value;
            }
        }

        public void Pause() => _paused = true;
        public void Resume() => _paused = false;

        /// <summary>推进指定的未缩放时长，并按当前 TimeScale 更新模拟时间。</summary>
        public void Advance(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0d)
                throw new ArgumentOutOfRangeException(nameof(seconds), "Advance duration must be finite and non-negative.");
            if (_paused || _timeScale == 0f || seconds == 0d) return;

            var advancedTime = _time + seconds * _timeScale;
            if (double.IsNaN(advancedTime) || double.IsInfinity(advancedTime))
                throw new ArgumentOutOfRangeException(nameof(seconds), "Advance would exceed the supported time range.");
            _time = advancedTime;
        }
    }
}
