using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Components;
using Nova.Core.Diagnostics;
using Nova.Core.Logging;
using Nova.Framework.Assets;
using Nova.Framework.Events;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using System.Collections.Generic;
using EventFacade = Nova.Framework.Events.Event;

namespace Nova.Framework.UI
{
    /// <summary>
    /// 窗口排序的运行时诊断快照。
    ///
    /// 排序值始终由 <see cref="UIManager"/> 分配，窗口业务只声明层级、
    /// 全屏语义和附属关系。这个快照用于调试面板、自测和 MCP 查询，
    /// 不应被业务代码当成新的排序入口。
    /// </summary>
    public readonly struct UIWindowSortingSnapshot
    {
        public UIWindowSortingSnapshot(
            string moduleName,
            UILayer layer,
            int order,
            int effectiveOrder,
            int windowOffset,
            int canvasTargetCount,
            int sortingGroupTargetCount,
            int customTargetCount,
            bool prepared,
            int minimumAppliedOrder,
            int maximumAppliedOrder,
            bool isNativeRangeSafe)
            : this(moduleName, layer, order, effectiveOrder, windowOffset,
                canvasTargetCount, sortingGroupTargetCount, customTargetCount, prepared,
                minimumAppliedOrder, maximumAppliedOrder, isNativeRangeSafe,
                0, 0, NativeSortingOrderMappingMode.Identity)
        {
        }

        public UIWindowSortingSnapshot(
            string moduleName,
            UILayer layer,
            int order,
            int effectiveOrder,
            int windowOffset,
            int canvasTargetCount,
            int sortingGroupTargetCount,
            int customTargetCount,
            bool prepared,
            int minimumAppliedOrder,
            int maximumAppliedOrder,
            bool isNativeRangeSafe,
            int minimumNativeOrder,
            int maximumNativeOrder,
            NativeSortingOrderMappingMode nativeMappingMode)
        {
            ModuleName = moduleName ?? string.Empty;
            Layer = layer;
            Order = order;
            EffectiveOrder = effectiveOrder;
            WindowOffset = windowOffset;
            CanvasTargetCount = canvasTargetCount;
            SortingGroupTargetCount = sortingGroupTargetCount;
            CustomTargetCount = customTargetCount;
            Prepared = prepared;
            MinimumAppliedOrder = minimumAppliedOrder;
            MaximumAppliedOrder = maximumAppliedOrder;
            IsNativeRangeSafe = isNativeRangeSafe;
            MinimumNativeOrder = minimumNativeOrder;
            MaximumNativeOrder = maximumNativeOrder;
            NativeMappingMode = nativeMappingMode;
        }

        public string ModuleName { get; }
        public UILayer Layer { get; }

        /// <summary>UIManager 分配的窗口基础排序槽。</summary>
        public int Order { get; }

        /// <summary>计入窗口自身偏移后的排序值。</summary>
        public int EffectiveOrder { get; }

        /// <summary>窗口覆盖层使用的统一偏移。</summary>
        public int WindowOffset { get; }

        /// <summary>已纳入统一排序的根 Canvas 和独立子 Canvas 数量。</summary>
        public int CanvasTargetCount { get; }

        /// <summary>已纳入统一排序的 SortingGroup 数量。</summary>
        public int SortingGroupTargetCount { get; }

        /// <summary>通过 RegisterWindowOrderTarget 注册的自定义目标数量。</summary>
        public int CustomTargetCount { get; }

        /// <summary>窗口根节点是否已经完成排序目标扫描。</summary>
        public bool Prepared { get; }

        /// <summary>当前窗口全部已登记目标中最小的最终排序值。</summary>
        public int MinimumAppliedOrder { get; }

        /// <summary>当前窗口全部已登记目标中最大的最终排序值。</summary>
        public int MaximumAppliedOrder { get; }

        /// <summary>
        /// 所有已登记目标是否处于 Unity 实际可用的 signed-short 范围。
        /// Unity 2022 的 Canvas/SortingGroup 在运行时会对更大的值回绕。
        /// </summary>
        public bool IsNativeRangeSafe { get; }

        /// <summary>当前窗口目标映射后的最小 Unity 原生排序值，映射不可用时为 0。</summary>
        public int MinimumNativeOrder { get; }

        /// <summary>当前窗口目标映射后的最大 Unity 原生排序值，映射不可用时为 0。</summary>
        public int MaximumNativeOrder { get; }

        /// <summary>当前全局窗口映射采用的方式。</summary>
        public NativeSortingOrderMappingMode NativeMappingMode { get; }
    }

