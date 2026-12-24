using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Core.DI;
using Nova.Core.Logging;
using Nova.Framework.Network;
using NUnit.Framework;

namespace Nova.Framework.Tests
{
    public sealed class NetworkContractTests
    {
        [Serializable]
        public sealed class ValueDto
        {
            public int value;
        }

        // Complete the first write explicitly, then echo the remaining requests synchronously.
        private sealed class PausedTransport : ITransport, ITransportSession
        {
            private readonly UniTaskCompletionSource _resume = new UniTaskCompletionSource();
            private readonly JsonMessageCodec _codec = new JsonMessageCodec();
            public readonly List<uint> Sent = new List<uint>();
            public bool IsConnected => true;
            public event Action<ReadOnlyMemory<byte>> Received;
            public event Action SessionStarted;
            public UniTask ConnectAsync(string endpoint, CancellationToken ct)
            {
                SessionStarted?.Invoke();
                return UniTask.CompletedTask;
            }

            public async UniTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct)
            {
                Assert.IsTrue(_codec.TryDecodeFrame(frame, out var id, out var seq, out _));
                Sent.Add(id);
                if (Sent.Count == 1) await _resume.Task;
                if (seq != 0) Received?.Invoke(frame);
            }

            public void Inject(byte[] bytes) => Received?.Invoke(bytes);
            public void Resume() => _resume.TrySetResult();
            public void Close() => Resume();
            public void Dispose() => Close();
        }

        [Test]
        public void JsonFramesUseLittleEndianSignedSequenceAndBoundedSize()
        {
            var codec = new JsonMessageCodec();
            var bytes = codec.EncodeFrame(0xf1234567, -2, new byte[] { 123, 125 });
            CollectionAssert.AreEqual(new byte[]
            {
                14, 0, 0, 0, 0x67, 0x45, 0x23, 0xf1, 0xfe, 0xff, 0xff, 0xff, 123, 125
            }, bytes);
            Assert.IsTrue(codec.TryDecodeFrame(bytes, out var id, out var seq, out _));
            Assert.AreEqual(0xf1234567, id);
            Assert.AreEqual(-2, seq);
            bytes[0] = 13;
            Assert.IsFalse(codec.TryDecodeFrame(bytes, out _, out _, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                codec.EncodeFrame(1, 1, new byte[JsonMessageCodec.MaxFrameSize - JsonMessageCodec.HeaderSize + 1]));
        }

        [Test]
        public void RequestsAreStableWithinPriorityAndNormalWritesCannotStarve()
        {
            using var transport = new PausedTransport();
            using var router = new MessageRouter(transport, new JsonMessageCodec());
            var first = router.SendAsync(1, new ValueDto());
            var requests = new List<UniTask<ValueDto>>();
            for (var i = 2; i <= 8; i++)
                requests.Add(router.RequestAsync<ValueDto, ValueDto>((uint)i, new ValueDto { value = i },
                    priority: i <= 3 ? MessagePriority.Normal : MessagePriority.High));

            CollectionAssert.AreEqual(new uint[] { 1 }, transport.Sent);
            transport.Resume();
            first.GetAwaiter().GetResult();
            CollectionAssert.AreEqual(new uint[] { 1, 4, 5, 6, 7, 2, 8, 3 }, transport.Sent);
            for (var i = 0; i < requests.Count; i++)
                Assert.AreEqual(i + 2, requests[i].GetAwaiter().GetResult().value);
            Assert.AreEqual(0, router.PendingCount);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CanceledOrReplacedQueuedRequestsNeverSendOrReplay(bool reconnect)
        {
            using var transport = new PausedTransport();
            var replay = new ReplayQueue();
            using var router = new MessageRouter(transport, new JsonMessageCodec(), replay);
            using var cancel = new CancellationTokenSource();
            var first = router.SendAsync(1, new ValueDto());
            var second = router.RequestAsync<ValueDto, ValueDto>(2, new ValueDto(),
                ct: cancel.Token, idempotent: true);
            Assert.AreEqual(0, replay.Count);
            if (reconnect) transport.ConnectAsync("test", default).GetAwaiter().GetResult();
            else cancel.Cancel();

            Assert.Catch<OperationCanceledException>(() => second.GetAwaiter().GetResult());
            var third = router.SendAsync(3, new ValueDto());
            transport.Resume();
            first.GetAwaiter().GetResult();
            third.GetAwaiter().GetResult();
            CollectionAssert.AreEqual(new uint[] { 1, 3 }, transport.Sent);
            Assert.AreEqual(0, router.PendingCount);
            Assert.AreEqual(0, replay.Count);
        }

        [Test]
        public void QueuedReplayRechecksLateAcknowledgementImmediatelyBeforeWrite()
        {
            using var transport = new PausedTransport();
            var codec = new JsonMessageCodec();
            var replay = new ReplayQueue();
            using var router = new MessageRouter(transport, codec, replay);
            var first = router.SendAsync(1, new ValueDto());
            replay.Track(2, 17, codec.EncodeFrame(2, 17, null), true, 3);
            var flush = router.FlushReplayAsync();
            transport.Inject(codec.EncodeFrame(2, 17, null));
            Assert.AreEqual(1, replay.Count);
            transport.Inject(codec.EncodeFrame(3, 17, null));
            transport.Resume();
            first.GetAwaiter().GetResult();
            Assert.AreEqual(0, flush.GetAwaiter().GetResult());
            Assert.AreEqual(0, replay.Count);
            CollectionAssert.AreEqual(new uint[] { 1 }, transport.Sent);
        }

        [Test]
        public void DisabledNetworkModeRejectsWritesWithoutWaitingForTimeout()
        {
            using var services = new ServiceRegistry();
            new NetworkBootStep(NetworkMode.Disabled, "", false)
                .RunAsync(new BootContext(services, new GameLogger()), default).GetAwaiter().GetResult();
            var transport = services.Resolve<ITransport>();
            Assert.IsFalse(transport.IsConnected);
            Assert.Throws<InvalidOperationException>(() =>
                transport.SendAsync(new byte[12], default).GetAwaiter().GetResult());
        }
    }
}
