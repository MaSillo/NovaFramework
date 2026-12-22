---
name: nova-components
description: 选择、挂载和扩展 Nova 组件，设置滚动列表、按钮、Sprite 图集、渲染排序、资源句柄和检查器。
---

# Nova Components

For nTween grouped animations and the Inspector player, use the focused [nova-tween Skill](../nova-tween/SKILL.md).

Use this skill when working with reusable runtime components under `Assets/Nova/Runtime/Components`.

For Nova's general menu-driven Editor workflows, use [nova-editor-tools](../nova-editor-tools/SKILL.md). The project-wide routing table is in [SKILL_INDEX.md](../SKILL_INDEX.md).

## Available components

### VirtualList

- Add it to the same GameObject as a `ScrollRect`. The component requires that `ScrollRect` and has a custom Inspector with an **Auto Assign ScrollRect References** button.
- Assign `ScrollRect.content`, its viewport, and an item template with a `RectTransform`. The template may be a prefab or a scene object. If it is a child of Content, Nova hides that source object at runtime before creating list items.
- Choose vertical or horizontal orientation, a fixed item height or width, spacing, and a buffer count. Variable-size items are not supported.
- In the owning UI controller, set `OnBindItem` before calling `SetCount(count)`. Bind by zero-based index. Use `OnUnbindItem` to remove transient listeners or clear per-row runtime state before a row is reused.
- Call `Refresh()` after changing data for currently visible rows. Call `ScrollToIndex(index)` to move to a zero-based item. It returns `false` when the index is outside the current data range.
- Use `TryGetVisibleRange(out first, out last)` for the indices intersecting the viewport. `VisibleRangeChanged` fires when that range changes, and empty lists report `-1, -1`.
- `ScrollStarted` fires on the first ScrollRect position change. `ScrollEnded` fires after movement has been quiet for `Scroll End Delay` seconds. Both events provide the ScrollRect normalized position.
- Use `SetSelectedIndex(index)` to select a data item or `SetSelectedIndex(-1)` to clear selection. `SelectionChanged` receives old and new indices. Root `Button` and `Toggle` controls raise `ItemClicked` when used. For Toggle rows, selected state is synchronized without firing a second change event. Custom controls need a separate adapter before they can raise this event.
- `ActiveCount` reports current live rows. `InstantiatedCount` includes live and pooled rows and should stay near the viewport row count plus buffers as the list scrolls.
- A viewport resize updates the active row range automatically. Destroying the component removes generated rows and restores the original active state of a scene template under Content.
- `VirtualList.Create(parent, template, itemHeight, spacing)` remains available for code-first callers and builds a vertical ScrollRect hierarchy. It returns the same component used by Inspector-mounted lists.
- Use `UILoopScrollList` for continuously wrapping content. `VirtualList` scrolls through a finite data set.

### UILoopScrollList

- Add it to a GameObject with a `ScrollRect`, assign the viewport, content, and a row template with a `RectTransform`, then choose the scroll direction. The custom Inspector can auto-assign the ScrollRect references.
- Call `SetData(items)` with a list or array. The component copies the data, creates only enough rows for the viewport and buffer, and wraps indices over the data length.
- Set `OnItemRender(GameObject row, int zeroBasedIndex, object data)` before calling `SetData`. Use `OnItemDispose(GameObject row)` to clear transient row state before it is rebound.
- Call `SetStartIndex(index)` to choose the first displayed data index. The index wraps when it falls outside the data range.
- Use `SetSpeed(unitsPerSecond, acceleration)` for continuous unscaled movement. Positive speed advances toward later data indices. Dragging pauses automatic movement, then movement resumes after release.
- Set `AutoMove` to `false` to allow manual scrolling without automatic motion. Viewport resizing rebuilds the row count while preserving the current data position.
- Destroying the component removes generated rows and restores the original active state of a scene template under Content.
- `UILoopScrollList` sets its ScrollRect to `Unrestricted` and configures the Content anchors for the selected direction. Do not add a `LayoutGroup` or `ContentSizeFitter` to its Content because the component positions and sizes rows directly.
- Use standard Unity `IBeginDragHandler` and `IEndDragHandler` callbacks for drag events.

