using System;
using System.Collections.Generic;
using Nova.Core.Diagnostics;
using Nova.Core.Logging;

namespace Nova.Core.Timing
{
    public interface ITimerHandle
    {
        bool IsValid { get; }
        bool IsCancelled { get; }
        void Cancel();
    }

    /// <summary>
    /// 定时服务。所有定时任务必须绑定 Owner，Owner 销毁时成组取消，杜绝“窗口关了定时器还在跑”。
    /// </summary>
    public interface ITimerService
    {
        ITimerHandle Delay(float seconds, Action callback, object owner = null, string tag = null);
        ITimerHandle Repeat(float interval, Action callback, int maxCount = -1, object owner = null, string tag = null);
        void CancelByOwner(object owner);
        void Tick(float deltaTime);
        void Clear();
        int ActiveCount { get; }
    }

    public sealed class TimerService : ITimerService
    {
        private sealed class Entry : ITimerHandle
        {
            public float Remaining;
            public float Interval;
            public int MaxCount;
            public int Executed;
            public Action Callback;
            public object Owner;
            public string Tag;
            public bool Cancelled;

            public bool IsValid => !Cancelled;
            public bool IsCancelled => Cancelled;
            public void Cancel() => Cancelled = true;
        }

        private readonly List<Entry> _entries = new();
        private readonly List<Entry> _snapshot = new();

        public int ActiveCount
        {
            get
            {
                var count = 0;
                for (var i = 0; i < _entries.Count; i++)
                    if (!_entries[i].Cancelled) count++;
                return count;
            }
        }

        public ITimerHandle Delay(float seconds, Action callback, object owner = null, string tag = null)
            => Schedule(seconds, 0f, 1, callback, owner, tag);

        public ITimerHandle Repeat(float interval, Action callback, int maxCount = -1, object owner = null, string tag = null)
            => Schedule(interval, interval, maxCount <= 0 ? int.MaxValue : maxCount, callback, owner, tag);

        private ITimerHandle Schedule(float delay, float interval, int maxCount,
                                      Action callback, object owner, string tag)
        {
            if (callback == null)
            {
                NovaLog.SafeError(LogChannel.Core, "timer.null_callback", ("tag", tag));
                return new Entry { Cancelled = true };
            }

            var entry = new Entry
            {
                Remaining = delay,
                Interval = interval,
                MaxCount = maxCount,
                Callback = callback,
                Owner = owner,
                Tag = tag,
            };

            _entries.Add(entry);
            return entry;
        }

        public void CancelByOwner(object owner)
        {
            if (owner == null) return;

            for (var i = 0; i < _entries.Count; i++)
            {
                if (ReferenceEquals(_entries[i].Owner, owner))
                    _entries[i].Cancelled = true;
            }
        }

        public void Tick(float deltaTime)
        {
            if (_entries.Count == 0) return;

            // 快照派发：回调中增删定时器不影响本轮遍历。
            _snapshot.Clear();
            _snapshot.AddRange(_entries);

            for (var i = 0; i < _snapshot.Count; i++)
            {
                var entry = _snapshot[i];
                if (entry.Cancelled) continue;

                entry.Remaining -= deltaTime;
                if (entry.Remaining > 0f) continue;

                SafeCall.Run(entry.Callback, $"timer:{entry.Tag ?? "anonymous"}", LogChannel.Core);
                entry.Executed++;

                if (entry.MaxCount != int.MaxValue && entry.Executed >= entry.MaxCount)
                    entry.Cancelled = true;
                else
                    entry.Remaining += entry.Interval;
            }

            _entries.RemoveAll(static e => e.Cancelled);
        }

        public void Clear()
        {
            for (var i = 0; i < _entries.Count; i++) _entries[i].Cancelled = true;
            _entries.Clear();
            _snapshot.Clear();
        }
    }
}