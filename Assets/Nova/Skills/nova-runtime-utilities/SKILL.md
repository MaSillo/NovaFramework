---
name: nova-runtime-utilities
description: 使用 Nova.Core 和 Nova.Framework 的文本、数值、时间、路径及 UI 辅助方法。
---

# Nova Runtime Utilities

See [SKILL_INDEX.md](../SKILL_INDEX.md) for Nova skill routing. These helpers are split by responsibility. Keep project services and business rules in the application layer.

## Text

Use `Nova.Core.TextUtil` for exact-separator splitting and numbered text placeholders.

```csharp
var fields = TextUtil.Split("hero#icon#name", "#");
var label = TextUtil.FormatIndexed("Count {0}", count);
```

`Split` retains empty fields and uses ordinal exact-separator matching. It rejects a null input and an empty separator. `FormatIndexed` replaces `{0}`, `{1}`, and other numeric placeholders, leaves missing or malformed placeholders unchanged, and formats numbers invariantly. Use a dedicated parser for CSV. Only numeric placeholders are supported.

## Numeric conversion

Use `Nova.Core.NumericUtil.TruncateToInt32` when an Int32 conversion must truncate toward zero. A missing nullable input maps to zero. Non-finite values and values outside the Int32 range throw `ArgumentOutOfRangeException`.

## Time and timing

Use `Nova.Core.Timing.TimeUtil` for pure timestamp calculations. Day helpers accept Unix seconds and an explicit fixed UTC offset. `TryParseConfigTimestamp` accepts `Y-M-D-H:M` or `Y-M-D-H:M:S`, rejects invalid dates, and never infers a server timezone. `FormatCountdown` clamps non-positive values to `00:00:00` and allows hours above 23.

Use `TimingSnapshot` when one operation needs ordered stage durations. Supply the `IClock` used by the owning runtime service, call `Mark` at stage boundaries, and call `Drain` to include the active final stage and reset the collector. The default measures `IClock.Time`. Set `useUnscaledTime` to measure `IClock.UnscaledTime`. Each collector owns its own state.

`ManualClock` is intended for deterministic tests and offline simulation. Its `DeltaTime` must be a finite positive value, `TimeScale` must be finite and non-negative, and `Advance` accepts finite non-negative unscaled seconds. Advancing while paused or at zero time scale leaves simulated time unchanged.

## Keyed delays

Use `KeyedDelay` with an injected `ITimerService` to suppress duplicate pending callbacks by key.

```csharp
var delays = new KeyedDelay(timerService, owner);
delays.Schedule("refresh", 0.5f, RefreshView);
// On owner teardown
delays.CancelAll();
```

The first pending callback for a key wins. Entries are released before their callback runs, so the callback may schedule the same key again. The injected owner is forwarded to `ITimerService` for owner cancellation.

## UGUI hierarchy helpers

Use `Nova.Framework.UI.UIUtil` for component lookup, relative child paths, RectTransform pivot changes, and hierarchy layer updates. Runtime `Type` overloads support callers that provide a component type dynamically. Missing abstract component types return `null` instead of attempting an invalid `AddComponent`. `SetPivot` preserves world-space corners. `SetLayerRecursively` includes inactive descendants and accepts Unity layer indices from 0 through 31.

Runtime code must reference `Nova.Core` for the core helpers and `Nova.Framework` for `UIUtil`.
