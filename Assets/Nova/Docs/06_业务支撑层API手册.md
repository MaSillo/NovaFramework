# Nova 业务支撑层 API 手册

本页介绍业务服务的获取方式和常用 UI 组件。启动时机见[启动与业务模块](12_启动与业务模块骨架.md)，窗口与组件的接入步骤见[UI 接入](13_UI窗口与组件接入.md)。

---

## 0. 服务获取

业务服务在启动管线中创建并通过 `IServiceRegistry` 解析。`services.autoregister` 自动创建部分服务；`business.services` 在 UI 创建后手动创建 Popup、FlowText 和 Audio 等依赖 Unity 场景对象的服务：

```csharp
using System;
using Nova.Framework.Services;

// 示例位于已拿到 GameBootstrap 的业务代码中。
var services = bootstrap.Services;
if (!services.TryResolve<IJumpService>(out var jump))
    throw new InvalidOperationException("IJumpService 尚未注册");
services.TryResolve<IPopupManager>(out var popup);
services.TryResolve<IRedDotService>(out var redDot);
services.TryResolve<IFlowTextService>(out var flowText);
services.TryResolve<ILangService>(out var lang);
services.TryResolve<IAudioService>(out var audio);
services.TryResolve<IGuideService>(out var guide);
```

以上依赖查询使用源码中的 `TryResolve<T>(out T)` 签名。检查必需服务时请验证返回值。`GameBootstrap` 直接暴露 `UI` / `Assets` / `Data` 三个高频服务，另有 `Services`。

---

## 1. 模块跳转 IJumpService

### 为什么不用字符串 key

Nova 提供 `JumpKeys` 常量供调用方复用，减少手写字符串拼错的机会。`Register` 仍接收普通 `string`，服务不会在编译期禁止调用方传入其它字符串。

### API

| 方法 | 说明 |
|---|---|
| `Register(key, handler, desc)` | 注册跳转目标 |
| `CanJump(key)` | 目标是否存在（不执行） |
| `JumpAsync(key, ctx, ct)` | 执行跳转，返回 `UniTask<bool>` |
| `Targets` | 已注册清单，供 AI / 调试面板读 |

### 用法

```csharp
// 注册
jump.Register(JumpKeys.Gift, async ctx =>
{
    var giftId = (int)ctx.Payload;
    return await OpenGiftAsync(giftId);
}, "礼包界面");

// 跳转
var ok = await jump.JumpAsync(JumpKeys.Gift, new JumpContext
{
    Payload = 1001,
    OnJumped   = () => Debug.Log("已跳转"),
    OnShown    = () => Debug.Log("界面已显示"),
    OnReturned = () => Debug.Log("已返回"),
});

if (!ok) flowText.ShowError("该功能暂未开放");
```

### 失败语义

目标不存在时返回 `false` 并记录可用目标清单：

```
ERROR|Business|jump.missing|key=MenuType.xxx|available=MenuType.Gift,MenuType.Mail
```

---

## 2. 弹窗栈 IPopupManager

### 核心语义

- 默认同屏仅一个弹窗，其余排队，可由 `AllowMultiple` 改变
- 高优先级请求在待显示队列中排到普通请求前；`Critical` 清队列并关闭当前项
- 关闭后自动弹下一个
- 窗口被任何途径关闭都会释放占位（不会卡队列）

### API

| 方法 | 说明 |
|---|---|
| `Enqueue(module, priority)` | 入队 |
| `ShowNowAsync(module, ct)` | 抢占显示 |
| `CloseCurrent()` | 关闭当前，自动弹下一个 |
| `ClearAll(reason)` | 清空全部 |
| `Current` / `Pending` / `HasPopup` | 状态查询 |

### 用法

```csharp
// 普通弹窗（排队）
popup.Enqueue("ui_reward_result");

// 高优先级插队
popup.Enqueue("ui_vip_tips", PopupPriority.High);

// 强制弹窗（断线/封号），清空队列
popup.Enqueue("ui_disconnect", PopupPriority.Critical);
```

### 优先级

| 值 | 语义 |
|---|---|
| `Normal = 0` | 排队 |
| `High = 100` | 在队列中排到待显示的普通项之前，不会关闭当前窗口 |
| `Critical = 200` | 清空待显示队列、关闭当前弹窗并显示 |

`ShowNowAsync` 走立即抢占路径，与 `Enqueue(High)` 的队列排序不同。`Pending` 仅含未显示项。

---

## 3. 红点 IRedDotService

### 传播规则

子节点亮时父节点最终状态自动亮；兄弟节点仍亮时，父节点保持亮。`Set(parent, false)` 只清除父节点自身标志，再按后代状态重算父节点，**不会**级联清除后代标志。`Clear()` 会清空整棵树。

