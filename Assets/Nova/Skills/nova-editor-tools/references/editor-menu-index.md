# Nova Editor Menu Catalog

This catalog describes the current user-facing Nova Editor menus, custom Inspectors, and drawers. The Unity `[MenuItem]` attributes and current code are authoritative when a project revision differs from this list.

## Component Inspectors and drawers

| Editor tool | What it supports | Guidance |
|---|---|---|
| `NTweenEditor` | Edits grouped nTween tracks in the Inspector | See [nova-tween](../../nova-tween/SKILL.md). |
| `VirtualListEditor` | Assigns ScrollRect references and configures a mounted finite list | Use the detailed setup in `Assets/Nova/Skills/nova-components/SKILL.md`. |
| `UILoopScrollListEditor` | Assigns ScrollRect references and configures the repeating list | Use the detailed setup in `Assets/Nova/Skills/nova-components/SKILL.md`. |
| `UIScrollItemEditor` | Edits paired binding names and references, component selection, Undo, Prefab overrides, and compatible multi-selection | Keep each item's name and reference at the same one-based index. |
| `UIGradientEditor` | Shows color, rotation, and offset controls based on gradient direction, with multi-object editing | Serialized edits participate in Undo and Prefab overrides. See the `UIGradient` section in `nova-components`. |
| `RendererSortingOrderHelperEditor` | Selects Unity Sorting Layers and applies order values to selected or child Renderers | Batch actions record Undo and Prefab instance changes. |
| `ReadOnlyAttributeDrawer` | Displays a serialized field without editable controls | This changes presentation only. Runtime assignment remains available. |
| `SpriteAtlasAssetEditor` | Creates a Nova Sprite Atlas Asset and accepts Sprite, Texture, and Sprite Multiple slices | This `.asset` collection stores Sprite references. Unity `.spriteatlas` construction uses the separate atlas builder. |
| `HideDisabledDrawer` | Hides ShaderLab properties while configured keywords are disabled | See `Assets/Nova/Skills/nova-material-tools/SKILL.md`. |
| `ClipboardUtility` | Reads and writes plain text through Unity's editor clipboard | See `Assets/Nova/Skills/nova-editor-utilities/SKILL.md`. |

The detailed component Inspector workflows live in `Assets/Nova/Skills/nova-components/SKILL.md`.

## UI and code generation

| Menu path | Purpose and output | Practical notes |
|---|---|---|
| `Nova/UI/Generate UIBind Code` | Scans window classes and Prefab node paths, then writes `.UIBind.g.cs` under `Assets/Nova/Runtime/Framework/Generated` | Missing paths can generate `#error` directives. Fix Prefab paths and regenerate. Review output before compiling. |
| `Nova/UI/Rebuild Prefab Index` | Writes `Assets/Nova/Generated/PrefabIndex.novaprefabs` from Prefabs under `Assets/Bundles` | Rebuild after moving or renaming indexed Prefabs. |
| `Nova/UI/UGUI Text to TMP Conversion` | Opens a preview-first UGUI `Text` to TMP converter for selected scene or Prefab Stage objects | Choose the TMP font and inspect the preview. Conversion adds a TMP child and disables the old `Text` while retaining it for Undo. Check scripts that reference the old component. |

## Resource and image tools