### ScrollToBottomControl

- Add it from the Unity Add Component menu path `Nova/UI/Scroll To Bottom Control` to the UI object that should disappear when its ScrollRect reaches the bottom.
- Assign the ScrollRect and CanvasGroup, or place the CanvasGroup on the same GameObject and let the component resolve it. Reset and OnEnable look for the nearest parent ScrollRect.
- Add `ScrollToBottomControl.ScrollToBottom` to a Button `OnClick` event. The call moves vertically to the bottom and preserves the current horizontal normalized position.
- The control is hidden below `BottomThreshold` (default `0.001f`) and shown at or above it. Visibility updates CanvasGroup alpha, interaction, and raycast blocking together.
- The ScrollRect listener is attached while the component is enabled, removed on disable, and the current position is refreshed on re-enable. Missing references are safe and leave visibility unchanged.

### UIPageScroller

- Add `Nova.Components.UIPageScroller` to the same GameObject as a horizontal `ScrollRect`. Set `viewport` and `content`, with Content directly under the viewport. Use fixed-width pages. This component is for a small set of pages and does not virtualize them.
- For generated pages, assign a page template and call `Initialize(scrollRect, template, spacing, overlayPages)`, then set `OnBindPage` before `SetData(items)`. Binding indices start at zero. `OnUnbindPage` should remove per-page listeners and runtime state.
- For pages already authored as direct Content children, call `InitializeReadyMade(scrollRect, spacing, overlayPages)`. Existing page GameObjects are retained, and `Clear()` restores their original RectTransform layout and active state.
- Use `SetCurrentPage(index)`, `NextPage()`, or `PreviousPage()` to navigate. Navigation snaps over `SnapDuration` seconds. Set `WrapAround` for cyclic navigation. `PageChanged` reports the zero-based page when the nearest page changes. `GoNext`, `GoPrevious`, and `GoTo` are available for Button Inspector events.
- Negative spacing overlaps cards. Keep `page width + spacing` positive. Overlay mode centers the active page, scales neighbors, and changes sibling order for foreground depth. Disable a competing horizontal `LayoutGroup` while this component owns Content positions.
- Call `Clear()` before replacing the ScrollRect's Content or when manually tearing down callbacks. The component calls `OnUnbindPage` for active page data during refresh and teardown.

### RangeValueButton

- Add it to the same GameObject as a Unity `Button`. An EventSystem and raycastable Graphic must reach that object. The component handles pointer down/up itself, so do not add another `onClick` step for the same action.
- Call `Configure(min, max, initial, step)` to set inclusive bounds and a signed step. `SetValue(value, notify: false)` silently synchronizes another counter, while `ValueChanged` reports actual changes. `SetRange` clamps the current value to new bounds.
- A short press applies one step. Holding uses unscaled time, waits 0.1 seconds by default, and then accelerates from 8 steps per second at 50 additional steps per second squared. `SetSpeed(0)` disables repeats while preserving one short-press step. `SetSpeed(-1)` reverses taps and repeats.
- Dragging out, handing a gesture to a parent ScrollRect, focus loss, disabling the Button/component, or canceling the event releases the pending press without applying a delayed tap. Keyboard submit applies one step. `Released` fires once after a successful release or keyboard submit.

### AnimatedNumberText

- Add it beside a legacy UGUI `Text`. Call `SetNumber(target)` to animate or `SetNumber(target, immediate: true)` to update immediately. The default duration is one second and the default clock is unscaled time, so counters still finish while gameplay is paused.
- A new target starts from the currently displayed integer, which supports retargeting while an animation is in progress. `Advance(seconds)` is available for deterministic tests and manually controlled updates. `DisplayChanged` reports changed integer values.
- Enable `Animate Scale` to pulse the component transform and restore its original scale at completion or disable. Use this only when owning the transform scale does not conflict with another animation.
- To drive `TextMeshProUGUI` without adding TMP to `Nova.Components`, connect the component's `On Text Changed` string event to the TMP text setter in the Inspector. `OnTextChanged` is also exposed for code listeners.
- `Compact At Rest` uses compact integer units. Values at least 100,000 use integer `K`, values at least 100,000,000 use integer `M`, and negative values remain unabridged. Intermediate animation frames show the full integer.

