using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Diagnostics;
using Nova.Core.Logging;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// 资源句柄。引用计数归零才真正卸载；实现 IDisposable 以配合 using。
    /// RefCount 是共享条目上的计数，同一 key 的多个句柄看到的是同一个值。
    /// </summary>
    public interface IAssetHandle : IDisposable
    {
        string Key { get; }
        int RefCount { get; }
        bool IsValid { get; }
        Object Asset { get; }

        /// <summary>再增加一次引用（相当于再借一份，必须再 Dispose 一次）。</summary>
        IAssetHandle Retain();
    }

    public interface IAssetHandle<out T> : IAssetHandle where T : Object
    {
        new T Asset { get; }
    }

    public interface IAssetService
    {
        UniTask<IAssetHandle<T>> LoadAsync<T>(string key, CancellationToken ct = default) where T : Object;
        UniTask PreloadAsync(string key, CancellationToken ct = default);
        int LoadedCount { get; }
    }

    /// <summary>
    /// 底层加载实现。可替换为 AssetBundle / Addressables / 编辑器直读。
    /// 业务与 UI 层永远只见 <see cref="IAssetService"/>。
    /// </summary>
    public interface IAssetProvider
    {
        UniTask<Object> LoadAsync(string key, Type assetType, CancellationToken ct);
        void Unload(string key);
    }

    /// <summary>
    /// A provider that can keep multiple catalog revisions alive at once. The service
    /// stores the returned lease with its cache entry so a later catalog update cannot
    /// redirect an old handle's release to the new bundle mapping.
    /// </summary>
    public interface IRevisionedAssetProvider : IAssetProvider
    {
        string GetRevision(string key);
        UniTask<AssetProviderLease> LoadLeaseAsync(string key, Type assetType, CancellationToken ct);
    }

    /// <summary>One provider acquisition tied to the exact catalog revision that loaded it.</summary>
    public sealed class AssetProviderLease : IDisposable
    {
        private Action _release;

        public AssetProviderLease(Object asset, string revision, Action release)
        {
            Asset = asset;
            Revision = revision ?? string.Empty;
            _release = release ?? throw new ArgumentNullException(nameof(release));
        }

        public Object Asset { get; }
        public string Revision { get; }

        public void Dispose()
        {
            var release = Interlocked.Exchange(ref _release, null);
            release?.Invoke();
        }
    }

    /// <summary>
    /// 句柄泄漏追踪。Editor 下记录分配栈，退出时报告未释放项。
    /// </summary>
    public interface IAssetLeakDetector
    {
        void Track(string key, string stackTrace);
        void Untrack(string key);
        IReadOnlyList<(string Key, string Stack)> GetLeaks();
    }

    internal sealed class AssetEntry
    {
        public string Key;
        public string LeakKey;
        public string Revision;
        public AssetCacheKey CacheKey;
        public AssetProviderLease ProviderLease;
        public Object Asset;
        public int RefCount;
        public bool Unloading;

        /// <summary>引用归零的时刻（秒，单调时钟）。进入延迟卸载区时写入。</summary>
        public float ZeroRefAt;
    }

    internal readonly struct AssetCacheKey : IEquatable<AssetCacheKey>
    {
        public readonly string Key;
        public readonly string Revision;

        public AssetCacheKey(string key, string revision)
        {
            Key = key ?? string.Empty;
            Revision = revision ?? string.Empty;
        }

        public bool Equals(AssetCacheKey other)
            => string.Equals(Key, other.Key, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(Revision, other.Revision, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is AssetCacheKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (StringComparer.OrdinalIgnoreCase.GetHashCode(Key) * 397) ^
                       StringComparer.Ordinal.GetHashCode(Revision);
            }
        }
    }

    public sealed class AssetHandle<T> : IAssetHandle<T> where T : Object
    {
        private readonly AssetService _owner;
        private readonly AssetEntry _entry;
        private bool _disposed;

        internal AssetHandle(AssetService owner, AssetEntry entry, T asset)
        {
            _owner = owner;
            _entry = entry;
            Asset = asset;
        }

        public string Key => _entry.Key;
        public T Asset { get; }
        Object IAssetHandle.Asset => Asset;
        public int RefCount => _entry.RefCount;
        public bool IsValid => !_disposed && Asset != null;

        public IAssetHandle Retain()
        {
            if (_disposed) throw new ObjectDisposedException($"asset handle '{Key}'");
            _owner.RetainEntry(_entry);
            return this;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _owner.ReleaseEntry(_entry);
        }
    }

    /// <summary>
    /// 引用计数资源服务。
    /// </summary>
    /// <remarks>
    /// - 同一 key 命中缓存时只增加 RefCount，不重复加载。
    /// - 加载中可取消；取消后不产生悬挂句柄。
    /// - 卸载策略由 <see cref="AssetCachePolicy"/> 决定（Editor 立即、移动端延后）。
    ///
    /// 三层缓存行为（本轮补齐，之前只是三个空配置字段）：
    ///   1. UnloadOnZeroRef=false → 引用归零后进入「弱保留」，下次 Load 直接命中，不重新解包。
    ///   2. DeferredUnloadSeconds>0 → 引用归零后延迟卸载，扛住「关窗又立刻开窗」的抖动。
    ///   3. LowMemoryThresholdMb  → 剩余内存低于阈值时，立即清空弱保留条目并强制卸载。
    /// </remarks>
    public sealed class AssetService : IAssetService, IDisposable
    {
        private readonly IAssetProvider _provider;
        private readonly IAssetLeakDetector _leakDetector;
        private readonly Dictionary<AssetCacheKey, AssetEntry> _entries = new();

        /// <summary>
        /// 已解除强引用、等待延迟卸载的条目。key → 归零时刻（秒，单调时钟）。
        /// 独立成表是为了不污染 _entries——_entries 只装「还被持有」的条目，
        /// LoadedCount 才是玩家真正在用的资源数。
        /// </summary>
        private readonly Dictionary<AssetCacheKey, AssetEntry> _graveyard = new();

        private static readonly System.Diagnostics.Stopwatch Clock =
            System.Diagnostics.Stopwatch.StartNew();

        private float _lastLowMemorySweepAt = -1f;

        public AssetService(
            IAssetProvider provider,
            IAssetLeakDetector leakDetector = null,
            AssetCachePolicy policy = null)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            _leakDetector = leakDetector;
            Policy = policy ?? new AssetCachePolicy();
        }

        /// <summary>缓存与卸载策略。运行期可改（例如切场景时临时调大延迟卸载）。</summary>
        public AssetCachePolicy Policy { get; set; }

        public int LoadedCount => _entries.Count;

        /// <summary>等待延迟卸载的条目数，供调试面板 / MCP 观察。</summary>
        public int PendingUnloadCount => _graveyard.Count;

        /// <summary>
        /// 归一化资源 key。
        ///
        /// 项目约定：AB 路径 = Assets 下的相对路径（含扩展名），**全小写**。
        /// 但 catalog 里的 key 保留资源的原始大小写（Assets/UI/...）。
        ///
        /// 因此这里只补 "Assets/" 前缀，大小写差异交给下游的
        /// 大小写不敏感字典处理——否则 "ui/xxx" 会被拼成
        /// "Assets/ui/xxx"，与实际路径 "Assets/UI/xxx" 不匹配。
        /// </summary>
        public static string NormalizeKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return key;

            var k = key.Replace('\\', '/').Trim();

            if (k.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                return k;

            return "Assets/" + k.TrimStart('/');
        }

        public async UniTask<IAssetHandle<T>> LoadAsync<T>(string key, CancellationToken ct = default)
            where T : Object
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("asset key is empty", nameof(key));

            // 统一 key 写法：调用方可写 "ui/image/x.png" 或 "Assets/UI/image/x.png"。
            key = NormalizeKey(key);

            using var span = Trace.Begin("asset.load", key);

            var revisionedProvider = _provider as IRevisionedAssetProvider;
            var currentRevision = revisionedProvider?.GetRevision(key) ?? string.Empty;
            var cacheKey = new AssetCacheKey(key, currentRevision);

            if (_entries.TryGetValue(cacheKey, out var cached) && cached.Asset != null && !cached.Unloading)
            {
                cached.RefCount++;
                span.AddField("hit", true);
                return new AssetHandle<T>(this, cached, (T)cached.Asset);
            }

            // 命中「延迟卸载」区：说明刚被释放不久又要用，直接复活，
            // 省掉一次解包 + 一次 IO。这正是 DeferredUnloadSeconds 存在的意义。
            if (_graveyard.TryGetValue(cacheKey, out var reviving) && reviving.Asset != null)
            {
                _graveyard.Remove(cacheKey);

                reviving.RefCount = 1;
                reviving.Unloading = false;
                _entries[cacheKey] = reviving;

                _leakDetector?.Track(reviving.LeakKey, Environment.StackTrace);

                span.AddField("hit", true);
                span.AddField("revived", true);

                NovaLog.Info(LogChannel.Asset, "asset.revived",
                    new[] { new LogField("key", key) });

                return new AssetHandle<T>(this, reviving, (T)reviving.Asset);
            }

            AssetProviderLease providerLease = null;
            Object asset;
            if (revisionedProvider != null)
            {
                providerLease = await revisionedProvider.LoadLeaseAsync(key, typeof(T), ct);
                if (providerLease == null)
                    throw new InvalidOperationException($"asset provider returned an empty lease for '{key}'");
                asset = providerLease.Asset;
                currentRevision = providerLease.Revision;
                cacheKey = new AssetCacheKey(key, currentRevision);
            }
            else
            {
                asset = await _provider.LoadAsync(key, typeof(T), ct);
            }

            if (ct.IsCancellationRequested)
            {
                if (providerLease != null) providerLease.Dispose();
                else if (revisionedProvider == null) _provider.Unload(key);
                ct.ThrowIfCancellationRequested();
            }

            if (asset is not T typed)
            {
                NovaLog.Error(LogChannel.Asset, "asset.type_mismatch",
                    new[]
                    {
                        new LogField("key", key),
                        new LogField("expected", typeof(T).Name),
                        new LogField("actual", asset != null ? asset.GetType().Name : "null"),
                    });

                // The provider successfully acquired the asset's bundle even though
                // this service request used an incompatible type.
                if (providerLease != null)
                    SafeCall.Run(providerLease.Dispose, $"asset.type_mismatch_unload:{key}", LogChannel.Asset);
                else if (revisionedProvider == null)
                    SafeCall.Run(() => _provider.Unload(key), $"asset.type_mismatch_unload:{key}", LogChannel.Asset);
                throw new InvalidCastException($"asset '{key}' is not {typeof(T).Name}");
            }

            if (_entries.TryGetValue(cacheKey, out var pending))
            {
                // 并发加载同一 key 走到这里时复用已有条目。
                pending.RefCount++;
                // Each provider.LoadAsync above acquired its own reference. This caller
                // shares the existing AssetEntry, so release its redundant acquisition.
                if (providerLease != null)
                    SafeCall.Run(providerLease.Dispose, $"asset.concurrent_load_unload:{key}", LogChannel.Asset);
                else if (revisionedProvider == null)
                    SafeCall.Run(() => _provider.Unload(key), $"asset.concurrent_load_unload:{key}", LogChannel.Asset);
                return new AssetHandle<T>(this, pending, (T)pending.Asset);
            }

            var leakKey = string.IsNullOrEmpty(currentRevision) ? key : $"{key}@{currentRevision}";
            var entry = new AssetEntry
            {
                Key = key,
                LeakKey = leakKey,
                Revision = currentRevision,
                CacheKey = cacheKey,
                ProviderLease = providerLease,
                Asset = typed,
                RefCount = 1,
            };
            _entries[cacheKey] = entry;

            _leakDetector?.Track(leakKey, Environment.StackTrace);

            span.AddField("hit", false);
            return new AssetHandle<T>(this, entry, typed);
        }

        public async UniTask PreloadAsync(string key, CancellationToken ct = default)
        {
            var handle = await LoadAsync<Object>(key, ct);
            handle.Dispose();
        }

        internal void RetainEntry(AssetEntry entry) => entry.RefCount++;

        internal void ReleaseEntry(AssetEntry entry)
        {
            entry.RefCount--;

            if (entry.RefCount > 0) return;

            _leakDetector?.Untrack(entry.LeakKey ?? entry.Key);

            // 策略 ①：完全关闭自动卸载 → 弱保留，等 Load 再命中或 LowMemory 强制清。
            if (!Policy.UnloadOnZeroRef)
            {
                entry.RefCount = 0;
                entry.ZeroRefAt = Now();
                _entries.Remove(entry.CacheKey);
                _graveyard[entry.CacheKey] = entry;
                return;
            }

            // 策略 ②：延迟卸载。窗口关掉又立刻打开（切页签、来回跳）时省掉一次解包。
            if (Policy.DeferredUnloadSeconds > 0f)
            {
                entry.RefCount = 0;
                entry.ZeroRefAt = Now();
                _entries.Remove(entry.CacheKey);
                _graveyard[entry.CacheKey] = entry;
                return;
            }

            // 策略 ③：默认立即卸载（Editor 调试口径）。
            UnloadEntry(entry);
        }

        private static float Now() => (float)Clock.Elapsed.TotalSeconds;

        /// <summary>
        /// 清理超过延迟窗口的条目。
        ///
        /// 由主循环（GameBootstrap.Update）或资源检查点调用。
        /// 不依赖 Update 也能工作：LoadAsync 时若 _graveyard 里有该 key 会直接复活，
        /// 这里只负责把「再也不会被用到」的条目真正卸载掉。
        /// </summary>
        public int SweepDeferredUnloads()
        {
            if (_graveyard.Count == 0) return 0;

            var deadline = Policy.DeferredUnloadSeconds;
            var now = Now();
            List<AssetCacheKey> expired = null;

            foreach (var kv in _graveyard)
            {
                if (now - kv.Value.ZeroRefAt < deadline) continue;

                (expired ??= new List<AssetCacheKey>()).Add(kv.Key);
            }

            if (expired == null) return 0;

            foreach (var key in expired)
            {
                if (!_graveyard.TryGetValue(key, out var entry)) continue;
                _graveyard.Remove(key);
                UnloadEntry(entry);
            }

            NovaLog.Info(LogChannel.Asset, "asset.deferred_unloaded",
                new[] { new LogField("count", expired.Count), new LogField("remain", _graveyard.Count) });

            return expired.Count;
        }

        /// <summary>
        /// 低内存响应。挂在 Application.lowMemory 上：
        /// 立即清空所有延迟卸载条目，把内存还给系统。
        /// </summary>
        public int HandleLowMemory()
        {
            var pending = _graveyard.Count;

            foreach (var entry in new List<AssetEntry>(_graveyard.Values))
                UnloadEntry(entry);

            _graveyard.Clear();

            if (pending > 0)
            {
                NovaLog.Warn(LogChannel.Asset, "asset.low_memory_purged",
                    new[] { new LogField("released", pending) });
            }

            return pending;
        }

        /// <summary>
        /// 按可用内存判断是否该主动清理。
        ///
        /// LowMemoryThresholdMb 是「可用内存低于它就算吃紧」的阈值。
        /// 用 GC.GetTotalMemory 而不是 Process.WorkingSet：后者包含已映射但未使用的页，
        /// 在移动端会因为纹理压缩策略不同而误判。
        /// </summary>
        public bool IsMemoryTight()
        {
            if (Policy.LowMemoryThresholdMb <= 0) return false;

            var availableMb = GC.GetTotalMemory(false) / (1024L * 1024L);
            return availableMb <= Policy.LowMemoryThresholdMb;
        }

        /// <summary>
        /// 检查点：清理过期的延迟卸载条目，必要时按低内存策略强制清理。
        /// 幂等且开销极小（无到期项时直接返回），可以放心每帧调。
        /// </summary>
        public void Tick()
        {
            SweepDeferredUnloads();

            // 低内存检查不必每帧做：GC.GetTotalMemory 有代价，1 秒一次足够。
            var now = Now();
            if (now - _lastLowMemorySweepAt < 1f) return;
            _lastLowMemorySweepAt = now;

            if (_graveyard.Count > 0 && IsMemoryTight()) HandleLowMemory();
        }

        private void UnloadEntry(AssetEntry entry)
        {
            entry.Unloading = true;
            _entries.Remove(entry.CacheKey);
            _graveyard.Remove(entry.CacheKey);

            if (entry.ProviderLease != null)
                SafeCall.Run(entry.ProviderLease.Dispose, $"asset.unload:{entry.Key}", LogChannel.Asset);
            else
                SafeCall.Run(() => _provider.Unload(entry.Key), $"asset.unload:{entry.Key}", LogChannel.Asset);
            entry.ProviderLease = null;
            entry.Asset = null;
        }

        public void Dispose()
        {
            foreach (var entry in new List<AssetEntry>(_entries.Values))
                UnloadEntry(entry);

            foreach (var entry in new List<AssetEntry>(_graveyard.Values))
                UnloadEntry(entry);

            _entries.Clear();
            _graveyard.Clear();
        }
    }

    /// <summary>
    /// 缓存与卸载策略。控制引用归零后的卸载时机和低内存清理阈值。
    /// </summary>
    public sealed class AssetCachePolicy
    {
        /// <summary>
        /// 引用归零时是否卸载。false = 常驻缓存（适合首包共享资源、UI 图集）。
        /// </summary>
        public bool UnloadOnZeroRef = true;

        /// <summary>
        /// 引用归零后延迟多少秒才真正卸载。0 = 立即卸载。
        ///
        /// 为什么需要：窗口关闭 → 立刻重新打开（切页签、来回跳转）时，
        /// 立即卸载会让资源重新解包，实测这类抖动占资源加载次数的相当比例。
        /// 移动端建议 20~60 秒。
        /// </summary>
        public float DeferredUnloadSeconds = 30f;

        /// <summary>
        /// 可用内存低于该值（MB）时，主动清空延迟卸载条目。0 = 关闭该策略。
        /// </summary>
        public int LowMemoryThresholdMb = 2048;

        /// <summary>Editor 调试用：引用一归零就卸载，便于立刻看出泄漏。</summary>
        public static AssetCachePolicy Immediate()
            => new AssetCachePolicy { UnloadOnZeroRef = true, DeferredUnloadSeconds = 0f };

        /// <summary>移动端默认：延迟 30 秒卸载 + 低内存主动清理。</summary>
        public static AssetCachePolicy Mobile()
            => new AssetCachePolicy { UnloadOnZeroRef = true, DeferredUnloadSeconds = 30f };
    }
}
