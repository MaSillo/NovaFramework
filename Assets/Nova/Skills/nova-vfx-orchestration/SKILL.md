---
name: nova-vfx-orchestration
description: 使用共享 VFX 服务编排延迟、串行和并行特效，配置 Inspector 序列、动画事件和 Timeline 轨道，处理取消回收并验证 AB 资源归属。
---

# Nova VFX Orchestration

用于技能、UI、角色或场景中的多段特效播放。单个特效、材质替换、后处理或资源版本管理参见 [nova-rendering](../nova-rendering/SKILL.md)。完整 API 和示例参见 [VFX 高级编排](../../Docs/29_VFX高级编排.md)。

## 选择入口

- 代码层使用 `VfxOrchestrator`、`VfxPlayRequest` 和 `VfxSequenceStep`。
- Inspector 配置使用 `NovaVfxSequence` 和 `VfxSequenceCue`，组件菜单为 `Nova/Rendering/VFX Sequence`。
- 按钮 UnityEvent 与 Animator Animation Event 可以调用组件的无参 `Play()`、`Stop()`。
- Timeline 1.7.x 可选程序集 `Nova.Rendering.Timeline` 提供 `NovaVfxTimelineTrack` 与 `NovaVfxTimelineClip`。在运行时用绑定的 `NovaVfxSequence` 启停单段效果，编辑器预览、拖动和 Graph 创建只创建 Playable，不加载资源。Timeline 移除时不影响 Nova.Framework。
- 生成可挂载示例时，先执行 `Nova/Rendering/Create VFX Sample Assets`，再执行 `Nova/Rendering/Create VFX Sequence Sample`。菜单会更新其固定示例路径下的资源。

## 维持所有权

从通用启动容器取得同一个 `IVfxService`。为窗口或技能创建自己的 `VfxOrchestrator`，在拥有者退出时 Dispose。编排器保留共享服务，由 `GameBootstrap` 每帧调用一次 `Tick(Time.deltaTime)`。独立应用通过 `NovaVfxSequence.Initialize(sharedVfxService)` 注入并集中驱动 Tick。

- `PlayDelayedAsync` 在播放启动后返回句柄，调用者负责其后续停止或释放。
- `PlaySequenceAsync` 每步等待底层播放结束，执行完成回调并释放句柄，然后进入下一步。
- `PlayParallelAsync(autoDispose: false)` 在全部加载启动后返回句柄数组，由拥有者释放。
- `PlayParallelAsync(autoDispose: true)` 等待全部播放结束并释放，返回数组中的句柄已经结束。
- `StopAll()` 取消当前延迟与加载，停止本编排器启动的全部句柄，随后允许重新播放。
- `Dispose()` 完成清理并拒绝新调用，组件禁用或销毁会自动完成清理。

保留失败批次的取消与晚到结果释放逻辑。`UniTask` 只消费一次，避免在 `WhenAll` 失败后重新对其内部任务调用 GetResult。自然回池会通过句柄拥有的 Registration 移除 ActiveCount 登记。

## 时间与回调

为循环或非粒子效果设置正 `Duration` 或选项 `Timeout`，并保留拥有者停止路径。两个时长同时为正时使用较小值。粒子可以提前自然完成。延迟和超时遵循游戏时间缩放，暂停时可能持续等待。

`VfxPlayRequest` 在构造时采样初始世界位姿。`VfxPlayRequest.At` 同时设置父节点。需要在移动挂点延迟后保持局部位置时，在开始回调中重新设置 localPosition。`NovaVfxSequence` 固定步骤列表成员，每步枚举时读取该元素配置并采样世界位姿，随后等待该步前置延迟。运行期间修改元素字段可能影响后续步骤。

开始回调收到已创建的活动句柄，可以设置材质属性或 `PushPostFx`。完成回调中底层播放通常已回池，Instance 可能为空。取消抛出 `OperationCanceledException`，跳过未完成步骤的完成回调及 onFailed。其他异常调用 onFailed 并继续向上抛出，当前句柄会释放。

Timeline 轨道按当前输入权重最高的 Clip 选择，片段切换、暂停、跳转、循环和 Graph Stop 都先调用旧序列的 Stop。Timeline Clip 使用 `ClipCaps.None`，不提供混合。需要多段有明确顺序或完成回调时用 `NovaVfxSequence` 或 `VfxOrchestrator`。Timeline 不会自行驱动 `IVfxService.Tick`。

延迟播放返回后，以及 `autoDispose=false` 的并行调用返回后，调用取消令牌的控制范围已结束。后续停止应操作句柄或编排器。序列和 `autoDispose=true` 并行调用的令牌持续覆盖等待结束阶段。

## 配置和 AB

资源 key 必须能由共享 `IAssetService` 解析。序列保存字符串 key，AB 构建无法通过字符串自动收集 prefab。将各 key 及其材质、贴图、Shader 依赖纳入 AB 规则和生成 Catalog，然后运行 `Nova/Rendering/Audit Rendering Build Assets`。

使用现有 VFX 服务和 revision 感知的池管理新旧资源。避免在编排器或 Mono 中增加下载器、额外对象池、直接 AssetBundle.Load 调用或独立全局 VFX 服务。临时材质及后处理交给该播放的 VfxHandle 管理。

## 验证

1. 等待 Unity 编译结束并检查 Console。
2. 在安全的验证环境运行 `Nova.Framework.Tests.VfxOrchestratorEditModeTests`，检查顺序、并发失败、取消、晚到加载、自然回池、组件禁用及资源释放。当前场景未保存时，使用独立验证工程运行测试，避免 TestRunner 场景切换影响用户工作。
3. Timeline 包存在时运行 `Nova.Framework.Tests.VfxTimelineEditModeTests`，检查轨道绑定、Playable 创建和 `Application.isPlaying=false` 时不加载资源。再运行 `Nova.Framework.Tests.VfxTimelinePlayModeTests.TimelineClipStartsVfxAndReleasesItWhenTheClipEnds`，验证实际 `PlayableDirector` 进入片段时启动 VFX、退出时回收对象并释放资源租约。该自动化用例未覆盖跳转、循环和 Graph Stop，这些路径仍要用实际 `PlayableDirector` 单独验证。
4. 生成序列示例并检查 prefab 中的 NovaVfxSequence MonoScript、两条 Steps 和 Pulse key。示例生成使用 preview scene，不保存当前场景。
5. 更新 [SKILL_INDEX.md](../SKILL_INDEX.md) 与文档索引，再运行 `Nova/AI/Validate Skills`、API Manifest 和 Call Graph 生成。
6. Android 构建、设备画面、性能以及两版本 CDN 热更分别记录实际结果。编辑器编排测试只能证明其覆盖的逻辑。
