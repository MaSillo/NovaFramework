using System;
using System.Collections.Generic;
using System.IO;
using Nova.Framework.Services;

namespace Nova.Editor.Build
{
    /// <summary>Stages the current target's built-in application DLLs under StreamingAssets.</summary>
    public static class NovaApplicationPayloadStager
    {
        public const string StreamingFolder = "NovaApplication";

        public static string Stage(string projectRoot, string hotUpdateDirectory,
            string aotMetadataDirectory, bool includeAotMetadata)
        {
            if (string.IsNullOrWhiteSpace(projectRoot)) throw new ArgumentException(nameof(projectRoot));
            NovaReleaseManifestUtility.ThrowIfMissingAssemblies(
                HotUpdateAssemblyList.HotUpdateAssemblies, hotUpdateDirectory, "NovaStartup hot-update DLL");
            if (includeAotMetadata)
                NovaReleaseManifestUtility.ThrowIfMissingAssemblies(
                    HotUpdateAssemblyList.AotMetaAssemblies, aotMetadataDirectory, "NovaStartup AOT metadata DLL");

            var root = Path.Combine(projectRoot, "Assets", "StreamingAssets", StreamingFolder);
            var dllSource = Path.Combine(root, "hotfix", "dll");
            var aotSource = Path.Combine(root, "hotfix", "aot");
            Directory.CreateDirectory(dllSource);
            Directory.CreateDirectory(aotSource);

            CopyPayload(HotUpdateAssemblyList.HotUpdateAssemblies, hotUpdateDirectory, dllSource);
            if (includeAotMetadata)
                CopyPayload(HotUpdateAssemblyList.AotMetaAssemblies, aotMetadataDirectory, aotSource);
            else
                RemovePayload(HotUpdateAssemblyList.AotMetaAssemblies, aotSource);

            return root;
        }

        public static NovaReleaseArtifact[] Describe(string stagingRoot, string relativeFolder, string[] assemblies)
        {
            var artifacts = new List<NovaReleaseArtifact>();
            foreach (var assembly in assemblies ?? Array.Empty<string>())
            {
                var relativePath = relativeFolder.TrimEnd('/', '\\') + "/" + assembly + ".dll.bytes";
                var fullPath = Path.Combine(stagingRoot,
                    relativeFolder.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar),
                    assembly + ".dll.bytes");
                artifacts.Add(NovaReleaseManifestUtility.DescribeFile(assembly, relativePath, fullPath));
            }
            return artifacts.ToArray();
        }

        private static void CopyPayload(string[] assemblies, string sourceRoot, string destinationRoot)
        {
            foreach (var assembly in assemblies ?? Array.Empty<string>())
            {
                var source = Path.Combine(sourceRoot, assembly + ".dll");
                var destination = Path.Combine(destinationRoot, assembly + ".dll.bytes");
                File.Copy(source, destination, true);
            }
        }

        private static void RemovePayload(string[] assemblies, string destinationRoot)
        {
            foreach (var assembly in assemblies ?? Array.Empty<string>())
            {
                var destination = Path.Combine(destinationRoot, assembly + ".dll.bytes");
                if (File.Exists(destination)) File.Delete(destination);
            }
        }
    }
}