    /// <summary>
    /// 窗口实例基类。
    /// </summary>
    /// <remarks>
    /// 生命周期状态机（任何跳阶段都属于编程错误，运行时断言）：
    /// <code>
    /// None → Loading → Loaded → Ready → Shown ⇄ Hidden → Disposing → Disposed
    /// </code>
    /// 窗口生命周期钩子的调用时机与职责。
    /// - OnLoadAsync：资源与远程数据就绪，异步。
    /// - OnCreate：Root 和绑定完成后的一次性创建。
    /// - Init / OnInit：一次性初始化（事件订阅、列表创建）。
    /// - UpdateUI：每次显示或参数更新后的界面刷新。
    /// - OnShow：显示期逻辑。
    /// - OnHide：显示期资源释放。
    /// - OnClose：关闭边界清理。
    /// - OnDispose：彻底释放。
    /// </remarks>
    public abstract class UIWindowBase : IDisposable
    {
        private IAssetService _assets;
        private IAssetHandle<GameObject> _prefabHandle;
        private CancellationTokenSource _loadCts;
        private bool _disposed;
        private bool _created;
        private bool _closeHookInvoked;
        private bool _uiUpdatePending;
        private bool _manuallyHidden;
        private bool _fullScreenSuppressed;
        private bool _relationSuppressed;
        private Vector2 _lastShownAnchoredPosition;
        private bool _hasSavedAnchoredPosition;
        private readonly List<CanvasOrderSlot> _canvasOrderSlots = new List<CanvasOrderSlot>();
        private readonly List<SortingGroupOrderSlot> _sortingGroupOrderSlots = new List<SortingGroupOrderSlot>();
        private readonly List<CustomOrderTargetSlot> _customOrderTargets = new List<CustomOrderTargetSlot>();
        private readonly List<IDisposable> _legacyEventRegistrations = new List<IDisposable>();
        private NativeSortingOrderMap _nativeSortingOrderMap;
        private Action _sortingTargetsChanged;
        private bool _nativeSortingRangeSafe;
        // Unity serializes Canvas/SortingGroup sortingOrder as a signed 16-bit value.
        // Keep the logical window order intact, but report each invalid target once and
        // skip the native assignment instead of allowing Unity to silently wrap it.
        private readonly HashSet<string> _sortingRangeWarnings = new HashSet<string>(StringComparer.Ordinal);
        private CanvasGroup _visibilityCanvasGroup;

        private UIImageSet _images;

        /// <summary>
        /// 窗口级图片集合。用它加载的图会在窗口销毁时自动释放，
        /// 不需要在 OnDispose 里逐个 Dispose。
        ///
        /// 用法：<c>await Images.LoadAsync(_icon, "ui/hero/1001");</c>
        /// </summary>
        protected UIImageSet Images => _images ??= new UIImageSet();

        public string ModuleName { get; internal set; } = string.Empty;
        public UIWindowState State { get; private set; } = UIWindowState.None;
        public GameObject Root { get; private set; }

        /// <summary>
        /// 当前这次打开请求携带的参数。
        ///
        /// 业务窗口可以通过它读取 OpenArgs.Payload，同时仍然由 UIManager 统一
        /// 管理 Attached 与 ParentModule。窗口缓存复用时，UIManager 会在显示前
        /// 更新这组参数。
        /// </summary>
        protected OpenArgs CurrentOpenArgs { get; private set; } = OpenArgs.Empty;

        /// <summary>当前打开请求携带的业务数据。</summary>
        protected object CurrentPayload => CurrentOpenArgs != null ? CurrentOpenArgs.Payload : null;

        /// <summary>由 UIManager 在复用已创建窗口时刷新打开参数。</summary>
        internal void UpdateOpenArgs(OpenArgs args)
        {
            CurrentOpenArgs = args ?? OpenArgs.Empty;
            // 参数更新只标记刷新请求。真正的 UpdateUI 在下一次显示收敛时执行，
            // 这样 UIManager.Open(existing) 不会因为 UpdateOpenArgs + Show 产生两次刷新。
            _uiUpdatePending = true;
            SafeCall.Run(OnOpenArgsUpdated, $"{ModuleName}.OnOpenArgsUpdated", LogChannel.Ui);
        }

        /// <summary>开始一次新的打开周期，缓存复用时允许下次关闭再次触发 OnClose。</summary>
        internal void BeginOpenCycle()
        {
            _closeHookInvoked = false;
        }

        /// <summary>缓存窗口进入逻辑关闭态时调用，之后实例可在缓存中复用。</summary>
        internal void CloseToCache()
        {
            InvokeCloseHook();
        }

        /// <summary>实际可见（玩家能不能看见）。注意这是第三层语义，不是期望状态。</summary>
        public bool IsVisible => State == UIWindowState.Shown && Root != null;

        internal bool IsManuallyHidden => _manuallyHidden;
        internal bool IsFullScreenSuppressed => _fullScreenSuppressed;
        internal bool IsRelationSuppressed => _relationSuppressed;

        private readonly struct CanvasOrderSlot
        {
            public CanvasOrderSlot(Canvas canvas, int offset)
            {
                Canvas = canvas;
                Offset = offset;
            }

            public Canvas Canvas { get; }
            public int Offset { get; }
        }

        private readonly struct SortingGroupOrderSlot
        {
            public SortingGroupOrderSlot(SortingGroup sortingGroup, int offset)
            {
                SortingGroup = sortingGroup;
                Offset = offset;
            }

            public SortingGroup SortingGroup { get; }
            public int Offset { get; }
        }

        private readonly struct CustomOrderTargetSlot
        {
            public CustomOrderTargetSlot(Action<int> applyOrder, int offset, bool useNativeMapping)
            {
                ApplyOrder = applyOrder;
                Offset = offset;
                UseNativeMapping = useNativeMapping;
            }

            public Action<int> ApplyOrder { get; }
            public int Offset { get; }
            public bool UseNativeMapping { get; }
        }

        public bool IsAlive => State is not (UIWindowState.None or UIWindowState.Disposing or UIWindowState.Disposed);
        public bool IsDisposed => _disposed;

        /// <summary>由 UIManager 注入的事件总线，窗口生命周期事件从此发出。</summary>
        internal IEventBus EventBus { get; set; }

        /// <summary>
        /// 由 UIManager 注入的命名事件总线。
        /// 窗口应优先使用 <see cref="RegisterEvent(string, Action{string, object[]})"/>
        /// 注册，窗口销毁时基类会自动注销全部句柄。
        /// </summary>
        internal ILegacyEventBus LegacyEventBus { get; set; }

