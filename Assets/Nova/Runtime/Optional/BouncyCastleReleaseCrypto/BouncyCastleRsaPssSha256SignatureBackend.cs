using System;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Nova.Framework.Assets;

namespace Nova.ReleaseCrypto.BouncyCastle
{
    /// <summary>
    /// Optional managed RSA-PSS-SHA256 backend for Unity runtimes whose platform RSA
    /// provider does not implement PSS. The Nova verifier still owns all release policy.
    /// </summary>
    public sealed class BouncyCastleRsaPssSha256SignatureBackend : IRsaPssSha256SignatureBackend
    {
        private const int SaltLengthBytes = 32;

        public bool Verify(RSAParameters publicKey, byte[] signingInput, byte[] signature)
        {
            if (publicKey.Modulus == null || publicKey.Modulus.Length == 0)
                throw new ArgumentException("RSA public-key modulus is missing.", nameof(publicKey));
            if (publicKey.Exponent == null || publicKey.Exponent.Length == 0)
                throw new ArgumentException("RSA public-key exponent is missing.", nameof(publicKey));
            if (signingInput == null) throw new ArgumentNullException(nameof(signingInput));
            if (signature == null) throw new ArgumentNullException(nameof(signature));

            var key = new RsaKeyParameters(
                false,
                new BigInteger(1, publicKey.Modulus),
                new BigInteger(1, publicKey.Exponent));
            var signer = new PssSigner(
                new RsaEngine(),
                new Sha256Digest(),
                new Sha256Digest(),
                SaltLengthBytes,
                PssSigner.TrailerImplicit);

            signer.Init(false, key);
            signer.BlockUpdate(signingInput, 0, signingInput.Length);
            return signer.VerifySignature(signature);
        }
    }
}
