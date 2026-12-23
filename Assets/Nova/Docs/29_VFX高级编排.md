# VFX 高级编排

`VfxOrchestrator` 为应用层提供延迟、串行、并行、回调、取消和批量停止。所有实例仍由共享 `IVfxService` 加载和播放，材质、后处理、逐场景对象池以及 AB 资源引用继续使用原来的 `VfxHandle` 生命周期。

`NovaVfxSequence` 提供可挂载的 Inspector 序列，并暴露 `Play()` 和 `Stop()` 供按钮 UnityEvent 与 Animator Animation Event 调用。安装 Timeline 1.7.x 时，`Nova.Rendering.Timeline` 可选程序集还提供 `NovaVfxTimelineTrack` 与 `NovaVfxTimelineClip`，用于在运行时从绑定的 `NovaVfxSequence` 启停单段 VFX。编辑器预览不会加载或播放资源。

## 所有权和时间

- 每个窗口、技能或业务功能可创建自己的 `VfxOrchestrator`。功能退出时调用 `Dispose()`。编排器只会停止自己启动的句柄，保留共享 `IVfxService`。
- `StopAll()` 会取消当前延迟和加载请求，停止当前编排器启动的全部特效，之后可以继续发起新的播放。`Dispose()` 完成清理并拒绝新请求。
- 句柄自然结束或由业务提前释放后，会自动从编排器的 `ActiveCount` 中移除。
- `DelayBefore`、延迟播放和 `Duration` 使用游戏缩放时间。通用启动场景已经每帧调用 `IVfxService.Tick(Time.deltaTime)`。自行创建共享服务的应用需要集中驱动一次 Tick。
- `Duration` 是最大播放时间，正值会转为 `VfxPlayOptions.Timeout`。两个值同时为正时采用较小值。粒子提前结束时会提前回收。
- `Duration` 为 0 时使用选项超时或粒子自然完成。循环粒子、无粒子、暂停或 `SetEffectActive(false)` 保留的效果可能持续等待，应设置正超时并保证拥有者可以停止。
- 延迟播放返回后，以及 `autoDispose=false` 的并行播放返回后，传入的取消令牌结束对该次调用的控制。后续停止由返回的句柄、`StopAll()` 或编排器 `Dispose()` 负责。

## 请求数据

`VfxPlayRequest` 是代码创建的不可变请求，包含资源 key、初始世界坐标、旋转、父节点、播放选项和最大时长。`VfxSequenceStep` 也是代码对象，包含一个请求、前置延迟、开始回调和完成回调。Inspector 配置使用 `NovaVfxSequence` 的 `VfxSequenceCue`。

~~~csharp
using Nova.Framework.Rendering;
using UnityEngine;

var vfx = bootstrap.Services.Resolve<IVfxService>();
var effects = new VfxOrchestrator(vfx);
const string pulse = "Assets/Nova/Examples/Rendering/Vfx/NovaVfxPulse.prefab";

// At 会在此处采样 anchor 的世界位姿，并将特效挂到 anchor。
var request = VfxPlayRequest.At(pulse, anchor, duration: 1.2f);
var handle = await effects.PlayDelayedAsync(request, delay: 0.2f, ct: cancellationToken);

// 窗口关闭或技能中断时执行。
effects.Dispose();
~~~

请求中的世界位姿在构造时确定。延迟期间父节点移动后，需要精确的新坐标时，应在实际播放前创建请求，或在开始回调中设置句柄的本地坐标。父节点被销毁、离开所属场景或场景卸载时，底层 VFX 服务会取消或释放对应播放。

## 串行播放

每一步按前置延迟、播放、开始回调、等待结束、完成回调的顺序执行。一步完成后释放其句柄，随后开始下一步。开始回调可以设置材质参数、挂载临时后处理或主动停止播放。

~~~csharp
await effects.PlaySequenceAsync(new[]
{
    new VfxSequenceStep(
        VfxPlayRequest.At(pulse, anchor, duration: 1f),
        onStarted: h => h.SetSortingOrder(120),
        onCompleted: h => Debug.Log("第一段完成")),
    new VfxSequenceStep(
        VfxPlayRequest.At(pulse, anchor, duration: 1f),
        delayBefore: 0.15f,
        onStarted: h => h.SetLocalPosition(Vector3.up * 0.5f)),
}, onFailed: error => Debug.LogException(error), ct: cancellationToken);
~~~

