---
name: nova-tween
description: 在代码或 Inspector 中编排 nTween 动画，使用 LeanTween API，处理分组、序列和自动清理。
metadata:
  short-description: Build and validate Nova nTween animations
---

# Nova nTween

Use this skill for runtime tween code, the mounted `nTween` Inspector, LeanTween API equivalents, or animation lifecycle cleanup. Runtime sources are under `Assets/Nova/Runtime/Components/Tween`. The mounted player and Inspector are `nTween.cs` and `Assets/Nova/Editor/Components/NTweenEditor.cs`.

## Choose an API

Use `nTween.Group(owner, key)` when several tracks share a lifetime. Tracks in one stage run in parallel. `Then()` starts the next stage. `Wait()` and `Call()` add sequential stages. `OnComplete` fires once after natural completion.

```csharp
nTween.Group(windowRoot, "window.enter")
    .UseUnscaledTime()
    .Scale(title.transform, Vector3.one, 0.25f, NTweenEase.OutBack)
    .Fade(subtitle, 1f, 0.2f, NTweenEase.OutQuad).From(0f)
    .Then().Wait(0.1f)
    .MoveLocal(icon.transform, targetLocalPosition, 0.3f, NTweenEase.OutCubic)
    .OnComplete(HandleEntranceFinished)
    .Play();
```

Use the PascalCase factory helpers when a single LeanTween descriptor is the clearest expression.

```csharp
nTween.Move(panel, destination, 0.3f)
    .Ease(NTweenEase.OutCubic)
    .Bind(windowRoot, "panel.move")
    .OnComplete(HandleFinished);

nTween.Sequence(windowRoot)
    .Append(nTween.Move(panel, destination, 0.3f))
    .Append(0.1f)
    .Append(() => Debug.Log("ready"));
```

`nTween.Factories.cs` exposes every LeanTween 2.50 animation factory in PascalCase. Nova adds four modern follow factories and higher-level helpers such as `Fade`, `Tint`, `Fill`, `Sequence(owner)`, `IsActive`, `IsPaused`, `Pause`, `Resume`, and `Cancel`.

## Descriptor configuration

`LTDescr` has the original `set...` API and concise aliases. Common aliases include `Ease`, `Curve`, `Delay`, `From`, `Repeat`, `PingPong`, `Unscaled`, `OnStart`, `OnUpdate`, `OnRatio`, `OnVector2`, `OnVector3`, `OnColor`, `OnComplete`, `DestroyOnComplete`, `Orient`, `Orient2D`, `Axis`, `Point`, `Duration`, `Frames`, `Manual`, `Recursive`, `Punch`, `Shake`, `Spring`, `Speed`, `Pause`, `Resume`, and `Cancel`.

`Repeat(plays)` means total forward plays and uses clamp looping. `PingPong(cycles)` counts out-and-back cycles. `-1` is infinite and must be canceled. `setLoopClamp(int)` is normalized to clamp mode in Nova, which fixes a LeanTween edge case where an integer repeat could remain in `once` mode.

Factories cover Transform, RectTransform, UGUI Text/Image/RawImage/CanvasGroup, SpriteRenderer, vertex alpha, value callbacks for scalar/vector/color data, delayed calls, delayed sounds, paths, sprites, follow modes, and `LTRect` legacy GUI operations. `Rotate(RectTransform, Vector3, ...)` uses local Euler coordinates so a full UI rotation is predictable.

## Group tracks and paths

`Fade` accepts `CanvasGroup` or `Graphic`. `Tint` changes a `Graphic` color. `Fill` changes `Image.fillAmount`. Group tracks include world and local position, each position axis, scale and scale axes, world and local rotation, RectTransform anchor and size, graphic color and alpha, scalar/vector/color values, and world/local Catmull-Rom spline paths. Spline paths require at least four points. The first and last points are tangent controls. For a simple reward flight use `{ start, start, end, end }`.

