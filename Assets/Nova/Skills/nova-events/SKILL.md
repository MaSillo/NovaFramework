---
name: nova-events
description: 注册、派发和释放强类型事件、兼容字符串事件或局部 CEventDispatcher 事件。
metadata:
  short-description: Use Nova event APIs and manage subscriptions
---

# Nova Events

Use this skill when adding runtime subscriptions, calling `Event.Register` or `CEventDispatcher`, or reviewing event cleanup. Runtime event APIs are under `Assets/Nova/Runtime/Framework/Events` in `Nova.Framework`.

## Choose the event API

- Use `IEventBus` with readonly struct event payloads for new cross-module Nova code. Define the event in `GameEvents.cs`, subscribe with `Subscribe<T>`, publish with `Publish(in payload)`, and retain the returned `IDisposable`.
- Use `Event` or `EventLibrary` for string event names with variable arguments. Available methods include `Event.Register`, `Trigger`, `Unregister`, `IsEmpty`, `LookUp`, `ClearLoginMsg`, `RecodeTrigger`, `EventReport`, and `PrintIn`.
- Use `CEventDispatcher` for object-local component events. Its methods include `Construct`, `Destroy`, `SubscribeEvent`, `UnsubscribeEvent`, `FireEvent`, and `GetEventCount`.
- Use `EventSubscriptionScope` when one runtime object owns several subscriptions and they should be disposed together.

Keep string event names at compatibility boundaries. Prefer `GameEvents` and `IEventBus` for newly designed Nova features.

## String event subscriptions

Prefer a delegate with an explicit owner so the lifecycle relationship is visible. The callback receives the event name and argument array.

```csharp
private readonly EventSubscriptionScope _events = new EventSubscriptionScope();

void OnEnable()
{
    _events.Add(Event.Register(this, EventDefine.SCREEN_SIZE_CHANGED,
        (eventName, args) => RefreshLayout()));
}

void OnDisable()
{
    _events.Dispose();
}
```

For an object callback, registration looks for a method named after the event first, then `OnEvent`. Explicit delegates are easier to audit and keep resilient through renames.

`Trigger(eventName, args...)` dispatches a snapshot. Changes to subscriptions during a callback affect later triggers. A callback exception is isolated so later listeners can still run. Listener invocation order is unspecified.

`LookUp(callback)` returns event names currently registered to that callback. `IsEmpty(eventName)` checks the active listener set. `Unregister(eventName, callback)` is safe to call more than once. Retain an `EventSubscription` token when possible and dispose it directly.

## Component dispatcher

`CEventDispatcher` is instance-scoped. Call `Construct()` when starting or resetting its lifetime and `Destroy()` when its owner is torn down. `Destroy()` removes every subscription and is safe to call from a disposal path.

```csharp
private readonly CEventDispatcher _dispatcher = new CEventDispatcher();

void OnEnable()
{
    _dispatcher.Construct();
    _dispatcher.SubscribeEvent("selection_changed", OnSelectionChanged, this);
}

void OnDisable()
{
    _dispatcher.Destroy();
}

private void OnSelectionChanged(object eventSelf, EventData eventData)
{
    var selectedId = eventData.Data as string;
}
```

`FireEvent(name, data, target)` creates an `EventData` payload with `EventName`, `Data`, `Target`, and `EventSelf`. The lowercase `eventName`, `data`, `target`, and `eventself` aliases expose the same values. `SubscribeEvent` accepts a callback plus an optional `eventSelf`, or a callback that receives both the self object and payload. Reusing one callback with several `eventSelf` values creates distinct contexts. Unsubscribe with the same event, callback, and self object.

## Ownership and cleanup

- Store subscription tokens on the window, component, service, or task that owns the behavior.
- Dispose `EventSubscriptionScope` from the owner's final cleanup hook. For enable-scoped subscriptions, recreate or clear the scope on each enable/disable cycle.
- Call `ClearOwner(owner)` when explicit owner-wide cleanup is needed. Avoid a process-wide `Clear()` from an individual window or component because it removes unrelated listeners.
- Reserve `EventLibrary.Clear()` for application shutdown or isolated test setup and teardown.
- Do not rely on weak-owner collection as a replacement for normal deterministic cleanup. A delegate can retain captured objects. Use an explicit owner overload and a disposable token.
- Clear or dispose local dispatchers from `Destroy`, `Dispose`, or the matching Unity lifecycle hook. Do not leave cached windows subscribed while hidden if their callbacks should only run while visible.

## String event names and registration

Use constants from `EventDefine.cs` for existing string events. Keep new project events in your own types. See [导出事件常量清单](../../Docs/Events/EventNames.Generation.md) to export the C# constant names and values as JSON.

Nova startup registers one lifecycle-managed `EventDispatcher` as `ILegacyEventBus` and binds it to the static `Event` facade. Use `Event.Bus` to access the shared interface. `Event.Use(ILegacyEventBus)` is available for tests or an explicitly controlled host. Do not create a second process-wide bus, since registrations and teardown would then diverge.

`Event.Register` returns an `EventSubscription` token. Dispose that token to release the subscription. When using `Unregister`, pass the callback object used at registration.

## Validation

After changing event behavior, compile `Nova.Framework` and test in the host project. Cover object-method dispatch and `OnEvent` fallback, event argument order, duplicate registration policy, callback mutation during dispatch, exception isolation, owner cleanup, dispatcher context behavior, and `Destroy()` idempotence. Inspect Unity Console for compile errors and warnings. Record Player or HybridCLR validation separately from Editor test results.