完成回调中的句柄通常已由底层服务回池，`Instance` 可能为空。需要修改实例的操作应放在开始回调。`onFailed` 接收加载、参数或用户回调异常，异常仍会向调用方传播。取消以 `OperationCanceledException` 传播，并跳过 `onFailed` 和未完成步骤的完成回调。发生错误或取消时会释放当前步骤，不继续后续步骤。

## 并行播放

~~~csharp
var handles = await effects.PlayParallelAsync(new[]
{
    VfxPlayRequest.At(pulse, leftAnchor, duration: 1f),
    VfxPlayRequest.At(pulse, rightAnchor, duration: 1.4f),
}, autoDispose: false, ct: cancellationToken);

// 所有资源均已加载并启动后返回。可以单独提前结束某一个。
handles[0].Dispose();
effects.StopAll();

// 等待所有特效结束并统一释放。返回数组中的句柄已结束。
await effects.PlayParallelAsync(new[]
{
    VfxPlayRequest.At(pulse, leftAnchor, duration: 1f),
    VfxPlayRequest.At(pulse, rightAnchor, duration: 1.4f),
}, autoDispose: true, ct: cancellationToken);
~~~

并行调用中某个加载失败，会取消同批未完成的加载并释放已启动的句柄。忽略取消的资源提供器即使稍后返回结果，也会在播放前释放其资源租约。`autoDispose=true` 的取消令牌覆盖加载和等待结束两个阶段。

## Inspector 序列组件

1. 在窗口、角色、技能挂点或场景对象添加 **Nova / Rendering / VFX Sequence**。
2. 指定共享 `GameBootstrap`。留空时组件会查找当前工程中的启动对象，并等待启动成功。
3. 在 `Steps` 增加元素，填写 `Asset Key`、可选 `Anchor`、局部坐标、局部欧拉角、前置延迟、最大时长和播放选项。
4. 需要随对象启用时播放，勾选 `Play On Enable`。也可以由 UnityEvent 或 Animator Animation Event 调用 `Play()`。
5. `On Step Started` 接收当前实例，`On Completed` 在整个序列成功完成时触发。业务取消和异常不会触发 `On Completed`。
6. 禁用组件、禁用对象、销毁对象或调用 `Stop()`，都会取消当前请求并释放活动播放。再次 `PlayAsync()` 会先停止前一次序列。

未填写 `Anchor` 时使用组件所在 Transform。组件固定本次步骤列表的成员关系，每一步开始枚举时读取对应元素配置并采样世界位姿，随后执行该步前置延迟。运行中修改元素字段可能影响尚未枚举的步骤，建议在停止状态编辑。若挂点在延迟期间移动，可在 `StepStarted` 中按业务需要调整创建实例的 localPosition。

应用没有使用通用启动场景时，注入同一个共享服务。

~~~csharp
sequence.Initialize(sharedVfxService);
sequence.Steps.Add(new VfxSequenceCue
{
    AssetKey = pulse,
    Anchor = anchor,
    LocalPosition = Vector3.zero,
    DelayBefore = 0.2f,
    Duration = 1f,
});
sequence.StepStarted += instance => Debug.Log(instance.name);
await sequence.PlayAsync(cancellationToken);
~~~

组件不会自行调用 Tick 或销毁注入的服务。外部应用继续由集中更新点驱动 `IVfxService`。
## Timeline 对接

`Assets/Nova/Runtime/Optional/Timeline/Nova.Rendering.Timeline.asmdef` 通过 `versionDefines` 只在 `com.unity.timeline` 1.7.x 存在时编译，并保持对 `Nova.Framework` 的可选依赖。工程移除 Timeline 包时，Nova.Framework 和其他渲染组件仍可独立编译。

