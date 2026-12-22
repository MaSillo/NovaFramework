using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.DI;
using Nova.Core.Logging;

namespace Nova.Framework.Services
{
    /// <summary>
    /// 业务模块宿主：按依赖顺序初始化 / 进入 / 释放一组 <see cref="IGameModule"/>。
    ///
    /// 为什么需要它：
    ///
    /// <see cref="IGameModule"/> 之前**零实现、零驱动**——接口摆在那里，
    /// 既没有人实现它，也没有框架代码调用它的 Initialize/Enter/Dispose。
    /// 状态机（Created → Initialized → Entered → Disposed）永远停在 Created。
    ///
    /// 有了宿主，模块的生命周期有了唯一入口，业务侧只需要 Register 一下，
    /// 顺序、异常隔离、释放都由框架负责。
    ///
    /// 依赖顺序来自模块类上的 <see cref="GameModuleAttribute.Depends"/>，
    /// 用拓扑排序求解；存在环时直接抛异常并打印完整环路径。
    /// </summary>
    [Service("modules")]
    public sealed class ModuleManager : IModuleManager, IDisposable
    {
        private sealed class Entry
        {
            public IGameModule Module;
            public string[] Depends;
            public bool InitSucceeded;
            public bool EnterSucceeded;
            public string Failure;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Dictionary<string, Entry> _byName = new Dictionary<string, Entry>(StringComparer.Ordinal);

        public int Count => _entries.Count;

        /// <summary>本轮生命周期执行中是否有模块初始化或进入失败。</summary>
        public bool HasFailures
        {
            get
            {
                foreach (var entry in _entries)
                    if (!string.IsNullOrEmpty(entry.Failure)) return true;
                return false;
            }
        }

        /// <summary>返回失败模块名和最近一次错误，供启动报告与 AI 诊断读取。</summary>
        public IReadOnlyList<ModuleFailure> Failures
        {
            get
            {
                var result = new List<ModuleFailure>();
                foreach (var entry in _entries)
                    if (!string.IsNullOrEmpty(entry.Failure))
                        result.Add(new ModuleFailure(entry.Module.Name, entry.Failure));
                return result;
            }
        }

        public IReadOnlyList<IGameModule> Modules
        {
            get
            {
                var list = new List<IGameModule>(_entries.Count);
                foreach (var e in _entries) list.Add(e.Module);
                return list;
            }
        }

        /// <summary>
        /// 注册模块。重复名会被拒绝——同名模块无法区分日志与依赖。
        /// </summary>
        public void Register(IGameModule module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));

            var name = module.Name;

            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("module name is empty", nameof(module));

            if (_byName.ContainsKey(name))
                throw new InvalidOperationException($"module '{name}' already registered");

            var attribute = module.GetType().GetCustomAttributes(typeof(GameModuleAttribute), false);
            var depends = Array.Empty<string>();

            if (attribute.Length > 0 && attribute[0] is GameModuleAttribute meta)
                depends = meta.Depends ?? Array.Empty<string>();

            var entry = new Entry { Module = module, Depends = depends };

            _entries.Add(entry);
            _byName[name] = entry;
        }

        public bool Contains(string moduleName)
            => !string.IsNullOrEmpty(moduleName) && _byName.ContainsKey(moduleName);

        public ModuleState StateOf(string moduleName)
            => _byName.TryGetValue(moduleName ?? string.Empty, out var e) ? e.Module.State : ModuleState.Created;

