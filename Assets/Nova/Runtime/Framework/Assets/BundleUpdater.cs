using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using UnityEngine;
using UnityEngine.Networking;

namespace Nova.Framework.Assets
{
    /// <summary>下载器行为配置。</summary>
    public sealed class BundleDownloadOptions
    {
        public int MaxRetry = 3;
        public float RetryDelaySeconds = 1f;

        /// <summary>断点续传：用 HTTP Range 从 .tmp 已有长度继续。</summary>
        public bool ResumeEnabled = true;

        /// <summary>下载完成后按清单 CRC32 强校验，不匹配则丢弃重下。</summary>
        public bool VerifyCrc = true;

        /// <summary>下载完成后按清单 SHA-256 强校验。</summary>
        public bool VerifySha256 = true;

        /// <summary>更新成功后清理其它版本的缓存目录。</summary>
        public bool CleanOldVersions = true;

        /// <summary>当前 Provider 仍会读取或持有的缓存版本，清理时跳过。</summary>
        public HashSet<string> PreserveCacheVersions = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>单包超时（秒），0 表示不限。</summary>
        public float TimeoutSeconds = 120f;

        /// <summary>
        /// 并发下载数。1 = 串行。
        /// 移动端建议 2-3：太高会抢带宽反而拖慢首包，也容易触发服务端限流。
        /// </summary>
        public int MaxConcurrency = 3;

        /// <summary>
        /// 总带宽上限（字节/秒），0 表示不限速。
        /// 按所有并发请求合并计算，用于“后台更新不卡游戏”的场景。
        /// </summary>
        public long MaxBytesPerSecond = 0;

        /// <summary>
        /// 清单地址覆盖。为空时用 {RemoteBaseUrl}/bundle-manifest.json。
        /// 支持 http(s) 与本地绝对路径——本地路径用于联调与离线包校验。
        /// </summary>
        public string ManifestUrlOverride;

        /// <summary>
        /// 本次下载使用的 CDN 根地址（如 https://cdn.example.com/StandaloneWindows64/1.0.0）。
        /// 为空时回落到 <see cref="AssetBundlePathResolver.RemoteRoot"/>。
        ///
        /// 为什么随请求传递而不是只读全局：全局可变状态会被多个调用方互相覆盖
        /// （例如同时存在两个更新流程时，A 会把 B 的地址改掉）。
        /// </summary>
        public string RemoteBaseUrl;

        /// <summary>
        /// 本次更新的缓存目标版本。为空时沿用 AssetBundlePathResolver.CurrentVersion。
        /// 在拉取清单后应设置为清单中的版本，确保包文件与 Catalog 写入同一目录。
        /// </summary>
        public string CacheVersion;

        /// <summary>
        /// Optional publisher-signature verifier supplied by the host application.
        /// The framework never embeds a private key or assumes a concrete crypto
        /// provider. Set <see cref="RequireManifestVerification"/> for production.
        /// </summary>
        [NonSerialized]
        public IReleaseManifestVerifier ManifestVerifier;

        /// <summary>
        /// Reject manifests when no verifier is configured or verification fails.
        /// Keep false for local/offline development only.
        /// </summary>
        [NonSerialized]
        public bool RequireManifestVerification;
    }

    /// <summary>一次更新的结果。</summary>
    public sealed class BundleDownloadReport
    {
        public string Version;
        public int Downloaded;
        public int Skipped;
        public int Failed;
        public long Bytes;
        public double ElapsedSeconds;
        public long ThrottledBytesPerSecond;
        public readonly List<string> Errors = new List<string>();

        public bool Success => Failed == 0;

        /// <summary>实际平均速率（字节/秒）。</summary>
        public double AverageBytesPerSecond
            => ElapsedSeconds <= 0 ? 0 : Bytes / ElapsedSeconds;

        public string Summary =>
            $"version={Version} downloaded={Downloaded} skipped={Skipped} failed={Failed} " +
            $"bytes={Bytes} elapsed={ElapsedSeconds:F1}s avg={AverageBytesPerSecond / 1024:F1}KB/s " +
            $"limit={(ThrottledBytesPerSecond > 0 ? (ThrottledBytesPerSecond / 1024) + "KB/s" : "off")} " +
            $"errors=[{string.Join("; ", Errors)}]";
    }

    /// <summary>
    /// CDN 增量下载器。
    ///
    /// 流程：拉远端清单 → 与本地 Catalog 比 hash → 只下差异包 → 断点续传 → CRC32 校验 → 落缓存 → 清理旧版本。
    /// 与 <see cref="AssetBundlePathResolver"/> 配合：缓存优先，内置回落。
    ///
    /// 线程约束：UnityWebRequest 必须主线程；文件与 CRC 计算不依赖主线程。
    /// </summary>
    public sealed class BundleUpdater
    {
        public BundleDownloadOptions Options { get; }

        /// <summary>本次使用的 CDN 根地址（options 优先，回落全局）。</summary>
        private string RemoteBase
            => string.IsNullOrEmpty(Options.RemoteBaseUrl)
                ? AssetBundlePathResolver.RemoteRoot
                : Options.RemoteBaseUrl;

