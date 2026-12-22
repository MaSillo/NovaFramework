---
name: nova-application-startup
description: 通过 ProjectApplication 接入配置、服务、业务模块和游戏首窗，检查静态或 HybridCLR 构建。
metadata:
  short-description: Wire NovaStartup to an offline game
---

# 接入业务应用

先读[统一启动场景](../../Docs/20_统一启动场景使用说明.md)，检查场景是否使用 `ApplicationMode.Builtin`。默认入口由 `Nova.Hotfix` 中的 `HotfixEntry.Run` 创建 [ProjectApplication](../../Runtime/Business/ProjectApplication.cs)。运行层只依赖 `INovaApplication`，业务代码放入 `Nova.Business`，避免 `Nova.Framework` 对业务程序集的反向引用。

1. `LoadConfig` 在玩家数据初始化后、UI 之前执行。保留 `GameSchame.Init()` 的返回值检查，应用对必需数据执行单独校验。表结构和索引见[打表技能](../nova-data-tools/SKILL.md)。
2. `Register` 从传入的 `IServiceRegistry` 获取 `UIManager`、`IModuleManager` 等共享对象，注册业务服务、窗口工厂和模块。使用 `[GameModule]` 仍需显式注册工厂。将可释放服务登记到容器中。
3. `Open` 在模块启动后执行。用已注册的模块键打开首窗，或在此调用游戏逻辑。空白首窗不需要额外创建 Canvas。若另配启动 Prefab，要明确何时关闭，避免两层入口同时拦截输入。
4. `Dispose` 清除静态配置绑定和应用持有的订阅。验证退出、重进和重复加载场景。

## 构建检查

默认使用静态程序集。先在 `NovaStartup` 检查 `GameBootstrap.LastResult`、控制台、业务模块状态及首窗交互，再对实际目标运行 [Player 构建](../nova-editor-tools/SKILL.md)。只有项目启用了 HybridCLR 时才按其约定准备目标平台的热更 DLL 和 AOT 元数据。核对发布清单与实际产物，勿沿用其他平台的 DLL。
