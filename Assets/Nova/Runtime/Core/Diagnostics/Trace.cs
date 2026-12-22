using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Nova.Core.Logging;

namespace Nova.Core.Diagnostics
{
    /// <summary>
    /// 一个链路节点。完成时上报给 <see cref="ITraceSink"/>。
    /// </summary>
    public sealed class TraceSpan
    {
        internal TraceSpan(string name, string module, string id, string parentId)
        {
            Name = name;
            Module = module;
            Id = id;
            ParentId = parentId;
            StartUtc = DateTime.UtcNow;
        }

        public string Name { get; }
        public string Module { get; }
        public string Id { get; }
        public string ParentId { get; }

        public DateTime StartUtc { get; }
        public double DurationMs { get; internal set; }

        public List<TraceSpan> Children { get; } = new();
        public List<TraceEvent> Events { get; } = new();
        public Dictionary<string, object> Fields { get; } = new(StringComparer.Ordinal);

        private readonly Stopwatch _watch = Stopwatch.StartNew();

        internal void Stop() => DurationMs = _watch.Elapsed.TotalMilliseconds;

        public void AddField(string key, object value) => Fields[key] = value;

        public void AddEvent(string message)
            => Events.Add(new TraceEvent(_watch.Elapsed.TotalMilliseconds, message));
    }

    public readonly struct TraceEvent
    {
        public TraceEvent(double atMs, string message)
        {
            AtMs = atMs;
            Message = message;
        }

        public readonly double AtMs;
        public readonly string Message;
    }

    /// <summary>
    /// 当前异步上下文的链路状态。通过 <see cref="AsyncLocal{T}"/> 跨 await 传播。
    /// </summary>
    /// <remarks>
    /// 关键设计：TraceContext 是**不可变**的。
    ///
    /// 之前用可变实例（内部 Stack + CurrentSpan 字段）时，实测启动链路 30 个 span
    /// 里有 20 个变成了根——boot.step 的 ParentId 全部为空。
    /// 根因：AsyncLocal 的写回只影响当前 ExecutionContext。可变对象被多个
    /// 异步流共享时，A 流 Push 的 span 会被 B 流看不到，B 流又新建一条 trace。
    ///
    /// 现在每次进入/退出 span 都**产生一个新 TraceContext 实例**并写回 AsyncLocal，
    /// 于是每个异步流拿到的都是与其 await 位置匹配的一致快照。
    /// traceId 与父 span 一起被复制，父子关系不再依赖任何共享可变状态。
    /// </remarks>
    public sealed class TraceContext
    {
        private static readonly AsyncLocal<TraceContext> AsyncCurrent = new();

        public TraceContext(string traceId, TraceSpan currentSpan = null)
        {
            TraceId = traceId;
            CurrentSpan = currentSpan;
        }

        public string TraceId { get; }

        /// <summary>当前所在的最深 span。null 表示还没进入任何 span。</summary>
        public TraceSpan CurrentSpan { get; }

        public string CurrentSpanId => CurrentSpan?.Id;

        public static TraceContext Current => AsyncCurrent.Value;

        /// <summary>
        /// 派生一个「进入 span 后」的新上下文并写回 AsyncLocal。
        /// 返回进入前的上下文，供 <see cref="Restore"/> 精确回退。
        /// </summary>
        internal TraceContext Enter(TraceSpan span)
        {
            var previous = this;
            AsyncCurrent.Value = new TraceContext(TraceId, span);
            return previous;
        }

        /// <summary>回退到进入 span 之前的上下文。</summary>
        internal void Restore() => AsyncCurrent.Value = this;

        /// <summary>在当前异步流里创建根上下文。</summary>
        internal static TraceContext CreateRoot(string traceId)
        {
            var context = new TraceContext(traceId);
            AsyncCurrent.Value = context;
            return context;
        }

        internal TraceSpan ParentOrNull() => CurrentSpan;
    }

    public interface ITraceSink
    {
        void OnSpanCompleted(string traceId, TraceSpan span);
    }

    /// <summary>
    /// 链路追踪门面。用法：
    /// <code>
    /// using (Trace.Begin("ui.open", "ui_hero_main"))
    /// {
    ///     using (Trace.Begin("asset.load")) { ... }
    /// }
    /// </code>
    /// </summary>
    public static class Trace
    {
        private static ITraceSink _sink;
        private static int _enabled = 1;
        private static long _sequence;

        public static bool Enabled
        {
            get => Volatile.Read(ref _enabled) == 1;
            set => Volatile.Write(ref _enabled, value ? 1 : 0);
        }

        public static void SetSink(ITraceSink sink) => _sink = sink;

        /// <summary>当前 sink（供 MCP / 调试面板读取环形缓冲）。</summary>
        public static ITraceSink Sink => _sink;

