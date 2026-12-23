---
name: nova-rendering
description: 在 Nova 应用中配置画质、相机、环境效果、VFX、可见性与渲染诊断，并验证 Built-in 或可选 URP 集成。
---

# Nova Rendering

Use this skill when an application needs render-quality profiles, camera role management, environment settings, pooled effects, scene-aware asset lifetimes, visibility control, instancing, or render diagnostics. Read [SKILL_INDEX.md](../SKILL_INDEX.md) for related workflows and [渲染服务接入与验证](../../Docs/27_渲染服务接入与验证.md) for the full service lifecycle. The Editor audit and diagnostics overlay are documented in [渲染巡检与诊断面板](../../Docs/26_渲染巡检与诊断面板.md). For mobile thresholds and target-device sampling, also read [nova-render-budget](../nova-render-budget/SKILL.md) and [移动端渲染性能预算](../../Docs/28_移动端渲染性能预算.md). For scene probe, lightmap, LOD, and occlusion checks, read [nova-scene-lighting](../nova-scene-lighting/SKILL.md).

## Package boundaries

- Runtime contracts and Built-in implementations are under Assets/Nova/Runtime/Framework/Rendering and belong to Nova.Framework.
- Bootstrap wiring is in RenderingBootStep. GameBootstrap advances camera movement, VFX timeouts, and diagnostic sampling once per frame, then disposes registered services during shutdown. It registers both `IVfxService` and `IPostFxService` for shared use by `NovaEffectItem` and application code.
- NovaRenderProfile and NovaEnvironmentProfile are ScriptableObject assets. Keep project-specific assets in the project and reference them from NovaStartup.
- Unity's Built-in Render Pipeline does not require an SRP package. URP is an optional package and adapter. If Nova.Rendering.URP is not present, do not add URP type references to Nova.Framework or its consumers. EnvironmentService then retains its Built-in lighting and fog support while URP-specific post effects are unavailable.
- Asset keys passed to IVfxService and AssetScope must be keys understood by the project's IAssetService. Put bundle dependency and scene ownership in the application resource plan.

## Startup wiring

Prefer the existing GameBootstrap rendering fields and RenderingBootStep. Do not create duplicate global render, camera, environment, VFX, or diagnostics services in a scene component. The startup step registers IRenderService, ICameraRigService, RenderDiagnosticsService, IVfxService, IPostFxService, IRenderResources, IVisibilityService, IEnvironmentService, IAssetScopeService, and ISceneFlowService in the shared service container. Its profile references and the three camera roles are optional. If a service is created outside bootstrap, its caller must own Dispose and call Tick where required.

## Quality profile and render service

Create a profile from **Assets > Create > Nova > Rendering > Render Profile**. Configure Low, Medium and High. Auto resolves to a concrete tier from system memory, graphics memory, and processor count, so test actual target devices before treating Auto as a device certification result.

~~~csharp
var render = bootstrap.Services.Resolve<Nova.Framework.Rendering.IRenderService>();
render.ApplyProfile(profile, NovaRenderQualityTier.Auto);
render.SetQualityTier(NovaRenderQualityTier.High, remember: true);
render.SetRenderScale(0.85f);
~~~

SetRenderScale works only when the active tier enables dynamic resolution. Register gameplay cameras through ICameraRigService or IRenderService.RegisterCamera. BuiltinRenderService changes Unity's global frame rate, VSync, AA, shadows, LOD settings and scalable-buffer size. It remembers originals and restores them on Dispose. Avoid directly setting the same global properties while the service is active. A saved tier is a player preference and requires a stable preference key supplied when constructing the service.

IRenderService exposes a pipeline-settings factory hook. Nova.Rendering.URP self-registers its IRenderPipelineSettings factory when the URP 14 assembly loads and URP is active, before a runtime render service is created. URP 14 dynamic resolution uses the shared camera allowDynamicResolution flag and ScalableBufferManager, so verify support on the target backend. The adapter sets its temporary URP Asset renderScale to 1 to avoid multiplying the Nova dynamic scale. A `-nographics` batch self-test can verify the profile policy, not GPU scaling or the camera flag. Keep package-specific settings in the optional assembly.

## Camera roles and motion

Register one camera per role. World, UI and FX are logical Nova roles. CameraRigService does not configure camera stacking or composition. Assign the final masks, depths, URP renderer data and stack in project settings or the project's camera setup.