### UIDragRotate

- Add `Nova.Components.UIDragRotate` to an object whose Graphic receives pointer drags, such as a transparent `UIRaycastZone`, and assign the preview model Transform as `Target`. The Unity EventSystem must have a raycaster that reaches that Graphic.
- Horizontal motion rotates around the up axis at `Degrees Per Pixel`. Enable `Rotate Vertically` for the second axis. Use `Invert Horizontal`, `Invert Vertical`, and `Use Local Axes` to match the preview controls.
- Only the left pointer that began the drag can rotate the target. Other pointers are ignored. Cancel, disable, or application focus loss ends the active gesture. The target rotation is left at its current orientation when the drag ends.

### ScrollRectAnimator

- `Nova.Framework.UI.ScrollRectAnimator.For(scrollRect)` creates a per-list fade-and-scale animator for the active direct children of a ScrollRect Content. Chain `Configure(delay, duration, startAlpha, endAlpha, startScale, endScale)` before calling `Play()`.
- Configure before each `Play()` to adjust settings. Every Play recollects active children and adds a `CanvasGroup` where needed. Inactive children are left untouched. Each animator instance can run independently of other lists.
- `Stop()` immediately puts the collected rows in the configured end state and cancels the in-progress run. Reusing a pooled list with different rows requires another `Play()` so children are recollected.
- For an Inspector-mounted version, add `Nova.Framework.UI.ScrollRectEntrance` beside the ScrollRect. It exposes the animation values as serialized fields and provides `Play()` and `Stop()` methods for controller calls or Button events. `Play On Enable` starts immediately. `Play On First Scroll` waits for the first ScrollRect value event and can be used with `Play On Enable` turned off.
- The wrapper collects the currently active direct Content children when `Play()` runs. If a list builds its rows after the wrapper is enabled, turn off `Play On Enable` and call `Play()` after binding the rows. Disabling the wrapper stops its run and applies the end state.

### TouchTrigger

- Add it to a raycastable UI Graphic to observe click, long press, and multi-click gestures without replacing the existing Button. `TouchTrigger.Ensure(gameObject)` returns an existing trigger or adds one when the object already has a Graphic.
- Configure `Enable Long Press`, `Long Press Seconds`, `Repeat While Held`, `Repeat Interval`, `Enable Multi Click`, `Multi Click Count`, `Multi Click Window`, and `Click Throttle` in the Inspector. Subscribe to `OnClick`, `OnLongPress`, and `OnMultiClick`, and remove subscriptions when the owner is disposed.
- The component uses unscaled time. Pointer exit, pointer release, or disabling the component clears the active long press so pooled or hidden UI does not carry a press into its next use.

### Hooking a list up from a UI MonoBehaviour

Assign row callbacks before supplying data. For a finite list, `SetCount` controls the data range and `Refresh` rebinds active rows after the backing data changes. For a repeating list, `SetData` copies the sequence and invokes `OnItemRender` for the currently needed rows. Both callbacks use zero-based indices.

