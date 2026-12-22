using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nova.Components
{
    /// <summary>A single-use animation handle. Tracks in a stage run together, Then starts a new stage.</summary>
    public sealed partial class NTweenGroup : IDisposable
    {
        private enum State { Building, Playing, Paused, Completed, Cancelled }

        private sealed class Stage
        {
            internal readonly List<Track> Tracks = new List<Track>();
            internal float Duration;
            internal Action Callback;
        }

        private readonly List<Stage> _stages = new List<Stage>();
        private Stage _building;
        private GameObject _owner;
        private NTweenScope _scope;
        private bool _unscaled = true;
        private State _state;
        private int _index;
        private float _elapsed;
        private Action _complete;
        private Action _destroyEffects;

        public string Key { get; }
        public bool IsActive => _state == State.Playing || IsPaused;
        public bool IsPaused => _state == State.Paused;
        public bool IsCompleted => _state == State.Completed;
        public bool IsCancelled => _state == State.Cancelled;

        internal NTweenGroup(GameObject owner, string key)
        {
            _owner = owner;
            Key = key;
        }

        private void RequireBuilding()
        {
            if (_state != State.Building)
                throw new InvalidOperationException("Configure a fresh nTween.Group before calling Play.");
        }

        private static float Seconds(float value)
        {
            if (value < 0f || float.IsNaN(value) || float.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), "Use a finite non-negative duration.");
            return value;
        }

        public NTweenGroup UseUnscaledTime(bool value = true)
        {
            RequireBuilding();
            _unscaled = value;
            return this;
        }

        public NTweenGroup Then()
        {
            RequireBuilding();
            _building = null;
            return this;
        }

        public NTweenGroup Wait(float seconds)
        {
            RequireBuilding();
            _stages.Add(new Stage { Duration = Seconds(seconds) });
            return Then();
        }

        public NTweenGroup Call(Action callback)
        {
            RequireBuilding();
            _stages.Add(new Stage { Callback = callback ?? throw new ArgumentNullException(nameof(callback)) });
            return Then();
        }

        public NTweenGroup OnComplete(Action callback)
        {
            if (_state == State.Building || IsActive) _complete += callback;
            return this;
        }

        /// <summary>Explicit opt-in for disposable effects only. Cancellation always preserves objects.</summary>
        public NTweenGroup DestroyOnComplete(GameObject effect)
        {
            if ((_state == State.Building || IsActive) && effect != null)
                _destroyEffects += () => { if (effect != null) UnityEngine.Object.Destroy(effect); };
            return this;
        }

        public NTweenGroup Play()
        {
            if (_state != State.Building) return this;
            if (_owner == null || !_owner.activeInHierarchy || !Application.IsPlaying(_owner) ||
                _stages.Count == 0 || !TargetsAlive())
            {
                Cancel();
                return this;
            }

            _building = null;
            _scope = NTweenScope.Require(_owner);
            _state = State.Playing;
            _scope.Attach(this);
            try { BeginStage(); }
            catch
            {
                Cancel();
                throw;
            }
            return this;
        }

        public void Pause()
        {
            if (_state == State.Playing) _state = State.Paused;
        }

        public void Resume()
        {
            if (IsPaused) _state = State.Playing;
        }

        public void Cancel()
        {
            if (_state == State.Building || IsActive) Release(State.Cancelled);
        }

        public void Dispose() => Cancel();

        private void Release(State result)
        {
            _state = result;
            if (_scope != null) _scope.Detach(this);
            _scope = null;
            _owner = null;
            _building = null;
            _stages.Clear();
            _complete = null;
            _destroyEffects = null;
        }

        private bool TargetsAlive()
        {
            for (int i = 0; i < _stages.Count; i++)
            {
                var tracks = _stages[i].Tracks;
                for (int j = 0; j < tracks.Count; j++)
                    if (tracks[j].RequiresTarget && tracks[j].Target == null) return false;
            }
            return true;
        }

        // A user callback can stop its own group, replace the key, pause or remove a dependency.
        private bool CanContinue()
        {
            if (_state != State.Playing) return false;
            if (_owner != null && TargetsAlive()) return true;
            Cancel();
            return false;
        }

        private void BeginStage()
        {
            var stage = _stages[_index];
            foreach (var track in stage.Tracks)
            {
                stage.Duration = Mathf.Max(stage.Duration, track.Length);
                // Prime explicit starts now, even during a delay, to avoid flashing the destination.
                track.Prime();
                if (!IsActive) return;
            }
        }

        internal void Tick()
        {
            if (!IsActive) return;
            // Check even while paused, including dependencies in future stages.
            if (_owner == null || !TargetsAlive())
            {
                Cancel();
                return;
            }
            if (IsPaused) return;
            _elapsed += _unscaled ? Time.unscaledDeltaTime : Time.deltaTime;
            // Keep spare time on a long frame. Each iteration consumes one finite stage or returns.
            while (_state == State.Playing)
            {
                var stage = _stages[_index];
                foreach (var track in stage.Tracks)
                {
                    track.Sample(_elapsed, this);
                    if (_state != State.Playing) return;
                }
                if (_elapsed < stage.Duration) return;

                var callback = stage.Callback;
                stage.Callback = null;
                if (callback != null)
                {
                    callback();
                    if (!CanContinue()) return;
                }

                _elapsed -= stage.Duration;
                if (++_index == _stages.Count)
                {
                    // Release before calling users so a new group can safely reuse this key.
                    var complete = _complete;
                    var destroyEffects = _destroyEffects;
                    Release(State.Completed);
                    try { complete?.Invoke(); }
                    finally { destroyEffects?.Invoke(); }
                    return;
                }
                BeginStage();
            }
        }
    }
}