        private string TargetVersion
            => string.IsNullOrEmpty(Options.CacheVersion)
                ? AssetBundlePathResolver.CurrentVersion
                : Options.CacheVersion;

        public BundleUpdater(BundleDownloadOptions options = null)
            => Options = options ?? new BundleDownloadOptions();

        // ── 拉清单 ────────────────────────────────────────────

        public async UniTask<RemoteBundleManifest> FetchManifestAsync(CancellationToken ct)
        {
            var manifestText = await LoadManifestTextAsync(ct);

            var manifest = RemoteBundleManifest.FromJson(manifestText, out var signedEnvelope);

            if (Options.RequireManifestVerification && Options.ManifestVerifier == null)
                throw new InvalidOperationException(
                    "Remote manifest verification is required but no IReleaseManifestVerifier was configured.");

            if (Options.RequireManifestVerification && signedEnvelope == null)
                throw new InvalidOperationException(
                    "Remote manifest verification is required but the document is not a signed manifest envelope.");

            if (Options.ManifestVerifier != null)
            {
                if (!Options.ManifestVerifier.Verify(manifestText, manifest, out var verificationError))
                    throw new InvalidOperationException(
                        $"Remote manifest signature verification failed: {verificationError ?? "unknown error"}");
            }

            NovaLog.Info(LogChannel.Asset, "asset.manifest.fetched",
                new[]
                {
                    new LogField("version", manifest.version),
                    new LogField("platform", manifest.platform),
                    new LogField("bundles", manifest.bundles.Length),
                });

            return manifest;
        }

        private async UniTask<string> LoadManifestTextAsync(CancellationToken ct)
        {
            var overrideUrl = Options.ManifestUrlOverride;

            // 本地文件（联调/离线校验）：不走网络。
            if (!string.IsNullOrEmpty(overrideUrl) && !overrideUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(overrideUrl))
                    throw new FileNotFoundException($"manifest file not found: {overrideUrl}");

                return File.ReadAllText(overrideUrl);
            }

            Exception remoteError = null;
            if (!string.IsNullOrEmpty(overrideUrl) || !string.IsNullOrEmpty(RemoteBase))
            {
                var url = string.IsNullOrEmpty(overrideUrl)
                    ? CombineRemote(RemoteBase, AssetBundlePathResolver.ManifestFile)
                    : overrideUrl;

                try
                {
                    return await GetTextAsync(url, ct);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    remoteError = ex;
                }
            }

            // Offline startup/update can still use a manifest shipped in StreamingAssets.
            // Android's StreamingAssets is an APK URL and must go through UnityWebRequest.
            try
            {
                if (AssetBundlePathResolver.BuiltinSupportsFileAccess)
                    return File.ReadAllText(Path.Combine(AssetBundlePathResolver.BuiltinRoot,
                        AssetBundlePathResolver.ManifestFile));

                return await GetTextAsync(AssetBundlePathResolver.GetBuiltinManifestUrl(), ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception builtinError)
            {
                throw new InvalidOperationException(
                    $"manifest unavailable from remote and built-in sources. remote={remoteError?.Message ?? "not configured"}; " +
                    $"builtin={builtinError.Message}", remoteError ?? builtinError);
            }
        }

        private static async UniTask<string> GetTextAsync(string url, CancellationToken ct)
        {
            using var request = UnityWebRequest.Get(url);
            await SendAsync(request, ct);

            if (request.result != UnityWebRequest.Result.Success)
                throw new InvalidOperationException($"request failed: {request.error} url={url}");

            return request.downloadHandler.text;
        }

        // ── 差异计算 ──────────────────────────────────────────

        public BundleUpdatePlan Plan(
            RemoteBundleManifest remote,
            AssetBundleCatalog local,
            bool localCatalogIsBuiltin = false)
        {
            var sources = new List<LocalBundleCatalog>();
            if (local != null)
                sources.Add(new LocalBundleCatalog(
                    localCatalogIsBuiltin ? "builtin" : AssetBundlePathResolver.CurrentVersion,
                    local,
                    localCatalogIsBuiltin));

            return Plan(remote, sources);
        }

