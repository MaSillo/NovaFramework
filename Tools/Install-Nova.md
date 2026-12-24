# 将 Nova 安装到已有 Unity 工程

Install-Nova.ps1 用于把 Nova 框架接入已有 Unity 项目。目标 Unity 必须已经关闭。脚本默认只做 dry-run 预检，只有显式加上 -Apply 才会写入。

面向新用户的完整流程见工程根目录 快速接入.md。

## 预检

    .\Tools\Install-Nova.ps1 -ProjectPath 'D:\Games\MyGame'

## 执行安装

    .\Tools\Install-Nova.ps1 -ProjectPath 'D:\Games\MyGame' -Apply

## 可选本地包

    .\Tools\Install-Nova.ps1 -ProjectPath 'D:\Games\MyGame' -Apply -IncludeMcp
    .\Tools\Install-Nova.ps1 -ProjectPath 'D:\Games\MyGame' -Apply -IncludeHybridClr

UniTask 是 Nova Runtime 的必需本地包，安装时自动复制并加入 manifest。安装器也会补齐 UGUI、TextMeshPro、Newtonsoft JSON 和 Unity Test Framework 依赖。Nova 随包提供 EditMode 测试，因此 Test Framework 在接入时加入。目标项目已有同名包时保留其版本。MCP 和 HybridCLR 只有显式开关才接入。

## 复制内容

- Assets/Nova
- Assets/Resources/Nova*（配置表和语言表）
- Assets/Plugins/WebGL/NovaPersistentData.jslib
- Tools
- ThirdParty
- Packages/com.cysharp.unitask
- 可选 Packages/com.coplaydev.unity-mcp
- 可选 Packages/com.code-philosophy.hybridclr

## 安全边界

- 不覆盖 ProjectSettings
- 不覆盖 Assets/Nova 以外的现有 Assets
- 不删除或升级目标已有包
- 不修改 Build Settings 场景列表
- 不复制 Library、Temp、Builds、ServerData、csproj 或 sln
- 同路径文件内容不一致时默认停止。确认备份后才使用 -Force
- Unity 检查生成的 Assets/Nova/Knowledge 清单会保留，不会阻止后续重复安装

## 安装后

1. 打开 Unity 并等待脚本重新导入。
2. 手动把 Assets/Nova/Scenes/NovaStartup.unity 加入 Build Settings，或在自己的首场景挂上 GameBootstrap。
3. 按 Assets/Nova/Docs、Assets/Nova/Skills 和 README 配置业务入口、数据表、AB 与资源模式。
4. 如果启用 HybridCLR，执行对应的 GenerateAll 和 CompileDll 流程。
5. 检查目标工程的 URP、UGUI、TextMeshPro、Newtonsoft JSON 和 asmdef 版本。脚本不会覆盖项目设置，也不会自动解决包版本冲突。

Nova 的启动场景只使用 Unity 内置 Camera、Light 和 GameBootstrap。已有项目可以继续使用 Built-in、URP 或其他兼容设置。旧发布包若在启动场景中出现 URP 丢失脚本，请移除场景中两个 URP Additional Data 组件后再检查。