```csharp
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Nova.Framework.UI;

public sealed class InventoryListController : MonoBehaviour
{
    [System.Serializable]
    private sealed class RowData
    {
        public string Title;
    }

    [SerializeField] private VirtualList _finiteList;
    [SerializeField] private UILoopScrollList _marquee;
    [SerializeField] private List<RowData> _items = new List<RowData>();

    private void Awake()
    {
        if (_finiteList != null)
        {
            _finiteList.OnBindItem = BindFiniteRow;
            _finiteList.OnUnbindItem = ClearRow;
            _finiteList.ItemClicked += HandleItemClicked;
        }

        if (_marquee != null)
        {
            _marquee.OnItemRender = RenderMarqueeRow;
            _marquee.OnItemDispose = ClearRow;
        }
    }

    private void Start()
    {
        if (_finiteList != null)
            _finiteList.SetCount(_items.Count);

        if (_marquee != null)
        {
            _marquee.SetData(_items);
            _marquee.SetSpeed(24f);
        }
    }

    private void BindFiniteRow(GameObject row, int index)
    {
        if (index >= 0 && index < _items.Count)
            SetRowText(row, _items[index].Title);
    }

    private void RenderMarqueeRow(GameObject row, int index, object data)
    {
        var item = data as RowData;
        if (item != null)
            SetRowText(row, item.Title);
    }

    private static void SetRowText(GameObject row, string value)
    {
        var label = row.GetComponentInChildren<Text>(true);
        if (label != null)
            label.text = value;
    }

    private static void ClearRow(GameObject row)
    {
        SetRowText(row, string.Empty);
    }

    private void HandleItemClicked(int index)
    {
        Debug.Log($"Clicked row {index}");
    }

    private void OnDestroy()
    {
        if (_finiteList != null)
        {
            _finiteList.OnBindItem = null;
            _finiteList.OnUnbindItem = null;
            _finiteList.ItemClicked -= HandleItemClicked;
        }

        if (_marquee != null)
        {
            _marquee.OnItemRender = null;
            _marquee.OnItemDispose = null;
        }
    }
}
```

The example assumes both list references are assigned in the Inspector and the row template contains a child `Text`. Configure each mounted list's `ScrollRect`, viewport, Content, template, orientation, and fixed row size in the Inspector. The component initializes its serialized references automatically. If constructing the list hierarchy from code, call `Initialize(...)` with a `ScrollRect` and template before setting its count or data.

- For a finite list, call `Refresh()` after changing the backing data to rebind active rows. `SetCount()` updates the range and removes a selection that is now out of range.
- Subscribe to `VisibleRangeChanged`, `SelectionChanged`, `ScrollStarted`, and `ScrollEnded` only for the lifetime of the owning controller, then unsubscribe during teardown.
- Root `Button` and `Toggle` components are observed by `VirtualList`. For nested controls or custom buttons, forward the event from the row controller or add a dedicated adapter.
- When a recycled row has transient state, clear it in `OnUnbindItem` or `OnItemDispose`. Do not use `RemoveAllListeners()` on prefab controls unless the controller owns every listener on that control.
- `UILoopScrollList.AutoMove = false` leaves movement under the user's drag input. Set it to `true` and call `SetSpeed(...)` for automatic motion.

### UIScrollItem

- Add it to a UI list-item GameObject with a `RectTransform`. Its Nova Inspector stores paired names and object references in one-based index order.
- Add or delete a binding with the Inspector buttons. Assign a GameObject or one of its Components. The component selector can switch between the GameObject and its attached components.
- The Inspector edits serialized properties, so edits participate in Unity Undo and Prefab overrides. Multi-object row editing is enabled when the selected components have the same binding count. If their layouts differ, edit them individually. A name/reference count mismatch can be repaired from the Inspector.
- At runtime, call `Bind(names, references, data)` when a recycled list item receives new content. Use `Get(name)` or the one-based `Get(index)` to resolve a reference, `Deliver(eventName)` to raise `Delivered`, and `Clear()` before reusing the item when needed.
- `Data` is an in-memory object reference and is not serialized. `FloatData` is a lightweight numeric extension value.

### UIGradient

- Add it to a UGUI `Graphic` such as `Image`, `Text`, or `TextMeshProUGUI`. It modifies the generated UI vertex colors and does not change the RectTransform or the material asset.
- Use `SetColors(Direction, first, second, third, fourth)` and `SetSpace(SpaceMode, rotation, offset, ignoreAspectRatio, colorSpace)` from code. The first two colors cover horizontal, vertical, and angle gradients. Diagonal mode uses all four colors.
- The custom Inspector is in `Nova.Editor` and supports Undo, Prefab overrides, and multi-object editing. Horizontal and vertical modes show a single offset. Diagonal mode exposes horizontal and vertical offsets separately. Rotation is shown for angle and diagonal modes.
- `SpaceMode.Rect` uses the Graphic rect, `Fit` uses the generated vertex bounds, and `Split` maps each group of four vertices independently for text glyphs. `Split` assumes the target Graphic emits four vertices per glyph.
- `ColorSpace` controls the interpolation correction. `Ignore Aspect Ratio` keeps the gradient direction independent of the target's width and height when angle or diagonal gradients are used.
- The component requires a live target Graphic. Keep the target enabled while changing properties so Unity can rebuild its vertices. The Inspector only changes serialized settings and does not assign a Graphic automatically.

