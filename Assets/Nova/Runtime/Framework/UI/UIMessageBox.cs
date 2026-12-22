using System;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>消息框按钮类型。</summary>
    public enum MessageBoxButton
    {
        Ok = 0,
        OkCancel = 1,
        YesNo = 2,
        CloseOnly = 3,
    }

    /// <summary>消息框结果。</summary>
    public enum MessageBoxResult
    {
        None = 0,
        Ok = 1,
        Cancel = 2,
        Yes = 3,
        No = 4,
        Closed = 5,
    }

    public sealed class MessageBoxArgs
    {
        public string Title = "提示";
        public string Message = "";
        public MessageBoxButton Buttons = MessageBoxButton.Ok;
        public string OkText = "确定";
        public string CancelText = "取消";
    }

    /// <summary>
    /// 通用消息框。窗口内容由代码创建，无需预制体。
    ///
    /// 通过 MessageBoxArgs 指定标题、正文和按钮。
    /// 调用 ShowAsync 等待结果，已有消息框等待响应时返回 None。
    /// </summary>
    [UIWindow("ui_message_box")]
    public sealed class UIMessageBox : UIWindowBase
    {
        private static UniTaskCompletionSource<MessageBoxResult> _pending;
        private static MessageBoxArgs _args;

        private Text _titleText;
        private Text _messageText;
        private Text _okLabel;
        private Text _cancelLabel;
        private Button _okBtn;
        private Button _cancelBtn;
        private MessageBoxResult _result = MessageBoxResult.None;

        public override UILayer Layer => UILayer.Top;
        public override bool IsFullScreen => false;
        public override bool IsCached => true;

        protected override string PrefabPath => "ui/common/message_box";
        protected override bool UsesPrefab => false;

        // ── 静态入口 ─────────────────────────────────────────

        /// <summary>弹一个消息框并等待结果。</summary>
        public static async UniTask<MessageBoxResult> ShowAsync(MessageBoxArgs args, UIManager ui)
        {
            if (ui == null) return MessageBoxResult.None;

            // 避免重复弹窗：已有等待者时直接返回
            if (_pending != null)
            {
                NovaLog.Warn(LogChannel.Ui, "message_box.already_open");
                return MessageBoxResult.None;
            }

            _args = args ?? new MessageBoxArgs();
            _pending = new UniTaskCompletionSource<MessageBoxResult>();

            ui.Open("ui_message_box");

            // Open 只是声明意图，真正加载在下一帧收敛；必须等窗口可见后再往下走，
            // 否则调用方拿不到按钮，也无法判断"已打开"。
            for (var i = 0; i < 60 && !ui.IsActuallyVisible("ui_message_box"); i++)
                await UniTask.Yield();

            if (!ui.IsActuallyVisible("ui_message_box"))
            {
                NovaLog.Error(LogChannel.Ui, "message_box.open_timeout");
                _pending = null;
                _args = null;
                return MessageBoxResult.None;
            }

            // 等结果，带超时保护。
            //
            // 为什么必须超时：如果按钮回调没触发（窗口被外部销毁、按钮绑定失败等），
            // await _pending.Task 会永久挂起，调用方的业务逻辑永远卡住——
            // 模态框卡死会冻结整个游戏流程。
            var result = await AwaitWithTimeoutAsync(_pending, ResultTimeoutSeconds);

            _pending = null;
            _args = null;

            ui.Close("ui_message_box");

            // 等收敛器真正销毁，避免调用方紧接着判断 IsAlive 时还是 true
            for (var i = 0; i < 10 && ui.IsAlive("ui_message_box"); i++)
                await UniTask.Yield();

            return result;
        }

        /// <summary>等待结果的最长时间（秒）。超时返回 Closed，避免永久挂起。</summary>
        public static float ResultTimeoutSeconds { get; set; } = 30f;

        /// <summary>带超时的等待。</summary>
        private static async UniTask<MessageBoxResult> AwaitWithTimeoutAsync(
            UniTaskCompletionSource<MessageBoxResult> pending, float timeoutSeconds)
        {
            if (timeoutSeconds <= 0f) return await pending.Task;

            var elapsed = 0f;

            while (elapsed < timeoutSeconds)
            {
                // 用短间隔轮询而非 CancellationToken：
                // UniTaskCompletionSource 的取消语义在旧版本 UniTask 上不一致，
                // 轮询更简单可靠。
                if (pending.Task.Status == UniTaskStatus.Succeeded)
                    return await pending.Task;

                await UniTask.Yield();
                elapsed += UnityEngine.Time.unscaledDeltaTime;

                // Editor 暂停时 unscaledDeltaTime 可能为 0，用帧数兜底
                if (elapsed <= 0f && UnityEngine.Time.frameCount % 600 == 0) break;
            }

            NovaLog.Error(LogChannel.Ui, "message_box.result_timeout",
                new[]
                {
                    new LogField("timeoutSeconds", timeoutSeconds),
                    new LogField("status", pending.Task.Status.ToString()),
                });

            return MessageBoxResult.Closed;
        }

        private static void Complete(MessageBoxResult result)
        {
            var pending = _pending;
            _pending = null;

            pending?.TrySetResult(result);
        }

        // ── 构建 ─────────────────────────────────────────────

        protected override void OnBuildRoot(GameObject root)
        {
            var bg = root.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.58f);
            bg.raycastTarget = true;

            var panelGo = new GameObject("Panel", typeof(RectTransform), typeof(Image));
            panelGo.transform.SetParent(root.transform, false);
            var panelRect = panelGo.GetComponent<RectTransform>();
            panelRect.anchorMin = new Vector2(0.5f, 0.5f);
            panelRect.anchorMax = new Vector2(0.5f, 0.5f);
            panelRect.pivot = new Vector2(0.5f, 0.5f);
            panelRect.anchoredPosition = Vector2.zero;
            panelRect.sizeDelta = new Vector2(760f, 460f);
            panelGo.GetComponent<Image>().color = new Color(0.10f, 0.12f, 0.17f, 0.98f);

            var font = LoadFont();
            var args = _args ?? new MessageBoxArgs();

            _titleText = MakeText(panelGo.transform, "Title", args.Title,
                new Vector2(0f, 170f), new Vector2(700f, 56f), 34, font, TextAnchor.MiddleCenter);

            _messageText = MakeText(panelGo.transform, "Message", args.Message,
                new Vector2(0f, 20f), new Vector2(680f, 180f), 26, font, TextAnchor.MiddleCenter);

            var okPos = new Vector2(0f, -160f);
            var cancelPos = new Vector2(0f, -160f);

            switch (args.Buttons)
            {
                case MessageBoxButton.OkCancel:
                case MessageBoxButton.YesNo:
                    okPos = new Vector2(160f, -160f);
                    cancelPos = new Vector2(-160f, -160f);
                    break;
            }

            _okBtn = MakeButton(panelGo.transform, "BtnOk",
                args.Buttons == MessageBoxButton.YesNo ? "是" : args.OkText,
                okPos, new Color(0.20f, 0.50f, 0.86f), font, out _okLabel);
            _okBtn.onClick.AddListener(() => { _result = MessageBoxResult.Ok; Complete(MessageBoxResult.Ok); });

            if (args.Buttons == MessageBoxButton.OkCancel || args.Buttons == MessageBoxButton.YesNo)
            {
                _cancelBtn = MakeButton(panelGo.transform, "BtnCancel",
                    args.Buttons == MessageBoxButton.YesNo ? "否" : args.CancelText,
                    cancelPos, new Color(0.26f, 0.29f, 0.36f), font, out _cancelLabel);
                _cancelBtn.onClick.AddListener(() => { _result = MessageBoxResult.Cancel; Complete(MessageBoxResult.Cancel); });
            }
        }

        protected override void OnRootParented()
        {
            var rect = Root != null ? Root.GetComponent<RectTransform>() : null;
            if (rect == null) return;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            rect.localScale = Vector3.one;
        }

        protected override void OnDispose()
        {
            // 窗口被外部关闭（非按钮点击）时，也要唤醒等待者，否则 await 永久挂起。
            if (_result == MessageBoxResult.None && _pending != null)
            {
                NovaLog.Info(LogChannel.Ui, "message_box.closed_externally");
                Complete(MessageBoxResult.Closed);
            }
        }

        // ── 视图工具（后续组件复用） ─────────────────────────

        internal static Text MakeText(Transform parent, string name, string content,
            Vector2 pos, Vector2 size, int fontSize, Font font, TextAnchor anchor)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);

            var rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = size;
            rt.anchoredPosition = pos;

            var text = go.GetComponent<Text>();
            text.text = content;
            text.font = font;
            text.fontSize = fontSize;
            text.alignment = anchor;
            text.color = Color.white;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;

            return text;
        }

        internal static Button MakeButton(Transform parent, string name, string label,
            Vector2 pos, Color color, Font font, out Text labelText)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);

            var rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(220f, 76f);
            rt.anchoredPosition = pos;

            var image = go.GetComponent<Image>();
            image.color = color;

            var button = go.GetComponent<Button>();
            button.targetGraphic = image;

            labelText = MakeText(go.transform, "Label", label,
                Vector2.zero, new Vector2(200f, 60f), 28, font, TextAnchor.MiddleCenter);

            var labelRt = labelText.rectTransform;
            labelRt.anchorMin = Vector2.zero;
            labelRt.anchorMax = Vector2.one;
            labelRt.offsetMin = Vector2.zero;
            labelRt.offsetMax = Vector2.zero;

            return button;
        }

        internal static Font LoadFont()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font != null) return font;

            return Resources.GetBuiltinResource<Font>("Arial.ttf");
        }
    }
}
