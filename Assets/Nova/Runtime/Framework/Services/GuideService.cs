using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Nova.Core.DI;
using Nova.Core.Logging;

namespace Nova.Framework.Services
{
    /// <summary>
    /// 新手指引服务。
    ///
    /// 业务层可按需配置以下引导行为
    /// - 强制引导（强引导，屏蔽其他交互）
    /// - 弱引导（提示但不阻断）
    /// - 步骤按条件触发（等级、任务、打开某界面）
    ///
    /// 服务负责步骤编排与状态管理。具体表现层（遮罩、箭头、手指）
    /// 由 UI 组件实现，本服务通过回调驱动。
    /// </summary>
    public interface IGuideService
    {
        /// <summary>注册一条引导（多条按 id 排序）。</summary>
        void Register(GuideStep step);

        /// <summary>该引导是否已完成。</summary>
        bool IsCompleted(string id);

        /// <summary>标记完成。</summary>
        void MarkCompleted(string id);

        /// <summary>尝试开始一条引导。前置条件不满足返回 false。</summary>
        UniTask<bool> TryStartAsync(string id);

        /// <summary>当前正在进行的引导 id，无则 null。</summary>
        string CurrentGuide { get; }

        /// <summary>清空完成记录（切账号）。</summary>
        void ResetProgress();

        /// <summary>引导步骤回调：进入某步骤时调用。</summary>
        Action<GuideStep, int> OnStepEntered { get; set; }

        /// <summary>引导结束回调。</summary>
        Action<GuideStep, bool> OnFinished { get; set; }

        IReadOnlyList<string> CompletedGuides { get; }
    }

    /// <summary>一条引导的步骤定义。</summary>
    public sealed class GuideStep
    {
        public string Id;
        public string Description;

        /// <summary>步骤列表。每步是一个说明 + 目标锚点 key。</summary>
        public List<GuideSubStep> Steps = new List<GuideSubStep>();

        /// <summary>前置条件（全部满足才可开始）。</summary>
        public Func<bool> Precondition;

        /// <summary>是否强制引导（阻断其他交互）。</summary>
        public bool Forced = true;

        /// <summary>是否可跳过。</summary>
        public bool Skippable = true;
    }

    public sealed class GuideSubStep
    {
        public GuideSubStep(string anchorKey, string tip)
        {
            AnchorKey = anchorKey;
            Tip = tip;
        }

        /// <summary>目标控件锚点（由 UI 层解析成世界坐标）。</summary>
        public string AnchorKey;

        /// <summary>提示文本（建议走 LangKeys）。</summary>
        public string Tip;
    }

    [Service("guide")]
    public sealed class GuideService : IGuideService
    {
        private readonly Dictionary<string, GuideStep> _guides = new Dictionary<string, GuideStep>(StringComparer.Ordinal);
        private readonly List<string> _ordered = new List<string>();
        private readonly HashSet<string> _completed = new HashSet<string>(StringComparer.Ordinal);

        public string CurrentGuide { get; private set; }

        public Action<GuideStep, int> OnStepEntered { get; set; }
        public Action<GuideStep, bool> OnFinished { get; set; }

        public IReadOnlyList<string> CompletedGuides
        {
            get
            {
                var list = new List<string>(_completed);
                list.Sort(StringComparer.Ordinal);
                return list;
            }
        }

        [GameApi("注册一段引导（步骤序列 + 前置条件）；重复 id 会覆盖",
            Stability = ApiStability.Stable)]
        public void Register(GuideStep step)
        {
            if (step == null || string.IsNullOrEmpty(step.Id)) return;

            if (_guides.ContainsKey(step.Id))
            {
                NovaLog.Warn(LogChannel.Business, "guide.duplicated",
                    new[] { new LogField("id", step.Id) });
                return;
            }

            _guides[step.Id] = step;
            _ordered.Add(step.Id);

            NovaLog.Info(LogChannel.Business, "guide.registered",
                new[]
                {
                    new LogField("id", step.Id),
                    new LogField("steps", step.Steps.Count),
                    new LogField("forced", step.Forced),
                });
        }

        public bool IsCompleted(string id) => !string.IsNullOrEmpty(id) && _completed.Contains(id);

        public void MarkCompleted(string id)
        {
            if (string.IsNullOrEmpty(id)) return;

            if (_completed.Add(id))
            {
                NovaLog.Info(LogChannel.Business, "guide.completed",
                    new[] { new LogField("id", id) });
            }
        }

        [GameApi("尝试开始一段引导；返回 false 表示已完成、被 Precondition 挡住或不存在",
            Stability = ApiStability.Stable)]
        public async UniTask<bool> TryStartAsync(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;

            if (!_guides.TryGetValue(id, out var step))
            {
                NovaLog.Error(LogChannel.Business, "guide.missing",
                    new[] { new LogField("id", id) });
                return false;
            }

            if (IsCompleted(id)) return false;

            if (CurrentGuide != null)
            {
                NovaLog.Warn(LogChannel.Business, "guide.busy",
                    new[]
                    {
                        new LogField("requested", id),
                        new LogField("current", CurrentGuide),
                    });
                return false;
            }

            if (step.Precondition != null && !step.Precondition())
            {
                NovaLog.Info(LogChannel.Business, "guide.precondition_failed",
                    new[] { new LogField("id", id) });
                return false;
            }

            CurrentGuide = id;

            NovaLog.Info(LogChannel.Business, "guide.start",
                new[] { new LogField("id", id), new LogField("steps", step.Steps.Count) });

            try
            {
                for (var i = 0; i < step.Steps.Count; i++)
                {
                    OnStepEntered?.Invoke(step, i);
                    await UniTask.Yield();
                }

                MarkCompleted(id);
                OnFinished?.Invoke(step, true);

                return true;
            }
            finally
            {
                CurrentGuide = null;
            }
        }

        public void ResetProgress()
        {
            _completed.Clear();
            CurrentGuide = null;

            NovaLog.Info(LogChannel.Business, "guide.progress_reset");
        }
    }
}
