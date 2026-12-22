using System;
using System.Collections.Generic;

namespace Nova.Core.Timing
{
    /// <summary>
    /// Schedules at most one pending delay for each key. The first callback scheduled
    /// for a key wins until it runs or is cancelled.
    /// </summary>
    public sealed class KeyedDelay
    {
        private sealed class PendingCall
        {
            public ITimerHandle Handle;
            public Action Callback;
        }

        private readonly ITimerService _timers;
        private readonly object _owner;
        private readonly Dictionary<string, PendingCall> _pending = new(StringComparer.Ordinal);
        private readonly List<string> _staleKeys = new();

        public KeyedDelay(ITimerService timers, object owner = null)
        {
            _timers = timers ?? throw new ArgumentNullException(nameof(timers));
            _owner = owner ?? this;
        }

        public int PendingCount
        {
            get
            {
                PruneCancelled();
                return _pending.Count;
            }
        }

        /// <summary>
        /// Schedules a callback when the key has no active delay. Returns false when
        /// an active delay already owns the key.
        /// </summary>
        public bool Schedule(string key, float seconds, Action callback)
        {
            ValidateKeyAndCallback(key, callback);
            PruneCancelled();

            if (_pending.ContainsKey(key))
                return false;

            var pending = new PendingCall { Callback = callback };
            _pending.Add(key, pending);
            pending.Handle = _timers.Delay(seconds, () => Invoke(key, pending), _owner, $"keyed-delay:{key}");

            if (IsCancelled(pending))
            {
                RemoveIfCurrent(key, pending);
                pending.Callback = null;
                return false;
            }

            return true;
        }

        /// <summary>Cancels a pending callback for the key, if present.</summary>
        public bool Cancel(string key)
        {
            if (string.IsNullOrEmpty(key))
                return false;

            PruneCancelled();
            if (!_pending.TryGetValue(key, out var pending))
                return false;

            RemoveIfCurrent(key, pending);
            pending.Callback = null;
            pending.Handle?.Cancel();
            return true;
        }

        /// <summary>Cancels pending callbacks and releases all keys held by this instance.</summary>
        public void CancelAll()
        {
            foreach (var pending in _pending.Values)
            {
                pending.Callback = null;
                pending.Handle?.Cancel();
            }

            _pending.Clear();
            _staleKeys.Clear();
        }

        private void Invoke(string key, PendingCall pending)
        {
            if (!RemoveIfCurrent(key, pending))
            {
                pending.Callback = null;
                return;
            }

            var callback = pending.Callback;
            pending.Callback = null;
            callback?.Invoke();
        }

        private bool RemoveIfCurrent(string key, PendingCall pending)
        {
            if (_pending.TryGetValue(key, out var current) && ReferenceEquals(current, pending))
            {
                _pending.Remove(key);
                return true;
            }

            return false;
        }

        private void PruneCancelled()
        {
            _staleKeys.Clear();
            foreach (var pair in _pending)
            {
                if (IsCancelled(pair.Value))
                {
                    pair.Value.Callback = null;
                    _staleKeys.Add(pair.Key);
                }
            }

            for (var i = 0; i < _staleKeys.Count; i++)
                _pending.Remove(_staleKeys[i]);
            _staleKeys.Clear();
        }

        private static bool IsCancelled(PendingCall pending)
            => pending.Handle == null || pending.Handle.IsCancelled || !pending.Handle.IsValid;

        private static void ValidateKeyAndCallback(string key, Action callback)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("A non-empty key is required.", nameof(key));
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));
        }
    }
}
