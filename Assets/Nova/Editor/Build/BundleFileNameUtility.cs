#if UNITY_EDITOR
using System;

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
    }
}
#endif
