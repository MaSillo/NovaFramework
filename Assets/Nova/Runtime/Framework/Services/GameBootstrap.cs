using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Core.DI;
using Nova.Core.Diagnostics;
using Nova.Core.Logging;
using Nova.Core.Timing;
using Nova.Framework.Assets;
using Nova.Framework.Data;
using Nova.Framework.Events;
using Nova.Framework.Network;
using Nova.Framework.UI;
using Nova.Framework.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine;

namespace Nova.Framework.Services
{
    /// <summary>
    /// 游戏启动入口。挂在场景里的一个空物体上即可。
    ///
    /// 启动流程现在由 <see cref="BootPipeline"/> 编排：
    ///   资源 → 网络 → 玩家数据和应用配置 → UI → 业务注册 → 模块 → 首窗
    ///
    /// 相比手写顺序，这条管线的价值：
    /// 1. 每步独立记耗时（boot.step.ok / boot.step.failed 带 step 与 ms）。
    /// 2. 失败精确归因到步骤名，而不是一行笼统的 boot.failed。
    /// 3. 步骤可声明 Abort / Continue，失败策略显式化。
    /// 4. 服务统一注册进 ServiceRegistry，后续模块按接口解析而非持有静态引用。
    /// </summary>
    public sealed class GameBootstrap : MonoBehaviour
    {
        [Header("基础")]
        [SerializeField] private bool _dontDestroyOnLoad = true;
        [SerializeField] private LogLevel _logLevel = LogLevel.Info;

        [Header("资源")]
        [SerializeField] private AssetMode _assetMode = AssetMode.Null;

        /// <summary>CDN 上平台版本目录，例如 https://cdn.example.com/StandaloneWindows64/1.0.0</summary>
        [SerializeField] private string _remoteRoot = "";

        [SerializeField] private string _resourceVersion = "1.0.0";

        /// <summary>启动时是否先做增量更新。关掉则只用本地缓存 + 内置包。</summary>
        [SerializeField] private bool _updateOnBoot = false;

        [SerializeField] private int _downloadConcurrency = 3;
        [SerializeField] private int _downloadLimitKbPerSecond = 0;

        [Header("应用装配（None 保留独立场景行为）")]
        // 仅由 NovaStartup 显式启用内置应用，避免旧场景反序列化时意外加载业务 DLL。
        [SerializeField] private ApplicationMode _applicationMode = ApplicationMode.None;
        [SerializeField] private Font _applicationFont;

        [Header("UI")]
        /// <summary>启动后自动打开的窗口模块名（为空则不打开）。在业务入口注册后按模块名打开。</summary>
        [SerializeField] private string _startupWindow = "";

        [Header("开始界面（可选）")]
        [SerializeField] private StartupScreenSource _startupScreenSource = StartupScreenSource.None;
        [SerializeField] private GameObject _startupScreenPrefab;
        [SerializeField] private string _startupScreenAssetKey = "";
        [SerializeField] private UILayer _startupScreenLayer = UILayer.Module;

        [Header("数据")]
        /// <summary>启动时是否加载全部 Part。关掉则按需懒加载。</summary>
        [SerializeField] private bool _loadDataOnBoot = true;

        [Header("网络")]
        /// <summary>
        /// 网络接入模式。默认 Disabled：整套网络组件仍会创建并注册，
        /// 只是不建立真实连接。改成 Loopback 可在编辑器内自测协议链路。
        /// </summary>
        [SerializeField] private NetworkMode _networkMode = NetworkMode.Disabled;

        /// <summary>服务端地址。仅在 _connectOnBoot 为 true 且模式非 Disabled 时使用。</summary>
        [SerializeField] private string _serverEndpoint = "";

        /// <summary>启动时是否立即连服。关掉则由玩法在合适时机调 supervisor.StartAsync。</summary>
        [SerializeField] private bool _connectOnBoot = false;