### API

| 方法 | 说明 |
|---|---|
| `Set(path, on)` | 设置末端节点状态 |
| `IsOn(path)` | 查询（含传播影响） |
| `Bind(path, GameObject/Image)` | 绑定 UI，返回 `IDisposable` |
| `Clear()` | 清空（切账号） |
| `Snapshot()` | 整棵树快照，供 MCP 读 |

### 用法

```csharp
// 绑定（窗口 OnShow 时）
_binding = redDot.Bind(RedDotPaths.ActivitySpringShop, _shopBadge);

// 设置状态
redDot.Set(RedDotPaths.ActivitySpringShop, true);
// → activity/spring/shop 亮，activity/spring 亮，activity 亮

// 反绑定（窗口 OnDispose 时）
_binding.Dispose();
```

### 路径常量

```csharp
RedDotPaths.Activity           // "activity"
RedDotPaths.ActivitySpring     // "activity/spring"
RedDotPaths.ActivitySpringShop // "activity/spring/shop"
```

---

## 4. 飘字 IFlowTextService

### API

| 方法 | 说明 |
|---|---|
| `Show(text, style, duration)` | 显示飘字 |
| `ShowError(text)` | 红色 |
| `ShowSuccess(text)` | 绿色 |
| `Clear()` | 清空 |

### 特性

- **同文案去重**：连点不会刷屏
- **同屏上限**：默认 5 条，超出挤掉最旧

```csharp
flowText.Show("已领取");
flowText.ShowError("材料不足");
flowText.ShowSuccess("购买成功");
flowText.Show("获得金币 x100", FlowTextStyle.Reward);
```

---

## 5. 多语言 ILangService

### 多语言接入注意事项

| 问题 | 处理方式 |
|---|---|
| 国内外语言 ID 冲突（CH/ZH） | `Language` 枚举，不用 int |
| 硬编码文本 | 强制走 key |
| 占位符顺序错乱 | 命名占位符 `{name}`，不用 `%s` |
| 阿拉伯语 RTL | 暴露 `IsRightToLeft` |
| 漏翻显示空白 | 缺失时返回 key 本身 + 回落中文 |

### API

| 方法 | 说明 |
|---|---|
| `SetLanguage(lang)` | 切换，派发 `LangChanged` |
| `Get(key)` | 取文本 |
| `Get(key, args)` | 带占位符替换 |
| `FormatTime(key, utc, args)` | 带时区插值 |
| `IsRightToLeft` / `IsCjk` | 布局与字体适配 |

### 用法

```csharp
// 装载
lang.Load(Language.ChineseSimplified, new[]
{
    new KeyValuePair<string,string>("hello", "你好 {name}"),
    new KeyValuePair<string,string>("reward", "获得 {item} x{count}"),
});

// 取值
var s1 = lang.Get("hello", ("name", "Nova"));        // "你好 Nova"
var s2 = lang.Get("reward", ("item", "金币"), ("count", 100));  // "获得 金币 x100"

// 时间插值
var s3 = lang.FormatTime("time.fmt", DateTime.UtcNow);  // "开始于 2026-12-12 10:00"

// 切换语言
lang.SetLanguage(Language.English);
```

### 缺失行为

```csharp
lang.Get("no.such.key")  // 返回 "no.such.key"，并告警一次
```

返回 key 而非空串——界面能看出哪里漏翻。

---

## 6. 音频 IAudioService

### 通道

| 通道 | 语义 |
|---|---|
| `Bgm` | 背景音乐（单例，切换即替换） |
| `Sfx` | 音效（并发，带池） |
| `Voice` | 语音（单例，打断上一条） |
| `Ui` | 点击音（高频，独立音量） |

### API

```csharp
audio.PlayBgm(clip, loop: true);
audio.StopBgm();

audio.PlaySfx(clip, volumeScale: 1f);
audio.PlayUi(clickClip);
audio.PlayVoice(voiceClip);

audio.SetVolume(AudioChannel.Bgm, 0.4f);
audio.SetMute(AudioChannel.Sfx, true);
audio.StopAll();
```

### 音效池

最多 6 路 SFX 声道，按需创建。声道忙且池满时按游标抢占一个声道。

---

## 7. 引导 IGuideService

### API

| 方法 | 说明 |
|---|---|
| `Register(step)` | 注册引导 |
| `TryStartAsync(id)` | 尝试开始（前置条件不满足返回 false） |
| `IsCompleted(id)` | 是否已完成 |
| `MarkCompleted(id)` | 标记完成 |
| `ResetProgress()` | 清空记录（切账号） |

