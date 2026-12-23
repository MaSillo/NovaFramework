---
name: nova-shader-variants
description: 收集和审计 VFX ShaderVariantCollection，并在资源加载阶段分帧预热 Shader 变体。
---

# Nova Shader Variant 工作流

## 目标

为粒子、拖尾和其他 VFX prefab 生成可审计的 ShaderVariantCollection，并在资源加载阶段分帧预热，降低目标设备第一次绘制时的 Shader 编译卡顿。

## 约束

- 先收集 prefab 实际材质，再修改集合。收集器只覆盖材质当前的 `shaderKeywords` 和可推断的 Shader pass。
- Collector 按 ShaderLab `SubShader` 范围读取 `LightMode`。Built-in 只收集无 `RenderPipeline` 标签的 SubShader。URP/HDRP 优先使用精确的 `UniversalPipeline` / `HDRenderPipeline` 标签，找到后跳过其他 SubShader。没有精确标签时才回退到无标签 SubShader。自定义 SRP 应通过 API 显式传入它的 ShaderLab 标签。标签未知时只检查无标签通用 SubShader，结果会带有不完整提示。
- SRP Shader 的无标签 Pass 会尝试 `ScriptableRenderPipelineDefaultUnlit` 候选，Built-in 会尝试 `Normal`。Unity 可能拒绝特定 Shader/keyword 状态的默认候选，收集器会将失败计入未解析数量并输出警告。SVC 的 `ScriptableRenderPipeline` 是通用 PassType，不保存独立 `LightMode` 名称。运行时 `UniversalForward`、`UniversalGBuffer`、`DepthOnly` 和 `DepthNormals` 会按此类型与关键字检查。Editor 的 `Picking` 和 `SceneSelectionPass` 不纳入 Player 覆盖。包源由 Unity PackageInfo 解析，内部或不可读源文件也会走默认候选，不能把这些候选视为设备编译证明。
- 运行时改写的关键字、质量档全局关键字、材质替换组合和应用逻辑生成的材质必须单独提供代表性样本。
- 生成的 SVC 由 Nova 命令管理。需要手工追加的组合放到独立 SVC，避免下一次收集被清除。
- SVC、材质、Shader 和贴图必须有稳定资源 key，并在 AB Catalog/Manifest 中可达。
- 通过 `IRenderResources.WarmUpAsync` 预热，并由业务持有 `AssetScope`。不要为预热创建第二套 AssetService。
- Editor 审计通过不代表 Android Player 已保留或真实 GPU 已成功编译。必须做目标平台验收。

## 标准流程

1. 为 VFX prefab 准备最终材质和 Shader keyword 状态。
2. 执行 `Nova/Rendering/Collect VFX Shader Variants`。
3. 执行 `Nova/Rendering/Audit VFX Shader Variant Coverage`。
4. 执行 `Nova/Rendering/Audit Rendering Build Assets`，修复 AB 归属和依赖问题。
5. 将生成或独立 SVC 纳入当前平台 AB 或 Player 配置。
6. 启动加载阶段调用 `IRenderResources.WarmUpAsync(scope, key, ct)`。
7. 在 Android 和其他目标平台覆盖质量档、关键字、材质替换、VFX 首次播放和热更后的播放。

## 指定自定义 SRP 标签

现有布尔重载会根据 `GraphicsSettings.currentRenderPipeline` 自动识别 URP/HDRP。自定义 SRP 可使用显式标签重载，例如：

```csharp
var variants = VfxShaderVariantCollector.GetExpectedVariants(
    material, true, "MyStudioPipeline", out var inferenceNote);
```

批量收集时使用 `Collect(prefabPaths, collection, true, "MyStudioPipeline")`。Built-in 使用 `false` 和 `null`。若项目当前没有已知管线资产，旧布尔重载无法推导自定义标签，因此只会检查无标签通用 SubShader，并给出提示。

## API 示例

```csharp
var resources = services.Resolve<IRenderResources>();
var scope = services.Resolve<IAssetScopeService>().GetOrCreate("render-prewarm");
await resources.WarmUpAsync(scope, "render/vfx_variants", cancellationToken);
```

## 验收记录

记录集合路径、变体数量、Unity 和 URP 版本、目标图形 API、设备 GPU、Catalog revision、首次播放耗时和热更 revision。发现缺失变体时，先添加真实代表性材质状态，再重新收集和审计。
