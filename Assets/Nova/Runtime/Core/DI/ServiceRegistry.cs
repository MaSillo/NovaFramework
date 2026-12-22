using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Nova.Core.Logging;

namespace Nova.Core.DI
{
    public enum ServiceLifetime
    {
        Singleton = 0,
        Transient = 1,
    }

    /// <summary>
    /// 声明一个可被 <see cref="ServiceRegistry"/> 自动注册的服务。
    ///
    /// 为什么需要它：手动在启动步骤里 new 服务 + Register，会让「初始化顺序」
    /// 隐含在代码书写顺序里。加一个服务就要想「该插在第几行」，
    /// 插错了表现为运行期 Resolve 失败，而不是编译错误。
    ///
    /// [Service] 把顺序变成**声明式**的：每个服务声明自己依赖谁（<see cref="After"/>），
    /// 由容器做拓扑排序。顺序错了启动期就抛异常并打印完整依赖链。
    ///
    /// 适用范围：构造函数参数**全部来自容器或带默认值**的服务。
    /// 需要 Unity 对象（Transform / GameObject）的服务无法自动构造，仍需手动注册。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class ServiceAttribute : Attribute
    {
        public ServiceAttribute(string name) => Name = name;

        /// <summary>服务唯一名，全局不可重复。</summary>
        public string Name { get; }

        public ServiceLifetime Lifetime { get; set; } = ServiceLifetime.Singleton;

        /// <summary>必须在本服务之前完成初始化的服务名。缺失会导致启动期报错。</summary>
        public string[] After { get; set; } = Array.Empty<string>();

        /// <summary>
        /// 以哪个契约（接口）注册。null 表示按实现类型注册。
        ///
        /// 为什么需要：业务代码 Resolve&lt;ILangService&gt;() 而不是 Resolve&lt;LangService&gt;()，
        /// 若只按实现类型注册，接口解析会失败。
        /// </summary>
        public Type As { get; set; }
    }

    public interface IServiceRegistry
    {
        void RegisterNamed(string name, object instance);
        void Register<TContract>(TContract instance) where TContract : class;

        bool Contains(string name);
        bool TryResolve<TContract>(out TContract service) where TContract : class;
        TContract Resolve<TContract>() where TContract : class;
        object ResolveNamed(string name);

        /// <summary>按初始化顺序的逆序释放，保证依赖方先于被依赖方销毁。</summary>
        void DisposeAll();
    }

    public sealed class ServiceRegistry : IServiceRegistry, IDisposable
    {
        /// <summary>一条注册记录。Singleton 存实例，Transient 存工厂。</summary>
        private sealed class Registration
        {
            public ServiceLifetime Lifetime;
            public object Singleton;
            public Func<object> Factory;
        }

        private readonly Dictionary<string, Registration> _byName = new(StringComparer.Ordinal);
        private readonly Dictionary<Type, Registration> _byType = new();
        private readonly List<object> _initOrder = new();
        private bool _disposed;

        /// <summary>已构造的实例数（含 Transient 每次新建），供调试面板观察。</summary>
        public int InstantiationCount { get; private set; }

        public void RegisterNamed(string name, object instance)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("service name is empty", nameof(name));
            if (instance == null)
                throw new ArgumentNullException(nameof(instance));
            if (_byName.ContainsKey(name))
                throw new InvalidOperationException($"service '{name}' already registered");

            var registration = new Registration
            {
                Lifetime = ServiceLifetime.Singleton,
                Singleton = instance,
            };

            _byName.Add(name, registration);
            _initOrder.Add(instance);
            MapType(instance.GetType(), registration);
        }

        public void Register<TContract>(TContract instance) where TContract : class
        {
            if (instance == null) throw new ArgumentNullException(nameof(instance));

            var registration = new Registration
            {
                Lifetime = ServiceLifetime.Singleton,
                Singleton = instance,
            };

            _byType[typeof(TContract)] = registration;
            _initOrder.Add(instance);

            foreach (var iface in instance.GetType().GetInterfaces())
                _byType[iface] = registration;
        }

