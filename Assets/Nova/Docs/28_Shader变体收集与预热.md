# Shader 变体收集与预热

Nova 提供面向 VFX 的 ShaderVariantCollection（SVC）生成和运行时预热入口。此流程先从粒子与拖尾 prefab 实际引用的材质收集当前材质关键字状态，再按 ShaderLab `LightMode` 推断通道。生成结果是一组可复现的基础样本，用来降低已收集变体首次绘制时的编译卡顿。

## Editor 收集

1. 确认 VFX prefab 已引用材质，材质 shader 和 keywords 与当前要发布的效果一致。
2. 执行 `Nova/Rendering/Collect VFX Shader Variants`。
3. 生成文件位于 `Assets/Nova/Generated/Rendering/ShaderVariants/`，名称按当前管线区分。该生成文件会在下次执行时重建。手工维护的额外变体请存放在单独的 SVC 资产中。
4. 执行 `Nova/Rendering/Audit VFX Shader Variant Coverage`。它会对照粒子和拖尾 prefab 的材质，检查生成集合是否包含所推断的 shader/pass/keyword 组合。
5. 执行 `Nova/Rendering/Audit Rendering Build Assets`，继续检查材质、Shader 资源、AB Catalog 和 Bundle Manifest。

收集器读取材质当前启用的 `shaderKeywords`，并按 ShaderLab 的 `SubShader` 范围读取 `LightMode`。Built-in 只读取没有 `RenderPipeline` 标签的 SubShader。URP 和 HDRP 会优先读取与当前管线标签精确匹配的 SubShader，分别为 `UniversalPipeline` 和 `HDRenderPipeline`。找到精确匹配项后会跳过其他 SubShader，避免把 Built-in 回退通道混入 SRP 集合。精确匹配项不存在时才使用无标签 SubShader 作为通用回退。自定义 SRP 可通过 Collector API 显式传入其 ShaderLab 标签。无法识别自定义标签时，只检查无标签 SubShader，并在结果中报告这一限制。

被选中 SubShader 中可识别的 `LightMode` 会映射为 `PassType`。Built-in 和 URP 常见通道有对应映射。SVC 对 SRP 暴露一个通用 `ScriptableRenderPipeline` PassType，不保存每个 SRP `LightMode` 名称。运行时 `UniversalForward`、`UniversalGBuffer`、`DepthOnly`、`DepthNormals` 等会按该通用类型与材质关键字检查。`Picking` 和 `SceneSelectionPass` 只服务 Editor 选取，不纳入 Player 覆盖审计。其他未知通道仍会报告覆盖不完整。没有 `LightMode` 的 Pass 和无法读取 Shader 源时会尝试管线默认候选，但 Unity 可能拒绝为特定 Shader/keyword 状态构造该候选，拒绝项会计入未解析数量并写入警告。包源会通过 Unity PackageInfo 定位到 PackageCache。内部 Shader 和 Shader Graph 生成源也可能无法静态检查。默认候选不等于目标 Player 已保留或设备已编译成功。收集阶段不能推断材质运行时改写的关键字、尚未实例化的材质状态、质量档全局关键字以及应用逻辑创建的材质组合。需要这些组合时，把代表性的组合写入独立 SVC，或通过真实运行场景记录并验证。

生成集合属于构建输入资产，生成器不会替项目设置 AB 标签或运行时资源键。项目选择将 SVC 放进 AB 时，应为其登记稳定 Nova 资源 key，并保证相应平台的 Catalog/Manifest 能解析它。若 SVC 通过 Player 的预加载 Shader 集合提供，则按项目自己的 Graphics 设置纳入并检查构建结果。

## 运行时预热

`IRenderResources.WarmUpAsync` 从给定 `AssetScope` 加载 SVC，并调用 `ShaderVariantCollection.WarmUpProgressively`，每帧最多处理 8 个变体。调用方负责 `AssetScope` 生命周期，取消令牌在分帧预热期间生效。

~~~csharp
var renderResources = services.Resolve<IRenderResources>();
var scope = services.Resolve<IAssetScopeService>().GetOrCreate("render-prewarm");

// `render/vfx_variants` 必须由当前 AssetScope 的 IAssetService 解析。
await renderResources.WarmUpAsync(scope, "render/vfx_variants", cancellationToken);
~~~

调用方也可以复用启动场景已有的全局作用域。不要为预热单独创建第二套资源服务。将此步骤放在启动加载画面期间，并按设备测量耗时。预热可减少集合所含变体的首次使用卡顿，无法生成 SVC 没有记录或目标 Player 已剥离的变体。

## 构建和设备验收

- 对目标平台重新执行 AB 构建，确认 SVC 资产和它依赖的材质/Shader 内容可达。
- 若使用 AB 热更加载 SVC，检查目标平台 Catalog、Manifest、稳定 key 和文件哈希。
- 在 Development Build 查看 shader 编译日志，进入每个 VFX 路径并覆盖实际质量档、关键字与材质替换组合。
- 对 Android 首次播放和更新后播放进行真机检查，记录 Unity、图形 API、GPU、驱动、URP 版本、Catalog revision 与结果。
- 不把 Editor 的 `ShaderVariantCollection.Contains` 当成 Player 构建保留或 Android 设备编译成功的证明。

当前收集和审计命令是 Editor 侧静态覆盖检查。目标设备的 Shader 编译、渲染兼容性和性能仍须单独验证。
