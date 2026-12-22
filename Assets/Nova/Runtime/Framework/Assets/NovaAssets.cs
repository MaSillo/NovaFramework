using System;
using System.IO;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using Nova.Core.Contracts;
using UnityEngine;

namespace Nova.Framework.Assets
{
    /// <summary>资源更新请求。除 RemoteRoot 外全部有合理默认值。</summary>
    public sealed class AssetUpdateRequest
    {
        /// <summary>CDN 上平台版本目录，如 https://cdn.example.com/StandaloneWindows64/1.0.0</summary>
        public string RemoteRoot;

        /// <summary>
        /// 期望资源版本。实际缓存目录由远端清单版本确定；不一致时记录警告并保留其它版本缓存。
        /// </summary>
        public string Version = "1.0.0";

        /// <summary>并发下载数，移动端建议 2-3。</summary>
        public int Concurrency = 3;

        /// <summary>限速（KB/s），0 表示不限。</summary>
        public int LimitKbPerSecond;

        /// <summary>是否按清单 CRC32 强校验。</summary>
        public bool VerifyCrc = true;

        /// <summary>成功后是否清理其它版本的缓存目录。</summary>
        public bool CleanOldVersions = true;

        /// <summary>清单地址覆盖（本地路径可用于联调）。</summary>
        public string ManifestUrlOverride;

        /// <summary>Optional publisher-signature verifier for the remote manifest.</summary>
        [NonSerialized]
        public IReleaseManifestVerifier ManifestVerifier;

        /// <summary>
        /// Reject unsigned or unverifiable manifests. Keep disabled only for local
        /// development and offline fixtures.
        /// </summary>
        [NonSerialized]
        public bool RequireManifestVerification;

        /// <summary>总进度 0..1。</summary>
        public IProgress<float> Progress;
    }

    /// <summary>
    /// 资源模块门面。业务只面对三个方法：更新、初始化、加载。
    ///
    /// 典型用法（启动流程里）：
    /// <code>
    /// var report = await NovaAssets.UpdateAsync(new AssetUpdateRequest {
    ///     RemoteRoot = "https://cdn.example.com/StandaloneWindows64/1.0.0",
    ///     Version = "1.0.0",
    ///     LimitKbPerSecond = 500,
    ///     Progress = new Progress&lt;float&gt;(p => loadingBar.value = p),
    /// });
    ///
    /// if (!report.Success) { 提示重试; return; }
    ///
    /// await NovaAssets.InitializeAsync();
    /// var handle = await NovaAssets.LoadAsync&lt;GameObject&gt;("Assets/Bundles/Hero/hero_main.prefab");
    /// using (handle) { Instantiate(handle.Asset); }
    /// </code>
    /// </summary>
    public static class NovaAssets
    {
        private static AssetBundleProvider _provider;
        private static AssetService _service;

        public static bool IsReady => _service != null;

        /// <summary>已初始化的资源服务，供框架内部装配（UIManager 等）使用。</summary>
        public static IAssetService Service => _service;

        /// <summary>当前生效的资源版本。</summary>
        public static string Version => AssetBundlePathResolver.CurrentVersion;

        /// <summary>当前已加载的 Bundle 数，用于排查资源泄漏。</summary>
        public static int LoadedBundleCount => _provider == null ? 0 : _provider.LoadedBundleCount;

        /// <summary>
        /// 当前生效的 Catalog（只读快照）。
        ///
        /// 供自测 / 调试面板 / MCP 查询"有哪些资源可加载"。
        /// Provider 就绪后从当前映射生成快照，初始化前则尝试读取本地 Catalog。
        /// </summary>
        public static AssetBundleCatalog Catalog => _provider?.CreateCatalogSnapshot() ?? LoadLocalCatalog();

