---
name: nova-release-publishing
description: 区分 Player、内置资源和 CDN 清单，接入外部签名、验签与发布归档。
---

# Nova release publishing

Use this skill for Nova Player releases, CDN AssetBundle manifests, signature verification, CI signing contracts, or release artifact archives. Read [the release manifest contract](../../Docs/22_发布清单签名与归档契约.md) before changing wire formats or security boundaries.

## Keep manifest formats distinct

- `bundle-manifest.json` describes CDN bundles consumed by `RemoteBundleManifest` and `BundleUpdater`.
- `NovaContentManifest.json` inventories content embedded in the Player's StreamingAssets.
- `NovaReleaseManifest.json` or `<player-file>.release.json` inventories the final Player build.
- CRC and SHA-256 detect file changes. Publisher identity comes from verifying a signature against a trusted public key.

## Update or publish

1. Inspect `NovaReleaseManifest`, `RemoteBundleManifest`, `AssetBundleSplitter`, `PlayerBuilder`, and the current build profile. Confirm target platform, release ID, content version, and whether the build embeds AssetBundles.
2. Preserve the manifest's original signed payload bytes. For envelope v1, use `RsaPssSha256ReleaseManifestVerifier` with an `IReleaseManifestPublicKeyProvider` and a host policy callback for platform, app version, minimum client version, and rollback rules. The verifier rejects private RSA parameters and unknown key IDs and applies the same checks when an alternate signature backend is injected. The default Unity 2022.3 Windows Editor Mono RSA provider does not support PSS. Nova ships an optional `Nova.ReleaseCrypto.BouncyCastle` adapter for BouncyCastle.Cryptography 2.7.0. Explicitly reference that assembly from the host assembly to use it:

   ```csharp
   var verifier = new RsaPssSha256ReleaseManifestVerifier(
       publicKeyProvider,
       manifestPolicy,
       new BouncyCastleRsaPssSha256SignatureBackend());
   ```

   Verify the chosen backend in each target Player before shipping.
3. When `RequireManifestVerification` is enabled, provide `IReleaseManifestVerifier`. Nova rejects a missing verifier and unsigned bare JSON. A fake verifier or placeholder test signature does not establish production security.
4. Keep private signing keys and credentials in CI Secret, KMS, or HSM services outside the Unity project. Do not put private keys in StreamingAssets, AssetBundles, hot-update DLLs, or build logs.
5. Check the generated Player inventory and CDN bundle files, then run the relevant Editor self-test and EditMode tests. A passed Editor known-answer test does not validate a target Player. Run a fixed known-answer signature test on every shipping runtime, or supply a host `IReleaseManifestVerifier` backed by a maintained crypto provider that supports that target.
6. Archive the exact Player, content output, manifests, signatures, symbols, build metadata, and test logs under an immutable release ID. Promote the same archived files between environments.

## Player detached signature and archive helper

The external helper is `Tools/NovaRelease/release-publish.mjs`. It uses only Node.js built-in modules. It prepares bytes for an external signer, wraps the returned binary signature, verifies the detached signature with an externally maintained public-key map, validates the manifest inventory, and creates a release archive only when the destination does not already exist.

Use an existing WebGL build, CI temporary directory, trusted public-key map, archive root, signing key identifier and actual log path in these examples. Omit --content-root for builds without embedded AssetBundles.

1. After `PlayerBuilder` writes the final Player manifest, prepare the exact signing input.

   ```powershell
   node Tools/NovaRelease/release-publish.mjs prepare-signature `
     --manifest Builds/WebGL/NovaReleaseManifest.json `
     --key-id release-key-id `
     --output $env:RUNNER_TEMP/nova-player-manifest.signing-input
   ```

2. Send those bytes to an approved CI signer, KMS, or HSM. Use RSA-PSS with SHA-256 and a 32-byte salt. The signer returns raw signature bytes. Keep private keys and signer credentials outside the Unity workspace.
3. Wrap the raw signature in the detached sidecar.

   ```powershell
   node Tools/NovaRelease/release-publish.mjs write-envelope `
     --manifest Builds/WebGL/NovaReleaseManifest.json `
     --key-id release-key-id `
     --raw-signature $env:RUNNER_TEMP/nova-player-manifest.sig `
     --output Builds/WebGL/NovaReleaseManifest.json.sig.json
   ```

4. Provide a CI-controlled `trusted-keys.json` with schema version 1 and a key ID to public PEM path mapping. The private key must not appear in that file.
5. Verify and archive the release. For an AssetBundle release, pass the exact build content root through `--content-root`.

   ```powershell
   node Tools/NovaRelease/release-publish.mjs verify-archive `
     --manifest Builds/WebGL/NovaReleaseManifest.json `
     --signature Builds/WebGL/NovaReleaseManifest.json.sig.json `
     --trusted-keys $env:NOVA_TRUSTED_KEYS `
     --player-root Builds/WebGL `
     --content-root Assets/StreamingAssets/AB `
     --archive-root $env:NOVA_ARCHIVE_ROOT `
     --include Builds/WebGL.log
   ```

For a single-file Player, set `--player-root` to the Player file itself. The archive layout is `releaseId/buildTarget/contentVersion`. The helper rejects unsafe inventory paths, invalid hashes or sizes, an untrusted key ID, invalid RSA-PSS, changed manifest bytes, and an existing archive path. `archive-record.json` inventories the copied files. Filesystem create-only checks do not provide WORM guarantees. Production storage still needs retention or write-protection controls.

Run the helper tests with `node --test Tools/NovaRelease/release-publish.test.mjs`. The Node helper verifies build-side detached signatures. It does not prove that the Unity runtime can verify RSA-PSS on Android IL2CPP, WebGL, or Windows Editor.

## Current implementation boundary

Run `plan-rollout` against the two verified archives as described in the [release contract](../../Docs/22_发布清单签名与归档契约.md). Keep the same candidate and previous paths when generating a 0 percent rollback. Treat the output as a local review plan. Record the unsigned plan, signed archive verification and actual traffic change separately.

For Android run the [isolated Player check](../../Docs/31_Android资源更新验收.md) on a new working copy. Verify the HTTP 206 offsets, rejected signature, corrupt payload, missing Bundle, unchanged V2 hashes and offline restart. Keep test identities separate from the release signer.

Nova parses version-1 CDN signed envelopes and provides a fail-closed RSA-PSS-SHA256 verifier with an optional Bouncy Castle 2.7.0 signature backend. The host application supplies the runtime public-key provider, release policy, trust-root rotation process, and CI signing credentials. The external helper prepares Player-manifest signing input, wraps an external signature, verifies it against a trusted public-key map, validates Player and optional content inventories, and creates a create-only archive. It does not call a KMS/HSM signer or upload/promote releases. CDN rollout and rollback automation remain outside the helper. Check the [release contract](../../Docs/22_发布清单签名与归档契约.md) for current status before reporting completion.
