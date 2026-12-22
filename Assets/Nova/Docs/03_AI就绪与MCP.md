# Nova AI 就绪层与 MCP

> 版本：v0.1
> 目标基线：**AI 不读实现代码，就能正确调用每个接口、定位每条链路、复现每个 bug。**

> **当前实现状态更新（2026-12-15）**：本篇中的完整工具矩阵、运行期 MCP、自动生成知识库和 AI 独立验收剧本属于目标设计，不应视为已经全部交付。当前实际提供的是 Editor 内 MCP 服务与有限工具集，现有工具名称及权限边界见[编辑器与诊断工具手册](16_编辑器与诊断工具.md)。Editor Play Mode UI 回归和 Trace 查询已有验证记录，但这些不证明浏览器端实际操作，也不证明 AI 可在不读实现代码的情况下完成所有业务变更。Manifest、依赖图生成、自测与工具覆盖需按该手册和当前产物分别核验。平台与测试边界见[手册首页](README.md)。

---

## 0. 先区分两个 MCP

这两个 MCP 不要混为一谈，职责完全不同：

| | Unity MCP（第三方） | Nova MCP（本框架自带） |
|---|---|---|
| 是什么 | CoplayDev/unity-mcp 等，让 AI 操作 Unity 编辑器 | 框架内置服务，让 AI 理解并驱动**游戏框架本身** |
| 能力 | 编译、读控制台、跑 Play Mode、抓场景层级 | 查模块契约、查 UI 状态、跑业务流程、读 Trace |
| 面向 | 开发期编辑器操作 | 开发期 + 运行期诊断 |
| 实现位置 | 外部包 | `Editor/Mcp/`，复用同一套 Manifest |

Nova MCP 不替代 Unity MCP。实际使用时两者并存：Unity MCP 负责"动编辑器"，Nova MCP 负责"懂框架"。

---

## 1. 四类 AI 产物

| 产物 | 生成时机 | 位置 | 消费者 | 失效检测 |
|---|---|---|---|---|
| **Interface Manifest** | 编译期（源生成器） | `Knowledge/api/` | AI 写调用代码 | CI 比对 hash |
| **Dependency & Call Graph** | 编译期（Roslyn）+ 运行期采样 | `Knowledge/graph/` | AI 做影响面分析 | CI 比对 hash |
| **Trace Model** | 运行期 | 内存环形缓冲 + 落盘 | AI 排障 | 有 traceId 即可取 |
| **Module Spec DSL** | 人工编写 + 生成器回写 | `Specs/` | AI 造模块 | 编译期校验 |

### 1.1 Interface Manifest

全量接口清单，一个 JSON 文件 + 一份人读的 Markdown。

```json
{
  "schemaVersion": "1.0",
  "generatedAt": "2026-12-09T10:00:00Z",
  "assemblyHash": "sha256:...",
  "apis": [
    {
      "id": "ui_hero_main.OpenHeroMainAsync",
      "module": "ui_hero_main",
      "signature": "UniTask<OpenResult> OpenHeroMainAsync(int heroId, CancellationToken ct = default)",
      "summary": "打开英雄主界面",
      "stability": "Stable",
      "params": [
        { "name": "heroId", "type": "int", "required": true, "constraint": ">0", "desc": "英雄唯一 id" }
      ],
      "returns": { "type": "OpenResult", "values": ["Ok", "NotFound", "Canceled"] },
      "throws": ["HeroNotFoundException"],
      "preconditions": ["hero_service 已初始化", "已登录"],
      "example": "await heroUi.OpenHeroMainAsync(1001);",
      "callers": ["ui_lobby.Btn_Hero_Click"]
    }
  ]
}
```

关键字段的意义：

- `preconditions`：**AI 最容易踩的坑**。写清"必须先做什么"，比写实现更有价值。
- `callers`：反向索引，改接口时立刻知道影响谁。
- `example`：必须可编译，CI 校验。

### 1.2 Dependency & Call Graph

两份输出：

- `deps.json`：模块级静态依赖（`{ "from": "ui_hero_main", "to": "hero_service", "kind": "service" }`）。
- `calls.dot`：类/方法级调用图，可用 Graphviz 渲染。