        public static TraceScope Begin(string span, string module = null)
        {
            if (!Enabled) return default;

            // 注意：如果当前异步流没有根上下文（例如从主线程直接调用、
            // 或跨过了一个新的 ExecutionContext），这里就新建一条 trace。
            // 这是设计使然：宁可多一条孤立 trace，也不要错误地把毫不相关
            // 的调用挂到别人的父节点下。
            var context = TraceContext.Current
                          ?? TraceContext.CreateRoot(NewId());

            var id = NewId();
            var parent = context.ParentOrNull();
            var node = new TraceSpan(span, module, id, parent?.Id);

            parent?.Children.Add(node);

            // 派生新上下文并写回 AsyncLocal，返回进入前的上下文供 Dispose 回退。
            var previous = context.Enter(node);

            return new TraceScope(previous, node, context.TraceId);
        }

        internal static void Complete(TraceContext restoreTo, TraceSpan span, string traceId)
        {
            span.Stop();
            restoreTo?.Restore();
            _sink?.OnSpanCompleted(traceId, span);
        }

        /// <summary>完成时用「进入本 span 前的上下文」的 traceId，保证归属一致。</summary>
        private static string RestoreTraceId(TraceContext restoreTo)
            => restoreTo?.TraceId ?? TraceContext.Current?.TraceId;

        private static string NewId()
            => Interlocked.Increment(ref _sequence).ToString("x8");
    }

    public readonly struct TraceScope : IDisposable
    {
        /// <summary>进入本 span 之前的上下文。Dispose 时回退到它。</summary>
        private readonly TraceContext _restoreTo;

        private readonly TraceSpan _span;

        /// <summary>本 span 所属的 traceId。与父上下文一起固化，避免推断。</summary>
        private readonly string _traceId;

        internal TraceScope(TraceContext restoreTo, TraceSpan span, string traceId)
        {
            _restoreTo = restoreTo;
            _span = span;
            _traceId = traceId;
        }

        public void AddField(string key, object value) => _span?.AddField(key, value);

        public void AddEvent(string message) => _span?.AddEvent(message);

        public void Dispose()
        {
            if (_span == null) return;
            Trace.Complete(_restoreTo, _span, _traceId);
        }
    }

    /// <summary>
    /// 默认 sink：把完成的 span 落成结构化日志行，便于按 trace 检索。
    /// </summary>
    public sealed class LogTraceSink : ITraceSink
    {
        public void OnSpanCompleted(string traceId, TraceSpan span)
        {
            NovaLog.Write(LogLevel.Debug, LogChannel.Ai, "trace.span",
                new[]
                {
                    new LogField("span", span.Name),
                    new LogField("module", span.Module),
                    new LogField("ms", Math.Round(span.DurationMs, 2)),
                    new LogField("parent", span.ParentId),
                });
        }
    }

    /// <summary>
    /// 环形缓冲 sink：保留最近 N 条 trace，供 MCP / 调试面板按 traceId 查询。
    ///
    /// 这是「AI 不读实现代码也能排障」的数据源。没有它，所有 TraceScope 都是空跑
    /// ——这正是 Nova 之前的实际状态（Trace.SetSink 从未被调用）。
    ///
    /// 同时支持组合：可以再挂一个 <see cref="LogTraceSink"/> 让它继续打结构化日志。
    /// </summary>
    public sealed class RingBufferTraceSink : ITraceSink
    {
        private readonly int _capacity;
        private readonly Dictionary<string, List<TraceSpan>> _byTrace = new(StringComparer.Ordinal);
        private readonly Queue<string> _order = new();
        private readonly object _gate = new();

        /// <summary>累计接收的 span 数（含已被淘汰的），用于判断是否有流量。</summary>
        public long TotalSpans { get; private set; }

        public RingBufferTraceSink(int capacity = 256) => _capacity = Math.Max(1, capacity);

        public void OnSpanCompleted(string traceId, TraceSpan span)
        {
            lock (_gate)
            {
                TotalSpans++;

                if (!_byTrace.TryGetValue(traceId, out var list))
                {
                    list = new List<TraceSpan>();
                    _byTrace[traceId] = list;
                    _order.Enqueue(traceId);

                    // 超出容量时淘汰最旧的整条 trace
                    while (_order.Count > _capacity)
                    {
                        var evicted = _order.Dequeue();
                        _byTrace.Remove(evicted);
                    }
                }

                list.Add(span);
            }
        }

        /// <summary>当前保留的 trace 条数。</summary>
        public int Count
        {
            get { lock (_gate) return _byTrace.Count; }
        }

        /// <summary>取一条 trace 的全部 span（按完成顺序）。找不到返回 null。</summary>
        public IReadOnlyList<TraceSpan> Get(string traceId)
        {
            if (string.IsNullOrEmpty(traceId)) return null;

            lock (_gate)
            {
                return _byTrace.TryGetValue(traceId, out var list)
                    ? list.ToArray()
                    : null;
            }
        }

        /// <summary>最近的 traceId（最新在后）。</summary>
        public IReadOnlyList<string> RecentTraceIds
        {
            get { lock (_gate) return _order.ToArray(); }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _byTrace.Clear();
                _order.Clear();
            }
        }
    }
}