        internal void SetSortingTargetsChangedCallback(Action callback)
            => _sortingTargetsChanged = callback;

        public abstract UILayer Layer { get; }
        public virtual bool IsFullScreen => false;
        public virtual bool IsCached => false;

        protected abstract string PrefabPath { get; }

        /// <summary>
        /// 是否使用 Prefab。false 时由 <see cref="OnBuildRoot"/> 代码构建 UI，
        /// 用于骨架阶段与无资源包场景。
        /// </summary>
        protected virtual bool UsesPrefab => true;

        /// <summary>无 Prefab 模式下，由子类在 root 上搭建界面。</summary>
        protected virtual void OnBuildRoot(GameObject root) { }

        /// <summary>Root 挂入 UILayer 后调用，供业务窗口设置依赖父节点尺寸的 RectTransform。</summary>
        protected virtual void OnRootParented() { }

        public int SortingOrder { get; private set; }

        /// <summary>
        /// 计入窗口自身偏移后的排序值。业务不应自行写入 Canvas.sortingOrder，
        /// 只需让 UIManager 在窗口收敛时统一分配槽位。
        /// </summary>
        public int EffectiveSortingOrder => SortingOrder + WindowSortingOffset;

        /// <summary>排序目标是否已由窗口基类完成扫描。</summary>
        public bool IsSortingPrepared => Root != null && _canvasOrderSlots.Count > 0;

        /// <summary>当前统一管理的 Canvas 数量，包含窗口根 Canvas。</summary>
        public int SortingCanvasTargetCount => _canvasOrderSlots.Count;

        /// <summary>当前统一管理的 SortingGroup 数量。</summary>
        public int SortingGroupTargetCount => _sortingGroupOrderSlots.Count;

        /// <summary>当前统一管理的自定义排序目标数量。</summary>
        public int CustomSortingTargetCount => _customOrderTargets.Count;

        /// <summary>
        /// 返回窗口排序状态。该方法只读，不会重新分配排序值。
        /// </summary>
        public UIWindowSortingSnapshot GetSortingSnapshot()
        {
            var minimum = EffectiveSortingOrder;
            var maximum = EffectiveSortingOrder;

            for (var i = 0; i < _canvasOrderSlots.Count; i++)
            {
                var value = EffectiveSortingOrder + _canvasOrderSlots[i].Offset;
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
            }

            for (var i = 0; i < _sortingGroupOrderSlots.Count; i++)
            {
                var value = EffectiveSortingOrder + _sortingGroupOrderSlots[i].Offset;
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
            }

            for (var i = 0; i < _customOrderTargets.Count; i++)
            {
                var value = EffectiveSortingOrder + _customOrderTargets[i].Offset;
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
            }

            var minimumNativeOrder = 0;
            var maximumNativeOrder = 0;
            var mappingMode = NativeSortingOrderMappingMode.Identity;
            if (_nativeSortingOrderMap != null)
            {
                mappingMode = _nativeSortingOrderMap.Mode;
                GetNativeSortingRange(_nativeSortingOrderMap,
                    out minimumNativeOrder, out maximumNativeOrder);
            }

            return new UIWindowSortingSnapshot(
                ModuleName,
                Layer,
                SortingOrder,
                EffectiveSortingOrder,
                WindowSortingOffset,
                _canvasOrderSlots.Count,
                _sortingGroupOrderSlots.Count,
                _customOrderTargets.Count,
                IsSortingPrepared,
                minimum,
                maximum,
                _nativeSortingRangeSafe,
                minimumNativeOrder,
                maximumNativeOrder,
                mappingMode);
        }

        /// <summary>窗口整体偏移，供特效遮罩等与窗口一起排序的对象使用。</summary>
        protected virtual int WindowSortingOffset => 0;

        // ────────────────────────────────────────────────────────────────
        // 生命周期（internal 驱动，业务不直接调用）
        // ────────────────────────────────────────────────────────────────

