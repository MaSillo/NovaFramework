using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Nova.Core.Diagnostics;
using Nova.Core.DI;
using Nova.Core.Logging;

namespace Nova.Framework.Events
{
    /// <summary>
    /// Payload for a named event, including its arguments and dispatch context.
    /// </summary>
    public sealed class EventData
    {
        private readonly object[] _arguments;

        public EventData(string eventName, object[] arguments)
        {
            EventName = eventName ?? string.Empty;
            _arguments = arguments == null || arguments.Length == 0
                ? Array.Empty<object>()
                : (object[])arguments.Clone();
        }

        public string EventName { get; }
        public string Name => EventName;
        public int Count => _arguments.Length;
        public object this[int index] => _arguments[index];
        public IReadOnlyList<object> Arguments => _arguments;
        public object Data { get; internal set; }
        public object Target { get; internal set; }
        public object EventSelf { get; internal set; }

        // Lowercase aliases share the same values as the properties above.
        public string eventName => EventName;
        public object data => Data;
        public object target => Target;
        public object eventself => EventSelf;
        public object[] args => ToArray();

        public T Get<T>(int index)
        {
            if (index < 0 || index >= _arguments.Length)
                throw new ArgumentOutOfRangeException(nameof(index));

            var value = _arguments[index];
            if (value == null) return default;
            if (value is T typed) return typed;
            return (T)Convert.ChangeType(value, typeof(T));
        }

        public bool TryGet<T>(int index, out T value)
        {
            if (index >= 0 && index < _arguments.Length)
            {
                var candidate = _arguments[index];
                if (candidate == null)
                {
                    value = default;
                    return true;
                }

                if (candidate is T typed)
                {
                    value = typed;
                    return true;
                }
            }

            value = default;
            return false;
        }

        public object[] ToArray() => (object[])_arguments.Clone();
    }

    /// <summary>
    /// Receives named events through OnEvent.
    /// </summary>
    public interface ILegacyEventListener
    {
        void OnEvent(string eventName, params object[] arguments);
    }

    /// <summary>
    /// Subscription returned by the string event dispatcher.
    /// </summary>
    public sealed class EventSubscription : IDisposable
    {
        private EventDispatcher _dispatcher;
        private EventDispatcher.Registration _registration;
        private Delegate _keepAlive;

        internal EventSubscription(EventDispatcher dispatcher, EventDispatcher.Registration registration,
                                   Delegate keepAlive = null)
        {
            _dispatcher = dispatcher;
            _registration = registration;
            _keepAlive = keepAlive;
        }

        public bool IsDisposed => _dispatcher == null || _registration == null || _registration.IsDisposed;

        public void Dispose()
        {
            var dispatcher = _dispatcher;
            var registration = _registration;
            _dispatcher = null;
            _registration = null;
            _keepAlive = null;
            dispatcher?.Remove(registration);
        }
    }

    /// <summary>
    /// Dispatches events by name and tracks registrations through weak references.
    /// </summary>
    [Service("legacyEventBus", As = typeof(ILegacyEventBus))]
    public sealed class EventDispatcher : IDisposable, ILegacyEventBus
    {
        internal sealed class Registration
        {
            internal Registration(string eventName, object key, Delegate callback, object owner,
                                  ListenerKind kind)
            {
                EventName = eventName;
                Key = key;
                // Store only static delegates directly. An instance delegate would keep its target alive.
                Callback = callback?.Target == null ? callback : null;
                Method = callback?.Method;
                Target = callback?.Target == null ? null : new WeakReference<object>(callback.Target);
                Owner = owner == null ? null : new WeakReference<object>(owner);
                Kind = kind;
            }

            internal Registration(string eventName, object key, object listener, object owner)
            {
                EventName = eventName;
                Key = key;
                Listener = listener == null ? null : new WeakReference<object>(listener);
                Owner = owner == null ? null : new WeakReference<object>(owner);
                Kind = ListenerKind.Object;
            }

            internal readonly string EventName;
            internal readonly object Key;
            internal readonly Delegate Callback;
            internal readonly MethodInfo Method;
            internal readonly WeakReference<object> Target;
            internal readonly WeakReference<object> Listener;
            internal readonly WeakReference<object> Owner;
            internal readonly ListenerKind Kind;
            internal object EventSelf;
            internal bool IsDisposed;