        /// <summary>
        /// 按依赖顺序初始化全部模块。失败只影响当前模块和依赖它的模块。
        /// </summary>
        public async UniTask InitializeAllAsync(CancellationToken ct)
        {
            var ordered = SortByDependency();

            foreach (var entry in ordered)
            {
                ct.ThrowIfCancellationRequested();

                if (entry.InitSucceeded) continue;
                entry.Failure = null;
                var failedDependency = FindFailedDependency(entry, requireEntered: false);
                if (failedDependency != null)
                {
                    entry.Failure = "initialize: dependency failed '" + failedDependency + "'";
                    NovaLog.Error(LogChannel.Business, "module.init.dependency_failed",
                        new[]
                        {
                            new LogField("module", entry.Module.Name),
                            new LogField("dependency", failedDependency),
                        });
                    continue;
                }

                var started = DateTime.UtcNow;

                try
                {
                    await entry.Module.InitializeAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    if (entry.Module.State == ModuleState.Disposed)
                        throw new ObjectDisposedException(entry.Module.Name);
                    if (entry.Module.State != ModuleState.Initialized && entry.Module.State != ModuleState.Entered)
                        throw new InvalidOperationException($"Module '{entry.Module.Name}' did not initialize ({entry.Module.State}).");
                    entry.InitSucceeded = true;

                    NovaLog.Info(LogChannel.Business, "module.initialized",
                        new[]
                        {
                            new LogField("module", entry.Module.Name),
                            new LogField("ms", Math.Round((DateTime.UtcNow - started).TotalMilliseconds, 2)),
                        });
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    entry.InitSucceeded = false;
                    entry.Failure = "initialize: " + ex.GetType().Name + ": " + ex.Message;

                    // 失败隔离：一个模块挂掉不应该让整个游戏起不来。
                    NovaLog.Error(LogChannel.Business, "module.init.failed",
                        new[]
                        {
                            new LogField("module", entry.Module.Name),
                            new LogField("error", ex.GetType().Name + ": " + ex.Message),
                        });
                }
            }
        }

        /// <summary>按依赖顺序进入已初始化模块。失败的依赖和模块会被跳过。</summary>
        public async UniTask EnterAllAsync(CancellationToken ct)
        {
            foreach (var entry in SortByDependency())
            {
                ct.ThrowIfCancellationRequested();

                if (!entry.InitSucceeded || entry.EnterSucceeded) continue;
                entry.Failure = null;

                var failedDependency = FindFailedDependency(entry, requireEntered: true);
                if (failedDependency != null)
                {
                    entry.Failure = "enter: dependency failed '" + failedDependency + "'";
                    NovaLog.Error(LogChannel.Business, "module.enter.dependency_failed",
                        new[]
                        {
                            new LogField("module", entry.Module.Name),
                            new LogField("dependency", failedDependency),
                        });
                    continue;
                }

                var started = DateTime.UtcNow;

                try
                {
                    await entry.Module.EnterAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    if (entry.Module.State != ModuleState.Entered)
                        throw new InvalidOperationException($"Module '{entry.Module.Name}' did not enter ({entry.Module.State}).");
                    entry.EnterSucceeded = true;

                    NovaLog.Info(LogChannel.Business, "module.entered",
                        new[]
                        {
                            new LogField("module", entry.Module.Name),
                            new LogField("state", entry.Module.State.ToString()),
                            new LogField("ms", Math.Round((DateTime.UtcNow - started).TotalMilliseconds, 2)),
                        });
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    entry.EnterSucceeded = false;
                    // 保护不受控的 IGameModule 实现。即使它在抛异常前把状态写成
                    // Entered，也必须立即释放，防止后续更新误把它当成活跃模块。
                    if (entry.Module.State == ModuleState.Entered)
                    {
                        try { entry.Module.Dispose(); }
                        catch (Exception disposeError)
                        {
                            NovaLog.SafeError(LogChannel.Business, "module.enter.rollback_failed",
                                ("module", entry.Module.Name), ("error", disposeError.Message));
                        }
                    }
                    entry.Failure = "enter: " + ex.GetType().Name + ": " + ex.Message;
                    NovaLog.Error(LogChannel.Business, "module.enter.failed",
                        new[]
                        {
                            new LogField("module", entry.Module.Name),
                            new LogField("error", ex.GetType().Name + ": " + ex.Message),
                        });
                }
            }
        }

        private string FindFailedDependency(Entry entry, bool requireEntered)
        {
            foreach (var dependencyName in entry.Depends)
            {
                var dependency = _byName[dependencyName];
                if (!dependency.InitSucceeded || dependency.Module.State == ModuleState.Disposed ||
                    (requireEntered && (!dependency.EnterSucceeded || dependency.Module.State != ModuleState.Entered)))
                    return dependencyName;
            }
            return null;
        }