        internal async UniTask<OpenResult> LoadAsync(IAssetService assets, OpenArgs args, CancellationToken ct)
        {
            EnsureState(UIWindowState.None, nameof(LoadAsync));
            SetState(UIWindowState.Loading);

            CurrentOpenArgs = args ?? OpenArgs.Empty;

            _assets = assets;
            _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

            try
            {
                using var span = Trace.Begin("ui.load", ModuleName);

                if (UsesPrefab)
                {
                    _prefabHandle = await assets.LoadAsync<GameObject>(PrefabPath, _loadCts.Token);
                    _loadCts.Token.ThrowIfCancellationRequested();

                    if (_prefabHandle.Asset == null)
                    {
                        NovaLog.Error(LogChannel.Ui, "ui.load.prefab_missing",
                            new[] { new LogField("module", ModuleName), new LogField("prefab", PrefabPath) });
                        return OpenResult.Failed;
                    }

                    Root = Object.Instantiate(_prefabHandle.Asset);
                }
                else
                {
                    // 无 Prefab 窗口仍属于 UGUI 树，必须从 RectTransform 根节点开始。
                    // GameObject 创建后无法再把普通 Transform 替换为 RectTransform，
                    // 由业务 OnBuildRoot 补加会导致窗口加载失败并被静默回收。
                    // 业务构建发生前先建立窗口根 Canvas，
                    // 这样代码创建的嵌套 Canvas 能正确表达独立排序关系。
                    // 先只创建 RectTransform。若根 Canvas 在挂入 UILayer 之前启用，
                    // Overlay Canvas 会按当前屏幕重置根 RectTransform，覆盖窗口预制体的设计尺寸。
                    Root = new GameObject($"UI_{ModuleName}", typeof(RectTransform));
                }

                Root.name = $"UI_{ModuleName}";
                Root.SetActive(true);
                Root.transform.SetParent(UIRoot.Instance.GetLayer(Layer), false);
                if (!UsesPrefab)
                {
                    // 代码构建窗口在挂入 UILayer 后才设置根锚点。
                    // RectTransform 在没有父节点时设置锚点会在 SetParent(false) 后回到默认值。
                    var rootRect = Root.GetComponent<RectTransform>();
                    if (IsFullScreen)
                    {
                        rootRect.anchorMin = Vector2.zero;
                        rootRect.anchorMax = Vector2.one;
                        rootRect.offsetMin = Vector2.zero;
                        rootRect.offsetMax = Vector2.zero;
                    }
                    else
                    {
                        rootRect.anchorMin = new Vector2(0.5f, 0.5f);
                        rootRect.anchorMax = new Vector2(0.5f, 0.5f);
                        rootRect.pivot = new Vector2(0.5f, 0.5f);
                        rootRect.anchoredPosition = Vector2.zero;
                    }

                    // 根 Canvas 必须在父 UILayer 下创建，保留父 CanvasScaler 的布局基准。
                    var rootCanvas = Root.GetComponent<Canvas>();
                    if (rootCanvas == null) rootCanvas = Root.AddComponent<Canvas>();
                    UIRoot.Instance.ConfigureCanvas(rootCanvas);
                    OnBuildRoot(Root);
                }

                // 在已挂载的 Canvas 树中记录并配置排序，保留 Prefab 原有子 Canvas 语义。
                PrepareCanvasHierarchy();
                OnRootParented();

                SetState(UIWindowState.Loaded);

                OnBindWidgets();

                await OnLoadAsync(_loadCts.Token);

                if (_loadCts.IsCancellationRequested)
                {
                    return OpenResult.Canceled;
                }

                // 控件绑定和异步加载结束后，依次调用三个一次性钩子。
                // 每个钩子单独捕获异常，避免其中一个失败影响后续初始化。
                SafeCall.Run(OnCreate, $"{ModuleName}.OnCreate", LogChannel.Ui);
                SafeCall.Run(Init, $"{ModuleName}.Init", LogChannel.Ui);
                SafeCall.Run(OnInit, $"{ModuleName}.OnInit", LogChannel.Ui);
                _created = true;
                _uiUpdatePending = true;
                SetState(UIWindowState.Ready);

                // 加载完成后立刻按状态机决定显示还是保持隐藏。
                ApplyVisibility(shouldShow: !_manuallyHidden && !_fullScreenSuppressed && !_relationSuppressed);

                return OpenResult.Ok;
            }
            catch (OperationCanceledException)
            {
                return OpenResult.Canceled;
            }
            catch (Exception ex)
            {
                NovaLog.Error(LogChannel.Ui, "ui.load.failed",
                    new[]
                    {
                        new LogField("module", ModuleName),
                        new LogField("prefab", PrefabPath),
                        new LogField("error", ex.Message),
                    });

                return OpenResult.Failed;
            }
        }

        /// <summary>由 UIManager 在排序变化时调用。</summary>
        internal void CollectNativeSortingOrders(int order, ICollection<int> orders)
        {
            if (orders == null) throw new ArgumentNullException(nameof(orders));
            var effectiveOrder = order + WindowSortingOffset;
            orders.Add(effectiveOrder);

            if (Root != null)
            {
                PrepareCanvasHierarchy();
                for (var i = 0; i < _canvasOrderSlots.Count; i++)
                    orders.Add(effectiveOrder + _canvasOrderSlots[i].Offset);

                for (var i = 0; i < _sortingGroupOrderSlots.Count; i++)
                    orders.Add(effectiveOrder + _sortingGroupOrderSlots[i].Offset);

                for (var i = 0; i < _customOrderTargets.Count; i++)
                    if (_customOrderTargets[i].UseNativeMapping)
                        orders.Add(effectiveOrder + _customOrderTargets[i].Offset);
            }
        }

        /// <summary>由 UIManager 在完整收集所有窗口排序值后统一写入原生目标。</summary>
        internal void ApplySortingOrder(int order, NativeSortingOrderMap nativeMap)
        {
            SortingOrder = order;
            _nativeSortingOrderMap = nativeMap;
            _nativeSortingRangeSafe = nativeMap != null;

            if (Root != null && nativeMap != null)
            {
                PrepareCanvasHierarchy();
                for (var i = 0; i < _canvasOrderSlots.Count; i++)
                {
                    var slot = _canvasOrderSlots[i];
                    if (slot.Canvas == null) continue;
                    var targetOrder = order + WindowSortingOffset + slot.Offset;
                    TryApplyMappedNativeSortingOrder(targetOrder, "Canvas", i, nativeMap,
                        value =>
                        {
                            slot.Canvas.overrideSorting = true;
                            slot.Canvas.sortingOrder = value;
                        });
                }

                for (var i = 0; i < _sortingGroupOrderSlots.Count; i++)
                {
                    var slot = _sortingGroupOrderSlots[i];
                    if (slot.SortingGroup == null) continue;
                    var targetOrder = order + WindowSortingOffset + slot.Offset;
                    TryApplyMappedNativeSortingOrder(targetOrder, "SortingGroup", i, nativeMap,
                        value => slot.SortingGroup.sortingOrder = value);
                }

                for (var i = 0; i < _customOrderTargets.Count; i++)
                {
                    var target = _customOrderTargets[i];
                    var targetOrder = order + WindowSortingOffset + target.Offset;
                    if (target.UseNativeMapping)
                    {
                        TryApplyMappedNativeSortingOrder(targetOrder, "CustomOrderTarget", i, nativeMap,
                            value => target.ApplyOrder?.Invoke(value));
                    }
                    else
                    {
                        // RegisterWindowOrderTarget is a logical-order callback. It may
                        // intentionally receive values outside Unity's signed-short range.
                        // Native range validation belongs to Canvas, SortingGroup, and
                        // RegisterNativeWindowOrderTarget only.
                        target.ApplyOrder?.Invoke(targetOrder);
                    }
                }
            }

            // 排序回调属于业务扩展点。业务回调故障不能阻断 UIManager
            // 对其他窗口的排序收敛，因此与其他生命周期钩子使用同一隔离语义。
            SafeCall.Run(() => OnSortingChanged(order),
                $"{ModuleName}.OnSortingChanged", LogChannel.Ui);
        }

