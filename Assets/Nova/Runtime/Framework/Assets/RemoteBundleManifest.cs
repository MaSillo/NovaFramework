using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// Verifies the publisher signature for a remote bundle manifest.
    /// Implementations belong to the host application or secure platform layer.
    /// Private keys and trust roots must never be stored in the Unity project or
    /// shipped as ordinary client assets. For the Nova signed envelope, verify
    /// <see cref="RemoteBundleManifestEnvelope.GetSignatureInput"/> against its
    /// decoded signature bytes and validate the signing key for the current app.
    /// </summary>
    public interface IReleaseManifestVerifier
    {
        bool Verify(string manifestJson, RemoteBundleManifest manifest, out string error);
    }

    /// <summary>
    /// Signed transport envelope for a remote Bundle manifest. The envelope keeps the exact
    /// UTF-8 payload bytes that were signed so JSON parsing or formatting cannot change the
    /// signature input.
    /// </summary>
    [Serializable]
    public sealed class RemoteBundleManifestEnvelope
    {
        public const int CurrentVersion = 1;
        public const string SignatureDomain = "NOVA-BUNDLE-MANIFEST\0v1\0";

        public int envelopeVersion;
        public string keyId;
        public string algorithm;
        public string payloadBase64;
        public string signatureBase64;

        public byte[] GetPayloadBytes()
        {
            ValidateFields();
            return DecodeCanonicalBase64(payloadBase64, nameof(payloadBase64));
        }

        public byte[] GetSignatureBytes()
        {
            ValidateFields();
            return DecodeCanonicalBase64(signatureBase64, nameof(signatureBase64));
        }

        /// <summary>
        /// Returns the bytes that a publisher signs. Signatures cover the domain, algorithm,
        /// key ID, and original payload bytes in that order.
        /// </summary>
        public byte[] GetSignatureInput()
        {
            var payload = GetPayloadBytes();
            var header = Encoding.UTF8.GetBytes(SignatureDomain + algorithm + "\0" + keyId + "\0");
            var input = new byte[header.Length + payload.Length];
            Buffer.BlockCopy(header, 0, input, 0, header.Length);
            Buffer.BlockCopy(payload, 0, input, header.Length, payload.Length);
            return input;
        }

        internal static bool TryParse(string json, out RemoteBundleManifestEnvelope envelope)
        {
            envelope = null;
            if (string.IsNullOrWhiteSpace(json)) return false;

            var parsed = JsonUtility.FromJson<RemoteBundleManifestEnvelope>(json);
            if (parsed == null) return false;

            var isEnvelope = parsed.envelopeVersion != 0 ||
                             !string.IsNullOrEmpty(parsed.payloadBase64) ||
                             !string.IsNullOrEmpty(parsed.signatureBase64) ||
                             !string.IsNullOrEmpty(parsed.keyId) ||
                             !string.IsNullOrEmpty(parsed.algorithm);
            if (!isEnvelope) return false;

            parsed.ValidateFields();
            envelope = parsed;
            return true;
        }

        public static RemoteBundleManifestEnvelope FromJson(string json)
        {
            if (!TryParse(json, out var envelope))
                throw new FormatException("JSON does not contain a signed remote manifest envelope.");
            return envelope;
        }

        private void ValidateFields()
        {
            if (envelopeVersion != CurrentVersion)
                throw new FormatException($"Unsupported signed manifest envelope version '{envelopeVersion}'.");
            if (string.IsNullOrWhiteSpace(keyId))
                throw new FormatException("Signed manifest envelope keyId is empty.");
            if (string.IsNullOrWhiteSpace(algorithm))
                throw new FormatException("Signed manifest envelope algorithm is empty.");
            if (string.IsNullOrEmpty(payloadBase64))
                throw new FormatException("Signed manifest envelope payload is empty.");
            if (string.IsNullOrEmpty(signatureBase64))
                throw new FormatException("Signed manifest envelope signature is empty.");

            // Decode both fields here so malformed or non-canonical Base64 is rejected
            // before a host-provided verifier is called.
            DecodeCanonicalBase64(payloadBase64, nameof(payloadBase64));
            DecodeCanonicalBase64(signatureBase64, nameof(signatureBase64));
        }

        private static byte[] DecodeCanonicalBase64(string value, string fieldName)
        {
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(value);
            }
            catch (FormatException exception)
            {
                throw new FormatException($"Signed manifest envelope {fieldName} is invalid Base64.", exception);
            }

            if (!string.Equals(Convert.ToBase64String(bytes), value, StringComparison.Ordinal))
                throw new FormatException($"Signed manifest envelope {fieldName} is not canonical Base64.");
            return bytes;
        }
    }

    /// <summary>远端包清单（与构建期 bundle-manifest.json 对应）。</summary>
    [Serializable]
    public sealed class RemoteBundleManifest
    {
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        public int schemaVersion = 1;
        public string version;
        public string platform;
        public string generatedAt;
        public string minClientVersion;
        public RemoteBundleEntry[] bundles = Array.Empty<RemoteBundleEntry>();

        public static RemoteBundleManifest FromJson(string json)
            => FromJson(json, out _);

        public static RemoteBundleManifest FromJson(string json, out RemoteBundleManifestEnvelope envelope)
        {
            if (string.IsNullOrEmpty(json)) throw new FormatException("remote manifest is empty");

            string payloadJson;
            if (RemoteBundleManifestEnvelope.TryParse(json, out envelope))
            {
                try
                {
                    payloadJson = StrictUtf8.GetString(envelope.GetPayloadBytes());
                }
                catch (DecoderFallbackException exception)
                {
                    throw new FormatException("Signed remote manifest payload is not valid UTF-8.", exception);
                }
            }
            else
                payloadJson = json;

            var manifest = JsonUtility.FromJson<RemoteBundleManifest>(payloadJson);
            if (manifest == null || manifest.bundles == null)
                throw new FormatException("remote manifest is invalid");
            // Older bundle-manifest.json files predate schemaVersion and deserialize as 0.
            // Treat them as schema 1 while newly generated files write the field explicitly.
            if (manifest.schemaVersion == 0) manifest.schemaVersion = 1;
            return manifest;
        }
    }

    [Serializable]
    public sealed class RemoteBundleEntry
    {
        /// <summary>Physical output filename used for cache/CDN lookup.</summary>
        public string name;
        /// <summary>Optional Unity internal bundle name before an output-file hash is appended.</summary>
        public string logicalName;
        public string hash;
        public long size;
        public uint crc;
        public string sha256;
        public string[] deps = Array.Empty<string>();
        public string[] assets = Array.Empty<string>();
        public bool inFirstBundle;
    }

    /// <summary>下载计划：本地缺什么、差什么，一次算清。</summary>
    public sealed class BundleUpdatePlan
    {
        public string LocalVersion = "0.0.0";
        public string RemoteVersion = "0.0.0";
        public string[] ToDownload = Array.Empty<string>();
        public string[] ToKeep = Array.Empty<string>();
        public string[] Removed = Array.Empty<string>();
        public long DownloadBytes;
        public readonly List<BundleCacheReuse> ReuseFromCache = new List<BundleCacheReuse>();

        public bool IsUpToDate => ToDownload.Length == 0 && ReuseFromCache.Count == 0;
    }

    /// <summary>A cached bundle file that can be promoted into the target version directory.</summary>
    public sealed class BundleCacheReuse
    {
        public string BundleName;
        public string SourcePath;
    }

    /// <summary>A local catalog and the source that owns its bundle files.</summary>
    public sealed class LocalBundleCatalog
    {
        public string Version;
        public bool IsBuiltin;
        public AssetBundleCatalog Catalog;

        public LocalBundleCatalog(string version, AssetBundleCatalog catalog, bool isBuiltin = false)
        {
            Version = version;
            Catalog = catalog;
            IsBuiltin = isBuiltin;
        }
    }
}


