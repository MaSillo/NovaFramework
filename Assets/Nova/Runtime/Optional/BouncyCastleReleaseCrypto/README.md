# Optional Bouncy Castle release-signature backend

This optional assembly provides an RSA-PSS-SHA256 verification backend for hosts where
the platform `RSA` provider does not support PSS. Add a reference to
`Nova.ReleaseCrypto.BouncyCastle` in the host assembly and construct the normal Nova
verifier with `BouncyCastleRsaPssSha256SignatureBackend`:

```csharp
var verifier = new RsaPssSha256ReleaseManifestVerifier(
    publicKeyProvider,
    manifestPolicy,
    new BouncyCastleRsaPssSha256SignatureBackend());
```

The backend implements only the signature primitive. `RsaPssSha256ReleaseManifestVerifier`
continues to validate the signed envelope, trusted key ID, public-only key material,
minimum RSA modulus size, signature algorithm, and the application manifest policy.

The adapter is configured with SHA-256 for both the message and MGF1 digests, a 32-byte
salt, and the standard PSS trailer. The project carries BouncyCastle.Cryptography 2.7.0's
`netstandard2.0` assembly under `Assets/Nova/Plugins/BouncyCastle.Cryptography/`.
The upstream license is kept beside the binary in `LICENSE.md`. The DLL SHA-256 is
`d61c1f2ba929a230a58e101ccd850e21f2675fa6b9814ec279633e8a089c3495`.

The assembly is not auto-referenced by Nova. A host opts in by referencing it. Package
framework compatibility does not certify Android IL2CPP or WebGL support. Keep a fixed
known-answer test in each target Player and inspect final stripping/build output before
shipping the adapter on a platform.
