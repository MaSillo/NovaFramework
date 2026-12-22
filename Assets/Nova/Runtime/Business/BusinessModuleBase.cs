using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using Nova.Framework.Services;

namespace Nova.Business
{
    /// <summary>
    /// 业务模块基类。
    ///
    /// 放在 Nova.Business（热更程序集）里，
    /// 业务玩法代码继承它即可参与热更。
    ///
    /// 设计约束：业务模块**不能**继承 MonoBehaviour。
    /// HybridCLR 解释执行的类型无法挂到 GameObject 上，
    /// 需要 UI 的模块通过 UIManager 打开窗口（窗口在 AOT 侧），
    /// 逻辑写在业务模块里。
    ///
    /// 与 <see cref="IGameModule"/> 的关系（本轮统一）：
    ///
    /// 之前框架里有两套并行且互不相干的模块抽象——
    /// 框架侧的 <c>IGameModule</c>（零实现）和业务侧的 <c>BusinessModuleBase</c>。
    /// 同一个概念两套写法，谁也不知道该继承哪个，<c>IGameModule</c> 也没人驱动。
    ///
    /// 现在本类实现 <c>IGameModule</c>：
    ///   - 框架侧（AOT）可以持有 <c>IGameModule</c> 引用并统一驱动
    ///   - 业务侧（热更）继续用方便同步钩子的基类
    /// 两套抽象合并为一套，不再有二选一的困惑。
    ///
    /// 状态机由基类维护，模块不需要自己记 <see cref="State"/>。
    /// </summary>
    public abstract class BusinessModuleBase : IGameModule, IUpdatableModule
    {
        /// <summary>模块名，用于日志与依赖声明。同时满足 <see cref="IGameModule.Name"/>。</summary>
        public abstract string ModuleName { get; }

        public string Name => ModuleName;

        public ModuleState State { get; private set; } = ModuleState.Created;

        /// <summary>
        /// 一次性初始化：注册服务、订阅事件、创建数据分片。
        ///
        /// 默认空实现。需要异步准备（读表、连服）的模块重写它。
        /// 不要在这里做进入态的事——那是 <see cref="OnEnter"/> 的职责。
        /// </summary>
        public virtual UniTask InitializeAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (State == ModuleState.Created) State = ModuleState.Initialized;
            return UniTask.CompletedTask;
        }

        // 宿主和直接 Enter 都等待同一个初始化逻辑。派生类覆写时可省略 base 调用。
        async UniTask IGameModule.InitializeAsync(CancellationToken ct)
        {
            if (State != ModuleState.Created) return;
            ct.ThrowIfCancellationRequested();
            try
            {
                await InitializeAsync(ct);
                ct.ThrowIfCancellationRequested();
                if (State == ModuleState.Created) State = ModuleState.Initialized;
            }
            catch
            {
                // 派生类可能先调用 base，再异步加载失败。
                if (State == ModuleState.Initialized) State = ModuleState.Created;
                throw;
            }
        }

        /// <summary>进入模块（登录后 / 切场景后调用）。幂等：重复调用只记一次。</summary>
        public async UniTask EnterAsync(CancellationToken ct)
        {
            if (State == ModuleState.Disposed)
            {
                NovaLog.Warn(LogChannel.Business, "module.enter.after_dispose",
                    new[] { new LogField("module", ModuleName) });
                return;
            }

            if (State == ModuleState.Entered) return;

            if (State == ModuleState.Created)
                await ((IGameModule)this).InitializeAsync(ct);

            ct.ThrowIfCancellationRequested();
            if (State != ModuleState.Initialized) return;
            // OnEnter 失败时恢复到 Initialized，避免失败模块残留 Entered 状态。
            // 这也让宿主可以在依赖修复后重试进入，而不会驱动半初始化模块。
            try
            {
                OnEnter();
            }
            catch
            {
                if (State == ModuleState.Entered)
                    State = ModuleState.Initialized;
                throw;
            }

            // 成功返回后才允许每帧更新，保留 OnEnter 主动 Dispose 的终态。
            if (State == ModuleState.Initialized) State = ModuleState.Entered;
        }

        /// <summary>离开并释放。幂等。</summary>
        public void Dispose()
        {
            if (State == ModuleState.Disposed) return;

            State = ModuleState.Disposed;
            OnLeave();
        }

        /// <summary>进入模块（登录后 / 切场景后调用）。</summary>
        public virtual void OnEnter() { }

        /// <summary>离开模块（切场景 / 登出）。</summary>
        public virtual void OnLeave() { }

        /// <summary>每帧更新。默认空实现，需要的模块才重写。</summary>
        public virtual void OnUpdate(float deltaTime) { }

        /// <summary>
        /// <see cref="IUpdatableModule"/> 的实现：把宿主的帧回调转给 <see cref="OnUpdate"/>。
        ///
        /// 只有处于 Entered 状态的模块才会收到 Tick（由 ModuleManager 判断），
        /// 所以这里不需要再校验状态。
        /// </summary>
        void IUpdatableModule.Tick(float deltaTime) => OnUpdate(deltaTime);

        /// <summary>模块日志。</summary>
        protected void Log(string message, params LogField[] fields)
            => NovaLog.Info(LogChannel.Business, ModuleName + "." + message, fields);
    }
}