        /// <summary>显示。Ready / Hidden 状态可调用；重复显示是幂等的。</summary>
        public void Show()
        {
            _manuallyHidden = false;
            if (!IsAlive)
            {
                NovaLog.Warn(LogChannel.Ui, "ui.show.invalid_state",
                    new[] { new LogField("module", ModuleName), new LogField("state", State.ToString()) });
                return;
            }

            if (State == UIWindowState.Shown)
            {
                // 重复 Show 仍然是幂等的，但要允许业务用它触发一次数据刷新。
                InvokeUpdateUI();
                return;
            }
            var shouldShow = !_fullScreenSuppressed && !_relationSuppressed;
            if (!shouldShow && State == UIWindowState.Hidden)
            {
                MoveToHiddenPosition();
                return;
            }
            ApplyVisibility(shouldShow);
        }

        /// <summary>隐藏。不改变期望状态，因此 IsRequested 仍为 true。</summary>
        public void Hide()
        {
            _manuallyHidden = true;
            if (!IsAlive) return;
            if (State == UIWindowState.Hidden)
            {
                MoveToHiddenPosition();
                return;
            }
            ApplyVisibility(shouldShow: false);
        }

        internal void SetManuallyHidden(bool hidden)
        {
            _manuallyHidden = hidden;
            if (!IsAlive || Root == null) return;
            var shouldShow = !_manuallyHidden && !_fullScreenSuppressed && !_relationSuppressed;
            if (shouldShow && State != UIWindowState.Shown) ApplyVisibility(true);
            else if (!shouldShow && State != UIWindowState.Hidden) ApplyVisibility(false);
            else if (!shouldShow) MoveToHiddenPosition();
        }

        internal void SetFullScreenSuppressed(bool suppressed)
        {
            _fullScreenSuppressed = suppressed;
            if (!IsAlive || Root == null) return;

            var shouldShow = !_manuallyHidden && !suppressed && !_relationSuppressed;
            if (shouldShow && State == UIWindowState.Shown) return;
            if (!shouldShow && State == UIWindowState.Hidden)
            {
                MoveToHiddenPosition();
                return;
            }
            ApplyVisibility(shouldShow);
        }

        internal void SetRelationSuppressed(bool suppressed, bool remainManuallyHidden = false)
        {
            _relationSuppressed = suppressed;
            if (!suppressed && remainManuallyHidden) _manuallyHidden = true;
            if (!IsAlive || Root == null) return;

            var shouldShow = !_manuallyHidden && !_fullScreenSuppressed && !suppressed;
            if (shouldShow && State == UIWindowState.Shown) return;
            if (!shouldShow && State == UIWindowState.Hidden)
            {
                MoveToHiddenPosition();
                return;
            }
            ApplyVisibility(shouldShow);
        }

        private void ApplyVisibility(bool shouldShow)
        {
            if (Root == null) return;

            if (shouldShow)
            {
                ApplyCanvasGroupVisibility(true);
                var rect = Root.transform as RectTransform;
                if (rect != null)
                {
                    rect.anchoredPosition = _hasSavedAnchoredPosition
                        ? _lastShownAnchoredPosition
                        : UILayerConfig.ShowPosition;
                }
                else
                {
                    Root.transform.localPosition = UILayerConfig.ShowPosition;
                }
                InvokeUpdateUI();
                SafeCall.Run(OnShow, $"{ModuleName}.OnShow", LogChannel.Ui);
                SetState(UIWindowState.Shown);
                EventBus?.Publish(new GameEvents.WindowShown(ModuleName));
                return;
            }

            if (State != UIWindowState.Hidden) SaveShownPosition();
            MoveToHiddenPosition();
            ApplyCanvasGroupVisibility(false);
            SafeCall.Run(OnHide, $"{ModuleName}.OnHide", LogChannel.Ui);
            // Cached windows remain active off screen, so OnDisable alone cannot stop their tweens.
            nTween.CancelHierarchy(Root);
            SetState(UIWindowState.Hidden);
            EventBus?.Publish(new GameEvents.WindowHidden(ModuleName));
        }

        private void InvokeUpdateUI()
        {
            if (!_created || State is UIWindowState.None or UIWindowState.Loading or
                UIWindowState.Disposing or UIWindowState.Disposed)
                return;

            // _uiUpdatePending records argument-driven refreshes. A visible/ready
            // window is also refreshed on explicit Show, even without that flag.
            if (!_uiUpdatePending && State != UIWindowState.Ready &&
                State != UIWindowState.Shown && State != UIWindowState.Hidden)
                return;

            _uiUpdatePending = false;
            SafeCall.Run(UpdateUI, $"{ModuleName}.UpdateUI", LogChannel.Ui);
        }

