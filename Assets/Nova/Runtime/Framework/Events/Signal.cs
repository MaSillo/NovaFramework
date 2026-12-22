using System;
using System.Collections.Generic;
using Nova.Core.Logging;

namespace Nova.Framework.Events
{
    /// <summary>
    /// 无生命周期的一次性广播。
    ///
    /// 与 IEventBus 的区别：
    /// - EventBus：全局、强类型、按类型分发，适合跨模块解耦
    /// - Signal&lt;T&gt;：局部、实例级，适合"这个对象发生了一件事"的订阅
    ///
    /// 典型用法：一个下载任务有进度/完成/失败三个信号，
    /// 订阅者拿到的是这个任务实例的信号，不会收到其他任务的。
    /// 用全局 EventBus 反而要额外加 id 过滤。
    /// </summary>
    public sealed class Signal<T>
    {
        private readonly List<Action<T>> _handlers = new List<Action<T>>();
        private readonly object _gate = new object();

        /// <summary>订阅。返回 IDisposable，用 using 或显式 Dispose 反注册。</summary>
        public IDisposable Subscribe(Action<T> handler)
        {
            if (handler == null) return EmptyDisposable.Instance;

            lock (_gate) _handlers.Add(handler);

            return new Subscription(this, handler);
        }

        /// <summary>订阅一次，触发后自动反注册。</summary>
        public IDisposable SubscribeOnce(Action<T> handler)
        {
            if (handler == null) return EmptyDisposable.Instance;

            Action<T> wrapper = null;

            wrapper = value =>
            {
                Unsubscribe(wrapper);
                handler(value);
            };

            lock (_gate) _handlers.Add(wrapper);

            return new Subscription(this, wrapper);
        }

        public void Unsubscribe(Action<T> handler)
        {
            if (handler == null) return;

            lock (_gate) _handlers.Remove(handler);
        }

        /// <summary>
        /// 广播。
        ///
        /// 单个订阅者抛异常不影响其他订阅者——这是事件系统的基本要求，
        /// 否则一个 UI 脚本的 bug 会让整条业务链路中断。
        /// </summary>
        public void Fire(T value)
        {
            Action<T>[] snapshot;

            lock (_gate)
            {
                if (_handlers.Count == 0) return;

                snapshot = _handlers.ToArray();
            }

            foreach (var h in snapshot)
            {
                try
                {
                    h(value);
                }
                catch (Exception ex)
                {
                    NovaLog.Error(LogChannel.Event, "signal.handler_failed",
                        new[]
                        {
                            new LogField("signal", typeof(T).Name),
                            new LogField("error", ex.GetType().Name + ":" + ex.Message),
                        });
                }
            }
        }

        /// <summary>清空所有订阅（对象销毁时用）。</summary>
        public void Clear()
        {
            lock (_gate) _handlers.Clear();
        }

        public int HandlerCount
        {
            get { lock (_gate) return _handlers.Count; }
        }

        private sealed class Subscription : IDisposable
        {
            private readonly Signal<T> _owner;
            private Action<T> _handler;

            public Subscription(Signal<T> owner, Action<T> handler)
            {
                _owner = owner;
                _handler = handler;
            }

            public void Dispose()
            {
                if (_handler == null) return;

                _owner.Unsubscribe(_handler);
                _handler = null;
            }
        }

        private sealed class EmptyDisposable : IDisposable
        {
            public static readonly EmptyDisposable Instance = new EmptyDisposable();
            public void Dispose() { }
        }
    }
}