            internal bool IsAlive
            {
                get
                {
                    if (IsDisposed) return false;
                    if (Owner != null && !Owner.TryGetTarget(out _)) return false;
                    if (Listener != null && !Listener.TryGetTarget(out _)) return false;
                    if (Target != null && !Target.TryGetTarget(out _)) return false;
                    return true;
                }
            }

            internal bool Matches(object callback)
            {
                if (callback == null) return false;
                if (Method != null && callback is Delegate otherDelegate)
                {
                    var target = Target == null ? null : (Target.TryGetTarget(out var value) ? value : null);
                    return Method == otherDelegate.Method && ReferenceEquals(target, otherDelegate.Target);
                }

                if (Listener != null && Listener.TryGetTarget(out var listener))
                    return ReferenceEquals(listener, callback);

                if (Owner != null && Owner.TryGetTarget(out var owner))
                    return ReferenceEquals(owner, callback);

                return Key != null && ReferenceEquals(Key, callback);
            }
        }

        internal enum ListenerKind
        {
            Object,
            StringAndArguments,
            EventData,
            Arguments,
            Empty,
        }

        private readonly Dictionary<string, List<Registration>> _events =
            new Dictionary<string, List<Registration>>(StringComparer.Ordinal);
        private readonly object _gate = new object();
        private bool _disposed;

        public int SubscriberCount
        {
            get
            {
                lock (_gate)
                {
                    PruneDeadLocked();
                    return _events.Values.Sum(list => list.Count);
                }
            }
        }

        public EventSubscription Register(string eventName, Action<string, object[]> callback)
            => RegisterDelegate(eventName, callback, null, ListenerKind.StringAndArguments);

        public EventSubscription Register(string eventName, Action<EventData> callback)
            => RegisterDelegate(eventName, callback, null, ListenerKind.EventData);

        public EventSubscription Register(string eventName, Action<object[]> callback)
            => RegisterDelegate(eventName, callback, null, ListenerKind.Arguments);

        public EventSubscription Register(string eventName, Action callback)
            => RegisterDelegate(eventName, callback, null, ListenerKind.Empty);

        public EventSubscription Register(string eventName, ILegacyEventListener listener)
            => RegisterObject(eventName, listener, null);

        public EventSubscription Register(string eventName, object callbackObject)
            => RegisterObject(eventName, callbackObject, null);

        public EventSubscription Register(object owner, string eventName, Action<string, object[]> callback)
            => RegisterDelegate(eventName, callback, owner, ListenerKind.StringAndArguments);

        public EventSubscription Register(string eventName, object owner, Action<string, object[]> callback)
            => Register(owner, eventName, callback);

        public EventSubscription Register(object owner, string eventName, Action<EventData> callback)
            => RegisterDelegate(eventName, callback, owner, ListenerKind.EventData);

        public EventSubscription Register(string eventName, object owner, Action<EventData> callback)
            => Register(owner, eventName, callback);

        public EventSubscription Register(object owner, string eventName, Action<object[]> callback)
            => RegisterDelegate(eventName, callback, owner, ListenerKind.Arguments);

        public EventSubscription Register(string eventName, object owner, Action<object[]> callback)
            => Register(owner, eventName, callback);

        public EventSubscription Register(object owner, string eventName, Action callback)
            => RegisterDelegate(eventName, callback, owner, ListenerKind.Empty);

        public EventSubscription Register(string eventName, object owner, Action callback)
            => Register(owner, eventName, callback);

        public EventSubscription Register(object owner, string eventName, ILegacyEventListener listener)
            => RegisterObject(eventName, listener, owner);

        public EventSubscription Register(object owner, string eventName, object callbackObject)
            => RegisterObject(eventName, callbackObject, owner);

        private EventSubscription RegisterDelegate(string eventName, Delegate callback, object owner, ListenerKind kind)
        {
            ValidateEventName(eventName);
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            if (owner == null && kind != ListenerKind.Empty && callback.Target == null)
            {
                // Static callbacks are valid and intentionally have no owner.
            }

            lock (_gate)
            {
                ThrowIfDisposed();
                var list = GetOrCreateLocked(eventName);
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i].Matches(callback))
                        return new EventSubscription(this, list[i], callback);
                }

