using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// Centralizes the paths used by the AssetBundle runtime and updater.
    /// RemoteRoot points directly at a platform/version directory containing the
    /// bundles, AssetBundleCatalog.json, and bundle-manifest.json.
    /// </summary>
    public static class AssetBundlePathResolver
    {
        public const string AbFolder = "AB";
        public const string CatalogFile = "AssetBundleCatalog.json";
        public const string ManifestFile = "bundle-manifest.json";
        public const string ActiveVersionFile = "active-version.txt";

        private static string _streamingAssetsPath;
        private static string _persistentDataPath;
        private static bool _initialized;

        /// <summary>CDN platform/version directory containing bundles and metadata files.</summary>
        public static string RemoteRoot { get; set; }

        /// <summary>Version-specific persistent cache directory.</summary>
        public static string CurrentVersion { get; set; } = "0.0.0";

        public static bool UseWebRequest
        {
            get
            {
#if UNITY_ANDROID || UNITY_WEBGL
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>True when StreamingAssets can be accessed through ordinary file APIs.</summary>
        public static bool BuiltinSupportsFileAccess
        {
            get
            {
#if UNITY_ANDROID || UNITY_WEBGL
                return false;
#else
                return true;
#endif
            }
        }

        /// <summary>Must be called on the main thread before path properties are used.</summary>
        public static void Initialize()
        {
            if (_initialized) return;

            _streamingAssetsPath = Application.streamingAssetsPath;
            _persistentDataPath = Application.persistentDataPath;
            _initialized = true;

            // The active version is committed only after all bundles and the Catalog
            // for that version are complete. Restoring it here makes a process restart
            // use the last complete update instead of the default 0.0.0 directory.
            RestoreActiveVersion();

            Nova.Core.Logging.NovaLog.Info(Nova.Core.Logging.LogChannel.Asset, "asset.paths.initialized",
                new[]
                {
                    new Nova.Core.Logging.LogField("builtin", _streamingAssetsPath),
                    new Nova.Core.Logging.LogField("cache", _persistentDataPath),
                    new Nova.Core.Logging.LogField("remote", RemoteRoot),
                });
        }

        private static void EnsureInitialized()
        {
            if (!_initialized) Initialize();
        }

        /// <summary>Local StreamingAssets/AB directory. Use Builtin*Url methods on Android/WebGL.</summary>
        public static string BuiltinRoot
        {
            get { EnsureInitialized(); return Combine(_streamingAssetsPath, AbFolder); }
        }

        /// <summary>Root containing one persistent cache directory per content version.</summary>
        public static string CacheVersionsRoot
        {
            get { EnsureInitialized(); return Path.Combine(_persistentDataPath, AbFolder); }
        }

        /// <summary>Persistent cache directory for CurrentVersion.</summary>
        public static string CacheRoot => GetCacheRoot(CurrentVersion);

        /// <summary>Persistent pointer to the last atomically committed content version.</summary>
        public static string ActiveVersionPath
        {
            get { EnsureInitialized(); return Path.Combine(CacheVersionsRoot, ActiveVersionFile); }
        }

        /// <summary>Persistent cache directory for an explicit content version.</summary>
        public static string GetCacheRoot(string version)
            => Path.Combine(CacheVersionsRoot, ValidateVersion(version));

        public static string GetBuiltinBundlePath(string bundleName)
            => Path.Combine(BuiltinRoot, bundleName);

        public static string GetCachedBundlePath(string bundleName)
            => GetCachedBundlePath(bundleName, CurrentVersion);

        public static string GetCachedBundlePath(string bundleName, string version)
            => CombineUnderRoot(GetCacheRoot(version), bundleName);

        public static string GetCachedCatalogPath()
            => GetCachedCatalogPath(CurrentVersion);

        public static string GetCachedCatalogPath(string version)
            => Path.Combine(GetCacheRoot(version), CatalogFile);

        public static string GetBuiltinBundleUrl(string bundleName)
            => Combine(BuiltinRoot, bundleName);

        public static string GetBuiltinCatalogUrl()
            => Combine(BuiltinRoot, CatalogFile);

        public static string GetBuiltinManifestUrl()
            => Combine(BuiltinRoot, ManifestFile);

        public static bool HasCached(string bundleName)
            => HasCached(bundleName, CurrentVersion);

        public static bool HasCached(string bundleName, string version)
        {
            var path = GetCachedBundlePath(bundleName, version);

            try
            {
                return File.Exists(path) && new FileInfo(path).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Local filesystem path for cache-first desktop loading.</summary>
        public static string GetLocalBundlePath(string bundleName)
            => HasCached(bundleName) ? GetCachedBundlePath(bundleName) : GetBuiltinBundlePath(bundleName);

        /// <summary>
        /// Synchronous existence check for built-in bundles. APK and WebGL StreamingAssets
        /// are URL-backed, so their contents are checked by the async UnityWebRequest loader.
        /// </summary>
        public static bool HasBuiltin(string bundleName)
        {
            if (!BuiltinSupportsFileAccess) return false;

            try
            {
                var path = GetBuiltinBundlePath(bundleName);
                return File.Exists(path) && new FileInfo(path).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool HasLocal(string bundleName)
            => HasCached(bundleName) || HasBuiltin(bundleName);

        /// <summary>
        /// Synchronous local catalog path for platforms with filesystem-backed StreamingAssets.
        /// On Android/WebGL use the async provider catalog loader instead.
        /// </summary>
        public static string GetLocalCatalogPath()
        {
            var cached = GetCachedCatalogPath();
            if (File.Exists(cached)) return cached;
            return Path.Combine(BuiltinRoot, CatalogFile);
        }

        /// <summary>Returns directories for cached versions, newest modified first.</summary>
        public static string[] GetCachedVersionDirectories()
        {
            var root = CacheVersionsRoot;
            if (!Directory.Exists(root)) return Array.Empty<string>();

            var directories = new DirectoryInfo(root).GetDirectories();
            Array.Sort(directories, (left, right) => right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc));

            var paths = new string[directories.Length];
            for (var i = 0; i < directories.Length; i++) paths[i] = directories[i].FullName;
            return paths;
        }

        /// <summary>
        /// Restores the last complete cache version from the active-version pointer.
        /// If the pointer is damaged or points at an incomplete cache, the newest
        /// valid Catalog is selected and the pointer is repaired.
        /// </summary>
        public static bool RestoreActiveVersion()
        {
            EnsureInitializedWithoutRestore();

            var pointer = ActiveVersionPath;
            var pointerCandidates = new[] { pointer, pointer + ".bak" };
            foreach (var candidate in pointerCandidates)
            {
                try
                {
                    if (!File.Exists(candidate)) continue;
                    var pointedVersion = File.ReadAllText(candidate).Trim();
                    if (!IsValidCachedVersion(pointedVersion)) continue;

                    CurrentVersion = pointedVersion;
                    if (!string.Equals(candidate, pointer, StringComparison.OrdinalIgnoreCase))
                    {
                        try { WriteAtomicText(pointer, pointedVersion + "\n"); }
                        catch (Exception repairError)
                        {
                            Nova.Core.Logging.NovaLog.Warn(Nova.Core.Logging.LogChannel.Asset,
                                "asset.active_version.repair_failed",
                                new[]
                                {
                                    new Nova.Core.Logging.LogField("version", pointedVersion),
                                    new Nova.Core.Logging.LogField("error", repairError.Message),
                                });
                        }
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    Nova.Core.Logging.NovaLog.Warn(Nova.Core.Logging.LogChannel.Asset,
                        "asset.active_version.read_failed",
                        new[]
                        {
                            new Nova.Core.Logging.LogField("path", candidate),
                            new Nova.Core.Logging.LogField("error", ex.Message),
                        });
                }
            }

            var fallback = FindNewestValidCachedVersion();
            if (string.IsNullOrEmpty(fallback))
            {
                CurrentVersion = "0.0.0";
                return false;
            }

            CurrentVersion = fallback;
            try
            {
                WriteAtomicText(pointer, fallback + "\n");
            }
            catch (Exception ex)
            {
                Nova.Core.Logging.NovaLog.Warn(Nova.Core.Logging.LogChannel.Asset,
                    "asset.active_version.repair_failed",
                    new[] { new Nova.Core.Logging.LogField("version", fallback), new Nova.Core.Logging.LogField("error", ex.Message) });
            }

            return true;
        }

        /// <summary>
        /// Commits a new active version after its bundles and Catalog are complete.
        /// The temporary file is renamed/replaced in the same directory so a crash
        /// cannot expose a partially written pointer.
        /// </summary>
        public static void CommitActiveVersion(string version)
        {
            EnsureInitializedWithoutRestore();
            ValidateVersion(version);

            var cacheRoot = GetCacheRoot(version);
            var catalogPath = Path.Combine(cacheRoot, CatalogFile);
            if (!File.Exists(catalogPath) || !IsValidCachedVersion(version))
                throw new InvalidOperationException(
                    $"Cannot activate AssetBundle version '{version}' because its Catalog or bundle files are incomplete.");

            Directory.CreateDirectory(CacheVersionsRoot);
            WriteAtomicText(ActiveVersionPath, version + "\n");
        }

        /// <summary>
        /// Explicitly switches the active cache to a previously published version.
        /// The target must contain a complete Catalog and every bundle listed by it.
        /// The current version is left untouched when validation or pointer commit
        /// fails, so callers can safely expose this as a rollback operation.
        /// </summary>
        public static void RollbackToVersion(string version)
        {
            EnsureInitializedWithoutRestore();
            var previous = CurrentVersion;
            try
            {
                CommitActiveVersion(version);
                CurrentVersion = version;
            }
            catch
            {
                // CommitActiveVersion is atomic, but keep the in-memory selector
                // unchanged as an additional guard for callers that catch errors.
                CurrentVersion = previous;
                throw;
            }
        }

        /// <summary>
        /// Non-throwing rollback helper for startup/update UI flows.
        /// </summary>
        public static bool TryRollbackToVersion(string version, out string error)
        {
            try
            {
                RollbackToVersion(version);
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>Returns whether a cache directory is complete and safe to activate.</summary>
        public static bool IsCompleteCachedVersion(string version)
        {
            EnsureInitializedWithoutRestore();
            return IsValidCachedVersion(version);
        }

        /// <summary>Writes a text file through a same-directory temporary file.</summary>
        public static void WriteAtomicText(string path, string content)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path is empty", nameof(path));

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var temporary = path + ".tmp";
            var bytes = Encoding.UTF8.GetBytes(content ?? string.Empty);
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }

            try
            {
                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(temporary, path, path + ".bak", true);
                    }
                    catch (Exception ex) when (ex is PlatformNotSupportedException || ex is IOException)
                    {
                        // Some Unity targets do not expose File.Replace. Fall back
                        // to a same-directory delete + rename for those targets.
                        // Preserve the old pointer first so startup recovery can use
                        // the backup if the process dies during the fallback.
                        try { File.Copy(path, path + ".bak", true); } catch { }
                        File.Delete(path);
                        File.Move(temporary, path);
                    }
                }
                else
                {
                    File.Move(temporary, path);
                }
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        private static string FindNewestValidCachedVersion()
        {
            foreach (var directory in GetCachedVersionDirectories())
            {
                var version = Path.GetFileName(directory);
                if (IsValidCachedVersion(version)) return version;
            }

            return string.Empty;
        }

        private static bool IsValidCachedVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return false;

            try
            {
                var catalogPath = GetCachedCatalogPath(version);
                if (!File.Exists(catalogPath)) return false;

                var catalog = AssetBundleCatalog.FromJson(File.ReadAllText(catalogPath));
                if (catalog.bundles == null || catalog.assets == null) return false;
                if (!string.IsNullOrWhiteSpace(catalog.contentVersion) &&
                    !string.Equals(catalog.contentVersion, version, StringComparison.Ordinal))
                    return false;

                foreach (var bundle in catalog.bundles)
                {
                    if (bundle == null || string.IsNullOrWhiteSpace(bundle.name)) return false;
                    var bundlePath = GetCachedBundlePath(bundle.name, version);
                    if (!File.Exists(bundlePath)) return false;

                    // A cache is activatable only when the physical file still
                    // matches every integrity field that was published with it.
                    // Legacy catalogs may omit CRC/SHA-256, so those checks remain
                    // opt-in when the corresponding field is present.
                    if (!AssetBundleIntegrity.IsValidFile(
                            bundlePath,
                            bundle.size,
                            bundle.crc,
                            bundle.sha256,
                            verifyCrc: true,
                            verifySha256: true))
                        return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void EnsureInitializedWithoutRestore()
        {
            if (_initialized) return;
            _streamingAssetsPath = Application.streamingAssetsPath;
            _persistentDataPath = Application.persistentDataPath;
            _initialized = true;
        }

        /// <summary>Resolve the best URL source, preferring the configured CDN root.</summary>
        public static string GetBundleUrl(string bundleName)
            => string.IsNullOrEmpty(RemoteRoot) ? GetBuiltinBundleUrl(bundleName) : GetRemoteBundleUrl(bundleName);

        public static string GetCatalogUrl()
            => string.IsNullOrEmpty(RemoteRoot) ? GetBuiltinCatalogUrl() : GetRemoteCatalogUrl();

        public static string GetManifestUrl()
            => string.IsNullOrEmpty(RemoteRoot) ? GetBuiltinManifestUrl() : GetRemoteManifestUrl();

        public static string GetRemoteBundleUrl(string bundleName)
            => Combine(RequireRemoteRoot(), bundleName);

        public static string GetRemoteCatalogUrl()
            => Combine(RequireRemoteRoot(), CatalogFile);

        public static string GetRemoteManifestUrl()
            => Combine(RequireRemoteRoot(), ManifestFile);

        private static string RequireRemoteRoot()
        {
            if (string.IsNullOrEmpty(RemoteRoot))
                throw new InvalidOperationException("RemoteRoot is not set");
            return RemoteRoot;
        }

        private static string ValidateVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version) || version == "." || version == ".." ||
                version.IndexOf('/') >= 0 || version.IndexOf('\\') >= 0 || Path.IsPathRooted(version))
                throw new ArgumentException("Asset version must be a single non-empty path segment", nameof(version));

            return version;
        }

        private static string CombineUnderRoot(string root, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
                throw new ArgumentException("Bundle name must be a relative path", nameof(relativePath));

            var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);
            foreach (var segment in normalized.Split(Path.DirectorySeparatorChar))
                if (segment == "..")
                    throw new ArgumentException("Bundle name cannot traverse outside its cache directory", nameof(relativePath));

            var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullPath = Path.GetFullPath(Path.Combine(fullRoot, normalized));
            var requiredPrefix = fullRoot + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Bundle name resolves outside its cache directory", nameof(relativePath));

            return fullPath;
        }

        /// <summary>Joins URL or filesystem-style paths using forward slashes.</summary>
        public static string Combine(string root, string child)
        {
            if (string.IsNullOrEmpty(root)) return child ?? string.Empty;
            if (string.IsNullOrEmpty(child)) return root.TrimEnd('/', '\\');
            return root.TrimEnd('/', '\\') + "/" + child.TrimStart('/', '\\');
        }
    }
}
