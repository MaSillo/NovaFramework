using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using UnityEngine;
using UnityEngine.Networking;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// 自研 AssetBundle 资源提供者。
    /// 资源来源按缓存、内置、CDN 回退，具体读取 API 随平台切换。
    /// 依赖关系在构建期写入 Catalog，运行期按 deps 递归加载。
    /// </summary>
    public sealed class AssetBundleProvider : IRevisionedAssetProvider
    {
        private sealed class CatalogSnapshot
        {
            public string Revision;
            public string CacheVersion;
            public string RemoteRoot;
            public Dictionary<string, AssetBundleCatalog.AssetDesc> Assets;
            public Dictionary<string, AssetBundleCatalog.BundleDesc> Bundles;
        }

        private CatalogSnapshot _currentCatalog;
        private int _nextRevision;

        private readonly Dictionary<string, LoadedBundle> _loaded =
            new Dictionary<string, LoadedBundle>(StringComparer.Ordinal);

        // One physical load per bundle. The completion is a signal rather than the
        // load result, so waiters can re-check _loaded and acquire their own reference.
        private readonly Dictionary<string, BundleLoadState> _loading =
            new Dictionary<string, BundleLoadState>(StringComparer.Ordinal);

        // Unity's internal bundle identity may differ from the hashed output filename in the
        // Catalog. Serialize acquisition through LoadAsset by logical name so a revision cannot
        // retire a same-name bundle between those steps.
        private readonly Dictionary<string, SemaphoreSlim> _assetLoadGates =
            new Dictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, Stack<AssetProviderLease>> _legacyLeases =
            new Dictionary<string, Stack<AssetProviderLease>>(StringComparer.OrdinalIgnoreCase);

        // UnloadAll invalidates work started in earlier generations so a late async
        // completion cannot repopulate the provider immediately after a global clear.
        private int _loadGeneration;

        private sealed class LoadedBundle
        {
            public string Identity;
            public AssetBundle Bundle;
            public string TemporaryFilePath;
            public int RefCount;
            public AssetBundleCatalog.BundleDesc Desc;
            public string CacheVersion;
            // Each physically loaded parent holds one reference to each dependency.
            public LoadedBundle[] Dependencies;
        }

        private sealed class BundleLoadResult
        {
            public AssetBundle Bundle;
            // Unity can continue reading archive data while the AssetBundle is alive.
            // Keep downloaded files until the owning bundle is unloaded.
            public string TemporaryFilePath;
        }

        private sealed class BundleLoadState
        {
            public readonly UniTaskCompletionSource<bool> Completed = new UniTaskCompletionSource<bool>();
            public Exception Error;
            public bool WasCancelled;
            public string LogicalName;
            public string CacheVersion;
        }

        private AssetBundleProvider(AssetBundleCatalog catalog, string cacheVersion, string remoteRoot)
        {
            _currentCatalog = CreateCatalogState(catalog, cacheVersion, remoteRoot);
        }

        public int LoadedBundleCount => _loaded.Count;
        public string CurrentCacheVersion => _currentCatalog?.CacheVersion;

        /// <summary>Returns the current catalog revision for a known key.</summary>
        public string GetRevision(string key)
        {
            var normalized = AssetService.NormalizeKey(key);
            return normalized != null && _currentCatalog.Assets.ContainsKey(normalized)
                ? _currentCatalog.Revision
                : null;
        }

        /// <summary>
        /// Cache directories still needed by this provider's current catalog, loaded bundles,
        /// or physical loads in progress. The updater must preserve these while publishing a
        /// new catalog so an old request cannot lose its input file mid-load.
        /// </summary>
        public string[] GetCacheVersionsInUse()
        {
            var versions = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(_currentCatalog?.CacheVersion)) versions.Add(_currentCatalog.CacheVersion);
            foreach (var bundle in _loaded.Values)
                if (!string.IsNullOrEmpty(bundle.CacheVersion)) versions.Add(bundle.CacheVersion);
            foreach (var state in _loading.Values)
                if (!string.IsNullOrEmpty(state.CacheVersion)) versions.Add(state.CacheVersion);
            return new List<string>(versions).ToArray();
        }

        private CatalogSnapshot CreateCatalogState(
            AssetBundleCatalog catalog, string cacheVersion, string remoteRoot)
        {
            catalog = catalog ?? new AssetBundleCatalog();
            var bundles = new Dictionary<string, AssetBundleCatalog.BundleDesc>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in catalog.bundles ?? Array.Empty<AssetBundleCatalog.BundleDesc>())
            {
                if (source == null || string.IsNullOrWhiteSpace(source.name))
                    throw new FormatException("AssetBundle catalog contains a bundle with an empty name.");
                bundles[source.name] = new AssetBundleCatalog.BundleDesc
                {
                    name = source.name,
                    logicalName = source.logicalName,
                    hash = source.hash,
                    size = source.size,
                    crc = source.crc,
                    sha256 = source.sha256,
                    deps = source.deps == null ? Array.Empty<string>() : (string[])source.deps.Clone(),
                };
            }

            var assets = new Dictionary<string, AssetBundleCatalog.AssetDesc>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in catalog.assets ?? Array.Empty<AssetBundleCatalog.AssetDesc>())
            {
                if (source == null || string.IsNullOrWhiteSpace(source.key) ||
                    string.IsNullOrWhiteSpace(source.bundle) || string.IsNullOrWhiteSpace(source.asset))
                    throw new FormatException("AssetBundle catalog contains an incomplete asset mapping.");
                var key = AssetService.NormalizeKey(source.key);
                assets[key] = new AssetBundleCatalog.AssetDesc
                {
                    key = key,
                    bundle = source.bundle,
                    asset = source.asset,
                };
            }

            ValidateDependencyGraph(bundles);
            return new CatalogSnapshot
            {
                Revision = (++_nextRevision).ToString(System.Globalization.CultureInfo.InvariantCulture),
                CacheVersion = string.IsNullOrEmpty(cacheVersion) ? "0.0.0" : cacheVersion,
                RemoteRoot = remoteRoot,
                Assets = assets,
                Bundles = bundles,
            };
        }

        private static void ValidateDependencyGraph(
            IDictionary<string, AssetBundleCatalog.BundleDesc> bundles)
        {
            var states = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

            void Visit(string name)
            {
                if (states.TryGetValue(name, out var state))
                {
                    if (state == 1)
                        throw new InvalidOperationException($"AssetBundle dependency cycle detected at '{name}'.");
                    if (state == 2) return;
                }

                states[name] = 1;
                if (bundles.TryGetValue(name, out var desc) && desc.deps != null)
                {
                    foreach (var dependency in desc.deps)
                    {
                        // Missing entries are reported by the normal load path, while
                        // present edges are checked here to prevent concurrent cycles.
                        if (bundles.ContainsKey(dependency)) Visit(dependency);
                    }
                }
                states[name] = 2;
            }

            foreach (var name in bundles.Keys)
                Visit(name);
        }

        public AssetBundleCatalog CreateCatalogSnapshot()
        {
            var bundles = new AssetBundleCatalog.BundleDesc[_currentCatalog.Bundles.Count];
            var bundleIndex = 0;
            foreach (var bundle in _currentCatalog.Bundles.Values)
            {
                bundles[bundleIndex++] = new AssetBundleCatalog.BundleDesc
                {
                    name = bundle.name,
                    logicalName = bundle.logicalName,
                    deps = bundle.deps == null ? Array.Empty<string>() : (string[])bundle.deps.Clone(),
                    hash = bundle.hash,
                    size = bundle.size,
                    crc = bundle.crc,
                    sha256 = bundle.sha256,
                };
            }

            var assets = new AssetBundleCatalog.AssetDesc[_currentCatalog.Assets.Count];
            var assetIndex = 0;
            foreach (var asset in _currentCatalog.Assets.Values)
            {
                assets[assetIndex++] = new AssetBundleCatalog.AssetDesc
                {
                    key = asset.key,
                    bundle = asset.bundle,
                    asset = asset.asset,
                };
            }

            return new AssetBundleCatalog { bundles = bundles, assets = assets };
        }

        /// <summary>
        /// 发布一份新 Catalog 快照（例如 CDN 下载后生成的完整清单）。已加载包仍由
        /// 旧 revision 的 lease 持有，新请求从新快照解析同名 key。
        /// </summary>
        public void MergeCatalog(AssetBundleCatalog catalog)
            => MergeCatalog(catalog, AssetBundlePathResolver.CurrentVersion, AssetBundlePathResolver.RemoteRoot);

        /// <summary>Publishes a complete catalog with explicit immutable source settings.</summary>
        public void MergeCatalog(AssetBundleCatalog catalog, string cacheVersion, string remoteRoot)
        {
            if (catalog == null) return;
            var previous = _currentCatalog;
            var next = CreateCatalogState(catalog, cacheVersion, remoteRoot);
            _currentCatalog = next;

            var changedBundles = 0;
            var changedAssets = 0;
            foreach (var pair in next.Bundles)
                if (!previous.Bundles.TryGetValue(pair.Key, out var oldBundle) ||
                    !SameBundleDescription(oldBundle, pair.Value)) changedBundles++;
            foreach (var pair in next.Assets)
                if (!previous.Assets.TryGetValue(pair.Key, out var oldAsset) ||
                    !SameAssetDescription(oldAsset, pair.Value)) changedAssets++;

            var fields = new[]
            {
                new LogField("revision", next.Revision),
                new LogField("cacheVersion", next.CacheVersion),
                new LogField("changedBundles", changedBundles),
                new LogField("changedAssets", changedAssets),
                new LogField("totalBundles", next.Bundles.Count),
            };
            NovaLog.Info(LogChannel.Asset, "asset.catalog.revision_published", fields);
        }

        private static bool SameBundleDescription(
            AssetBundleCatalog.BundleDesc left, AssetBundleCatalog.BundleDesc right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null) return false;
            if (!string.Equals(left.name, right.name, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(left.LogicalName, right.LogicalName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(left.hash, right.hash, StringComparison.Ordinal) || left.size != right.size ||
                left.crc != right.crc ||
                !string.Equals(left.sha256, right.sha256, StringComparison.OrdinalIgnoreCase))
                return false;

            var leftDeps = left.deps ?? Array.Empty<string>();
            var rightDeps = right.deps ?? Array.Empty<string>();
            if (leftDeps.Length != rightDeps.Length) return false;
            for (var i = 0; i < leftDeps.Length; i++)
            {
                if (!string.Equals(leftDeps[i], rightDeps[i], StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return true;
        }

        private static bool SameAssetDescription(
            AssetBundleCatalog.AssetDesc left, AssetBundleCatalog.AssetDesc right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null) return false;

            return string.Equals(left.key, right.key, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(left.bundle, right.bundle, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(left.asset, right.asset, StringComparison.OrdinalIgnoreCase);
        }

        public static async UniTask<AssetBundleProvider> CreateAsync(CancellationToken ct)
        {
            var cacheVersion = AssetBundlePathResolver.CurrentVersion;
            var remoteRoot = AssetBundlePathResolver.RemoteRoot;
            var catalog = await LoadCatalogAsync(ct, includeRemote: true);

            NovaLog.Info(LogChannel.Asset, "asset.catalog.loaded",
                new[]
                {
                    new LogField("bundles", catalog.bundles.Length),
                    new LogField("assets", catalog.assets.Length),
                    new LogField("webRequest", AssetBundlePathResolver.UseWebRequest),
                });

            return new AssetBundleProvider(catalog, cacheVersion, remoteRoot);
        }

        /// <summary>
        /// Reads the catalog in cache → built-in → remote order. Set includeRemote to false
        /// while planning an update so the remote catalog cannot make undownloaded bundles
        /// appear locally available.
        /// </summary>
        public static async UniTask<AssetBundleCatalog> LoadCatalogAsync(
            CancellationToken ct,
            bool includeRemote)
        {
            var errors = new List<string>();

            var cachedPath = AssetBundlePathResolver.GetCachedCatalogPath();
            if (File.Exists(cachedPath))
            {
                try
                {
                    var cached = ParseCatalog(File.ReadAllText(cachedPath), "cache");
                    return cached;
                }
                catch (Exception ex)
                {
                    errors.Add("cache: " + ex.Message);
                    NovaLog.Warn(LogChannel.Asset, "assets.catalog.source_failed",
                        new[] { new LogField("source", "cache"), new LogField("error", ex.Message) });
                }
            }

            try
            {
                var builtinText = AssetBundlePathResolver.BuiltinSupportsFileAccess
                    ? File.ReadAllText(Path.Combine(AssetBundlePathResolver.BuiltinRoot,
                        AssetBundlePathResolver.CatalogFile))
                    : await GetTextAsync(AssetBundlePathResolver.GetBuiltinCatalogUrl(), ct);
                return ParseCatalog(builtinText, "builtin");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add("builtin: " + ex.Message);
                NovaLog.Warn(LogChannel.Asset, "assets.catalog.source_failed",
                    new[] { new LogField("source", "builtin"), new LogField("error", ex.Message) });
            }

            if (includeRemote && !string.IsNullOrEmpty(AssetBundlePathResolver.RemoteRoot))
            {
                try
                {
                    var remoteText = await GetTextAsync(AssetBundlePathResolver.GetRemoteCatalogUrl(), ct);
                    return ParseCatalog(remoteText, "remote");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add("remote: " + ex.Message);
                    NovaLog.Warn(LogChannel.Asset, "assets.catalog.source_failed",
                        new[] { new LogField("source", "remote"), new LogField("error", ex.Message) });
                }
            }

            throw new InvalidOperationException("No valid AssetBundle catalog was found. " + string.Join(" | ", errors));
        }

        /// <summary>
        /// Loads catalogs from every local cache version plus StreamingAssets. The updater uses
        /// these source labels to reuse a matching cached bundle without confusing old and target
        /// version paths.
        /// </summary>
        public static async UniTask<List<LocalBundleCatalog>> LoadCatalogsForUpdateAsync(CancellationToken ct)
        {
            var catalogs = new List<LocalBundleCatalog>();

            foreach (var directory in AssetBundlePathResolver.GetCachedVersionDirectories())
            {
                ct.ThrowIfCancellationRequested();

                var version = Path.GetFileName(directory);
                var catalogPath = AssetBundlePathResolver.GetCachedCatalogPath(version);
                if (!File.Exists(catalogPath)) continue;

                try
                {
                    catalogs.Add(new LocalBundleCatalog(version,
                        ParseCatalog(File.ReadAllText(catalogPath), "cache:" + version)));
                }
                catch (Exception ex)
                {
                    NovaLog.Warn(LogChannel.Asset, "assets.catalog.source_failed",
                        new[] { new LogField("source", "cache:" + version), new LogField("error", ex.Message) });
                }
            }

            try
            {
                var builtinText = AssetBundlePathResolver.BuiltinSupportsFileAccess
                    ? File.ReadAllText(Path.Combine(AssetBundlePathResolver.BuiltinRoot,
                        AssetBundlePathResolver.CatalogFile))
                    : await GetTextAsync(AssetBundlePathResolver.GetBuiltinCatalogUrl(), ct);
                catalogs.Add(new LocalBundleCatalog("builtin",
                    ParseCatalog(builtinText, "builtin"), isBuiltin: true));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                NovaLog.Info(LogChannel.Asset, "assets.catalog.source_unavailable",
                    new[] { new LogField("source", "builtin"), new LogField("reason", ex.Message) });
            }

            return catalogs;
        }

        private static AssetBundleCatalog ParseCatalog(string json, string source)
        {
            var catalog = AssetBundleCatalog.FromJson(json);
            if (catalog.bundles == null || catalog.assets == null)
                throw new FormatException($"{source} catalog is missing bundles or assets");
            return catalog;
        }

        private static async UniTask<string> GetTextAsync(string url, CancellationToken ct)
        {
            using var request = UnityWebRequest.Get(url);
            var op = request.SendWebRequest();

            while (!op.isDone)
            {
                ct.ThrowIfCancellationRequested();
                await UniTask.Yield();
            }

            if (request.result != UnityWebRequest.Result.Success)
                throw new InvalidOperationException($"request failed: {request.error} url={url}");

            return request.downloadHandler.text;
        }

        public async UniTask<UnityEngine.Object> LoadAsync(string key, Type assetType, CancellationToken ct)
        {
            var lease = await LoadLeaseAsync(key, assetType, ct);
            var legacyKey = AssetService.NormalizeKey(key);
            if (!_legacyLeases.TryGetValue(legacyKey, out var leases))
                _legacyLeases[legacyKey] = leases = new Stack<AssetProviderLease>();
            leases.Push(lease);
            return lease.Asset;
        }

        public void Unload(string key)
        {
            var legacyKey = AssetService.NormalizeKey(key);
            if (legacyKey == null || !_legacyLeases.TryGetValue(legacyKey, out var leases) || leases.Count == 0)
                return;
            leases.Pop().Dispose();
            if (leases.Count == 0) _legacyLeases.Remove(legacyKey);
        }

        public async UniTask<AssetProviderLease> LoadLeaseAsync(
            string key, Type assetType, CancellationToken ct)
        {
            // Capture before the first await. A merge publishes a new snapshot for later
            // requests without changing the mapping used by this in-flight load.
            var snapshot = _currentCatalog;
            var normalizedKey = AssetService.NormalizeKey(key);
            if (normalizedKey == null || !snapshot.Assets.TryGetValue(normalizedKey, out var desc))
                throw new InvalidOperationException($"asset key not found in catalog: {key}");

            var generation = _loadGeneration;
            var logicalName = snapshot.Bundles.TryGetValue(desc.bundle, out var bundleDescription)
                ? bundleDescription.LogicalName
                : desc.bundle;
            if (!_assetLoadGates.TryGetValue(logicalName, out var gate))
                _assetLoadGates[logicalName] = gate = new SemaphoreSlim(1, 1);
            await gate.WaitAsync(ct);
            try
            {
                var entry = await EnsureBundleAsync(snapshot, desc.bundle, ct, generation);

                UnityEngine.Object asset;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    asset = entry.Bundle.LoadAsset(desc.asset, assetType);
                    if (asset == null)
                        throw new InvalidOperationException($"asset '{desc.asset}' not found in bundle '{desc.bundle}'");
                }
                catch
                {
                    ReleaseBundle(entry);
                    throw;
                }

                NovaLog.Info(LogChannel.Asset, "asset.ab.loaded",
                    new[]
                    {
                        new LogField("key", normalizedKey),
                        new LogField("bundle", desc.bundle),
                        new LogField("logicalName", logicalName),
                        new LogField("asset", desc.asset),
                        new LogField("revision", snapshot.Revision),
                    });

                return new AssetProviderLease(asset, snapshot.Revision, () => ReleaseBundle(entry));
            }
            finally
            {
                gate.Release();
            }
        }

        public void UnloadAll()
        {
            _loadGeneration++;

            foreach (var state in _loading.Values)
            {
                state.Error = new OperationCanceledException("AssetBundle provider was cleared during loading.");
                state.WasCancelled = false;
                state.Completed.TrySetResult(true);
            }
            _loading.Clear();
            _legacyLeases.Clear();

            foreach (var pair in _loaded)
            {
                try
                {
                    pair.Value.Bundle.Unload(false);
                }
                catch (Exception ex)
                {
                    NovaLog.Warn(LogChannel.Asset, "asset.ab.unload_failed",
                        new[] { new LogField("bundle", pair.Key), new LogField("error", ex.Message) });
                }
                finally
                {
                    TryDeleteTemporaryFile(pair.Value.TemporaryFilePath, pair.Value.Desc?.name);
                }
            }

            _loaded.Clear();
        }

        private async UniTask<LoadedBundle> EnsureBundleAsync(
            CatalogSnapshot snapshot, string bundleName, CancellationToken ct, int generation)
        {
            var path = new HashSet<string>(StringComparer.Ordinal);
            return await AcquireBundleAsync(snapshot, bundleName, ct, path, generation);
        }

        private async UniTask<LoadedBundle> AcquireBundleAsync(
            CatalogSnapshot snapshot, string bundleName, CancellationToken ct,
            HashSet<string> path, int generation)
        {
            ThrowIfGenerationChanged(generation);
            ct.ThrowIfCancellationRequested();

            var identity = GetBundleIdentity(snapshot, bundleName);
            if (!path.Add(identity))
                throw new InvalidOperationException($"AssetBundle dependency cycle detected at '{bundleName}'.");

            try
            {
                while (true)
                {
                    ThrowIfGenerationChanged(generation);
                    ct.ThrowIfCancellationRequested();

                    if (_loaded.TryGetValue(identity, out var existing))
                    {
                        existing.RefCount++;
                        return existing;
                    }

                    if (_loading.TryGetValue(identity, out var pending))
                    {
                        try
                        {
                            await pending.Completed.Task.AttachExternalCancellation(ct);
                        }
                        catch (OperationCanceledException)
                        {
                            // The caller's cancellation is independent from the shared load.
                            ct.ThrowIfCancellationRequested();
                            throw;
                        }

                        ThrowIfGenerationChanged(generation);

                        if (pending.WasCancelled)
                            continue;

                        if (pending.Error != null)
                            ExceptionDispatchInfo.Capture(pending.Error).Throw();

                        // The physical loader published the bundle. Loop to acquire this
                        // caller's own reference without reacquiring its dependencies.
                        continue;
                    }

                    if (!snapshot.Bundles.TryGetValue(bundleName, out var desc))
                        throw new InvalidOperationException($"bundle not found in catalog: {bundleName}");

                    var state = new BundleLoadState();
                    state.LogicalName = desc.LogicalName;
                    state.CacheVersion = snapshot.CacheVersion;
                    _loading[identity] = state;
                    var acquiredDependencies = new List<LoadedBundle>();

                    BundleLoadResult loadResult = null;
                    try
                    {
                        // Dependencies are acquired once per physical parent bundle,
                        // rather than once for every caller holding the parent.
                        if (desc.deps != null)
                        {
                            foreach (var dep in desc.deps)
                            {
                                var dependencyEntry = await AcquireBundleAsync(snapshot, dep, ct, path, generation);
                                acquiredDependencies.Add(dependencyEntry);
                            }
                        }

                        await WaitForConflictingLoadsAsync(desc.LogicalName, identity, ct, generation);
                        RetireConflictingBundles(desc.LogicalName, identity);

                        loadResult = await LoadBundleAsync(bundleName, desc, snapshot.CacheVersion,
                            snapshot.RemoteRoot, ct);
                        if (generation != _loadGeneration)
                        {
                            UnloadBundleLoadResult(loadResult, desc.name);
                            loadResult = null;
                            ThrowIfGenerationChanged(generation);
                        }

                        var loadedEntry = new LoadedBundle
                        {
                            Identity = identity,
                            Bundle = loadResult.Bundle,
                            TemporaryFilePath = loadResult.TemporaryFilePath,
                            RefCount = 1,
                            Desc = desc,
                            CacheVersion = snapshot.CacheVersion,
                            Dependencies = acquiredDependencies.ToArray(),
                        };
                        loadResult = null;
                        _loaded[identity] = loadedEntry;

                        RemoveLoadState(identity, state);
                        state.Completed.TrySetResult(true);
                        return loadedEntry;
                    }
                    catch (Exception ex)
                    {
                        if (loadResult != null)
                            UnloadBundleLoadResult(loadResult, desc.name);

                        if (generation == _loadGeneration)
                        {
                            for (var i = acquiredDependencies.Count - 1; i >= 0; i--)
                                ReleaseBundle(acquiredDependencies[i]);
                        }

                        state.Error = ex;
                        state.WasCancelled = ex is OperationCanceledException;
                        RemoveLoadState(identity, state);
                        state.Completed.TrySetResult(true);
                        throw;
                    }
                }
            }
            finally
            {
                path.Remove(identity);
            }
        }

        private void ThrowIfGenerationChanged(int generation)
        {
            if (generation != _loadGeneration)
                throw new OperationCanceledException("AssetBundle provider was cleared during loading.");
        }

        private void RemoveLoadState(string identity, BundleLoadState state)
        {
            if (_loading.TryGetValue(identity, out var current) && ReferenceEquals(current, state))
                _loading.Remove(identity);
        }

        private static string GetBundleIdentity(CatalogSnapshot snapshot, string bundleName)
        {
            if (!snapshot.Bundles.TryGetValue(bundleName, out var desc))
                return snapshot.Revision + "\u001f" + bundleName;

            // Identical dependency closures can share one physical Unity AssetBundle
            // across catalog revisions. This avoids Unity rejecting duplicate files
            // while still isolating a changed bundle or changed dependency graph.
            var dependencies = desc.deps ?? Array.Empty<string>();
            var dependencyIdentities = new string[dependencies.Length];
            for (var i = 0; i < dependencies.Length; i++)
                dependencyIdentities[i] = GetBundleIdentity(snapshot, dependencies[i]);

            var contentIdentity = string.IsNullOrEmpty(desc.hash)
                ? snapshot.Revision
                : desc.hash;
            return desc.name + "\u001f" + contentIdentity + "\u001f" + desc.size + "\u001f" +
                   desc.crc + "\u001f" + (desc.sha256 ?? string.Empty) + "\u001f" +
                   string.Join("\u001e", dependencyIdentities);
        }

        private async UniTask WaitForConflictingLoadsAsync(
            string logicalName, string identity, CancellationToken ct, int generation)
        {
            while (true)
            {
                BundleLoadState conflicting = null;
                foreach (var pair in _loading)
                {
                    if (string.Equals(pair.Key, identity, StringComparison.Ordinal)) continue;
                    if (!string.Equals(pair.Value.LogicalName, logicalName, StringComparison.OrdinalIgnoreCase)) continue;

                    // Two revisions of the same physical bundle can reach this point
                    // in the same frame. Waiting on whichever entry happens to be
                    // enumerated first lets both requests wait on each other forever.
                    // Establish one deterministic owner so only the larger identity
                    // waits for the smaller one.
                    if (string.CompareOrdinal(identity, pair.Key) < 0)
                        continue;

                    conflicting = pair.Value;
                    break;
                }

                if (conflicting == null) return;

                try
                {
                    await conflicting.Completed.Task.AttachExternalCancellation(ct);
                }
                catch (OperationCanceledException)
                {
                    ct.ThrowIfCancellationRequested();
                    throw;
                }

                ThrowIfGenerationChanged(generation);
                ct.ThrowIfCancellationRequested();
            }
        }

        private void RetireConflictingBundles(string logicalName, string identity)
        {
            List<string> retired = null;
            foreach (var pair in _loaded)
            {
                if (string.Equals(pair.Key, identity, StringComparison.Ordinal) ||
                    !string.Equals(pair.Value.Desc?.LogicalName, logicalName, StringComparison.OrdinalIgnoreCase))
                    continue;
                (retired ??= new List<string>()).Add(pair.Key);
            }

            if (retired == null) return;
            foreach (var oldIdentity in retired)
            {
                if (!_loaded.TryGetValue(oldIdentity, out var oldEntry)) continue;
                _loaded.Remove(oldIdentity);
                try
                {
                    // Catalog output names may include hashes, while Unity uses the logical
                    // internal name. Unload(false) detaches the old physical revision while
                    // existing references retain already loaded Unity objects.
                    oldEntry.Bundle.Unload(false);
                    NovaLog.Info(LogChannel.Asset, "asset.ab.retired",
                        new[]
                        {
                            new LogField("bundle", oldEntry.Desc?.name),
                            new LogField("logicalName", logicalName),
                            new LogField("revision", oldEntry.Identity),
                        });
                }
                catch (Exception ex)
                {
                    NovaLog.Warn(LogChannel.Asset, "asset.ab.retire_failed",
                        new[]
                        {
                            new LogField("bundle", oldEntry.Desc?.name),
                            new LogField("logicalName", logicalName),
                            new LogField("error", ex.Message),
                        });
                }
                finally
                {
                    TryDeleteTemporaryFile(oldEntry.TemporaryFilePath, oldEntry.Desc?.name);
                }

                if (oldEntry.Dependencies == null) continue;
                foreach (var dependency in oldEntry.Dependencies)
                    ReleaseBundle(dependency);
            }
        }

        private void ReleaseBundle(string identity)
        {
            if (!_loaded.TryGetValue(identity, out var entry)) return;
            ReleaseBundle(entry);
        }

        private void ReleaseBundle(LoadedBundle entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Identity) ||
                !_loaded.TryGetValue(entry.Identity, out var current) ||
                !ReferenceEquals(current, entry)) return;

            entry.RefCount--;
            if (entry.RefCount > 0) return;

            _loaded.Remove(entry.Identity);
            try
            {
                entry.Bundle.Unload(false);
            }
            catch (Exception ex)
            {
                NovaLog.Warn(LogChannel.Asset, "asset.ab.unload_failed",
                    new[] { new LogField("bundle", entry.Desc?.name), new LogField("error", ex.Message) });
            }
            finally
            {
                TryDeleteTemporaryFile(entry.TemporaryFilePath, entry.Desc?.name);
            }

            NovaLog.Info(LogChannel.Asset, "asset.ab.unloaded",
                new[] { new LogField("bundle", entry.Desc?.name), new LogField("revision", entry.Identity) });

            if (entry.Dependencies == null) return;
            foreach (var dependency in entry.Dependencies)
                ReleaseBundle(dependency);
        }

        private static async UniTask<BundleLoadResult> LoadBundleAsync(
            string bundleName, AssetBundleCatalog.BundleDesc desc,
            string cacheVersion, string remoteRoot, CancellationToken ct)
        {
            var errors = new List<string>();

            if (AssetBundlePathResolver.HasCached(bundleName, cacheVersion))
            {
                var cachedPath = AssetBundlePathResolver.GetCachedBundlePath(bundleName, cacheVersion);
                if (!AssetBundleIntegrity.IsValidFile(cachedPath, desc?.size ?? 0, desc?.crc ?? 0,
                        desc?.sha256, verifyCrc: true, verifySha256: true))
                {
                    TryDeleteCorruptCache(cachedPath, bundleName);
                }
                else
                try
                {
                    var cachedBundle = await LoadCachedBundleAsync(cachedPath, ct);
                    if (cachedBundle != null) return new BundleLoadResult { Bundle = cachedBundle };
                    errors.Add("cache: AssetBundle load returned null");
                    TryDeleteCorruptCache(cachedPath, bundleName);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add("cache: " + ex.Message);
                    TryDeleteCorruptCache(cachedPath, bundleName);
                    NovaLog.Warn(LogChannel.Asset, "asset.bundle.source_failed",
                        new[] { new LogField("bundle", bundleName), new LogField("source", "cache"), new LogField("error", ex.Message) });
                }
            }

            if (AssetBundlePathResolver.BuiltinSupportsFileAccess)
            {
                var builtinPath = AssetBundlePathResolver.GetBuiltinBundlePath(bundleName);
                if (File.Exists(builtinPath) && IsBundleFileValid(builtinPath, desc))
                {
                    try
                    {
                        var builtinBundle = await LoadFileBundleAsync(builtinPath, ct);
                        if (builtinBundle != null) return new BundleLoadResult { Bundle = builtinBundle };
                        errors.Add("builtin: AssetBundle load returned null");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        errors.Add("builtin: " + ex.Message);
                        NovaLog.Warn(LogChannel.Asset, "asset.bundle.source_failed",
                            new[] { new LogField("bundle", bundleName), new LogField("source", "builtin"), new LogField("error", ex.Message) });
                    }
                }
            }
            else
            {
                try
                {
                    var builtinBundle = await LoadWebBundleAsync(
                        AssetBundlePathResolver.GetBuiltinBundleUrl(bundleName), desc, ct);
                    if (builtinBundle?.Bundle != null) return builtinBundle;
                    errors.Add("builtin: AssetBundle load returned null");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add("builtin: " + ex.Message);
                    NovaLog.Warn(LogChannel.Asset, "asset.bundle.source_failed",
                        new[] { new LogField("bundle", bundleName), new LogField("source", "builtin"), new LogField("error", ex.Message) });
                }
            }

            if (!string.IsNullOrEmpty(remoteRoot))
            {
                var remoteUrl = AssetBundlePathResolver.Combine(remoteRoot, bundleName);
                try
                {
                    var remoteBundle = await LoadWebBundleAsync(remoteUrl, desc, ct);
                    if (remoteBundle?.Bundle != null) return remoteBundle;
                    errors.Add("remote: AssetBundle load returned null");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add("remote: " + ex.Message);
                }
            }

            throw new InvalidOperationException(
                $"bundle load failed for '{bundleName}'. " + string.Join(" | ", errors));
        }

        private static void TryDeleteCorruptCache(string path, string bundleName)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                NovaLog.Warn(LogChannel.Asset, "asset.bundle.cache_corrupt",
                    new[] { new LogField("bundle", bundleName), new LogField("path", path) });
            }
            catch (Exception ex)
            {
                NovaLog.Warn(LogChannel.Asset, "asset.bundle.cache_delete_failed",
                    new[] { new LogField("bundle", bundleName), new LogField("error", ex.Message) });
            }
        }

        private static void UnloadBundleLoadResult(BundleLoadResult result, string bundleName)
        {
            if (result == null) return;
            try
            {
                result.Bundle?.Unload(false);
            }
            catch (Exception ex)
            {
                NovaLog.Warn(LogChannel.Asset, "asset.ab.unload_failed",
                    new[] { new LogField("bundle", bundleName), new LogField("error", ex.Message) });
            }
            finally
            {
                TryDeleteTemporaryFile(result.TemporaryFilePath, bundleName);
            }
        }

        private static void TryDeleteTemporaryFile(string path, string bundleName)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                NovaLog.Warn(LogChannel.Asset, "asset.bundle.temp_cleanup_failed",
                    new[] { new LogField("bundle", bundleName), new LogField("path", path), new LogField("error", ex.Message) });
            }
        }

        private static async UniTask<AssetBundle> LoadCachedBundleAsync(string path, CancellationToken ct)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            var bytes = File.ReadAllBytes(path);
            var memoryRequest = AssetBundle.LoadFromMemoryAsync(bytes);
            while (!memoryRequest.isDone)
            {
                await UniTask.Yield();
            }
            var bundle = memoryRequest.assetBundle;
            if (ct.IsCancellationRequested)
            {
                bundle?.Unload(false);
                ct.ThrowIfCancellationRequested();
            }
            return bundle;
