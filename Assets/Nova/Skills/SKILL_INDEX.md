# Nova 技能索引

请 Agent 先读本页，按任务选择相关 SKILL.md。技能通过相对路径引用源码和手册，建议保留整个工程目录结构。只复制某个技能文件到全局目录时，相关链接将无法解析。

| Skill | 适用任务 |
|---|---|
| [nova-startup](nova-startup/SKILL.md) | 配置 NovaStartup 启动场景、GameBootstrap 启动顺序和可选的起始 Prefab。 |
| [nova-application-startup](nova-application-startup/SKILL.md) | 通过 ProjectApplication 接入配置、服务、业务模块和游戏首窗，检查静态或 HybridCLR 构建。 |
| [nova-data-tools](nova-data-tools/SKILL.md) | 使用 NovaDataTool 打表，读取 CSV、Excel 和 JSON，查询 GameSchame、刷新配置或校验唯一索引。 |
| [nova-ui-mvc](nova-ui-mvc/SKILL.md) | 新增或调整 Nova 窗口，划分 Model、View 和 Presenter，处理 UIBind、窗口生命周期、层级和缓存。 |
| [nova-components](nova-components/SKILL.md) | 选择、挂载和扩展 Nova 组件，设置滚动列表、按钮、Sprite 图集、渲染排序、资源句柄和检查器。 |
| [nova-rendering](nova-rendering/SKILL.md) | 配置渲染档位、自适应质量、相机职责、运行时诊断、Mono 特效、VFX 材质与 AB 生命周期、临时后处理、可见性和环境效果，并预检渲染 AB 产物。 |
| [nova-render-budget](nova-render-budget/SKILL.md) | 配置移动端渲染预算，审计构建场景与运行时指标，正确解读透明层级和几何估算。 |
| [nova-scene-lighting](nova-scene-lighting/SKILL.md) | 检查 Reflection Probe、Light Probe、Lightmap、LOD、Occlusion Culling 和移动端灯光设置。 |
| [nova-shader-variants](nova-shader-variants/SKILL.md) | 收集和审计 VFX ShaderVariantCollection，并在资源加载阶段分帧预热 Shader 变体。 |
| [nova-vfx-orchestration](nova-vfx-orchestration/SKILL.md) | 编排 VFX 延迟、顺序和并行播放，配置 NovaVfxSequence 与 Timeline 轨道，处理取消、回调与统一释放。 |
| [nova-tween](nova-tween/SKILL.md) | 在代码或 Inspector 中编排 nTween 动画，使用 LeanTween API，处理分组、序列和自动清理。 |
| [nova-events](nova-events/SKILL.md) | 注册、派发和释放强类型事件、兼容字符串事件或局部 CEventDispatcher 事件。 |
| [nova-networking](nova-networking/SKILL.md) | 配置 Nova 网络传输、消息路由、回环测试、心跳和重连，接入项目服务端。 |
| [nova-save-store](nova-save-store/SKILL.md) | 设计和迁移版本化本地存档，处理备份恢复、账号隔离和 WebGL 保存确认。 |
| [nova-runtime-utilities](nova-runtime-utilities/SKILL.md) | 使用 Nova.Core 和 Nova.Framework 的文本、数值、时间、路径及 UI 辅助方法。 |
| [nova-editor-tools](nova-editor-tools/SKILL.md) | 查找、执行和扩展 Nova 编辑器菜单、代码生成器、资源管线、AssetBundle、构建与诊断工具。 |
| [nova-texture-validation](nova-texture-validation/SKILL.md) | 设置贴图导入校验规则，检查平台压缩、尺寸和只读验证报告。 |
| [nova-material-tools](nova-material-tools/SKILL.md) | 使用 ShaderLab 的 HideDisabledDrawer 控制材质属性显示。 |
| [nova-editor-utilities](nova-editor-utilities/SKILL.md) | 通过编辑器 ClipboardUtility 使用剪贴板。 |
| [nova-release-publishing](nova-release-publishing/SKILL.md) | 区分 Player、内置资源和 CDN 清单，接入外部签名、验签与发布归档。 |
| [nova-skill-maintenance](nova-skill-maintenance/SKILL.md) | 新增或更新 Nova Agent 技能，同步 Skill 索引、菜单目录、链接和清单。 |

## 按入口定位

- [编辑器菜单与副作用](nova-editor-tools/references/editor-menu-index.md)按菜单列出前置条件、产物与覆盖范围。
- [开发手册](../Docs/README.md)按工作流说明接入步骤。机器可读索引在 [skill-manifest.json](../Knowledge/skills/skill-manifest.json)。
- 新增 Mono 组件时，先查组件与编辑器技能，再同步对应 Inspector 用法、挂载条件、资源释放、验证步骤和本索引。更新后执行 `Nova/AI/Validate Skills`。