        /// <summary>
        /// 检查并下载增量资源。内部完成：拉清单 → 差异计算 → 断点续传/并发/限速下载 → CRC 校验 → 合并 Catalog。
        /// </summary>
        [GameApi("检查并下载增量资源；返回结构化报告，失败时 report.Success=false",
            Stability = ApiStability.Stable)]
        public static async UniTask<BundleDownloadReport> UpdateAsync(
            AssetUpdateRequest request,
            CancellationToken ct = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (string.IsNullOrEmpty(request.RemoteRoot))
                throw new ArgumentException("RemoteRoot 不能为空", nameof(request));

            AssetBundlePathResolver.Initialize();
            AssetBundlePathResolver.RemoteRoot = request.RemoteRoot;

            var options = new BundleDownloadOptions
            {
                MaxConcurrency = Math.Max(1, request.Concurrency),
                MaxBytesPerSecond = request.LimitKbPerSecond > 0 ? request.LimitKbPerSecond * 1024L : 0L,
                VerifyCrc = request.VerifyCrc,
                CleanOldVersions = request.CleanOldVersions,
                ManifestUrlOverride = request.ManifestUrlOverride,
                ManifestVerifier = request.ManifestVerifier,
                RequireManifestVerification = request.RequireManifestVerification,

                // 远端地址随请求传递，避免全局状态被其他调用方覆盖。
                RemoteBaseUrl = request.RemoteRoot,
                PreserveCacheVersions = new System.Collections.Generic.HashSet<string>(
                    _provider?.GetCacheVersionsInUse() ?? Array.Empty<string>(), StringComparer.Ordinal),
            };

            var updater = new BundleUpdater(options);
            var remote = await updater.FetchManifestAsync(ct);
            if (string.IsNullOrWhiteSpace(remote.version))
                throw new InvalidOperationException("Remote manifest must contain a non-empty version");

            // The manifest describes the bytes that will be downloaded. Use its version for
            // every cache write even when the caller's requested version is stale or mistyped.
            options.CacheVersion = remote.version;
            if (!string.IsNullOrEmpty(request.Version) &&
                !string.Equals(request.Version, remote.version, StringComparison.Ordinal))
            {
                // The manifest remains authoritative for the files and catalog, but a mismatch
                // may indicate a deployment mistake. Preserve old caches until configuration is
                // corrected so the warning cannot cause irreversible cache loss.
                options.CleanOldVersions = false;
                NovaLog.Warn(LogChannel.Asset, "assets.request_manifest_version_mismatch",
                    new[]
                    {
                        new LogField("requested", request.Version),
                        new LogField("manifest", remote.version),
                    });
            }

            var localCatalogs = await AssetBundleProvider.LoadCatalogsForUpdateAsync(ct);
            if (_provider != null)
            {
                var activeVersion = _provider.CurrentCacheVersion;
                // Keep the in-memory snapshot as a separate source even when a disk
                // Catalog with the same version exists. The disk file can be stale or
                // damaged while the running Provider still owns the authoritative map.
                // Plan() must validate both before allowing a same-version write.
                localCatalogs.Add(new LocalBundleCatalog(activeVersion, _provider.CreateCatalogSnapshot()));
            }
            var plan = updater.Plan(remote, localCatalogs);

            var report = await updater.DownloadAsync(remote, plan, request.Progress, ct);

            // 下载完成后把新条目合进已运行的 Provider，
            // 这样刚下的包无需重启即可加载，且不影响已显示的界面资源。
            if (report.Success)
            {
                AssetBundlePathResolver.CurrentVersion = remote.version;
                ReloadCatalog(remote.version, request.RemoteRoot);
            }

            return report;
        }

        /// <summary>
        /// 重新读取当前生效的 Catalog 并合入 Provider。
        /// 更新完资源后调用即可让新包可被加载。
        /// </summary>
        public static void ReloadCatalog()
            => ReloadCatalog(AssetBundlePathResolver.CurrentVersion, AssetBundlePathResolver.RemoteRoot);

        private static void ReloadCatalog(string cacheVersion, string remoteRoot)
        {
            if (_provider == null)
            {
                NovaLog.Warn(LogChannel.Asset, "assets.reload.not_ready");
                return;
            }

            var catalog = LoadLocalCatalog(cacheVersion);
            _provider.MergeCatalog(catalog, cacheVersion, remoteRoot);
        }