        [Header("多语言")]
        /// <summary>
        /// 启动时的默认语言。对应语言表从 Resources/NovaLang/lang_{语言名}.json 装载。
        /// 缺表时界面显示 key 本身并告警，不会黑屏。
        /// </summary>
        [SerializeField] private Language _defaultLanguage = Language.ChineseSimplified;

        [Header("渲染（留空沿用项目画质）")]
        [SerializeField] private NovaRenderProfile _renderProfile;
        [SerializeField] private NovaRenderQualityTier _initialTier;
        [SerializeField] private NovaEnvironmentProfile _environmentProfile;
        [SerializeField] private Camera _worldCamera, _uiCamera, _fxCamera;
        [SerializeField] private bool _renderOverlay;
        [SerializeField] private bool _adaptiveRenderQuality;
        private ICameraRigService _rig;
        private IAdaptiveRenderService _adaptiveRender;
        private IVfxService _vfx;
        private IVisibilityService _visibility;
        private RenderDiagnosticsService _diagnostics;

        [Header("诊断")]
        /// <summary>是否采集 Trace。关掉可省微小开销，排障时必须开。</summary>
        [SerializeField] private bool _traceEnabled = true;

        private readonly ServiceRegistry _services = new ServiceRegistry();
        private readonly BootPipeline _pipeline = new BootPipeline();

        private UIManager _ui;
        private ITimerService _timer;
        private IModuleManager _modules;
        private ILog _previousLogger;
        private ILog _configuredLogger;
        private bool _destroyed;
        private bool _servicesDisposed;
        private readonly CancellationTokenSource _lifetimeCts = new CancellationTokenSource();
        private bool _booted;
        private bool _booting;
        private bool _startupAborted;

        public UIManager UI => _ui;
        public IAssetService Assets { get; private set; }
        public IPlayerStore Data { get; private set; }
        /// <summary>正式应用装配实例。可供诊断和二次业务接线读取。</summary>
        public INovaApplication Application { get; private set; }
        public bool IsBooted => _booted;

        /// <summary>完整启动结果（含每步耗时）。</summary>
        public BootResult LastResult { get; private set; }

        /// <summary>Trace 环形缓冲（供 MCP / 调试面板按 traceId 查询）。</summary>
        public RingBufferTraceSink TraceSink { get; private set; }

        /// <summary>
        /// 服务容器。供 MCP 诊断工具与调试面板按契约解析服务。
        ///
        /// 暴露它是有意的：AI 运维需要在改代码之前先问清现状，例如
        /// 「网络连上了吗」「重放队列积压了多少」，这些都得从容器里取实例。
        /// </summary>
        public IServiceRegistry Services => _services;

        /// <summary>资源更新进度 0..1（仅在 _updateOnBoot 时有意义）。</summary>
        public float UpdateProgress { get; private set; }

        public event Action<BootSummary> OnBootCompleted;
        public event Action<string> OnBootFailed;

        public readonly struct BootSummary
        {
            public readonly double TotalSeconds;
            public readonly AssetMode Mode;
            public readonly string ResourceVersion;
            public readonly int Bundles;

            public BootSummary(double totalSeconds, AssetMode mode, string version, int bundles)
            {
                TotalSeconds = totalSeconds;
                Mode = mode;
                ResourceVersion = version;
                Bundles = bundles;
            }
        }

        private async void Awake()
        {
            if (_dontDestroyOnLoad) DontDestroyOnLoad(gameObject);

            // 低内存回调必须在启动前挂，否则启动期解包触发内存告警时无人处理。
            UnityEngine.Application.lowMemory += OnLowMemory;

            await BootAsync();
        }