Bind optional UI and FX cameras in the startup GameBootstrap when the project uses those roles. They are not created automatically. Run `Nova/Rendering/Audit Active Scene` or `Nova/Rendering/Audit Startup Scene` to count enabled cameras and find empty culling masks or cameras with matching depth, viewport, and overlapping masks. Treat `CAMERA_DEPTH_OVERLAP` as a review hint. Intended stacking can also share those values, so inspect Clear Flags, URP render type, camera stack and the resulting image before changing a valid setup.

~~~csharp
var rig = bootstrap.Services.Resolve<ICameraRigService>();
rig.SetWorldCamera(worldCamera);
rig.RegisterCamera(NovaCameraRole.UI, uiCamera);
rig.Follow(player, new Vector3(0, 5, -8), new Vector3(0, 1, 0), damping: 8f);
rig.ShakeWorld(0.2f, 0.08f, 0.5f);
~~~

Use SetViewport or FitAspect when an explicit letterbox/pillarbox viewport is wanted. Use MoveWorldCameraTo for a single eased camera transition. Cancel it before taking ownership of the camera pose elsewhere. Bootstrap calls Tick each frame. If manually constructed, call Tick once per frame and pass the desired delta time. Unregister cameras when ownership ends. Disposing the rig unregisters its cameras so the render service can restore the camera flags it manages.

For a group, call `FollowTargets` with the live transforms. The service copies the input array and follows the current center of all surviving targets. `SetFollowBounds` clamps the camera Transform position in world space. Call `ClearFollowBounds` to remove that constraint. The bounds are not reduced by the camera frustum, so they constrain the camera position rather than guaranteeing that all visible content stays within the bounds. Empty or fully destroyed target sets are rejected or stop following.

Adaptive render quality is opt-in. Enable **Adaptive Render Quality** on the NovaStartup GameBootstrap only when automatic quality changes are acceptable. It uses unscaled frame duration, lowers dynamic render scale in small steps, and changes the quality tier after reaching the configured scale limit or when scaling is unavailable. Recovery uses sustained headroom and a cooldown. Resolve `IAdaptiveRenderService` and call `Reset()` after a major scene transition or pause/resume if you need to discard an old measurement window. The default is disabled. Use a profile and validate dynamic resolution on the actual graphics backend and device. This feedback signal cannot identify CPU versus GPU bottlenecks by itself.

## Environment and post effects

Create a NovaEnvironmentProfile asset. Skybox, ambient source, fog, main-light, reflection intensity/bounces, and camera effects are independent toggles. Ambient source can be Flat, Trilight, or Skybox. Pass the intended world camera and main directional light to IEnvironmentService.ApplyProfile. It snapshots the values it overrides, including the ambient mode and colors, skybox, and reflection settings, and restores them before a new profile is applied or when disposed. Enable `UpdateEnvironmentLighting` only when the skybox change should request Unity to update environment probes because this can add work.

Built-in color grading uses NovaColorGrade.shader. Reference the shader from the profile to keep it included in builds. The Built-in effect includes exposure, saturation, and vignette, not bloom. URP Bloom is available only when the optional URP adapter is installed and URP is active. Reapply the environment profile after a scene transition with the new scene's camera and light. Never assume a previous scene's RenderSettings should be restored into a different scene.

The profile's skybox field sets `RenderSettings.skybox`. Reflection intensity and bounce count adjust global `RenderSettings` values. These settings do not create or configure Reflection Probe or Light Probe Group assets, and they do not replace an authored URP Volume stack.

## VFX and asset ownership