        public BundleUpdatePlan Plan(
            RemoteBundleManifest remote,
            IReadOnlyList<LocalBundleCatalog> localCatalogs)
        {
            if (remote == null) throw new ArgumentNullException(nameof(remote));
            ValidateRemoteManifest(remote);
            if (string.IsNullOrWhiteSpace(Options.CacheVersion)) Options.CacheVersion = remote.version;
            EnsureTargetVersionIsImmutable(remote, localCatalogs, TargetVersion);
            EnsureTargetVersionIsImmutableOnDisk(remote, TargetVersion);

            var download = new List<string>();
            var keep = new List<string>();
            var removedNames = new HashSet<string>(StringComparer.Ordinal);
            var reuse = new List<BundleCacheReuse>();
            long bytes = 0;

            foreach (var bundle in remote.bundles)
            {
                var reusablePath = FindReusableBundle(bundle, localCatalogs);
                if (reusablePath != null)
                {
                    keep.Add(bundle.name);
                    if (!string.Equals(reusablePath,
                            AssetBundlePathResolver.GetCachedBundlePath(bundle.name, TargetVersion),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        // The source and catalog must be promoted together. Provider reads only
                        // from the active version directory after this update completes.
                        reuse.Add(new BundleCacheReuse
                        {
                            BundleName = bundle.name,
                            SourcePath = reusablePath,
                        });
                    }
                    continue;
                }

                if (HasUsableBuiltinBundle(bundle, localCatalogs))
                {
                    keep.Add(bundle.name);
                    continue;
                }

                download.Add(bundle.name);
                bytes += bundle.size;
            }

            var remoteNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var b in remote.bundles) remoteNames.Add(b.name);

            if (localCatalogs != null)
                foreach (var source in localCatalogs)
                    if (source?.Catalog?.bundles != null)
                        foreach (var localBundle in source.Catalog.bundles)
                            if (localBundle != null && !string.IsNullOrEmpty(localBundle.name) &&
                                !remoteNames.Contains(localBundle.name))
                                removedNames.Add(localBundle.name);

            var plan = new BundleUpdatePlan
            {
                LocalVersion = AssetBundlePathResolver.CurrentVersion,
                RemoteVersion = remote.version,
                ToDownload = download.ToArray(),
                ToKeep = keep.ToArray(),
                Removed = new List<string>(removedNames).ToArray(),
                DownloadBytes = bytes,
            };

            plan.ReuseFromCache.AddRange(reuse);

            NovaLog.Info(LogChannel.Asset, "asset.update.plan",
                new[]
                {
                    new LogField("local", plan.LocalVersion),
                    new LogField("remote", plan.RemoteVersion),
                    new LogField("download", plan.ToDownload.Length),
                    new LogField("keep", plan.ToKeep.Length),
                    new LogField("bytes", plan.DownloadBytes),
                });

            return plan;
        }

        private static void EnsureTargetVersionIsImmutable(
            RemoteBundleManifest remote, IReadOnlyList<LocalBundleCatalog> localCatalogs, string targetVersion)
        {
            if (localCatalogs == null) return;
            foreach (var source in localCatalogs)
            {
                if (source == null || source.IsBuiltin || source.Catalog == null ||
                    !string.Equals(source.Version, targetVersion, StringComparison.Ordinal))
                    continue;

                if (!CatalogMatchesManifest(source.Catalog, remote))
                    throw new InvalidOperationException(
                        $"AssetBundle version '{targetVersion}' already exists with different content. " +
                        "Publish changed bundles under a new manifest version so active loads never read overwritten files.");
            }
        }

        /// <summary>
        /// Protect callers that invoke DownloadAsync directly without first building a
        /// Plan. A published target version must never be overwritten in place.
        /// </summary>
        private static void EnsureTargetVersionIsImmutableOnDisk(
            RemoteBundleManifest remote, string targetVersion)
        {
            string catalogPath;
            try
            {
                catalogPath = AssetBundlePathResolver.GetCachedCatalogPath(targetVersion);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Cannot validate target AssetBundle version '{targetVersion}'.", ex);
            }

            if (!File.Exists(catalogPath)) return;

            AssetBundleCatalog existing;
            try
            {
                existing = AssetBundleCatalog.FromJson(File.ReadAllText(catalogPath));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"AssetBundle version '{targetVersion}' has an invalid Catalog. " +
                    "Repair or remove the incomplete cache before downloading it again.", ex);
            }

            if (!CatalogMatchesManifest(existing, remote))
                throw new InvalidOperationException(
                    $"AssetBundle version '{targetVersion}' already exists with different content. " +
                    "Publish changed bundles under a new manifest version so active loads never read overwritten files.");
        }