### UIFlip and UIRaycastZone

- `UIFlip` is a `BaseMeshEffect` for a co-located UGUI Graphic. Set `Horizontal` or `Vertical` to mirror the generated vertices without changing the RectTransform, UVs, or sorting.
- `UIRaycastZone` is a transparent `MaskableGraphic` for an expanded UI hit area. It accepts raycasts while producing no visible vertices. Because it is still a Graphic, its rectangle can block raycasts to elements behind it.

### UILocalizedText

- Add it to a GameObject with either a legacy UGUI `Text` or a TextMeshPro UGUI text component (`TextMeshProUGUI`). If both are present, the component uses `Text` first. It does not require or add a text Graphic automatically.
- Set the serialized key in the Inspector or assign `Key` from code. Before a language service is injected, the component displays the key. An empty key clears the label.
- Call `Initialize(ITextLookup language, IEventBus events)` from the owning UI controller after resolving Nova's language lookup and event bus. It refreshes immediately, then refreshes on `GameEvents.LangChanged` while enabled.
- The subscription is disposed when the component is disabled or destroyed. Re-enable it to resubscribe using the last injected services.
- The framework references the project's `Unity.TextMeshPro` assembly for this component. Keep that package available in projects consuming `Nova.Framework`.

### SpriteSwitcher

- Add it to the same GameObject as an `Image` or `SpriteRenderer`. Populate `SpriteList` with individual Sprite references, or assign `AtlasAsset` with a `SpriteAtlasAsset` `.asset`. When an atlas is assigned, index/name lookups use it before `SpriteList`. `Awake` applies `UseIndex` when it is in range.
- Call `Switch(index)` for a co-located `Image`, or `SwitchSpriteRenderer(index)` for a co-located `SpriteRenderer`. Both update `UseIndex`; invalid indices leave the current state unchanged.
- Call `SwitchSpriteByName(name)` to find the first exact, case-sensitive Sprite name and apply it to a co-located `Image`. This lookup does not change `UseIndex`.
- The component does not require either target type. A missing target or an empty/unassigned sprite source is safe and causes no change.

### Nova Sprite atlas `.asset`

- Create one from `Nova/Resources/Create Sprite Atlas Asset` or `Assets/Create/Nova/Sprite Atlas Asset`. The asset Inspector accepts dropped `Sprite` assets and image textures. A regular texture is switched to Sprite (2D and UI) on drop. A Sprite Multiple texture contributes all its imported slices.
- The Inspector preserves the Sprite order. Use `GetSpriteByIndex(index)`, `GetSpriteByName(exactName)`, `IndexOf(sprite)`, or `Sprites` for direct access. Name matching is exact and case-sensitive. Duplicate names resolve to the first Sprite in the serialized list.
- For catalog-backed runtime loading, call `SpriteAtlasAssetLoader.LoadAsync("Assets/UI/Atlas/ui_common.asset")` after `NovaAssets.InitializeAsync`. Keep the returned `IAssetHandle<SpriteAtlasAsset>` alive while using its Sprite references, then dispose it.

```csharp
using Nova.Components;
using Nova.Framework.Assets;

private IAssetHandle<SpriteAtlasAsset> _atlasHandle;

private async void OpenWindow()
{
    _atlasHandle = await SpriteAtlasAssetLoader.LoadAsync("Assets/UI/Atlas/ui_common.asset");
    var icon = _atlasHandle.Asset.GetSpriteByName("icon_mail");
    // Assign icon to an Image or SpriteRenderer while _atlasHandle remains alive.
}

private void CloseWindow()
{
    _atlasHandle?.Dispose();
    _atlasHandle = null;
}
```

