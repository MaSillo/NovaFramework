using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.DI;
using Nova.Core.Logging;

namespace Nova.Framework.Services
{
    /// <summary>
    /// 统一跳转服务。
    ///
    /// 使用约定
    /// 1. 通过常量引用目标键并显式注册处理器。
    ///    未注册的目标会在日志中给出当前可用的键。
    /// 2. 跳转返回 UniTask，调用方可等待异步加载完成。
    /// 3. 支持 CanJump 前置判断，避免"点了没反应"。
    /// </summary>
    public interface IJumpService
    {
        /// <summary>注册一个跳转目标。</summary>
        void Register(string key, Func<JumpContext, UniTask<bool>> handler, string description = null);

        /// <summary>目标是否存在（不执行跳转）。</summary>
        bool CanJump(string key);

        /// <summary>执行跳转。目标不存在时返回 false 并记录明确错误。</summary>
        UniTask<bool> JumpAsync(string key, JumpContext context = null, CancellationToken ct = default);

        /// <summary>已注册的全部目标，供 AI / 调试面板读取。</summary>
        IReadOnlyList<JumpTarget> Targets { get; }
    }

    public readonly struct JumpTarget
    {
        public JumpTarget(string key, string description)
        {
            Key = key;
            Description = description;
        }

        public readonly string Key;
        public readonly string Description;
    }

    /// <summary>跳转上下文。</summary>
    public sealed class JumpContext
    {
        public object Payload { get; set; }

        /// <summary>跳转成功后回调。</summary>
        public Action OnJumped { get; set; }

        /// <summary>目标界面展示后回调。</summary>
        public Action OnShown { get; set; }

        /// <summary>目标界面返回时回调。</summary>
        public Action OnReturned { get; set; }

        /// <summary>是否记录到返回栈。</summary>
        public bool RecordToStack { get; set; } = true;

        public static JumpContext Empty => new JumpContext();
    }

    [Service("jump")]
    public sealed class JumpService : IJumpService
    {
        private sealed class Entry
        {
            public string Key;
            public string Description;
            public Func<JumpContext, UniTask<bool>> Handler;
        }

        private readonly Dictionary<string, Entry> _targets = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly List<JumpTarget> _catalog = new List<JumpTarget>();

        /// <summary>跳转历史，供返回栈与 AI 排障使用。</summary>
        private readonly List<string> _history = new List<string>();

        public IReadOnlyList<JumpTarget> Targets => _catalog;

        public IReadOnlyList<string> History => _history;

        [GameApi("注册一个跳转目标；key 用 JumpKeys 里的常量，description 供 AI 与调试面板理解",
            Stability = ApiStability.Stable)]
        public void Register(string key, Func<JumpContext, UniTask<bool>> handler, string description = null)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("jump key 不能为空", nameof(key));
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            if (_targets.ContainsKey(key))
            {
                NovaLog.Warn(LogChannel.Business, "jump.duplicated",
                    new[] { new LogField("key", key) });
                return;
            }

            _targets[key] = new Entry { Key = key, Handler = handler, Description = description ?? "" };
            _catalog.Add(new JumpTarget(key, description ?? ""));

            NovaLog.Info(LogChannel.Business, "jump.registered",
                new[] { new LogField("key", key), new LogField("desc", description ?? "") });
        }

        [GameApi("查询跳转目标是否已注册；用于置灰入口，避免点了没反应",
            Stability = ApiStability.Stable)]
        public bool CanJump(string key)
            => !string.IsNullOrEmpty(key) && _targets.ContainsKey(key);

        [GameApi("执行跳转；返回 false 表示目标未注册或处理方返回失败，不会抛异常",
            Stability = ApiStability.Stable)]
        public async UniTask<bool> JumpAsync(string key, JumpContext context = null, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(key))
            {
                NovaLog.Error(LogChannel.Business, "jump.empty_key");
                return false;
            }

            if (!_targets.TryGetValue(key, out var entry))
            {
                // 记录已注册的目标键，便于定位拼写或注册错误。
                NovaLog.Error(LogChannel.Business, "jump.missing",
                    new[]
                    {
                        new LogField("key", key),
                        new LogField("available", string.Join(",", _targets.Keys)),
                    });
                return false;
            }

            context ??= JumpContext.Empty;

            try
            {
                var ok = await entry.Handler(context);

                if (ok)
                {
                    _history.Add(key);
                    context.OnJumped?.Invoke();

                    NovaLog.Info(LogChannel.Business, "jump.ok",
                        new[] { new LogField("key", key), new LogField("to", _history.Count) });
                }
                else
                {
                    NovaLog.Warn(LogChannel.Business, "jump.rejected",
                        new[] { new LogField("key", key) });
                }

                return ok;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                NovaLog.Error(LogChannel.Business, "jump.failed",
                    new[]
                    {
                        new LogField("key", key),
                        new LogField("error", ex.GetType().Name + ":" + ex.Message),
                    });
                return false;
            }
        }

        /// <summary>启动期自检：列出所有已注册目标，便于发现遗漏。</summary>
        public string Describe()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(_catalog.Count).Append(" 个跳转目标：\n");

            foreach (var t in _catalog)
                sb.Append("  ").Append(t.Key).Append(" — ").Append(t.Description).Append('\n');

            return sb.ToString();
        }
    }

    /// <summary>
    /// 常用跳转键。
    ///
    /// 优先使用常量引用，避免重复书写字符串。
    /// 编译器可以检查常量名，目标是否已注册仍需运行时确认。
    /// </summary>
    public static class JumpKeys
    {
        public const string Gift = "MenuType.Gift";
        public const string SignIn = "MenuType.SignIn";
        public const string SevenSign = "MenuType.SevenSign";
        public const string Mission = "MenuType.Mission";
        public const string Mail = "MenuType.Mail";
        public const string Package = "MenuType.Package";
        public const string Friend = "MenuType.Friend";
        public const string TrialLevel = "MenuType.TrialLevel";
        public const string ReturnPlayer = "MenuType.returnPlayer";
        public const string NewCharacterGifts = "MenuType.NewCharacterGifts";
    }
}