        private void Update()
        {
            if (!_booted) return;

            _ui?.Tick(Time.deltaTime);
            _timer?.Tick(Time.deltaTime);
            _modules?.Update(Time.deltaTime);
            _rig?.Tick(Time.unscaledDeltaTime);
            _adaptiveRender?.Sample(Time.unscaledDeltaTime);
            _diagnostics?.Tick(Time.unscaledDeltaTime);
            _vfx?.Tick(Time.deltaTime);
            _visibility?.Tick(_rig?.WorldCamera);

            // 资源缓存检查点：清理到期条目 + 低内存主动回收。
            // 无待清理项时只是一次字典 Count 判断，可以放心每帧调。
            NovaAssets.Tick();
        }

        /// <summary>系统内存告警：立刻把延迟卸载的资源全部还回去。</summary>
        private void OnLowMemory()
        {
            _vfx?.Trim();
            var released = NovaAssets.HandleLowMemory();
            _ = released;
        }

        private void OnActiveSceneChanged(Scene previous, Scene next)
        {
            if (!_booted || _destroyed) return;
            var camera = Camera.main;
            if (camera) _rig.SetWorldCamera(camera);
            var environment = _services.Resolve<IEnvironmentService>();
            if (environment.ActiveProfile) environment.ApplyProfile(environment.ActiveProfile, _rig.WorldCamera);
        }

        private void OnDestroy()
        {
            SceneManager.activeSceneChanged -= OnActiveSceneChanged;
            _destroyed = true;
            _lifetimeCts.Cancel();
            UnityEngine.Application.lowMemory -= OnLowMemory;

            _ui?.Dispose();
            _ui = null;
            Application = null;

            // Do not dispose providers while an async boot step may still be awaiting a load.
            // BootAsync's finally block performs cleanup after cancellation unwinds that step.
            if (!_booting)
            {
                DisposeServices();
                RestoreLogging();
            }
            _booted = false;

            if (!_booting) _lifetimeCts.Dispose();
        }

        /// <summary>手动启动。可被测试或外部流程 await。</summary>
        public async UniTask BootAsync(CancellationToken ct = default)
        {
            if (_booted || _booting || _startupAborted) return;

            _booting = true;
            var startedAt = DateTime.UtcNow;
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);
            var bootToken = linkedCts.Token;

            try
            {
                ConfigureLogging();
                ConfigureTracing();
                ReportCodecCapabilities();

                BuildPipeline();

                var context = new BootContext(_services, NovaLog.Current);
                var result = await _pipeline.RunAsync(context, bootToken);

                LastResult = result;

                if (!result.Success)
                {
                    var first = result.FirstFailure;
                    var detail = first.HasValue
                        ? $"步骤 {first.Value.Name} 失败：{first.Value.Error}"
                        : "未知失败";

                    Fail(detail, result);
                    return;
                }

                _ui = _services.Resolve<UIManager>();

                // 定时器是基础设施，必须进 DI：否则业务拿不到，
                // 只能各自 new，Owner 批量取消（窗口关闭清定时器）就失效了。
                _timer = new TimerService();
                if (!_services.Contains("timer"))
                    _services.RegisterNamed("timer", _timer);

                Assets = _services.Resolve<IAssetService>();
                _rig = _services.Resolve<ICameraRigService>();
                _adaptiveRender = _services.Resolve<IAdaptiveRenderService>();
                _visibility = _services.Resolve<IVisibilityService>();
                _vfx = _services.Resolve<IVfxService>();
                _diagnostics = _services.Resolve<RenderDiagnosticsService>();
                if (_renderOverlay)
                {
                    var overlay = GetComponent<RenderDiagnosticsOverlay>();
                    if (!overlay) overlay = gameObject.AddComponent<RenderDiagnosticsOverlay>();
                    overlay.Bind(_diagnostics, _services.Resolve<IRenderService>());
                }
                SceneManager.activeSceneChanged += OnActiveSceneChanged;
                _services.TryResolve<INovaApplication>(out var application);
                Application = application;

                // 模块宿主由 [Service] 自动注册；解析失败也不该让启动失败——
                // 没有业务模块的游戏仍然可以跑界面。
                if (_services.TryResolve<IModuleManager>(out var modules)) _modules = modules;

                if (_services.TryResolve<IPlayerStore>(out var store)) Data = store;

                _booted = true;

                var elapsed = (DateTime.UtcNow - startedAt).TotalSeconds;

                NovaLog.Info(LogChannel.Boot, "boot.complete",
                    new[]
                    {
                        new LogField("seconds", Math.Round(elapsed, 2)),
                        new LogField("steps", result.Steps.Count),
                        new LogField("mode", _assetMode.ToString()),
                        new LogField("version", _resourceVersion),
                        new LogField("bundles", NovaAssets.LoadedBundleCount),
                    });

                OnBootCompleted?.Invoke(new BootSummary(
                    elapsed, _assetMode, _resourceVersion, NovaAssets.LoadedBundleCount));
            }
            catch (OperationCanceledException)
            {
                NovaLog.Warn(LogChannel.Boot, "boot.canceled");
                AbortStartup();
            }
            catch (Exception ex)
            {
                Fail($"启动异常：{ex.GetType().Name}: {ex.Message}", null);
            }
            finally
            {
                _booting = false;
                if (_destroyed)
                {
                    DisposeServices();
                    RestoreLogging();
                    _lifetimeCts.Dispose();
                }
            }
        }