- To include the `.asset` in Nova AssetBundles, place it outside excluded `Editor`, `Resources`, `StreamingAssets`, and `Generated` folders. Use `Assets/UI/SetABByPath` on the atlas asset or include its path in the bundle rules, then rebuild bundles. Unity follows the Sprite references as bundle dependencies, and Nova's generated Catalog records the atlas asset path as its load key.
- `SpriteAtlasAsset` stores Sprite object references and lookup order. Unity `.spriteatlas` remains supported separately through `SpriteAtlasLoader` / `SpriteAtlasHandle` when texture packing is required.

### Runtime Unity SpriteAtlas loading

- Use `SpriteAtlasLoader.LoadAsync(catalogKey, cancellationToken)` after `NovaAssets.InitializeAsync`. The key must be the full path of a Unity `.spriteatlas` asset as recorded in `AssetBundleCatalog`, including the extension.
- `SpriteAtlasHandle.GetSpriteByName(name)` expects the source Sprite's exact name. `GetSpriteByIndex(index)` uses Unity's packed order. Keep the handle alive while any UI or renderer uses those sprites, then dispose it when the sprites are no longer needed.
- To drive a `SpriteSwitcher` from an atlas, assign its loaded Sprite to `SpriteList`, call the matching switch method, and keep the atlas handle with the owning UI/controller until that visual is cleared.
- Place built atlases under `Assets/Nova/Generated/Atlases` or another runtime asset directory, assign an AssetBundle name to the `.spriteatlas` asset, and rebuild the target bundles. Generated atlas assets in the Nova atlas output directory are explicitly allowed by both Nova bundle builders. Check the atlas key and bundle dependencies in the generated Catalog.
- Confirm the atlas contains packed sprites before loading. An empty atlas can load successfully while every name/index lookup returns null. Test lookups both by name and by index on a packed atlas for the current target.
- This loader consumes Unity `SpriteAtlas` assets. For the Nova `.asset` collection, use `SpriteAtlasAssetLoader` described above.

### BoundsVisualizer

- Add it from `Nova/Debug/Bounds Visualizer` in the Component menu.
- It draws same-GameObject 2D and 3D collider world AABBs in the Scene view.
- It can draw the transformed outline of a same-GameObject `SpriteRenderer` when its Sprite is assigned.
- Use the Inspector toggles to enable collider or sprite bounds independently.
- It is a Scene-view diagnostic component. It does not render a runtime overlay in the Game view.
- The static `GetSpriteCorners` method returns four world-space corners. It returns an empty array when the renderer or Sprite is missing.

### ReadOnlyAttribute

- Add `[ReadOnly]` to a serialized field when the Inspector should display its value without editing controls.
- The attribute only changes Inspector presentation. It does not prevent runtime code from assigning the field.
- Its PropertyDrawer belongs to `Nova.Editor` and restores the previous `GUI.enabled` value after drawing.

### MaterialFloatPropertyApplier

- Add it from `Nova/Rendering/Material Float Property Applier` to a GameObject with a Renderer.
- Add shader float property names and values to the component's list. The values are applied through a `MaterialPropertyBlock`, so the component does not create a per-renderer material instance.
- Values affect all material slots on the Renderer.
- `SetFloatValue(name, value)` updates or adds an entry and applies it immediately while enabled.
- The component rebuilds its block from the block captured on enable. It restores that original block when disabled.
- Treat the component as the owner of the Renderer property block while it is enabled. Changes made by other systems during that period may be overwritten by the next apply.

### TransformMatrixPropertyApplier

- Add it from `Nova/Rendering/Transform Matrix Property Applier` to the GameObject whose `worldToLocalMatrix` should drive the shader.
- Assign one or more target Renderers. The default shader property is `_MaskMatrix`. Set `MatrixSource` or `PropertyName` from code when another transform or shader property is needed.
- The component updates in Edit Mode and Play Mode through `MaterialPropertyBlock`, so it does not mutate shared Material assets or create material instances. A Renderer-level block applies the property to all material slots.
- `SetTargetRenderers(renderers)` replaces the target list and applies the matrix immediately while enabled. Removed targets are restored, as are all captured target blocks when the component is disabled.
- Avoid having multiple independent components own the same Renderer property block. A later apply can replace values another owner added after the original block was captured.

### Physics2DRaycastVisualizer