Custom `AnimationCurve`, delays, restart plays, ping-pong cycles, per-track start/update/completion callbacks, path orientation, and unscaled time are supported by groups and the Inspector where the track type permits them.

## Ownership and cleanup

- A non-empty key replaces an active group or descriptor attached to the same owner and key.
- `Bind(owner, key)` transfers a descriptor to an owner. Deactivating or destroying that owner cancels it without invoking completion.
- `Cancel(owner, key)`, `CancelAll(owner)`, `CancelHierarchy(root)`, and `ActiveCount(owner)` manage scoped work.
- Completion and cancellation release callback references and runner membership. Cancellation never destroys the target. `DestroyOnComplete` is explicit and runs only after successful completion.
- If a required target component is removed, the animation is canceled. Keep the target component alive until completion.
- Use one writer for each property while an animation is active. Nova cached windows cancel root and child animations from `Hide` and `Dispose`, then recreate entrance work in `OnShow`.
- Build an `LTSeq` in its creation frame. `Bind` must receive an active owner. `Reverse` and `Scale` require an unplayed sequence with finite durations. `Cancel` checks captured descriptor generations so a callback cannot cancel a recycled slot.
- The default group clock is unscaled. Set `UseUnscaledTime(false)` for gameplay time. Descriptor factories use the native LeanTween clock unless `Unscaled`, `Manual`, or `Frames` is selected.

## Inspector player

1. Add `Nova > Animation > nTween` to a view.
2. Leave Target empty to use the player's GameObject. Assign a target for another object. Anchor and Size require `RectTransform`. FadeCanvas requires `CanvasGroup`. FadeGraphic and Tint require `Graphic`. Fill requires an Image configured as Filled.
3. Use `+ Parallel` and `+ Next Stage` to arrange cards. Invalid targets prevent playback and show a warning.
4. Configure duration, delay, easing, explicit From, restart plays, and ping-pong cycles. Play On Enable is off by default. Use Unscaled Time is on by default.
5. Use Inspector Play, Pause, Resume, and Stop in Play Mode. Track changes use `SerializedObject`, Undo, and prefab overrides.
6. On Completed is raised only for successful completion. Stop, disable, invalid targets, owner deactivation, and destruction cancel without raising it.

## LeanTween and nTween API equivalents

| LeanTween call | Nova call |
|---|---|
| `LeanTween.scaleX(go, 1, seconds).setEase(...)` | `nTween.ScaleX(go.transform, 1f, seconds, NTweenEase.OutCubic).From(0f).Play()` in a group, or `nTween.ScaleX(go, 1f, seconds).Ease(NTweenEase.OutCubic)` |
| `LeanTween.rotateZ(go, -1800, seconds).setOnComplete(done)` | `nTween.RotateZ(go, -1800f, seconds).OnComplete(done)` |
| `LeanTween.moveSpline(go, points, seconds)` | `nTween.MoveSpline(go, points, seconds)` or the grouped `MoveSpline` track |
| `LeanTween.delayedCall(seconds, done)` | `nTween.DelayedCall(seconds, done)` |
| `setIgnoreTimeScale(true)` | `.Unscaled()` or the group's default unscaled clock |
| `setLoopPingPong(count)` | `.PingPong(count)` |
| `setOnUpdate(callback)` | `.OnUpdate(callback)` or a typed `Value` callback |

Keep animation ownership with the view, window, or temporary effect root.

## Validation and limitations

Recompile, then test the relevant track and Inspector serialization in EditMode and playback in Play Mode. Check that cancellation, owner destruction, multiple groups and replay do not leak subscriptions.

The full LeanTween 2.50 source is included under `Nova.Components.Lean` with the MIT and Robert Penner BSD notices in `Assets/Nova/ThirdPartyNotices/LeanTween-LICENSE.txt`. The remaining acceptance work is platform-specific Player/HybridCLR compilation and targeted device checks for legacy `LTRect` GUI, audio, and unusual follow modes. Do not describe those platform checks as complete until they run.
