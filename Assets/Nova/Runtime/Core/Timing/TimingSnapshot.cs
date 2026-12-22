using System;
using System.Collections.Generic;

namespace Nova.Core.Timing
{
    /// <summary>
    /// Collects named timing stages for one owner. Durations use the injected clock's game time by default.
    /// Set useUnscaledTime to true to measure the clock's UnscaledTime instead. Actual pause and scaling behavior
    /// follows the supplied IClock. Backward clock movement is clamped to zero duration. This type has no static state and is not thread-safe.
    /// </summary>
    public sealed class TimingSnapshot
    {
        /// <summary>A completed stage and its elapsed duration in seconds.</summary>
        public readonly struct Stage
        {
            public string Name { get; }
            public double ElapsedSeconds { get; }

            internal Stage(string name, double elapsedSeconds)
            {
                Name = name;
                ElapsedSeconds = elapsedSeconds;
            }
        }

        private readonly IClock _clock;
        private readonly bool _useUnscaledTime;
        private readonly List<Stage> _completed = new List<Stage>();
        private string _currentName;
        private double _currentStart;
        private bool _hasCurrentStage;

        /// <param name="clock">Clock used to measure elapsed time.</param>
        /// <param name="useUnscaledTime">When true, use IClock.UnscaledTime. Otherwise use IClock.Time.</param>
        public TimingSnapshot(IClock clock, bool useUnscaledTime = false)
        {
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _useUnscaledTime = useUnscaledTime;
        }

        /// <summary>The number of completed stages waiting to be drained.</summary>
        public int CompletedCount => _completed.Count;

        /// <summary>
        /// Completes the active stage, then starts a new stage with the supplied name.
        /// Passing null closes the active stage without starting another. An empty name is valid.
        /// </summary>
        public void Mark(string name)
        {
            var now = 0d;
            var hasReadTime = false;
            if (_hasCurrentStage)
            {
                now = ReadTime();
                hasReadTime = true;
                _completed.Add(new Stage(_currentName, GetElapsedSeconds(now, _currentStart)));
                _hasCurrentStage = false;
                _currentName = null;
            }

            if (name == null)
                return;

            if (!hasReadTime)
                now = ReadTime();

            _currentName = name;
            _currentStart = now;
            _hasCurrentStage = true;
        }

        /// <summary>
        /// Completes the final active stage, returns all completed stages in order, and clears this collector.
        /// The returned read-only collection is independent of future marks and drains.
        /// </summary>
        public IReadOnlyList<Stage> Drain()
        {
            if (_hasCurrentStage)
            {
                var now = ReadTime();
                _completed.Add(new Stage(_currentName, GetElapsedSeconds(now, _currentStart)));
            }

            var result = new List<Stage>(_completed).AsReadOnly();
            _completed.Clear();
            _currentName = null;
            _currentStart = 0d;
            _hasCurrentStage = false;
            return result;
        }

        private double ReadTime()
        {
            return _useUnscaledTime ? _clock.UnscaledTime : _clock.Time;
        }

        private static double GetElapsedSeconds(double end, double start)
        {
            var elapsed = end - start;
            if (double.IsNaN(elapsed) || double.IsInfinity(elapsed))
                throw new InvalidOperationException("The injected clock returned a non-finite elapsed time.");
            return elapsed < 0d ? 0d : elapsed;
        }
    }
}


