using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Nova.Core.Diagnostics;
using Nova.Core.DI;
using Nova.Core.Logging;

namespace Nova.Framework.Events
{
    /// <summary>
    /// 进程内事件总线。
    /// </summary>
    /// <remarks>
    /// - 强订阅返回 IDisposable，调用 Dispose 取消订阅。
    /// - 弱订阅（SubscribeWeak）在 owner 被回收后失效。
    /// - 派发使用快照，handler 内增删订阅不影响本轮。
    /// - 单个 handler 异常被隔离，不阻断后续订阅者。
    /// </remarks>
    public interface IEventBus
    {
        IDisposable Subscribe<T>(Action<T> handler, int priority = 0) where T : struct;
        IDisposable SubscribeWeak<T>(object owner, Action<T> handler, int priority = 0) where T : struct;
        void Publish<T>(in T payload) where T : struct;
        void Clear();
        int SubscriberCount { get; }
    }

    [Service("eventBus", As = typeof(IEventBus))]
    public sealed class EventBus : IEventBus
    {
        private interface IChannel
        {
            int Count { get; }
            void Publish(object payload);
            void Prune();
            void Clear();
        }

        private sealed class Channel<T> : IChannel where T : struct
        {
            private readonly List<Subscription> _subscriptions = new();
            private readonly List<Subscription> _snapshot = new();
            private bool _sorted;

            public int Count
            {
                get
                {
                    Prune();
                    return _subscriptions.Count;
                }
            }

            public void Add(Subscription subscription)
            {
                _subscriptions.Add(subscription);
                _sorted = false;
            }

            public void Remove(Subscription subscription)
            {
                _subscriptions.Remove(subscription);
            }

            public void Publish(object payload)
            {
                Prune();
                if (_subscriptions.Count == 0) return;

                if (!_sorted)
                {
                    _subscriptions.Sort(static (a, b) => b.Priority.CompareTo(a.Priority));
                    _sorted = true;
                }

                var value = (T)payload;

                _snapshot.Clear();
                _snapshot.AddRange(_subscriptions);

                for (var i = 0; i < _snapshot.Count; i++)
                {
                    var sub = _snapshot[i];
                    if (sub.IsDisposed) continue;
                    if (!sub.IsAlive) continue;

                    SafeCall.Run(() => sub.Invoke(value), $"event:{typeof(T).Name}", LogChannel.Event);
                }
            }

            public void Prune()
            {
                for (var i = _subscriptions.Count - 1; i >= 0; i--)
                {
                    if (_subscriptions[i].IsDisposed) _subscriptions.RemoveAt(i);
                }
            }

            public void Clear()
            {
                for (var i = 0; i < _subscriptions.Count; i++)
                    _subscriptions[i].Dispose();

                _subscriptions.Clear();
                _snapshot.Clear();
            }
        }

        private sealed class Subscription : IDisposable
        {
            public Subscription(Delegate handler, object owner, int priority)
            {
                _handler = handler;
                _owner = owner == null ? null : new WeakReference<object>(owner);
                Priority = priority;
            }

            private readonly Delegate _handler;
            private readonly WeakReference<object> _owner;
            public int Priority { get; }
            public bool IsDisposed { get; private set; }

            public bool IsAlive => _owner == null || _owner.TryGetTarget(out _);

            public void Invoke<T>(T payload) => ((Action<T>)_handler)(payload);

            public void Dispose() => IsDisposed = true;
        }

        private readonly Dictionary<Type, IChannel> _channels = new();
        private readonly object _sync = new();

        public int SubscriberCount
        {
            get
            {
                var total = 0;
                foreach (var channel in _channels.Values) total += channel.Count;
                return total;
            }
        }

        public IDisposable Subscribe<T>(Action<T> handler, int priority = 0) where T : struct
            => Add(handler, null, priority);

        public IDisposable SubscribeWeak<T>(object owner, Action<T> handler, int priority = 0) where T : struct
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            return Add(handler, owner, priority);
        }

        private IDisposable Add<T>(Action<T> handler, object owner, int priority) where T : struct
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            lock (_sync)
            {
                if (!_channels.TryGetValue(typeof(T), out var channel))
                {
                    channel = new Channel<T>();
                    _channels.Add(typeof(T), channel);
                }

                var subscription = new Subscription(handler, owner, priority);
                ((Channel<T>)channel).Add(subscription);
                return subscription;
            }
        }

        public void Publish<T>(in T payload) where T : struct
        {
            if (!_channels.TryGetValue(typeof(T), out var channel)) return;

            using var span = Trace.Begin("event.publish", typeof(T).Name);
            channel.Publish(payload);
        }

        public void Clear()
        {
            lock (_sync)
            {
                foreach (var channel in _channels.Values)
                    channel.Clear();

                _channels.Clear();
            }
        }
    }

    /// <summary>
    /// 事件契约提醒：所有事件必须为 readonly struct 并集中定义在 GameEvents.cs。
    /// 此接口仅用于给分析器提供锚点（NV8001）。
    /// </summary>
    public interface IGameEvent { }
}
