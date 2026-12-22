# Nova WMFlow 子集

此目录提供一个不依赖第三方库的 WMFlow 可视化流程子集。它复用 Nova 已有的八层依赖检查、资源校验、AssetBundle 构建和 PlayerBuilder 构建入口。

## 编辑器入口

- `Nova/AI/WMFlow Subset` 打开流程窗口
- `Nova/AI/Self-Test WMFlow Subset` 运行独立自测

窗口支持新建、打开、保存和另存 JSON 流程，插入或删除节点，显示执行顺序和输出目录，并在执行前弹出确认对话框。

## 当前节点

- `Layers` 调用 `NovaLayerDependencyValidator`
- `Assets` 调用 Nova 的 AssetBundle 构建器
- `ValidateAssets` 调用 `AssetValidator` 并生成资源检查报告
- `Bundles` 调用 `AssetBundleBuilder`
- `Build` 调用平台对应的 `PlayerBuilder`

流程是单后继链。校验会拒绝重复操作、环路、不可达节点、缺失开始或结束节点，以及不在末尾的打包操作。保存和加载前都会执行同一套校验。

## 支持范围

这是一个可运行的编辑器流程子集，专注于资源校验、AssetBundle 构建和 Player 构建。它不包含具体游戏业务节点或外部版本控制集成。业务节点应在 Nova 的资源、服务或业务层提供明确适配后再加入，避免编辑器直接依赖业务类型。

## 安全边界

“预览”只解析并显示流程，不写入工程。执行操作需要显式确认。流程 JSON 仅接受有限节点数量和合法节点链，目标平台由当前 Unity Build Settings 决定。