        /// <summary>
        /// Switches the runtime to a previously published, complete cache version.
        /// The pointer and in-memory version are changed only after the same
        /// Catalog, size, CRC, and SHA-256 checks used by normal activation pass.
        /// If validation fails, the previous active version remains selected.
        /// Existing Provider leases are kept alive while the new Catalog is merged.
        /// </summary>
        [GameApi("回滚到已缓存的完整资源版本；失败时保持当前版本不变",
            Stability = ApiStability.Stable)]
        public static bool TryRollbackToVersion(string version, out string error)
        {
            var previous = AssetBundlePathResolver.CurrentVersion;
            if (!AssetBundlePathResolver.TryRollbackToVersion(version, out error))
                return false;

            try
            {
                if (_provider != null)
                {
                    var catalog = LoadLocalCatalog(version);
                    if (catalog == null)
                        throw new InvalidOperationException(
                            $"AssetBundle rollback Catalog for version '{version}' could not be loaded.");
                    _provider.MergeCatalog(catalog, version, AssetBundlePathResolver.RemoteRoot);
                }

                return true;
            }
            catch (Exception ex)
            {
                // The pointer commit has already succeeded. Restore the previous
                // pointer before exposing the failure to callers so a Provider
                // merge error cannot leave a half-switched runtime state.
                try
                {
                    AssetBundlePathResolver.RollbackToVersion(previous);
                }
                catch (Exception restoreError)
                {
                    NovaLog.Error(LogChannel.Asset, "assets.rollback.restore_failed",
                        new[] { new LogField("error", restoreError.Message) });
                }

                error = ex.Message;
                return false;
            }
        }

        /// <summary>Throwing form of <see cref="TryRollbackToVersion"/>.</summary>
        public static void RollbackToVersion(string version)
        {
            if (!TryRollbackToVersion(version, out var error))
                throw new InvalidOperationException(
                    $"AssetBundle rollback to version '{version}' failed: {error}");
        }

        /// <summary>
        /// 更新完成后调用，创建 Provider 与 AssetService。
        /// </summary>
        /// <param name="policy">
        /// 缓存策略。null 时按运行环境自动选择：
        /// Editor → 立即卸载（便于立刻发现泄漏）；
        /// 其它 → 延迟 30 秒卸载 + 低内存主动清理。
        /// </param>
        [GameApi("初始化资源 Provider；必须在 UpdateAsync 之后、LoadAsync 之前调用",
            Stability = ApiStability.Stable)]
        public static async UniTask InitializeAsync(
            CancellationToken ct = default,
            AssetCachePolicy policy = null)
        {
            AssetBundlePathResolver.Initialize();

            _provider = await AssetBundleProvider.CreateAsync(ct);

            // 必须注入泄漏检测器。
            // 之前 new AssetService(_provider) 只传了 provider，泄漏检测器为 null，
            // 导致「故意泄漏一个 handle，退出时能被检出」这条验收永远不可能通过。
            LeakDetector = new AssetLeakDetector();

            CachePolicy = policy ?? DefaultPolicy();
            _service = new AssetService(_provider, LeakDetector, CachePolicy);

            NovaLog.Info(LogChannel.Asset, "assets.ready",
                new[]
                {
                    new LogField("version", AssetBundlePathResolver.CurrentVersion),
                    new LogField("bundles", _provider.LoadedBundleCount),
                    new LogField("leakDetector", true),
                    new LogField("unloadOnZeroRef", CachePolicy.UnloadOnZeroRef),
                    new LogField("deferredUnloadSeconds", CachePolicy.DeferredUnloadSeconds),
                    new LogField("lowMemoryThresholdMb", CachePolicy.LowMemoryThresholdMb),
                });
        }

        /// <summary>当前生效的缓存策略。</summary>
        public static AssetCachePolicy CachePolicy { get; private set; }