| Menu path | Purpose and output | Practical notes |
|---|---|---|
| `Nova/Resources/Validate Assets` | Reports texture-size, duplicate texture, atlas usage, Prefab atlas dependencies, missing bundle names, and missing MonoBehaviour scripts (NV-A07) | The NV-A07 scan reads Prefabs under `Assets`, including inactive child objects, and reports asset paths plus hierarchy locations. It does not modify assets. Review findings before applying fixes. |
| `Nova/Resources/Validate Animator Controllers` | Reports Prefab Animator components without a `RuntimeAnimatorController` (NV-A08) | This optional, read-only scan includes inactive children and writes `Assets/Nova/Generated/animator-controller-report.json`. Findings are warnings because Playables or code may supply animation behavior. |
| `Nova/Resources/Create Texture Import Validation Profile` | Creates the project profile for read-only texture importer checks | The profile is stored at `Assets/Nova/Config/TextureImportValidationProfile.asset`. Add one rule per texture scope and select which settings to check. |
| `Nova/Resources/Validate Texture Import Settings` | Checks configured Texture Type, Mipmap, Read/Write, and platform import expectations (NV-A09) | This is a read-only scan. It writes `Assets/Nova/Generated/texture-import-report.json` and does not alter importer settings. See `nova-texture-validation` for platform rule fields. |
| `Nova/Resources/Find Unused Assets` | Lists assets with no detected references in the scanned scene, Prefab, script, or bundle roots | Review candidate paths. Check dynamic loads and external keys before removing an asset. |
| `Nova/Resources/Dependency Explorer` | Opens a window that inspects outgoing and incoming AssetDatabase references for a selected asset | Choose a specific Project asset as the analysis root. Choose whether dependencies should include transitive references. |
| `Nova/Resources/Create Sprite Atlas Asset` and `Assets/Create/Nova/Sprite Atlas Asset` | Creates Nova's Sprite-reference `.asset` collection | Use for Inspector drag-and-drop access to Sprites. See the atlas asset section in `nova-components`. |
| `Nova/Resources/Build Sprite Atlases` | Reads `Assets/Nova/Config/AtlasRules.json` and builds Unity `.spriteatlas` files under `Assets/Nova/Generated/Atlases` | Review rules, source folders, and packing options. The cached MD5 uses source paths and file lengths, not file contents. Replacing an image with different content but the same path and length can be skipped. |
| `Nova/Resources/Clear Atlas Hash Cache` | Clears the atlas builder's recorded hashes so the next run evaluates all configured atlases again | Use it to force a full atlas rebuild, including after changing image contents without changing path or file length. |
| `Nova/Resources/Switch UI Skin...` | Reads `Assets/Nova/Config/Skins.json` and replaces matching Image Sprites in selected Prefabs or the configured UI Prefab scope | Review the selected skin and Prefab scope. Inspect the replacement counts and unmatched logical names. |
| `Nova/Resources/Validate Skin Coverage` | Checks that configured skins cover the base skin's logical image names | Resolve missing entries in the skin assets or configuration. |
| `Nova/Resources/Normalize Big Image Sizes` | Reimports PNG files under the configured Big-art folders with normalized texture sizing | This changes importer settings and can alter image dimensions. Review affected paths and version-control changes. |
| `Assets/Nova/Image/Move (Sync Atlas & Bundle)` | Moves selected image assets into a chosen folder under `Assets`, retaining Unity asset identity and associated `.meta` data | Select image assets in Project. Name collisions are skipped. Review Console output and verify GUIDs, references, atlas membership, and bundle metadata after partial failures. |
| `TextureImportRule` AssetPostprocessor | Applies import defaults to images under `Art/UI`, `Art/Skin`, `Art/Big`, and `Art/Effect` paths | Reimporting assets in those folders can change Sprite mode, mipmaps, compression, wrap mode, and NPOT behavior. Review path placement and importer diffs. |

## AssetBundle path and build tools

| Menu path | Purpose and output | Practical notes |
|---|---|---|
| `Assets/UI/SetABByPath` | Assigns selected bundleable assets an AssetBundle name derived from their path under `Assets` | Excluded folders and file types are skipped. This persists bundle metadata in asset importers. |
| `Assets/UI/ClearABPath` | Clears bundle names on selected assets | This changes importer metadata. Check the selection first. |
| `Assets/UI/InspectABPath` | Reports bundle names for selected assets | Use this before batch changes to understand current assignments. |
| `Nova/AssetBundle/批量设 AB 路径（预览）` | Previews rule-based bundle names and mapping conflicts | Review the full preview before running the matching execution command. |
| `Nova/AssetBundle/批量设 AB 路径（执行）` | Applies the bundle-name mapping to asset importers | This is a persistent asset metadata change. Keep the preview and review changed `.meta` files. |
| `Nova/AssetBundle/列出已设 AB 路径` | Lists current bundle names and their asset paths | Read-only inventory for path audits. |
| `Nova/AssetBundle/Build (Current Platform)`, `Nova/AssetBundle/Build (Android)`, `Nova/AssetBundle/Build (WebGL)` | Builds AssetBundles and a Nova Catalog into `Assets/StreamingAssets/AB` | This is the embedded AssetBundle route. A successful build clears every file and subdirectory in the output folder before copying the new build. Keep user files elsewhere. A failed build preserves the existing output. Confirm the target and inspect the destination before building. |
| `Nova/AssetBundle/Split Build (Current Platform)`, `Nova/AssetBundle/Split Build (Android)`, `Nova/AssetBundle/Split Build (WebGL)` | Splits assets from `Assets/Nova/Config/BundleRules.json` and produces versioned bundles, manifest, Catalog, patch manifest, and CDN upload list | Verify `outputRoot`, target platform, and version. A completed build clears and replaces the matching platform/version directory, so keep unrelated files elsewhere. It also recursively removes all files and subdirectories under `Assets/StreamingAssets/AB` after the output artifacts are generated. If Unity returns a null build manifest, the existing version output and `StreamingAssets/AB` are preserved. |
| `Nova/AssetBundle/Generate Bulk Assets (4x1.5MB)` | Generates four deterministic 1.5 MB `.bytes` files under `Assets/Bundles/Bulk` for network throughput tests | Adds large test files. Remove them only after checking the exact test asset directory and whether another test still uses them. |

