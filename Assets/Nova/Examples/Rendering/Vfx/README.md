# Nova VFX rendering sample

This sample exercises the built-in VFX service, `NovaEffectItem`, particle scaling, material references, and split AssetBundles.

## Assets

- `NovaVfxPulse.prefab` is a one-shot particle burst with a generated alpha texture and unlit material.
- `NovaVfxSampleLauncher.prefab` contains `NovaEffectItem`, points to the pulse prefab, and plays it when enabled. It expects the scene's `GameBootstrap` to finish startup.
- `NovaVfxSequenceLauncher.prefab` contains a two-step `NovaVfxSequence`. Generate it with **Nova / Rendering / Create VFX Sequence Sample** after generating the pulse assets.
- `NovaVfxPulseVariants.shadervariants` contains the pulse material's inferred shader variants and belongs to the shared sample bundle.
- The effect prefab is assigned to `nova_vfx_sample_effect`.
- The material and texture are assigned to `nova_vfx_sample_shared`, so the effect bundle declares a dependency on the shared bundle.

## Use in a project

1. Place `NovaVfxSampleLauncher.prefab` in a scene that contains the Nova `GameBootstrap`.
2. Run the scene. The launcher resolves `IVfxService` after bootstrap and loads `Assets/Nova/Examples/Rendering/Vfx/NovaVfxPulse.prefab`.
3. To trigger an effect from code, call `await item.PlayAsync()` on the launcher component. The returned `VfxHandle` supports sorting, transform, playback speed, material property overrides, and disposal.
4. Run **Nova / AssetBundle / Build (Android)** for Android bundles, or **Build (Current Platform)** for the active target.
5. Run **Nova / Rendering / Audit Rendering Build Assets** and inspect `Library/Nova/rendering-build-audit.json`. The report should identify the effect asset, its material and texture dependencies, and the generated target catalog.

The launcher prefab is deliberately left out of the sample ABs because it is an application-side scene object. Keep it in a regular scene or bundle that can reference it. The actual particle prefab and its shared rendering dependencies are in ABs.

The sample AB labels are written by the **Nova / Rendering / Create VFX Sample Assets** menu, which can be run again to regenerate the known sample assets and labels.

## Shader warm-up

Build the bundles after generating the sample assets. Resolve the existing shared services from the application's bootstrap and warm the collection during a loading screen.

~~~csharp
using Nova.Framework.Assets;
using Nova.Framework.Rendering;

var scopes = bootstrap.Services.Resolve<IAssetScopeService>();
var scope = scopes.GetOrCreate("sample-vfx-warmup");
await bootstrap.Services.Resolve<IRenderResources>().WarmUpAsync(scope,
    "Assets/Nova/Examples/Rendering/Vfx/NovaVfxPulseVariants.shadervariants", cancellationToken);

// When this feature no longer needs its retained shader resources.
scopes.Close("sample-vfx-warmup");
~~~

The collection covers the current sample material state. Validate Player shader stripping and first-use behavior on the target graphics backend separately.