- Add it from `Nova/Debug/Physics 2D Raycast Visualizer` to a 2D object that needs Scene-view raycast diagnostics.
- Enable `Draw Raycast`, set the start offset, direction, distance, marker radius, and LayerMask. `Reset` initializes the LayerMask from the project's `Ground` layer when available.
- The component draws the origin marker and, on a hit, the ray start, hit segment, and hit point. It restores the prior Gizmos color after drawing and does not render in the Game view.
- `TryGetHit(origin, direction, distance, layerMask, out hit)` runs the filtered query for code and tests. Zero direction and negative distance return no hit.

### RendererSortingOrderHelper

- Add it from `Nova/Rendering/Renderer Sorting Order Helper` to the root of the Renderer hierarchy.
- Use `Collect Child Renderers` to record every child Renderer, including inactive children, with its current Sorting Layer and order.
- Edit a recorded Sorting Layer and order, then apply both to an individual Renderer. Use the sequence Sorting Layer and order controls to apply both values across the hierarchy. The existing order-only batch action remains available when only order should change.
- The Inspector records Undo for each changed Renderer and records Prefab instance overrides. Batch actions are hidden during multi-object selection.
- `SyncSelectedSortingLayer`, `ApplySelectedSortingLayer`, `SyncSelectedOrder`, and `ApplySelectedOrder` expose the selected Renderer workflow for code.
- For runtime setup, call `CollectChildRenderers()` before editing `Entries`. Set an entry's `SortingLayerId` and `SortingOrder`, then call `ApplyEntry(index)`. Use `SequenceSortingLayerId` and `SequenceOrder` with `ApplySequenceSortingToChildren()` when every descendant should receive the same values.
- `SetFloatValue("_Dissolve", 0.5f)` is the runtime material-property example. Replace the shader property with a name supported by the assigned shader.

### CameraRenderLayerSettings

- Add it to a Camera. It defaults to all GameObject layers visible and leaves camera depth unchanged until `Apply Depth` is enabled.
- Set `Culling Mask` to choose which GameObject Layers the Camera draws. `SetLayerVisible(layerIndex, visible)` or `SetLayerVisible(layerName, visible)` can include or exclude one layer while preserving the other mask bits.
- Enable `Apply Depth` and set `Depth` to control the Camera's render depth where the active render pipeline uses camera depth ordering. URP camera-stack order is configured by the URP camera stack and is not managed by this component.
- While enabled, the component owns each overridden property. It restores the captured Camera values when disabled or when its target Camera changes. Avoid having another script continuously write the same Camera properties.
- Avoid assigning the same Camera property to multiple `CameraRenderLayerSettings` instances. Each instance keeps its own restoration snapshot, so overlapping overrides can restore stale values.
- GameObject `Layer`, Camera `Culling Mask`, Renderer `Sorting Layer`, and URP `Rendering Layer Mask` are separate Unity systems. This component configures GameObject Layer visibility through the Camera culling mask.

### FlashGraphic

- Add it to a UI object and assign an optional target `Graphic`. If no target is assigned, it uses a `Graphic` on the same GameObject. A separate target lets an invisible hit area control a visible image.
- The component captures the target's current color on enable by default, then returns to that color after pointer release, pointer exit, cancellation, or disable. Turn off `Capture Target Color On Enable` to use `Default Color` as the resting color.
- Configure `Flash Color` and `Decay Time`, or call `Flash()` for a one-shot effect. Pointer feedback only responds to the left mouse button or primary pointer and tracks the pointer that started the press.
- Ensure the UI has a working EventSystem and raycastable Graphic. `FlashGraphic` supplies color feedback and does not replace a Button's click handling.

### LayoutElementSizeSource

- Add it to the UI object whose `LayoutElement` constraints should follow another `RectTransform`'s rendered width and height. Assign `Copy Source` and enable preferred size, minimum size, or both.
- `Padding Width` and `Padding Height` are added to both enabled constraints for their respective axes. A missing source or disabled option reports Unity's `-1` value so other layout providers can take over.
- The component watches the source rect in Edit Mode and Play Mode and marks this element for a layout rebuild when its size changes. When changing serialized fields through code, use the public properties or call `RefreshLayout()` after related changes.
- This component uses the source RectTransform's size instead of querying its preferred layout size.

