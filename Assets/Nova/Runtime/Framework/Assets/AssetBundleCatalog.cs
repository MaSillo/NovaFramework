using System;
using UnityEngine;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// AB 资源目录。构建期由 <c>AssetBundleBuilder</c> 生成，
    /// 运行期供 <see cref="AssetBundleProvider"/> 解析 key → bundle → asset。
    /// 依赖关系在构建期算好写进目录，运行期不再依赖 AssetBundleManifest。
    /// </summary>
    [Serializable]
    public sealed class AssetBundleCatalog
    {
        public int version = 1;
        /// <summary>Content release shared by this catalog, its bundles and hot-update files.</summary>
        public string contentVersion;
        /// <summary>Unity build target used to produce this catalog.</summary>
        public string platform;
        public BundleDesc[] bundles = Array.Empty<BundleDesc>();
        public AssetDesc[] assets = Array.Empty<AssetDesc>();

        [Serializable]
        public sealed class BundleDesc
        {
            /// <summary>Physical output filename used for cache/CDN lookup. Hashes may be appended.</summary>
            public string name;
            /// <summary>Unity's logical/internal bundle name before any output-file hash is appended.</summary>
            public string logicalName;
            public string[] deps = Array.Empty<string>();
            public string hash;
            public long size;

            /// <summary>Optional CRC32 of the physical bundle file.</summary>
            public uint crc;

            /// <summary>Optional SHA-256 of the physical bundle file, lowercase hex.</summary>
            public string sha256;

            /// <summary>
            /// Unity internal bundle name. Older catalogs omit logicalName, in which case their
            /// physical name remains the compatibility fallback.
            /// </summary>
            public string LogicalName => string.IsNullOrWhiteSpace(logicalName) ? name : logicalName;
        }

        [Serializable]
        public sealed class AssetDesc
        {
            /// <summary>业务 key，形如 ui/common/icon 或 UI/Common/Icon.png。</summary>
            public string key;

            /// <summary>所属 AB 名。</summary>
            public string bundle;

            /// <summary>AB 内资源路径。</summary>
            public string asset;
        }

        public static AssetBundleCatalog FromJson(string json)
        {
            if (string.IsNullOrEmpty(json)) throw new ArgumentException("catalog json is empty", nameof(json));
            var catalog = JsonUtility.FromJson<AssetBundleCatalog>(json);
            if (catalog == null) throw new FormatException("catalog json is invalid");
            return catalog;
        }

        public string ToJson(bool pretty) => JsonUtility.ToJson(this, pretty);
    }
}