AI 用法：改一个接口前，先 `graph.query("who-calls", "IHeroService.GetHero")` 拿到影响面。

### 1.3 Trace Model

统一 Trace 数据结构：

```json
{
  "traceId": "b3f1...",
  "root": {
    "span": "ui.open",
    "module": "ui_hero_main",
    "start": "2026-12-09T10:00:00.120Z",
    "durationMs": 182,
    "children": [
      { "span": "asset.load", "key": "ui/hero/hero_main", "durationMs": 150, "hit": false },
      { "span": "bind.widgets", "count": 42, "durationMs": 3 },
      { "span": "init", "durationMs": 20 },
      { "span": "show", "durationMs": 9 }
    ],
    "events": [
      { "at": 151, "channel": "ui", "message": "window.loaded" }
    ]
  }
}
```

覆盖范围（必须埋点）：

| 链路 | span 名 |
|---|---|
| 启动 | `boot.*` |
| 窗口打开 | `ui.open` / `ui.close` / `ui.hide` |
| 资源加载 | `asset.load` / `asset.release` |
| 网络请求 | `net.request` / `net.response` |
| 数据提交 | `data.commit` |
| 模块跳转 | `jump` |

### 1.4 Module Spec DSL

用一份 JSON 描述一个新模块，AI 可直接产出骨架：

```json
{
  "module": "ui_hero_awaken",
  "displayName": "英雄觉醒",
  "layer": "Module",
  "fullScreen": false,
  "prefab": "ui/hero/hero_awaken",
  "binds": [
    { "field": "_title", "path": "bg/title", "type": "Text" },
    { "field": "_confirm", "path": "bg/confirm", "type": "Button", "event": "OnConfirmClick" }
  ],
  "deps": ["hero_service"],
  "events": { "in": ["OnHeroAwakened"], "out": ["OnAwakenConfirm"] },
  "apis": [
    { "name": "OpenAsync", "params": [{ "name": "heroId", "type": "int" }] }
  ]
}
```

生成器 `spec2code` 产出：窗口类、`[UIBind]` 字段、模块清单、契约文档。

---

## 2. Nova MCP 工具清单

Server 名：`nova`。运行于编辑器（开发期）或真机远程（诊断期）。

### 2.1 认知类（只读）

| 工具 | 入参 | 出参 | 用途 |
|---|---|---|---|
| `nova.list_modules` | `filter?` | 模块数组（name/displayName/layer/deps） | 摸清项目结构 |
| `nova.describe_api` | `apiId` 或 `module`+`name` | 完整契约（含 example/preconditions） | 正确调用 |
| `nova.search_api` | `keyword` | 匹配接口列表 | 找功能入口 |
| `nova.list_events` | `module?` | 事件定义与订阅关系 | 理解通信 |
| `nova.graph_who_calls` | `symbol` | 调用者列表 | 影响面分析 |
| `nova.graph_deps` | `module` | 依赖树（含循环检测结果） | 分层校验 |
| `nova.list_configs` | `keyword?` | 配置表与字段 | 查数值来源 |
| `nova.describe_config` | `table` | 字段定义 + 示例行 | 正确读表 |

### 2.2 状态类（只读，运行期）

| 工具 | 入参 | 出参 | 用途 |
|---|---|---|---|
| `nova.ui_stack` | — | 当前所有窗口三层状态（desired/instance/visible） | 排查"窗口没出来" |
| `nova.ui_describe` | `module` | 单窗口详情（状态机位置、层级、排序、资源句柄） | 排查单窗口 |
| `nova.data_query` | `part`, `path` | 数据值 | 查玩家数据 |
| `nova.net_pending` | — | 在途请求列表（seq/id/耗时） | 排查卡请求 |
| `nova.net_log` | `tail=200` | 最近消息记录 | 排查协议问题 |
| `nova.trace_tail` | `traceId` 或 `n` | 最近/指定链路树 | 排障核心 |

### 2.3 操作类（写入，需显式开关）

默认关闭，需在设置中开启 `mcp.allowMutating`。