Use `IVfxService.PlayAsync` with a key that resolves through `IAssetService`. Pass the initial world position, rotation, and parent to either overload. The options overload accepts `VfxPlayOptions`, with a timeout and explicit override flags for scale, SortingGroup order, SpriteMask interaction, particle playback speed, and optional screen-width particle scaling. Scale can affect the root, particle renderer transforms, or both. `AdaptParticleScaleToScreenWidth` is off by default and follows the 720x1280 portrait rule. It multiplies particle-renderer scale by the screen aspect ratio divided by 720/1280 when the current aspect ratio is narrower, and uses 1 for wider ratios. The returned `VfxHandle` owns one playback. Use `Replay`, `Stop`, `SetActive`, `SetEffectActive`, `SetParent`, `SetLocalPosition`, `SetLocalRotation`, `SetLocalScale`, `SetTransformScale`, `ResetScale`, `DisablePlayOnAwake`, `SetSortingOrder`, `SetParticleMaskInteraction`, `SetPlaybackSpeed`, `SetScale`, `SetRendererColor`, and `SetRendererFloat` to control it. `SetActive(false)` returns the playback to the idle pool. `SetEffectActive(false)` directly deactivates the instance while retaining its handle, resources, and remaining timeout. It does not explicitly restart particles on activation. Unity's Play On Awake setting may start them, so call `Replay` when a guaranteed restart is needed. `ResetScale` clears manual scale overrides and restores the prefab's authored root and particle-renderer scales. It preserves screen-width adaptation for the current playback. `SetLocalScale` and `SetTransformScale` set the root's local scale directly. `DisablePlayOnAwake` disables that setting on all particle systems in the instance, and the service restores their authored values when the instance is returned. Dispose the handle when the owning window or feature closes. Particle systems are recycled after completion. Non-particle effects need a positive timeout or explicit handle disposal. The service uses a bounded idle pool per scene, checks asset revisions before reuse, and destroys scene-owned instances when their scene unloads.

~~~csharp
var fx = await vfx.PlayAsync("fx/coin_pickup", position, Quaternion.identity,
    timeout: 2f, ct: cancellationToken);
// On cancellation of the owning gameplay action or feature teardown
fx?.Dispose();
~~~

For UI-attached particles, pass the UI parent and initial world pose to `PlayAsync`, then set the intended sorting order and mask interaction in `VfxPlayOptions`. The active handle can change local position or rotation after playback begins. Set mask interaction only when the destination UI hierarchy contains a compatible SpriteMask. Do not change `Renderer.material` for one-off tinting because Unity can create a material instance. Use `VfxHandle.SetRendererColor/SetRendererFloat` or `IRenderResources.SetColor/SetFloat`, which use `MaterialPropertyBlock` and preserve the shared material. Confirm the property exists on the prefab's shader.

Use `NovaEffectItem` when an effect needs Inspector configuration or Mono lifecycle ownership. Assign its resource key, optional `GameBootstrap`, parent, local position/rotation, options and Play On Enable setting. Its UnityEvent and C# `Created` event run after the prefab is loaded, configured, activated, and playback begins. `Current` is assigned before the callbacks run, which lets a callback safely stop or control the playback. Keep this callback order if editing the component. Disabling or destroying the component cancels an in-flight request and releases the current playback. When the app does not use GameBootstrap, call `Initialize` with the same shared `IVfxService` used by the application.

For a temporary material replacement, call `VfxHandle.SetMaterialAsync(renderer, materialIndex, key, ct)`. The effect lease keeps the replacement asset alive until that slot is replaced or playback ends. The request token is linked to playback lifetime, so stop or dispose can cancel an in-flight load. `GetMaterialInstance` creates one mutable copy owned by the slot and destroys it when the instance is returned. For a small per-instance tint or scalar, prefer `SetRendererColor/SetRendererFloat`, which write renderer-wide or indexed MaterialPropertyBlocks. These methods only accept renderers and material slots in the active VFX instance. Assign material keys and their texture/shader bundle dependencies in the project resource plan, then verify them against a generated catalog and manifest.

Assign the VFX prefab's Nova resource key and bundle ownership in the application resource plan. The prefab's materials, textures, and shaders must either be collected as its AB dependencies or have resolvable entries in the project's generated catalog/manifest. Every active or pooled clone keeps its prefab asset handle alive. `Trim()` releases idle instances and their AB references while leaving active effects alone. A hot-updated key is resolved before pool reuse, so old-revision instances are not rented for a new revision. Run the rendering build audit after building bundles. It records particle/trail VFX prefab counts and their direct dependencies alongside bundle labels and catalog ownership. An audit without a generated catalog/manifest cannot prove runtime ownership or load success.

