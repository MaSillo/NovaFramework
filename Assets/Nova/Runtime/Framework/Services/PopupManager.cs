using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using Nova.Framework.Events;

namespace Nova.Framework.Services
{
    /// <summary>弹窗优先级。数值越大越优先，用于抢占式弹窗。</summary>
    public enum PopupPriority
    {
        /// <summary>普通弹窗，排队显示。</summary>
        Normal = 0,

        /// <summary>重要提示，可插队到普通弹窗之前。</summary>
        High = 100,

        /// <summary>强制弹窗（断线、封号），独占并清空队列。</summary>
        Critical = 200,
    }

    public readonly struct PopupRequest
    {
        public PopupRequest(string module, PopupPriority priority = PopupPriority.Normal)
        {
            Module = module;
            Priority = priority;
        }

        public readonly string Module;
        public readonly PopupPriority Priority;
    }

    /// <summary>
    /// 弹窗栈管理器。
    ///
    /// 管理器负责弹窗展示、排队与调度。
    /// 统计上报和红点联动等业务逻辑由外部处理。
    ///
    /// 核心语义：
    /// 1. **同屏仅一个弹窗**（可配置），其余排队。
    /// 2. 高优先级插队；Critical 清空队列。
    /// 3. 关闭后自动弹出下一个。
    /// 4. 场景销毁 / 切账号时清空。
    /// </summary>
    public interface IPopupManager
    {
        /// <summary>入队一个弹窗。默认 Normal 优先级。</summary>
        void Enqueue(string module, PopupPriority priority = PopupPriority.Normal);

        /// <summary>直接抢占显示（打断当前弹窗）。</summary>
        UniTask<bool> ShowNowAsync(string module, CancellationToken ct = default);

        /// <summary>关闭当前弹窗，自动弹出下一个。</summary>
        void CloseCurrent();

        /// <summary>清空所有待显示弹窗（含当前）。</summary>
        void ClearAll(string reason = null);

        /// <summary>当前显示的弹窗模块名，无则 null。</summary>
        string Current { get; }

        /// <summary>队列中的模块名（不含当前）。</summary>
        IReadOnlyList<string> Pending { get; }

        /// <summary>是否正在显示弹窗。</summary>
        bool HasPopup { get; }
    }

    public sealed class PopupManager : IPopupManager, IDisposable
    {
        private readonly IWindowCommands _ui;
        private readonly IDisposable _closedSubscription;

        private readonly List<PopupRequest> _queue = new List<PopupRequest>();
        private string _current;
        private bool _disposed;

        /// <summary>是否允许同时显示多个弹窗。默认 false（同屏仅一个）。</summary>
        public bool AllowMultiple { get; set; }

        /// <summary>单个弹窗超时自动关闭（秒），0 表示不超时。</summary>
        public float AutoCloseSeconds { get; set; }

        public string Current => _current;

        public bool HasPopup => !string.IsNullOrEmpty(_current);

        public IReadOnlyList<string> Pending
        {
            get
            {
                var list = new List<string>(_queue.Count);
                foreach (var q in _queue) list.Add(q.Module);
                return list;
            }
        }

        public PopupManager(IWindowCommands ui, IEventBus events = null)
        {
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
            _closedSubscription = events?.Subscribe<GameEvents.WindowClosed>(OnWindowClosed);
        }

        // ── 入队与出队 ───────────────────────────────────────

        [GameApi("入队一个弹窗；按优先级排序，当前弹窗关闭后自动弹下一个",
            Stability = ApiStability.Stable)]
        public void Enqueue(string module, PopupPriority priority = PopupPriority.Normal)
        {
            if (_disposed || string.IsNullOrEmpty(module)) return;

            if (priority == PopupPriority.Critical)
            {
                // 强制弹窗：清空普通队列，抢占显示。
                var dropped = _queue.Count;
                _queue.Clear();
                CloseWithoutAdvancing();

                NovaLog.Warn(LogChannel.Ui, "popup.critical_preempt",
                    new[]
                    {
                        new LogField("module", module),
                        new LogField("dropped", dropped),
                    });
            }

            // 插在所有同优先级请求之后，避免 List.Sort 的同级乱序。
            var index = _queue.FindIndex(item => item.Priority < priority);
            _queue.Insert(index < 0 ? _queue.Count : index, new PopupRequest(module, priority));

            NovaLog.Info(LogChannel.Ui, "popup.enqueued",
                new[]
                {
                    new LogField("module", module),
                    new LogField("priority", priority.ToString()),
                    new LogField("pending", _queue.Count),
                });

            TryShowNext();
        }

        [GameApi("立即抢占弹窗，保留排队项；未注册或已释放时返回 false",
            Stability = ApiStability.Stable)]
        public async UniTask<bool> ShowNowAsync(string module, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (_disposed || string.IsNullOrEmpty(module)) return false;
            if (!_ui.TryOpen(module)) return false;
            if (HasPopup && !AllowMultiple && _current != module)
                CloseWithoutAdvancing();

            _current = module;

            await UniTask.Yield();

            NovaLog.Info(LogChannel.Ui, "popup.shown",
                new[] { new LogField("module", module) });

            return true;
        }

        [GameApi("关闭当前弹窗；队列里的下一个会自动顶上",
            Stability = ApiStability.Stable)]
        public void CloseCurrent()
        {
            CloseWithoutAdvancing();
            TryShowNext();
        }

        private void CloseWithoutAdvancing()
        {
            if (!HasPopup) return;
            var closing = _current;
            _current = null;

            _ui.Close(closing);

            NovaLog.Info(LogChannel.Ui, "popup.closed",
                new[] { new LogField("module", closing) });
        }

        public void ClearAll(string reason = null)
        {
            var count = _queue.Count + (HasPopup ? 1 : 0);

            _queue.Clear();

            if (HasPopup)
            {
                var closing = _current;
                _current = null;
                _ui.Close(closing);
            }

            if (count > 0)
            {
                NovaLog.Info(LogChannel.Ui, "popup.clear_all",
                    new[]
                    {
                        new LogField("count", count),
                        new LogField("reason", reason ?? "-"),
                    });
            }
        }

        // ── 内部流转 ─────────────────────────────────────────

        private void TryShowNext()
        {
            if (_disposed) return;
            if (HasPopup && !AllowMultiple) return;
            while (_queue.Count > 0)
            {
                var next = _queue[0];
                _queue.RemoveAt(0);
                if (!_ui.TryOpen(next.Module))
                {
                    NovaLog.Warn(LogChannel.Ui, "popup.unknown_module",
                        new[] { new LogField("module", next.Module) });
                    continue;
                }

                _current = next.Module;
                NovaLog.Info(LogChannel.Ui, "popup.next",
                    new[] { new LogField("module", next.Module), new LogField("remain", _queue.Count) });
                return;
            }
        }

        /// <summary>
        /// 窗口被任何途径关闭（不只是弹窗管理器）时，释放当前占位。
        /// 这样业务直接调 ui.Close 也不会卡住队列。
        /// </summary>
        private void OnWindowClosed(GameEvents.WindowClosed e)
        {
            if (string.IsNullOrEmpty(_current)) return;
            if (!string.Equals(_current, e.Module, StringComparison.Ordinal)) return;

            _current = null;

            NovaLog.Info(LogChannel.Ui, "popup.released_by_window_close",
                new[] { new LogField("module", e.Module) });

            TryShowNext();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _closedSubscription?.Dispose();
            ClearAll("dispose");
        }
    }
}