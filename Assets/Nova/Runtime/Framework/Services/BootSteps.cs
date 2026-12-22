using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Core.DI;
using Nova.Core.Logging;
using Nova.Framework.Assets;
using Nova.Framework.Data;
using Nova.Framework.Events;
using Nova.Framework.UI;
using UnityEngine;
using EventFacade = Nova.Framework.Events.Event;

namespace Nova.Framework.Services
{
    /// <summary>资源模式。</summary>
    public enum AssetMode
    {
        /// <summary>空 Provider：骨架/纯 UI 调试，不读任何 AB。</summary>
        Null = 0,

        /// <summary>自研 AB：走 NovaAssets（CDN 增量 + 缓存优先加载）。</summary>
        AssetBundle = 1,
    }

    /// <summary>
    /// 启动步骤：准备资源服务（可选 CDN 增量更新 + Provider 初始化）。
    /// 该步骤位于 BootStage.Asset 阶段。
    /// </summary>
    public sealed class AssetBootStep : IBootStep
    {
        private readonly AssetMode _mode;
        private readonly string _remoteRoot;
        private readonly string _version;
        private readonly bool _updateOnBoot;
        private readonly int _concurrency;
        private readonly int _limitKbPerSecond;
        private readonly IProgress<float> _progress;

        public AssetBootStep(
            AssetMode mode,
            string remoteRoot,
            string version,
            bool updateOnBoot,
            int concurrency,
            int limitKbPerSecond,
            IProgress<float> progress = null)
        {
            _mode = mode;
            _remoteRoot = remoteRoot;
            _version = version;
            _updateOnBoot = updateOnBoot;
            _concurrency = concurrency;
            _limitKbPerSecond = limitKbPerSecond;
            _progress = progress;
        }

        public string Name => "asset.prepare";
        public BootStage Stage => BootStage.Asset;

        /// <summary>资源是后续一切的前提，失败必须中止，不能带着空资源继续跑。</summary>
        public BootPolicy Policy => BootPolicy.Abort;

