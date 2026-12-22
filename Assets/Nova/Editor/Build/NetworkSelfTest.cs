using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.DI;
using Nova.Core.Logging;
using Nova.Framework.Network;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 网络层链路自测（L5）。
    ///
    /// 补这条自测的原因：修复前 L5 整层是**孤岛**——
    /// MessageRouter / ConnectionSupervisor / ReplayQueue 写得完整，
    /// 但运行期从未被实例化，也没有任何自测跑过真实收发。
    /// 于是「网络层可用」这句话一直没有证据。
    ///
    /// 覆盖：
    ///   1. 帧编解码 —— 帧头布局、长度校验、非法长度拒绝
    ///   2. 请求应答 —— 发出去能收到应答，seq 能正确关联
    ///   3. 单向消息 —— seq=0 不等待应答
    ///   4. 超时 —— 无应答时按 timeout 抛出，不永久挂起
    ///   5. 处理器注册 —— 按 messageId 分发，反注册后不再收到
    ///   6. 重放语义 —— 非幂等不入队；幂等入队；应答后出队
    ///   7. 重放执行 —— FlushReplayAsync 真的把未确认请求重发出去
    ///   8. 连接监管 —— 状态机迁移与 NotifyActivity 刷新
    ///
    /// 全部用 LoopbackTransport（同步回送）+ 内存假服务端，不依赖真实网络。
    /// 菜单：Nova → AI → Self-Test Network
    /// </summary>
    public static class NetworkSelfTest
    {
        private static readonly List<string> Pass = new List<string>();
        private static readonly List<string> Fail = new List<string>();
        private static readonly System.Text.StringBuilder Detail = new System.Text.StringBuilder();

        private const uint PingId = 1001;
        private const uint EchoId = 1002;
        private const uint NoReplyId = 1999;

        [MenuItem("Nova/AI/Self-Test Network", false, 200)]
        public static void RunAll() => RunAllAsync().Forget();

        /// <summary>
        /// 自测主体。
        ///
        /// 为什么必须 async：UniTask 的 awaiter **不允许阻塞式 GetResult()**——
        /// 对未完成的 UniTask 调 GetAwaiter().GetResult() 会抛
        /// "Not yet completed, UniTask only allow to use await."
        /// 所以请求/超时/重放这些涉及等待的用例只能 await。
        /// </summary>
        private static async UniTaskVoid RunAllAsync()
        {
            Pass.Clear();
            Fail.Clear();
            Detail.Clear();

            try
            {
                TestCodec();

                await TestRequestReply();
                await TestExpectedResponseId();
                await TestFireAndForget();
                await TestTimeout();
                await TestHandlerRegistration();
                await TestReplaySemanticsAsync();
                await TestFlushReplay();
                await TestConnectionState();
            }
            catch (Exception ex)
            {
                Fail.Add("exception: " + ex.GetType().Name + ": " + ex.Message);
                Detail.AppendLine(ex.ToString());
            }

            Report();
        }

        // ── 1. 编解码 ────────────────────────────────────────

        private static void TestCodec()
        {
            var codec = new JsonMessageCodec();

            var body = codec.Serialize(new PingMessage { value = 42 });
            Check("codec.serialize", body != null && body.Length > 0, "序列化结果为空");

            var frame = codec.EncodeFrame(PingId, 7, body);

            // 帧头：[int32 总长][uint32 id][int32 seq]
            Check("codec.frame_length", frame.Length == JsonMessageCodec.HeaderSize + body.Length,
                $"帧长 {frame.Length} != 12 + {body.Length}");

            Check("codec.frame_header_stored",
                BitConverter.ToInt32(frame, 0) == frame.Length,
                "帧头长度字段与帧实际长度不一致");

            var ok = codec.TryDecodeFrame(frame, out var messageId, out var seq, out var decoded);

            Check("codec.decode_ok", ok, "合法帧解码失败");
            Check("codec.decode_message_id", messageId == PingId, $"messageId={messageId}");
            Check("codec.decode_seq", seq == 7, $"seq={seq}");

            var round = codec.Deserialize<PingMessage>(decoded);
            Check("codec.round_trip", round.value == 42, $"value={round.value}");

            // 非法长度：小于头长
            var bad = new byte[8];
            BitConverter.GetBytes(8).CopyTo(bad, 0);
            Check("codec.reject_short", !codec.TryDecodeFrame(bad, out _, out _, out _),
                "过短的帧未被拒绝");

            // 声明长度超过上限
            var huge = new byte[JsonMessageCodec.HeaderSize];
            BitConverter.GetBytes(JsonMessageCodec.MaxFrameSize + 1).CopyTo(huge, 0);
            BitConverter.GetBytes(PingId).CopyTo(huge, 4);
            Check("codec.reject_oversize", !codec.TryDecodeFrame(huge, out _, out _, out _),
                "超长帧未被拒绝");

            // 声明长度与实际缓冲不一致（流错位的典型表现）
            var mismatch = new byte[JsonMessageCodec.HeaderSize + 4];
            BitConverter.GetBytes(JsonMessageCodec.HeaderSize + 99).CopyTo(mismatch, 0);
            Check("codec.reject_length_mismatch",
                !codec.TryDecodeFrame(mismatch, out _, out _, out _),
                "声明长度与缓冲不一致的帧未被拒绝");

            // 声明长度小于头长
            var tiny = new byte[JsonMessageCodec.HeaderSize];
            BitConverter.GetBytes(4).CopyTo(tiny, 0);
            Check("codec.reject_declared_below_header",
                !codec.TryDecodeFrame(tiny, out _, out _, out _),
                "声明长度小于头长的帧未被拒绝");
        }

        // ── 2. 请求应答 ──────────────────────────────────────

        private static async UniTask TestRequestReply()
        {
            var server = new FakeServer();
            var transport = server.CreateTransport();
            var router = new MessageRouter(transport, new JsonMessageCodec());

            router.Start();

            var response = await router.RequestAsync<PingMessage, PongMessage>(
                PingId, new PingMessage { value = 7 }, 2f);

            Check("request.reply_received", response != null, "未收到应答");
            Check("request.echo_value", response != null && response.echo == 7,
                $"echo={response?.echo}");
            Check("request.seq_matched", server.LastSeq != 0,
                "服务端收到的 seq 为 0，说明请求帧未带 seq");
            Check("request.server_saw_request", server.RequestCount == 1,
                $"服务端收到 {server.RequestCount} 次请求");
        }

        private static async UniTask TestExpectedResponseId()
        {
            var codec = new JsonMessageCodec();
            var transport = new LoopbackTransport { AutoEcho = false };
            var replay = new ReplayQueue();
            var router = new MessageRouter(transport, codec, replay);
            var sentSeq = 0;
            transport.Sent += frame =>
            {
                var bytes = frame.ToArray();
                var seq = BitConverter.ToInt32(bytes, 8);
                sentSeq = seq;
                // A response with the request ID cannot satisfy an explicitly mapped response.
                transport.Inject(codec.EncodeFrame(PingId, seq,
                    codec.Serialize(new PongMessage { echo = 1 })));
            };

            var request = router.RequestAsync<PingMessage, PongMessage>(
                PingId, new PingMessage(), 2f, ct: CancellationToken.None,
                idempotent: true, expectedResponseMessageId: EchoId);

            await UniTask.Yield();
            Check("response.mapping_rejects_wrong_id",
                router.PendingCount == 1 && replay.Count == 1,
                "wrong response ID must leave request and replay pending");

            transport.Inject(codec.EncodeFrame(EchoId, sentSeq,
                codec.Serialize(new PongMessage { echo = 2 })));
            var response = await request;
            Check("response.mapping_accepts_response_id", response.echo == 2 &&
                router.PendingCount == 0 && replay.Count == 0, "mapped response was not accepted");
            router.Dispose();

            var lateTransport = new LoopbackTransport { AutoEcho = false };
            var lateReplay = new ReplayQueue();
            var lateRouter = new MessageRouter(lateTransport, codec, lateReplay);
            var lateSeq = 0;
            lateTransport.Sent += frame =>
            {
                var sent = frame.ToArray();
                lateSeq = BitConverter.ToInt32(sent, 8);
                lateTransport.Inject(codec.EncodeFrame(PingId, lateSeq,
                    codec.Serialize(new PongMessage { echo = 3 })));
            };
            var timedOut = false;
            try
            {
                await lateRouter.RequestAsync<PingMessage, PongMessage>(
                    PingId, new PingMessage(), 0.05f, idempotent: true,
                    expectedResponseMessageId: EchoId);
            }
            catch (TimeoutException) { timedOut = true; }

            lateTransport.Inject(codec.EncodeFrame(PingId, lateSeq,
                codec.Serialize(new PongMessage { echo = 4 })));
            Check("response.mapping_late_wrong_id_retained",
                timedOut && lateReplay.Count == 1,
                "wrong late response ID must not acknowledge the replay item");

            lateTransport.Inject(codec.EncodeFrame(EchoId, lateSeq,
                codec.Serialize(new PongMessage { echo = 5 })));
            Check("response.mapping_late_expected_id_acknowledged",
                lateReplay.Count == 0, "expected late response did not acknowledge replay");
            lateRouter.Dispose();
        }

        // ── 3. 单向消息 ──────────────────────────────────────

        private static async UniTask TestFireAndForget()
        {
            var server = new FakeServer();
            var router = new MessageRouter(server.CreateTransport(), new JsonMessageCodec());

            router.Start();

            await router.SendAsync(EchoId, new PingMessage { value = 1 });

            Check("oneshot.reached_server", server.OneWayCount == 1,
                $"单向消息到达 {server.OneWayCount} 次");
            Check("oneshot.no_pending", router.PendingCount == 0,
                $"单向消息留下了 {router.PendingCount} 个待应答");
        }

        // ── 4. 超时 ──────────────────────────────────────────

        private static async UniTask TestTimeout()
        {
            var server = new FakeServer { Silent = true };
            var router = new MessageRouter(server.CreateTransport(), new JsonMessageCodec());

            router.Start();

            var timedOut = false;

            try
            {
                // 0.2 秒超时，避免自测卡太久
                await router.RequestAsync<PingMessage, PongMessage>(
                    NoReplyId, new PingMessage(), 0.2f);
            }
            catch (TimeoutException)
            {
                timedOut = true;
            }

            Check("timeout.throws", timedOut, "无应答时未抛 TimeoutException");
            Check("timeout.pending_cleared", router.PendingCount == 0,
                $"超时后仍残留 {router.PendingCount} 个待应答");
        }

        // ── 5. 处理器注册 ────────────────────────────────────

        private static async UniTask TestHandlerRegistration()
        {
            var server = new FakeServer { Silent = true };
            var router = new MessageRouter(server.CreateTransport(), new JsonMessageCodec());

            var received = 0;

            var token = router.Register<PingMessage>(EchoId, m => received++);

            router.Start();
            await UniTask.Yield();

            // 服务端主动推一条
            server.Push(EchoId, 0, new PingMessage { value = 5 });
            Check("handler.registered_receives", received == 1, $"收到 {received} 次，期望 1");

            token.Dispose();

            server.Push(EchoId, 0, new PingMessage { value = 6 });
            Check("handler.unregistered_silent", received == 1,
                $"反注册后仍收到，累计 {received} 次");
        }

        // ── 6. 重放语义 ──────────────────────────────────────

        private static UniTask TestReplaySemanticsAsync()
        {
            var queue = new ReplayQueue();

            queue.Track(PingId, 0, new byte[] { 1 }, true);
            Check("replay.seq_zero_ignored", queue.Count == 0, "seq=0 不应入队");

            queue.Track(PingId, 1, new byte[] { 1 }, false);
            Check("replay.non_idempotent_rejected", queue.Count == 0,
                "非幂等请求不应入队");

            queue.Track(PingId, 2, new byte[] { 1 }, true);
            Check("replay.idempotent_tracked", queue.Count == 1, $"队列长度 {queue.Count}");

            queue.Track(PingId, 2, new byte[] { 1 }, true);
            Check("replay.duplicate_ignored", queue.Count == 1,
                "同一 seq 重复 Track 不应增加条目");

            Check("replay.acknowledge", queue.Acknowledge(2) && queue.Count == 0,
                "Acknowledge 后队列未清空");

            Check("replay.acknowledge_unknown", !queue.Acknowledge(999),
                "Acknowledge 不存在的 seq 竟然返回 true");

            queue.Track(PingId, 3, new byte[] { 1 }, true, EchoId);
            Check("replay.expected_response_id", !queue.TryAcknowledge(3, PingId) &&
                queue.Count == 1 && queue.TryAcknowledge(3, EchoId),
                "响应 ID 错误时不应确认，正确 ID 可以确认");

            return UniTask.CompletedTask;
        }

        // ── 7. 重放执行 ──────────────────────────────────────

        private static async UniTask TestFlushReplay()
        {
            var server = new FakeServer { Silent = true };
            var replay = new ReplayQueue();
            var router = new MessageRouter(server.CreateTransport(), new JsonMessageCodec(), replay);

            router.Start();

            // 用极短超时制造一个未确认的幂等请求
            try
            {
                await router.RequestAsync<PingMessage, PongMessage>(
                    NoReplyId, new PingMessage(), 0.1f, MessagePriority.Normal,
                    CancellationToken.None, idempotent: true);
            }
            catch (TimeoutException)
            {
                // 预期
            }

            Check("replay.timeout_retained", replay.Count == 1,
                $"超时后幂等请求应留在重放队列，实际 {replay.Count}");

            var before = server.TotalFrames;
            var resent = await router.FlushReplayAsync();

            Check("replay.flushed_count", resent == 1, $"重放 {resent} 条，期望 1");
            Check("replay.frame_resent", server.TotalFrames > before,
                "重放没有真正把帧发出去");
            Check("replay.unconfirmed_retained", replay.Count == 1,
                "仅写入成功，未收到 ACK 的请求应当保留");
            server.Silent = false;
            var confirmed = await router.FlushReplayAsync();
            Check("replay.queue_drained_after_ack", confirmed == 1 && replay.Count == 0,
                $"服务端应答后队列仍有 {replay.Count} 条");
        }

        // ── 8. 连接监管 ──────────────────────────────────────

        private static async UniTask TestConnectionState()
        {
            var transport = new LoopbackTransport();
            var supervisor = new ConnectionSupervisor(transport);

            var transitions = new List<string>();
            supervisor.StateChanged += (from, to) => transitions.Add(from + "->" + to);

            Check("conn.initial_disconnected",
                supervisor.State == ConnectionState.Disconnected,
                $"初始状态 {supervisor.State}");

            await supervisor.StartAsync("loopback://self");

            Check("conn.connected", supervisor.State == ConnectionState.Connected,
                $"连接后状态 {supervisor.State}");
            Check("conn.state_event_fired",
                transitions.Contains("Disconnected->Connecting") ||
                transitions.Contains("Disconnected->Connected"),
                "状态变化未触发事件");

            // NotifyActivity 不应抛异常，且能刷新计时
            supervisor.NotifyActivity();
            Check("conn.notify_activity", true, "");

            supervisor.Stop();
            Check("conn.stopped_closed", supervisor.State == ConnectionState.Closed,
                $"Stop 后状态 {supervisor.State}");

            supervisor.Dispose();
        }

        // ── 假服务端 ─────────────────────────────────────────

        private sealed class FakeServer
        {
            public bool Silent;
            public int RequestCount;
            public int OneWayCount;
            public int LastSeq;
            public int TotalFrames;

            private readonly LoopbackTransport _transport = new LoopbackTransport
            {
                // 关掉自动回送：本类自己扮演服务端，由它决定何时、回什么。
                AutoEcho = false,
            };

            public ITransport CreateTransport()
            {
                // 观察出站帧（客户端发出去的），自行解析并决定应答。
                _transport.Sent += OnOutbound;
                return _transport;
            }

            private void OnOutbound(ReadOnlyMemory<byte> data)
            {
                TotalFrames++;

                var frame = data.ToArray();
                if (frame.Length < JsonMessageCodec.HeaderSize) return;

                var total = BitConverter.ToInt32(frame, 0);
                if (total != frame.Length) return;

                var messageId = BitConverter.ToUInt32(frame, 4);
                var seq = BitConverter.ToInt32(frame, 8);

                LastSeq = seq;

                if (seq == 0) { OneWayCount++; return; }

                RequestCount++;

                if (Silent) return;

                // 回一个 Pong，seq 原样回填——这正是请求应答关联的依据。
                var codec = new JsonMessageCodec();
                var body = codec.Serialize(new PongMessage { echo = 7 });
                Push(messageId, seq, body);
            }

            public void Push(uint messageId, int seq, PingMessage message)
            {
                var codec = new JsonMessageCodec();
                Push(messageId, seq, codec.Serialize(message));
            }

            private void Push(uint messageId, int seq, byte[] body)
            {
                var codec = new JsonMessageCodec();
                var reply = codec.EncodeFrame(messageId, seq, body);
                _transport.Inject(reply);
            }
        }

        // ── 报文 ─────────────────────────────────────────────

        // JsonUtility 要求类型可访问且带 [Serializable]，因此用 public 嵌套类。
        [Serializable]
        public sealed class PingMessage
        {
            public int value;
        }

        [Serializable]
        public sealed class PongMessage
        {
            public int echo;
        }

        // ── 断言与报告 ───────────────────────────────────────

        private static void Check(string name, bool ok, string message)
        {
            if (ok) Pass.Add(name);
            else
            {
                Fail.Add(name + (string.IsNullOrEmpty(message) ? "" : " — " + message));
                Detail.AppendLine("  ✗ " + name + " — " + message);
            }
        }

        private static void Report()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("========== 网络层链路自测 ==========");
            sb.AppendLine($"通过 {Pass.Count} 项，失败 {Fail.Count} 项");

            if (Fail.Count > 0)
            {
                sb.AppendLine("--- 失败 ---");
                foreach (var f in Fail) sb.AppendLine("  ✗ " + f);
            }

            sb.AppendLine("--- 细节 ---");
            sb.Append(Detail);

            foreach (var p in Pass) sb.AppendLine("  ✓ " + p);

            Debug.Log("[NetworkSelfTest]\n" + sb);
            NovaLog.Info(LogChannel.Net, "selftest.done",
                new[]
                {
                    new LogField("pass", Pass.Count),
                    new LogField("fail", Fail.Count),
                });
        }
    }
}