        private void SaveShownPosition()
        {
            if (Root == null) return;
            var rootRect = Root.transform as RectTransform;
            if (rootRect == null) return;

            var current = rootRect.anchoredPosition;
            if (Mathf.Abs(current.x - UILayerConfig.HidePosition.x) > 0.01f &&
                Mathf.Abs(current.x - UILayerConfig.FullScreenHidePosition.x) > 0.01f)
            {
                _lastShownAnchoredPosition = current;
                _hasSavedAnchoredPosition = true;
            }
        }

        private void MoveToHiddenPosition()
        {
            if (Root == null) return;
            // A cached root stays active while hidden, so every hidden transition must own tween cleanup.
            nTween.CancelHierarchy(Root);
            var hidePosition = _fullScreenSuppressed
                ? UILayerConfig.FullScreenHidePosition
                : UILayerConfig.HidePosition;
            var rootRect = Root.transform as RectTransform;
            if (rootRect != null) rootRect.anchoredPosition = hidePosition;
            else Root.transform.localPosition = hidePosition;
        }

        private void ApplyCanvasGroupVisibility(bool visible)
        {
            if (Root == null) return;
            if (_visibilityCanvasGroup == null) _visibilityCanvasGroup = Root.GetComponent<CanvasGroup>();
            if (_visibilityCanvasGroup == null) _visibilityCanvasGroup = Root.AddComponent<CanvasGroup>();
            if (_visibilityCanvasGroup == null) return;
            _visibilityCanvasGroup.alpha = visible ? 1f : 0f;
            _visibilityCanvasGroup.interactable = visible;
            _visibilityCanvasGroup.blocksRaycasts = visible;
        }

        internal void DisposeInternal()
        {
            if (State is UIWindowState.Disposing or UIWindowState.Disposed) return;

            SetState(UIWindowState.Disposing);
            _sortingTargetsChanged = null;
            _nativeSortingOrderMap = null;
            _nativeSortingRangeSafe = false;

            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = null;

            SafeCall.Run(OnDispose, $"{ModuleName}.OnDispose", LogChannel.Ui);

            for (var i = 0; i < _legacyEventRegistrations.Count; i++)
                _legacyEventRegistrations[i]?.Dispose();
            _legacyEventRegistrations.Clear();

            nTween.CancelHierarchy(Root);

            // 自动释放通过 UIAsset / UIImageSet 加载的图片。
            // 业务在 OnDispose 里不用再记得逐个 Dispose，
            // 这是「handle 忘记释放」最常见的来源。
            _images?.Dispose();
            _images = null;

            if (Root != null)
            {
#if UNITY_EDITOR
                // Editor self-tests may dispose windows outside Play Mode. Unity's
                // deferred Destroy is invalid there and pollutes the console with
                // errors, while DestroyImmediate is the correct editor-only path.
                if (!Application.isPlaying)
                    Object.DestroyImmediate(Root);
                else
                    Object.Destroy(Root);
#else
                Object.Destroy(Root);
#endif
                Root = null;
            }

            _prefabHandle?.Dispose();
            _prefabHandle = null;

            _disposed = true;
            SetState(UIWindowState.Disposed);
            EventBus?.Publish(new GameEvents.WindowClosed(ModuleName));
        }

        /// <summary>显式逻辑关闭并最终释放实例。加载失败或普通取消只调用 DisposeInternal。</summary>
        internal void CloseAndDisposeInternal()
        {
            InvokeCloseHook();
            DisposeInternal();
        }

        public void Dispose() => DisposeInternal();

        private void InvokeCloseHook()
        {
            if (_closeHookInvoked) return;
            _closeHookInvoked = true;
            SafeCall.Run(OnClose, $"{ModuleName}.OnClose", LogChannel.Ui);
        }

        // ────────────────────────────────────────────────────────────────
        // 子类可重写
        // ────────────────────────────────────────────────────────────────

        /// <summary>
        /// 由源生成器产出实现：把 [UIBind] 声明的字段绑定到 Prefab 节点。
        /// 手写窗口可以自己实现（或留空）。
        /// </summary>
        protected virtual void OnBindWidgetsCore() { }

        /// <summary>由 LoadAsync 在 Prefab 实例化后调用，内部转调生成器实现。</summary>
        private void OnBindWidgets()
        {
            SafeCall.Run(OnBindWidgetsCore, $"{ModuleName}.OnBindWidgets", LogChannel.Ui);
        }

        protected virtual UniTask OnLoadAsync(CancellationToken ct) => UniTask.CompletedTask;

        /// <summary>
        /// 每个实例调用一次。此时 Root 已就绪，控件绑定和异步加载已结束，
        /// 但窗口尚未进入第一次显示。
        /// </summary>
        protected virtual void OnCreate() { }

        /// <summary>
        /// 一次性初始化入口，在 OnCreate 之后调用。
        /// 框架随后独立调用 OnInit，无需在此方法中手动调用。
        /// </summary>
        protected virtual void Init() { }

        protected virtual void OnInit() { }

        /// <summary>
        /// 界面刷新入口。首次显示、再次显示和打开参数更新后的显示
        /// 都会调用一次。异常会被 SafeCall 隔离，不会破坏 UIManager 收敛。
        /// </summary>
        protected virtual void UpdateUI() { }

        protected virtual void OnShow() { }

        protected virtual void OnHide() { }

        protected virtual void OnDispose() { }

        /// <summary>
        /// 逻辑关闭钩子。每次窗口关闭周期调用一次，缓存窗口关闭时
        /// 在进入缓存前触发。缓存实例重新打开后，下个关闭周期可再次调用。
        /// </summary>
        protected virtual void OnClose() { }