## Loading versioned AssetBundle resources

- Distinguish the logical `assetBundleName` stored in `.meta` (for example `bundles/ui/main`), the Catalog and physical file name (for example `bundles/ui/main.bundle`), and the resource Key (for example `Assets/Bundles/UI/Main.prefab`). `LoadAsync<T>` takes the resource Key.
- Initialize the asset service with `await NovaAssets.InitializeAsync()` before loading runtime assets. Resolve assets through `IAssetService.LoadAsync<T>(catalogKey, cancellationToken)` or the `NovaAssets.LoadAsync<T>` facade. Keep the returned handle alive while a Sprite, Prefab, or other loaded Unity object is in use, then dispose it when its owner is done.
- For a live update, call `NovaAssets.UpdateAsync` with the platform/version CDN root and inspect `BundleDownloadReport.Success` before using the newly published Catalog. A request made after publication resolves against that Catalog revision. Existing handles retain the provider lease and asset they acquired earlier.
- Treat each published manifest version as immutable. Increment `manifest.version` whenever bundle bytes, dependencies, or asset mappings change. `BundleUpdater.Plan` and `DownloadAsync` reject different content under an already-published target version.
- Unity cannot hold two changed physical AssetBundles with the same internal bundle name at once. Nova serializes requests for that bundle through `LoadAsset`, then detaches the prior bundle with `Unload(false)` when switching versions. Keep old handles alive until their visual or instantiated object no longer depends on them.
- Do not delete a cache directory while the provider reports it in use. `NovaAssets.CleanOldVersions` and update cleanup preserve the current Catalog, bundles loading, and loaded Bundle versions.
- Cache reuse and newly downloaded bundles use the same integrity checks. File existence, non-zero length, and manifest `size` are always checked. Set `BundleDownloadOptions.VerifyCrc` to compare CRC32 and `VerifySha256` to compare the optional 64-character `sha256` field. A cache with a mismatched hash, CRC, size, or an empty file is excluded from reuse and is downloaded again.
- Before loading, `AssetBundleProvider` verifies cached bundles, directly readable built-in bundles, and bundles fetched through UnityWebRequest. A failed cached AssetBundle parse also removes that cache file before falling back to built-in or remote sources.
- `AssetBundleIntegrity` is the shared streaming file helper used by `AssetBundleSplitter`, `BundleUpdater`, and `AssetBundleProvider`, with byte-array checks for WebGL. The Editor build writes `sha256` into both `bundle-manifest.json` and `AssetBundleCatalog.json`. Older manifests with an empty `sha256` remain compatible, but new CDN publishes should retain the generated value.
- On non-WebGL platforms, a network-loaded Bundle owns its downloaded temporary archive until its last Nova asset lease is released and the Bundle is unloaded. Do not delete these `temporaryCachePath/Nova/AssetBundleDownloads/*.bundle.tmp` files while they belong to loaded Bundles. WebGL currently buffers a complete Bundle before validation and `LoadFromMemoryAsync`, so verify browser memory use with production-sized bundles.
- On a failed download or promotion, the updater removes the temporary file and does not publish a Catalog or active-version pointer. Keep the previous version available until `BundleDownloadReport.Success` is true and `active-version.txt` points to a complete target directory.
- For the CDN build, Editor menus, manifest layout, failure cases, and platform validation checklist, read [Docs/14 资源接入与构建验收](../../Docs/14_资源接入与构建验收.md). EditMode coverage does not establish Android device or WebGL browser CDN behavior.

## Adding a reusable component

- Place runtime component code in `Assets/Nova/Runtime/Components` and keep the `Nova.Components` assembly independent of `Nova.Framework` where practical.
- Add Editor-only code in `Assets/Nova/Editor` under an Editor-only asmdef.
- Add focused EditMode coverage to the host project’s test assembly, referencing the runtime assembly.
- Test null or unassigned references, transformed objects, and serialization-facing metadata where applicable.
- Compile in the Unity Editor and run the targeted test assembly before reporting the component complete.
- When a component is intended for hot-update code, verify the AOT and HybridCLR assembly configuration separately.
