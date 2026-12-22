---
name: nova-editor-tools
description: 查找、执行和扩展 Nova 编辑器菜单、代码生成器、资源管线、AssetBundle、构建与诊断工具。
---

# Nova Editor Tools

Use this skill for Editor-only workflows under `Assets/Nova/Editor`. Start from the current Unity menu and the current source code because menu items can change between project revisions.

## Choose the relevant route

- For Player release manifests, CDN bundle-manifest signatures, external signing, or release archives, use [nova-release-publishing](../nova-release-publishing/SKILL.md).
- For runtime component setup and its custom Inspector, use [nova-components](../nova-components/SKILL.md).
- For ShaderLab material drawers, use [nova-material-tools](../nova-material-tools/SKILL.md).
- For clipboard access, use [nova-editor-utilities](../nova-editor-utilities/SKILL.md).
- For semantic CSV and typed JSON data, use [nova-data-tools](../nova-data-tools/SKILL.md).
- For configured texture import checks, including platform compression settings, use [nova-texture-validation](../nova-texture-validation/SKILL.md).
- For the minimal contract and generation of Nova's shipped skill manifest, use [nova-skill-maintenance](../nova-skill-maintenance/SKILL.md) and run `Nova/AI/Validate Skills`.
- For menu paths, outputs, and side effects, use the [Nova Editor menu catalog](references/editor-menu-index.md).
- For the complete skill routing table, use the [Nova Skill Index](../SKILL_INDEX.md).

## Operating Editor tools

1. Locate the exact menu item in the catalog and confirm that it exists in the current Unity project. Read its source before running a tool that changes assets, generated code, bundle names, or build outputs.
2. Identify its input selection, configuration file, output path, and intended build target. Use preview or validation commands first when the workflow provides them.
3. Before running cleanup, migration, image movement, importer normalization, or a build that replaces existing output, inspect the exact affected assets and destination contents.
4. Review generated code and asset changes after generation. Avoid editing generated output by hand when a generator owns that file. Correct the source input and regenerate instead.
5. Check the Unity Console and tool report. Run the self-test that covers the edited area, then validate a Player or target device separately when the result depends on runtime or platform behavior.

## AssetBundle naming and platform output

- Unity importer metadata stores the logical `assetBundleName` without a file extension, for example `bundles/ui/main`.
- `AssetBundleBuilder` and `AssetBundleSplitter` use `BundleFileNameUtility` to build the physical file and Catalog name with a `.bundle` suffix, for example `bundles/ui/main.bundle`. Check the actual target Catalog and file together after each build.
- Runtime resource requests use the Catalog asset Key, such as `Assets/Bundles/UI/Main.prefab`. Do not pass the Bundle filename to `IAssetService.LoadAsync<T>`.
- Rebuilding a different platform replaces the shared `Assets/StreamingAssets/AB` output. Verify the active target and archive the completed APK/CDN files before restoring another platform's embedded bundles.
- Runtime updates commit bundles and `AssetBundleCatalog.json` under `persistentDataPath/AB/<version>` before atomically switching `persistentDataPath/AB/active-version.txt`. Do not edit the pointer manually or delete its `.bak` while diagnosing recovery.
- Treat a version directory as active only after its Catalog and every bundle referenced by that Catalog exist. An incomplete directory must remain out of the active pointer and should be repaired or removed after the failed update is understood.
- For bundle integrity, preserve the generated manifest and Catalog `size`, `crc`, and `sha256` fields. Nova checks non-empty files and sizes, verifies CRC32 and optional SHA-256 during update/reuse, and validates cached, built-in, and UnityWebRequest-loaded bundles before loading assets. Empty legacy `sha256` fields remain accepted for older content. This detects accidental corruption and transfer errors, while remote-manifest signing remains a separate release requirement.
- AssetBundle Catalogs now record `platform` and `contentVersion` alongside per-bundle CRC32 and SHA-256. The split builder sets those fields from its platform and `BundleRules.version`.
- `PlayerBuilder.DefaultScenes` falls back to `Assets/Nova/Scenes/NovaStartup.unity`. Select project-specific scenes via `Nova/Build/Create Build Profile`. Verify the active build target and output path.
- HybridCLR is optional. By default the static Player contains the application assemblies. When explicitly enabled, prepare matching DLLs and AOT metadata for the chosen target and check the release inventory after building.
- A successful Player build writes a sibling `NovaReleaseManifest.json` for folder outputs or `<player-file>.release.json` for file outputs. Check its release ID, target, catalog, bundle, local application payload, DLL, AOT, and Player file hashes. The manifest is an inventory report. It does not sign content, deploy to a CDN, or replace target-Player runtime validation.
- `Nova/AI/WMFlow Subset` edits and executes an Editor-only build-flow subset. Its default plan is read-only asset validation. Add an explicit AssetBundle node to rebuild `Assets/StreamingAssets/AB`, and a Player node to call `PlayerBuilder.BuildWithResult` with the default NovaStartup scene. Review the plan and destination shown in the confirmation dialog before execution.
- `Nova/AI/Spec → Generate Window` and `Generate All` turn JSON specs under `Assets/Nova/Specs` into partial UI window skeletons in the declared `Nova.Framework` or `Nova.Business` runtime assembly. Review bindings, events, metadata, and generated API contracts, then implement business behavior in the matching partial class. Identical output is idempotent. A conflict preserves the existing file and writes a candidate under `Library/Nova/SpecDiff` for review. Compile and validate prefab bindings and window behavior after generation.
- Non-WebGL network loads keep their verified temporary Bundle file until the final asset lease releases and Unity unloads the Bundle. WebGL uses a full in-memory download buffer before validation and `LoadFromMemoryAsync`, so production-sized bundles still need browser memory testing.
- After an update, verify `AssetBundlePathResolver.CurrentVersion`, the active pointer text, the target Catalog, and the absence of a leftover `.tmp` pointer. A successful download report without these checks is not a complete recovery verification.
- Verify the same Bundle integrity rules for cache reuse and network downloads. A missing, empty, or size-mismatched cache file must be planned for download even when `VerifyCrc` is disabled. With `VerifyCrc` enabled, compare the manifest CRC32. With `VerifySha256` enabled, compare the optional 64-character manifest `sha256` digest. New builds should retain both `crc` and `sha256` in `bundle-manifest.json` and `AssetBundleCatalog.json`. On a failed download, confirm the Bundle `.tmp` is removed and the Catalog plus `active-version.txt` still describe the previous version.