Verify real hot-update behavior with two built revisions that use the same effect key. Load and play revision A, publish revision B with a visible prefab or material change, update the catalog and bundle manifest, then play the same key again through the real application provider. Confirm the active A instance retains its original lease, the new playback uses B, and returning/trimming old instances releases A after no references remain. Include a replacement-material key and verify its texture and shader dependencies resolve too. Do not infer this result from an Editor audit or EditMode tests alone. On December 23, 2026, the isolated two-revision AB integration probe passed 1/1 on Unity 2022.3.62f3c1 for StandaloneWindows64. It built separate hashed prefab and material bundles, loaded revision A, published revision B under the same stable key, confirmed the active A renderer, material, and texture remained alive, loaded the B material and particle duration, ran the rendering build audit, and trimmed all leases successfully.

`IPostFxService.Push(camera, options, weight)` creates an independently owned temporary contribution. Each camera combines exposure, saturation and Bloom additively with clamping, and applies the strongest weighted vignette. Weight zero pauses a contribution. Disposing the returned `PostFxHandle` removes it. Enabled/quality changes rebuild or suspend backend resources, while live contribution handles remain available for reactivation. `VfxHandle.PushPostFx` attaches the post-effect handle to a VFX playback so it is disposed when that effect is returned. For post effects that outlive one effect, own the `PostFxHandle` in the gameplay or UI feature and dispose it there. Use `IEnvironmentService` for scene environment profiles.

~~~csharp
var postFx = services.Resolve<IPostFxService>();
var effect = await vfx.PlayAsync("fx/impact", position, Quaternion.identity);
var contribution = effect.PushPostFx(postFx, worldCamera,
    new PostFxOptions { Exposure = 0.4f, Vignette = 0.18f, BloomIntensity = 0.7f,
        BuiltinShader = novaColorGradeShader });
contribution?.SetWeight(0.5f);
effect.Dispose(); // Also disposes the owned post-effect contribution.
~~~

Built-in temporary post effects use `PostFxOptions.BuiltinShader` for exposure, saturation and vignette, with no Bloom support. URP 14's optional adapter uses an isolated runtime Volume and supports Bloom. Keep the target camera's post-processing enabled and validate its renderer configuration. Nova does not author a complete project Volume stack or lighting probe setup.

Bootstrap advances VFX with Time.deltaTime, so VFX timeouts follow the game's time scale. Trim drops idle objects and their asset references. Do not release an AssetBundle handle used by an active effect. For other temporary assets, use IAssetScopeService.GetOrCreate(key) and AssetScope.LoadAsync<T>. Release handles early with scope.Release(handle) or close the scope when the UI, feature, or scene is finished. ISceneFlowService assigns scopes under scene:<scene-name> and closes the scope after scene unload.

## Renderer resources and visibility

Use IRenderResources.Validate and Inspect to detect missing materials and unsupported shaders. Use SetColor and SetFloat for per-renderer changes with MaterialPropertyBlock. Verify the shader property ID exists on the shared material. This avoids creating a material instance for each renderer.

IVisibilityService.Track is opt-in and takes ownership of visibility decisions for a non-overlapping segment hierarchy. Keep segment roots non-overlapping. Dispose the returned registration when its streamed chunk unloads. Call Tick(camera) once per frame. The service uses profile visibility and segment budgets, while a per-registration maxDistance can override the distance. Continue to configure Unity LODGroup for mesh detail. Nova does not replace Unity occlusion culling or native LODGroup.

DrawInstances is a caller-driven submission API. Supply an instancing-enabled material, valid mesh/submesh, and matrices. It respects the profile instance budget and device support, and returns the number submitted. It does not generate visibility for arbitrary transforms or set a draw order. Avoid submitting the same instance through both this method and a Renderer.

## Validation

