---
name: nova-startup
description: 配置 NovaStartup 启动场景、GameBootstrap 启动顺序和可选的起始 Prefab。
metadata:
  short-description: Configure Nova startup scenes and boot flow
---

# 配置 Nova 启动场景

用 `Nova/Startup/Open or Create Startup Scene` 打开 [NovaStartup](../../Scenes/NovaStartup.unity)。先核对 Inspector 的序列化值，再按[启动说明](../../Docs/20_统一启动场景使用说明.md)修改相关项。

- `GameBootstrap` 管理启动管线、服务容器、帧回调、低内存通知和退出清理。`UIRoot` 在运行时创建层级和 EventSystem。不要在同一场景重复挂载。
- 使用 `ApplicationMode.Builtin` 时，[应用入口](../nova-application-startup/SKILL.md)在 `LoadConfig`、`Register`、`Open` 三步接入业务。`None` 适用于不需要应用工厂的场景。
- `StartupScreenSource.ScenePrefab` 可直接拖入本地 Prefab，不需要资源包。`AssetKey` 使用 Catalog 中的资源键，先构建匹配平台的包并启用资源服务。检查挂载层、异步取消和资源句柄释放。关闭时可调用 `GameBootstrap.CloseStartupScreen()`。
- `_startupWindow` 是已注册的窗口键。配置普通窗口和启动 Prefab 时，分别检查显示顺序和输入遮挡。无配置时不应依赖任何首窗。
- `NetworkMode.Disabled` 可离线运行。项目通过 `INetworkSessionProtocol` 接入登录和心跳。`DataBootStep` 提供 [ISaveStore](../../Docs/23_版本化存档.md)。
- 新增 `IBootStep` 时依据依赖选择 `BootStage`。阶段内遵循注册顺序。必要依赖失败才终止启动，可选资源失败应有诊断并释放已申请的句柄。
- 启动前或执行中取消时，`BootPipeline.RunAsync` 会抛出 `OperationCanceledException`。检查 `boot.canceled` 和清理逻辑。重试应使用新的启动实例与服务容器，回归 `ApplicationLifecycleOrderingTests`。

分别检查空配置、直接 Prefab、资源键加载失败和关闭后的资源回收。编辑器播放和目标平台 Player 的结果分开记录。
