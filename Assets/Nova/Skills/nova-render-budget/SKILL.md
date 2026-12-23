---
name: nova-render-budget
description: 配置移动端渲染预算，运行构建场景静态巡检，并用目标设备指标评估 VFX、材质、几何和透明层级。
---

# Nova Render Budget

Use this skill when setting scene rendering budgets, checking mobile performance risks, or documenting target-device render measurements. For rendering service and effect lifecycle details, also read [nova-rendering](../nova-rendering/SKILL.md). The full budget workflow is in [移动端渲染性能预算](../../Docs/28_移动端渲染性能预算.md).

## Configure

1. Create **Assets > Create > Nova > Rendering > Performance Budget** to make a `NovaRenderBudgetProfile`.
2. Tune the defaults against the project’s actual target devices, resolution, render pipeline, and gameplay peak. Defaults are starting points, not platform guarantees.
3. Set an individual limit to zero to disable that metric. Leave `Fail Build On Exceeded` off while establishing baseline data. Enable it only when CI parses the audit report and the project intentionally treats exceeded limits as build-blocking findings.
4. Keep one budget profile per project for the build scene audit. If multiple profiles exist, the audit uses the first path in ordinal order and reports the ambiguity.

## Run audits

- Run `Nova/Rendering/Audit Mobile Performance Budgets` to inspect enabled Build Settings scenes and write `Library/Nova/rendering-budget-audit.json`.
- Run `Nova/Rendering/Audit Rendering Build Assets` to inspect VFX/material/Shader/AB inputs and include scene performance-budget findings in its report.
- The selection-only rendering asset audit does not scan all Build Settings scenes.
- Scene inspection temporarily opens additional scenes additively, closes only scenes it opened, restores the previous active scene, and never saves scenes.

Interpret scene counts as static estimates. Enabled Renderer components contribute geometry and material counts. Multiple LOD renderers can be counted together. Particle capacity sums `ParticleSystem.main.maxParticles` and is not a simultaneous visible-particle measurement. Transparent renderer count signals possible overdraw and is not a GPU overdraw measurement. Runtime-created AB content is outside the scene scan.

## Sample runtime counters

Use the existing bootstrap-owned diagnostics and VFX services. The diagnostics service must be ticked once per frame by the central application update loop.

~~~csharp
var diagnostics = bootstrap.Services.Resolve<RenderDiagnosticsService>();
var vfx = bootstrap.Services.Resolve<IVfxService>();
var findings = budgetProfile.EvaluateRuntime(diagnostics.Capture(), vfx.ActiveCount);
~~~

`EvaluateRuntime` returns findings and never changes quality or stops content. Unsupported Unity profiler counters are skipped. Keep checks at a low frequency or in an existing diagnostics loop. Never create a sampler per renderer or Mono component.

## Validate and report

1. Review every Error and Warning in both the Console and JSON report.
2. Capture a representative gameplay peak on each target device at the shipped resolution and quality tier. Record frame time, GPU time, memory, Draw Calls, SetPass Calls, triangles, vertices, and active VFX.
3. Inspect transparent overlap with the actual camera and profiler. A static renderer count does not quantify fragment work.
4. Adjust budgets from measured project results. Do not claim device certification based only on Editor scene counts or an unavailable ProfilerRecorder value.
5. Run `Nova/AI/Validate Skills` after changing this skill and verify the generated skill manifest.