                var registration = new Registration(eventName, null, callback, owner, kind);
                list.Add(registration);
                return new EventSubscription(this, registration, callback);
            }
        }

        private EventSubscription RegisterObject(string eventName, object callbackObject, object owner)
        {
            ValidateEventName(eventName);
            if (callbackObject == null) throw new ArgumentNullException(nameof(callbackObject));

            if (callbackObject is Delegate callback)
            {
                var kind = callback.Method.GetParameters().Length switch
                {
                    0 => ListenerKind.Empty,
                    1 when callback.Method.GetParameters()[0].ParameterType == typeof(EventData) => ListenerKind.EventData,
                    1 => ListenerKind.Arguments,
                    _ => ListenerKind.StringAndArguments,
                };
                return RegisterDelegate(eventName, callback, owner, kind);
            }

            lock (_gate)
            {
                ThrowIfDisposed();
                var list = GetOrCreateLocked(eventName);
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i].Matches(callbackObject))
                        return new EventSubscription(this, list[i]);
                }

                var registration = new Registration(eventName, null, callbackObject, owner);
                list.Add(registration);
                return new EventSubscription(this, registration);
            }
        }

        public bool Unregister(string eventName, Action<string, object[]> callback)
            => UnregisterDelegate(eventName, callback);

        public bool Unregister(string eventName, Action<EventData> callback)
            => UnregisterDelegate(eventName, callback);

        public bool Unregister(string eventName, Action<object[]> callback)
            => UnregisterDelegate(eventName, callback);

        public bool Unregister(string eventName, Action callback)
            => UnregisterDelegate(eventName, callback);

        IDisposable ILegacyEventBus.Register(string eventName, Action<string, object[]> callback)
            => Register(eventName, callback);

        IDisposable ILegacyEventBus.Register(string eventName, object owner, Action<string, object[]> callback)
            => Register(owner, eventName, callback);

        IDisposable ILegacyEventBus.Register(string eventName, object owner)
            => RegisterObject(eventName, owner, owner);

        bool ILegacyEventBus.Unregister(string eventName, object ownerOrCallback)
            => Unregister(eventName, ownerOrCallback);

        bool ILegacyEventBus.Unregister(string eventName, Action<string, object[]> callback)
            => Unregister(eventName, callback);

        bool ILegacyEventBus.Unregister(IDisposable registration)
            => Unregister(registration);

        void ILegacyEventBus.Trigger(string eventName, params object[] args)
            => Trigger(eventName, args);

        int ILegacyEventBus.ClearEvent(string eventName)
            => Clear(eventName);

        void ILegacyEventBus.Clear()
            => Clear();

        public bool Unregister(IDisposable subscription)
        {
            if (subscription == null) return false;
            subscription.Dispose();
            return true;
        }

        public bool Unregister(string eventName, object callbackObject)
        {
            if (callbackObject == null || string.IsNullOrEmpty(eventName)) return false;
            lock (_gate)
            {
                if (!_events.TryGetValue(eventName, out var list)) return false;
                for (var i = list.Count - 1; i >= 0; i--)
                {
                    if (list[i].Matches(callbackObject))
                    {
                        list[i].IsDisposed = true;
                        list.RemoveAt(i);
                        if (list.Count == 0) _events.Remove(eventName);
                        return true;
                    }
                }
            }
            return false;
        }

        private bool UnregisterDelegate(string eventName, Delegate callback)
            => Unregister(eventName, (object)callback);

        public int Trigger(string eventName, params object[] arguments)
        {
            ValidateEventName(eventName);
            return Trigger(new EventData(eventName, arguments));
        }

        /// <summary>Dispatches an already-created payload, used by CEventDispatcher.</summary>
        public int Trigger(EventData data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var eventName = data.EventName;
            List<Registration> snapshot;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (!_events.TryGetValue(eventName, out var list) || list.Count == 0) return 0;
                PruneDeadLocked();
                if (!_events.TryGetValue(eventName, out list) || list.Count == 0) return 0;
                snapshot = new List<Registration>(list);
            }

            var invoked = 0;
            for (var i = 0; i < snapshot.Count; i++)
            {
                var registration = snapshot[i];
                if (!registration.IsAlive) continue;

                if (SafeCall.Run(() => Invoke(registration, data), "event:" + eventName, LogChannel.Event))
                    invoked++;
            }
            return invoked;
        }

        public bool IsEmpty(string eventName)
        {
            if (string.IsNullOrEmpty(eventName)) return true;
            lock (_gate)
            {
                PruneDeadLocked();
                return !_events.TryGetValue(eventName, out var list) || list.Count == 0;
            }
        }

        public IReadOnlyList<string> LookUp(object callbackObject)
        {
            if (callbackObject == null) throw new ArgumentNullException(nameof(callbackObject));
            var result = new List<string>();
            lock (_gate)
            {
                PruneDeadLocked();
                foreach (var pair in _events)
                {
                    if (pair.Value.Any(registration => registration.Matches(callbackObject)))
                        result.Add(pair.Key);
                }
            }
            return result;
        }

        public int Clear(string eventName = null)
        {
            lock (_gate)
            {
                if (string.IsNullOrEmpty(eventName))
                {
                    var count = _events.Values.Sum(list => list.Count);
                    foreach (var list in _events.Values)
                    {
                        for (var i = 0; i < list.Count; i++) list[i].IsDisposed = true;
                    }
                    _events.Clear();
                    return count;
                }

                if (!_events.TryGetValue(eventName, out var eventList)) return 0;
                for (var i = 0; i < eventList.Count; i++) eventList[i].IsDisposed = true;
                _events.Remove(eventName);
                return eventList.Count;
            }
        }

        public int ClearEvent(string eventName) => Clear(eventName);

        public int ClearOwner(object owner)
        {
            if (owner == null) return 0;
            lock (_gate)
            {
                var removed = 0;
                foreach (var pair in _events.ToArray())
                {
                    var list = pair.Value;
                    for (var i = list.Count - 1; i >= 0; i--)
                    {
                        var registration = list[i];
                        if (registration.Owner != null && registration.Owner.TryGetTarget(out var target) && ReferenceEquals(target, owner))
                        {
                            registration.IsDisposed = true;
                            list.RemoveAt(i);
                            removed++;
                        }
                    }
                    if (list.Count == 0) _events.Remove(pair.Key);
                }
                return removed;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            Clear();
            _disposed = true;
        }

        public void Destroy() => Dispose();

        internal void Remove(Registration registration)
        {
            if (registration == null) return;
            lock (_gate)
            {
                registration.IsDisposed = true;
                if (!_events.TryGetValue(registration.EventName, out var list)) return;
                list.Remove(registration);
                if (list.Count == 0) _events.Remove(registration.EventName);
            }
        }

        private void Invoke(Registration registration, EventData data)
        {
            var previousEventSelf = data.EventSelf;
            data.EventSelf = registration.EventSelf;
            try
            {
                if (registration.Listener != null)
                {
                    if (!registration.Listener.TryGetTarget(out var listener)) return;
                    if (listener is ILegacyEventListener legacy)
                    {
                        legacy.OnEvent(data.EventName, data.ToArray());
                        return;
                    }

                    InvokeObject(listener, data);
                    return;
                }

                if (registration.Method == null) return;
                var target = registration.Target == null ? null :
                    (registration.Target.TryGetTarget(out var instance) ? instance : null);
                if (registration.Target != null && target == null) return;

                object[] arguments;
                switch (registration.Kind)
                {
                    case ListenerKind.Empty:
                        arguments = Array.Empty<object>();
                        break;
                    case ListenerKind.EventData:
                        arguments = new object[] { data };
                        break;
                    case ListenerKind.Arguments:
                        arguments = new object[] { data.ToArray() };
                        break;
                    default:
                        arguments = new object[] { data.EventName, data.ToArray() };
                        break;
                }

                registration.Method.Invoke(target, arguments);
            }
            finally
            {
                data.EventSelf = previousEventSelf;
            }
        }

        private static void InvokeObject(object listener, EventData data)
        {
            if (listener is IEventNamedHandler named)
            {
                named.TryHandle(data.EventName, data.ToArray());
                return;
            }

            var type = listener.GetType();
            var eventMethod = type.GetMethod(data.EventName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var onEventMethod = type.GetMethod("OnEvent",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var method = eventMethod ?? onEventMethod;
            if (method == null) return;

            var parameters = method.GetParameters();
            if (parameters.Length == 0)
            {
                method.Invoke(listener, null);
                return;
            }

            if (parameters.Length == 1 && parameters[0].ParameterType == typeof(object[]))
            {
                method.Invoke(listener, new object[] { data.ToArray() });
                return;
            }

            if (parameters.Length == 2 && parameters[0].ParameterType == typeof(string) &&
                parameters[1].ParameterType == typeof(object[]))
            {
                method.Invoke(listener, new object[] { data.EventName, data.ToArray() });
                return;
            }

            var values = data.ToArray();
            if (parameters.Length == values.Length)
            {
                method.Invoke(listener, values);
                return;
            }

            if (parameters.Length == values.Length + 1 && parameters[0].ParameterType == typeof(string))
            {
                var withName = new object[values.Length + 1];
                withName[0] = data.EventName;
                Array.Copy(values, 0, withName, 1, values.Length);
                method.Invoke(listener, withName);
            }
        }

        private List<Registration> GetOrCreateLocked(string eventName)
        {
            if (!_events.TryGetValue(eventName, out var list))
            {
                list = new List<Registration>();
                _events.Add(eventName, list);
            }
            return list;
        }

        private void PruneDeadLocked()
        {
            foreach (var pair in _events.ToArray())
            {
                var list = pair.Value;
                for (var i = list.Count - 1; i >= 0; i--)
                {
                    if (!list[i].IsAlive) list.RemoveAt(i);
                }
                if (list.Count == 0) _events.Remove(pair.Key);
            }
        }

        private static void ValidateEventName(string eventName)
        {
            if (string.IsNullOrEmpty(eventName)) throw new ArgumentException("Event name is required.", nameof(eventName));
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(EventDispatcher));
        }
    }

    /// <summary>
    /// Groups subscriptions so MonoBehaviours and windows can dispose them together.
    /// </summary>
    public sealed class EventSubscriptionScope : IDisposable
    {
        private readonly List<IDisposable> _subscriptions = new List<IDisposable>();

        public int Count => _subscriptions.Count;

        public T Add<T>(T subscription) where T : IDisposable
        {
            if (subscription != null) _subscriptions.Add(subscription);
            return subscription;
        }

        public void Dispose()
        {
            for (var i = _subscriptions.Count - 1; i >= 0; i--)
            {
                try { _subscriptions[i]?.Dispose(); }
                catch (Exception ex)
                {
                    NovaLog.SafeError(LogChannel.Event, "event.subscription_dispose_failed",
                        ("type", ex.GetType().Name), ("error", ex.Message));
                }
            }
            _subscriptions.Clear();
        }
    }

    /// <summary>
    /// Manages the shared dispatcher for named events.
    /// </summary>
    public static class EventLibrary
    {
        private static EventDispatcher _dispatcher = new EventDispatcher();
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, int> TrackCounts =
            new Dictionary<string, int>(StringComparer.Ordinal);

        public static EventDispatcher Shared => _dispatcher;
        public static int SubscriberCount => _dispatcher.SubscriberCount;

        internal static void Use(EventDispatcher dispatcher)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        public static EventSubscription Register(string eventName, Action<string, object[]> callback)
            => _dispatcher.Register(eventName, callback);

        public static EventSubscription Register(string eventName, Action<EventData> callback)
            => _dispatcher.Register(eventName, callback);

        public static EventSubscription Register(string eventName, Action<object[]> callback)
            => _dispatcher.Register(eventName, callback);

        public static EventSubscription Register(string eventName, Action callback)
            => _dispatcher.Register(eventName, callback);

        public static EventSubscription Register(string eventName, object callbackObject)
            => _dispatcher.Register(eventName, callbackObject);

        public static EventSubscription Register(object owner, string eventName, Action<string, object[]> callback)
            => _dispatcher.Register(owner, eventName, callback);

        public static EventSubscription Register(object owner, string eventName, Action<EventData> callback)
            => _dispatcher.Register(owner, eventName, callback);

        public static EventSubscription Register(object owner, string eventName, Action<object[]> callback)
            => _dispatcher.Register(owner, eventName, callback);

        public static EventSubscription Register(object owner, string eventName, Action callback)
            => _dispatcher.Register(owner, eventName, callback);

        public static EventSubscription Register(object owner, string eventName, object callbackObject)
            => _dispatcher.Register(owner, eventName, callbackObject);

        public static bool Unregister(string eventName, Action<string, object[]> callback)
            => _dispatcher.Unregister(eventName, callback);

        public static bool Unregister(string eventName, Action<EventData> callback)
            => _dispatcher.Unregister(eventName, callback);

        public static bool Unregister(string eventName, Action<object[]> callback)
            => _dispatcher.Unregister(eventName, callback);

        public static bool Unregister(string eventName, Action callback)
            => _dispatcher.Unregister(eventName, callback);

        public static bool Unregister(string eventName, object callbackObject)
            => _dispatcher.Unregister(eventName, callbackObject);

        public static int Trigger(string eventName, params object[] arguments)
        {
            return _dispatcher.Trigger(eventName, arguments);
        }

        public static bool IsEmpty(string eventName) => _dispatcher.IsEmpty(eventName);
        public static IReadOnlyList<string> LookUp(object callbackObject) => _dispatcher.LookUp(callbackObject);
        public static int Clear(string eventName = null) => _dispatcher.Clear(eventName);
        public static int ClearOwner(object owner) => _dispatcher.ClearOwner(owner);
        public static void ClearLoginMsg()
        {
            lock (Gate) TrackCounts.Clear();
        }

        public static int GetTriggerCount(string trackName)
        {
            if (string.IsNullOrEmpty(trackName)) return 0;
            lock (Gate) return TrackCounts.TryGetValue(trackName, out var count) ? count : 0;
        }

        public static void RecodeTrigger(string trackName, IDictionary<string, object> properties)
        {
            if (string.IsNullOrEmpty(trackName) || properties == null) return;
            int times;
            lock (Gate)
            {
                TrackCounts.TryGetValue(trackName, out times);
                times++;
                TrackCounts[trackName] = times;
            }
            properties["recode_trigger_times"] = times;
            if (!properties.ContainsKey("since_start_time"))
                properties["since_start_time"] = UnityEngine.Time.realtimeSinceStartup;
            Trigger(EventDefine.GAME_EVENT_REPORT, trackName, properties);
        }

        public static void EventReport(string trackName, IDictionary<string, object> properties)
        {
            if (string.IsNullOrEmpty(trackName) || properties == null) return;
            Trigger(EventDefine.GAME_EVENT_REPORT, trackName, properties);
        }

        public static void PrintIn(string eventName, params object[] arguments)
        {
            if (string.IsNullOrEmpty(eventName)) return;
            if (eventName == EventDefine.CSUpdate ||
                eventName.IndexOf("csfixedupdate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eventName.IndexOf("net_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                eventName.IndexOf("PER_", StringComparison.OrdinalIgnoreCase) >= 0)
                return;

            var builder = new StringBuilder(eventName);
            if (arguments != null && arguments.Length > 0)
            {
                builder.Append(" [");
                for (var i = 0; i < arguments.Length; i++)
                {
                    if (i > 0) builder.Append(", ");
                    builder.Append(arguments[i] ?? "null");
                }
                builder.Append(']');
            }
            NovaLog.Warn(LogChannel.Event, "event.trigger",
                new LogField("message", builder.ToString()));
        }
    }

    /// <summary>
    /// Static entry point for registering and dispatching events through EventLibrary.
    /// </summary>
    public static class Event
    {
        public static EventDispatcher Dispatcher => EventLibrary.Shared;
        public static ILegacyEventBus Bus => EventLibrary.Shared;

        /// <summary>Connects the facade to Nova's lifecycle-managed event service.</summary>

        /// <summary>Uses the lifecycle-managed bus registered by Nova startup.</summary>
        public static void Use(ILegacyEventBus bus)
        {
            if (bus == null) throw new ArgumentNullException(nameof(bus));
            if (bus is not EventDispatcher dispatcher)
                throw new ArgumentException("The registered legacy event bus must be an EventDispatcher.", nameof(bus));
            EventLibrary.Use(dispatcher);
        }
        public static EventSubscription Register(string eventName, Action<string, object[]> callback) => EventLibrary.Register(eventName, callback);
        public static EventSubscription Register(string eventName, Action<EventData> callback) => EventLibrary.Register(eventName, callback);
        public static EventSubscription Register(string eventName, Action<object[]> callback) => EventLibrary.Register(eventName, callback);
        public static EventSubscription Register(string eventName, Action callback) => EventLibrary.Register(eventName, callback);
        public static EventSubscription Register(string eventName, object callbackObject) => EventLibrary.Register(eventName, callbackObject);
        public static EventSubscription Register(object owner, string eventName, Action<string, object[]> callback) => EventLibrary.Register(owner, eventName, callback);
        public static EventSubscription Register(string eventName, object owner, Action<string, object[]> callback) => EventLibrary.Register(owner, eventName, callback);
        public static EventSubscription Register(object owner, string eventName, Action<EventData> callback) => EventLibrary.Register(owner, eventName, callback);
        public static EventSubscription Register(string eventName, object owner, Action<EventData> callback) => EventLibrary.Register(owner, eventName, callback);
        public static EventSubscription Register(object owner, string eventName, Action<object[]> callback) => EventLibrary.Register(owner, eventName, callback);
        public static EventSubscription Register(string eventName, object owner, Action<object[]> callback) => EventLibrary.Register(owner, eventName, callback);
        public static EventSubscription Register(object owner, string eventName, Action callback) => EventLibrary.Register(owner, eventName, callback);
        public static EventSubscription Register(string eventName, object owner, Action callback) => EventLibrary.Register(owner, eventName, callback);
        public static EventSubscription Register(object owner, string eventName, object callbackObject) => EventLibrary.Register(owner, eventName, callbackObject);
        public static bool Unregister(string eventName, Action<string, object[]> callback) => EventLibrary.Unregister(eventName, callback);
        public static bool Unregister(string eventName, Action<EventData> callback) => EventLibrary.Unregister(eventName, callback);
        public static bool Unregister(string eventName, Action<object[]> callback) => EventLibrary.Unregister(eventName, callback);
        public static bool Unregister(string eventName, Action callback) => EventLibrary.Unregister(eventName, callback);
        public static bool Unregister(string eventName, object callbackObject) => EventLibrary.Unregister(eventName, callbackObject);
        public static bool Unregister(IDisposable subscription) => EventLibrary.Shared.Unregister(subscription);
        public static int Trigger(string eventName, params object[] arguments) => EventLibrary.Trigger(eventName, arguments);
        public static bool IsEmpty(string eventName) => EventLibrary.IsEmpty(eventName);
        public static IReadOnlyList<string> LookUp(object callbackObject) => EventLibrary.LookUp(callbackObject);
        public static int Clear(string eventName = null) => EventLibrary.Clear(eventName);
        public static int ClearEvent(string eventName) => EventLibrary.Clear(eventName);
        public static int ClearOwner(object owner) => EventLibrary.ClearOwner(owner);
        public static void ClearLoginMsg() => EventLibrary.ClearLoginMsg();
        public static void RecodeTrigger(string trackName, IDictionary<string, object> properties) => EventLibrary.RecodeTrigger(trackName, properties);
        public static void EventReport(string trackName, IDictionary<string, object> properties) => EventLibrary.EventReport(trackName, properties);
        public static void PrintIn(string eventName, params object[] arguments) => EventLibrary.PrintIn(eventName, arguments);
    }

    /// <summary>Compatibility alias for the shared Event API.</summary>
    public static class LegacyEvent
    {
        public static EventDispatcher Dispatcher => EventLibrary.Shared;
        public static EventSubscription Register(string eventName, Action<string, object[]> callback) => Event.Register(eventName, callback);
        public static EventSubscription Register(string eventName, Action<EventData> callback) => Event.Register(eventName, callback);
        public static EventSubscription Register(string eventName, Action<object[]> callback) => Event.Register(eventName, callback);
        public static EventSubscription Register(string eventName, Action callback) => Event.Register(eventName, callback);
        public static EventSubscription Register(string eventName, object callbackObject) => Event.Register(eventName, callbackObject);
        public static bool Unregister(string eventName, Action<string, object[]> callback) => Event.Unregister(eventName, callback);
        public static bool Unregister(string eventName, Action<EventData> callback) => Event.Unregister(eventName, callback);
        public static bool Unregister(string eventName, Action<object[]> callback) => Event.Unregister(eventName, callback);
        public static bool Unregister(string eventName, Action callback) => Event.Unregister(eventName, callback);
        public static bool Unregister(string eventName, object callbackObject) => Event.Unregister(eventName, callbackObject);
        public static int Trigger(string eventName, params object[] arguments) => Event.Trigger(eventName, arguments);
        public static bool IsEmpty(string eventName) => Event.IsEmpty(eventName);
        public static IReadOnlyList<string> LookUp(object callbackObject) => Event.LookUp(callbackObject);
        public static int Clear(string eventName = null) => Event.Clear(eventName);
        public static int ClearOwner(object owner) => Event.ClearOwner(owner);
        public static void ClearLoginMsg() => Event.ClearLoginMsg();
        public static void PrintIn(string eventName, params object[] arguments) => Event.PrintIn(eventName, arguments);
    }

    /// <summary>
    /// Component-scoped dispatcher that groups subscriptions for disposal.
    /// </summary>
    public sealed class CEventDispatcher : IDisposable
    {
        private sealed class ContextSubscription
        {
            public string EventName;
            public Delegate Callback;
            public object EventSelf;
            public Action<EventData> Wrapper;
            public EventSubscription Subscription;
        }

        private EventDispatcher _dispatcher = new EventDispatcher();
        private readonly List<ContextSubscription> _subscriptions = new List<ContextSubscription>();

        public void Construct()
        {
            Destroy();
        }

        public void Destroy()
        {
            _dispatcher?.Destroy();
            _subscriptions.Clear();
            _dispatcher = new EventDispatcher();
        }

        public void SubscribeEvent(string eventName, Action<EventData> callback, object eventSelf = null)
        {
            if (callback == null) return;
            var context = new ContextSubscription
            {
                EventName = eventName,
                Callback = callback,
                EventSelf = eventSelf,
            };
            context.Wrapper = data =>
            {
                callback(CloneForContext(data, eventSelf));
            };
            context.Subscription = _dispatcher.Register(eventName, context.Wrapper);
            _subscriptions.Add(context);
        }

        public void SubscribeEvent(string eventName, Action<object, EventData> callback, object eventSelf)
        {
            if (callback == null) return;
            var context = new ContextSubscription
            {
                EventName = eventName,
                Callback = callback,
                EventSelf = eventSelf,
            };
            context.Wrapper = data => callback(eventSelf, CloneForContext(data, eventSelf));
            context.Subscription = _dispatcher.Register(eventName, context.Wrapper);
            _subscriptions.Add(context);
        }

        public void UnsubscribeEvent(string eventName, Action<EventData> callback, object eventSelf = null)
        {
            for (var i = _subscriptions.Count - 1; i >= 0; i--)
            {
                var context = _subscriptions[i];
                if (context.EventName != eventName || !Delegate.Equals(context.Callback, callback)) continue;
                if (!ReferenceEquals(context.EventSelf, eventSelf)) continue;
                context.Subscription?.Dispose();
                _subscriptions.RemoveAt(i);
            }
        }

        public void UnsubscribeEvent(string eventName, Action<object, EventData> callback, object eventSelf)
        {
            for (var i = _subscriptions.Count - 1; i >= 0; i--)
            {
                var context = _subscriptions[i];
                if (context.EventName != eventName || !Delegate.Equals(context.Callback, callback)) continue;
                if (!ReferenceEquals(context.EventSelf, eventSelf)) continue;
                context.Subscription?.Dispose();
                _subscriptions.RemoveAt(i);
            }
        }

        public void FireEvent(string eventName, object data = null, object target = null)
        {
            var eventData = new EventData(eventName, Array.Empty<object>())
            {
                Data = data,
                Target = target,
            };
            _dispatcher.Trigger(eventData);
        }

        public int GetEventCount() => _dispatcher.SubscriberCount;

        public static int TablePairsCount<T>(IEnumerable<T> values)
            => values == null ? 0 : values.Count();

        private static EventData CloneForContext(EventData source, object eventSelf)
            => new EventData(source.EventName, source.ToArray())
            {
                Data = source.Data,
                Target = source.Target,
                EventSelf = eventSelf,
            };

        public void Dispose() => Destroy();
    }
}