        private void DisposeServices()
        {
            if (_servicesDisposed) return;
            _servicesDisposed = true;
            _services.DisposeAll();
        }

        // ── 编排 ─────────────────────────────────────────────

        /// <summary>
        /// 接上 Trace sink。
        ///
        /// 之前 Trace.SetSink 从未被调用，导致所有 Trace.Begin 都是空跑——
        /// 「公理 4：可观测优先」在代码层面不成立。
        /// 现在默认挂环形缓冲（供 MCP 按 traceId 查询），Debug 级别下再加一条日志 sink。
        /// </summary>
        private void ConfigureTracing()
        {
            var ring = new RingBufferTraceSink(256);
            Trace.SetSink(ring);

            TraceSink = ring;
            Trace.Enabled = _traceEnabled;

            NovaLog.Info(LogChannel.Boot, "trace.configured",
                new[]
                {
                    new LogField("enabled", _traceEnabled),
                    new LogField("capacity", 256),
                });
        }

        /// <summary>
        /// 输出本构建的编解码能力。
        ///
        /// ProtoMessageCodec 整类包在 #if NOVA_HAS_PROTOBUF 里，常规构建中不存在。
        /// 打一条日志把「有没有编进去」变成可查事实，
        /// 免得排查网络问题时误以为是运行时才决定走 json。
        /// </summary>
        private static void ReportCodecCapabilities()
        {
            NovaLog.Info(LogChannel.Boot, "codec.capabilities",
                new[]
                {
                    new LogField("available", Network.MessageCodecCapabilities.List),
                    new LogField("protobuf", Network.MessageCodecCapabilities.ProtobufAvailable),
                });
        }

