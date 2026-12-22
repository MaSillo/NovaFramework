#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Cysharp.Threading.Tasks;
using Nova.Framework.Assets;
using Nova.Framework.Events;
using Nova.Framework.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 验证 UIManager 的兼容入口、窗口顺序、全屏压制、互斥关系、附属窗口和异步关闭竞态。
    /// 菜单：Nova → AI → Self-Test UI Window Flow
    /// </summary>
    public static class UIWindowFlowSelfTest
    {
        private static readonly List<string> Pass = new List<string>();
        private static readonly List<string> Fail = new List<string>();
        private const int DynamicWindowCount = 145;

        [MenuItem("Nova/AI/Self-Test UI Window Flow", false, 223)]
        public static void RunAll()
        {
            Pass.Clear();
            Fail.Clear();

            UIManager ui = null;
            var state = "scene-a";
            Camera camera = null;

            try
            {
                UIRoot.Initialize();
                TestRootLayerCacheRehydration();
                ui = new UIManager(new AssetService(new UIFlowImmediateNullAssetProvider()), new EventBus(), () => state);
                RegisterWindows(ui);

                TestSortingCapacityConfiguration();
                TestSortingAndCanvas(ui);
                TestWindowMatrix(ui);
                TestShowHideAndCallbacks(ui);
                TestLifecycleHooks(ui);
                TestCachedLifecycleHooks(ui);
                TestLoadTerminationLifecycle(ui);
                TestRelations(ui, () => state, value => state = value);
                TestFullscreenVisibility(ui);
                TestAttachedCloseAndRelationCycles(ui);
                TestRenderCameraConfiguration(ui, out camera);
                TestCloseWhileLoadingThenReopen(ui);
            }
            catch (Exception ex)
            {
                Fail.Add("exception: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try { ui?.CloseAll(); Pump(ui, 8); } catch { }
                try { ui?.Dispose(); } catch { }
                if (camera != null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(camera.gameObject);
                    else UnityEngine.Object.DestroyImmediate(camera.gameObject);
                }

                try { UIRoot.Instance.ConfigureRendering(RenderMode.ScreenSpaceOverlay); } catch { }
            }

            Report();
        }

        private static void TestRootLayerCacheRehydration()
        {
            var root = UIRoot.Instance;
            var layersField = typeof(UIRoot).GetField("_layers", BindingFlags.Instance | BindingFlags.NonPublic);
            var instanceField = typeof(UIRoot).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
            var layers = root != null && layersField != null
                ? layersField.GetValue(root) as Dictionary<UILayer, Transform> : null;

            if (root == null || layers == null || instanceField == null)
            {
                Check("root.layer_cache_rehydrated", false, "无法模拟域重载后的 UIRoot 缓存状态");
                return;
            }

            // Unity 域重载会保留场景对象，但静态引用和运行时 Dictionary 会重建。
            layers.Clear();
            instanceField.SetValue(null, null);
            UIRoot.Initialize();

            var ready = true;
            try
            {
                foreach (UILayer layer in Enum.GetValues(typeof(UILayer)))
                    if (UIRoot.Instance.GetLayer(layer) == null) ready = false;
            }
            catch (Exception)
            {
                ready = false;
            }

            Check("root.layer_cache_rehydrated", ready,
                "场景中已有 UI 层节点时，域重载后未恢复运行时层缓存");
        }

        private static void RegisterWindows(UIManager ui)
        {
            ui.Register<UIFlowSortA>();
            ui.Register<UIFlowSortB>();
            ui.Register<UIFlowAttached>();
            ui.Register<UIFlowTarget>();
            ui.Register<UIFlowRelationA>();
            ui.Register<UIFlowRelationB>();
            ui.Register<UIFlowFullscreen>();
            ui.Register<UIFlowCycleA>();
            ui.Register<UIFlowCycleB>();
            ui.Register<UIFlowRace>();
            ui.Register<UIFlowScene>();
            ui.Register<UIFlowSceneUI>();
            ui.Register<UIFlowTestModule>();
            ui.Register<UIFlowTestTop>();
            ui.Register<UIFlowTestChild>();
            ui.Register<UIFlowTestGrandchild>();
            ui.Register<UIFlowTestCrossLayerChild>();
            ui.Register<UIFlowLifecycle>();
            ui.Register<UIFlowCachedLifecycle>();
            ui.Register<UIFlowMissingPrefab>();
            ui.Register<UIFlowFailedLoad>();
            ui.Register<UIFlowCanceledLoad>();

            // Dynamic registrations exercise the overflow path beyond the 50
            // reserved main-window slots without requiring dozens of concrete
            // window classes. They still use the same UIWindowBase rule path.
            for (var i = 0; i < DynamicWindowCount; i++)
                ui.Register("ui_flow_dynamic_" + i, typeof(UIFlowDynamic));

            ui.RegisterRelation(UIFlowRelationA.Module, new UIWindowRelation(closeOnShow: new[] { UIFlowTarget.Module }));
            ui.RegisterRelation(UIFlowRelationB.Module, new UIWindowRelation(closeOnShow: new[] { UIFlowTarget.Module }));
            ui.RegisterRelation(UIFlowSortA.Module, new UIWindowRelation(attachChildren: new[] { UIFlowAttached.Module }));
            ui.RegisterRelation(UIFlowCycleA.Module, new UIWindowRelation(closeChildren: new[] { UIFlowCycleB.Module }));
            ui.RegisterRelation(UIFlowCycleB.Module, new UIWindowRelation(closeChildren: new[] { UIFlowCycleA.Module }));
            ui.RegisterRelation(UIFlowTestModule.Module,
                new UIWindowRelation(attachChildren: new[]
                {
                    UIFlowTestChild.Module,
                    UIFlowTestCrossLayerChild.Module,
                }));
            ui.RegisterRelation(UIFlowTestChild.Module,
                new UIWindowRelation(attachChildren: new[] { UIFlowTestGrandchild.Module }));
        }

        /// <summary>
        /// Test matrix for the bottom-level sorting contract. Every window only
        /// declares its layer and relation. No test window computes a sorting
        /// value itself.
        /// </summary>
        private static void TestWindowMatrix(UIManager ui)
        {
            ui.Open(UIFlowScene.Module);
            ui.Open(UIFlowSceneUI.Module);
            ui.Open(UIFlowTestModule.Module);
            ui.Open(UIFlowTestTop.Module);
            ui.Open(UIFlowTestChild.Module, new OpenArgs
            {
                Attached = true,
                ParentModule = UIFlowTestModule.Module,
            });
            ui.Open(UIFlowTestGrandchild.Module, new OpenArgs
            {
                Attached = true,
                ParentModule = UIFlowTestChild.Module,
            });
            ui.Open(UIFlowTestCrossLayerChild.Module, new OpenArgs
            {
                Attached = true,
                ParentModule = UIFlowTestModule.Module,
            });

            for (var i = 0; i < DynamicWindowCount; i++)
                ui.Open("ui_flow_dynamic_" + i);

            Pump(ui, 12);

            var all = new List<UIWindowBase>();
            var names = new List<string>
            {
                UIFlowScene.Module,
                UIFlowSceneUI.Module,
                UIFlowTestModule.Module,
                UIFlowTestTop.Module,
                UIFlowTestChild.Module,
                UIFlowTestGrandchild.Module,
                UIFlowTestCrossLayerChild.Module,
            };
            for (var i = 0; i < DynamicWindowCount; i++) names.Add("ui_flow_dynamic_" + i);

            var allLoaded = true;
            foreach (var name in names)
            {
                var window = ui.GetWindow(name);
                allLoaded &= window != null && window.IsAlive;
                if (window != null) all.Add(window);
            }

            Check("matrixTest.matrix_all_windows_loaded", allLoaded,
                "Test 排序矩阵中有窗口未完成加载");

            var sortingSnapshots = ui.GetSortingSnapshots();
            var snapshotsPrepared = sortingSnapshots.Count == all.Count;
            var snapshotOrdersMatch = true;
            for (var i = 0; i < sortingSnapshots.Count; i++)
            {
                var snapshot = sortingSnapshots[i];
                snapshotsPrepared &= snapshot.Prepared && snapshot.CanvasTargetCount > 0 &&
                    snapshot.IsNativeRangeSafe &&
                    snapshot.MinimumNativeOrder >= UILayerConfig.MinWindowNativeSortingOrder &&
                    snapshot.MaximumNativeOrder <= UILayerConfig.MaxNativeSortingOrder;
                var window = ui.GetWindow(snapshot.ModuleName);
                if (window == null || window.SortingOrder != snapshot.Order)
                    snapshotOrdersMatch = false;
            }
            Check("matrixTest.matrix_sorting_snapshots", snapshotsPrepared,
                $"Test 窗口未全部完成底层排序目标准备，snapshots={sortingSnapshots.Count}, windows={all.Count}");
            Check("matrixTest.matrix_snapshot_orders", snapshotOrdersMatch,
                "排序诊断快照与窗口实际排序值不一致");

            var orders = new HashSet<int>();
            var rangeSafe = true;
            var nativeRangeSafe = true;
            foreach (var window in all)
            {
                rangeSafe &= window.SortingOrder >= 0;
                var rootCanvas = window.Root != null ? window.Root.GetComponent<Canvas>() : null;
                nativeRangeSafe &= rootCanvas != null &&
                    rootCanvas.sortingOrder >= UILayerConfig.MinWindowNativeSortingOrder &&
                    rootCanvas.sortingOrder <= UILayerConfig.MaxNativeSortingOrder;
                if (!orders.Add(window.SortingOrder))
                    Check("matrixTest.matrix_unique_order", false,
                        "Test 窗口存在重复 sortingOrder=" + window.SortingOrder);
            }
            Check("matrixTest.matrix_unique_order", orders.Count == all.Count,
                $"Test 窗口排序值应唯一，windows={all.Count}, orders={orders.Count}");
            Check("matrixTest.matrix_logical_order", rangeSafe,
                "Test 窗口的逻辑排序值异常");
            Check("matrixTest.matrix_native_range", nativeRangeSafe,
                "Test 窗口 Canvas 未映射到高于 UIRoot 且处于 signed-short 范围的原生排序值");

            var scene = ui.GetWindow(UIFlowScene.Module);
            var sceneUi = ui.GetWindow(UIFlowSceneUI.Module);
            var module = ui.GetWindow(UIFlowTestModule.Module);
            var top = ui.GetWindow(UIFlowTestTop.Module);
            var child = ui.GetWindow(UIFlowTestChild.Module);
            var grandchild = ui.GetWindow(UIFlowTestGrandchild.Module);
            var crossLayerChild = ui.GetWindow(UIFlowTestCrossLayerChild.Module);

            Check("matrixTest.layer.scene_anchor", scene != null &&
                scene.SortingOrder == UILayerConfig.SortingOrder(UILayer.Scene, 0),
                "Scene 窗口未使用底层统一层级锚点");
            Check("matrixTest.layer.scene_ui_anchor", sceneUi != null &&
                sceneUi.SortingOrder >= UILayerConfig.SortingOrder(UILayer.SceneUI, 0),
                "SceneUI 窗口未进入 SceneUI 层排序区间");
            Check("matrixTest.layer.top_anchor", top != null &&
                top.SortingOrder >= UILayerConfig.SortingOrder(UILayer.Top, 0),
                "Top 窗口未进入 Top 层排序区间");
            Check("matrixTest.attached.child_interval", module != null && child != null &&
                child.SortingOrder - module.SortingOrder == UILayerConfig.OrderInterval,
                "一级附属窗口未按统一间隔排序");
            Check("matrixTest.attached.grandchild_interval", module != null && grandchild != null &&
                grandchild.SortingOrder - module.SortingOrder == 2 * UILayerConfig.OrderInterval,
                "二级附属窗口未递归跟随父窗口排序");
            Check("matrixTest.attached.cross_layer", module != null && crossLayerChild != null &&
                crossLayerChild.SortingOrder > module.SortingOrder,
                "跨层附属窗口未跟随父窗口排序");

            var dynamicFirst = ui.GetWindow("ui_flow_dynamic_0") as UIFlowDynamic;
            var dynamicLast = ui.GetWindow("ui_flow_dynamic_" + (DynamicWindowCount - 1)) as UIFlowDynamic;
            Check("matrixTest.dynamic_overflow", dynamicFirst != null && dynamicLast != null &&
                dynamicLast.SortingOrder > UILayerConfig.SortingOrder(UILayer.Module,
                    UILayerConfig.MaxWindowsPerLayer - 1),
                "超过 50 个主窗口后未触发动态扩槽");

            var dynamicFirstCanvas = dynamicFirst != null && dynamicFirst.Root != null
                ? dynamicFirst.Root.GetComponent<Canvas>() : null;
            var dynamicLastCanvas = dynamicLast != null && dynamicLast.Root != null
                ? dynamicLast.Root.GetComponent<Canvas>() : null;
            Check("matrixTest.native_order_mapping_above_short_range",
                dynamicLast != null && dynamicLast.SortingOrder > UILayerConfig.MaxNativeSortingOrder &&
                dynamicFirstCanvas != null && dynamicLastCanvas != null &&
                dynamicFirst.LogicalCustomSortingOrder == dynamicFirst.SortingOrder + 9 &&
                dynamicLast.LogicalCustomSortingOrder == dynamicLast.SortingOrder + 9 &&
                dynamicLast.NativeCustomSortingOrder == dynamicLast.GetSortingSnapshot().MaximumNativeOrder &&
                dynamicFirstCanvas.sortingOrder >= UILayerConfig.MinWindowNativeSortingOrder &&
                dynamicLastCanvas.sortingOrder > dynamicFirstCanvas.sortingOrder &&
                dynamicLastCanvas.sortingOrder <= UILayerConfig.MaxNativeSortingOrder,
                "逻辑排序超过 signed-short 后未保持窗口顺序、旧自定义目标语义或原生目标映射");

            // Keep this test isolated from the following lifecycle and relation
            // checks. CloseAll also exercises the common teardown path.
            ui.CloseAll();
            Pump(ui, 12);
            Check("matrixTest.matrix_close_all", ui.LiveWindowCount == 0,
                "Test 矩阵关闭后仍有存活窗口");
        }

        private static void TestSortingAndCanvas(UIManager ui)
        {
            ui.Open(UIFlowSortA.Module);
            ui.Open(UIFlowSortB.Module);
            ui.Open(UIFlowAttached.Module, new OpenArgs
            {
                Attached = true,
                ParentModule = UIFlowSortA.Module,
            });
            Pump(ui, 8);

            var a = ui.GetWindow(UIFlowSortA.Module);
            var b = ui.GetWindow(UIFlowSortB.Module);
            var child = ui.GetWindow(UIFlowAttached.Module);
            Check("sort.windows_loaded", a != null && b != null && child != null, "排序测试窗口未全部加载");

            if (a != null && b != null && child != null)
            {
                Check("sort.main_slot_stride", b.SortingOrder - a.SortingOrder == UILayerConfig.WindowOrderStride,
                    $"主窗口间距应为 {UILayerConfig.WindowOrderStride}，实际 {b.SortingOrder - a.SortingOrder}");
                Check("sort.attached_interval", child.SortingOrder - a.SortingOrder == UILayerConfig.OrderInterval,
                    $"附属窗口间距应为 {UILayerConfig.OrderInterval}，实际 {child.SortingOrder - a.SortingOrder}");
                Check("sort.no_collision", a.SortingOrder != b.SortingOrder && a.SortingOrder != child.SortingOrder &&
                    b.SortingOrder != child.SortingOrder, "主窗口与附属窗口 sortingOrder 冲突");

                var rootCanvas = a.Root.GetComponent<Canvas>();
                var rootRaycaster = a.Root.GetComponent<GraphicRaycaster>();
                var nestedCanvas = a.Root.transform.Find("NestedCanvas")?.GetComponent<Canvas>();
                var sortedNestedCanvas = a.Root.transform.Find("SortedNestedCanvas")?.GetComponent<Canvas>();
                var sortedNestedRaycaster = sortedNestedCanvas != null
                    ? sortedNestedCanvas.GetComponent<GraphicRaycaster>() : null;
                var sortingGroup = a.Root.GetComponent<SortingGroup>();
                Check("sort.root_canvas", rootCanvas != null && rootCanvas.sortingOrder == a.SortingOrder,
                    "根 Canvas 未跟随窗口 sortingOrder");
                Check("input.root_raycaster", rootRaycaster != null && rootRaycaster.enabled,
                    "独立窗口 Canvas 缺少可用 GraphicRaycaster");
                Check("input.sorted_nested_raycaster", sortedNestedCanvas != null &&
                    sortedNestedCanvas.overrideSorting && sortedNestedRaycaster != null,
                    $"独立排序子 Canvas 状态异常，exists={sortedNestedCanvas != null}, override={sortedNestedCanvas != null && sortedNestedCanvas.overrideSorting}, raycaster={sortedNestedRaycaster != null}");
                Check("sort.nested_canvas_inherits", nestedCanvas != null &&
                    !nestedCanvas.overrideSorting && nestedCanvas.sortingOrder == a.SortingOrder,
                    $"普通子 Canvas 应继承根排序，root={a.SortingOrder}, child={(nestedCanvas != null ? nestedCanvas.sortingOrder : -999)}");
                Check("sort.sorting_group_offset", sortingGroup != null &&
                    sortingGroup.sortingOrder == a.SortingOrder + 7, "SortingGroup 的预制体偏移未跟随窗口更新");
            }

            ui.Close(UIFlowSortA.Module);
            ui.Close(UIFlowSortB.Module);
            ui.Close(UIFlowAttached.Module);
            Pump(ui, 8);
        }

        private static void TestSortingCapacityConfiguration()
        {
            var layers = (UILayer[])Enum.GetValues(typeof(UILayer));
            Array.Sort(layers, (a, b) => UILayerConfig.LayerRank(a).CompareTo(UILayerConfig.LayerRank(b)));

            Check("sort.capacity_50_per_layer", UILayerConfig.MaxWindowsPerLayer == 50,
                $"每层主窗口预留容量应为 50，实际 {UILayerConfig.MaxWindowsPerLayer}");
            Check("sort.layer_range", UILayerConfig.LayerOrderRange == 7500,
                $"每层排序区间应为 7,500，实际 {UILayerConfig.LayerOrderRange}");
            Check("sort.first_anchor_compatibility", UILayerConfig.SortingOrder(UILayer.Scene, 0) == 30,
                $"Scene 首窗应从 30 开始，实际 {UILayerConfig.SortingOrder(UILayer.Scene, 0)}");

            for (var i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                var expectedStart = 30 + i * UILayerConfig.LayerOrderRange;
                Check("sort.layer_anchor." + layer, UILayerConfig.SortingOrder(layer, 0) == expectedStart,
                    $"{layer} 层锚点错误，期望 {expectedStart}，实际 {UILayerConfig.SortingOrder(layer, 0)}");

                var lastReserved = UILayerConfig.SortingOrder(layer, UILayerConfig.MaxWindowsPerLayer - 1);
                Check("sort.layer_last_reserved_slot." + layer,
                    lastReserved == expectedStart + (UILayerConfig.MaxWindowsPerLayer - 1) * UILayerConfig.WindowOrderStride,
                    $"{layer} 层末尾预留槽错误，实际 {lastReserved}");
            }

            Check("sort.reserved_index_clamped",
                UILayerConfig.SortingOrder(UILayer.Scene, UILayerConfig.MaxWindowsPerLayer) ==
                UILayerConfig.SortingOrder(UILayer.Scene, UILayerConfig.MaxWindowsPerLayer - 1),
                "超过预留区的基准槽应由 UIManager 动态顺延，而不应越入下一层的固定区间");

            var topLastReserved = UILayerConfig.SortingOrder(UILayer.Top, UILayerConfig.MaxWindowsPerLayer - 1);
            var topLastAttached = topLastReserved + (UILayerConfig.AttachedSlotsPerWindow - 1) * UILayerConfig.OrderInterval;
            Check("sort.native_order_range", topLastAttached <= UILayerConfig.MaxNativeSortingOrder,
                $"Top 层常规预留范围必须处于 Unity signed-short 上限内，末值 {topLastAttached}");
        }

        private static void TestShowHideAndCallbacks(UIManager ui)
        {
            var shown = 0;
            var hidden = 0;
            ui.ShowModule(UIFlowTarget.Module, _ => shown++, _ => hidden++);
            Pump(ui, 8);
            Check("callback.show_once", shown == 1, $"ShowModule 回调应触发一次，实际 {shown}");

            ui.HideModule(UIFlowTarget.Module);
            Check("hide.keeps_requested", ui.IsModuleShown(UIFlowTarget.Module), "HideModule 不应清除管理器打开状态");
            Check("hide.not_visible", !ui.IsUIVisible(UIFlowTarget.Module), "HideModule 后窗口仍可见");
            var targetCanvasGroup = ui.GetWindow(UIFlowTarget.Module)?.Root.GetComponent<CanvasGroup>();
            Check("hide.canvas_group", targetCanvasGroup != null && targetCanvasGroup.alpha == 0f &&
                !targetCanvasGroup.interactable && !targetCanvasGroup.blocksRaycasts,
                "隐藏窗口未同步 CanvasGroup 绘制与射线状态");

            ui.ShowModule(UIFlowTarget.Module, _ => shown++, _ => hidden++);
            Pump(ui, 8);
            Check("show_hide_show", ui.IsUIVisible(UIFlowTarget.Module) && shown == 2,
                "HideModule 后再次 ShowModule 未恢复可见或回调次数错误");
            Check("show.canvas_group", targetCanvasGroup != null && targetCanvasGroup.alpha == 1f &&
                targetCanvasGroup.interactable && targetCanvasGroup.blocksRaycasts,
                "显示窗口未恢复 CanvasGroup 绘制与射线状态");

            ui.UnloadModule(UIFlowTarget.Module);
            Pump(ui, 8);
            ui.UnloadModule(UIFlowTarget.Module);
            Pump(ui, 2);
            Check("callback.hide_once", hidden == 1, $"UnloadModule 回调应触发一次，实际 {hidden}");
            Check("unload.removes_instance", !ui.IsAlive(UIFlowTarget.Module), "UnloadModule 后实例仍存活");
        }

        private static void TestLifecycleHooks(UIManager ui)
        {
            UIFlowLifecycle.Reset();

            ui.Open(UIFlowLifecycle.Module, new OpenArgs { Payload = "first" });
            Pump(ui, 8);

            Check("lifecycle.create_once", UIFlowLifecycle.CreateCount == 1,
                $"OnCreate 应只执行一次，实际 {UIFlowLifecycle.CreateCount}");
            Check("lifecycle.init_compat", UIFlowLifecycle.InitCount == 1 && UIFlowLifecycle.OnInitCount == 1,
                $"Init/OnInit 兼容调用次数错误，Init={UIFlowLifecycle.InitCount}, OnInit={UIFlowLifecycle.OnInitCount}");
            Check("lifecycle.first_update", UIFlowLifecycle.UpdateCount == 1,
                $"首次显示应执行一次 UpdateUI，实际 {UIFlowLifecycle.UpdateCount}");
            Check("lifecycle.first_show", UIFlowLifecycle.ShowCount == 1,
                $"首次显示应执行一次 OnShow，实际 {UIFlowLifecycle.ShowCount}");

            // 已显示窗口再次 Open 只刷新数据，不重复创建或 OnShow。
            ui.Open(UIFlowLifecycle.Module, new OpenArgs { Payload = "second" });
            Pump(ui, 4);
            Check("lifecycle.reopen_update", UIFlowLifecycle.UpdateCount == 2 &&
                UIFlowLifecycle.CreateCount == 1 && UIFlowLifecycle.ShowCount == 1,
                $"重复打开的生命周期错误，create={UIFlowLifecycle.CreateCount}, update={UIFlowLifecycle.UpdateCount}, show={UIFlowLifecycle.ShowCount}");

            ui.HideModule(UIFlowLifecycle.Module);
            Check("lifecycle.hide", UIFlowLifecycle.HideCount == 1,
                $"HideModule 应执行一次 OnHide，实际 {UIFlowLifecycle.HideCount}");
            Check("lifecycle.close_before_dispose", UIFlowLifecycle.CloseCount == 0,
                $"HideModule 不应执行 OnClose，实际 {UIFlowLifecycle.CloseCount}");

            ui.ShowModuleImmediate(UIFlowLifecycle.Module);
            Pump(ui, 4);
            Check("lifecycle.show_after_hide", UIFlowLifecycle.UpdateCount == 3 &&
                UIFlowLifecycle.ShowCount == 2,
                $"隐藏后再次显示未刷新，update={UIFlowLifecycle.UpdateCount}, show={UIFlowLifecycle.ShowCount}");

            var instance = ui.GetWindow(UIFlowLifecycle.Module);
            ui.Close(UIFlowLifecycle.Module);
            Pump(ui, 6);
            instance?.Dispose();
            Check("lifecycle.close_once", UIFlowLifecycle.CloseCount == 1 &&
                UIFlowLifecycle.DisposeCount == 1,
                $"Close/Dispose 应各执行一次，close={UIFlowLifecycle.CloseCount}, dispose={UIFlowLifecycle.DisposeCount}");
        }

        private static void TestCachedLifecycleHooks(UIManager ui)
        {
            UIFlowCachedLifecycle.Reset();

            ui.Open(UIFlowCachedLifecycle.Module);
            Pump(ui, 8);
            var firstInstance = ui.GetWindow(UIFlowCachedLifecycle.Module);

            ui.Close(UIFlowCachedLifecycle.Module);
            Pump(ui, 6);
            Check("lifecycle.cache_close_hook", UIFlowCachedLifecycle.CloseCount == 1 &&
                UIFlowCachedLifecycle.DisposeCount == 0,
                $"缓存关闭应调用 OnClose 并保留实例，close={UIFlowCachedLifecycle.CloseCount}, dispose={UIFlowCachedLifecycle.DisposeCount}");

            ui.Open(UIFlowCachedLifecycle.Module);
            Pump(ui, 8);
            var reusedInstance = ui.GetWindow(UIFlowCachedLifecycle.Module);
            Check("lifecycle.cache_reuses_instance", firstInstance != null &&
                ReferenceEquals(firstInstance, reusedInstance) && UIFlowCachedLifecycle.CreateCount == 1,
                "缓存窗口重新打开应复用原实例且不重复 OnCreate");

            ui.Close(UIFlowCachedLifecycle.Module);
            Pump(ui, 6);
            Check("lifecycle.cache_close_each_cycle", UIFlowCachedLifecycle.CloseCount == 2 &&
                UIFlowCachedLifecycle.DisposeCount == 0,
                $"缓存窗口第二次关闭应再触发 OnClose，close={UIFlowCachedLifecycle.CloseCount}, dispose={UIFlowCachedLifecycle.DisposeCount}");

            ui.ClearCache();
            Check("lifecycle.cache_dispose_no_duplicate_close", UIFlowCachedLifecycle.CloseCount == 2 &&
                UIFlowCachedLifecycle.DisposeCount == 1,
                $"最终清缓存不应重复 OnClose，close={UIFlowCachedLifecycle.CloseCount}, dispose={UIFlowCachedLifecycle.DisposeCount}");
        }

        private static void TestLoadTerminationLifecycle(UIManager ui)
        {
            UIFlowLoadTermination.Reset();
            ui.Open(UIFlowMissingPrefab.Module);
            Pump(ui, 12);
            Check("lifecycle.missing_prefab_no_close", UIFlowLoadTermination.CloseCount == 0 &&
                UIFlowLoadTermination.DisposeCount == 1,
                $"Prefab 缺失应只 Dispose，不触发 OnClose，close={UIFlowLoadTermination.CloseCount}, dispose={UIFlowLoadTermination.DisposeCount}");

            UIFlowLoadTermination.Reset();
            ui.Open(UIFlowFailedLoad.Module);
            Pump(ui, 12);
            Check("lifecycle.load_exception_no_close", UIFlowLoadTermination.CloseCount == 0 &&
                UIFlowLoadTermination.DisposeCount == 1,
                $"加载异常应只 Dispose，不触发 OnClose，close={UIFlowLoadTermination.CloseCount}, dispose={UIFlowLoadTermination.DisposeCount}");

            UIFlowLoadTermination.Reset();
            UIFlowCanceledLoad.Reset();
            ui.Open(UIFlowCanceledLoad.Module);
            for (var i = 0; i < 40 && !ui.IsUIVisible(UIFlowCanceledLoad.Module); i++) Pump(ui, 1);
            Check("lifecycle.ordinary_cancel_no_close", UIFlowCanceledLoad.LoadCount >= 2 &&
                UIFlowLoadTermination.CloseCount == 0 && UIFlowLoadTermination.DisposeCount == 1,
                $"无 Close 意图的取消重试不应触发 OnClose，loads={UIFlowCanceledLoad.LoadCount}, close={UIFlowLoadTermination.CloseCount}, dispose={UIFlowLoadTermination.DisposeCount}");
            ui.Close(UIFlowCanceledLoad.Module);
            Pump(ui, 8);
        }

        private static void TestRelations(UIManager ui, Func<string> getState, Action<string> setState)
        {
            ui.Open(UIFlowTarget.Module);
            Pump(ui, 8);
            ui.Open(UIFlowRelationA.Module);
            Pump(ui, 8);
            ui.Open(UIFlowRelationB.Module);
            Pump(ui, 8);
            Check("relation.multi_source_hidden", !ui.IsUIVisible(UIFlowTarget.Module),
                "两个来源打开后互斥目标应保持隐藏");

            ui.Close(UIFlowRelationA.Module);
            Pump(ui, 8);
            Check("relation.first_close_keeps_hidden", !ui.IsUIVisible(UIFlowTarget.Module),
                "关闭一个来源时不应解除另一个来源的压制");
            ui.Close(UIFlowRelationB.Module);
            Pump(ui, 8);
            Check("relation.last_close_restores", ui.IsUIVisible(UIFlowTarget.Module),
                "最后一个来源关闭后应恢复目标");

            ui.Close(UIFlowRelationA.Module);
            ui.Close(UIFlowTarget.Module);
            Pump(ui, 8);
            setState("scene-a");
            ui.Open(UIFlowRelationA.Module);
            Pump(ui, 8);
            ui.Open(UIFlowTarget.Module);
            Pump(ui, 8);
            Check("relation.late_target_suppressed", !ui.IsUIVisible(UIFlowTarget.Module),
                "来源窗口已打开时新建目标应继承互斥压制");
            ui.Close(UIFlowRelationA.Module);
            Pump(ui, 8);
            Check("relation.late_target_restored", ui.IsUIVisible(UIFlowTarget.Module),
                "延后创建的目标关闭来源后应恢复");

            ui.Close(UIFlowRelationA.Module);
            ui.Close(UIFlowTarget.Module);
            Pump(ui, 8);
            setState("scene-a");
            ui.Open(UIFlowTarget.Module);
            Pump(ui, 8);
            ui.Open(UIFlowRelationA.Module);
            Pump(ui, 8);
            setState("scene-b");
            ui.Close(UIFlowRelationA.Module);
            Pump(ui, 8);
            Check("relation.state_guard", !ui.IsUIVisible(UIFlowTarget.Module),
                "游戏状态已变化时不应自动恢复旧场景窗口");
            setState("scene-b");
            ui.Open(UIFlowTarget.Module);
            Pump(ui, 8);
            Check("relation.explicit_reopen", ui.IsUIVisible(UIFlowTarget.Module),
                "调用方显式打开应解除状态守卫留下的隐藏状态");
        }

        private static void TestFullscreenVisibility(UIManager ui)
        {
            ui.Open(UIFlowSortA.Module);
            Pump(ui, 8);
            var window = ui.GetWindow(UIFlowSortA.Module);
            if (window == null) return;

            var windowRect = window.Root.transform as RectTransform;
            if (windowRect == null)
            {
                Check("fullscreen.uses_distinct_hide_position", false, "测试窗口根节点缺少 RectTransform");
                return;
            }

            var originalPosition = new Vector2(15f, 25f);
            windowRect.anchoredPosition = originalPosition;
            ui.Open(UIFlowFullscreen.Module);
            Pump(ui, 8);
            var hiddenRect = window.Root.transform as RectTransform;
            var fullScreenWindow = ui.GetWindow(UIFlowFullscreen.Module);
            var fullScreenCanvas = fullScreenWindow != null ? fullScreenWindow.Root.GetComponent<Canvas>() : null;
            var fullScreenSortingGroup = fullScreenWindow != null
                ? fullScreenWindow.Root.GetComponent<SortingGroup>() : null;
            Check("sort.top_layer_high_order", fullScreenWindow != null &&
                fullScreenWindow.SortingOrder == UILayerConfig.SortingOrder(UILayer.Top, 0),
                $"Top 层窗口排序值错误，期望 {UILayerConfig.SortingOrder(UILayer.Top, 0)}，实际 {fullScreenWindow?.SortingOrder}");
            Check("sort.high_order_canvas_sync", fullScreenCanvas != null &&
                fullScreenCanvas.sortingOrder == fullScreenWindow.SortingOrder,
                $"Top 层 Canvas 未同步高排序值，actual={fullScreenCanvas?.sortingOrder}, window={fullScreenWindow?.SortingOrder}");
            Check("sort.high_order_group_sync", fullScreenSortingGroup != null &&
                fullScreenSortingGroup.sortingOrder == fullScreenWindow.SortingOrder + 7,
                $"Top 层 SortingGroup 未同步高排序值和局部偏移，actual={fullScreenSortingGroup?.sortingOrder}, window={fullScreenWindow?.SortingOrder}");
            Check("sort.high_order_native_range", fullScreenWindow != null &&
                fullScreenWindow.SortingOrder <= UILayerConfig.MaxNativeSortingOrder,
                $"Top 层排序值超过 Unity 安全范围，actual={fullScreenWindow?.SortingOrder}");
            Check("fullscreen.uses_distinct_hide_position",
                hiddenRect != null && Vector2.Distance(hiddenRect.anchoredPosition,
                    UILayerConfig.FullScreenHidePosition) < 0.01f,
                $"全屏压制未使用专用隐藏坐标，actual={hiddenRect?.anchoredPosition}, expected={UILayerConfig.FullScreenHidePosition}, " +
                $"fullscreenOrder={fullScreenWindow?.SortingOrder}, targetOrder={window.SortingOrder}, " +
                $"suppressed={ui.IsUIBlockBYFull(UIFlowSortA.Module)}, state={window.State}");

            ui.Close(UIFlowFullscreen.Module);
            Pump(ui, 8);
            Check("fullscreen.restores_position",
                Vector2.Distance(windowRect.anchoredPosition, originalPosition) < 0.01f,
                $"全屏关闭后窗口原位置未恢复，actual={windowRect.anchoredPosition}, expected={originalPosition}");

            ui.HideModule(UIFlowSortA.Module);
            ui.Open(UIFlowFullscreen.Module);
            Pump(ui, 8);
            ui.Close(UIFlowFullscreen.Module);
            Pump(ui, 8);
            Check("fullscreen.respects_manual_hide", !ui.IsUIVisible(UIFlowSortA.Module),
                "全屏关闭错误地覆盖了手动隐藏状态");

            ui.ShowModule(UIFlowSortA.Module);
            Pump(ui, 8);
            ui.Close(UIFlowSortA.Module);
            Pump(ui, 8);
        }

        private static void TestAttachedCloseAndRelationCycles(UIManager ui)
        {
            ui.Open(UIFlowSortA.Module);
            Pump(ui, 8);
            Check("attach.child_opened", ui.IsAlive(UIFlowAttached.Module), "AttachChildren 未打开附属窗口");
            ui.Close(UIFlowSortA.Module);
            Pump(ui, 8);
            Check("attach.child_closed_with_parent", !ui.IsAlive(UIFlowAttached.Module),
                "父窗口关闭后附属窗口仍存活");

            ui.Open(UIFlowCycleA.Module);
            ui.Open(UIFlowCycleB.Module);
            Pump(ui, 8);
            ui.Close(UIFlowCycleA.Module);
            Pump(ui, 8);
            Check("relation.cycle_safe", !ui.IsRequested(UIFlowCycleA.Module) && !ui.IsRequested(UIFlowCycleB.Module),
                "互相关联的关闭列表未安全收敛");
        }

        private static void TestRenderCameraConfiguration(UIManager ui, out Camera camera)
        {
            var cameraGo = new GameObject("[UIFlowSelfTestCamera]");
            camera = cameraGo.AddComponent<Camera>();
            UIRoot.Instance.ConfigureRendering(RenderMode.ScreenSpaceCamera, camera, 75f, 123f);
            var layerCanvas = UIRoot.Instance.GetLayer(UILayer.Module).GetComponent<Canvas>();
            Check("camera.mode_applied", layerCanvas.renderMode == RenderMode.ScreenSpaceCamera &&
                layerCanvas.worldCamera == camera && Mathf.Abs(camera.depth - 123f) < 0.01f,
                "UIRoot 未应用可配置的相机渲染模式或 depth");

            ui.Open(UIFlowSortB.Module);
            Pump(ui, 8);
            var windowCanvas = ui.GetWindow(UIFlowSortB.Module)?.Root.GetComponent<Canvas>();
            Check("camera.window_canvas_inherits", windowCanvas != null &&
                windowCanvas.renderMode == RenderMode.ScreenSpaceCamera && windowCanvas.worldCamera == camera,
                "窗口根 Canvas 未继承 UIRoot 相机配置");
            ui.Close(UIFlowSortB.Module);
            Pump(ui, 8);
        }

        private static void TestCloseWhileLoadingThenReopen(UIManager ui)
        {
            UIFlowRace.Reset();
            ui.Open(UIFlowRace.Module);
            ui.Tick(0.016f);
            var firstLoadWindow = ui.GetWindow(UIFlowRace.Module);
            Check("race.first_load_started", UIFlowRace.LoadCount == 1 && firstLoadWindow != null &&
                !firstLoadWindow.IsVisible && firstLoadWindow.State == UIWindowState.Loaded,
                $"异步竞态窗口未停在加载钩子中，loadCount={UIFlowRace.LoadCount}, state={firstLoadWindow?.State}");

            ui.Close(UIFlowRace.Module);
            ui.Tick(0.016f);
            ui.Open(UIFlowRace.Module);
            UIFlowRace.FirstLoadGate.TrySetResult(true);

            for (var i = 0; i < 60; i++)
            {
                Pump(ui, 1);
                if (UIFlowRace.LoadCount >= 2 && ui.IsUIVisible(UIFlowRace.Module)) break;
            }

            Check("race.cancelled_load_restarts", UIFlowRace.LoadCount >= 2 && ui.IsUIVisible(UIFlowRace.Module),
                $"关闭后快速重开未恢复加载，loadCount={UIFlowRace.LoadCount}, state={ui.GetWindow(UIFlowRace.Module)?.State}");
            Check("race.close_during_load_calls_close_once", UIFlowRace.CloseCount == 1 && UIFlowRace.DisposeCount == 1,
                $"加载中显式关闭应对被取消的实例执行一次 OnClose/OnDispose，close={UIFlowRace.CloseCount}, dispose={UIFlowRace.DisposeCount}");
            ui.Close(UIFlowRace.Module);
            Pump(ui, 8);
        }

        private static void Pump(UIManager ui, int frames)
        {
            if (ui == null) return;
            for (var i = 0; i < frames; i++) ui.Tick(0.016f);
        }

        private static void Check(string name, bool condition, string detail)
        {
            if (condition) Pass.Add(name);
            else Fail.Add(name + " — " + detail);
        }

        private static void Report()
        {
            var report = new StringBuilder();
            report.AppendLine("========== UI 窗口流程自测 ==========");
            report.AppendLine($"通过 {Pass.Count} 项，失败 {Fail.Count} 项");
            foreach (var item in Pass) report.AppendLine("  ✓ " + item);
            foreach (var item in Fail) report.AppendLine("  ✗ " + item);
            if (Fail.Count > 0) Debug.LogError("[UIWindowFlowSelfTest]\n" + report);
            else Debug.Log("[UIWindowFlowSelfTest]\n" + report);
        }
    }

    internal abstract class UIFlowTestWindow : UIWindowBase
    {
        public override UILayer Layer => UILayer.Module;
        protected override string PrefabPath => "test/ui-flow";
        protected override bool UsesPrefab => false;

        protected override void OnBuildRoot(GameObject root)
        {
        }
    }

    [UIWindow(UIFlowSortA.Module)]
    internal sealed class UIFlowSortA : UIFlowTestWindow
    {
        public const string Module = "ui_flow_sort_a";

        protected override void OnBuildRoot(GameObject root)
        {
            var group = root.AddComponent<SortingGroup>();
            group.sortingOrder = 7;
            var nested = new GameObject("NestedCanvas");
            nested.transform.SetParent(root.transform, false);
            var canvas = nested.AddComponent<Canvas>();
            canvas.sortingOrder = 12;

            var sortedNested = new GameObject("SortedNestedCanvas");
            sortedNested.transform.SetParent(root.transform, false);
            var sortedCanvas = sortedNested.AddComponent<Canvas>();
            sortedCanvas.overrideSorting = true;
            sortedCanvas.sortingOrder = 18;
        }
    }

    [UIWindow(UIFlowSortB.Module)]
    internal sealed class UIFlowSortB : UIFlowTestWindow
    {
        public const string Module = "ui_flow_sort_b";
    }

    [UIWindow(UIFlowAttached.Module)]
    internal sealed class UIFlowAttached : UIFlowTestWindow
    {
        public const string Module = "ui_flow_attached";
    }

    [UIWindow(UIFlowTarget.Module)]
    internal sealed class UIFlowTarget : UIFlowTestWindow
    {
        public const string Module = "ui_flow_target";
    }

    [UIWindow(UIFlowRelationA.Module)]
    internal sealed class UIFlowRelationA : UIFlowTestWindow
    {
        public const string Module = "ui_flow_relation_a";
    }

    [UIWindow(UIFlowRelationB.Module)]
    internal sealed class UIFlowRelationB : UIFlowTestWindow
    {
        public const string Module = "ui_flow_relation_b";
    }

    [UIWindow(UIFlowFullscreen.Module)]
    internal sealed class UIFlowFullscreen : UIFlowTestWindow
    {
        public const string Module = "ui_flow_fullscreen";
        public override UILayer Layer => UILayer.Top;
        public override bool IsFullScreen => true;

        protected override void OnBuildRoot(GameObject root)
        {
            var group = root.AddComponent<SortingGroup>();
            group.sortingOrder = 7;
        }
    }

    [UIWindow(UIFlowCycleA.Module)]
    internal sealed class UIFlowCycleA : UIFlowTestWindow
    {
        public const string Module = "ui_flow_cycle_a";
    }

    [UIWindow(UIFlowCycleB.Module)]
    internal sealed class UIFlowCycleB : UIFlowTestWindow
    {
        public const string Module = "ui_flow_cycle_b";
    }

    [UIWindow(UIFlowRace.Module)]
    internal sealed class UIFlowRace : UIFlowTestWindow
    {
        public const string Module = "ui_flow_race";
        public static int LoadCount { get; private set; }
        public static int CloseCount { get; private set; }
        public static int DisposeCount { get; private set; }
        public static UniTaskCompletionSource<bool> FirstLoadGate { get; private set; }

        public static void Reset()
        {
            LoadCount = 0;
            CloseCount = 0;
            DisposeCount = 0;
            FirstLoadGate = new UniTaskCompletionSource<bool>();
        }

        protected override async UniTask OnLoadAsync(System.Threading.CancellationToken ct)
        {
            LoadCount++;
            if (LoadCount == 1) await FirstLoadGate.Task;
        }

        protected override void OnClose() => CloseCount++;
        protected override void OnDispose() => DisposeCount++;
    }

    internal static class UIFlowLoadTermination
    {
        public static int CloseCount { get; private set; }
        public static int DisposeCount { get; private set; }

        public static void Reset()
        {
            CloseCount = 0;
            DisposeCount = 0;
        }

        public static void OnClose() => CloseCount++;
        public static void OnDispose() => DisposeCount++;
    }

    internal abstract class UIFlowLoadTerminationWindow : UIFlowTestWindow
    {
        protected override void OnClose() => UIFlowLoadTermination.OnClose();
        protected override void OnDispose() => UIFlowLoadTermination.OnDispose();
    }

    [UIWindow(UIFlowMissingPrefab.Module)]
    internal sealed class UIFlowMissingPrefab : UIFlowLoadTerminationWindow
    {
        public const string Module = "ui_flow_missing_prefab";
        protected override string PrefabPath => "missing/ui-flow";
        protected override bool UsesPrefab => true;
    }

    [UIWindow(UIFlowFailedLoad.Module)]
    internal sealed class UIFlowFailedLoad : UIFlowLoadTerminationWindow
    {
        public const string Module = "ui_flow_failed_load";

        protected override UniTask OnLoadAsync(System.Threading.CancellationToken ct)
        {
            throw new InvalidOperationException("intentional UI flow load failure");
        }
    }

    [UIWindow(UIFlowCanceledLoad.Module)]
    internal sealed class UIFlowCanceledLoad : UIFlowLoadTerminationWindow
    {
        public const string Module = "ui_flow_canceled_load";
        public static int LoadCount { get; private set; }

        public static void Reset() => LoadCount = 0;

        protected override UniTask OnLoadAsync(System.Threading.CancellationToken ct)
        {
            LoadCount++;
            if (LoadCount == 1) throw new OperationCanceledException();
            return UniTask.CompletedTask;
        }
    }

    internal sealed class UIFlowImmediateNullAssetProvider : IAssetProvider
    {
        public UniTask<UnityEngine.Object> LoadAsync(string key, Type assetType,
            System.Threading.CancellationToken ct)
            => UniTask.FromResult<UnityEngine.Object>(null);

        public void Unload(string key) { }
    }

    [UIWindow(UIFlowLifecycle.Module)]
    internal sealed class UIFlowLifecycle : UIFlowTestWindow
    {
        public const string Module = "ui_flow_lifecycle";

        public static int CreateCount { get; private set; }
        public static int InitCount { get; private set; }
        public static int OnInitCount { get; private set; }
        public static int UpdateCount { get; private set; }
        public static int ShowCount { get; private set; }
        public static int HideCount { get; private set; }
        public static int CloseCount { get; private set; }
        public static int DisposeCount { get; private set; }

        public static void Reset()
        {
            CreateCount = 0;
            InitCount = 0;
            OnInitCount = 0;
            UpdateCount = 0;
            ShowCount = 0;
            HideCount = 0;
            CloseCount = 0;
            DisposeCount = 0;
        }

        protected override void OnCreate() => CreateCount++;

        protected override void Init()
        {
            InitCount++;
            base.Init();
        }

        protected override void OnInit() => OnInitCount++;

        protected override void UpdateUI() => UpdateCount++;

        protected override void OnShow() => ShowCount++;

        protected override void OnHide() => HideCount++;

        protected override void OnClose() => CloseCount++;

        protected override void OnDispose() => DisposeCount++;
    }

    [UIWindow(UIFlowCachedLifecycle.Module)]
    internal sealed class UIFlowCachedLifecycle : UIFlowTestWindow
    {
        public const string Module = "ui_flow_cached_lifecycle";
        public override bool IsCached => true;

        public static int CreateCount { get; private set; }
        public static int CloseCount { get; private set; }
        public static int DisposeCount { get; private set; }

        public static void Reset()
        {
            CreateCount = 0;
            CloseCount = 0;
            DisposeCount = 0;
        }

        protected override void OnCreate() => CreateCount++;
        protected override void OnClose() => CloseCount++;
        protected override void OnDispose() => DisposeCount++;
    }

    [UIWindow(UIFlowScene.Module)]
    internal sealed class UIFlowScene : UIFlowTestWindow
    {
        public const string Module = "ui_flow_scene";
        public override UILayer Layer => UILayer.Scene;
    }

    [UIWindow(UIFlowSceneUI.Module)]
    internal sealed class UIFlowSceneUI : UIFlowTestWindow
    {
        public const string Module = "ui_flow_scene_ui";
        public override UILayer Layer => UILayer.SceneUI;
    }

    [UIWindow(UIFlowTestModule.Module)]
    internal sealed class UIFlowTestModule : UIFlowTestWindow
    {
        public const string Module = "ui_flow_test_module";
        public override UILayer Layer => UILayer.Module;
    }

    [UIWindow(UIFlowTestTop.Module)]
    internal sealed class UIFlowTestTop : UIFlowTestWindow
    {
        public const string Module = "ui_flow_test_top";
        public override UILayer Layer => UILayer.Top;
    }

    [UIWindow(UIFlowTestChild.Module)]
    internal sealed class UIFlowTestChild : UIFlowTestWindow
    {
        public const string Module = "ui_flow_test_child";
        public override UILayer Layer => UILayer.Module;
    }

    [UIWindow(UIFlowTestGrandchild.Module)]
    internal sealed class UIFlowTestGrandchild : UIFlowTestWindow
    {
        public const string Module = "ui_flow_test_grandchild";
        public override UILayer Layer => UILayer.Module;
    }

    [UIWindow(UIFlowTestCrossLayerChild.Module)]
    internal sealed class UIFlowTestCrossLayerChild : UIFlowTestWindow
    {
        public const string Module = "ui_flow_test_cross_layer_child";
        public override UILayer Layer => UILayer.Top;
    }

    /// <summary>Reusable test type for registering many module keys.</summary>
    internal sealed class UIFlowDynamic : UIFlowTestWindow
    {
        public override UILayer Layer => UILayer.Module;

        public int LogicalCustomSortingOrder { get; private set; }
        public int NativeCustomSortingOrder { get; private set; }

        protected override void OnCreate()
        {
            RegisterWindowOrderTarget(value => LogicalCustomSortingOrder = value, 9);
            RegisterNativeWindowOrderTarget(value => NativeCustomSortingOrder = value, 11);
        }
    }
}
#endif
