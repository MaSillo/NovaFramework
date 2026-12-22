using System;
using System.Collections.Generic;
using Nova.Core.Logging;

namespace Nova.Framework.Network
{
    /// <summary>重放条目：一条已发出但未确认的消息。</summary>
    public sealed class ReplayEntry
    {
        public uint MessageId;
        public int Seq;
        public byte[] Frame;

        /// <summary>入队时间（秒，单调时钟）。</summary>
        public double EnqueuedAt;

        /// <summary>重放次数。</summary>
        public int Retries;
        public uint? ExpectedResponseMessageId;

        /// <summary>
        /// 入队序（单调递增）。
        ///
        /// 为什么不用 <see cref="EnqueuedAt"/> 排序：
        /// 它是单调时间戳。排序由独立的整数入队序号负责，避免同一时间片的条目次序不确定，
        /// 在 float 的有效精度内会取到**完全相同**的值，
        /// 于是 List.Sort（不稳定排序）会把顺序随机打乱——
        /// 实测表现就是「重放顺序：11, 10」。
        ///
        /// 入队顺序是业务语义（先发的先补发），必须用精确的单调序号保证。
        /// EnqueuedAt 只留给 TTL 判断用。
        /// </summary>
        public long EnqueuedOrder;
    }

    /// <summary>
    /// 保存尚未确认且可在重连后重放的请求。
    ///
    /// 解决的问题：请求发出后连接断了，应答永远等不到。
    /// 若直接失败，玩家看到的是"操作没反应"。
    /// 重连后重放这些请求，才能让体验连续。
    ///
    /// 语义约束（重要）：
    /// 1. **只有幂等请求能重放**。充值、抽卡这类非幂等操作绝不能自动重放，
    ///    否则会重复扣款/重复发货。调用方必须显式标记。
    /// 2. 有上限：队列满时丢弃最旧的，并记错误日志。
    /// 3. 有 TTL：超过存活时间的请求不再重放（业务语义已过期）。
    /// </summary>
    public interface IReplayQueue
    {
        /// <summary>登记一条已发出的请求，等待确认。</summary>
        void Track(uint messageId, int seq, byte[] frame, bool idempotent);

        /// <summary>收到应答，移除对应条目。</summary>
        bool Acknowledge(int seq);

        /// <summary>取出所有可重放条目（不清空，收到应答后 Acknowledge）。</summary>
        IReadOnlyList<ReplayEntry> TakeReplayable();

        /// <summary>移除指定条目（主动取消时调用）。</summary>
        void Remove(int seq);

        /// <summary>清空（切服 / 主动断开时）。</summary>
        void Clear();

        int Count { get; }
    }

    /// <summary>Optional response-ID-aware replay contract for protocols with separate request/response IDs.</summary>
    public interface IResponseAwareReplayQueue : IReplayQueue
    {
        void Track(uint messageId, int seq, byte[] frame, bool idempotent, uint? expectedResponseMessageId);
        bool TryAcknowledge(int seq, uint responseMessageId);
    }

    public sealed class ReplayQueue : IResponseAwareReplayQueue
    {
        private readonly List<ReplayEntry> _entries = new List<ReplayEntry>();
        private readonly Dictionary<int, ReplayEntry> _bySeq = new Dictionary<int, ReplayEntry>();

        /// <summary>单调入队序号，保证同毫秒内的多条也能稳定排序。</summary>
        private long _order;

        /// <summary>队列上限。超出丢弃最旧的。</summary>
        public int MaxSize { get; set; } = 64;

        /// <summary>条目存活时间（秒），超时不再重放。</summary>
        public float TtlSeconds { get; set; } = 60f;

        /// <summary>单条最大重放次数。</summary>
        public int MaxRetries { get; set; } = 3;

        // 超时和取消回调可能来自线程池，不能和主线程的收包、重放共用无锁集合。
        private readonly object _gate = new object();
        public int Count { get { lock (_gate) return _entries.Count; } }

        private static readonly System.Diagnostics.Stopwatch Clock =
            System.Diagnostics.Stopwatch.StartNew();

