using System;
using System.Diagnostics;
using Nova.Core.Logging;

namespace Nova.Core.Diagnostics
{
    /// <summary>
    /// 失败隔离壳。所有跨边界调用（事件分发、窗口生命周期、消息处理）默认经由这里执行：
    /// 单个回调崩溃不得扩散为游戏崩溃。
    /// </summary>
    public static class SafeCall
    {
        /// <summary>异常发生时的额外上报钩子（崩溃收集 / 弹窗提示）。</summary>
        public static Action<string, Exception> OnError;

        public static bool Run(Action action, string context, LogChannel channel = LogChannel.Core)
        {
            if (action == null) return true;

            try
            {
                action();
                return true;
            }
            catch (Exception ex)
            {
                Report(context, ex, channel);
                return false;
            }
        }

        public static bool TryRun<T>(Func<T> producer, string context, out T result,
                                     LogChannel channel = LogChannel.Core)
        {
            result = default;
            if (producer == null) return true;

            try
            {
                result = producer();
                return true;
            }
            catch (Exception ex)
            {
                Report(context, ex, channel);
                return false;
            }
        }

        public static T RunOrDefault<T>(Func<T> producer, string context, T fallback = default,
                                        LogChannel channel = LogChannel.Core)
        {
            if (producer == null) return fallback;

            try
            {
                return producer();
            }
            catch (Exception ex)
            {
                Report(context, ex, channel);
                return fallback;
            }
        }

        private static void Report(string context, Exception ex, LogChannel channel)
        {
            NovaLog.SafeError(channel, "safecall.exception",
                ("context", context),
                ("type", ex.GetType().Name),
                ("error", ex.Message),
                ("stack", ex.StackTrace ?? string.Empty));

            try
            {
                OnError?.Invoke(context, ex);
            }
            catch
            {
                // 上报钩子自身故障不得二次抛出。
            }
        }

        [Conditional("UNITY_EDITOR")]
        public static void Assert(bool condition, string message)
        {
            if (condition) return;
            NovaLog.SafeError(LogChannel.Core, "assert.failed", ("message", message));
        }
    }
}