        public async UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            if (_mode == AssetMode.Null)
            {
                ctx.Services.Register<IAssetService>(new AssetService(new NullAssetProvider()));
                ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Asset, "assets.mode.null",
                    null, null, null, null));
                return;
            }

            if (_updateOnBoot && !string.IsNullOrEmpty(_remoteRoot))
            {
                var report = await NovaAssets.UpdateAsync(new AssetUpdateRequest
                {
                    RemoteRoot = _remoteRoot,
                    Version = _version,
                    Concurrency = _concurrency,
                    LimitKbPerSecond = _limitKbPerSecond,
                    Progress = _progress,
                }, ct);

                if (!report.Success)
                    throw new BootStepException(Name,
                        "资源更新失败：" + string.Join("; ", report.Errors));
            }

            await NovaAssets.InitializeAsync(ct);

            if (NovaAssets.Service == null)
                throw new BootStepException(Name, "AssetBundleProvider 初始化后仍不可用");

            ctx.Services.Register<IAssetService>(NovaAssets.Service);
        }
    }

    /// <summary>
    /// 启动步骤：扫描 <c>[Service]</c> 标注，按依赖拓扑序自动构造并注册。
    /// </summary>

    /// <summary>启动步骤：建立 UI 根节点、窗口管理器。</summary>
    public sealed class UiBootStep : IBootStep
    {
        private readonly Action<UIManager> _registerWindows;
        private readonly string _startupWindow;

        public UiBootStep(Action<UIManager> registerWindows, string startupWindow)
        {
            _registerWindows = registerWindows;
            _startupWindow = startupWindow;
        }

        public string Name => "ui.init";
        public BootStage Stage => BootStage.Ui;
        public BootPolicy Policy => BootPolicy.Abort;

        public UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            UIRoot.Initialize();

            // 事件总线由 ServiceAutoRegisterBootStep 按 [Service] 自动注册，这里只消费。
            var events = ctx.Services.Resolve<IEventBus>();
            ctx.Services.TryResolve<ILegacyEventBus>(out var legacyEvents);
            var assets = ctx.Resolve<IAssetService>();

            var ui = new UIManager(assets, events, null, legacyEvents);
            ctx.Services.Register(ui);

            _registerWindows?.Invoke(ui);

            if (!string.IsNullOrEmpty(_startupWindow))
                ui.Open(_startupWindow);

            return UniTask.CompletedTask;
        }
    }

    /// <summary>启动步骤：建立玩家数据仓库，自动发现并注册 Part。</summary>
    public sealed class DataBootStep : IBootStep
    {
        private readonly bool _loadAll;
        private readonly Action<IPlayerStore> _configure;
        private readonly BootPolicy _failurePolicy;

        public DataBootStep(
            bool loadAll = true,
            Action<IPlayerStore> configure = null,
            BootPolicy failurePolicy = BootPolicy.Abort)
        {
            _loadAll = loadAll;
            _configure = configure;
            _failurePolicy = failurePolicy;
        }

        public string Name => "data.init";
        public BootStage Stage => BootStage.Data;

        /// <summary>
        /// 默认数据加载失败中止启动。离线/降级模式可显式使用 Continue，
        /// 此时部分已加载的数据仓库仍会注册供后续步骤读取。
        /// </summary>
        public BootPolicy Policy => _failurePolicy;

        public async UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            var events = ctx.Services.Resolve<IEventBus>();
            if (!ctx.Services.TryResolve<ISaveStore>(out _))
                ctx.Services.Register<ISaveStore>(new LocalSaveStore());
            var store = new PlayerStore(events);

            var discovered = store.RegisterFromAssembly(typeof(PlayerStore).Assembly);

            _configure?.Invoke(store);

            // Continue 策略失败后，后续步骤仍可解析到部分加载的数据仓库。
            // Abort 时 BootPipeline 会停止后续步骤，容器销毁时负责释放它。
            ctx.Services.Register<IPlayerStore>(store);

            if (_loadAll)
                await store.LoadAllAsync(ct);

            ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Data, "data.store.ready",
                new[]
                {
                    new LogField("parts", store.PartCount),
                    new LogField("discovered", discovered),
                },
                null, null, null));
        }
    }

    /// <summary>
    /// 启动步骤：扫描 <c>[Service]</c> 标注，按依赖拓扑序自动构造并注册。
    ///
    /// 为什么需要独立一步：
    /// 手动 <c>Register&lt;T&gt;(new T(...))</c> 把「初始化顺序」隐含在代码书写顺序里。
    /// 加一个服务就要想「插在第几行」，插错只会在运行期表现为 Resolve 失败。
    ///
    /// 哪些服务能被自动注册：构造函数参数**全部来自容器或带默认值**的。
    /// 需要 Unity 对象（Transform / GameObject）或需要启动步骤先创建实例的
    /// （UIManager、FlowTextService、AudioService、PopupManager），
    /// 仍在各自的步骤里手动创建——这不是遗漏，是能力边界。
    /// </summary>
    public sealed class ServiceAutoRegisterBootStep : IBootStep
    {
        private readonly Assembly[] _assemblies;

        public ServiceAutoRegisterBootStep(params Assembly[] assemblies)
            => _assemblies = assemblies ?? Array.Empty<Assembly>();

        public string Name => "services.autoregister";
        public BootStage Stage => BootStage.Asset;
        public BootPolicy Policy => BootPolicy.Abort;

        public UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            if (_assemblies.Length == 0)
                return UniTask.CompletedTask;

            var names = new List<string>();

            foreach (var assembly in _assemblies)
            {
                var registered = ((ServiceRegistry)ctx.Services).AutoRegister(
                    assembly,
                    (name, type, ms) => ctx.Log.Write(new LogEntry(
                        LogLevel.Debug, LogChannel.Core, "service.registered",
                        new[]
                        {
                            new LogField("service", name),
                            new LogField("type", type.Name),
                            new LogField("ms", Math.Round(ms, 2)),
                        },
                        null, null, null)));

                names.AddRange(registered);
            }

            // Bind the static event facade to the lifecycle-managed
            // service instance so static Event.Register calls do not outlive a boot.
            if (ctx.Services.TryResolve<ILegacyEventBus>(out var legacyEvents) && legacyEvents != null)
                EventFacade.Use(legacyEvents);

            ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Core, "services.autoregistered",
                new[]
                {
                    new LogField("count", names.Count),
                    new LogField("names", string.Join(",", names)),
                },
                null, null, null));

            return UniTask.CompletedTask;
        }
    }

    /// <summary>
    /// 启动步骤：注册业务支撑服务。
    ///
    /// 放在 UI 之后：这些服务都依赖 UIManager / EventBus。
    /// </summary>
    public sealed class BusinessServicesBootStep : IBootStep
    {
        public string Name => "business.services";
        public BootStage Stage => BootStage.Business;

        /// <summary>业务服务缺失时界面仍可显示，允许降级继续。</summary>
        public BootPolicy Policy => BootPolicy.Continue;

        public UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            var ui = ctx.Resolve<UIManager>();
            var events = ctx.Resolve<IEventBus>();

            // 这三个无法自动注册，原因各不相同：
            //   PopupManager   —— 依赖 UIManager，而后者由 ui.init 步骤创建
            //   FlowTextService—— 构造参数是 Transform（Unity 对象，容器里没有）
            //   AudioService   —— 同上
            // 其余（jump / guide / lang / redDot / sdk / analytics）
            // 已由 ServiceAutoRegisterBootStep 按 [Service] 自动构造。
            var popup = new PopupManager(ui, events);
            var flowText = new FlowTextService(UIRoot.Instance.GetLayer(UILayer.Top));
            var audio = new AudioService(UIRoot.Instance.transform);

            ctx.Services.Register<IPopupManager>(popup);
            ctx.Services.Register<IFlowTextService>(flowText);
            ctx.Services.Register<IAudioService>(audio);

            // 语言切换后，所有已打开的窗口需要重刷文本。
            events.Subscribe<GameEvents.LangChanged>(e =>
            {
                NovaLog.Info(LogChannel.Business, "lang.refresh_windows",
                    new[] { new LogField("language", e.Language), new LogField("keys", e.KeyCount) });
            });

            var resolved = new List<string>();

            // 逐个自检：缺哪个服务要能一眼看出来，而不是等到界面点不动才发现。
            CheckResolved<IJumpService>(ctx, "IJumpService", resolved);
            CheckResolved<IPopupManager>(ctx, "IPopupManager", resolved);
            CheckResolved<IRedDotService>(ctx, "IRedDotService", resolved);
            CheckResolved<IFlowTextService>(ctx, "IFlowTextService", resolved);
            CheckResolved<ILangService>(ctx, "ILangService", resolved);
            CheckResolved<IAudioService>(ctx, "IAudioService", resolved);
            CheckResolved<IGuideService>(ctx, "IGuideService", resolved);
            CheckResolved<ISdkFacade>(ctx, "ISdkFacade", resolved);
            CheckResolved<IAnalyticsService>(ctx, "IAnalyticsService", resolved);

            ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Business, "business.services.ready",
                new[]
                {
                    new LogField("resolved", resolved.Count),
                    new LogField("contracts", string.Join(",", resolved)),
                },
                null, null, null));

            return UniTask.CompletedTask;
        }

        private static void CheckResolved<T>(BootContext ctx, string label, List<string> sink)
            where T : class
        {
            if (ctx.TryResolve<T>(out _)) sink.Add(label);
            else
                NovaLog.Warn(LogChannel.Business, "business.service.missing",
                    new[] { new LogField("contract", label) });
        }
    }

    /// <summary>
    /// 启动步骤：驱动已注册的业务模块（<see cref="IGameModule"/>）。
    ///
    /// 放在业务服务之后：模块进入时通常要调服务（飘字、开窗、读数据）。
    ///
    /// 模块的**注册**不在这里——模块类通常位于热更程序集（Nova.Business / Nova.Hotfix），
    /// AOT 侧的 Nova.Framework 引用不到它们，无法直接 new。
    /// 因此本步只负责「驱动宿主的初始化 + 进入」，
    /// 注册由热更入口（Nova.Hotfix 的 HotfixEntry）或业务自测在更早的阶段完成。
    ///
    /// 没有注册任何模块时本步直接跳过，不影响启动。
    /// </summary>
    public sealed class ModuleBootStep : IBootStep
    {
        public string Name => "modules.boot";
        public BootStage Stage => BootStage.Business;

        /// <summary>模块失败已由宿主隔离，不应阻断启动。</summary>
        public BootPolicy Policy => BootPolicy.Continue;

        public async UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            if (!ctx.TryResolve<IModuleManager>(out var manager) || manager == null)
            {
                NovaLog.Warn(LogChannel.Business, "modules.host.missing", null);
                return;
            }

            if (manager.Count == 0)
            {
                ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Business, "modules.none",
                    null, null, null, null));
                return;
            }

            await manager.InitializeAllAsync(ct);
            await manager.EnterAllAsync(ct);

            if (manager.HasFailures)
            {
                var failures = manager.Failures;
                var names = new List<string>();
                foreach (var failure in failures) names.Add(failure.Module);
                ctx.Log.Write(new LogEntry(LogLevel.Error, LogChannel.Business, "modules.boot.partial_failure",
                    new[]
                    {
                        new LogField("count", failures.Count),
                        new LogField("modules", string.Join(",", names)),
                    }, null, null, null));
            }

            ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Business, "modules.booted",
                new[] { new LogField("count", manager.Count) },
                null, null, null));
        }
    }

    /// <summary>启动步骤：需要业务逻辑注册时用（占位，供后续模块扩展）。</summary>
    public sealed class BusinessBootStep : IBootStep
    {
        private readonly Action<BootContext> _action;

        public BusinessBootStep(string name, Action<BootContext> action, BootPolicy policy = BootPolicy.Continue)
        {
            Name = name;
            _action = action;
            Policy = policy;
        }

        public string Name { get; }
        public BootStage Stage => BootStage.Business;
        public BootPolicy Policy { get; }

        public UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            _action?.Invoke(ctx);
            return UniTask.CompletedTask;
        }
    }

    /// <summary>启动步骤抛出的、带步骤名的异常。用于把失败精确归因到某一步。</summary>
    public sealed class BootStepException : Exception
    {
        public BootStepException(string step, string message) : base($"[{step}] {message}") => Step = step;

        public string Step { get; }
    }
}