1. Open Unity and wait for script compilation to finish. Check Console for errors.
2. Run Nova/AI/Validate Skills. Confirm skill paths and manifest refresh. If runtime APIs changed, also run Nova/AI/Generate API Manifest and Nova/AI/Generate Call Graph.
3. Run the Nova Editor rendering self-test and the EditMode tests in Assets/Nova/Tests/Editor. The December 23, 2026 main-project run passed 60/60 EditMode tests and included VFX lifecycle/material ownership, post-processing, and rendering-audit dependency cases. The isolated real AB probe also passed 1/1 for two revisions under one stable key. This validates the tested logic and the StandaloneWindows64 AB hot-update round trip. Android Player rendering, device performance, and network download behavior still require device-level verification.
4. Run Nova/Rendering/Audit Active Scene for the open gameplay scene or Nova/Rendering/Audit Startup Scene for the shared startup scene. Review Library/Nova/rendering-audit.json and its Console findings. Run Nova/Rendering/Audit Rendering Build Assets to check material shaders, Nova environment profiles, shader variant collections, AB labels, and the generated catalog/manifest for the current target. Review Library/Nova/rendering-build-audit.json. Then run the two-revision integration probe above in a Player or representative runtime using the production asset provider. Record the result with the target platform. The current StandaloneWindows64 probe has passed. Repeat it for Android when the Android bundle output and runtime download endpoint are available.
5. Run `Nova/Rendering/Self-Test URP Adapter` in an Editor project with URP 14 active. It checks Volume effect values and per-camera isolation, temporary pipeline settings, dynamic-resolution policy, and asset restoration. Then run a Player build for each required render pipeline and check the project's final camera stack and visual composition.
6. Measure frame time and memory on a representative device. Profiler counters may be unavailable and are reported as -1. An Editor-only pass does not verify device GPU cost, Android dynamic resolution, visual quality, or post effect support.

The current NovaFramework project validation record is in the `当前工程验证记录` section of the rendering integration guide. Treat it as a dated Editor/URP validation result. It does not establish Android performance or the contents of an AssetBundle catalog that has not been generated.

## Common integration errors

- Constructing the render service before the optional pipeline adapter hook is registered. The service captures its pipeline settings in its constructor, so initialize the adapter first.
- Adding a direct Unity.RenderPipelines.* reference to Nova.Framework. Keep it in Nova.Rendering.URP and guard it with the optional package dependency.
- Calling SetRenderScale on a tier where dynamic resolution is disabled. Enable it in the profile and verify device/backend support.
- Using a looping or non-particle VFX with no timeout and never disposing its handle. It remains active until the owning scene unloads.
- Tracking overlapping visibility roots or forgetting to dispose the registration. This can conflict with another segment's state restoration.
- Applying an environment profile once and expecting it to bind to replacement cameras after a scene change. Reapply it with the new scene's camera and light.
- Interpreting Editor diagnostics as a device performance guarantee. Validate GPU timing, thermal behavior, dynamic resolution, and post effects on target hardware.
- Treating an empty `AssetBundleName` or a dependency absent from a generated catalog's exact asset map as proof that the runtime cannot load it. The rendering build audit reports current importer labels and catalog ownership separately. A dependency may be packed inside its owner's bundle, and the audit does not replace a Player or hot-update load test.


## Effect Item contract

`NovaEffectItem` is the Inspector-facing equivalent of a reusable effect anchor. Keep the component on the owner that also owns the playback lifetime, such as a window, player, skill, or scene marker. Assign `AssetKey` to the stable application resource key and keep `GameBootstrap` pointing at the shared startup object. `Play On Enable` starts one request after the bootstrap has booted. A second `PlayAsync` first cancels the previous request and disposes the previous handle. `On Created` and `Created` run after the instance has been loaded, configured, activated, and registered as `Current`.

Use these ownership rules when adding an effect component.

- Destroy or disable the owner to cancel a pending load and release the active playback.
- Use `Replay` for a deterministic particle restart after `SetEffectActive(true)`.
- Use `SetRenderOrder` when the effect must participate in an existing UI or world sorting contract.
- Use `SetLocalScale` for the root transform and `SetTransformScale` when the authored root scale should be replaced directly.
- Use `ResetScale` before returning control to a prefab-authored scale.
- Use `DisablePlayOnAwake` when the caller must own the exact first particle start.
- Keep `Created` callbacks short. Start feature-owned work from the callback and dispose that work with the same feature that owns the effect.

A component that only needs one-shot code can use the service directly.

~~~csharp
var item = GetComponent<NovaEffectItem>();
item.AssetKey = "effects/runner/coin_pickup";
item.Options = new VfxPlayOptions { Timeout = 1.5f, OverrideScale = true, Scale = Vector3.one };
item.Created += instance => Debug.Log($"Created {instance.name}");
var playback = await item.PlayAsync(ct);
~~~

## Material ownership rules

Treat a shared material, a per-instance property override, a temporary replacement, and a mutable material instance as different lifetimes.