        private static bool CatalogMatchesManifest(AssetBundleCatalog catalog, RemoteBundleManifest remote)
        {
            var localBundles = catalog.bundles ?? Array.Empty<AssetBundleCatalog.BundleDesc>();
            if (localBundles.Length != remote.bundles.Length) return false;

            var localAssets = catalog.assets ?? Array.Empty<AssetBundleCatalog.AssetDesc>();
            var remoteAssetCount = 0;
            foreach (var bundle in remote.bundles)
                remoteAssetCount += bundle.assets?.Length ?? 0;
            if (localAssets.Length != remoteAssetCount) return false;

            foreach (var remoteBundle in remote.bundles)
            {
                AssetBundleCatalog.BundleDesc localBundle = null;
                foreach (var candidate in localBundles)
                {
                    if (candidate != null && string.Equals(candidate.name, remoteBundle.name,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        localBundle = candidate;
                        break;
                    }
                }

                if (localBundle == null ||
                    !string.Equals(localBundle.hash, remoteBundle.hash, StringComparison.Ordinal) ||
                    localBundle.size != remoteBundle.size ||
                    !SameStringSet(localBundle.deps, remoteBundle.deps))
                    return false;

                // Catalogs generated before integrity fields were introduced have
                // zero/empty values. Keep those catalogs readable while enforcing
                // every field that is present in the existing immutable catalog.
                if (localBundle.crc != 0 && remoteBundle.crc != 0 && localBundle.crc != remoteBundle.crc)
                    return false;
                if (!string.IsNullOrWhiteSpace(localBundle.sha256) &&
                    !string.Equals(localBundle.sha256, remoteBundle.sha256, StringComparison.OrdinalIgnoreCase))
                    return false;

                var expectedAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var remoteAssets = remoteBundle.assets ?? Array.Empty<string>();
                foreach (var asset in remoteAssets)
                {
                    if (string.IsNullOrWhiteSpace(asset)) return false;
                    // The builder emits key=asset and asset=asset. Keep the pair
                    // shape identical to the local Catalog comparison below.
                    expectedAssets.Add(AssetService.NormalizeKey(asset) + "\u001f" + asset);
                }

                var actualAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var asset in localAssets)
                    if (asset != null && string.Equals(asset.bundle, remoteBundle.name,
                            StringComparison.OrdinalIgnoreCase))
                        actualAssets.Add(AssetService.NormalizeKey(asset.key) + "\u001f" +
                                         asset.asset);

                if (expectedAssets.Count != remoteAssets.Length ||
                    actualAssets.Count != expectedAssets.Count) return false;
                foreach (var asset in expectedAssets)
                    if (!actualAssets.Contains(asset)) return false;
            }

            return true;
        }