## Catalog commit, recovery, and rollback contract

When implementing or changing the update path, keep these invariants in the code and tests.

1. Write the target Catalog and every referenced Bundle under `persistentDataPath/AB/<version>` first. Validate existence, non-zero size, recorded size, CRC32, and optional SHA-256 before changing `active-version.txt`.
2. Use `AssetBundlePathResolver.CommitActiveVersion(version)` for the final pointer change. It must reject an incomplete directory. Pointer writes use a same-directory `.tmp` and preserve `.bak` where the platform supports replacement.
3. Startup recovery uses `RestoreActiveVersion()`. It checks the pointer, then `.bak`, then the newest complete version directory. If no complete cache exists, keep `CurrentVersion` at the built-in fallback and leave no half-written pointer as the active state.
4. Use `NovaAssets.RollbackToVersion(version)` for a runtime rollback so the active Provider Catalog is refreshed, or use `NovaAssets.TryRollbackToVersion(version, out error)` for a UI flow that needs a non-throwing result. `AssetBundlePathResolver.RollbackToVersion(version)`, `TryRollbackToVersion(version, out error)`, and `IsCompleteCachedVersion(version)` are the lower-level path APIs. These methods call the same complete-version validation as normal activation and leave the old active version unchanged when validation, Catalog reload, or the pointer commit fails. Do not implement rollback by deleting or editing `active-version.txt` from a caller.
5. Keep old versions only according to a documented retention count or policy. Never remove the active version, a version named by Provider's preserve set, or a version with an outstanding resource lease. Test cleanup and rollback after a process restart.

CRC32 and SHA-256 are file-integrity checks. They do not authenticate the publisher. Nova exposes `IReleaseManifestVerifier.Verify(string manifestJson, RemoteBundleManifest manifest, out string error)`. Inject the implementation through `BundleDownloadOptions.ManifestVerifier` or `AssetUpdateRequest.ManifestVerifier`, and set the corresponding `RequireManifestVerification` flag for production. The verifier should enforce the expected platform/content version, signature algorithm, trust root, and client minimum version before planning downloads. Keep private signing keys and service credentials outside the Unity project. A development build may leave the verifier unset only when the release report records that signing was intentionally disabled.

## Interpreting validation

Editor menu self-tests report the assertions they actually ran. Record the Unity project, test mode, target, and output path with the result. A passing Editor self-test certifies its covered Editor behavior. Validate Player, IL2CPP, WebGL browser, Android device, HybridCLR, and live-service behavior separately when those targets are part of the requested delivery.

For asset validation, run `Nova/Resources/Validate Assets` and read `Assets/Nova/Generated/asset-report.json`. Rule `NV-A07` marks missing MonoBehaviour scripts in Prefabs, including inactive children, and includes the hierarchy path and missing count. The scan is read-only. For a narrower check from Editor code, call `AssetValidator.ValidatePrefabScripts("Assets/UI")` with one or more valid `Assets` folder paths.

For texture importer checks, create `Assets/Nova/Config/TextureImportValidationProfile.asset` with `Nova/Resources/Create Texture Import Validation Profile`. Add a rule for each project folder and set only the expected Texture Type, Mipmap, Read/Write, or platform settings that apply to that folder. `SearchRoot` must be an existing path inside `Assets` and cannot contain `.` or `..` path segments. The optional filename suffix narrows a rule to names such as `_N`. Run `Nova/Resources/Validate Texture Import Settings` and read `Assets/Nova/Generated/texture-import-report.json`. NV-A09 reports mismatches without changing import settings. This check is separate from the `TextureImportRule` AssetPostprocessor, which applies import defaults to configured art paths. See [nova-texture-validation](../nova-texture-validation/SKILL.md) for platform names and rule fields.

To review Animator setup separately, run `Nova/Resources/Validate Animator Controllers` and read `Assets/Nova/Generated/animator-controller-report.json`. Rule `NV-A08` reports Prefab Animator components with no `RuntimeAnimatorController`, including inactive children. Findings are warnings because a project may drive an Animator through Playables or code. This check is opt-in and does not run as part of `Validate Assets`. Editor code can scan a narrower scope with `AssetValidator.ValidateAnimatorControllers("Assets/UI")`.

## References

- [Editor menu catalog](references/editor-menu-index.md) lists the current menu paths, purposes, inputs, outputs, and practical cautions.
- [Editor and diagnostics manual](../../Docs/16_编辑器与诊断工具.md) provides longer workflows, regression groupings, and MCP details.
- [UI window and component guide](../../Docs/13_UI窗口与组件接入.md) explains UI window, Canvas, sorting, and prefab binding behavior.
- [Asset and build guide](../../Docs/14_资源接入与构建验收.md) explains the resource pipeline and platform acceptance.
