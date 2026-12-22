# Nova Framework

Nova Framework 是一套面向 Unity 和 AI 协作开发的通用代码框架。它提供运行时基础设施、Mono 挂载组件、UI/MVC、窗口管理、事件、Tween、配置表、资源与 AssetBundle、编辑器工具、统一启动场景和 Skill 知识库。

Nova 的目标是让 AI 可以在明确的目录、API、生命周期和验证规则下持续开发 Unity 游戏。框架负责重复性基础设施，业务项目只需要补充业务模块、界面、配置和资源。

## 核心能力

### 运行时

- 分层程序集和清晰的 Core、Components、Framework、Business、Hotfix 结构
- 统一启动场景和可配置启动流程
- 事件注册、触发、销毁和生命周期管理
- UI 窗口栈、窗口层级、Sorting Order 和窗口重排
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

- CSV 配置表输入
- C# 打表工具
- 重复打表覆盖生成文件
- 主键唯一性检查
- `GameSchame` 兼容 API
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

## 直接使用完整工程

这是当前覆盖功能最完整的使用方式。

1. 从 GitHub Release 下载 ZIP，或克隆仓库。
2. 用 Unity Hub 打开同时包含 `Assets`、`Packages` 和 `ProjectSettings` 的工程根目录。
3. 等待 Unity 完成首次导入和 Package Manager 解析。
4. 打开 `Assets/Nova/Scenes/NovaStartup.unity`。
5. 确认场景中的 `GameBootstrap` 配置。
6. 运行 `Nova/AI/Check Project and Refresh Knowledge`。
7. 把 `NovaStartup.unity` 设置为 Build Settings 的第一场景。
8. 进入 Play Mode 验证启动日志和配置加载。

默认启动场景是单机离线入口。没有注册首窗时看到空场景属于正常情况。业务项目需要在 `Assets/Nova/Runtime/Business/ProjectApplication.cs` 中注册业务服务、窗口和首窗。

## 接入已有 Unity 工程

在目标 Unity 编辑器关闭时执行。脚本默认只做预检。

```powershell
cd D:\Games\NovaFramework
.\Tools\Install-Nova.ps1 -ProjectPath 'D:\Games\MyGame'
.\Tools\Install-Nova.ps1 -ProjectPath 'D:\Games\MyGame' -Apply
```

安装脚本会复制 `Assets/Nova`、`Assets/Resources/Nova`、WebGL 持久化插件、配置表工具、第三方许可证和 UniTask 本地包。它会保留目标项目已有的 `ProjectSettings` 和包版本，并检查 Unity 锁文件、文件冲突和未声明的同名本地包。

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

业务侧实现 `INovaApplication`，通常在 `ProjectApplication.Register` 注册模块，在 `ProjectApplication.Open` 打开首窗。

## 配置表

默认输入目录是 `Tools/NovaDataTool/Source`。Windows 下双击 `Tools/NovaDataTool/打表.bat`。生成代码位于 `Assets/Nova/Runtime/Business/Generated/ConfigTables`，运行时 JSON 位于 `Assets/Resources/Nova/ConfigTables`。

重复打表会覆盖同名输出。唯一索引表出现重复主键时，工具会报告错误并停止生成。

```csharp
using Nova.Generated.Config;

if (!GameSchame.Init())
    throw new System.Exception("配置初始化失败");

var row = GameSchame.AppSetting_0(1);
UnityEngine.Debug.Log(row.value);
```

## UI、事件和 nTween

Nova 的窗口代码建议使用 MVC 分层。Model 保存数据和状态，View 负责 Mono 组件和显示，Controller 负责输入、事件和业务协调。窗口管理器负责窗口栈、层级排序、遮罩、重排和关闭回收。

事件库提供注册、取消注册、触发和生命周期销毁。窗口关闭或对象销毁时要取消监听。

`nTween` 位于 Nova 组件层之上，用于统一动画写法和销毁规则，支持序列、并行组、延迟、回调、取消、目标对象绑定和窗口关闭时的自动清理。

详细内容位于 `Assets/Nova/Skills/nova-events`、`Assets/Nova/Skills/nova-tween` 和 `Assets/Nova/Docs`。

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
| `Nova/Build/Windows` | 执行 Windows 构建 |
| `Nova/Build` | 资源、图集、AssetBundle 和验证工具 |
| `Nova/UI` | UI 绑定、滚动列表和窗口相关工具 |

完整菜单索引位于 `Assets/Nova/Skills/nova-editor-tools/references/editor-menu-index.md`。

## Skill 使用方式

给新的 AI Agent 的第一条提示词可以使用以下内容。

```text
这是一个 Nova Unity 工程。先读取 Assets/Nova/Skills/SKILL_INDEX.md，
再按任务读取对应 SKILL.md 和 Assets/Nova/Docs。修改前运行
Nova/AI/Check Project and Refresh Knowledge，修改后再次运行并报告结果。
先遵守现有 asmdef、目录、生命周期和资源路径约束，再添加代码。
```

## 构建

Windows 构建菜单是 `Nova/Build/Windows`，也可以调用 `Nova.Editor.Build.PlayerBuilder.BuildWindows()`。静态程序集模式默认不需要 HybridCLR。启用资源包、WebGL、Android 或 HybridCLR 时，需要按对应 Skill 完成平台验证。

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

- 画面空白：默认启动场景没有业务首窗，在 `ProjectApplication.Open` 注册首窗。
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
