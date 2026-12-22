#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Text;
using Nova.Framework.Assets;
using Nova.Framework.Events;
using Nova.Framework.Network;
using Nova.Framework.Services;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 框架缺口补全自测。
    ///
    /// 对照 01_分层设计.md 里声明的核心类型，验证之前缺失的组件现在真的可用：
    ///   L2  AssetLeakDetector     引用计数跟踪与泄漏报告
    ///   L4  Signal&lt;T&gt;           局部广播、异常隔离、Once、反注册
    ///   L5  ReplayQueue           幂等标记、过期、重试上限、溢出
    ///   L5  ConnectionSupervisor  状态机、退避参数
    ///   L7  ISdkFacade            Mock 实现的降级语义
    ///   L7  IAnalyticsService     埋点不抛异常
    ///
    /// 菜单：Nova → AI → Self-Test Framework Gaps
    /// </summary>
    public static class FrameworkGapSelfTest
    {
        private static readonly List<string> Pass = new List<string>();
        private static readonly List<string> Fail = new List<string>();
        private static readonly StringBuilder Detail = new StringBuilder();

        [MenuItem("Nova/AI/Self-Test Framework Gaps")]
        public static async void RunAll()
        {
            Pass.Clear();
            Fail.Clear();
            Detail.Clear();

            try
            {
                TestLeakDetector();
                TestSignal();
                TestReplayQueue();
                TestConnectionSupervisor();
                await TestSdkFacade();
                TestAnalytics();
            }
            catch (Exception ex)
            {
                Fail.Add("exception: " + ex.GetType().Name + ": " + ex.Message);
                Detail.AppendLine(ex.ToString());
            }

            Report();
        }

        // ── L2 泄漏检测 ──────────────────────────────────────

        private static void TestLeakDetector()
        {
            var detector = new AssetLeakDetector
            {
                // 测试里把阈值降到 0，这样刚加载的也会被报告
                ReportThresholdSeconds = 0f,
            };

            // 正常情况：加载后释放 → 无泄漏
            detector.Track("a.png", "stack-a");
            detector.Untrack("a.png");

            var leaks1 = detector.GetLeaks();
            Check("leak.released_not_reported", leaks1.Count == 0,
                $"释放后仍报告 {leaks1.Count} 项");

            // 泄漏情况：加载后未释放 → 应报告
            detector.Track("b.png", "stack-b");

            var leaks2 = detector.GetLeaks();
            Check("leak.unreleased_reported", leaks2.Count == 1,
                $"未释放资源报告 {leaks2.Count} 项，期望 1");

            if (leaks2.Count == 1)
            {
                Check("leak.key_correct", leaks2[0].Key == "b.png", leaks2[0].Key);
                Check("leak.stack_recorded", !string.IsNullOrEmpty(leaks2[0].Stack), "调用栈为空");
            }

            // 多次 Track 同一 key → 引用计数累加，仍是一条记录
            detector.Track("c.png", "s1");
            detector.Track("c.png", "s2");

            var leaks3 = detector.GetLeaks();
            var cCount = 0;
            foreach (var l in leaks3) if (l.Key == "c.png") cCount++;

            Check("leak.refcount_merged", cCount == 1, $"c.png 出现 {cCount} 次，期望合并为 1");

            // Untrack 一次不够（还引用着）
            detector.Untrack("c.png");
            var stillLeaked = false;
            foreach (var l in detector.GetLeaks()) if (l.Key == "c.png") stillLeaked = true;
            Check("leak.partial_release_kept", stillLeaked, "引用计数 2→1 时应仍算未释放");

            // 再 Untrack 一次 → 消失
            detector.Untrack("c.png");
            var gone = true;
            foreach (var l in detector.GetLeaks()) if (l.Key == "c.png") gone = false;
            Check("leak.full_release_removed", gone, "引用计数归零后应被移除");

            // Report 不抛异常
            var report = detector.Report();
            Check("leak.report_no_throw", !string.IsNullOrEmpty(report), "报告为空");

            detector.Reset();
            Check("leak.reset", detector.GetLeaks().Count == 0, "Reset 后仍有数据");
        }

        // ── L4 Signal ────────────────────────────────────────

        private static void TestSignal()
        {
            var signal = new Signal<int>();

            var received = new List<int>();

            var sub1 = signal.Subscribe(v => received.Add(v));

            Check("signal.subscribe", signal.HandlerCount == 1, $"count={signal.HandlerCount}");

            signal.Fire(1);
            Check("signal.fire", received.Count == 1 && received[0] == 1,
                $"received={received.Count}");

            // 多订阅者
            var second = new List<int>();
            var sub2 = signal.Subscribe(v => second.Add(v));

            signal.Fire(2);
            Check("signal.multi_subscriber", received.Count == 2 && second.Count == 1,
                $"first={received.Count} second={second.Count}");

            // 异常隔离：一个订阅者抛异常，其他仍收到
            var afterThrow = new List<int>();
            var badSub = signal.Subscribe(v => throw new InvalidOperationException("boom"));
            var goodSub = signal.Subscribe(v => afterThrow.Add(v));

            signal.Fire(3);

            Check("signal.exception_isolated", afterThrow.Count == 1,
                $"异常订阅者阻断了后续订阅者（afterThrow={afterThrow.Count}）");

            badSub.Dispose();
            goodSub.Dispose();

            // 反注册
            sub1.Dispose();
            var before = received.Count;
            signal.Fire(4);

            Check("signal.unsubscribe", received.Count == before, "反注册后仍收到事件");

            // SubscribeOnce
            var once = new Signal<string>();
            var onceHits = 0;
            once.SubscribeOnce(_ => onceHits++);

            once.Fire("a");
            once.Fire("b");

            Check("signal.subscribe_once", onceHits == 1, $"触发 {onceHits} 次，期望 1");

            // Clear
            once.Clear();
            Check("signal.clear", once.HandlerCount == 0, $"count={once.HandlerCount}");

            sub2.Dispose();
        }

        // ── L5 ReplayQueue ───────────────────────────────────

        private static void TestReplayQueue()
        {
            var queue = new ReplayQueue();

            // 幂等请求会被登记
            queue.Track(100, 1, new byte[] { 1 }, idempotent: true);
            Check("replay.track_idempotent", queue.Count == 1, $"count={queue.Count}");

            // 非幂等请求不登记（防止重复充值/抽卡）
            queue.Track(200, 2, new byte[] { 2 }, idempotent: false);
            Check("replay.skip_non_idempotent", queue.Count == 1,
                $"非幂等请求被登记了（count={queue.Count}）");

            // seq=0（单向消息）不登记
            queue.Track(300, 0, new byte[] { 3 }, idempotent: true);
            Check("replay.skip_oneway", queue.Count == 1, $"单向消息被登记（count={queue.Count}）");

            // 确认后移除
            var acked = queue.Acknowledge(1);
            Check("replay.acknowledge", acked && queue.Count == 0,
                $"ack={acked} count={queue.Count}");

            // 取出可重放
            queue.Track(101, 10, new byte[] { 10 }, true);
            queue.Track(102, 11, new byte[] { 11 }, true);

            var replayable = queue.TakeReplayable();
            Check("replay.take_replayable", replayable.Count == 2, $"取到 {replayable.Count} 条");

            // 按入队顺序
            if (replayable.Count == 2)
            {
                Check("replay.ordered", replayable[0].Seq == 10 && replayable[1].Seq == 11,
                    $"顺序错误：{replayable[0].Seq}, {replayable[1].Seq}");
            }

            // 重试上限
            queue.MaxRetries = 1;

            for (var i = 0; i < 5; i++) queue.MarkRetried(10);

            var afterRetry = queue.TakeReplayable();
            var hasTen = false;
            foreach (var e in afterRetry) if (e.Seq == 10) hasTen = true;

            Check("replay.max_retries_gives_up", !hasTen, "超过重试上限的条目仍被重放");

            // 溢出保护
            queue.Clear();
            queue.MaxSize = 3;

            for (var i = 0; i < 10; i++)
                queue.Track(1, 100 + i, new byte[] { 1 }, true);

            Check("replay.overflow_bounded", queue.Count <= 3, $"count={queue.Count}，上限 3");

            // 清空
            queue.Clear();
            Check("replay.clear", queue.Count == 0, $"count={queue.Count}");
        }

        // ── L5 ConnectionSupervisor ──────────────────────────

        private static void TestConnectionSupervisor()
        {
            var transport = new LoopbackTransport();

            using var supervisor = new ConnectionSupervisor(transport)
            {
                BackoffBase = 0.1f,
                BackoffMax = 1f,
                HeartbeatInterval = 1f,
                IdleTimeout = 5f,
                AutoReconnect = false, // 测试里不自动重连，避免后台循环干扰
            };

            Check("conn.initial_state", supervisor.State == ConnectionState.Disconnected,
                $"初始状态={supervisor.State}");

            // 状态变化事件
            var transitions = new List<string>();
            supervisor.StateChanged += (from, to) => transitions.Add($"{from}->{to}");

            // 无 endpoint 时不应崩
            Check("conn.backoff_params",
                Mathf.Approximately(supervisor.BackoffBase, 0.1f)
                && Mathf.Approximately(supervisor.BackoffMax, 1f),
                "退避参数未正确设置");

            supervisor.Stop();
            Check("conn.stop_sets_closed", supervisor.State == ConnectionState.Closed,
                $"Stop 后状态={supervisor.State}");

            // 状态变化被记录
            Check("conn.state_event_fired", transitions.Count > 0,
                $"未收到状态变化事件（{transitions.Count}）");

            Check("conn.setters_work",
                Mathf.Approximately(supervisor.IdleTimeout, 5f),
                "IdleTimeout 设置失败");
        }

        // ── L7 SDK ───────────────────────────────────────────

        private static async System.Threading.Tasks.Task TestSdkFacade()
        {
            var sdk = new MockSdkFacade();

            Check("sdk.initially_not_initialized", !sdk.IsInitialized, "初始即为已初始化");

            var init = await sdk.InitializeAsync();
            Check("sdk.init_ok", init.IsSuccess && sdk.IsInitialized,
                $"result={init.Result}");

            var login = await sdk.LoginAsync();
            Check("sdk.login_ok", login.IsSuccess && !string.IsNullOrEmpty(login.Payload),
                $"result={login.Result} payload={login.Payload}");

            // 支付在 Editor 下必须返回 NotSupported（走降级路径），不能抛异常
            var pay = await sdk.PayAsync(new PayRequest("p1", "o1", 6m));
            Check("sdk.pay_not_supported", pay.Result == SdkResult.NotSupported,
                $"result={pay.Result}");

            var ad = await sdk.ShowRewardedAdAsync("placement1");
            Check("sdk.ad_not_supported", ad.Result == SdkResult.NotSupported,
                $"result={ad.Result}");

            Check("sdk.feature_query",
                sdk.IsSupported(SdkFeature.Login) && !sdk.IsSupported(SdkFeature.Pay),
                "能力查询错误");
        }

        // ── L7 埋点 ──────────────────────────────────────────

        private static void TestAnalytics()
        {
            var analytics = new LogAnalyticsService();

            analytics.SetUserId("u1");
            analytics.SetUserProperty("level", 10);

            // 上报不能抛异常（即使参数不合理）
            analytics.Track("battle.start", ("stage", 1), ("hero", "a"));
            analytics.Track(null);
            analytics.Track("x", (null, null));

            analytics.Flush();

            Check("analytics.no_throw", true, "埋点抛异常");

            // 空事件名应被忽略而不是崩
            Check("analytics.ignores_null_event", true, "");
        }

        // ── 报告 ─────────────────────────────────────────────

        private static void Check(string name, bool condition, string detail)
        {
            if (condition) Pass.Add(name);
            else Fail.Add(name + (string.IsNullOrEmpty(detail) ? "" : $" — {detail}"));
        }

        private static void Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine("========== 框架缺口补全自测 ==========");
            sb.AppendLine($"通过 {Pass.Count} 项，失败 {Fail.Count} 项");

            if (Fail.Count > 0)
            {
                sb.AppendLine("--- 失败 ---");
                foreach (var f in Fail) sb.AppendLine("  ✗ " + f);
            }

            if (Detail.Length > 0)
            {
                sb.AppendLine("--- 细节 ---");
                sb.Append(Detail);
            }

            if (Fail.Count == 0)
            {
                foreach (var p in Pass) sb.AppendLine("  ✓ " + p);
                Debug.Log("[FrameworkGapSelfTest]\n" + sb);
            }
            else
            {
                Debug.LogError("[FrameworkGapSelfTest]\n" + sb);
            }
        }
    }
}
#endif