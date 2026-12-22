---
name: nova-ui-mvc
description: 新增或调整 Nova 窗口，划分 Model、View 和 Presenter，处理 UIBind、窗口生命周期、层级和缓存。
metadata:
  short-description: Build Nova UI windows with clear MVC responsibilities
---

# Nova UI and MVC

Use this skill when adding, changing, or reviewing a Nova UI window. First read the [current UI and MVC guide](../../Docs/19_UI框架使用说明与MVC分层.md). Use the [UI window and component guide](../../Docs/13_UI窗口与组件接入.md) for detailed Prefab, UIBind, layer, relation, list, and runtime validation steps.

## Architecture facts

- Nova currently provides `UIManager`, `UIRoot`, `UILayer`, `UIWindowBase`, Prefab loading, `[UIBind]`, an event bus, and a `Register<T>(factory)` dependency seam.
- Nova does not provide a required Model, View, Presenter, or Controller base type, automatic MVC wiring, or an MVC analyzer. Describe MVC as a project convention when using the recommended pattern.
- `UIWindowBase` is a plain C# window host, not a `MonoBehaviour`. A Prefab `MonoBehaviour` can serve as the View and be assigned to a `[UIBind]` field.
- `UILayer` enum values are serialized compatibility values. Keep them unchanged. `UIManager` assigns actual Canvas sorting orders using stable layer ranks, opening sequence, and attached-window relationships.
- Each UI layer reserves 50 main-window slots. A main slot spans five 30-point intervals, including the parent window position and space for four default attached windows. Additional attached windows expand that slot. If a layer exceeds its reserved capacity, `UIManager` continues the live ordering after the previous assigned order to avoid collisions.
- Unity 2022.3.62f3c1 wraps actual `Canvas.sortingOrder` and `SortingGroup.sortingOrder` values above 32,767, despite the C# properties being typed as `int`. Nova keeps logical window order separate from native order. Each re-sort collects all live Canvas, SortingGroup, and native custom-target values, then maps them together to the signed-short range starting at 211. This stays above UIRoot canvases at 0/70/140/210. When the logical span fits, the map preserves gaps. Wider spans are densely compressed while preserving strict order among distinct logical values. Native capacity is 32,557 unique values. If that capacity is exceeded, the manager reports `ui.sorting_order.mapping_capacity_exceeded` and retains the previous logical/native assignment.
- Treat `UIWindowBase.SortingOrder` and `GetSnapshot()` as the source of truth at runtime. `UILayerConfig.SortingOrder` reports a reserved base slot and does not predict the final order of windows beyond the reservation.

## Bottom-level window sorting contract

- Every window must inherit `UIWindowBase`. A window declares `Layer`, `IsFullScreen`, `IsCached`, and any attached relationship through `OpenArgs` or `UIWindowRelation`.
- A window must not calculate or assign its own `sortingOrder`. `UIManager` assigns the logical window order from layer rank, opening sequence, and attached-window relationships during `Recalculate()`.
- `UIWindowBase` scans the root Canvas, independent nested Canvas, `SortingGroup`, and native custom targets. `UIManager` builds one map across live windows before `UIWindowBase` applies native values. `OnSortingChanged(int)` continues to receive the logical base `SortingOrder`.
- Keep the two custom-target APIs distinct. `RegisterWindowOrderTarget(Action<int>, offset)` receives the logical value including `WindowSortingOffset` and the local offset. Use it for business logic that follows a window's logical order, and do not use it to write Unity's native sorting properties. `RegisterNativeWindowOrderTarget(Action<int>, offset)` receives the mapped signed-short-safe value for `Canvas.sortingOrder`, `SortingGroup.sortingOrder`, or another Unity-native target. `OnSortingChanged(int order)` and `UIWindowBase.SortingOrder` remain logical values. `OnSortingChanged` receives the base window order before `WindowSortingOffset` and target offsets. Register targets during `OnCreate` where practical. Later registration invalidates the map and requests a new UI sort pass.
- Use `GetSortingSnapshot()` on a window or `UIManager.GetSortingSnapshots()` for diagnostics. `MinimumAppliedOrder` and `MaximumAppliedOrder` are logical values. `MinimumNativeOrder`, `MaximumNativeOrder`, and `NativeMappingMode` describe the native mapping. `IsNativeRangeSafe` reports whether mapping and native target application succeeded.
- Run `Nova/AI/Self-Test UI Window Flow` after changing layers, relations, full-screen behavior, nested Canvas settings, or sorting offsets. The matrix test covers all four layers, recursive attached windows, cross-layer attachments, more than 50 main windows, logical orders above 32,767, preserved custom-target API semantics, native range safety, and teardown.

## Recommended responsibilities

