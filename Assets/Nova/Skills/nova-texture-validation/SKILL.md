---
name: nova-texture-validation
description: 设置贴图导入校验规则，检查平台压缩、尺寸和只读验证报告。
---

# Nova Texture Validation

Use this skill when checking whether texture import metadata matches the project's folder and build-platform expectations. The implementation is `Nova.Editor.Build.AssetValidator` and `TextureImportValidationProfile` under `Assets/Nova/Editor/Build`.

## Run the check

1. Create `Assets/Nova/Config/TextureImportValidationProfile.asset` with `Nova/Resources/Create Texture Import Validation Profile`.
2. Add one `TextureImportValidationRule` for each texture folder or filename group. Use an existing `Assets/...` path for `SearchRoot`. Do not use `.` or `..` path segments. Set `FileNameSuffix` only when the rule should match names such as `_N`.
3. Enable only the base checks relevant to that scope. Available checks are Texture Type, Mipmap, and Read/Write.
4. Add platform rules when a build target needs a separate expectation. A platform rule can check whether an override is enabled, its maximum texture size, compression mode, and selected texture format.
5. Run `Nova/Resources/Validate Texture Import Settings`. Read `Assets/Nova/Generated/texture-import-report.json` and fix or explicitly accept each warning in the profile or importer.

The scan reports NV-A09 findings and does not change texture importer settings. It can create or overwrite the JSON report. The `TextureImportRule` AssetPostprocessor is a separate workflow that applies import defaults to its configured art paths.

## Platform rules

`PlatformName` is passed to Unity's texture importer platform settings lookup. Common names include `Android`, `iPhone`, `WebGL`, and `Standalone`. Use the platform identifier shown by the Unity texture importer for the target project.

- `CheckOverride` with `ExpectedOverride` verifies whether the platform has its own override.
- `CheckMaxTextureSize` with `ExpectedMaxTextureSize` checks the platform Max Size value.
- `CheckCompression` with `ExpectedCompression` checks the importer's compression policy, such as `Compressed`, `CompressedHQ`, `CompressedLQ`, or `Uncompressed`.
- `CheckFormat` with `ExpectedFormat` checks a specific `TextureImporterFormat`, such as `ETC2_RGBA8` or `ASTC_6x6` when supported by the target platform.

Example expectations for Android UI art are a folder rule with `SearchRoot = "Assets/GameArt/UI"`, a filename suffix such as `_atlas`, then an Android platform rule with `CheckOverride = true`, `ExpectedOverride = true`, `CheckCompression = true`, and the project's selected compression mode. Add Max Size and Format only when the art contract specifies them.

Do not infer the final device texture representation from this metadata check alone. Build and inspect each target platform when validating delivered texture output. Imported texture dimensions and the separate NV-A01 oversize rule are also distinct from platform Max Size.

## Validation

Check a configured mismatch and verify the importer values remain unchanged by the scan. Player, Android device, WebGL browser, and runtime quality overrides require separate target validation.
