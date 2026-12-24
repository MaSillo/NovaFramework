using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.DI;
using Nova.Core.Diagnostics;
using Nova.Core.Logging;

namespace Nova.Core.Bootstrap
{
    /// <summary>
    /// 启动阶段。同类步骤按注册顺序执行，阶段之间严格串行。
    /// </summary>
    public enum BootStage
    {
        Config = 0,
        Asset = 100,
        Network = 200,
        Data = 300,
        Ui = 400,
        Business = 500,
    }

    public enum BootPolicy
    {
        /// <summary>失败即中止启动。</summary>
        Abort = 0,

        /// <summary>失败降级继续（如探活失败进入离线模式）。</summary>
        Continue = 1,
    }

    public interface IBootStep
    {
        string Name { get; }
        BootStage Stage { get; }
        BootPolicy Policy { get; }
        UniTask RunAsync(BootContext ctx, CancellationToken ct);
    }

    public sealed class BootContext
    {
        public BootContext(IServiceRegistry services, ILog log)
        {
            Services = services ?? throw new ArgumentNullException(nameof(services));
            Log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public IServiceRegistry Services { get; }
        public ILog Log { get; }

        public T Resolve<T>() where T : class => Services.Resolve<T>();

        /// <summary>
        /// 尝试解析。用于「可选依赖」：缺失时返回 false 而不是抛异常。
        ///
        /// 启动步骤做自检时需要它——想知道某个服务在不在，
        /// 但不想因为不在就让整步失败。
        /// </summary>
        public bool TryResolve<T>(out T service) where T : class => Services.TryResolve(out service);
    }

    public readonly struct BootStepResult
    {
        public BootStepResult(string name, bool success, double durationMs, string error)
        {
            Name = name;
            Success = success;
            DurationMs = durationMs;
            Error = error;
        }

        public readonly string Name;
        public readonly bool Success;
        public readonly double DurationMs;
        public readonly string Error;
    }

    public sealed class BootResult
    {
        public BootResult(bool success, IReadOnlyList<BootStepResult> steps)
        {
            Success = success;
            Steps = steps;
        }

        public bool Success { get; }
        public IReadOnlyList<BootStepResult> Steps { get; }

        public BootStepResult? FirstFailure
        {
            get
            {
                for (var i = 0; i < Steps.Count; i++)
                    if (!Steps[i].Success) return Steps[i];
                return null;
            }
        }

        public double TotalMs
        {
            get
            {
                var sum = 0d;
                for (var i = 0; i < Steps.Count; i++) sum += Steps[i].DurationMs;
                return sum;
            }
        }

        public string Report()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"boot: {(Success ? "OK" : "FAILED")} total={TotalMs:F0}ms");
            for (var i = 0; i < Steps.Count; i++)
            {
                var step = Steps[i];
                sb.AppendLine($"  {(step.Success ? "√" : "×")} {step.Name,-28} {step.DurationMs,7:F1}ms {step.Error}");
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// 启动编排器。
    /// </summary>
    /// <remarks>
    /// 1. 所有初始化步骤按同一条启动流程执行。
    /// 2. 失败信息精确到步骤名与异常消息，不吞异常。
    /// 3. 每一步自动生成 TraceSpan，启动耗时可分解。
    /// </remarks>
    public sealed class BootPipeline
    {
        private readonly List<IBootStep> _steps = new();

        public BootPipeline Add(IBootStep step)
        {
            if (step == null) throw new ArgumentNullException(nameof(step));
            if (_steps.Any(s => s.Name == step.Name))
                throw new InvalidOperationException($"boot step '{step.Name}' duplicated");

            _steps.Add(step);
            return this;
        }

        public BootPipeline AddRange(IEnumerable<IBootStep> steps)
        {
            foreach (var step in steps) Add(step);
            return this;
        }

        public async UniTask<BootResult> RunAsync(BootContext ctx, CancellationToken ct = default)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            ct.ThrowIfCancellationRequested();

            using var rootSpan = Trace.Begin("boot", "pipeline");

            var ordered = _steps.OrderBy(s => (int)s.Stage).ToList();
            var results = new List<BootStepResult>(ordered.Count);
            var aborted = false;

            foreach (var step in ordered)
            {
                ct.ThrowIfCancellationRequested();
                if (aborted)
                {
                    results.Add(new BootStepResult(step.Name, false, 0, "skipped"));
                    continue;
                }

                using var span = Trace.Begin("boot.step", step.Name);
                var started = DateTime.UtcNow;

                try
                {
                    await step.RunAsync(ctx, ct);
                    ct.ThrowIfCancellationRequested();
                    var elapsed = (DateTime.UtcNow - started).TotalMilliseconds;

                    results.Add(new BootStepResult(step.Name, true, elapsed, null));
                    span.AddField("ms", elapsed);

                    ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Boot, "boot.step.ok",
                        new[] { new LogField("step", step.Name), new LogField("ms", elapsed) },
                        null, null, null));
                }
                catch (OperationCanceledException)
                {
                    results.Add(new BootStepResult(step.Name, false, 0, "canceled"));
                    aborted = true;
                    throw;
                }
                catch (Exception ex)
                {
                    var elapsed = (DateTime.UtcNow - started).TotalMilliseconds;
                    var message = $"{ex.GetType().Name}: {ex.Message}";

                    results.Add(new BootStepResult(step.Name, false, elapsed, message));

                    ctx.Log.Write(new LogEntry(LogLevel.Error, LogChannel.Boot, "boot.step.failed",
                        new[]
                        {
                            new LogField("step", step.Name),
                            new LogField("ms", elapsed),
                            new LogField("error", message),
                        },
                        null, null, null));

                    if (step.Policy == BootPolicy.Abort) aborted = true;
                }
            }

            ct.ThrowIfCancellationRequested();
            var result = new BootResult(!aborted, results);

            ctx.Log.Write(new LogEntry(
                result.Success ? LogLevel.Info : LogLevel.Error,
                LogChannel.Boot, "boot.finished",
                new[] { new LogField("success", result.Success), new LogField("ms", result.TotalMs) },
                null, null, null));

            return result;
        }
    }
}