| 工具 | 入参 | 出参 | 用途 |
|---|---|---|---|
| `nova.open_ui` | `module`, `args` | `OpenResult` | 驱动框架开窗口 |
| `nova.close_ui` | `module` | `void` | 驱动关闭 |
| `nova.run_flow` | `flowName`, `args` | 步骤结果 | 跑预置业务链路（登录→进主城→开背包） |
| `nova.reload_module` | `module` | `void` | 热重载单模块 |
| `nova.export_manifest` | — | 路径 | 重出 AI 产物 |

### 2.4 生成类（写入 `Specs/`，不写业务代码）

| 工具 | 入参 | 出参 |
|---|---|---|
| `nova.spec2code` | spec JSON 或路径 | 生成文件列表 |
| `nova.generate_bind` | `module` | 重新生成绑定代码 |
| `nova.validate_change` | patch 文本 | 规则违规清单（NV 编号） |

---

## 3. 落地流水线

```
 开发者写代码
      │
      ▼
 ┌─────────────┐   源生成器    ┌──────────────┐
 │ [GameApi]   │ ────────────▶ │ Manifest JSON│
 │ [UIBind]    │               └──────┬───────┘
 │ [GameModule]│                      │
 └─────────────┘                      ▼
      │                        ┌──────────────┐
      │  Roslyn                │ Knowledge/   │──▶ AI 读
      ├───────────────────────▶│ graph/ api/  │
      │                        └──────────────┘
      ▼
  运行期 Trace ──▶ 环形缓冲 ──▶ nova.trace_tail ──▶ AI 排障
```

关键约束：**`Knowledge/` 全自动生成，禁止手改。** 手写文档必然漂移，漂移的文档比没有文档更危险。

---

## 4. AI 使用剧本（验收用）

### 剧本 A：新增一个弹窗

1. AI 调 `nova.search_api("弹窗")` → 拿到 `ui_common` 的弹窗服务契约。
2. AI 按契约写 spec → `nova.spec2code`。
3. 编译 → 自动出 `manifest.json`。
4. AI 调 `nova.open_ui` 验证。
5. AI 调 `nova.trace_tail(1)` 看打开链路耗时。

**通过标准**：AI 全程未读任何实现代码，未人工纠正。

### 剧本 B：修一个「窗口不显示」的 bug

1. AI 调 `nova.ui_stack` → 发现 `desired=Open`、`instance=null`、`visible=false`。
2. 说明卡在加载阶段 → 调 `nova.trace_tail` 看 `ui.open` span。
3. 发现 `asset.load` 耗时 30s 未返回 → 定位资源路径错误。
4. AI 读 `manifest.prefab` 与配置，给出修复。

**通过标准**：AI 在 3 步内定位到根因。

### 剧本 C：评估一次接口改动的影响面

1. AI 调 `nova.graph_who_calls("IHeroService.GetHero")`。
2. 输出调用者清单 + 所属模块。
3. AI 判断哪些是 `Stable` 契约，是否需升版本。

**通过标准**：输出与人工排查结果一致。

---

## 5. 分阶段落地

| 阶段 | 产物 | 依赖 |
|---|---|---|
| M1 | `TraceScope` + 结构化日志 + `[GameApi]` 特性定义 | L1 内核 |
| M2 | `ApiManifestGenerator`（先只导签名与注释） | 源生成器框架 |
| M3 | `nova.list_modules` / `describe_api` / `search_api` | Manifest 可用 |
| M9 | 全量工具 + `spec2code` + `validate_change` | UI 框架稳定 |
| M10 | 剧本 A/B/C 全通过 | 全部 |

> 提前埋点原则：`[GameApi]`、`TraceScope`、结构化日志的钩子必须在 M1 就位。M9 只做"导出 + 服务 + 生成器"三件事，不改业务代码。

---

## 6. 反模式（做了等于白做）

| 反模式 | 后果 |
|---|---|
| 手写接口文档 | 三个月后与代码不一致，AI 被误导 |
| Manifest 只导签名不导 `preconditions` | AI 会调对方法但用错顺序 |
| Trace 只在根节点埋 | 拿不到耗时分解，排障无用 |
| 日志用字符串拼接 | AI 无法聚合与过滤 |
| MCP 全开写权限 | 误操作破坏运行态 |
| 事件用字符串 | AI 无法做静态分析 |