1. 在场景对象添加 `NovaVfxSequence` 并注入或引用通用启动场景的共享 VFX 服务。
2. 在 Timeline 中添加 **Nova VFX Track**，把该对象绑定到轨道。
3. 添加 **Nova VFX Clip**，填写稳定资源 key、可选 Anchor、本地坐标、旋转、时长和播放选项。
4. 运行时进入片段会调用序列组件的统一 `PlayCue` 路径，退出片段、暂停、跳转、循环或 Graph Stop 会调用 `Stop`。播放和 AB 资源所有权仍由 `VfxOrchestrator`、`VfxService` 与 `VfxHandle` 管理。
5. Timeline 预览、拖动时间线和编辑器 Graph 创建不会调用资源加载。`Application.isPlaying` 为 false 时只创建 Playable 数据，不启动 VFX。

Timeline clip 使用单段、不可混合的 `ClipCaps.None`。同一轨道重叠片段按当前输入权重最高的片段选择，切换时先停止旧片段再启动新片段。多段需要明确延迟、顺序和完成回调时继续使用 `NovaVfxSequence` 或代码 `VfxOrchestrator`。Timeline 不会自行 Tick VFX 服务。

## 示例与 AB

先执行 `Nova/Rendering/Create VFX Sample Assets`，再执行 `Nova/Rendering/Create VFX Sequence Sample`。第二个菜单通过独立预览场景生成 `Assets/Nova/Examples/Rendering/Vfx/NovaVfxSequenceLauncher.prefab`，包含两段错位的 Pulse 特效，第二段有 0.2 秒前置延迟。这两个生成菜单会更新其固定路径下的示例资源。

将序列 prefab 放入含有通用启动对象的业务场景，启用后会按顺序播放。示例生成不会保存或重置当前场景。序列 prefab 是应用侧挂载点，实际特效 prefab、材质和贴图继续使用 VFX 示例的 AB 分组。序列中保存的是字符串 key，AB 构建无法依赖此字符串自动收集资源，应确保这些 key 已纳入 AB 规则与 Catalog。

运行时通过同一 `IVfxService` 解析资源 key，因此继续支持 revision 感知的 prefab 池、旧特效继续播放以及新播放获取更新资源。编排层没有增加下载器、第二套对象池或 AB 卸载入口。热更包应同时包含需要更新的 prefab、材质、贴图和 Shader 依赖，资源管理验收见 [渲染服务接入与验证](27_渲染服务接入与验证.md)。

## 验证范围

`VfxOrchestratorEditModeTests` 覆盖参数校验、延迟、串行回调顺序、并行等待、回调失败、取消、批量停止后重用、晚到加载释放、超时上限、自然回收登记、MonoScript 绑定、组件禁用和共享服务保留。

`VfxTimelineEditModeTests` 验证 Timeline 轨道绑定与编辑器 Graph 创建。PlayMode 测试 `Nova.Framework.Tests.VfxTimelinePlayModeTests.TimelineClipStartsVfxAndReleasesItWhenTheClipEnds` 使用实际 `PlayableDirector` 验证进入片段后加载并启动 VFX，退出片段后停止播放、回收对象并释放资源租约。跳转、循环和 Graph Stop 仍需通过实际 Timeline 场景验证。

Android APK 构建、真机画面、GPU 开销和 CDN 热更需要各自的实际验收，不能由编排测试推断。

## 源文件

- `Assets/Nova/Runtime/Framework/Rendering/VfxOrchestrator.cs`
- `Assets/Nova/Runtime/Framework/Rendering/NovaVfxSequence.cs`
- `Assets/Nova/Editor/Build/VfxOrchestrationSampleBuilder.cs`
- `Assets/Nova/Tests/Editor/VfxOrchestratorEditModeTests.cs`
- `Assets/Nova/Runtime/Optional/Timeline/Nova.Rendering.Timeline.asmdef`
- `Assets/Nova/Runtime/Optional/Timeline/NovaVfxTimelineTrack.cs`
- `Assets/Nova/Tests/Editor/VfxTimelineEditModeTests.cs`
- `Assets/Nova/Tests/PlayMode/Rendering/VfxTimelinePlayModeTests.cs`
- [nova-vfx-orchestration Skill](../Skills/nova-vfx-orchestration/SKILL.md)
