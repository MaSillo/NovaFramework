using System;
using System.Collections.Generic;

namespace Nova.Framework.Events
{
    /// <summary>
    /// String-event bus implemented by EventDispatcher and exposed through Event.
    /// </summary>
    public interface ILegacyEventBus : IDisposable
    {
        IDisposable Register(string eventName, Action<string, object[]> callback);
        IDisposable Register(string eventName, object owner, Action<string, object[]> callback);
        IDisposable Register(string eventName, object owner);
        bool Unregister(string eventName, object ownerOrCallback);
        bool Unregister(string eventName, Action<string, object[]> callback);
        bool Unregister(IDisposable registration);
        void Trigger(string eventName, params object[] args);
        bool IsEmpty(string eventName);
        IReadOnlyList<string> LookUp(object owner);
        int ClearOwner(object owner);
        int ClearEvent(string eventName);
        void Clear();
        int SubscriberCount { get; }
    }

    /// <summary>Receives the event name and its arguments.</summary>
    public interface ILegacyEventHandler
    {
        void OnEvent(string eventName, params object[] args);
    }

    /// <summary>Object callback that can opt into string event routing.</summary>
    public interface IEventNamedHandler
    {
        bool TryHandle(string eventName, object[] args);
    }
}
