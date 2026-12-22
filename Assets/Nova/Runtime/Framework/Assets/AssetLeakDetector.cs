using System;
using System.Collections.Generic;
using Nova.Core.Logging;
using UnityEngine;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// 资源泄漏检测器。实现 AssetService 里已声明的 IAssetLeakDetector。
    ///
    /// 解决的问题：资源句柄忘记 Dispose 时，引用计数不归零，
    /// AssetBundle 永远卸不掉。这类泄漏在 Editor 里看不出来
    /// （内存够用），上线后在低端机上表现为越来越卡。
    ///
    /// 做法：记录每次加载的 key + 调用栈 + 时间，
    /// 在切场景 / 主动检查时列出未释放的。
    ///
    /// 只在 Editor 和 Development Build 生效，发布包零开销。
    /// </summary>
    public sealed class AssetLeakDetector : IAssetLeakDetector
    {
        private sealed class Record
        {
            public string Key;
            public string Stack;
            public int RefCount;
            public float FirstLoadAt;
        }

        private readonly Dictionary<string, Record> _records =
            new Dictionary<string, Record>(StringComparer.Ordinal);

        private readonly bool _enabled;

        private static readonly System.Diagnostics.Stopwatch Clock =
            System.Diagnostics.Stopwatch.StartNew();

        /// <summary>超过该时长仍未释放的才报告（秒），避免误报正在使用的资源。</summary>
        public float ReportThresholdSeconds { get; set; } = 30f;

        public AssetLeakDetector()
        {
            _enabled = Application.isEditor || Debug.isDebugBuild;
        }

        public void Track(string key, string stackTrace)
        {
            if (!_enabled || string.IsNullOrEmpty(key)) return;

            if (_records.TryGetValue(key, out var record))
            {
                record.RefCount++;
                return;
            }

            _records[key] = new Record
            {
                Key = key,
                Stack = stackTrace,
                RefCount = 1,
                FirstLoadAt = (float)Clock.Elapsed.TotalSeconds,
            };
        }

        public void Untrack(string key)
        {
            if (!_enabled || string.IsNullOrEmpty(key)) return;

            if (!_records.TryGetValue(key, out var record)) return;

            record.RefCount--;

            if (record.RefCount <= 0) _records.Remove(key);
        }

        public IReadOnlyList<(string Key, string Stack)> GetLeaks()
        {
            var result = new List<(string, string)>();

            if (!_enabled) return result;

            var now = (float)Clock.Elapsed.TotalSeconds;

            foreach (var r in _records.Values)
            {
                if (r.RefCount <= 0) continue;

                // 比较符必须是 <，不能是 <=。
                //
                // 阈值的语义是「持有时间超过它才算疑似泄漏」。刚加载的资源
                // 持有时间为 0，任何正阈值都该跳过它——用 <= 也成立。
                // 但阈值设成 0 表示「立刻报告一切未释放项」，此时 0 <= 0 为真，
                // 反而把所有项都跳过了，行为与配置意图完全相反。
                // 改成 < 后：阈值 0 → 0 < 0 为假 → 立刻报告，符合直觉。
                if (now - r.FirstLoadAt < ReportThresholdSeconds) continue;

                result.Add((r.Key, r.Stack));
            }

            return result;
        }

        /// <summary>输出可读报告，供菜单 / 自测调用。</summary>
        public string Report()
        {
            if (!_enabled) return "（泄漏检测未启用）";

            var leaks = GetLeaks();

            if (leaks.Count == 0) return $"未发现泄漏（跟踪 {_records.Count} 项）";

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"发现 {leaks.Count} 项疑似泄漏（跟踪 {_records.Count} 项）：");

            foreach (var (key, stack) in leaks)
            {
                var count = _records.TryGetValue(key, out var r) ? r.RefCount : 0;
                sb.AppendLine($"  [{key}] 引用计数={count}");

                if (!string.IsNullOrEmpty(stack))
                {
                    var lines = stack.Split('\n');
                    if (lines.Length > 1) sb.AppendLine("    首次加载于：" + lines[1].Trim());
                }
            }

            return sb.ToString();
        }

        public void Reset() => _records.Clear();
    }
}