        public void Track(uint messageId, int seq, byte[] frame, bool idempotent)
            => Track(messageId, seq, frame, idempotent, null);

        public void Track(uint messageId, int seq, byte[] frame, bool idempotent,
            uint? expectedResponseMessageId)
        {
            // 单向消息（seq=0）不需要重放
            if (seq == 0 || frame == null) return;

            // 非幂等请求绝不重放：宁可让业务看到失败，也不能重复执行
            if (!idempotent)
            {
                NovaLog.Info(LogChannel.Net, "replay.skip_non_idempotent",
                    new[] { new LogField("seq", seq), new LogField("messageId", messageId) });
                return;
            }

            lock (_gate) TrackLocked(messageId, seq, frame, expectedResponseMessageId);
        }

        private void TrackLocked(uint messageId, int seq, byte[] frame, uint? expectedResponseMessageId)
        {
            if (MaxSize <= 0 || _bySeq.ContainsKey(seq)) return;

            while (_entries.Count >= MaxSize)
            {
                var dropped = _entries[0];
                _entries.RemoveAt(0);
                _bySeq.Remove(dropped.Seq);

                NovaLog.Warn(LogChannel.Net, "replay.dropped_overflow",
                    new[] { new LogField("seq", dropped.Seq) });
            }

            var entry = new ReplayEntry
            {
                MessageId = messageId,
                Seq = seq,
                Frame = frame,
                ExpectedResponseMessageId = expectedResponseMessageId,
                EnqueuedAt = Clock.Elapsed.TotalSeconds,
                EnqueuedOrder = ++_order,
            };

            _entries.Add(entry);
            _bySeq[seq] = entry;
        }

        public bool Acknowledge(int seq)
        {
            lock (_gate) return AcknowledgeLocked(seq);
        }

        public bool TryAcknowledge(int seq, uint responseMessageId)
        {
            lock (_gate)
            {
                if (!_bySeq.TryGetValue(seq, out var entry) ||
                    (entry.ExpectedResponseMessageId.HasValue &&
                     entry.ExpectedResponseMessageId.Value != responseMessageId)) return false;
                return AcknowledgeLocked(seq);
            }
        }

        private bool AcknowledgeLocked(int seq)
        {
            if (!_bySeq.TryGetValue(seq, out var entry)) return false;
            _bySeq.Remove(seq);
            _entries.Remove(entry);
            return true;
        }

        public IReadOnlyList<ReplayEntry> TakeReplayable()
        {
            lock (_gate)
            {
                var now = Clock.Elapsed.TotalSeconds;
                for (var i = _entries.Count - 1; i >= 0; i--)
                    IsEligible(_entries[i], now);

                // List 保持 Track 顺序。快照外的 ACK 仍需在每次发包前再次检查。
                return _entries.ToArray();
            }
        }

        private bool IsEligible(ReplayEntry entry, double now)
        {
            var expired = now - entry.EnqueuedAt > TtlSeconds;
            if (!expired && entry.Retries < MaxRetries) return true;

            _bySeq.Remove(entry.Seq);
            _entries.Remove(entry);
            NovaLog.Warn(LogChannel.Net, expired ? "replay.expired" : "replay.give_up",
                new[] { new LogField("seq", entry.Seq), new LogField("retries", entry.Retries) });
            return false;
        }

        /// <summary>快照可能已被 ACK、取消或替换。只为仍可发送的原条目消耗一次尝试。</summary>
        internal bool TryBeginRetry(ReplayEntry entry)
        {
            lock (_gate)
            {
                if (!_bySeq.TryGetValue(entry.Seq, out var current) || current != entry ||
                    !IsEligible(entry, Clock.Elapsed.TotalSeconds)) return false;
                entry.Retries++;
                return true;
            }
        }

        public void Remove(int seq) => Acknowledge(seq);

        public void Clear()
        {
            lock (_gate)
            {
                _entries.Clear();
                _bySeq.Clear();
            }
        }

        public void MarkRetried(int seq)
        {
            lock (_gate)
                if (_bySeq.TryGetValue(seq, out var entry)) entry.Retries++;
        }
    }
}
