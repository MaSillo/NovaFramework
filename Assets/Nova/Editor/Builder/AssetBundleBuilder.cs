#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Nova.Framework.Assets;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 自研 AB 构建器。产物落在 StreamingAssets/AB：
    /// - 各 AssetBundle 文件
    /// - AssetBundleCatalog.json（key → bundle → asset，含依赖）
    /// Android 会随 APK 打包进 assets；WebGL/小程序可直接把该目录上传 CDN。
    /// </summary>
    public static class AssetBundleBuilder
    {
        public const string OutputFolder = "Assets/StreamingAssets/AB";
        public const string CatalogFile = "AssetBundleCatalog.json";

        private static readonly HashSet<string> UnsupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".js", ".jslib", ".asmdef", ".asmref", ".dot", ".md", ".unity", ".meta",
        };

        [MenuItem("Nova/AssetBundle/Build (Current Platform)")]
        public static void BuildCurrent() => Build(EditorUserBuildSettings.activeBuildTarget);

        [MenuItem("Nova/AssetBundle/Build (Android)")]
        public static void BuildAndroid() => Build(BuildTarget.Android);

        [MenuItem("Nova/AssetBundle/Build (WebGL)")]
        public static void BuildWebGL() => Build(BuildTarget.WebGL);

        /// <summary>
        /// 构建当前资源管线所需的 AssetBundle 与 Catalog。
        /// 返回值供组合 Player 构建入口和 CI 判断资源阶段是否成功。
        /// </summary>
        public static bool Build(BuildTarget target) => Build(target, PlayerSettings.bundleVersion);

        public static bool Build(BuildTarget target, string contentVersion)
        {
            var effectiveContentVersion = string.IsNullOrWhiteSpace(contentVersion)
                ? PlayerSettings.bundleVersion
                : contentVersion.Trim();
            var projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
            if (string.IsNullOrEmpty(projectRoot))
            {
                Debug.LogError("[Nova] Could not resolve Unity project root.");
                return false;
            }

            // Build outside Assets. Writing AssetBundles into StreamingAssets while Unity's
            // AssetDatabase is active can cause reimport races and unstable native build failures.
            var stagingFolder = Path.Combine(projectRoot, "Library", "NovaBuild", "AssetBundles", target.ToString());
            if (Directory.Exists(stagingFolder)) Directory.Delete(stagingFolder, true);
            Directory.CreateDirectory(stagingFolder);

            var buildEntries = new List<AssetBundleBuild>();
            var assetList = new List<AssetBundleCatalog.AssetDesc>();

            foreach (var bundleName in AssetDatabase.GetAllAssetBundleNames())
            {
                var paths = AssetDatabase.GetAssetPathsFromAssetBundle(bundleName) ?? Array.Empty<string>();
                var validPaths = paths
                    .Select(path => path.Replace('\\', '/'))
                    .Where(IsBundleableAsset)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .ToArray();

                if (validPaths.Length == 0) continue;

                buildEntries.Add(new AssetBundleBuild
                {
                    assetBundleName = BundleFileNameUtility.ForAssetBundle(bundleName),
                    assetNames = validPaths,
                });

                foreach (var path in validPaths)
                {
                    assetList.Add(new AssetBundleCatalog.AssetDesc
                    {
                        key = path,
                        bundle = BundleFileNameUtility.ForAssetBundle(bundleName),
                        asset = path,
                    });
                }
            }

            if (buildEntries.Count == 0)
            {
                Debug.LogError("[Nova] No supported AssetBundle assets were assigned.");
                return false;
            }

            var manifest = BuildPipeline.BuildAssetBundles(
                stagingFolder,
                buildEntries.ToArray(),
                BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.AppendHashToAssetBundleName,
                target);

            if (manifest == null)
            {
                Debug.LogError("[Nova] AssetBundle build failed.");
                return false;
            }

            var manifestNames = manifest.GetAllAssetBundles();
            var builtNameByBase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var logicalNameByBuiltName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var buildEntry in buildEntries)
            {
                var builtName = BundleFileNameUtility.ResolveBuiltFileName(buildEntry.assetBundleName, manifestNames);
                builtNameByBase[buildEntry.assetBundleName] = builtName;
                logicalNameByBuiltName[builtName] = buildEntry.assetBundleName;
            }
            foreach (var asset in assetList)
                asset.bundle = builtNameByBase[asset.bundle];

            var catalog = new AssetBundleCatalog
            {
                contentVersion = effectiveContentVersion,
                platform = target.ToString(),
            };

            var bundleList = new List<AssetBundleCatalog.BundleDesc>();
            foreach (var name in manifest.GetAllAssetBundles())
            {
                var deps = manifest.GetAllDependencies(name) ?? Array.Empty<string>();
                var hash = manifest.GetAssetBundleHash(name).ToString();
                var file = new FileInfo(Path.Combine(stagingFolder, name));

                bundleList.Add(new AssetBundleCatalog.BundleDesc
                {
                    name = name,
                    logicalName = logicalNameByBuiltName.TryGetValue(name, out var logicalName) ? logicalName : name,
                    deps = deps,
                    hash = hash,
                    size = file.Exists ? file.Length : 0,
                    crc = file.Exists ? Nova.Framework.Assets.AssetBundleIntegrity.Crc32File(file.FullName) : 0,
                    sha256 = file.Exists ? Nova.Framework.Assets.AssetBundleIntegrity.Sha256File(file.FullName) : string.Empty,
                });
            }

            catalog.bundles = bundleList.ToArray();
            catalog.assets = assetList.ToArray();

            var jsonPath = Path.Combine(stagingFolder, CatalogFile);
            File.WriteAllText(jsonPath, catalog.ToJson(true));

            // Replace the generated output only after the staged build and catalog are complete.
            var outputFolder = Path.Combine(projectRoot, OutputFolder.Replace('/', Path.DirectorySeparatorChar));
            ClearGeneratedOutput(outputFolder);
            CopyDirectoryFiles(stagingFolder, outputFolder);
            AssetDatabase.Refresh();

            Debug.Log($"[Nova] AB built → {OutputFolder} | bundles={catalog.bundles.Length} assets={catalog.assets.Length} target={target}");
            return true;
        }

        private static bool IsBundleableAsset(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                return false;

            var normalized = "/" + path.TrimStart('/');
            var isGeneratedRuntimeAtlas =
                Path.GetExtension(path).Equals(".spriteatlas", StringComparison.OrdinalIgnoreCase) &&
                normalized.IndexOf("/Nova/Generated/Atlases/", StringComparison.OrdinalIgnoreCase) >= 0;

            if (normalized.IndexOf("/Editor/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (!isGeneratedRuntimeAtlas && normalized.IndexOf("/Generated/", StringComparison.OrdinalIgnoreCase) >= 0) ||
                normalized.IndexOf("/Nova/Docs/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf("/Nova/Knowledge/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf("/Nova/Specs/", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;

            if (UnsupportedExtensions.Contains(Path.GetExtension(path))) return false;

            var mainType = AssetDatabase.GetMainAssetTypeAtPath(path);
            return mainType != null && mainType != typeof(MonoScript);
        }

        private static void ClearGeneratedOutput(string outputFolder)
        {
            if (!Directory.Exists(outputFolder))
            {
                Directory.CreateDirectory(outputFolder);
                return;
            }

            foreach (var file in Directory.GetFiles(outputFolder, "*", SearchOption.AllDirectories))
                File.Delete(file);

            foreach (var directory in Directory.GetDirectories(outputFolder, "*", SearchOption.AllDirectories)
                         .OrderByDescending(path => path.Length))
                Directory.Delete(directory, false);
        }

        private static void CopyDirectoryFiles(string sourceFolder, string destinationFolder)
        {
            Directory.CreateDirectory(destinationFolder);

            foreach (var sourceFile in Directory.GetFiles(sourceFolder, "*", SearchOption.AllDirectories))
            {
                var relativePath = sourceFile.Substring(sourceFolder.Length)
                    .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var destinationFile = Path.Combine(destinationFolder, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destinationFile) ?? destinationFolder);
                File.Copy(sourceFile, destinationFile, true);
            }
        }
    }
}
#endif
