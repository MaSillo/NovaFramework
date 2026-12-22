# Changelog

## 0.1.1

- 补充 GitHub 下载、首次启动、已有项目接入与构建步骤，修正菜单和图集 API 说明
- 增加可重复验证的 Item 表示例及 AssetBundle 输出目录说明
- 使用 Git 标签导出完整工程，ZIP 统一使用正斜杠目录分隔符，Windows 批处理文件使用 CRLF
- 本次修订保留 0.1.0 的运行时和编辑器实现

## 0.1.0

- 首个独立 Nova Framework 工程
- 保留 Runtime、Editor、组件、Skill、Knowledge、打表工具和通用启动场景
- 移除游戏 Demo、测试项目、演示资源和本地生成缓存
- 默认关闭 HybridCLR，支持按项目开启
- 增加 Install-Nova.ps1 安全接入脚本
