using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Diagnostics;
using Nova.Core.Logging;
using Nova.Framework.Events;

namespace Nova.Framework.Data
{
    /// <summary>
    /// 应用在 INovaApplication.Register 中显式登记业务分片。
    /// 与 IPlayerStore 共用同一仓库，注册后由模块按需加载。
    /// </summary>
    public interface IPlayerPartRegistry
    {
        void Register(IPartData part);
        void Register<T>() where T : class, IPartData, new();
    }

    /// <summary>
    /// 玩家数据统一入口。
    /// 1. 框架内分片通过 [Part("key")] 扫描，应用分片通过 IPlayerPartRegistry 注册。
    /// 2. 懒加载：没被访问的 Part 不加载，减少登录耗时。
    /// 3. 脏标记合并：一次网络包改 10 处数据，只触发 1 次 UI 刷新事件。
    /// 4. 重置策略显式声明，未声明默认 Full。
    /// </summary>
    public interface IPlayerStore
    {
        /// <summary>取 Part 实例（可能尚未加载数据）。</summary>
        T Part<T>() where T : class, IPartData;

        /// <summary>确保 Part 已加载，返回实例。</summary>
        UniTask<T> LoadAsync<T>(CancellationToken ct = default) where T : class, IPartData;

        /// <summary>加载全部已注册 Part（登录后调用）。</summary>
        UniTask LoadAllAsync(CancellationToken ct = default);

        /// <summary>标记脏数据。</summary>
        void MarkDirty();

        /// <summary>提交脏数据并派发一次刷新事件（合并多次修改）。</summary>
        void Commit();

        bool HasDirty { get; }

        /// <summary>按策略重置。ResetPolicy 小于等于 upTo 的 Part 会被清空。</summary>
        void Reset(ResetPolicy upTo, string reason = null);

        int PartCount { get; }
        int LoadedCount { get; }
    }

    public sealed class PlayerStore : IPlayerStore, IPlayerPartRegistry, IDisposable
    {
        private readonly IEventBus _events;
        private readonly Dictionary<Type, IPartData> _parts = new Dictionary<Type, IPartData>();
        private readonly List<IPartData> _ordered = new List<IPartData>();
        private bool _dirty;
        private bool _disposed;

        public PlayerStore(IEventBus events = null) => _events = events;

        public bool HasDirty => _dirty;

        public int PartCount => _parts.Count;

        public int LoadedCount
        {
            get
            {
                var n = 0;
                for (var i = 0; i < _ordered.Count; i++)
                    if (_ordered[i].IsLoaded) n++;
                return n;
            }
        }

        // ── 注册 ─────────────────────────────────────────────