        private static AssetCachePolicy DefaultPolicy()
        {
#if UNITY_EDITOR
            return AssetCachePolicy.Immediate();
#else
            return AssetCachePolicy.Mobile();
#endif
        }

        /// <summary>
        /// 缓存检查点：清理到期条目 + 低内存主动清理。
        /// 由 GameBootstrap.Update 每帧驱动；无待清理项时开销可忽略。
        /// </summary>
        public static void Tick() => _service?.Tick();

        /// <summary>当前正在等待延迟卸载的资源数。</summary>
        public static int PendingUnloadCount => _service?.PendingUnloadCount ?? 0;

        /// <summary>立即清空所有延迟卸载条目（切场景 / 内存告警）。</summary>
        public static int PurgeDeferred() => _service?.SweepDeferredUnloads() ?? 0;

        /// <summary>
        /// 响应系统低内存告警：把延迟卸载区里的资源全部立即卸载。
        /// 挂在 Application.lowMemory 上，返回本次释放的条目数。
        /// </summary>
        public static int HandleLowMemory() => _service?.HandleLowMemory() ?? 0;

        /// <summary>当前泄漏检测器（供 MCP / 调试面板查询未释放句柄）。</summary>
        public static IAssetLeakDetector LeakDetector { get; private set; }

        /// <summary>加载资源。返回的 handle 必须 Dispose（推荐 using）。</summary>
        [GameApi("按 key 加载资源；返回的 handle 必须 Dispose，否则引用计数不归零",
            Stability = ApiStability.Stable)]
        public static UniTask<IAssetHandle<T>> LoadAsync<T>(string key, CancellationToken ct = default)
            where T : UnityEngine.Object
        {
            if (_service == null)
                throw new InvalidOperationException("NovaAssets 未初始化，请先 await NovaAssets.InitializeAsync()");

            return _service.LoadAsync<T>(key, ct);
        }

        /// <summary>卸载所有已加载 Bundle（切场景或内存告警时用）。</summary>
        public static void UnloadAll()
        {
            _provider?.UnloadAll();
            NovaLog.Info(LogChannel.Asset, "assets.unload_all");
        }

        /// <summary>清理旧版本缓存目录。</summary>
        public static void CleanOldVersions(string keepVersion)
        {
            var root = Path.GetDirectoryName(AssetBundlePathResolver.CacheRoot);
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;

            var preserveVersions = new System.Collections.Generic.HashSet<string>(
                _provider?.GetCacheVersionsInUse() ?? Array.Empty<string>(), StringComparer.Ordinal);
            foreach (var dir in Directory.GetDirectories(root))
            {
                var version = Path.GetFileName(dir);
                if (string.Equals(version, keepVersion, StringComparison.Ordinal) || preserveVersions.Contains(version)) continue;
                try { Directory.Delete(dir, true); } catch { /* ignore */ }
            }
        }

        private static AssetBundleCatalog LoadLocalCatalog()
            => LoadLocalCatalog(AssetBundlePathResolver.CurrentVersion);

        private static AssetBundleCatalog LoadLocalCatalog(string cacheVersion)
        {
            try
            {
                if (!AssetBundlePathResolver.BuiltinSupportsFileAccess)
                {
                    var cached = AssetBundlePathResolver.GetCachedCatalogPath(cacheVersion);
                    return File.Exists(cached)
                        ? AssetBundleCatalog.FromJson(File.ReadAllText(cached))
                        : null;
                }

                var cachedPath = AssetBundlePathResolver.GetCachedCatalogPath(cacheVersion);
                var path = File.Exists(cachedPath)
                    ? cachedPath
                    : Path.Combine(AssetBundlePathResolver.BuiltinRoot, AssetBundlePathResolver.CatalogFile);
                if (!File.Exists(path)) return null;
                return AssetBundleCatalog.FromJson(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                NovaLog.Warn(LogChannel.Asset, "assets.catalog.read_failed",
                    new[] { new LogField("error", ex.Message) });
                return null;
            }
        }
    }
}