        private static bool SameStringSet(string[] left, string[] right)
        {
            left = left ?? Array.Empty<string>();
            right = right ?? Array.Empty<string>();
            if (left.Length != right.Length) return false;
            var values = new HashSet<string>(left, StringComparer.OrdinalIgnoreCase);
            if (values.Count != left.Length) return false;
            var compared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in right)
                if (!values.Contains(value) || !compared.Add(value)) return false;
            return compared.Count == values.Count;
        }

        private string FindReusableBundle(
            RemoteBundleEntry remote,
            IReadOnlyList<LocalBundleCatalog> localCatalogs)
        {
            if (localCatalogs == null) return null;

            // Prefer an already valid target-version file, then the most recently written
            // cache versions. LoadCatalogsForUpdateAsync returns caches newest first.
            for (var phase = 0; phase < 2; phase++)
            {
                foreach (var source in localCatalogs)
                {
                    if (source == null || source.IsBuiltin || source.Catalog?.bundles == null) continue;
                    var isTargetVersion = string.Equals(source.Version, TargetVersion, StringComparison.Ordinal);
                    if ((phase == 0) != isTargetVersion) continue;

                    var hasMatchingHash = false;
                    foreach (var localBundle in source.Catalog.bundles)
                    {
                        if (localBundle == null || !string.Equals(localBundle.name, remote.name, StringComparison.Ordinal) ||
                            !string.Equals(localBundle.hash, remote.hash, StringComparison.Ordinal)) continue;
                        hasMatchingHash = true;
                        break;
                    }

                    if (!hasMatchingHash) continue;

                    string path;
                    try { path = AssetBundlePathResolver.GetCachedBundlePath(remote.name, source.Version); }
                    catch (ArgumentException) { continue; }

                    if (IsCachedBundleValid(path, remote)) return path;
                }
            }

            return null;
        }

        private bool HasUsableBuiltinBundle(
            RemoteBundleEntry remote,
            IReadOnlyList<LocalBundleCatalog> localCatalogs)
        {
            if (localCatalogs == null) return false;

            foreach (var source in localCatalogs)
            {
                if (source?.IsBuiltin != true || source.Catalog?.bundles == null) continue;

                var hasMatchingHash = false;
                foreach (var localBundle in source.Catalog.bundles)
                {
                    if (localBundle == null || !string.Equals(localBundle.name, remote.name, StringComparison.Ordinal) ||
                        !string.Equals(localBundle.hash, remote.hash, StringComparison.Ordinal)) continue;
                    hasMatchingHash = true;
                    break;
                }

                if (!hasMatchingHash) continue;
                if (!AssetBundlePathResolver.BuiltinSupportsFileAccess) return true;

                try
                {
                    if (IsCachedBundleValid(AssetBundlePathResolver.GetBuiltinBundlePath(remote.name), remote))
                        return true;
                }
                catch (ArgumentException) { }
            }

            return false;
        }

        private bool IsCachedBundleValid(string path, RemoteBundleEntry remote)
        {
            try
            {
                if (!File.Exists(path)) return false;
                var info = new FileInfo(path);
                if (info.Length <= 0 || (remote.size > 0 && info.Length != remote.size)) return false;
                return AssetBundleIntegrity.IsValidFile(
                    path, remote.size, remote.crc, remote.sha256,
                    Options.VerifyCrc, Options.VerifySha256);
            }
            catch
            {
                return false;
            }
        }

        // ── 执行下载 ──────────────────────────────────────────

        public async UniTask<BundleDownloadReport> DownloadAsync(
            RemoteBundleManifest remote,
            BundleUpdatePlan plan,
            IProgress<float> progress = null,
            CancellationToken ct = default)
        {
            if (remote == null) throw new ArgumentNullException(nameof(remote));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            ValidateRemoteManifest(remote);
            if (string.IsNullOrWhiteSpace(Options.CacheVersion)) Options.CacheVersion = remote.version;
            if (!string.Equals(TargetVersion, remote.version, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Cache target version '{TargetVersion}' does not match manifest version '{remote.version}'");

            EnsureTargetVersionIsImmutableOnDisk(remote, TargetVersion);

            var report = new BundleDownloadReport
            {
                Version = remote.version,
                Skipped = plan.ToKeep.Length,
            };

            var started = DateTime.UtcNow;

            if (plan.ToDownload.Length == 0)
            {
                NovaLog.Info(LogChannel.Asset, "asset.update.nothing_to_do");

                if (PromoteCachedBundles(remote, plan, report))
                    await FinishAsync(remote, plan, report, progress, ct);
                return report;
            }

            Directory.CreateDirectory(AssetBundlePathResolver.GetCacheRoot(TargetVersion));

            // 收集可下载条目（清单缺失的直接记失败）
            var entries = new List<RemoteBundleEntry>();
            foreach (var name in plan.ToDownload)
            {
                var entry = FindEntry(remote, name);
                if (entry == null)
                {
                    report.Failed++;
                    report.Errors.Add($"{name}: manifest entry missing");
                    continue;
                }
                entries.Add(entry);
            }

            if (entries.Count == 0)
            {
                report.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
                return report;
            }

            var totalBytes = Math.Max(plan.DownloadBytes, 1);
            var progressByIndex = new long[entries.Count];
            var throttle = new DownloadThrottle(Options.MaxBytesPerSecond);
            var progressSync = new object();
            var cursor = 0;

            void ReportProgress()
            {
                if (progress == null) return;

                lock (progressSync)
                {
                    long done = 0;
                    for (var i = 0; i < progressByIndex.Length; i++) done += progressByIndex[i];
                    progress.Report(Math.Min(1f, (float)done / totalBytes));
                }
            }

            async UniTask WorkerAsync()
            {
                while (true)
                {
                    int index;

                    lock (progressSync)
                    {
                        if (cursor >= entries.Count) return;
                        index = cursor++;
                    }

                    var entry = entries[index];

                    try
                    {
                        await DownloadOneAsync(entry, ct, absolute =>
                        {
                            progressByIndex[index] = Math.Min(absolute, entry.size);
                            ReportProgress();
                        }, throttle);

                        progressByIndex[index] = entry.size;
                        ReportProgress();

                        lock (progressSync)
                        {
                            report.Downloaded++;
                            report.Bytes += entry.size;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lock (progressSync)
                        {
                            report.Failed++;
                            report.Errors.Add($"{entry.name}: {ex.Message}");
                        }

                        NovaLog.Error(LogChannel.Asset, "asset.update.bundle_failed",
                            new[]
                            {
                                new LogField("bundle", entry.name),
                                new LogField("error", ex.Message),
                            });
                    }
                }
            }

            var workers = new List<UniTask>();
            var workerCount = Math.Max(1, Math.Min(Options.MaxConcurrency, entries.Count));

            for (var i = 0; i < workerCount; i++)
                workers.Add(WorkerAsync());

            await UniTask.WhenAll(workers);

            report.ThrottledBytesPerSecond = Options.MaxBytesPerSecond;

            if (report.Success && PromoteCachedBundles(remote, plan, report))
                await FinishAsync(remote, plan, report, progress, ct);

            report.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;

            NovaLog.Write(report.Success ? LogLevel.Info : LogLevel.Warning,
                LogChannel.Asset, "asset.update.finished",
                new[] { new LogField("report", report.Summary) });

            return report;
        }

        private async UniTask FinishAsync(
            RemoteBundleManifest remote,
            BundleUpdatePlan plan,
            BundleDownloadReport report,
            IProgress<float> progress,
            CancellationToken ct)
        {
            // 把「内置 + 下载」合并成完整 Catalog，运行期优先读缓存。
            WriteMergedCatalog(remote, TargetVersion);

            // Publish the pointer only after every target bundle and the Catalog are
            // complete. A restart can therefore recover the previous version if the
            // process dies during download or Catalog generation.
            AssetBundlePathResolver.CommitActiveVersion(TargetVersion);
            AssetBundlePathResolver.CurrentVersion = TargetVersion;

            if (Options.CleanOldVersions)
                CleanOldVersions(TargetVersion, Options.PreserveCacheVersions);

            // WebGL's persistentDataPath is backed by IndexedDB. Flush after the
            // completed bundle set and its Catalog are written so reloads see a
            // consistent version rather than partially persisted metadata.
            await WebGlPersistentStorageSync.FlushAsync(ct);

            progress?.Report(1f);

            await UniTask.Yield();
        }

        private static void ValidateRemoteManifest(RemoteBundleManifest remote)
        {
            if (remote.schemaVersion != 1)
                throw new FormatException($"unsupported remote manifest schemaVersion '{remote.schemaVersion}'");
            if (string.IsNullOrWhiteSpace(remote.version))
                throw new FormatException("remote manifest version is empty");

            // Resolving the root validates that the version is a single safe path segment.
            AssetBundlePathResolver.GetCacheRoot(remote.version);
            if (remote.bundles == null) throw new FormatException("remote manifest bundles are missing");

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var bundle in remote.bundles)
            {
                if (bundle == null || string.IsNullOrWhiteSpace(bundle.name))
                    throw new FormatException("remote manifest contains a bundle with an empty name");
                if (string.IsNullOrWhiteSpace(bundle.hash))
                    throw new FormatException($"remote manifest bundle '{bundle.name}' has an empty hash");
                if (!string.IsNullOrWhiteSpace(bundle.sha256) && !AssetBundleIntegrity.IsSha256(bundle.sha256))
                    throw new FormatException($"remote manifest bundle '{bundle.name}' has an invalid sha256");
                if (bundle.size < 0)
                    throw new FormatException($"remote manifest bundle '{bundle.name}' has a negative size");
                if (!names.Add(bundle.name))
                    throw new FormatException($"remote manifest contains duplicate bundle '{bundle.name}'");

                // Validate nested names before they are joined with a filesystem cache path.
                AssetBundlePathResolver.GetCachedBundlePath(bundle.name, remote.version);
            }
        }

        // ── 单包下载（含断点续传与校验） ──────────────────────

        private async UniTask DownloadOneAsync(
            RemoteBundleEntry entry,
            CancellationToken ct,
            Action<long> onAbsoluteBytes,
            DownloadThrottle throttle)
        {
            var url = string.IsNullOrEmpty(RemoteBase)
                ? AssetBundlePathResolver.GetRemoteBundleUrl(entry.name)
                : CombineRemote(RemoteBase, entry.name);
            var target = AssetBundlePathResolver.GetCachedBundlePath(entry.name, TargetVersion);
            var temp = target + ".tmp";

            // bundle 名可能带目录（如 module/ui/hero），必须先把父目录建出来，
            // 否则 FileStream 会抛 "Could not find a part of the path"。
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            for (var attempt = 1; attempt <= Options.MaxRetry; attempt++)
            {
                try
                {
                    var existing = Options.ResumeEnabled && File.Exists(temp)
                        ? new FileInfo(temp).Length
                        : 0;

                    // 已有长度达到或超过目标大小：不复用，重下。
                    if (existing >= entry.size) existing = 0;

                    await TransferAsync(entry, url, temp, existing, onAbsoluteBytes, throttle, ct);

                    var actualBytes = new FileInfo(temp).Length;

                    if (entry.size > 0 && actualBytes != entry.size)
                        throw new IOException($"size mismatch expected={entry.size} actual={actualBytes}");

                    if (Options.VerifyCrc && entry.crc != 0)
                    {
                        var actualCrc = Crc32File(temp);
                        if (actualCrc != entry.crc)
                            throw new IOException($"crc mismatch expected={entry.crc} actual={actualCrc}");
                    }

                    if (Options.VerifySha256 && !string.IsNullOrWhiteSpace(entry.sha256))
                    {
                        var actualSha256 = AssetBundleIntegrity.Sha256File(temp);
                        if (!string.Equals(actualSha256, entry.sha256, StringComparison.OrdinalIgnoreCase))
                            throw new IOException($"sha256 mismatch expected={entry.sha256} actual={actualSha256}");
                    }

                    if (File.Exists(target)) File.Delete(target);
                    File.Move(temp, target);

                    NovaLog.Info(LogChannel.Asset, "asset.update.bundle_ok",
                        new[]
                        {
                            new LogField("bundle", entry.name),
                            new LogField("bytes", actualBytes),
                            new LogField("resumed", existing > 0),
                            new LogField("attempt", attempt),
                        });

                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    NovaLog.Warn(LogChannel.Asset, "asset.update.retry",
                        new[]
                        {
                            new LogField("bundle", entry.name),
                            new LogField("attempt", attempt),
                            new LogField("error", ex.Message),
                        });

                    if (attempt >= Options.MaxRetry)
                    {
                        TryDelete(temp);
                        throw;
                    }

                    await UniTask.Delay(TimeSpan.FromSeconds(Options.RetryDelaySeconds), cancellationToken: ct);
                }
            }
        }

        private async UniTask TransferAsync(
            RemoteBundleEntry entry,
            string url,
            string temp,
            long offset,
            Action<long> onAbsoluteBytes,
            DownloadThrottle throttle,
            CancellationToken ct)
        {
            var streamDir = Path.GetDirectoryName(temp);
            if (!string.IsNullOrEmpty(streamDir)) Directory.CreateDirectory(streamDir);

            var targetSize = entry.size > 0 ? entry.size : -1;
            var position = offset;

            // 限速时必须分段请求：UnityWebRequest 没有暂停/限速接口，
            // 一次整包请求会在后台线程把数据全部拉完，主线程的令牌桶拦不住。
            // 分段后用 Range 逐块拉，块与块之间由令牌桶决定等待多久。
            var chunkSize = throttle.IsLimited ? throttle.ChunkSize : 0;

            var fileMode = offset > 0 ? FileMode.Append : FileMode.Create;
            using var stream = new FileStream(temp, fileMode, FileAccess.Write);

            while (targetSize < 0 || position < targetSize)
            {
                ct.ThrowIfCancellationRequested();

                var rangeEnd = -1L;

                if (chunkSize > 0)
                {
                    rangeEnd = targetSize > 0
                        ? Math.Min(position + chunkSize - 1, targetSize - 1)
                        : position + chunkSize - 1;
                }

                var rangeHeader = rangeEnd >= 0
                    ? $"bytes={position}-{rangeEnd}"
                    : $"bytes={position}-";

                using var request = UnityWebRequest.Get(url);
                request.SetRequestHeader("Range", rangeHeader);

                var op = request.SendWebRequest();
                var startedAt = DateTime.UtcNow;

                while (!op.isDone)
                {
                    ct.ThrowIfCancellationRequested();

                    if (Options.TimeoutSeconds > 0f &&
                        (DateTime.UtcNow - startedAt).TotalSeconds > Options.TimeoutSeconds)
                    {
                        request.Abort();
                        throw new TimeoutException($"download timeout after {Options.TimeoutSeconds}s: {url} range={rangeHeader}");
                    }

                    await UniTask.Yield();
                }

                if (request.result != UnityWebRequest.Result.Success)
                    throw new IOException($"{request.error} url={url} code={request.responseCode} range={rangeHeader}");

                var bytes = request.downloadHandler.data;
                if (bytes == null || bytes.Length == 0)
                    throw new IOException($"empty payload url={url} range={rangeHeader}");

                // 服务器不支持 Range 时（200 而非 206），只能整包读取一次。
                var serverIgnoredRange = position > 0 && request.responseCode == 200;

                if (serverIgnoredRange)
                {
                    NovaLog.Warn(LogChannel.Asset, "asset.download.range_ignored",
                        new[] { new LogField("url", url), new LogField("offset", position) });

                    stream.SetLength(0);
                    position = 0;
                }

                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();

                position += bytes.Length;

                throttle?.AddBytes(bytes.Length);
                onAbsoluteBytes?.Invoke(position);

                if (throttle != null) await throttle.WaitAsync();

                // 整包响应已覆盖剩余全部内容，无需再分段。
                if (serverIgnoredRange || rangeEnd < 0) break;
                if (targetSize > 0 && position >= targetSize) break;
            }

            stream.Flush();
        }

        // ── Catalog 合并 ──────────────────────────────────────

        private static void WriteMergedCatalog(RemoteBundleManifest remote, string targetVersion)
        {
            var bundles = new AssetBundleCatalog.BundleDesc[remote.bundles.Length];
            var assets = new List<AssetBundleCatalog.AssetDesc>();

            for (var i = 0; i < remote.bundles.Length; i++)
            {
                var bundle = remote.bundles[i];
                bundles[i] = new AssetBundleCatalog.BundleDesc
                {
                    name = bundle.name,
                    logicalName = bundle.logicalName,
                    deps = bundle.deps,
                    hash = bundle.hash,
                    size = bundle.size,
                    crc = bundle.crc,
                    sha256 = bundle.sha256,
                };

                if (bundle.assets == null) continue;

                foreach (var asset in bundle.assets)
                {
                    assets.Add(new AssetBundleCatalog.AssetDesc
                    {
                        key = asset,
                        bundle = bundle.name,
                        asset = asset,
                    });
                }
            }

            var catalog = new AssetBundleCatalog
            {
                contentVersion = remote.version,
                platform = remote.platform,
                bundles = bundles,
                assets = assets.ToArray(),
            };

            var targetRoot = AssetBundlePathResolver.GetCacheRoot(targetVersion);
            Directory.CreateDirectory(targetRoot);
            var target = Path.Combine(targetRoot, AssetBundlePathResolver.CatalogFile);
            AssetBundlePathResolver.WriteAtomicText(target, catalog.ToJson(true));

            NovaLog.Info(LogChannel.Asset, "asset.catalog.merged",
                new[]
                {
                    new LogField("bundles", catalog.bundles.Length),
                    new LogField("assets", catalog.assets.Length),
                });
        }

        // ── 旧版本清理 ────────────────────────────────────────

        private static void CleanOldVersions(string keepVersion, ISet<string> preserveVersions)
        {
            try
            {
                var root = AssetBundlePathResolver.CacheVersionsRoot;
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;

                var removed = 0;

                foreach (var dir in Directory.GetDirectories(root))
                {
                    var name = Path.GetFileName(dir);
                    if (string.Equals(name, keepVersion, StringComparison.Ordinal)) continue;
                    if (preserveVersions != null && preserveVersions.Contains(name)) continue;

                    Directory.Delete(dir, true);
                    removed++;
                }

                if (removed > 0)
                {
                    NovaLog.Info(LogChannel.Asset, "asset.cache.cleaned",
                        new[]
                        {
                            new LogField("removed", removed),
                            new LogField("keep", keepVersion),
                        });
                }
            }
            catch (Exception ex)
            {
                NovaLog.Warn(LogChannel.Asset, "asset.cache.clean_failed",
                    new[] { new LogField("error", ex.Message) });
            }
        }

        private bool PromoteCachedBundles(
            RemoteBundleManifest remote,
            BundleUpdatePlan plan,
            BundleDownloadReport report)
        {
            if (plan.ReuseFromCache.Count == 0) return report.Success;

            foreach (var reuse in plan.ReuseFromCache)
            {
                try
                {
                    var entry = FindEntry(remote, reuse.BundleName);
                    if (entry == null) throw new FileNotFoundException("manifest entry missing");

                    var target = AssetBundlePathResolver.GetCachedBundlePath(reuse.BundleName, TargetVersion);
                    if (string.Equals(Path.GetFullPath(reuse.SourcePath), Path.GetFullPath(target),
                            StringComparison.OrdinalIgnoreCase))
                        continue;

                    var parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    var temporary = target + ".reuse.tmp";

                    if (!IsCachedBundleValid(reuse.SourcePath, entry))
                        throw new IOException("source cache bundle failed size or CRC validation");

                    File.Copy(reuse.SourcePath, temporary, overwrite: true);
                    if (!IsCachedBundleValid(temporary, entry))
                        throw new IOException("promoted cache bundle failed size or CRC validation");

                    if (File.Exists(target)) File.Delete(target);
                    File.Move(temporary, target);

                    NovaLog.Info(LogChannel.Asset, "asset.update.cache_reused",
                        new[]
                        {
                            new LogField("bundle", reuse.BundleName),
                            new LogField("source", reuse.SourcePath),
                            new LogField("target", target),
                        });
                }
                catch (Exception ex)
                {
                    report.Failed++;
                    report.Errors.Add($"{reuse.BundleName}: cached reuse failed: {ex.Message}");
                    NovaLog.Error(LogChannel.Asset, "asset.update.cache_reuse_failed",
                        new[]
                        {
                            new LogField("bundle", reuse.BundleName),
                            new LogField("error", ex.Message),
                        });
                    return false;
                }
            }

            return report.Success;
        }

        // ── 工具 ──────────────────────────────────────────────

        private static RemoteBundleEntry FindEntry(RemoteBundleManifest manifest, string name)
        {
            foreach (var bundle in manifest.bundles)
                if (bundle.name == name) return bundle;

            return null;
        }

        private static string CombineRemote(string root, string child)
        {
            if (string.IsNullOrEmpty(root)) return child;
            return root.TrimEnd('/', '\\') + "/" + child;
        }

        private static async UniTask SendAsync(UnityWebRequest request, CancellationToken ct)
        {
            var op = request.SendWebRequest();
            while (!op.isDone)
            {
                ct.ThrowIfCancellationRequested();
                await UniTask.Yield();
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
        }

        /// <summary>分块读文件算 CRC32，避免大包一次性进内存。</summary>
        public static uint Crc32File(string path)
            => AssetBundleIntegrity.Crc32File(path);

        /// <summary>
        /// 全局令牌桶限速器。所有并发下载共享同一份预算，
        /// 用「已下载字节 / 目标速率」与真实耗时比较，超出则让出时间片。
        /// 线程安全：多个 UnityWebRequest 轮询会在同一线程交替调用。
        /// </summary>
        private sealed class DownloadThrottle
        {
            private readonly long _bytesPerSecond;
            private readonly DateTime _startedAt = DateTime.UtcNow;
            private long _totalBytes;

            public DownloadThrottle(long bytesPerSecond) => _bytesPerSecond = bytesPerSecond;

            /// <summary>是否启用限速。</summary>
            public bool IsLimited => _bytesPerSecond > 0;

            /// <summary>
            /// 分段大小：约 0.5 秒的预算。
            /// 太小会请求过于频繁（连接开销超过传输），太大则令牌桶粒度粗、速率抖动。
            /// </summary>
            public int ChunkSize
            {
                get
                {
                    if (_bytesPerSecond <= 0) return 0;

                    var halfSecond = _bytesPerSecond / 2;
                    if (halfSecond < 32 * 1024) halfSecond = 32 * 1024;
                    if (halfSecond > 4 * 1024 * 1024) halfSecond = 4 * 1024 * 1024;

                    return (int)halfSecond;
                }
            }

            public void AddBytes(long delta)
            {
                if (_bytesPerSecond <= 0 || delta <= 0) return;
                Interlocked.Add(ref _totalBytes, delta);
            }

            /// <summary>按预算让出时间，使实际速率不超过上限。</summary>
            public async UniTask WaitAsync()
            {
                if (_bytesPerSecond <= 0) return;

                var total = Interlocked.Read(ref _totalBytes);
                if (total <= 0) return;

                var allowedSeconds = (double)total / _bytesPerSecond;
                var actualSeconds = (DateTime.UtcNow - _startedAt).TotalSeconds;
                var deficit = allowedSeconds - actualSeconds;

                if (deficit <= 0.002) return;

                await UniTask.Delay(TimeSpan.FromSeconds(deficit));
            }
        }
    }
}