        /// <summary>窗口复用时打开参数更新后的回调。</summary>
        protected virtual void OnOpenArgsUpdated() { }

        protected virtual void OnSortingChanged(int order) { }

        /// <summary>
        /// 按事件名称注册回调。窗口在 Dispose 时自动注销所有注册句柄。
        /// </summary>
        protected IDisposable RegisterEvent(string eventName, Action<string, object[]> callback)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var bus = LegacyEventBus ?? EventFacade.Bus;
            var registration = bus.Register(eventName, this, callback);
            _legacyEventRegistrations.Add(registration);
            return registration;
        }

        /// <summary>按事件名称注册回调，回调只接收参数数组。</summary>
        protected IDisposable RegisterEvent(string eventName, Action<object[]> callback)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            return RegisterEvent(eventName, (_, args) => callback(args));
        }

        /// <summary>按窗口对象自动发现 ILegacyEventHandler / IEventNamedHandler。</summary>
        protected IDisposable RegisterEvent(string eventName)
        {
            var bus = LegacyEventBus ?? EventFacade.Bus;
            var registration = bus.Register(eventName, this);
            _legacyEventRegistrations.Add(registration);
            return registration;
        }

        /// <summary>
        /// 注册逻辑排序目标。为保持既有 API 语义，回调收到逻辑值加窗口和局部偏移。
        /// 需要 Unity 安全原生值时使用 RegisterNativeWindowOrderTarget。
        /// </summary>
        protected void RegisterWindowOrderTarget(Action<int> applyOrder, int offset = 0)
        {
            if (applyOrder == null) return;
            var index = _customOrderTargets.Count;
            _customOrderTargets.Add(new CustomOrderTargetSlot(applyOrder, offset, useNativeMapping: false));

            if (SortingOrder != 0)
            {
                var targetOrder = SortingOrder + WindowSortingOffset + offset;
                applyOrder(targetOrder);
            }
        }

        /// <summary>
        /// Registers a Unity sorting property or other signed-short target. The callback
        /// receives the mapped native value. OnSortingChanged and RegisterWindowOrderTarget
        /// continue to receive logical values.
        /// </summary>
        protected void RegisterNativeWindowOrderTarget(Action<int> applyOrder, int offset = 0)
        {
            if (applyOrder == null) return;
            var index = _customOrderTargets.Count;
            _customOrderTargets.Add(new CustomOrderTargetSlot(applyOrder, offset, useNativeMapping: true));
            if (_sortingTargetsChanged != null)
            {
                _sortingTargetsChanged();
                return;
            }

            if (SortingOrder != 0 && _nativeSortingOrderMap != null)
            {
                var targetOrder = SortingOrder + WindowSortingOffset + offset;
                TryApplyMappedNativeSortingOrder(targetOrder, "CustomOrderTarget", index,
                    _nativeSortingOrderMap, value => applyOrder(value));
            }
        }

        private void GetNativeSortingRange(NativeSortingOrderMap nativeMap,
            out int minimumNativeOrder, out int maximumNativeOrder)
        {
            minimumNativeOrder = int.MaxValue;
            maximumNativeOrder = int.MinValue;
            var effectiveOrder = EffectiveSortingOrder;
            IncludeMappedOrder(effectiveOrder, nativeMap, ref minimumNativeOrder, ref maximumNativeOrder);

            for (var i = 0; i < _canvasOrderSlots.Count; i++)
                IncludeMappedOrder(effectiveOrder + _canvasOrderSlots[i].Offset,
                    nativeMap, ref minimumNativeOrder, ref maximumNativeOrder);
            for (var i = 0; i < _sortingGroupOrderSlots.Count; i++)
                IncludeMappedOrder(effectiveOrder + _sortingGroupOrderSlots[i].Offset,
                    nativeMap, ref minimumNativeOrder, ref maximumNativeOrder);
            for (var i = 0; i < _customOrderTargets.Count; i++)
                if (_customOrderTargets[i].UseNativeMapping)
                    IncludeMappedOrder(effectiveOrder + _customOrderTargets[i].Offset,
                        nativeMap, ref minimumNativeOrder, ref maximumNativeOrder);

            if (minimumNativeOrder == int.MaxValue)
            {
                minimumNativeOrder = 0;
                maximumNativeOrder = 0;
            }
        }

        private static void IncludeMappedOrder(int logicalOrder, NativeSortingOrderMap nativeMap,
            ref int minimumNativeOrder, ref int maximumNativeOrder)
        {
            if (!nativeMap.TryMap(logicalOrder, out var nativeOrder)) return;
            minimumNativeOrder = Math.Min(minimumNativeOrder, nativeOrder);
            maximumNativeOrder = Math.Max(maximumNativeOrder, nativeOrder);
        }

        private bool TryApplyMappedNativeSortingOrder(int logicalOrder, string targetType,
            int targetIndex, NativeSortingOrderMap nativeMap, Action<int> apply)
        {
            if (nativeMap == null || !nativeMap.TryMap(logicalOrder, out var nativeOrder))
            {
                _nativeSortingRangeSafe = false;
                var key = targetType + ":missing-map:" + targetIndex;
                if (_sortingRangeWarnings.Add(key))
                {
                    NovaLog.Error(LogChannel.Ui, "ui.sorting_order.mapping_missing",
                        new[]
                        {
                            new LogField("module", ModuleName),
                            new LogField("target", targetType),
                            new LogField("index", targetIndex),
                            new LogField("order", logicalOrder),
                        });
                }
                return false;
            }

            return TryApplyNativeSortingOrder(nativeOrder, targetType, targetIndex, apply);
        }

        /// <summary>
        /// 将逻辑排序值安全地写入 Unity 原生排序目标。
        ///
        /// Canvas.sortingOrder 和 SortingGroup.sortingOrder 在当前 Unity 版本中
        /// 超出 signed-short 范围时会发生回绕。窗口逻辑排序仍保留完整 int 值，
        /// 但不把非法值静默写入原生组件，避免出现“看似成功、实际跳层”的问题。
        /// </summary>
        private bool TryApplyNativeSortingOrder(int order, string targetType, int targetIndex,
            Action<int> apply)
        {
            if (order >= UILayerConfig.MinNativeSortingOrder && order <= UILayerConfig.MaxNativeSortingOrder)
            {
                apply?.Invoke(order);
                return true;
            }

            var key = targetType + ":" + targetIndex;
            if (_sortingRangeWarnings.Add(key))
            {
                NovaLog.Error(LogChannel.Ui, "ui.sorting_order.out_of_native_range",
                    new[]
                    {
                        new LogField("module", ModuleName),
                        new LogField("target", targetType),
                        new LogField("index", targetIndex),
                        new LogField("order", order),
                        new LogField("min", UILayerConfig.MinNativeSortingOrder),
                        new LogField("max", UILayerConfig.MaxNativeSortingOrder),
                    });
            }

            return false;
        }

        /// <summary>
        /// 确保根节点和预制体内部的 Canvas 都跟随窗口排序。
        /// 根节点下可包含多个 Canvas，子 Canvas 保留相对排序偏移。
        /// </summary>
        private void PrepareCanvasHierarchy()
        {
            if (Root == null || _canvasOrderSlots.Count > 0) return;

            var uiRoot = UIRoot.Instance;
            // 子 Canvas 可能先于窗口根 Canvas 创建。记录它们原来的排序语义，
            // 避免后加根 Canvas 后 Unity 改变嵌套 Canvas 的有效状态。
            var childCanvasOverrides = new Dictionary<Canvas, bool>();
            var childCanvasOrders = new Dictionary<Canvas, int>();
            var canvasesBeforeRoot = Root.GetComponentsInChildren<Canvas>(true);
            for (var i = 0; i < canvasesBeforeRoot.Length; i++)
            {
                var canvas = canvasesBeforeRoot[i];
                if (canvas == null || canvas.gameObject == Root) continue;
                childCanvasOverrides[canvas] = canvas.overrideSorting;
                childCanvasOrders[canvas] = canvas.sortingOrder;
            }

            var rootCanvas = Root.GetComponent<Canvas>();
            if (rootCanvas == null) rootCanvas = Root.AddComponent<Canvas>();
            // 窗口根 Canvas 使用 overrideSorting 独立参与层级排序，
            // 因而必须在自身挂射线器，父层 Canvas 的 GraphicRaycaster 不会命中它的图形。
            if (Root.GetComponent<GraphicRaycaster>() == null)
                Root.AddComponent<GraphicRaycaster>();
            _visibilityCanvasGroup = Root.GetComponent<CanvasGroup>();
            if (_visibilityCanvasGroup == null) _visibilityCanvasGroup = Root.AddComponent<CanvasGroup>();
            uiRoot.ConfigureCanvas(rootCanvas);
            rootCanvas.overrideSorting = true;
            _canvasOrderSlots.Add(new CanvasOrderSlot(rootCanvas, 0));

            var children = Root.GetComponentsInChildren<Canvas>(true);
            for (var i = 0; i < children.Length; i++)
            {
                var canvas = children[i];
                if (canvas == null || canvas == rootCanvas) continue;
                var hadOverrideSorting = childCanvasOverrides.TryGetValue(canvas, out var capturedOverride)
                    ? capturedOverride : canvas.overrideSorting;
                var offset = childCanvasOrders.TryGetValue(canvas, out var capturedOrder)
                    ? capturedOrder : canvas.sortingOrder;
                uiRoot.ConfigureCanvas(canvas);
                // 普通嵌套 Canvas 继承父 Canvas 排序。只改本身启用 overrideSorting 的节点，
                // 否则强制切成独立 Canvas 会改变预制体原有的绘制与射线语义。
                if (hadOverrideSorting)
                {
                    if (canvas.GetComponent<GraphicRaycaster>() == null)
                        canvas.gameObject.AddComponent<GraphicRaycaster>();
                    canvas.overrideSorting = true;
                    _canvasOrderSlots.Add(new CanvasOrderSlot(canvas, offset));
                }
            }

            var sortingGroups = Root.GetComponentsInChildren<SortingGroup>(true);
            for (var i = 0; i < sortingGroups.Length; i++)
            {
                var sortingGroup = sortingGroups[i];
                if (sortingGroup == null) continue;
                _sortingGroupOrderSlots.Add(new SortingGroupOrderSlot(sortingGroup, sortingGroup.sortingOrder));
            }

        }

        // ────────────────────────────────────────────────────────────────

        private void SetState(UIWindowState next)
        {
            if (State == next) return;
            State = next;
        }

        private void EnsureState(UIWindowState expected, string operation)
        {
            if (State == expected) return;

            NovaLog.Error(LogChannel.Ui, "ui.state.violation",
                new[]
                {
                    new LogField("module", ModuleName),
                    new LogField("operation", operation),
                    new LogField("expected", expected.ToString()),
                    new LogField("actual", State.ToString()),
                });

            throw new InvalidOperationException(
                $"{ModuleName}: {operation} requires state {expected}, actual {State}");
        }
    }
}

