#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;

namespace Nova.Editor.Build
{
    /// <summary>Maps logical AssetBundle names to filesystem-safe bundle filenames.</summary>
    public static class BundleFileNameUtility
    {
        public const string Extension = ".bundle";

        public static string ForAssetBundle(string bundleName)
        {
            if (string.IsNullOrWhiteSpace(bundleName))
                throw new ArgumentException("AssetBundle name cannot be null or whitespace.", nameof(bundleName));

            return bundleName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)
                ? bundleName
                : bundleName + Extension;
        }

        /// <summary>
        /// Resolves a source bundle filename to the exact filename reported by
        /// AssetBundleManifest when AppendHashToAssetBundleName is enabled.
        /// </summary>
        public static string ResolveBuiltFileName(string baseFileName, IEnumerable<string> builtNames)
        {
            var normalizedBase = ForAssetBundle(baseFileName);
            if (builtNames == null) throw new ArgumentNullException(nameof(builtNames));
            foreach (var name in builtNames)
                if (string.Equals(name, normalizedBase, StringComparison.OrdinalIgnoreCase))
                    return name;

            var extension = Path.GetExtension(normalizedBase);
            var stem = normalizedBase.Substring(0, normalizedBase.Length - extension.Length);
            var prefix = stem + "_";
            string match = null;
            foreach (var name in builtNames)
            {
                if (string.IsNullOrEmpty(name) ||
                    !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (match != null)
                    throw new InvalidOperationException($"Multiple built AssetBundles match '{normalizedBase}'.");
                match = name;
            }

            if (match == null)
                throw new InvalidOperationException($"Built AssetBundle '{normalizedBase}' was not found in the manifest.");
            return match;
        }
    }
}
#endif
