using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Framework.Assets;
using Nova.Framework.Rendering;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class VfxOrchestratorEditModeTests
    {
        private sealed class Provider : IRevisionedAssetProvider
        {
            internal GameObject Prefab;
            internal int Releases;
            internal readonly Dictionary<string, UniTaskCompletionSource<AssetProviderLease>> Pending =
                new Dictionary<string, UniTaskCompletionSource<AssetProviderLease>>();

            public string GetRevision(string key) => "test";
            internal AssetProviderLease Lease() => new AssetProviderLease(Prefab, "test", () => Releases++);
            public UniTask<AssetProviderLease> LoadLeaseAsync(string key, Type assetType, CancellationToken ct)
            {
                if (Pending.TryGetValue(key, out var pending)) return pending.Task;
                if (key == "Assets/fx/fail") return UniTask.FromException<AssetProviderLease>(new InvalidOperationException("fixture load failure"));
                return UniTask.FromResult(Lease());
            }
            public UniTask<Object> LoadAsync(string key, Type assetType, CancellationToken ct) => throw new NotSupportedException();
            public void Unload(string key) => throw new NotSupportedException();
        }

        private Scene _scene;
        private GameObject _prefab;
        private GameObject _anchor;
        private Provider _provider;
        private AssetService _assets;
        private VfxService _vfx;
        private VfxOrchestrator _orchestrator;

        [SetUp]
        public void SetUp()
        {
            _scene = EditorSceneManager.NewPreviewScene();
            _prefab = new GameObject("Orchestration fixture");
            SceneManager.MoveGameObjectToScene(_prefab, _scene);
            _prefab.SetActive(false);
            _anchor = new GameObject("Orchestration anchor");
            SceneManager.MoveGameObjectToScene(_anchor, _scene);
            _provider = new Provider { Prefab = _prefab };
            _assets = new AssetService(_provider, policy: AssetCachePolicy.Immediate());
            _vfx = new VfxService(_assets);
            _orchestrator = new VfxOrchestrator(_vfx);
        }

        [TearDown]
        public void TearDown()
        {
            _orchestrator.Dispose();
            _vfx.Dispose();
            _assets.Dispose();
            if (_anchor) Object.DestroyImmediate(_anchor);
            if (_prefab) Object.DestroyImmediate(_prefab);
            if (_scene.isLoaded) EditorSceneManager.ClosePreviewScene(_scene);
        }

        private VfxPlayRequest Request(string key = "fx/spark", float duration = 0f,
            VfxPlayOptions options = default) => new VfxPlayRequest(key, Vector3.one,
            Quaternion.identity, _anchor.transform, options, duration);

        [Test]
        public void RequestsValidateKeysAndDurationsAndStepsValidateDelays()
        {
            Assert.Throws<ArgumentNullException>(() => new VfxOrchestrator(null));
            Assert.Throws<ArgumentException>(() => Request(" "));
            Assert.Throws<ArgumentOutOfRangeException>(() => Request(duration: -1f));
            Assert.Throws<ArgumentOutOfRangeException>(() => Request(duration: float.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => Request(duration: float.PositiveInfinity));
            Assert.Throws<ArgumentOutOfRangeException>(() => new VfxSequenceStep(Request(), delayBefore: -1f));
            Assert.Throws<ArgumentNullException>(() => VfxPlayRequest.At("fx/spark", null));
            Assert.Catch<ArgumentException>(() => _orchestrator.PlayDelayedAsync(default, 0).GetAwaiter().GetResult());
            Assert.Catch<ArgumentOutOfRangeException>(() => _orchestrator.PlayDelayedAsync(Request(), -1).GetAwaiter().GetResult());
        }

        [Test]
        public void DelayedPlaybackRegistersBeforeCallbackAndUnregistersOnNaturalReturn()
        {
            var started = 0;
            var handle = _orchestrator.PlayDelayedAsync(Request(duration: .25f), 0f,
                value => { started++; Assert.AreEqual(1, _orchestrator.ActiveCount); }).GetAwaiter().GetResult();
            Assert.AreEqual(1, started);
            Assert.IsTrue(handle.IsPlaying);
            _vfx.Tick(.25f);
            Assert.IsFalse(handle.IsPlaying);
            Assert.AreEqual(0, _orchestrator.ActiveCount);
        }

        [Test]
        public void RequestDurationCapsAnExistingLongerTimeout()
        {
            var handle = _orchestrator.PlayDelayedAsync(Request(duration: .25f,
                options: new VfxPlayOptions { Timeout = 2f }), 0f).GetAwaiter().GetResult();
            _vfx.Tick(.25f);
            Assert.IsFalse(handle.IsPlaying);
        }

        [Test]
        public void StartedCallbackFailureReturnsItsHandle()
        {
            Assert.Catch<InvalidOperationException>(() => _orchestrator.PlayDelayedAsync(Request(), 0f,
                _ => throw new InvalidOperationException("callback fixture")).GetAwaiter().GetResult());
            Assert.AreEqual(0, _orchestrator.ActiveCount);
            Assert.AreEqual(0, _vfx.ActiveCount);
        }

        [Test]
        public void ParallelPlaybackIsOwnedAndStopAllAllowsAnotherOperation()
        {
            var handles = _orchestrator.PlayParallelAsync(new[] { Request(), Request() }).GetAwaiter().GetResult();
            Assert.AreEqual(2, handles.Length);
            Assert.AreEqual(2, _orchestrator.ActiveCount);
            handles[0].Dispose();
            Assert.AreEqual(1, _orchestrator.ActiveCount);
            _orchestrator.StopAll();
            Assert.IsFalse(handles[1].IsPlaying);
            Assert.AreEqual(0, _orchestrator.ActiveCount);
            var restarted = _orchestrator.PlayDelayedAsync(Request(), 0f).GetAwaiter().GetResult();
            Assert.IsTrue(restarted.IsPlaying);
        }

        [UnityTest]
        public IEnumerator ParallelFailureReturnsStartedHandlesAndDisposesLateAcquisitions()
        {
            var pending = new UniTaskCompletionSource<AssetProviderLease>();
            _provider.Pending.Add(AssetService.NormalizeKey("fx/pending"), pending);
            var task = _orchestrator.PlayParallelAsync(new[] { Request(), Request("fx/pending"), Request("fx/fail") });
            for (var frame = 0; task.Status == UniTaskStatus.Pending && frame < 120; frame++) yield return null;
            Assert.AreEqual(UniTaskStatus.Faulted, task.Status, "The parallel load failure was not propagated.");
            Assert.Catch<InvalidOperationException>(() => task.GetAwaiter().GetResult());
            pending.TrySetResult(_provider.Lease());
            for (var frame = 0; _provider.Releases < 1 && frame < 120; frame++) yield return null;
            Assert.AreEqual(0, _vfx.ActiveCount);
            Assert.AreEqual(0, _orchestrator.ActiveCount);
            _vfx.Trim();
            Assert.AreEqual(0, _assets.LoadedCount);
            Assert.AreEqual(2, _provider.Releases);
        }

        [UnityTest]
        public IEnumerator StopAllCancelsAnInFlightProviderAndPreventsLatePlayback()
        {
            var pending = new UniTaskCompletionSource<AssetProviderLease>();
            _provider.Pending.Add(AssetService.NormalizeKey("fx/pending"), pending);
            var task = _orchestrator.PlayDelayedAsync(Request("fx/pending"), 0f);
            Assert.AreEqual(UniTaskStatus.Pending, task.Status);
            _orchestrator.StopAll();
            pending.TrySetResult(_provider.Lease());
            for (var frame = 0; task.Status == UniTaskStatus.Pending && frame < 120; frame++) yield return null;
            Assert.AreEqual(UniTaskStatus.Canceled, task.Status, "Stopping the operation did not propagate cancellation.");
            Assert.Catch<OperationCanceledException>(() => task.GetAwaiter().GetResult());
            Assert.AreEqual(0, _orchestrator.ActiveCount + _vfx.ActiveCount + _vfx.IdleCount);
            Assert.AreEqual(0, _assets.LoadedCount);
            Assert.AreEqual(1, _provider.Releases);
        }

        [Test]
        public void SequenceRunsCallbacksInOrderAndReleasesEveryStep()
        {
            var order = new List<string>();
            var steps = new[]
            {
                new VfxSequenceStep(Request(duration: .25f), onStarted: _ => { order.Add("start-a"); _vfx.Tick(.25f); },
                    onCompleted: _ => order.Add("end-a")),
                new VfxSequenceStep(Request(duration: .25f), onStarted: _ => { order.Add("start-b"); _vfx.Tick(.25f); },
                    onCompleted: _ => order.Add("end-b")),
            };
            _orchestrator.PlaySequenceAsync(steps).GetAwaiter().GetResult();
            CollectionAssert.AreEqual(new[] { "start-a", "end-a", "start-b", "end-b" }, order);
            Assert.AreEqual(0, _orchestrator.ActiveCount + _vfx.ActiveCount);
            _vfx.Trim();
            Assert.AreEqual(0, _assets.LoadedCount);
        }

        [Test]
        public void SequenceFailureReportsErrorAndReleasesCurrentPlayback()
        {
            Exception reported = null;
            var steps = new[] { new VfxSequenceStep(Request(), onStarted: _ => throw new InvalidOperationException("step fixture")) };
            Assert.Catch<InvalidOperationException>(() => _orchestrator.PlaySequenceAsync(steps,
                error => reported = error).GetAwaiter().GetResult());
            Assert.IsInstanceOf<InvalidOperationException>(reported);
            Assert.AreEqual(0, _orchestrator.ActiveCount + _vfx.ActiveCount);
        }

        [Test]
        public void DisposeStopsHandlesIsIdempotentAndRejectsNewOperations()
        {
            var handle = _orchestrator.PlayDelayedAsync(Request(), 0f).GetAwaiter().GetResult();
            _orchestrator.Dispose();
            _orchestrator.Dispose();
            Assert.IsFalse(handle.IsPlaying);
            Assert.Catch<ObjectDisposedException>(() => _orchestrator.PlayDelayedAsync(Request(), 0f).GetAwaiter().GetResult());
            Assert.Catch<ObjectDisposedException>(() => _orchestrator.PlayParallelAsync(Array.Empty<VfxPlayRequest>()).GetAwaiter().GetResult());
        }

        [UnityTest]
        public IEnumerator ParallelAutoDisposeWaitsUntilTheSharedServiceReturnsAllPlaybacks()
        {
            var task = _orchestrator.PlayParallelAsync(new[] { Request(duration: .25f), Request(duration: .5f) }, autoDispose: true);
            Assert.AreEqual(UniTaskStatus.Pending, task.Status);
            _vfx.Tick(.25f);
            Assert.AreEqual(1, _vfx.ActiveCount);
            _vfx.Tick(.25f);
            for (var frame = 0; task.Status == UniTaskStatus.Pending && frame < 120; frame++) yield return null;
            Assert.AreNotEqual(UniTaskStatus.Pending, task.Status, "Orchestration wait did not complete.");
            var handles = task.GetAwaiter().GetResult();
            Assert.IsFalse(handles[0].IsPlaying || handles[1].IsPlaying);
            Assert.AreEqual(0, _orchestrator.ActiveCount);
        }

        [UnityTest]
        public IEnumerator CancellationDuringParallelWaitReturnsAllHandles()
        {
            using var cancellation = new CancellationTokenSource();
            var task = _orchestrator.PlayParallelAsync(new[] { Request(), Request() }, autoDispose: true, ct: cancellation.Token);
            cancellation.Cancel();
            for (var frame = 0; task.Status == UniTaskStatus.Pending && frame < 120; frame++) yield return null;
            Assert.AreNotEqual(UniTaskStatus.Pending, task.Status, "Canceled operation remained pending.");
            Assert.Catch<OperationCanceledException>(() => task.GetAwaiter().GetResult());
            Assert.AreEqual(0, _orchestrator.ActiveCount + _vfx.ActiveCount);
        }

        [UnityTest]
        public IEnumerator StopAllCancelsDelayWithoutStartingAPlayback()
        {
            var task = _orchestrator.PlayDelayedAsync(Request(), 30f);
            _orchestrator.StopAll();
            for (var frame = 0; task.Status == UniTaskStatus.Pending && frame < 120; frame++) yield return null;
            Assert.AreNotEqual(UniTaskStatus.Pending, task.Status, "Canceled delay remained pending.");
            Assert.Catch<OperationCanceledException>(() => task.GetAwaiter().GetResult());
            Assert.AreEqual(0, _orchestrator.ActiveCount + _vfx.ActiveCount + _assets.LoadedCount);
        }

        [Test]
        public void MonoSequenceSupportsSharedServiceEventsAndMonoScriptSerialization()
        {
            var sequence = _anchor.AddComponent<NovaVfxSequence>();
            sequence.Initialize(_vfx);
            sequence.Steps.Add(new VfxSequenceCue { AssetKey = "fx/spark", Duration = .25f });
            var started = 0;
            var completed = 0;
            sequence.StepStarted += _ => { started++; _vfx.Tick(.25f); };
            sequence.Completed += () => completed++;
            var script = MonoScript.FromMonoBehaviour(sequence);
            Assert.AreEqual(typeof(NovaVfxSequence), script.GetClass());
            sequence.PlayAsync().GetAwaiter().GetResult();
            Assert.AreEqual(1, started);
            Assert.AreEqual(1, completed);
            Assert.IsFalse(sequence.IsPlaying);
            Assert.AreEqual(0, _vfx.ActiveCount);
        }

        [Test]
        public void MonoSequenceDisableCallbackCancelsItsOperationAndKeepsTheSharedServiceUsable()
        {
            var sequence = _anchor.AddComponent<NovaVfxSequence>();
            sequence.Initialize(_vfx);
            sequence.Steps.Add(new VfxSequenceCue { AssetKey = "fx/spark" });
            sequence.StepStarted += _ =>
            {
                sequence.enabled = false;
                // EditMode does not reliably dispatch MonoBehaviour lifecycle messages.
                // Invoke the same cleanup callback directly because SendMessage rejects a disabled behaviour.
                typeof(NovaVfxSequence)
                    .GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(sequence, null);
            };
            var task = sequence.PlayAsync();
            Assert.Catch<OperationCanceledException>(() => task.GetAwaiter().GetResult());
            Assert.IsFalse(sequence.IsPlaying);
            Assert.AreEqual(0, _vfx.ActiveCount);
            var independent = _vfx.PlayAsync("fx/spark", Vector3.zero, Quaternion.identity, _anchor.transform).GetAwaiter().GetResult();
            Assert.IsTrue(independent.IsPlaying);
        }
    }
}
