# Nova 编辑器工具

## 资源依赖查看

菜单 `Nova/Resources/Dependency Explorer`。从 Project 选择资源后点“分析”，查看该资源的直接/传递依赖以及引用它的 Prefab、Scene、Material、Animator Controller、Animation、Sprite Atlas、Playable、Mask 和 ScriptableObject 资源。可筛选、定位结果、取消扫描和导出 CSV。默认只扫描 `Assets`，勾选后也扫描 `Packages`。

结果来自 Unity `AssetDatabase.GetDependencies`，工具不切换 `EditorSettings.serializationMode`、不读取 GUID 文本、不复制或修改工程资产。扫描范围限于列出的资源类型。代码里的动态路径、Addressables/AssetBundle 自定义字符串键和未导入资源无法从静态依赖图完整识别。

## UGUI Text 迁移到 TMP

菜单 `Nova/UI/UGUI Text to TMP Conversion`。在 Hierarchy 选择一个或多个 GameObject，预览本对象及子级的 Text，再明确选择 TMP 字体资产，最后点“迁移可用项”。默认会跳过目标字体及已配置 fallback 链不含的字形。取消“跳过字体缺字的 Text”允许迁移，但会保留缺字警告。

转换会在原对象下创建铺满原区域的子对象，并在子对象上添加 `TextMeshProUGUI`。工具会复制文本、字号、粗斜体、颜色、对齐、换行、垂直溢出、自动适配、行距、富文本、射线检测和 Maskable 设置。原 `Text` 组件会被禁用并保留。每批修改可用 Unity Undo 回退。

字体映射必须由操作者指定。字形检查只覆盖当前序列化文本，运行时多语言、变量替换和动态拼接文本需额外检查。自定义旧材质不会直接套到 TMP，且旧字体实际字形和 TMP 字体资产未必一致。若脚本序列化引用旧 `Text` 组件，它们仍指向被禁用的旧组件，因此必须人工迁移这些脚本引用。`Outline`、`Shadow` 和自定义网格效果会保留，但可能仍作用于旧组件。工具不转换脚本字段类型、动画绑定或 TMP 材质。

## 自测

菜单 `Nova/AI/Self-Test Editor Tools`。覆盖依赖候选过滤、依赖路径匹配、CSV 转义、UGUI 对齐/样式映射、常用 Text 属性复制、缺少字体预览以及已有 TMP 时跳过。
