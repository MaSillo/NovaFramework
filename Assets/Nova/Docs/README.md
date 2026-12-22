# Nova Framework 文档

Nova 是一个 Unity 2022.3 LTS 代码框架，包含 Runtime、Editor 工具、可选资源管线、通用启动场景、配置打表和 AI Skill 库。该发布工程不包含游戏 Demo、美术测试素材、测试项目或构建缓存。

## 快速入口

- [现状与快速开始](11_框架现状与快速开始.md)
- [启动与业务模块](12_启动与业务模块骨架.md)
- [UI 窗口与组件](13_UI窗口与组件接入.md)
- [资源与构建](14_资源接入与构建验收.md)
- [网络接入](15_网络与业务服务接入.md)
- [编辑器工具](16_编辑器与诊断工具.md)
- [统一启动场景](20_统一启动场景使用说明.md)
- [打表与读取](24_配置表打表与读取.md)
- [发布清单](22_发布清单签名与归档契约.md)
- [版本化存档](23_版本化存档.md)

## 目录边界

Assets/Nova/Runtime 是运行时代码，Assets/Nova/Editor 是编辑器工具，Assets/Nova/Skills 是随包分发的 Agent 指引，Assets/Nova/Knowledge 是生成的 API、调用图和 Skill 清单。项目根目录 Tools 放置打表和发布辅助工具。首次导入由 Unity 生成 Library，它不应提交到 Git。

## 首次使用

1. 用 Unity Hub 打开工程，选择 2022.3.62f3c1 或兼容的 2022.3 LTS。
2. 等待 Package Manager 和程序集导入完成。默认工程使用静态程序集，HybridCLR 只有在项目明确启用时才需要配置。
3. 打开 Assets/Nova/Scenes/NovaStartup.unity，在 Inspector 中设置应用模式、网络模式、数据加载和可选启动 Prefab。
4. 在业务程序集实现 INovaApplication，由 Nova.Hotfix.HotfixEntry 创建。设置 GameBootstrap._startupWindow 前先在 Register 注册窗口工厂。
5. 需要配置时编辑 Tools/NovaDataTool/Source/AppSetting.csv，运行 Tools/NovaDataTool/打表.bat，等待 Unity 刷新后调用 GameSchame.AppSetting_0(1)。
6. 运行 Nova/AI/Validate Skills，再按目标平台运行构建菜单。结果必须与实际 Editor、Player、设备和 CDN 验收分别记录。

## 发布前检查

删除或忽略 Library、Logs、Temp、Builds、ServerData、UserSettings、obj 以及 IDE 生成物。不要把私钥、服务器凭据或远程发布地址提交到仓库。对于静态构建，确认发布清单中的热更状态为不需要。对于 HybridCLR 或 AssetBundle 构建，确认目标平台和版本目录一致。