#else
            return await LoadFileBundleAsync(path, ct);
#endif
        }

        private static async UniTask<AssetBundle> LoadFileBundleAsync(string path, CancellationToken ct)
        {
            var request = AssetBundle.LoadFromFileAsync(path);
            while (!request.isDone)
            {
                await UniTask.Yield();
            }
            var bundle = request.assetBundle;
            if (ct.IsCancellationRequested)
            {
                bundle?.Unload(false);
                ct.ThrowIfCancellationRequested();
            }
            return bundle;
        }

        private static bool IsBundleFileValid(string path, AssetBundleCatalog.BundleDesc desc)
            => AssetBundleIntegrity.IsValidFile(path, desc?.size ?? 0, desc?.crc ?? 0,
                desc?.sha256, verifyCrc: true, verifySha256: true);

        private static async UniTask<BundleLoadResult> LoadWebBundleAsync(
            string url, AssetBundleCatalog.BundleDesc desc, CancellationToken ct)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            using (var request = UnityWebRequest.Get(url))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                var operation = request.SendWebRequest();
                while (!operation.isDone)
                {
                    if (ct.IsCancellationRequested) request.Abort();
                    await UniTask.Yield();
                }

                ct.ThrowIfCancellationRequested();
                if (request.result != UnityWebRequest.Result.Success)
                    throw new InvalidOperationException($"bundle download failed: {request.error} url={url}");

                var bytes = request.downloadHandler.data;
                if (!AssetBundleIntegrity.IsValidBytes(bytes, desc?.size ?? 0, desc?.crc ?? 0,
                        desc?.sha256, verifyCrc: true, verifySha256: true))
                    throw new InvalidDataException($"bundle integrity validation failed: {url}");

                var loadRequest = AssetBundle.LoadFromMemoryAsync(bytes);
                while (!loadRequest.isDone)
                {
                    await UniTask.Yield();
                }
                if (ct.IsCancellationRequested)
                {
                    loadRequest.assetBundle?.Unload(false);
                    ct.ThrowIfCancellationRequested();
                }
                if (loadRequest.assetBundle == null)
                    throw new InvalidDataException($"bundle content is invalid: {url}");
                return new BundleLoadResult { Bundle = loadRequest.assetBundle };
            }