The two bundle builders serve different distribution layouts. The standard builder embeds its output under `StreamingAssets/AB`. The split builder writes versioned CDN artifacts described by `BundleRules.json`.

The `.meta` importer keeps the logical bundle name without an extension. Both builders write physical files and Catalog bundle entries with a `.bundle` suffix through `BundleFileNameUtility`. Catalog entries include platform, content version, size, CRC32, and SHA-256. Runtime resource loading uses a Catalog asset Key, not this file name.

## Player builds

| Menu path | Purpose and output | Practical notes |
|---|---|---|
| `Nova/Build/Create Build Profile` | Creates `Assets/Nova/Config/NovaBuildProfile.asset` | The profile can set the content version and configure HybridCLR and release Catalog gates. If absent, Nova uses strict gate defaults and `PlayerSettings.bundleVersion`. |
| `Nova/Build/Android APK (Development)` | Builds the `NovaStartup` Android development APK at `Builds/Android/NovaStartup.apk` | Defaults to `Assets/Nova/Scenes/NovaStartup.unity`. The active Unity build target must be Android. Review an existing APK before replacement. |
| `Nova/Build/Android APK With AssetBundles (Development)` | Builds Android AssetBundles, then the development APK at `Builds/Android/NovaStartup.apk` | Confirm the bundle route and active build target. The bundle output is copied into the Player's StreamingAssets flow. |
| `Nova/Build/Android APK (Release)` | Builds a non-development APK at `Builds/Android/NovaStartup-Release.apk` | Requires a matching AssetBundle Catalog by default. For a static project that deliberately ships without AssetBundles, disable Require Asset Bundles For Release in the build profile. |
| `Nova/Build/Windows (Development)` | Builds a `NovaStartup` Windows development Player at `Builds/Windows/NovaStartup.exe` | Defaults to `Assets/Nova/Scenes/NovaStartup.unity`. Confirm the active build target and destination contents. |
| `Nova/Build/WebGL (Development)` | Builds a WebGL Player under `Builds/WebGL` | This builds the Player without first invoking the AssetBundle build step. |
| `Nova/Build/WebGL With AssetBundles (Development)` | Builds WebGL AssetBundles and then the Player under `Builds/WebGL` | Check both bundle and Player outputs. Browser acceptance remains a separate step. |

Player entries use the active Unity build target and report a mismatch when another platform is active. A combined build validates the configured HybridCLR outputs, stages DLL/AOT artifacts with the matching AB content, and writes a machine-readable release manifest beside the Player. A manifest is not signed and does not certify runtime, browser, or device behavior.

## 启动场景

`Nova/Startup/Open or Create Startup Scene` 打开现有的 `Assets/Nova/Scenes/NovaStartup.unity`。若缺失则创建默认场景，先保存当前编辑。

## AI, project analysis, and workflow tools

