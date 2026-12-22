# Nova 接口清单

> 自动生成于 2026-12-22 03:16 UTC，**请勿手改**。
> 重新生成：菜单 `Nova → AI → Generate API Manifest`

## 统计

| 类别 | 数量 |
|---|---|
| UI 窗口 | 3 |
| 数据分片 | 0 |
| 公开接口 | 29 |
| 业务模块 | 0 |

## UI 窗口

| 模块 | 类 | 层级 | 全屏 | Prefab | 绑定控件 |
|---|---|---|---|---|---|
| `ui_loading` | `UILoading` | Top | true | `ui/common/loading` | 0 |
| `ui_message_box` | `UIMessageBox` | Top | false | `ui/common/message_box` | 0 |
| `ui_reward_result` | `UIRewardResult` | Top | true | `ui/common/reward_result` | 0 |

## 数据分片

| Key | 类 | 重置策略 | 成员 |
|---|---|---|---|

## 公开接口

| 接口 | 所属 | 说明 | 返回 | 被调用方 |
|---|---|---|---|---|
| `PlayBgm` | `AudioService` | 播放背景音乐；同一时间只有一条 BGM，再次调用会替换 | `Void` | BusinessServicesBootStep |
| `PlaySfx` | `AudioService` | 播放一次性音效；从固定大小的池里取播放器，池满时复用最早的 | `Void` | BusinessServicesBootStep |
| `SetVolume` | `AudioService` | 设置通道音量（0..1）；会被静音开关覆盖 | `Void` | BusinessServicesBootStep |
| `Show` | `FlowTextService` | 飘字提示；Deduplicate=true 时相同文案在存活期内只显示一次 | `Void` | BusinessServicesBootStep |
| `ShowError` | `FlowTextService` | 错误样式飘字；等价于 Show(text, Error) | `Void` | BusinessServicesBootStep |
| `ShowSuccess` | `FlowTextService` | 成功样式飘字；等价于 Show(text, Success) | `Void` | BusinessServicesBootStep |
| `Register` | `GuideService` | 注册一段引导（步骤序列 + 前置条件）；重复 id 会覆盖 | `Void` | — |
| `TryStartAsync` | `GuideService` | 尝试开始一段引导；返回 false 表示已完成、被 Precondition 挡住或不存在 | `UniTask`1` | — |
| `CanJump` | `JumpService` | 查询跳转目标是否已注册；用于置灰入口，避免点了没反应 | `Boolean` | — |
| `JumpAsync` | `JumpService` | 执行跳转；返回 false 表示目标未注册或处理方返回失败，不会抛异常 | `UniTask`1` | — |
| `Register` | `JumpService` | 注册一个跳转目标；key 用 JumpKeys 里的常量，description 供 AI 与调试面板理解 | `Void` | — |
| `Get` | `LangService` | 按 key 取文本；缺键时返回 key 本身而不是空串，便于发现漏翻 | `String` | — |
| `Load` | `LangService` | 批量装载某语言的文本表；同一语言重复调用会覆盖已有键 | `Void` | — |
| `SetLanguage` | `LangService` | 切换当前语言；会派发 GameEvents.LangChanged，UI 据此刷新 | `Void` | — |
| `InitializeAsync` | `NovaAssets` | 初始化资源 Provider；必须在 UpdateAsync 之后、LoadAsync 之前调用 | `UniTask` | — |
| `LoadAsync` | `NovaAssets` | 按 key 加载资源；返回的 handle 必须 Dispose，否则引用计数不归零 | `UniTask`1` | — |
| `TryRollbackToVersion` | `NovaAssets` | 回滚到已缓存的完整资源版本；失败时保持当前版本不变 | `Boolean` | — |
| `UpdateAsync` | `NovaAssets` | 检查并下载增量资源；返回结构化报告，失败时 report.Success=false | `UniTask`1` | — |
| `CloseCurrent` | `PopupManager` | 关闭当前弹窗；队列里的下一个会自动顶上 | `Void` | BusinessServicesBootStep |
| `Enqueue` | `PopupManager` | 入队一个弹窗；按优先级排序，当前弹窗关闭后自动弹下一个 | `Void` | BusinessServicesBootStep |
| `ShowNowAsync` | `PopupManager` | 立即抢占弹窗，保留排队项；未注册或已释放时返回 false | `UniTask`1` | BusinessServicesBootStep |
| `Bind` | `RedDotService` | 把红点绑定到 GameObject（整体显隐）；返回的 IDisposable 必须 Dispose 否则泄漏订阅 | `IDisposable` | — |
| `Bind` | `RedDotService` | 把红点绑定到 Image（改 enabled）；返回的 IDisposable 必须 Dispose 否则泄漏订阅 | `IDisposable` | — |
| `IsOn` | `RedDotService` | 查询红点的最终显示状态（含子节点传播结果） | `Boolean` | — |
| `Set` | `RedDotService` | 设置某路径的红点状态；父路径会按子节点自动传播 | `Void` | — |
| `Close` | `UIManager` | 声明关闭窗口意图；会走完整销毁流程，不是临时隐藏 | `Void` | UIWindowBase, UiBootStep |
| `GetSnapshot` | `UIManager` | 获取所有窗口的三层状态快照（期望/实例/可见） | `IReadOnlyList`1` | UIWindowBase, UiBootStep |
| `GetSortingSnapshots` | `UIManager` | 获取所有窗口的排序诊断快照 | `IReadOnlyList`1` | UIWindowBase, UiBootStep |
| `Open` | `UIManager` | 声明打开窗口意图；异步加载由下一帧收敛器处理，不可假设立即就绪 | `Void` | UIWindowBase, UiBootStep |

### 调用前置条件与示例

#### `AudioService.PlayBgm`

前置条件：无

```csharp
svc_AudioService.PlayBgm(null);
```

#### `AudioService.PlaySfx`

前置条件：无

```csharp
svc_AudioService.PlaySfx(null);
```

#### `AudioService.SetVolume`

前置条件：无

```csharp
svc_AudioService.SetVolume(AudioChannel.Bgm, 0f);
```

#### `FlowTextService.Show`

前置条件：无

```csharp
svc_FlowTextService.Show("example");
```

#### `FlowTextService.ShowError`

前置条件：无

```csharp
svc_FlowTextService.ShowError("example");
```

#### `FlowTextService.ShowSuccess`

前置条件：无

```csharp
svc_FlowTextService.ShowSuccess("example");
```

#### `GuideService.Register`

前置条件：
- / <summary>尝试开始一条引导。前置条件不满足返回 false。</summary>
- / <summary>前置条件（全部满足才可开始）。</summary>

```csharp
svc_GuideService.Register(null);
```

#### `GuideService.TryStartAsync`

前置条件：
- / <summary>尝试开始一条引导。前置条件不满足返回 false。</summary>
- / <summary>前置条件（全部满足才可开始）。</summary>

```csharp
await svc_GuideService.TryStartAsync("example");
```

#### `JumpService.CanJump`

前置条件：
- / 3. 支持 CanJump 前置判断，避免"点了没反应"。

```csharp
svc_JumpService.CanJump("example");
```

#### `JumpService.JumpAsync`

前置条件：
- / 3. 支持 CanJump 前置判断，避免"点了没反应"。

```csharp
await svc_JumpService.JumpAsync("example");
```

#### `JumpService.Register`

前置条件：
- / 3. 支持 CanJump 前置判断，避免"点了没反应"。

```csharp
svc_JumpService.Register("example", null);
```

#### `LangService.Get`

前置条件：无

```csharp
svc_LangService.Get("example");
```

#### `LangService.Load`

前置条件：无

```csharp
svc_LangService.Load(Language.ChineseSimplified, null);
```

#### `LangService.SetLanguage`

前置条件：无

```csharp
svc_LangService.SetLanguage(Language.ChineseSimplified);
```

#### `NovaAssets.InitializeAsync`

前置条件：
- 若需要远端更新，应先 await NovaAssets.UpdateAsync()

```csharp
await NovaAssets.InitializeAsync();
```

#### `NovaAssets.LoadAsync`

前置条件：
- 必须先 await NovaAssets.InitializeAsync() 完成

```csharp
await NovaAssets.LoadAsync("example");
```

#### `NovaAssets.TryRollbackToVersion`

前置条件：无

```csharp
NovaAssets.TryRollbackToVersion("example", null);
```

#### `NovaAssets.UpdateAsync`

前置条件：无

```csharp
await NovaAssets.UpdateAsync(null);
```

#### `PopupManager.CloseCurrent`

前置条件：无

```csharp
svc_PopupManager.CloseCurrent();
```

#### `PopupManager.Enqueue`

前置条件：无

```csharp
svc_PopupManager.Enqueue("example");
```

#### `PopupManager.ShowNowAsync`

前置条件：无

```csharp
await svc_PopupManager.ShowNowAsync("example");
```

#### `RedDotService.Bind`

前置条件：无

```csharp
svc_RedDotService.Bind("example", null);
```

#### `RedDotService.Bind`

前置条件：无

```csharp
svc_RedDotService.Bind("example", null);
```

#### `RedDotService.IsOn`

前置条件：无

```csharp
svc_RedDotService.IsOn("example");
```

#### `RedDotService.Set`

前置条件：无

```csharp
svc_RedDotService.Set("example", false);
```

#### `UIManager.Close`

前置条件：
- GameBootstrap 启动完成（IsBooted=true）后调用

```csharp
svc_UIManager.Close("example");
```

#### `UIManager.GetSnapshot`

前置条件：
- GameBootstrap 启动完成（IsBooted=true）后调用

```csharp
svc_UIManager.GetSnapshot();
```

#### `UIManager.GetSortingSnapshots`

前置条件：
- GameBootstrap 启动完成（IsBooted=true）后调用

```csharp
svc_UIManager.GetSortingSnapshots();
```

#### `UIManager.Open`

前置条件：
- GameBootstrap 启动完成（IsBooted=true）后调用

```csharp
svc_UIManager.Open("example");
```

