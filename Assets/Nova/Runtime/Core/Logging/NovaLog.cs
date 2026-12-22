using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Nova.Core.Logging
{
    public enum LogLevel
    {
        Debug = 0,
        Info = 1,
        Warning = 2,
        Error = 3,
        Fatal = 4,
    }

    /// <summary>
    /// 日志渠道。渠道用于过滤与 AI 聚合，禁止跨渠道复用语义。
    /// </summary>
    public enum LogChannel
    {
        Core = 0,
        Boot = 1,
        Asset = 2,
        Data = 3,
        Net = 4,
        Ui = 5,
        Event = 6,
        Business = 7,
        Ai = 8,
    }

    public readonly struct LogField
    {
        public LogField(string key, object value)
        {
            Key = key;
            Value = value;
        }

        public readonly string Key;
        public readonly object Value;

        /// <summary>允许 ("key", value) 元组写法。</summary>
        public static implicit operator LogField((string Key, object Value) tuple)
            => new LogField(tuple.Key, tuple.Value);

        public static implicit operator LogField(KeyValuePair<string, object> pair)
            => new LogField(pair.Key, pair.Value);
    }

    public readonly struct LogEntry
    {
        public LogEntry(LogLevel level, LogChannel channel, string message,
                        LogField[] fields, string traceId, string spanId, string caller)
        {
            Level = level;
            Channel = channel;
            Message = message;
            Fields = fields;
            TraceId = traceId;
            SpanId = spanId;
            Caller = caller;
            TimeUtc = DateTime.UtcNow;
        }

        public readonly LogLevel Level;
        public readonly LogChannel Channel;
        public readonly string Message;
        public readonly LogField[] Fields;
        public readonly string TraceId;
        public readonly string SpanId;
        public readonly string Caller;
        public readonly DateTime TimeUtc;

        /// <summary>结构化单行：level|channel|message|k=v...|trace=...|at=...</summary>
        public string ToLine()
        {
            var sb = new StringBuilder(128);
            sb.Append(Level.ToString().ToUpperInvariant()).Append('|')
              .Append(Channel.ToString()).Append('|')
              .Append(Message);

            if (Fields is { Length: > 0 })
            {
                for (var i = 0; i < Fields.Length; i++)
                {
                    sb.Append('|').Append(Fields[i].Key).Append('=').Append(Fields[i].Value);
                }
            }

            if (!string.IsNullOrEmpty(TraceId)) sb.Append("|trace=").Append(TraceId);
            if (!string.IsNullOrEmpty(Caller)) sb.Append("|at=").Append(Caller);

            return sb.ToString();
        }
    }

    public interface ILogSink
    {
        void Write(in LogEntry entry);
    }

    public interface IFlushableSink
    {
        void Flush();
    }

    public interface ILog
    {
        bool IsEnabled(LogLevel level, LogChannel channel);
        void Write(in LogEntry entry);
        void Flush();
    }

    /// <summary>
    /// 默认日志实现。按渠道设置最低级别，写入若干 sink。
    /// 注意：类型名不叫 Logger，避免与 UnityEngine.Logger 歧义。
    /// </summary>
    public sealed class GameLogger : ILog
    {
        private readonly LogLevel[] _minLevels = new LogLevel[Enum.GetValues(typeof(LogChannel)).Length];
        private readonly List<ILogSink> _sinks = new();

        public GameLogger(LogLevel defaultLevel = LogLevel.Info)
        {
            for (var i = 0; i < _minLevels.Length; i++) _minLevels[i] = defaultLevel;
        }

        public GameLogger AddSink(ILogSink sink)
        {
            if (sink != null) _sinks.Add(sink);
            return this;
        }

        public GameLogger SetLevel(LogChannel channel, LogLevel level)
        {
            _minLevels[(int)channel] = level;
            return this;
        }

        public bool IsEnabled(LogLevel level, LogChannel channel)
            => level >= _minLevels[(int)channel];

        public void Write(in LogEntry entry)
        {
            if (!IsEnabled(entry.Level, entry.Channel)) return;
            for (var i = 0; i < _sinks.Count; i++)
            {
                try
                {
                    _sinks[i].Write(entry);
                }
                catch
                {
                    // sink 自身异常不得影响业务。
                }
            }
        }

        public void Flush()
        {
            for (var i = 0; i < _sinks.Count; i++)
            {
                if (_sinks[i] is IFlushableSink flushable) flushable.Flush();
            }
        }
    }

    /// <summary>
    /// 静态门面。内核内部（DI 释放、启动失败等）无法注入时使用。
    /// 业务代码必须注入 ILog，禁止直接调用。
    /// </summary>
    public static class NovaLog
    {
        private static ILog _log = new NullLog();

        public static ILog Current
        {
            get => _log;
            set => _log = value ?? new NullLog();
        }

        public static bool IsEnabled(LogLevel level, LogChannel channel)
            => _log.IsEnabled(level, channel);

        public static void Write(LogLevel level, LogChannel channel, string message,
                                 LogField[] fields = null,
                                 [CallerMemberName] string caller = null)
        {
            if (!_log.IsEnabled(level, channel)) return;

            var trace = Diagnostics.TraceContext.Current;
            _log.Write(new LogEntry(level, channel, message, fields,
                trace?.TraceId, trace?.CurrentSpanId, caller));
        }

        public static void Info(LogChannel channel, string message, params LogField[] fields)
            => Write(LogLevel.Info, channel, message, fields);

        public static void Warn(LogChannel channel, string message, params LogField[] fields)
            => Write(LogLevel.Warning, channel, message, fields);

        public static void Error(LogChannel channel, string message, params LogField[] fields)
            => Write(LogLevel.Error, channel, message, fields);

        /// <summary>错误上报但绝不抛出，用于释放路径与兜底路径。</summary>
        public static void SafeError(LogChannel channel, string message, params LogField[] fields)
        {
            try
            {
                Write(LogLevel.Error, channel, message, fields);
            }
            catch
            {
                // 日志系统自身故障时静默，避免二次崩溃。
            }
        }

        private sealed class NullLog : ILog
        {
            public bool IsEnabled(LogLevel level, LogChannel channel) => false;
            public void Write(in LogEntry entry) { }
            public void Flush() { }
        }
    }

    /// <summary>控制台 sink。Unity 层另提供 Debug.Log 适配器。</summary>
    public sealed class ConsoleLogSink : ILogSink
    {
        public void Write(in LogEntry entry)
        {
            var line = entry.ToLine();
            if (entry.Level >= LogLevel.Error) Console.Error.WriteLine(line);
            else Console.WriteLine(line);
        }
    }
}