        /// <summary>
        /// 驱动模块的每帧更新。
        ///
        /// 只有继承了 BusinessModuleBase 这类带 OnUpdate 的模块才需要每帧调用，
        /// 所以这里做类型判断而不是往 IGameModule 里硬塞 Update——
        /// 不是所有模块都需要帧驱动，接口不该为少数派加负担。
        /// </summary>
        public void Update(float deltaTime)
        {
            foreach (var entry in _entries)
            {
                if (!entry.EnterSucceeded || entry.Module.State != ModuleState.Entered) continue;

                var updatable = entry.Module as IUpdatableModule;
                if (updatable == null) continue;

                // 单个模块的帧逻辑异常不能拖垮整帧。
                try
                {
                    updatable.Tick(deltaTime);
                }
                catch (Exception ex)
                {
                    NovaLog.SafeError(LogChannel.Business, "module.update.failed",
                        ("module", entry.Module.Name), ("error", ex.Message));
                }
            }
        }

        /// <summary>逆序释放（依赖方先于被依赖方销毁）。</summary>
        public void Dispose()
        {
            var ordered = SortByDependency();

            for (var i = ordered.Count - 1; i >= 0; i--)
            {
                try
                {
                    ordered[i].Module.Dispose();
                }
                catch (Exception ex)
                {
                    NovaLog.SafeError(LogChannel.Business, "module.dispose.failed",
                        ("module", ordered[i].Module.Name), ("error", ex.Message));
                }
            }

            _entries.Clear();
            _byName.Clear();
        }

        /// <summary>
        /// 拓扑排序。依赖名必须已注册，否则报错——拼错的依赖名不该静默通过。
        /// </summary>
        private List<Entry> SortByDependency()
        {
            var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0 未访问 1 访问中 2 完成
            var sorted = new List<Entry>();
            var stack = new List<string>();

            void Visit(Entry entry)
            {
                var name = entry.Module.Name;

                state.TryGetValue(name, out var s);
                if (s == 2) return;

                if (s == 1)
                {
                    var cycle = string.Join(" -> ", BuildCycle(stack, name));
                    throw new InvalidOperationException("module dependency cycle: " + cycle);
                }

                state[name] = 1;
                stack.Add(name);

                foreach (var dep in entry.Depends)
                {
                    if (!_byName.TryGetValue(dep, out var depEntry))
                        throw new InvalidOperationException(
                            $"module '{name}' depends on '{dep}', which is not registered");

                    Visit(depEntry);
                }

                stack.RemoveAt(stack.Count - 1);
                state[name] = 2;
                sorted.Add(entry);
            }

            foreach (var entry in _entries) Visit(entry);
            return sorted;
        }

        private static List<string> BuildCycle(List<string> stack, string repeat)
        {
            var result = new List<string>();
            var started = false;

            foreach (var name in stack)
            {
                if (!started && name == repeat) started = true;
                if (started) result.Add(name);
            }

            result.Add(repeat);
            return result;
        }
    }

    /// <summary>模块宿主契约。</summary>
    public interface IModuleManager
    {
        int Count { get; }
        bool HasFailures { get; }
        IReadOnlyList<ModuleFailure> Failures { get; }
        IReadOnlyList<IGameModule> Modules { get; }

        void Register(IGameModule module);
        bool Contains(string moduleName);
        ModuleState StateOf(string moduleName);

        UniTask InitializeAllAsync(CancellationToken ct);
        UniTask EnterAllAsync(CancellationToken ct);
        void Update(float deltaTime);
    }

    public readonly struct ModuleFailure
    {
        public ModuleFailure(string module, string error)
        {
            Module = module;
            Error = error;
        }

        public string Module { get; }
        public string Error { get; }
    }

    /// <summary>需要每帧驱动的模块实现这个。</summary>
    public interface IUpdatableModule
    {
        void Tick(float deltaTime);
    }
}