        private void BuildPipeline()
        {
            _pipeline
                .Add(new ServiceAutoRegisterBootStep(typeof(EventBus).Assembly))
                .Add(new AssetBootStep(
                    _assetMode,
                    _remoteRoot,
                    _resourceVersion,
                    _updateOnBoot,
                    _downloadConcurrency,
                    _downloadLimitKbPerSecond,
                    new Progress<float>(p => UpdateProgress = p)))
                .Add(new RenderingBootStep(_renderProfile, _initialTier, _environmentProfile,
                    _worldCamera, _uiCamera, _fxCamera, Debug.isDebugBuild || _renderOverlay,
                    _adaptiveRenderQuality))
                .Add(new NetworkBootStep(_networkMode, _serverEndpoint, _connectOnBoot))
                .Add(new DataBootStep(_loadDataOnBoot));

            var withApplication = _applicationMode != ApplicationMode.None;
            if (withApplication)
                _pipeline.Add(new ApplicationBootStep(_applicationMode));

            _pipeline
                .Add(new UiBootStep(RegisterWindows, withApplication ? null : _startupWindow))
                .Add(new LangBootStep(_defaultLanguage))
                .Add(new BusinessServicesBootStep());

            if (withApplication)
                _pipeline.Add(new BusinessBootStep("application.register",
                    ctx => ctx.Resolve<INovaApplication>().Register(ctx.Services, _applicationFont), BootPolicy.Abort));

            _pipeline.Add(new ModuleBootStep());
            if (withApplication)
                _pipeline.Add(new BusinessBootStep("application.open",
                    ctx => ctx.Resolve<INovaApplication>().Open(ctx.Services, _startupWindow), BootPolicy.Abort));

            _pipeline
                .Add(new StartupScreenBootStep(
                    _startupScreenSource,
                    _startupScreenPrefab,
                    _startupScreenAssetKey,
                    _startupScreenLayer));
        }

        // 仅注册内置通用窗口。项目窗口由 INovaApplication.Register 注册。
        private static void RegisterWindows(UIManager ui)
        {
            ui.Register<UIMessageBox>();
            ui.Register<UILoading>();
            ui.Register<UIRewardResult>();
        }

        private void Fail(string reason, BootResult result)
        {
            NovaLog.Error(LogChannel.Boot, "boot.failed",
                new[] { new LogField("reason", reason) });

            if (result != null)
            {
                NovaLog.Error(LogChannel.Boot, "boot.report",
                    new[] { new LogField("report", result.Report()) });
            }

            try
            {
                OnBootFailed?.Invoke(reason);
            }
            catch (Exception callbackError)
            {
                NovaLog.SafeError(LogChannel.Boot, "boot.failed.callback",
                    ("error", callbackError.Message));
            }
            finally
            {
                AbortStartup();
            }
        }

        private void AbortStartup()
        {
            _startupAborted = true;
            _booted = false;
            SceneManager.activeSceneChanged -= OnActiveSceneChanged;
            UnityEngine.Application.lowMemory -= OnLowMemory;
            _ui = null;
            _timer = null;
            _modules = null;
            _rig = null;
            _adaptiveRender = null;
            _vfx = null;
            _visibility = null;
            _diagnostics = null;
            Assets = null;
            Data = null;
            Application = null;
            DisposeServices();
            RestoreLogging();
        }

        /// <summary>关闭启动时打开的开始界面，可直接绑定到 UGUI Button.onClick。</summary>
        public void CloseStartupScreen()
        {
            if (_services.TryResolve<IStartupScreenService>(out var screen))
                screen.Close();
        }

        private void ConfigureLogging()
        {
            _previousLogger = NovaLog.Current;
            var logger = new GameLogger(_logLevel);
            logger.AddSink(new ConsoleLogSink());
            _configuredLogger = logger;
            NovaLog.Current = logger;
        }

        private void RestoreLogging()
        {
            if (_configuredLogger == null) return;

            // Avoid replacing a logger installed by another owner after this bootstrap.
            if (ReferenceEquals(NovaLog.Current, _configuredLogger))
                NovaLog.Current = _previousLogger;

            _configuredLogger = null;
            _previousLogger = null;
        }

        /// <summary>控制台 sink：把结构化日志打到 Unity Console。</summary>
        private sealed class ConsoleLogSink : ILogSink
        {
            public void Write(in LogEntry entry)
            {
                var line = entry.ToLine();

                switch (entry.Level)
                {
                    case LogLevel.Error:
                    case LogLevel.Fatal:
                        Debug.LogError(line);
                        break;
                    case LogLevel.Warning:
                        Debug.LogWarning(line);
                        break;
                    default:
                        Debug.Log(line);
                        break;
                }
            }
        }
    }
}

