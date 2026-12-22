#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Nova.Framework.Assets;
using Nova.Framework.Services;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>Machine-readable inventory for a single Nova content and Player release.</summary>
    [Serializable]
    public sealed class NovaReleaseManifest
    {
        public int schemaVersion = 1;
        public string releaseId;
        public string appVersion;
        public string contentVersion;
        public string platform;
        public string buildTarget;
        public bool developmentBuild;
        public string generatedAtUtc;
        public bool assetBundlesIncluded;
        public bool hotUpdateFilesIncluded;
        public bool aotMetadataFilesIncluded;
        public bool applicationPayloadIncluded;
        public string catalogPath;
        public long catalogSize;
        public string catalogSha256;
        public NovaReleaseArtifact[] bundles = Array.Empty<NovaReleaseArtifact>();
        public NovaReleaseArtifact[] hotUpdateAssemblies = Array.Empty<NovaReleaseArtifact>();
        public NovaReleaseArtifact[] aotMetadataAssemblies = Array.Empty<NovaReleaseArtifact>();
        public NovaReleaseArtifact[] applicationAssemblies = Array.Empty<NovaReleaseArtifact>();
        public NovaReleaseArtifact[] applicationAotMetadataAssemblies = Array.Empty<NovaReleaseArtifact>();
        public string hybridClrPrebuildStatus;
        public string hotUpdateCompileStatus;
        public NovaReleaseArtifact[] playerFiles = Array.Empty<NovaReleaseArtifact>();

        public string ToJson(bool pretty) => JsonUtility.ToJson(this, pretty);
    }

    [Serializable]
    public sealed class NovaReleaseArtifact
    {
        public string name;
        public string path;
        public long size;
        public string sha256;
        public uint crc;
    }

    /// <summary>File inventory and strict-gate helpers kept independent of BuildPipeline.</summary>
    public static class NovaReleaseManifestUtility
    {
        public const string ContentManifestFile = "NovaContentManifest.json";
        public const string ReleaseManifestFile = "NovaReleaseManifest.json";

        public static NovaReleaseArtifact DescribeFile(string name, string relativePath, string fullPath)
        {
            if (!File.Exists(fullPath)) throw new FileNotFoundException("Release artifact is missing.", fullPath);
            var info = new FileInfo(fullPath);
            if (info.Length <= 0) throw new InvalidDataException($"Release artifact is empty: {relativePath}");

            return new NovaReleaseArtifact
            {
                name = name,
                path = relativePath.Replace('\\', '/'),
                size = info.Length,
                sha256 = AssetBundleIntegrity.Sha256File(fullPath),
                crc = AssetBundleIntegrity.Crc32File(fullPath),
            };
        }

        public static NovaReleaseManifest Create(string contentVersion, BuildTarget target, bool development,
            bool bundlesIncluded, string catalogRoot, bool hotUpdateCompileSucceeded, string prebuildStatus)
        {
            var manifest = new NovaReleaseManifest
            {
                releaseId = contentVersion,
                appVersion = PlayerSettings.bundleVersion,
                contentVersion = contentVersion,
                platform = target.ToString(),
                buildTarget = target.ToString(),
                developmentBuild = development,
                generatedAtUtc = DateTime.UtcNow.ToString("o"),
                assetBundlesIncluded = bundlesIncluded,
                hybridClrPrebuildStatus = prebuildStatus,
                hotUpdateCompileStatus = hotUpdateCompileSucceeded ? "succeeded" : "unavailable",
            };

            if (bundlesIncluded)
            {
                var catalogFile = Path.Combine(catalogRoot, AssetBundleBuilder.CatalogFile);
                var catalog = AssetBundleCatalog.FromJson(File.ReadAllText(catalogFile));
                if (!string.Equals(catalog.contentVersion, contentVersion, StringComparison.Ordinal))
                    throw new InvalidDataException(
                        $"Catalog contentVersion '{catalog.contentVersion}' does not match release '{contentVersion}'.");
                if (!string.Equals(catalog.platform, target.ToString(), StringComparison.Ordinal))
                    throw new InvalidDataException(
                        $"Catalog platform '{catalog.platform}' does not match target '{target}'.");

                manifest.catalogPath = AssetBundleBuilder.CatalogFile;
                var catalogArtifact = DescribeFile(AssetBundleBuilder.CatalogFile,
                    AssetBundleBuilder.CatalogFile, catalogFile);
                manifest.catalogSize = catalogArtifact.size;
                manifest.catalogSha256 = catalogArtifact.sha256;

                var bundleArtifacts = new List<NovaReleaseArtifact>();
                foreach (var bundle in catalog.bundles ?? Array.Empty<AssetBundleCatalog.BundleDesc>())
                {
                    if (bundle == null || string.IsNullOrWhiteSpace(bundle.name))
                        throw new InvalidDataException("Catalog contains a bundle with no name.");
                    var path = Path.Combine(catalogRoot, bundle.name.Replace('/', Path.DirectorySeparatorChar));
                    if (!AssetBundleIntegrity.IsValidFile(path, bundle.size, bundle.crc, bundle.sha256))
                        throw new InvalidDataException($"Catalog bundle failed integrity validation: {bundle.name}");
                    bundleArtifacts.Add(DescribeFile(bundle.name, bundle.name, path));
                }
                manifest.bundles = bundleArtifacts.ToArray();
            }

            if (bundlesIncluded)
            {
                manifest.hotUpdateAssemblies = DescribeAssemblies(
                    HotUpdateAssemblyList.HotUpdateAssemblies,
                    Path.Combine(catalogRoot, "hotfix", "dll"), "hotfix/dll");
                manifest.aotMetadataAssemblies = DescribeAssemblies(
                    HotUpdateAssemblyList.AotMetaAssemblies,
                    Path.Combine(catalogRoot, "hotfix", "aot"), "hotfix/aot");
                manifest.hotUpdateFilesIncluded = manifest.hotUpdateAssemblies.Length > 0;
                manifest.aotMetadataFilesIncluded = manifest.aotMetadataAssemblies.Length > 0;
            }
            return manifest;
        }

        public static string[] MissingAssemblies(string[] assemblyNames, string directory)
        {
            if (assemblyNames == null || assemblyNames.Length == 0) return Array.Empty<string>();
            if (string.IsNullOrWhiteSpace(directory)) return assemblyNames.Select(name => name + ".dll").ToArray();
            return assemblyNames.Where(name =>
            {
                var path = Path.Combine(directory, name + ".dll");
                return !File.Exists(path) || new FileInfo(path).Length == 0;
            }).Select(name => name + ".dll").ToArray();
        }

        public static void ThrowIfMissingAssemblies(string[] assemblyNames, string directory, string label)
        {
            var missing = MissingAssemblies(assemblyNames, directory);
            if (missing.Length > 0)
                throw new FileNotFoundException(
                    $"Required {label} artifacts are missing or empty in '{directory}': {string.Join(", ", missing)}");
        }

        public static void CopyAssemblies(string[] assemblyNames, string sourceDirectory,
            string destinationRoot, string relativeDirectory)
        {
            if (string.IsNullOrWhiteSpace(sourceDirectory)) return;
            foreach (var name in assemblyNames ?? Array.Empty<string>())
            {
                var source = Path.Combine(sourceDirectory, name + ".dll");
                if (!File.Exists(source) || new FileInfo(source).Length == 0) continue;
                var destinationDirectory = Path.Combine(destinationRoot,
                    relativeDirectory.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(destinationDirectory);
                File.Copy(source, Path.Combine(destinationDirectory, name + ".dll"), true);
            }
        }

        public static void ClearHotUpdateStaging(string bundleRoot)
        {
            var hotfixRoot = Path.Combine(bundleRoot, "hotfix");
            if (Directory.Exists(hotfixRoot)) Directory.Delete(hotfixRoot, true);
        }

        public static void WriteContentManifest(NovaReleaseManifest manifest, string bundleRoot)
        {
            if (!manifest.assetBundlesIncluded) return;
            File.WriteAllText(Path.Combine(bundleRoot, ContentManifestFile), manifest.ToJson(true));
        }

        public static NovaReleaseArtifact[] DescribePlayerOutput(string output)
        {
            if (File.Exists(output))
                return new[] { DescribeFile(Path.GetFileName(output), Path.GetFileName(output), output) };
            if (!Directory.Exists(output)) return Array.Empty<NovaReleaseArtifact>();

            return Directory.GetFiles(output, "*", SearchOption.AllDirectories)
                .Where(path => !Path.GetFileName(path).Equals(ReleaseManifestFile, StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(path => DescribeFile(Path.GetFileName(path),
                    path.Substring(output.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length)
                        .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), path))
                .ToArray();
        }

        private static NovaReleaseArtifact[] DescribeAssemblies(string[] names, string sourceRoot, string relativeRoot)
        {
            if (names == null || string.IsNullOrWhiteSpace(sourceRoot)) return Array.Empty<NovaReleaseArtifact>();
            var result = new List<NovaReleaseArtifact>();
            foreach (var name in names)
            {
                var file = name + ".dll";
                var fullPath = Path.Combine(sourceRoot, file);
                if (!File.Exists(fullPath) || new FileInfo(fullPath).Length == 0) continue;
                result.Add(DescribeFile(file, relativeRoot + "/" + file, fullPath));
            }
            return result.ToArray();
        }
    }
}
#endif