| Menu path | Purpose and output | Practical notes |
|---|---|---|
| `Nova/AI/Check Project and Refresh Knowledge` | Checks the startup scene, layer dependencies and skills. Regenerates the call graph, API manifest and skill manifest. | Exit Play Mode first. Check the Console for `[NovaProjectCheck] PASS` and review changes under `Assets/Nova/Knowledge`. |
| `Nova/AI/Validate Eight-Layer Dependencies` | Scans source and asmdef references against Nova's layer matrix and writes `Library/Nova/layer-dependency-report.json` | Review boundary findings and resolve them through source or assembly-definition changes. |
| `Nova/AI/Self-Test Eight-Layer Dependency Validator` | Runs fixtures for the dependency validator | This tests the validator's rules and parser. |
| `Nova/AI/Validate Rules (Full Scan)` | Scans Nova runtime code against project code rules | Review the reported file and rule before changing source. |
| `Nova/AI/Generate API Manifest` | Writes API manifest files under `Assets/Nova/Knowledge/api` and dependency information under `Assets/Nova/Knowledge/graph` | Generated knowledge should be regenerated after public API changes and reviewed for scope. |
| `Nova/AI/Validate Skills` | Checks each shipped `SKILL.md` for `name` and `description` front matter, directory/name parity, valid relative links, and an index route, then writes `Assets/Nova/Knowledge/skills/skill-manifest.json` | The manifest is written only when validation succeeds. It records the source SHA-256 for identification, without claiming publisher authenticity. See `nova-skill-maintenance`. |
| `Nova/AI/Generate Call Graph` | Writes `calls.json` and `calls.dot` under `Assets/Nova/Knowledge/graph` | Use it to inspect code relationships. Rebuild after runtime source changes. |
| `Nova/AI/Spec → Generate Window` | Generates a window from the selected interface-spec JSON | Select a valid spec and inspect generated code under `Assets/Nova/Runtime/Framework/UI/Generated`. |
| `Nova/AI/Spec → Generate All` | Processes specs under `Assets/Nova/Specs` and writes generated windows | Review every generated file and resolve validation findings before compilation. |
| `Nova/AI/Spec → Generate All (Overwrite Generated)` | Rebuilds generated windows | Review generated changes and back up modified outputs before overwriting. |
| `Nova/AI/WMFlow Subset` | Opens the NovaFlow Editor window for saving, loading, previewing, and executing a supported workflow graph | Preview shows planned actions. Execute asks for confirmation and can build AssetBundles and a Player for the active target. |

## Rendering workflows

| Menu path | Purpose and output | Practical notes |
|---|---|---|
| `Nova/Rendering/Create VFX Sample Assets` | Regenerates pulse texture, material, effect and launcher prefabs under `Assets/Nova/Examples/Rendering/Vfx` | Replaces these generated sample assets and their AB labels. Keep customized effects in a project-owned location. Leaves the open scene unchanged. |
| `Nova/Rendering/Create VFX Sequence Sample` | Generates `NovaVfxSequenceLauncher.prefab` with two sequential cues | Create the pulse sample first. Mount the prefab in a scene with the shared Nova bootstrap. Replaces the generated sequence prefab. |
| `Nova/Rendering/Collect VFX Shader Variants` | Rebuilds the pipeline-specific generated SVC under `Assets/Nova/Generated/Rendering/ShaderVariants` | Reads prefab material keyword states. Keep additional hand-authored combinations in a separate SVC. Assign AB ownership or Player preload inclusion in the project. |
| `Nova/Rendering/Audit VFX Shader Variant Coverage` | Compares inferred prefab material variants against the generated SVC | Read-only coverage check. Dynamic keywords, Player stripping and GPU compilation require further verification. |
| `Nova/Rendering/Audit Mobile Performance Budgets` | Writes `Library/Nova/rendering-budget-audit.json` for enabled build scenes | Reads `NovaRenderBudgetProfile`. Static geometry and transparent-renderer estimates are subject to the documented counting limits. Optional build failure is controlled by the profile. |
| `Nova/Rendering/Audit Active Scene Lighting (Mobile Budget)` | Writes `Library/Nova/scene-lighting-audit.json` for probes, lightmaps, LOD and occlusion | Does not bake, save or repair the scene. Loaded Unity lightmap and occlusion data can depend on additive scene composition. |
| `Nova/Rendering/Audit Active Scene`, `Nova/Rendering/Audit Selection`, `Nova/Rendering/Audit Startup Scene` | Writes scene rendering findings to `Library/Nova/rendering-audit.json` | Reviews camera roles and overlapping masks, material references and other rendering settings. Intended camera composition needs project review. |
| `Nova/Rendering/Audit Rendering Build Assets`, `Nova/Rendering/Audit Selected Rendering Assets` | Writes `Library/Nova/rendering-build-audit.json` for rendering dependencies and generated AB metadata | Inspect target, content version, Catalog and Manifest together. Editor labels alone do not prove runtime bundle inclusion. |
| `Nova/Rendering/Self-Test URP Adapter` | Checks optional URP 14 leases, camera isolation and restoration | Requires the URP package and adapter. Editor policy checks need target-device image and performance acceptance. |