| Need | API | Owner | Release rule |
|---|---|---|---|
| Tint or scalar on one active effect | `SetRendererColor` or `SetRendererFloat` | VfxHandle through MaterialPropertyBlock | Cleared when the effect is reset or returned |
| Replace one material slot with an asset | `SetMaterialAsync` | VfxHandle and its asset lease | Replaced slot or playback disposal |
| Edit a mutable copy | `GetMaterialInstance` | VfxHandle and slot state | Destroyed when the effect is returned |
| Project-wide material | Prefab `sharedMaterials` | AssetBundle/catalog | Released with the prefab bundle references |

Do not use `Renderer.material` in a pooled effect path. It creates an implicit mutable copy that is outside the VFX lease model. A replacement material key must resolve through the same `IAssetService` and must have catalog entries for its texture and shader dependencies.

## Effect AssetBundle publication

Use the following order for a release or hot update.

1. Assign a stable Nova resource key to every effect prefab and replacement material.
2. Set AB ownership on the prefab and any intentionally independent material or texture assets. Leave directly embedded dependencies under the prefab bundle when that is the desired layout.
3. Run `Nova/Rendering/Audit Selected Rendering Assets` on the effect folder and correct missing materials, shaders, or ownership findings.
4. Run `Nova/AssetBundle/Build (Android)` or `Nova/AssetBundle/Build (Current Platform)`. Use `Nova/AssetBundle/Split Build (Android)` when the release needs a split package layout.
5. Keep the generated `AssetBundleCatalog.json` and `bundle-manifest.json` beside the platform output. The catalog physical `name` may contain a hash while `logicalName` remains stable for revision retirement.
6. Upload all new bundle files, verify their availability and dependencies, then publish the matching catalog, manifest and version entry. Retain old files while clients can still reference them. The provider validates size, CRC, and SHA-256 and removes a corrupt cache before retrying.
7. For a hot update, keep the resource key unchanged and publish a new bundle revision. Load the new catalog with the normal update flow, then play the same key again. The old active effect keeps its old lease and the new play resolves the new revision.
8. After the owning features close, call `VfxService.Trim()` or let scene teardown release idle instances and bundle handles. Never unload a bundle that has an active effect lease.

A real release check needs two revisions. Revision A must remain visible while revision B changes a material, texture, or particle value. Verify that A stays unchanged, B is selected for the next play, and all leases reach zero after the old playback and pool entries are released.

## Post-processing acceptance

Use `IPostFxService.Push` for short-lived camera contributions and let the feature own the returned `PostFxHandle`. Use `VfxHandle.PushPostFx` only when the contribution has exactly the same lifetime as the effect. Use `IEnvironmentService` for scene-wide environment settings. Built-in supports exposure, saturation, and vignette through `NovaColorGrade.shader`. Bloom requires the optional URP adapter and a camera with post-processing enabled. Validate one camera at a time when testing isolation, then verify the final camera stack and renderer settings in the target project.

## Android rendering checklist

- Build the platform bundles with `Nova/AssetBundle/Build (Android)` and inspect the generated catalog and manifest.
- Build a development APK with `Nova/Build/Android APK With AssetBundles (Development)` for an end-to-end local resource test.
- Verify the first play with an empty cache and the second play after a catalog update.
- Test an active old-revision effect while the new revision is downloaded.
- Check shader inclusion, material replacement, texture compression, dynamic resolution, Bloom, frame time, memory, and thermal behavior on a representative device.
- Record the device, Unity version, URP version, bundle revision, and result in the rendering integration guide.

### 特效组件入口

`NovaEffectItem` 提供资源 key、挂载父节点、局部坐标、播放选项、创建回调和关闭时释放。把特效 prefab key 配置到 Nova 资源表，并让组件使用通用启动场景注册的 `IVfxService`。播放实现由 `VfxService` 负责，Mono 组件只保留 Inspector 配置和拥有者生命周期。

| 职责 | Nova 对应 |
|---|---|
| 挂载点 | `NovaEffectItem` |
| 播放请求 | `NovaEffectItem.PlayAsync` 或 `IVfxService.PlayAsync` |
| 创建回调 | `On Created` UnityEvent / `Created` C# event |
| 特效结束与复用 | `VfxService` 的逐场景对象池 |
| 材质参数 | `VfxHandle.SetRendererColor`、`SetRendererFloat` |
| 特效换材质 | `VfxHandle.SetMaterialAsync` |
| 特效后处理 | `VfxHandle.PushPostFx` |
| 关闭时释放 | `NovaEffectItem.Stop`、`VfxHandle.Dispose` |
