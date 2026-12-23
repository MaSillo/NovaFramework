---
name: nova-scene-lighting
description: 审计 Nova Unity 场景的移动端光照、探针、Lightmap、LOD 和遮挡剔除配置。
---

# Nova Scene Lighting

Use this skill before validating or preparing scene lighting for an Android or other mobile build. Read [Nova Rendering](../nova-rendering/SKILL.md) for runtime rendering services and [场景光照与几何审计](../../Docs/28_场景光照与几何审计.md) for the complete audit procedure.

## Audit first

1. Select the scene to inspect in Unity and wait for imports and compilation to finish.
2. Run `Nova/Rendering/Audit Active Scene Lighting (Mobile Budget)`.
3. Review `Library/Nova/scene-lighting-audit.json` and the Console findings.
4. Treat thresholds as review cues. Validate GPU time, memory, thermal behavior, lighting quality, and render-pipeline support on representative target hardware.
5. Repeat the audit for each scene that ships. Review the final multi-scene loading combination separately.

The command reads components, static flags, scene LightingSettings, loaded LightmapSettings, and Unity's currently loaded occlusion data. It does not change or save a scene, start a bake, or perform an automatic repair. Lightmap and occlusion data summaries describe Unity's currently loaded view and may be affected by additive scene loading.

## Probe workflow

- Use baked Reflection Probes by default when scene reflection content can be authored ahead of time.
- Review realtime probes individually. Per-frame refresh needs an explicit device-performance justification.
- Check that custom Reflection Probe textures are assigned and that probe volumes cover the intended renderers.
- Place LightProbeGroup samples through the paths used by moving characters and objects. Empty groups and groups with fewer than four positions are flagged for review.
- Keep probe density proportional to changes in indirect lighting and test interpolation visually.

## Lightmap workflow

- Mark only intended static geometry as contributing to GI.
- Configure baked GI, lightmap resolution, and maximum atlas size in the scene's LightingSettings.
- Bake lighting, save the scene, and include its LightingDataAsset and generated textures in source control or the project's content release inputs.
- If Renderer lightmap indices exist while Unity reports no loaded lightmap data, check the scene bake output and scene-loading setup.
- Re-run the audit after opening the release scene. Confirm the project build includes the scene and its lighting data.

## LOD and occlusion workflow

- Check LOD thresholds descend from the highest-detail level to lower-detail levels.
- Give each LOD level valid Renderer references and test transitions at representative camera distances.
- For Occlusion Culling, mark actual occluders and occludees, configure Occlusion Areas where required, bake, save, and load the scene before inspection.
- Resolve missing-data messages when the scene is intended to ship with baked occlusion. A report cannot establish runtime culling effectiveness by itself.

## Reporting limits

Renderer, light, LOD, and probe counts come from the active scene hierarchy, including inactive children. Live counts include enabled components in active hierarchies. The audit's mobile budgets are fixed review heuristics, not project-specific guarantees. The report does not calculate overdraw, GPU time, shadow-map cost, lightmap memory on a specific device, or the result of a multi-camera stack.
