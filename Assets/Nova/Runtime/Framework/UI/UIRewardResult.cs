using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>奖励条目。</summary>
    public readonly struct RewardItem
    {
        public RewardItem(string name, int count, string iconKey = null)
        {
            Name = name;
            Count = count;
            IconKey = iconKey;
        }

        public readonly string Name;
        public readonly int Count;
        public readonly string IconKey;
    }

    public sealed class RewardResultArgs
    {
        public string Title = "获得奖励";
        public List<RewardItem> Items = new List<RewardItem>();
        public string OkText = "确定";
    }

    /// <summary>
    /// 奖励结算界面。窗口内容由代码创建，无需预制体。
    ///
    /// 按 RewardResultArgs.Items 的顺序展示奖励名称和数量。
    /// 网格每行最多显示四项，每行单独居中。
    /// </summary>
    [UIWindow("ui_reward_result")]
    public sealed class UIRewardResult : UIWindowBase
    {
        private static UniTaskCompletionSource<bool> _pending;
        private static RewardResultArgs _args;
        private static UIManager _ui;

        private readonly List<GameObject> _slots = new List<GameObject>();

        public override UILayer Layer => UILayer.Top;
        public override bool IsFullScreen => true;
        public override bool IsCached => true;

        protected override string PrefabPath => "ui/common/reward_result";
        protected override bool UsesPrefab => false;

        // ── 静态入口 ─────────────────────────────────────────

        public static async UniTask<bool> ShowAsync(RewardResultArgs args, UIManager ui)
        {
            if (ui == null) return false;

            if (_pending != null)
            {
                NovaLog.Warn(LogChannel.Ui, "reward_result.already_open");
                return false;
            }

            _args = args ?? new RewardResultArgs();
            _ui = ui;
            _pending = new UniTaskCompletionSource<bool>();

            ui.Open("ui_reward_result");

            // 同 message box：Open 是声明意图，要等窗口真正可见。
            for (var i = 0; i < 60 && !ui.IsActuallyVisible("ui_reward_result"); i++)
                await UniTask.Yield();

            if (!ui.IsActuallyVisible("ui_reward_result"))
            {
                NovaLog.Error(LogChannel.Ui, "reward_result.open_timeout");
                _pending = null;
                _args = null;
                _ui = null;
                return false;
            }

            // 带超时的等待：没人点"确定"时不能永久挂起。
            // 用轮询而非取消令牌，理由同 UIMessageBox。
            var rewardTimeout = 0f;
            const float RewardTimeoutSeconds = 30f;

            while (rewardTimeout < RewardTimeoutSeconds)
            {
                if (_pending.Task.Status == UniTaskStatus.Succeeded) break;

                await UniTask.Yield();
                rewardTimeout += UnityEngine.Time.unscaledDeltaTime;
            }

            if (_pending != null && _pending.Task.Status != UniTaskStatus.Succeeded)
            {
                NovaLog.Error(LogChannel.Ui, "reward_result.result_timeout",
                    new[] { new LogField("timeoutSeconds", RewardTimeoutSeconds) });
            }

            _pending = null;
            _args = null;

            ui.Close("ui_reward_result");

            for (var i = 0; i < 10 && ui.IsAlive("ui_reward_result"); i++)
                await UniTask.Yield();

            _ui = null;

            return true;
        }

        private static void Complete()
        {
            var pending = _pending;
            _pending = null;
            pending?.TrySetResult(true);
        }

        // ── 构建 ─────────────────────────────────────────────

        protected override void OnBuildRoot(GameObject root)
        {
            var rt = root.GetComponent<RectTransform>();
            if (rt == null) rt = root.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var bg = root.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.82f);

            var font = UIMessageBox.LoadFont();
            var args = _args ?? new RewardResultArgs();

            UIMessageBox.MakeText(root.transform, "Title", args.Title,
                new Vector2(0f, 300f), new Vector2(800f, 70f), 42, font, TextAnchor.MiddleCenter);

            BuildGrid(root.transform, args.Items, font);

            UIMessageBox.MakeButton(root.transform, "BtnOk", args.OkText,
                new Vector2(0f, -330f), new Color(0.20f, 0.50f, 0.86f), font, out _)
                .onClick.AddListener(Complete);
        }

        private void BuildGrid(Transform parent, List<RewardItem> items, Font font)
        {
            const int perRow = 4;
            const float cellW = 190f;
            const float cellH = 190f;
            const float gap = 14f;

            var count = items?.Count ?? 0;

            for (var i = 0; i < count; i++)
            {
                var row = i / perRow;
                var col = i % perRow;
                var rowCount = Mathf.Min(perRow, count - row * perRow);

                var x = (col - (rowCount - 1) * 0.5f) * (cellW + gap);
                var y = 120f - row * (cellH + gap);

                var cellGo = new GameObject($"Cell{i}", typeof(RectTransform), typeof(Image));
                cellGo.transform.SetParent(parent, false);

                var cellRt = cellGo.GetComponent<RectTransform>();
                cellRt.sizeDelta = new Vector2(cellW, cellH);
                cellRt.anchoredPosition = new Vector2(x, y);

                cellGo.GetComponent<Image>().color = new Color(0.16f, 0.19f, 0.25f);

                var item = items[i];

                UIMessageBox.MakeText(cellGo.transform, "Name", item.Name,
                    new Vector2(0f, 30f), new Vector2(cellW - 20f, 50f), 24, font, TextAnchor.MiddleCenter);

                UIMessageBox.MakeText(cellGo.transform, "Count", $"x{item.Count}",
                    new Vector2(0f, -40f), new Vector2(cellW - 20f, 44f), 26, font, TextAnchor.MiddleCenter)
                    .color = new Color(1f, 0.88f, 0.4f);

                _slots.Add(cellGo);
            }

            NovaLog.Info(LogChannel.Ui, "reward_result.built",
                new[] { new LogField("items", count) });
        }

        protected override void OnDispose()
        {
            _slots.Clear();

            // 被外部关闭时唤醒等待者，避免 await 挂死
            if (_pending != null)
            {
                NovaLog.Info(LogChannel.Ui, "reward_result.closed_externally");
                Complete();
            }
        }
    }
}