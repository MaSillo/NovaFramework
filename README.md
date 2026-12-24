# Nova Framework

**Unity 2022.3.62f3c1 · C# · 21 个 AI Skill · MIT**

[下载完整工程](https://github.com/MaSillo/NovaFramework/releases/latest) · [快速接入](快速接入.md) · [日常操作](操作文档.md) · [开发手册](Assets/Nova/Docs/README.md) · [能力状态](Assets/Nova/Docs/30_框架能力状态与验收路线.md) · [Skill 索引](Assets/Nova/Skills/SKILL_INDEX.md)

Nova Framework 是一套面向 Unity 开发者和 AI Agent 的游戏开发框架。你可以从一个能离线启动的空工程开始，接入自己的界面、玩法和资源。框架提供启动流程、可挂载的 Mono 组件、窗口管理、事件、动画、配置表、AssetBundle 和构建工具。工程不包含游戏 Demo。

例如，新增背包界面时，可以先用打表工具生成物品配置，再用滚动列表显示物品，用事件刷新数量，最后用窗口自测检查重复打开和关闭。随包 Skill 给出每一步可用的 API、编辑器菜单和验收方法。

## 第一次运行

1. 在 [Releases](https://github.com/MaSillo/NovaFramework/releases) 下载 `NovaFramework-<版本>.zip` 并解压，或执行 `git clone https://github.com/MaSillo/NovaFramework.git`。
2. 用 Unity Hub 打开包含 `Assets`、`Packages`、`ProjectSettings` 的目录。首次打开请联网，等待包解析与编译完成。
3. 双击 [NovaStartup.unity](Assets/Nova/Scenes/NovaStartup.unity)，在非播放状态运行 `Nova/AI/Check Project and Refresh Knowledge`。
4. 在 Console 确认 `[NovaProjectCheck] PASS` 后点击 Play。确认日志中有 `boot.complete`，Hierarchy 出现 `[UIRoot]`。默认没有业务首窗，画面空白属于预期行为。

已有 Unity 工程请看[安装脚本说明](Tools/Install-Nova.md)。当前版本以完整工程发布，暂不支持通过 UPM 的 Git URL 一步安装。

只想接入运行时代码时，可[导出本地 UPM 预览包](Assets/Nova/Docs/33_运行时包与迁移.md)。如需复现验证，可按[Android 资源更新验收](Assets/Nova/Docs/31_Android资源更新验收.md)、[TCP 重连联调](Assets/Nova/Docs/32_网络协议合同与本地联调.md)和[发布清单与灰度计划](Assets/Nova/Docs/22_发布清单签名与归档契约.md)分别操作。

## 核心能力

### 运行时

- 分层程序集和清晰的 Core、Components、Framework、Business、Hotfix 结构
- 统一启动场景和可配置启动流程
- 事件注册、触发、销毁和生命周期管理
- UI 窗口管理、窗口层级、Sorting Order 和窗口重排
- UI/MVC 基础结构与窗口生命周期
- 常用 UI Mono 组件，包括滚动列表、分页、输入、拖拽、状态切换和视图绑定
- `nTween` 动画封装，支持常用 LeanTween 风格 API、序列、并行组、取消和自动销毁
- Sprite Switcher、图集资源引用和运行时图集加载
- 语言资源加载和本地化基础流程
- 本地存档、启动服务和可扩展业务应用入口
- AssetBundle 路径解析、清单加载、缓存、更新、卸载和平台兼容处理
- Windows、Android、WebGL 相关的构建基础代码

### 编辑器

- Nova 工程检查和 Knowledge 刷新
- Skill 合约检查和 Skill 索引
- UI 绑定代码生成和界面规格生成
- Sprite 图集资源创建、校验和访问
- 纹理导入规则、资源验证、未使用资源检查
- AssetBundle 规则、切分、清单和自检
- Windows 构建入口
- API 清单和调用图生成
- 启动场景创建和打开
- 可选 Unity MCP 工具集成

### 数据驱动

- CSV、XLS 和 XLSX 配置表输入
- C# 打表工具
- 重复打表覆盖生成文件
- 主键唯一性检查
- `GameSchame` 兼容 API 与 `GameScheme` 共用同一份数据
- JSON 运行时读取
- 生成代码和配置清单

### AI Skill 库

Skill 文件位于 `Assets/Nova/Skills`，索引位于 `Assets/Nova/Skills/SKILL_INDEX.md`。Skill 约束了目录、API、生命周期、编辑器菜单、验证步骤和报告格式，适合交给新的 AI Agent 直接使用。

## 环境要求

- Unity `2022.3.62f3c1`
- Unity Hub
- Windows 配置表工具需要 .NET Framework 4.x
- Git 用于克隆和更新仓库
- 首次导入需要 Unity Package Manager 解析工程依赖

MCP 和 HybridCLR 是可选能力。项目默认使用静态程序集，启用 HybridCLR 后需要按目标平台生成对应数据和 DLL。

## 接入已有 Unity 工程

备份目标项目并关闭目标 Unity 编辑器。在 PowerShell 中按实际目录替换下方路径。第一条安装命令只做预检，确认没有冲突后再执行带 `-Apply` 的命令。

```powershell
cd D:\Games\NovaFramework
.\Tools\Install-Nova.ps1 -ProjectPath 'D:\Games\MyGame'
.\Tools\Install-Nova.ps1 -ProjectPath 'D:\Games\MyGame' -Apply
```

安装脚本会复制 `Assets/Nova`、`Assets/Resources/Nova`、WebGL 持久化插件、配置表工具、第三方许可证和 UniTask 本地包，并补齐 UGUI、TextMeshPro、Newtonsoft JSON 与 Unity Test Framework 依赖。它会保留目标项目已有的 `ProjectSettings` 和包版本，并检查 Unity 锁文件、文件冲突和未声明的同名本地包。

MCP 和 HybridCLR 可按需启用。

```powershell
.\Tools\Install-Nova.ps1 -ProjectPath 'D:\Games\MyGame' -Apply -IncludeMcp
.\Tools\Install-Nova.ps1 -ProjectPath 'D:\Games\MyGame' -Apply -IncludeHybridClr
```

接入完成后，把 `Assets/Nova/Scenes/NovaStartup.unity` 加入 Build Settings 并设为第一场景。

## Unity Package Manager 状态

当前发布形态采用完整 Unity 工程结构。运行时代码位于 `Assets/Nova`，仓库根目录和 `Assets/Nova` 都没有独立的 UPM `package.json`。

因此当前版本不支持直接把完整仓库写成 Unity Package Manager Git URL，并自动获得启动场景、配置表工具、项目资源和 ProjectSettings。需要接入已有工程时，请使用 `Install-Nova.ps1`。

## 统一启动场景

启动入口位于 `Assets/Nova/Scenes/NovaStartup.unity`。启动流程负责初始化 `GameBootstrap`、资源模式、网络模式、语言资源、配置表、UI 根节点、应用入口和可选启动界面。

完整工程已将该场景设为 Build Settings 的首场景。业务入口 [ProjectApplication.cs](Assets/Nova/Runtime/Business/ProjectApplication.cs) 实现 `INovaApplication`。

| 阶段 | 需要接入的内容 |
| --- | --- |
| `LoadConfig` | 初始化生成的配置表，向服务容器注册 `IGameScheme` |
| `Register` | 注册项目服务、模块、窗口工厂与窗口关系 |
| `Open` | 根据 `GameBootstrap` 的 `Startup Window` 打开已注册的首窗，留空时不打开 |
| `Dispose` | 释放项目持有的资源并清理配置 |

要先显示一张启动页，可以选择 `StartupScreenSource.ScenePrefab` 并拖入本地 Prefab。通过资源键加载的方案见[启动场景说明](Assets/Nova/Docs/20_统一启动场景使用说明.md)。

## 配置表

默认输入目录是 `Tools/NovaDataTool/Source`。Windows 下双击 `Tools/NovaDataTool/打表.bat`。生成代码位于 `Assets/Nova/Runtime/Business/Generated/ConfigTables`，运行时 JSON 位于 `Assets/Resources/Nova/ConfigTables`。

重复打表会覆盖同名输出。默认对 `AppSetting` 执行唯一性检查。统一启动场景已在 `LoadConfig` 中调用 `GameSchame.Init()`。把以下两行放入 `ProjectApplication.Register`，进入 Play 后应看到 `appName = NovaFramework`。

```csharp
var row = GameSchame.AppSetting_0(1);
if (row != null) UnityEngine.Debug.Log($"{row.name} = {row.value}");
```

## UI、事件和 nTween

建议按 [MVC 使用说明](Assets/Nova/Docs/19_UI框架使用说明与MVC分层.md) 划分窗口职责。Model 保存数据，View 负责组件和显示，Controller 或 Presenter 协调输入、事件和业务逻辑。窗口管理器负责层级排序、重排和关闭回收。导航历史由业务侧维护。

事件库提供注册、取消注册、触发和生命周期销毁。窗口关闭或对象销毁时要取消监听。

`nTween` 位于 Nova 组件层之上，用于统一动画写法和销毁规则，支持序列、并行组、延迟、回调、取消、目标对象绑定和窗口关闭时的自动清理。

查看[组件选型与挂载](Assets/Nova/Skills/nova-components/SKILL.md)、[事件示例](Assets/Nova/Skills/nova-events/SKILL.md)和 [nTween 示例](Assets/Nova/Skills/nova-tween/SKILL.md)。

## AssetBundle 和资源

常用流程是配置 Bundle 规则、执行资源校验、生成图集和资源索引、构建 AssetBundle 清单、检查 StreamingAssets 和缓存目录，然后在目标平台测试加载、更新和卸载。

运行时资源模式由 `GameBootstrap` 配置，可以使用内置资源、缓存资源或更新资源。

## 常用编辑器菜单

| 菜单 | 用途 |
| --- | --- |
| `Nova/Startup/Open or Create Startup Scene` | 打开或创建统一启动场景 |
| `Nova/AI/Check Project and Refresh Knowledge` | 工程检查并刷新 Knowledge |
| `Nova/AI/Validate Skills` | 检查 Skill 合约和索引 |
| `Nova/AI/Generate API Manifest` | 生成 API 清单 |
| `Nova/AI/Generate Call Graph` | 生成调用图 |
| `Nova/Build/Windows (Development)` | 构建 Windows 开发版 |
| `Nova/Resources/Create Sprite Atlas Asset` | 创建可拖入图片的 Sprite 引用集合 |
| `Nova/AssetBundle` | 构建随包资源或版本化分包 |
| `Nova/UI/Generate UIBind Code` | 生成 UI 绑定代码 |

更多菜单及其写入范围见[编辑器菜单索引](Assets/Nova/Skills/nova-editor-tools/references/editor-menu-index.md)。

## Skill 使用方式

给新的 AI Agent 的第一条提示词可以使用以下内容。

```text
这是一个 Nova Unity 工程。先读取 Assets/Nova/Skills/SKILL_INDEX.md，
再按任务读取对应 SKILL.md 和 Assets/Nova/Docs。修改前运行
Nova/AI/Check Project and Refresh Knowledge，修改后再次运行并报告结果。
先遵守现有 asmdef、目录、生命周期和资源路径约束，再添加代码。
```

## 构建

运行 `Nova/Build/Windows (Development)` 或调用 `Nova.Editor.Build.PlayerBuilder.BuildWindows()`，输出为 `Builds/Windows/NovaStartup.exe`。静态程序集模式默认不需要 HybridCLR。启用资源包、WebGL、Android 或 HybridCLR 时，需要按对应 Skill 完成平台验证。

## 目录说明

```text
Assets/Nova/Runtime       运行时代码和 Mono 组件
Assets/Nova/Editor        编辑器工具和构建工具
Assets/Nova/Scenes        统一启动场景
Assets/Nova/Config        框架配置
Assets/Nova/Docs          中文操作文档
Assets/Nova/Skills        AI Skill 库
Assets/Nova/Knowledge     API、调用图和 Skill 清单
Tools/NovaDataTool        配置表工具
Packages                  UniTask、MCP、HybridCLR 本地包
ThirdParty                第三方许可和说明
```

## 常见问题

- 画面空白时先检查 `boot.complete`，再检查 `ProjectApplication.Register` 注册的窗口键是否与 `Startup Window` 一致。
- 配置缺失：重新运行 `Tools/NovaDataTool/打表.bat`，确认 JSON 已生成。
- 文件冲突：先备份目标文件，确认版本后再使用 `-Force`，不要覆盖整个 `ProjectSettings`。
- UPM Git URL 无法安装：当前版本使用完整 Unity 工程发布，请下载完整工程或使用 `Install-Nova.ps1`。
- 离线无法打开：准备 Unity Editor、平台模块、许可证和 `Packages/manifest.json` 中依赖包的本地缓存或镜像。

## 文档索引

- [快速接入](快速接入.md)
- [发布与接入矩阵](发布与接入矩阵.md)
- [日常操作文档](操作文档.md)
- [Skill 索引](Assets/Nova/Skills/SKILL_INDEX.md)
- [Nova 文档索引](Assets/Nova/Docs/README.md)
- [第三方许可](THIRD_PARTY_NOTICES.md)

## 许可证

Nova 自有代码使用根目录的 MIT License。第三方组件和 Unity 包请查看 `ThirdParty`、`Assets/Nova/ThirdPartyNotices` 和各包目录中的许可证文件。
