---
name: nova-skill-maintenance
description: 新增或更新 Nova Agent 技能，同步 Skill 索引、菜单目录、链接和清单。
---

# 维护 Nova 技能

1. 在[索引](../SKILL_INDEX.md)检索同类任务。新增组件优先扩展 [nova-components](../nova-components/SKILL.md)，补全挂载路径、依赖、常用字段、生命周期与最小验证方式。新增菜单同时维护[菜单表](../nova-editor-tools/references/editor-menu-index.md)的输入、输出和覆盖风险。
2. 独立任务使用 `Assets/Nova/Skills/<skill-name>/SKILL.md`，开头为 `---` 围起的 YAML。单行 `name` 与目录名完全一致，单行 `description` 写明使用场景。文件夹名称使用小写字母、数字与短横线。
3. 在 `SKILL_INDEX.md` 增加相对链接。检查引用的手册、工具和源码随工程存在。以对应的程序集、`MenuItem` 和实际输出为准，区分预装功能、可选依赖和项目自行开发部分。
4. 导入 Unity 后执行 `Nova/AI/Validate Skills`。查看控制台错误数、技能数与 `Knowledge/skills/skill-manifest.json`，确认名称、路径、描述和源文件 SHA-256 已刷新。校验失败不会覆盖上一次成功清单。摘要用于版本识别。
5. 若修改运行时 API 或调用关系，同步执行 `Nova/AI/Generate API Manifest` 与 `Nova/AI/Generate Call Graph`。连同对应 `.meta` 一起提交。另行检查引用手册与菜单表中的链接，自动校验仅扫描各技能的主文件。