        /// <summary>
        /// 注册一个工厂。Transient 每次 Resolve 都调用工厂新建实例。
        /// </summary>
        public void RegisterFactory<TContract>(Func<TContract> factory, ServiceLifetime lifetime = ServiceLifetime.Singleton)
            where TContract : class
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));

            var registration = new Registration
            {
                Lifetime = lifetime,
                Factory = () => factory(),
            };

            if (lifetime == ServiceLifetime.Singleton)
                registration.Singleton = factory();

            _byType[typeof(TContract)] = registration;
            // Transient 实例没有容器生命周期，不能把 null 放进释放序列。
            // Singleton 才需要在 DisposeAll 中按注册逆序释放。
            if (registration.Singleton != null)
                _initOrder.Add(registration.Singleton);
        }

        public bool Contains(string name) => _byName.ContainsKey(name);

        public bool TryResolve<TContract>(out TContract service) where TContract : class
        {
            if (_byType.TryGetValue(typeof(TContract), out var found))
            {
                service = (TContract)Materialize(found);
                return service != null;
            }

            service = null;
            return false;
        }

        public TContract Resolve<TContract>() where TContract : class
        {
            if (TryResolve(out TContract service)) return service;
            throw new ServiceNotRegisteredException(typeof(TContract).FullName);
        }

        public object ResolveNamed(string name)
        {
            if (_byName.TryGetValue(name, out var found)) return Materialize(found);
            throw new ServiceNotRegisteredException(name);
        }

        /// <summary>Singleton 直接返回，Transient 每次新建。</summary>
        private object Materialize(Registration registration)
        {
            if (registration.Lifetime == ServiceLifetime.Singleton) return registration.Singleton;

            InstantiationCount++;
            return registration.Factory?.Invoke();
        }

        private void MapType(Type type, Registration registration)
        {
            _byType[type] = registration;

            foreach (var iface in type.GetInterfaces())
                _byType[iface] = registration;
        }

        public void DisposeAll()
        {
            if (_disposed) return;
            _disposed = true;

            for (var i = _initOrder.Count - 1; i >= 0; i--)
            {
                if (_initOrder[i] is not IDisposable disposable) continue;
                try
                {
                    disposable.Dispose();
                }
                catch (Exception ex)
                {
                    // 释放阶段不允许因单个服务异常中断其余服务。
                    NovaLog.SafeError(LogChannel.Core, "service.dispose.failed",
                        ("service", _initOrder[i].GetType().Name), ("error", ex.Message));
                }
            }

            _byName.Clear();
            _byType.Clear();
            _initOrder.Clear();
        }

        public void Dispose() => DisposeAll();

        // ────────────────────────────────────────────────────────────────
        // 自动注册：从程序集收集 [Service]，做拓扑排序，检测依赖环。
        // ────────────────────────────────────────────────────────────────

        public static IReadOnlyList<(string Name, Type Type, ServiceAttribute Meta)> Collect(Assembly assembly)
        {
            var result = new List<(string, Type, ServiceAttribute)>();

            foreach (var type in assembly.GetTypes())
            {
                if (type.IsAbstract || type.IsInterface) continue;
                var meta = type.GetCustomAttribute<ServiceAttribute>();
                if (meta == null) continue;
                result.Add((meta.Name, type, meta));
            }

            // 按名字排序，保证不同机器上反射返回顺序不同也能得到一致结果。
            return result.OrderBy(s => s.Item1, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// 按 After 依赖做拓扑排序。存在环时抛出并给出完整环路径。
        /// </summary>
        public static IReadOnlyList<(string Name, Type Type, ServiceAttribute Meta)> SortByDependency(
            IReadOnlyList<(string Name, Type Type, ServiceAttribute Meta)> services)
        {
            var byName = services.ToDictionary(s => s.Name, s => s, StringComparer.Ordinal);
            var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0 未访问 / 1 访问中 / 2 完成
            var sorted = new List<(string, Type, ServiceAttribute)>();
            var stack = new List<string>();

            void Visit(string name)
            {
                if (!byName.TryGetValue(name, out var node))
                    throw new ServiceNotRegisteredException(name);

                state.TryGetValue(name, out var s);
                if (s == 2) return;
                if (s == 1)
                {
                    var cycle = string.Join(" -> ", stack.SkipWhile(x => x != name).Append(name));
                    throw new InvalidOperationException($"service dependency cycle: {cycle}");
                }

                state[name] = 1;
                stack.Add(name);

                foreach (var dep in node.Meta.After ?? Array.Empty<string>())
                    Visit(dep);

                stack.RemoveAt(stack.Count - 1);
                state[name] = 2;
                sorted.Add(node);
            }

            foreach (var service in services) Visit(service.Name);
            return sorted;
        }

        /// <summary>
        /// 扫描程序集，按依赖顺序自动构造并注册所有 [Service]。
        ///
        /// 构造规则（构造函数注入）：
        ///   1. 优先选参数最多的公开构造函数（依赖最完整）
        ///   2. 每个参数：能从容器解析就注入；否则若有默认值用默认值
        ///   3. 有一个参数既解析不到又没默认值 → 换下一个构造函数
        ///   4. 全部构造函数都不可用 → 抛异常并说明缺哪个依赖
        ///
        /// 这条规则让 `LangService(IEventBus events = null)` 这种
        /// 「依赖可选」的写法自然工作：注册了 IEventBus 就注入，没注册就用 null。
        /// </summary>
        /// <param name="assembly">要扫描的程序集。</param>
        /// <param name="onRegistered">每注册一个服务后的回调，用于日志。</param>
        /// <returns>按初始化顺序注册的服务名。</returns>
        public IReadOnlyList<string> AutoRegister(
            Assembly assembly,
            Action<string, Type, float> onRegistered = null)
        {
            var collected = Collect(assembly);
            var sorted = SortByDependency(collected);
            var registered = new List<string>();

            foreach (var (name, type, meta) in sorted)
            {
                if (_byName.ContainsKey(name))
                    throw new InvalidOperationException($"service '{name}' already registered");

                var registration = new Registration
                {
                    Lifetime = meta.Lifetime,
                };

                // Singleton 在启动期构造一次并记入释放序列。Transient 保留工厂，
                // 每次 Resolve 都按当前容器依赖创建，避免首次构造后 Factory 为空。
                var started = DateTime.UtcNow;
                if (meta.Lifetime == ServiceLifetime.Singleton)
                {
                    registration.Singleton = Construct(type, name);
                }
                else
                {
                    registration.Factory = () => Construct(type, name);
                }
                var elapsed = (float)(DateTime.UtcNow - started).TotalMilliseconds;

                _byName[name] = registration;
                if (registration.Singleton != null)
                    _initOrder.Add(registration.Singleton);

                // 优先按声明的契约注册，否则按实现类型 + 全部接口。
                if (meta.As != null)
                    _byType[meta.As] = registration;

                MapType(type, registration);

                registered.Add(name);
                onRegistered?.Invoke(name, type, elapsed);
            }

            return registered;
        }

        /// <summary>按构造函数注入规则创建实例。</summary>
        private object Construct(Type type, string serviceName)
        {
            var ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                            .OrderByDescending(c => c.GetParameters().Length)
                            .ToList();

            if (ctors.Count == 0)
                throw new InvalidOperationException(
                    $"service '{serviceName}' ({type.Name}) 没有公开构造函数，无法自动注册");

            var missing = new List<string>();

            foreach (var ctor in ctors)
            {
                var parameters = ctor.GetParameters();
                var args = new object[parameters.Length];
                var ok = true;

                for (var i = 0; i < parameters.Length; i++)
                {
                    var parameter = parameters[i];

                    if (TryResolveParameter(parameter.ParameterType, out var dependency))
                    {
                        args[i] = dependency;
                        continue;
                    }

                    if (parameter.HasDefaultValue)
                    {
                        args[i] = parameter.DefaultValue;
                        continue;
                    }

                    missing.Add($"{parameter.ParameterType.Name} {parameter.Name}");
                    ok = false;
                    break;
                }

                if (ok)
                {
                    InstantiationCount++;
                    return ctor.Invoke(args);
                }
            }

            throw new InvalidOperationException(
                $"service '{serviceName}' ({type.Name}) 无法构造，缺少依赖：{string.Join(", ", missing.Distinct())}");
        }

        /// <summary>按类型解析参数。接口与具体类型都从同一张表取。</summary>
        private bool TryResolveParameter(Type parameterType, out object dependency)
        {
            if (_byType.TryGetValue(parameterType, out var registration))
            {
                dependency = Materialize(registration);
                return dependency != null;
            }

            dependency = null;
            return false;
        }
    }

    public sealed class ServiceNotRegisteredException : Exception
    {
        public ServiceNotRegisteredException(string name)
            : base($"service '{name}' is not registered") { }
    }
}
