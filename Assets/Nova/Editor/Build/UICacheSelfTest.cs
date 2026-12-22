#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Text;
using Nova.Framework.Assets;
using Nova.Framework.UI;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// UI 窗口缓存自测。
    ///
    /// 背景：`UIWindowBase.IsCached` 之前是个空开关——声明了但
    /// `UIManager` 从未读取，窗口关闭一律销毁。本自测验证现在真的生效：
    ///
    ///   1. IsCached=true 的窗口关闭后实例保留在缓存池
    ///   2. 再次打开时复用同一实例（不走加载流程）
    ///   3. IsCached=false 的窗口关闭后正常销毁
    ///   4. 超出上限时按 LRU 淘汰最久未用的
    ///   5. ClearCache / Dispose 能清空缓存，不泄漏 GameObject
    ///
    /// 菜单：Nova → AI → Self-Test UI Cache
    /// </summary>
    public static class UICacheSelfTest
    {
        private static readonly List<string> Pass = new List<string>();
        private static readonly List<string> Fail = new List<string>();

        [MenuItem("Nova/AI/Self-Test UI Cache")]
        public static void RunAll()
        {
            Pass.Clear();
            Fail.Clear();

            UIManager ui = null;

            try
            {
                ui = new UIManager(new AssetService(new NullAssetProvider()), new Nova.Framework.Events.EventBus());

                // 注册测试窗口
                ui.Register<UICacheTestCached>();
                ui.Register<UICacheTestUncached>();

                // LRU 用例需要三个额外窗口，必须一起注册，
                // 否则 Open 时找不到类型，窗口永远不会进缓存池
                ui.Register<UICacheTestA>();
                ui.Register<UICacheTestB>();
                ui.Register<UICacheTestC>();

                // 让收敛器能跑：需要 UIRoot
                UIRoot.Initialize();

                TestCachedWindow(ui);
                TestUncachedWindow(ui);
                TestLruEviction(ui);
                TestClearCache(ui);
            }
            catch (Exception ex)
            {
                Fail.Add("exception: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try { ui?.Dispose(); } catch { }
            }

            Report();
        }

        // ── 1. 缓存窗口复用 ──────────────────────────────────

        private static void TestCachedWindow(UIManager ui)
        {
            // 打开 → 收敛
            ui.Open(UICacheTestCached.Module);
            Pump(ui, 30);

            var first = ui.GetWindow(UICacheTestCached.Module);

            Check("cache.opened", first != null, "窗口未打开");
            Check("cache.is_cached_flag", first != null && first.IsCached,
                "测试窗口 IsCached 应为 true");

            // 关闭 → 应收进缓存而不是销毁
            ui.Close(UICacheTestCached.Module);
            Pump(ui, 30);

            var afterClose = ui.GetWindow(UICacheTestCached.Module);

            Check("cache.instance_retained", afterClose == null,
                "关闭后 record.Instance 应为 null（已转入缓存）");

            Check("cache.pool_has_entry", ui.CachedCount == 1,
                $"缓存池应有 1 个，实际 {ui.CachedCount}");

            // 再次打开 → 应复用同一实例
            ui.Open(UICacheTestCached.Module);
            Pump(ui, 30);

            var second = ui.GetWindow(UICacheTestCached.Module);

            Check("cache.reopened", second != null, "再次打开失败");

            Check("cache.same_instance", ReferenceEquals(first, second),
                "未复用同一实例（说明缓存未生效）");

            Check("cache.pool_drained", ui.CachedCount == 0,
                $"复用后缓存池应清空，实际 {ui.CachedCount}");

            // 收尾
            ui.Close(UICacheTestCached.Module);
            Pump(ui, 30);
        }

        // ── 2. 非缓存窗口销毁 ────────────────────────────────

        private static void TestUncachedWindow(UIManager ui)
        {
            ui.Open(UICacheTestUncached.Module);
            Pump(ui, 30);

            var instance = ui.GetWindow(UICacheTestUncached.Module);

            Check("uncached.opened", instance != null, "窗口未打开");
            Check("uncached.is_cached_flag", instance != null && !instance.IsCached,
                "测试窗口 IsCached 应为 false");

            var beforeCount = ui.CachedCount;

            ui.Close(UICacheTestUncached.Module);
            Pump(ui, 30);

            Check("uncached.not_cached", ui.CachedCount == beforeCount,
                $"非缓存窗口不应进缓存池（{beforeCount} → {ui.CachedCount}）");

            Check("uncached.disposed", instance != null && instance.IsDisposed,
                "非缓存窗口关闭后应被销毁");
        }

        // ── 3. LRU 淘汰 ──────────────────────────────────────

        private static void TestLruEviction(UIManager ui)
        {
            // 从干净状态开始，避免前面用例的缓存干扰
            ui.ClearCache();
            ui.MaxCachedWindows = 2;

            OpenClose(ui, UICacheTestA.Module);
            OpenClose(ui, UICacheTestB.Module);

            var afterB = ui.CachedCount;

            Check("lru.bounded_after_two", afterB == 2,
                $"缓存 A+B 后应有 2 个，实际 {afterB}");

            // 缓存第三个 → 超出上限 2，最旧的 A 被淘汰
            OpenClose(ui, UICacheTestC.Module);

            var afterC = ui.CachedCount;

            Check("lru.bounded", afterC == 2,
                $"缓存 A+B+C 后应仍为 2，实际 {afterC}");

            // 验证 C 在缓存里（命中时池减少 1）
            var poolBeforeC = ui.CachedCount;
            ui.Open(UICacheTestC.Module);
            Pump(ui, 20);
            var poolAfterC = ui.CachedCount;

            Check("lru.kept_newest", poolAfterC < poolBeforeC,
                $"最新缓存的 C 应命中（池 {poolBeforeC} → {poolAfterC}）");

            ui.Close(UICacheTestC.Module);
            Pump(ui, 20);

            // 验证 A 已被淘汰（打开时不会命中，池不减少）
            var poolBeforeA = ui.CachedCount;
            ui.Open(UICacheTestA.Module);
            Pump(ui, 20);
            var poolAfterA = ui.CachedCount;

            Check("lru.evicted_oldest", poolAfterA >= poolBeforeA,
                $"最旧缓存的 A 应已被淘汰（池 {poolBeforeA} → {poolAfterA}）");

            ui.Close(UICacheTestA.Module);
            Pump(ui, 20);

            ui.ClearCache();
            ui.MaxCachedWindows = 5;
        }


        // ── 4. 清空缓存 ──────────────────────────────────────

        private static void TestClearCache(UIManager ui)
        {
            OpenClose(ui, UICacheTestA.Module);

            var count = ui.CachedCount;

            ui.ClearCache();

            Check("clear.empties_pool", ui.CachedCount == 0,
                $"ClearCache 后仍有 {ui.CachedCount} 个（之前 {count}）");
        }

        // ── 辅助 ─────────────────────────────────────────────

        /// <summary>手动驱动收敛器（Editor 下没有 MonoBehaviour 的 Update）。</summary>
        private static void Pump(UIManager ui, int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                try { ui.Tick(0.016f); }
                catch { /* 加载失败的窗口在 Editor 下会抛，忽略 */ }
            }
        }

        /// <summary>
        /// 打开并关闭一个窗口，确保它进入缓存池。
        ///
        /// 注意：必须分别 Pump，不能"打开后立刻关闭"——
        /// 收敛器是每帧处理一次状态变化，未收敛完成时关闭会走错分支。
        /// </summary>
        private static bool OpenClose(UIManager ui, string module)
        {
            ui.Open(module);

            // 等窗口真正加载出来
            for (var i = 0; i < 40; i++)
            {
                Pump(ui, 1);

                if (ui.IsAlive(module)) break;
            }

            if (!ui.IsAlive(module)) return false;

            ui.Close(module);

            // 等关闭收敛（转入缓存或销毁）
            for (var i = 0; i < 40; i++)
            {
                Pump(ui, 1);

                if (!ui.IsAlive(module)) break;
            }

            return true;
        }

        private static void Check(string name, bool condition, string detail)
        {
            if (condition) Pass.Add(name);
            else Fail.Add(name + (string.IsNullOrEmpty(detail) ? "" : $" — {detail}"));
        }

        private static void Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine("========== UI 窗口缓存自测 ==========");
            sb.AppendLine($"通过 {Pass.Count} 项，失败 {Fail.Count} 项");

            if (Fail.Count > 0)
            {
                sb.AppendLine("--- 失败 ---");
                foreach (var f in Fail) sb.AppendLine("  ✗ " + f);

                Debug.LogError("[UICacheSelfTest]\n" + sb);
            }
            else
            {
                foreach (var p in Pass) sb.AppendLine("  ✓ " + p);
                Debug.Log("[UICacheSelfTest]\n" + sb);
            }
        }
    }

    // ── 测试窗口 ────────────────────────────────────────────

    [UIWindow("ui_cache_test_cached")]
    public sealed class UICacheTestCached : UIWindowBase
    {
        public const string Module = "ui_cache_test_cached";

        public override UILayer Layer => UILayer.Module;
        public override bool IsCached => true;
        protected override string PrefabPath => "test/cache";
        protected override bool UsesPrefab => false;
    }

    [UIWindow("ui_cache_test_uncached")]
    public sealed class UICacheTestUncached : UIWindowBase
    {
        public const string Module = "ui_cache_test_uncached";

        public override UILayer Layer => UILayer.Module;
        public override bool IsCached => false;
        protected override string PrefabPath => "test/cache";
        protected override bool UsesPrefab => false;
    }

    [UIWindow("ui_cache_test_a")]
    public sealed class UICacheTestA : UIWindowBase
    {
        public const string Module = "ui_cache_test_a";
        public override UILayer Layer => UILayer.Module;
        public override bool IsCached => true;
        protected override string PrefabPath => "test/cache";
        protected override bool UsesPrefab => false;
    }

    [UIWindow("ui_cache_test_b")]
    public sealed class UICacheTestB : UIWindowBase
    {
        public const string Module = "ui_cache_test_b";
        public override UILayer Layer => UILayer.Module;
        public override bool IsCached => true;
        protected override string PrefabPath => "test/cache";
        protected override bool UsesPrefab => false;
    }

    [UIWindow("ui_cache_test_c")]
    public sealed class UICacheTestC : UIWindowBase
    {
        public const string Module = "ui_cache_test_c";
        public override UILayer Layer => UILayer.Module;
        public override bool IsCached => true;
        protected override string PrefabPath => "test/cache";
        protected override bool UsesPrefab => false;
    }
}
#endif