#else
            var tempDirectory = Path.Combine(Application.temporaryCachePath, "Nova", "AssetBundleDownloads");
            Directory.CreateDirectory(tempDirectory);
            var tempPath = Path.Combine(tempDirectory, Guid.NewGuid().ToString("N") + ".bundle.tmp");
            var retainTempFile = false;
            try
            {
                using (var request = UnityWebRequest.Get(url))
                {
                    request.downloadHandler = new DownloadHandlerFile(tempPath);
                    var operation = request.SendWebRequest();
                    while (!operation.isDone)
                    {
                        if (ct.IsCancellationRequested) request.Abort();
                        await UniTask.Yield();
                    }

                    ct.ThrowIfCancellationRequested();
                    if (request.result != UnityWebRequest.Result.Success)
                        throw new InvalidOperationException($"bundle download failed: {request.error} url={url}");
                }

                if (!IsBundleFileValid(tempPath, desc))
                    throw new InvalidDataException($"bundle integrity validation failed: {url}");

                var loadRequest = AssetBundle.LoadFromFileAsync(tempPath);
                while (!loadRequest.isDone)
                {
                    await UniTask.Yield();
                }
                if (ct.IsCancellationRequested)
                {
                    loadRequest.assetBundle?.Unload(false);
                    ct.ThrowIfCancellationRequested();
                }
                if (loadRequest.assetBundle == null)
                    throw new InvalidDataException($"bundle content is invalid: {url}");
                retainTempFile = true;
                return new BundleLoadResult
                {
                    Bundle = loadRequest.assetBundle,
                    TemporaryFilePath = tempPath,
                };
            }
            finally
            {
                if (!retainTempFile) TryDeleteTemporaryFile(tempPath, url);
            }
#endif
        }
    }
}