        public void Register(IPartData part)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PlayerStore));
            if (part == null) throw new ArgumentNullException(nameof(part));

            var type = part.GetType();

            if (_parts.ContainsKey(type))
            {
                NovaLog.Warn(LogChannel.Data, "data.part.duplicated",
                    new[] { new LogField("type", type.Name) });
                return;
            }

            var key = ResolveKey(type);
            if (part is PartDataBase basePart) basePart.Attach(this, key);

            _parts[type] = part;
            _ordered.Add(part);

            NovaLog.Info(LogChannel.Data, "data.part.registered",
                new[]
                {
                    new LogField("type", type.Name),
                    new LogField("key", key),
                });
        }

        public void Register<T>() where T : class, IPartData, new() => Register(new T());

        /// <summary>
        /// 扫描程序集，自动注册所有带 [Part] 的 Part 类型。
        /// 新增玩法只需新增一个类，不需要改这里。
        /// </summary>
        public int RegisterFromAssembly(Assembly assembly)
        {
            if (assembly == null) throw new ArgumentNullException(nameof(assembly));

            var count = 0;

            foreach (var type in assembly.GetTypes())
            {
                if (type.IsAbstract || type.IsInterface) continue;
                if (!typeof(IPartData).IsAssignableFrom(type)) continue;
                if (type.GetCustomAttribute<PartAttribute>() == null) continue;
                if (type.GetConstructor(Type.EmptyTypes) == null)
                {
                    NovaLog.Warn(LogChannel.Data, "data.part.no_default_ctor",
                        new[] { new LogField("type", type.Name) });
                    continue;
                }

                if (_parts.ContainsKey(type)) continue;

                Register((IPartData)Activator.CreateInstance(type));
                count++;
            }

            NovaLog.Info(LogChannel.Data, "data.parts.discovered",
                new[] { new LogField("count", count), new LogField("total", _parts.Count) });

            return count;
        }

        private static string ResolveKey(Type type)
        {
            var attr = type.GetCustomAttribute<PartAttribute>();
            return attr != null ? attr.Key : type.Name;
        }

        // ── 访问 ─────────────────────────────────────────────

        public T Part<T>() where T : class, IPartData
        {
            if (_parts.TryGetValue(typeof(T), out var part)) return (T)part;

            NovaLog.Error(LogChannel.Data, "data.part.missing",
                new[] { new LogField("type", typeof(T).Name) });

            throw new KeyNotFoundException(typeof(T).FullName);
        }

        public async UniTask<T> LoadAsync<T>(CancellationToken ct = default) where T : class, IPartData
        {
            var part = Part<T>();

            if (!part.IsLoaded)
                await part.LoadAsync(ct);

            return part;
        }

        public async UniTask LoadAllAsync(CancellationToken ct = default)
        {
            using var span = Trace.Begin("data.load_all", "store");

            var loaded = 0;
            var failures = new List<Exception>();

            for (var i = 0; i < _ordered.Count; i++)
            {
                var part = _ordered[i];
                if (part.IsLoaded) continue;

                try
                {
                    await part.LoadAsync(ct);
                    loaded++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    NovaLog.Error(LogChannel.Data, "data.part.load_failed",
                        new[]
                        {
                            new LogField("part", part.PartKey),
                            new LogField("error", ex.Message),
                        });
                    failures.Add(new InvalidOperationException(
                        $"Failed to load player data part '{part.PartKey}'.", ex));
                }
            }

            span.AddField("loaded", loaded);
            span.AddField("failed", failures.Count);

            if (failures.Count > 0)
                throw new AggregateException(
                    $"Failed to load {failures.Count} player data part(s).", failures);
        }

        // ── 脏标记与提交 ─────────────────────────────────────

        public void MarkDirty() => _dirty = true;

        public void Commit()
        {
            if (!_dirty) return;

            using var span = Trace.Begin("data.commit", "store");
            _dirty = false;

            // 一次提交只派发一次事件：网络包改 10 处数据 → UI 只刷新 1 次。
            _events?.Publish(new GameEvents.DataCommitted(LoadedCount, PartCount));

            span.AddField("loaded", LoadedCount);
            span.AddField("total", PartCount);
        }

        // ── 重置 ─────────────────────────────────────────────

        public void Reset(ResetPolicy upTo, string reason = null)
        {
            using var span = Trace.Begin("data.reset", upTo.ToString());

            var cleared = 0;

            for (var i = 0; i < _ordered.Count; i++)
            {
                var part = _ordered[i];
                if (part.ResetPolicy > upTo) continue;

                SafeCall.Run(part.Clear, $"data.reset:{part.PartKey}", LogChannel.Data);
                cleared++;
            }

            _dirty = true;

            _events?.Publish(new GameEvents.DataReset((int)upTo, cleared, reason));

            NovaLog.Info(LogChannel.Data, "data.reset",
                new[]
                {
                    new LogField("upTo", upTo.ToString()),
                    new LogField("cleared", cleared),
                    new LogField("reason", reason ?? "-"),
                });

            span.AddField("cleared", cleared);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            for (var i = 0; i < _ordered.Count; i++)
                SafeCall.Run(_ordered[i].Clear, "data.dispose", LogChannel.Data);

            _parts.Clear();
            _ordered.Clear();
        }
    }
}