相同 `Id` 再次 `Register` 时源码会告警后忽略，既有定义不会覆盖。服务负责步骤状态与回调编排；遮罩、箭头、输入屏蔽和账号存档仍需表现层与业务层实现。

### 用法

```csharp
guide.Register(new GuideStep
{
    Id = "guide.first_battle",
    Description = "首次战斗引导",
    Forced = true,
    Skippable = true,
    Precondition = () => player.Level >= 2,
    Steps = new List<GuideSubStep>
    {
        new GuideSubStep("btn.battle", "点这里开始战斗"),
        new GuideSubStep("btn.auto", "点这里自动战斗"),
    },
});

guide.OnStepEntered = (step, index) => ShowMask(step.Steps[index]);
guide.OnFinished = (step, ok) => HideMask();

await guide.TryStartAsync("guide.first_battle");
```

---

## 8. 通用 UI 组件

### UIMessageBox

```csharp
var result = await UIMessageBox.ShowAsync(new MessageBoxArgs
{
    Title = "提示",
    Message = "确定要退出吗？",
    Buttons = MessageBoxButton.OkCancel,
}, ui);

if (result == MessageBoxResult.Ok) Quit();
```

**注意**：内部会等窗口真正可见后再等待结果，不会因 `Open` 是声明式而点不到按钮。

### UILoading（引用计数）

```csharp
UILoading.Show(ui, "加载中…");
UILoading.Show(ui, "仍在加载…");   // refCount=2
UILoading.SetProgress(0.5f);

UILoading.HideLoading();   // refCount=1，不关闭
UILoading.HideLoading();   // refCount=0，关闭
```

多层同时请求时不会提前关闭。

### UIRewardResult

```csharp
await UIRewardResult.ShowAsync(new RewardResultArgs
{
    Title = "获得奖励",
    Items = new List<RewardItem>
    {
        new RewardItem("金币", 1000),
        new RewardItem("钻石", 50),
    },
}, ui);
```

---

## 9. 虚拟列表 VirtualList

### 为什么需要

一次性展示 1000 项数据需要创建 1000 个列表项。虚拟列表只为可见区域和缓冲区创建实例，滚动时复用这些实例。实际数量取决于视口和单项尺寸。

### 用法

```csharp
var list = VirtualList.Create(parent, itemPrefab, itemHeight: 120f, spacing: 8f);

list.OnBindItem = (go, index) =>
{
    go.GetComponentInChildren<Text>().text = $"项目 {index}";
};

list.SetCount(1000);
list.Refresh();
```

### 调试

```csharp
list.Describe();
// 返回 count / instantiated / active / pooled 的当前值
```

---

## 10. 对象池 PrefabPool

与 Core 层 `ObjectPool` 分工：`ObjectPool` 池化普通 C# 对象，`PrefabPool` 池化 GameObject。

```csharp
var pool = PrefabPool.Create(parent, template, "MyPool");

var go = pool.Rent(attachTo);
pool.Return(go);
pool.ReturnAll();
```

---

## 11. 手势 TouchTrigger

```csharp
var trigger = TouchTrigger.Ensure(button.gameObject);

trigger.OnClick += () => Open();
trigger.OnLongPress += () => ShowDetail();
trigger.OnMultiClick += count => EnableDebugMode();  // 默认 2 秒内点 5 次
```

点击节流可配置，默认关闭（节流时长为 0）。长按与连点依赖 EventSystem 传入指针事件。

---

## 12. 安全区 SafeAreaAdapter

```csharp
SafeAreaAdapter.Attach(uiRootRect);
```

重复挂载会返回同一实例。请在不同分辨率和安全区下检查布局。

---

## 13. 滚动列表动画 ScrollRectAnimator

### 同一界面中的多个滚动动画

每个实例单独持有 `ScrollRect`、内容和**代际号**，源码没有全局动画锁。以下动画实例需要由调用方持有：

```csharp
var animator = ScrollRectAnimator
    .For(scrollRect)
    .Configure(delay: 0.1f, duration: 0.25f);

animator.Play();   // 重复调用会中断上一轮，不会叠加
```

`Configure` 的默认 delay 是 0.1 秒。多个列表同时播放时，为每个列表单独持有一个动画实例。

---

## 接入验证

- 在 Unity 中运行 `Nova/AI/Self-Test UI Components`，查看 Console 中的 `[UIComponentSelfTest]` 结果。
- 进入 Play 模式，确认弹窗按队列弹出，飘字正常显示，虚拟列表滚动时复用对象。
- 在目标设备上使用实际音频和指针输入测试播放、静音、长按与连点，检查安全区和多列表动画。