## Self-test and test-data commands

| Menu path | Covered area | Output or cleanup behavior |
|---|---|---|
| `Nova/AI/Self-Test Framework Gaps` | Framework services and implementation gaps | Read the assertion report in Console. |
| `Nova/AI/Self-Test Network` | Router, codecs, timeout, and replay-boundary behavior | This Editor suite checks local network contracts. Use a separate integration test when a live service is part of the target workflow. |
| `Nova/AI/Self-Test Asset Pipeline` | AssetBundle path rules, build metadata, Catalog, CDN list, and loading checks | Creates test content under `Assets/_NovaTest/AssetPipelineTest`. |
| `Nova/AI/Clean Asset Pipeline Test` | Removes Asset Pipeline test content | Verify the test root before cleanup. |
| `Nova/AI/Self-Test HotUpdate DLL` | Hot-update DLL packaging checks | This checks the configured Editor-side workflow. Validate target platform artifacts separately. |
| `Nova/AI/Self-Test HybridCLR` | HybridCLR configuration and workflow checks | Build and run a target Player when validating runtime assembly loading. |
| `Nova/AI/Self-Test P2 Asset Tools` | Atlas, skin, image move, asset validation, and AssetBundle split helpers | Creates fixtures and generated test assets under `Assets/Nova/Generated/P2Test`. |
| `Nova/AI/Clean P2 Test Assets` | Removes the P2 test fixture root | Verify that the directory is still the generated test root before cleanup. |
| `Nova/AI/Self-Test UI Window Flow` | Window lifecycle, order assignment, relationships, Canvas sorting, and full-screen suppression | Read the reported assertions for the current test setup. |
| `Nova/AI/Self-Test UI Cache` | Window resource cache behavior | This is an Editor-side cache test. |
| `Nova/AI/Self-Test UI Components` | Framework UGUI component behavior | Coverage is the assertions reported by this menu. |
| `Nova/AI/Self-Test UI Graphics` | Checks UI flipping, gradients, and raycast behavior | Review the assertions in the Console. |
| `Nova/AI/Self-Test Editor Tools` | Editor utility workflows | Inspect created test content and Console output. |
| `Nova/AI/Self-Test WMFlow Subset` | NovaFlow graph validation and supported actions | This checks the implemented subset. |

Run only the relevant test group, then record the exact assertions and Unity mode. Test asset generators and cleanup commands affect project assets, so inspect their documented roots before use.

## MCP controls

| Menu path | Behavior | Practical notes |
|---|---|---|
| `Nova/AI/MCP Server/Start` | Starts Nova's Editor MCP endpoint on `127.0.0.1:18765/mcp` | The server binds to loopback. Keep that boundary when exposing the endpoint through external networking. |
| `Nova/AI/MCP Server/Stop` | Stops the local endpoint | Stop it when the Editor-side integration is no longer needed. |
| `Nova/AI/MCP Server/Allow Mutating Tools` | Toggles tools that can change Editor or project state | Keep disabled for read-only use. Enable only when the requested workflow needs those mutations. |

The MCP endpoint runs in the Unity Editor process and marshals Unity API work to the Editor main thread. Its state is Editor state, so record whether the Editor is in Edit Mode or Play Mode when interpreting UI and runtime snapshots. See `Assets/Nova/Docs/16_编辑器与诊断工具.md` for the current tool list and protocol details.

## Runtime component usage

Runtime components and their Inspector-specific setup are maintained in `Assets/Nova/Skills/nova-components/SKILL.md`. This catalog explains the Editor tooling that builds, checks, or configures project assets around those components.
