using System;
using System.Security.Cryptography;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// Resolves a release key ID to public RSA parameters. Implementations may load a
    /// bundled public-key set or delegate to a platform trust store. Return public
    /// parameters only. Private key material is rejected by the verifier.
    /// </summary>
    public interface IReleaseManifestPublicKeyProvider
    {
        bool TryGetPublicKey(string keyId, out RSAParameters publicKey);
    }

    /// <summary>
    /// Performs only the RSA-PSS-SHA256 primitive. The release verifier continues to own
    /// envelope parsing, trusted-key lookup, key-material checks, key-size checks, and policy.
    /// This seam allows runtimes with an unsupported platform RSA provider to supply a
    /// compatible implementation without bypassing those release gates.
    /// </summary>
    public interface IRsaPssSha256SignatureBackend
    {
        bool Verify(RSAParameters publicKey, byte[] signingInput, byte[] signature);
    }

    /// <summary>
    /// Verifies Nova CDN manifest envelope v1 using RSA-PSS with SHA-256. The host must
    /// provide a key resolver and a policy that checks expected platform, app version,
    /// minimum client version, and any rollback rules required by its release channel.
    /// </summary>
    public sealed class RsaPssSha256ReleaseManifestVerifier : IReleaseManifestVerifier
    {
        public const string AlgorithmName = "RSA-PSS-SHA256";
        private const int MinimumKeySizeBits = 2048;

        private readonly IReleaseManifestPublicKeyProvider _keyProvider;
        private readonly Func<RemoteBundleManifest, string> _manifestPolicy;
        private readonly IRsaPssSha256SignatureBackend _signatureBackend;

        public RsaPssSha256ReleaseManifestVerifier(
            IReleaseManifestPublicKeyProvider keyProvider,
            Func<RemoteBundleManifest, string> manifestPolicy)
            : this(keyProvider, manifestPolicy, new SystemRsaPssSha256SignatureBackend())
        {
        }

        public RsaPssSha256ReleaseManifestVerifier(
            IReleaseManifestPublicKeyProvider keyProvider,
            Func<RemoteBundleManifest, string> manifestPolicy,
            IRsaPssSha256SignatureBackend signatureBackend)
        {
            _keyProvider = keyProvider ?? throw new ArgumentNullException(nameof(keyProvider));
            _manifestPolicy = manifestPolicy ?? throw new ArgumentNullException(nameof(manifestPolicy));
            _signatureBackend = signatureBackend ?? throw new ArgumentNullException(nameof(signatureBackend));
        }

        public bool Verify(string manifestJson, RemoteBundleManifest manifest, out string error)
        {
            error = null;
            if (manifest == null)
                return Reject("Parsed remote manifest is missing.", out error);
            if (manifest.schemaVersion != 1)
                return Reject($"Unsupported remote manifest schemaVersion '{manifest.schemaVersion}'.", out error);

            RemoteBundleManifestEnvelope envelope;
            try
            {
                envelope = RemoteBundleManifestEnvelope.FromJson(manifestJson);
            }
            catch (FormatException exception)
            {
                return Reject(exception.Message, out error);
            }

            if (!string.Equals(envelope.algorithm, AlgorithmName, StringComparison.Ordinal))
                return Reject($"Unsupported signature algorithm '{envelope.algorithm}'.", out error);
            if (!_keyProvider.TryGetPublicKey(envelope.keyId, out var publicKey))
                return Reject($"No trusted public key is configured for keyId '{envelope.keyId}'.", out error);
            if (HasPrivateMaterial(publicKey))
                return Reject("The public-key provider returned private RSA key material.", out error);
            if (publicKey.Modulus == null || publicKey.Modulus.Length == 0 ||
                publicKey.Exponent == null || publicKey.Exponent.Length == 0)
                return Reject($"Trusted RSA public key '{envelope.keyId}' is incomplete.", out error);
            if (GetModulusSizeBits(publicKey.Modulus) < MinimumKeySizeBits)
                return Reject($"Trusted RSA public key is smaller than {MinimumKeySizeBits} bits.", out error);

            try
            {
                var valid = _signatureBackend.Verify(publicKey,
                    envelope.GetSignatureInput(), envelope.GetSignatureBytes());
                if (!valid) return Reject("RSA-PSS-SHA256 signature is invalid.", out error);
            }
            catch (CryptographicException exception)
            {
                return Reject($"RSA-PSS-SHA256 verification failed: {exception.Message}", out error);
            }
            catch (ArgumentException exception)
            {
                return Reject($"Trusted RSA public key is invalid: {exception.Message}", out error);
            }
            catch (NotSupportedException exception)
            {
                return Reject($"RSA-PSS-SHA256 is unavailable on this runtime: {exception.Message}", out error);
            }
            catch (Exception exception)
            {
                return Reject($"RSA-PSS-SHA256 verification backend failed: {exception.Message}", out error);
            }

            try
            {
                var policyError = _manifestPolicy(manifest);
                if (!string.IsNullOrWhiteSpace(policyError))
                    return Reject(policyError, out error);
            }
            catch (Exception exception)
            {
                return Reject($"Remote manifest policy failed: {exception.Message}", out error);
            }

            return true;
        }

        private static bool HasPrivateMaterial(RSAParameters parameters)
            => parameters.D != null || parameters.P != null || parameters.Q != null ||
               parameters.DP != null || parameters.DQ != null || parameters.InverseQ != null;

        private static int GetModulusSizeBits(byte[] modulus)
        {
            if (modulus == null) return 0;

            var firstNonZero = 0;
            while (firstNonZero < modulus.Length && modulus[firstNonZero] == 0)
                firstNonZero++;
            if (firstNonZero == modulus.Length) return 0;

            var firstByte = modulus[firstNonZero];
            var leadingByteBits = 0;
            while (firstByte != 0)
            {
                leadingByteBits++;
                firstByte >>= 1;
            }

            return (modulus.Length - firstNonZero - 1) * 8 + leadingByteBits;
        }

        private sealed class SystemRsaPssSha256SignatureBackend : IRsaPssSha256SignatureBackend
        {
            public bool Verify(RSAParameters publicKey, byte[] signingInput, byte[] signature)
            {
                using (var rsa = RSA.Create())
                {
                    rsa.ImportParameters(publicKey);
                    return rsa.VerifyData(signingInput, signature,
                        HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
                }
            }
        }

        private static bool Reject(string message, out string error)
        {
            error = message;
            return false;
        }
    }
}