- Keep business state and rules in an existing Model, data Part, or business service. Avoid introducing duplicate state for a screen.
- Keep View components focused on visual state and semantic input events. Do not let a View query the player store or decide business outcomes.
- Keep Presenter/Controller code in ordinary C# classes. It handles View events, calls Model or service APIs, maps results to display state, and owns its subscriptions.
- Keep a `UIWindowBase` subclass as a thin Nova lifecycle host. It binds View references, creates or receives a Presenter, updates it when shown or given new open arguments, and releases it at the right lifecycle boundary.
- For a small one-off screen, code-behind may be appropriate. Do not present that choice as strict MVC.

## Workflow

1. Inspect the existing window, startup registration, service/model API, Prefab, and related tests before editing. Confirm current method signatures in source.
2. Define the module key, Prefab resource key, layer, cache policy, full-screen behavior, relationships, and open payload.
3. Separate View input/display methods from business state and decision logic. Use the smallest useful Model and Presenter boundary for the feature.
4. Bind the View component through `[UIBind]` and register the window using `UIManager.Register<T>(factory)` when constructor dependencies are needed. Resolve dependencies at the startup composition point and pass them explicitly.
5. Regenerate UIBind code after changing fields or Prefab paths. Use `Open` as an asynchronous intent. Do not read the created window or assume it is visible on the next line.
6. Check repeated show/hide, payload refresh, close, cache reuse, and final disposal. Run the relevant Editor tests or Nova UI self-tests and inspect Unity Console results when available.
7. For layer, full-screen, or attached-window changes, also verify the runtime `SortingOrder`, root and nested Canvas orders, `SortingGroup` offsets, `GetSortingSnapshot()` values, and the `Nova/AI/Self-Test UI Window Flow` result.

## Lifecycle constraints

- `OnLoadAsync` is for cancellation-aware load work. After the Root is created and widgets are bound, `OnCreate`, `Init`, and the legacy `OnInit` each run once per created instance. Existing windows that only override `OnInit` remain compatible, and new windows can override `Init` without needing to call `base` to preserve the old hook.
- `UpdateUI` is the common refresh hook. Nova invokes it before each transition to visible state, on an explicit repeated `Show`, and after an existing window receives new `OpenArgs`. Keep it idempotent because it may run more than once for the same instance.
- `OnShow` handles display-only work after `UpdateUI`. `OnHide` handles the hidden transition. An explicit logical close invokes `OnClose` once for that close cycle. `OnDispose` is the final resource-release hook and also runs when loading fails or is canceled.
- A cached window may remain alive after `Close`. Detach or pause visibility-scoped View and Model subscriptions in `OnHide`, then restore them in `OnShow`. Dispose long-lived Presenter subscriptions and window resources in `OnDispose`.
- Reopening a cached instance can update `OpenArgs` and call `OnOpenArgsUpdated` without rerunning `OnInit`. Refresh any payload-dependent state in that callback or `OnShow`.
- The `OnShow` hook runs before `UIWindowBase.IsVisible` becomes true. Do not use that property inside the hook to test completion of the show transition.
- Nova does not provide a general-purpose per-frame `Update` hook on windows. Use a MonoBehaviour or service for continuous work. `UIManager.Close` expresses close intent, while `OnClose` and `OnDispose` are the window lifecycle callbacks.
- A non-cached `Close` can reach `OnClose` and `OnDispose` without first calling `OnHide`. Put mandatory close cleanup in `OnClose` or `OnDispose`, and reserve `OnHide` for visibility-scoped work. Cached windows run `OnHide`, then `OnClose` for each logical close cycle. Reopening the cached instance starts a new cycle. Final eviction or cache clearing runs `OnDispose` without duplicating `OnClose` from the current cycle. A missing Prefab, load exception, or cancellation without a matching `UIManager.Close` intent only runs `OnDispose`. If `UIManager.Close` cancels an in-flight load, Nova invokes `OnClose` once for that explicit close.
- Store and dispose each `IEventBus.Subscribe<T>` token. Avoid repeated lambda subscriptions that cannot be removed reliably.
- Keep asynchronous work cancellation and asset-handle ownership explicit. Window `Images` are automatically released on final disposal, which may be delayed by caching.

## Scope and validation

For reusable list, scrolling, atlas, localization, or rendering component details, follow the `nova-components` skill. For menus and Editor operations, follow `nova-editor-tools`.

Do not invent Nova APIs such as a built-in Presenter base, automatic service locator on every window, or synchronous `Open`. When a requirement needs stronger MVC enforcement, record the missing framework support and add a focused test or follow-up item rather than claiming the convention is enforced. Keep the final report clear about which checks actually ran and their result.
