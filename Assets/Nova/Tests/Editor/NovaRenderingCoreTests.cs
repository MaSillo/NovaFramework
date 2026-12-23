using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Framework.Assets;
using Nova.Framework.Rendering;
using Nova.Framework.Services;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;
using Tier = Nova.Framework.Rendering.NovaRenderQualityTier;

namespace Nova.Framework.Tests
{
    public sealed class NovaRenderingCoreTests
    {
        private readonly List<Object> _objects = new();

        private sealed class DisposeProbe : System.IDisposable
        {
            public bool Disposed;
            public void Dispose() => Disposed = true;
        }

        private Camera CameraForTest()
        {
            var go = new GameObject("Nova test camera");
            _objects.Add(go);
            var camera = go.AddComponent<Camera>();
            camera.enabled = false;
            return camera;
        }

        private NovaRenderProfile NewProfile()
        {
            var profile = ScriptableObject.CreateInstance<NovaRenderProfile>();
            _objects.Add(profile);
            return profile;
        }

        [TearDown]
        public void CleanUp()
        {
            foreach (var item in _objects)
                if (item) Object.DestroyImmediate(item);
            _objects.Clear();
        }

        [Test]
        public void SwitchingTiersUpdatesRegisteredCamerasAndRestoresOriginals()
        {
            var initial = (Application.targetFrameRate, QualitySettings.vSyncCount, QualitySettings.antiAliasing,
                QualitySettings.shadows, QualitySettings.shadowDistance, QualitySettings.shadowCascades,
                QualitySettings.lodBias, QualitySettings.maximumLODLevel);
            var camera = CameraForTest();
            camera.allowHDR = false;
            camera.allowMSAA = true;
            camera.allowDynamicResolution = false;
            var profile = NewProfile();
            using var service = new BuiltinRenderService();
            var changes = new List<Tier>();
            service.TierChanged += changes.Add;
            service.RegisterCamera(camera);
            Assert.IsFalse(service.SetQualityTier(Tier.Medium));
            Assert.IsTrue(service.ApplyProfile(profile, Tier.Low));
            Assert.AreEqual(profile.Low.TargetFrameRate, Application.targetFrameRate);
            Assert.AreEqual(profile.Low.LodBias, QualitySettings.lodBias, .001f);
            Assert.IsFalse(camera.allowMSAA);
            Assert.IsTrue(service.DynamicResolutionEnabled);
            Assert.IsFalse(service.SetRenderScale(float.NaN));
            Assert.IsTrue(service.SetRenderScale(.8f));
            service.RegisterCamera(camera); // a duplicate registration must not overwrite the backup
            Assert.IsTrue(service.SetQualityTier(Tier.High));
            Assert.AreEqual(Tier.High, service.ActiveTier);
            Assert.IsTrue(camera.allowHDR);
            Assert.IsTrue(camera.allowMSAA);
            Assert.IsFalse(service.SetRenderScale(.75f));
            Assert.IsFalse(service.SetQualityTier((Tier)99));
            CollectionAssert.AreEqual(new[] { Tier.Low, Tier.High }, changes);
            service.Dispose();
            Assert.IsFalse(camera.allowHDR);
            Assert.IsTrue(camera.allowMSAA);
            Assert.IsFalse(camera.allowDynamicResolution);
            Assert.AreEqual(initial, (Application.targetFrameRate, QualitySettings.vSyncCount,
                QualitySettings.antiAliasing, QualitySettings.shadows, QualitySettings.shadowDistance,
                QualitySettings.shadowCascades, QualitySettings.lodBias, QualitySettings.maximumLODLevel));
            Assert.IsFalse(service.ApplyProfile(profile));
        }

        [Test]
        public void BootstrapFailureReleasesPartiallyRegisteredServicesAfterFailureCallback()
        {
            var host = new GameObject("Nova bootstrap failure test");
            host.SetActive(false);
            _objects.Add(host);
            var bootstrap = host.AddComponent<GameBootstrap>();
            var probe = new DisposeProbe();
            var registry = typeof(GameBootstrap).GetProperty("Services").GetValue(bootstrap);
            var registryType = registry.GetType();
            registryType.GetMethod("RegisterNamed").Invoke(registry, new object[] { "partial.test", probe });
            var callbackSawService = false;
            bootstrap.OnBootFailed += _ => callbackSawService =
                (bool)registryType.GetMethod("Contains").Invoke(registry, new object[] { "partial.test" });

            typeof(GameBootstrap).GetMethod("Fail", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(bootstrap, new object[] { "forced test failure", null });

            Assert.IsTrue(callbackSawService, "Failure callback should run before partial startup services are released.");
            Assert.IsTrue(probe.Disposed, "Partially registered services must be disposed on startup failure.");
            Assert.IsFalse((bool)registryType.GetMethod("Contains").Invoke(registry, new object[] { "partial.test" }));
        }

        [Test]
        public void PreferencesRememberTheRequestedTierIncludingAutoAndIgnoreInvalidValues()
        {
            var key = "Nova.Tests.Tier." + Guid.NewGuid().ToString("N");
            var profile = NewProfile();
            try
            {
                using (var first = new BuiltinRenderService(key))
                {
                    Assert.AreEqual(Tier.Medium, first.SavedOrDefault(Tier.Medium));
                    first.ApplyProfile(profile, Tier.Low);
                    Assert.IsFalse(PlayerPrefs.HasKey(key));
                    Assert.IsTrue(first.SetQualityTier(Tier.High, remember: true));
                    Assert.IsTrue(first.SetQualityTier(Tier.Low));
                }
                using var next = new BuiltinRenderService(key);
                Assert.AreEqual(Tier.High, next.SavedOrDefault(Tier.Medium));
                next.ApplyProfile(profile, Tier.High);
                next.SetQualityTier(Tier.Auto, remember: true);
                Assert.AreEqual(Tier.Auto, next.RequestedTier);
                Assert.AreNotEqual(Tier.Auto, next.ActiveTier);
                Assert.AreEqual(Tier.Auto, next.SavedOrDefault(Tier.Medium));
                PlayerPrefs.SetInt(key, 50);
                Assert.AreEqual(Tier.Medium, next.SavedOrDefault(Tier.Medium));
            }
            finally
            {
                PlayerPrefs.DeleteKey(key);
                PlayerPrefs.Save();
            }
        }

        [Test]
        public void WorldReplacementCancelsOldMoveAndRestoresWhenLastRoleDetaches()
        {
            var first = CameraForTest();
            var second = CameraForTest();
            first.allowHDR = second.allowHDR = true;
            using var render = new BuiltinRenderService();
            render.ApplyProfile(NewProfile(), Tier.Medium);
            using var rig = new CameraRigService(render);
            Assert.IsTrue(rig.SetWorldCamera(first));
            Assert.IsTrue(rig.RegisterCamera(NovaCameraRole.FX, first));
            Assert.IsFalse(first.allowHDR);
            int calls = 0;
            rig.MoveWorldCameraTo(Vector3.up, Quaternion.identity, 72f, 2f, () => calls++);
            rig.SetWorldCamera(second);
            rig.Tick(3f);
            Assert.AreEqual(0, calls);
            Assert.IsFalse(rig.IsMoving);
            Assert.AreEqual(Vector3.zero, second.transform.position);
            Assert.IsFalse(rig.UnregisterCamera(NovaCameraRole.World, first));
            Assert.IsFalse(first.allowHDR);
            Assert.IsTrue(rig.UnregisterCamera(NovaCameraRole.FX, first));
            Assert.IsTrue(first.allowHDR);
            Assert.IsFalse(second.allowHDR);
            rig.Dispose();
            Assert.IsTrue(second.allowHDR);
            Assert.IsFalse(rig.SetWorldCamera(first));
        }

        [Test]
        public void FollowAndTransitionUseOnePoseOwnerAndCompleteOnlyOnce()
        {
            using var rig = new CameraRigService();
            var camera = CameraForTest();
            var target = CameraForTest().transform;
            camera.fieldOfView = 40;
            target.position = new Vector3(2, 0, 4);
            rig.SetWorldCamera(camera);
            rig.Follow(target, Vector3.back * 4, Vector3.zero, 0f);
            rig.Tick(.25f);
            Assert.AreEqual(new Vector3(2, 0, 0), camera.transform.position);
            Assert.AreEqual(Vector3.forward, camera.transform.forward);
            int calls = 0;
            var rotation = Quaternion.Euler(0, 90, 0);
            rig.MoveWorldCameraTo(new Vector3(6, 0, 0), rotation, 60, 1f, () => calls++);
            target.position = Vector3.zero;
            rig.Tick(.5f);
            Assert.AreEqual(4f, camera.transform.position.x, .001f);
            Assert.AreEqual(50f, camera.fieldOfView, .001f);
            rig.Tick(.5f);
            rig.Tick(1f);
            Assert.AreEqual(1, calls);
            Assert.AreEqual(6f, camera.transform.position.x, .001f);
            Assert.Less(Quaternion.Angle(rotation, camera.transform.rotation), .1f);
            rig.MoveWorldCameraTo(Vector3.zero, Quaternion.identity, 65, 0f, () => calls++);
            Assert.AreEqual(2, calls);
            Assert.AreEqual(Vector3.zero, camera.transform.position);
        }

        [Test]
        public void CameraAspectFitsBothAxesAndRejectsInvalidRequests()
        {
            using var rig = new CameraRigService();
            var camera = CameraForTest();
            const NovaCameraRole role = NovaCameraRole.UI;
            rig.RegisterCamera(role, camera);
            Assert.IsTrue(rig.SetLayer(role, 1 << 5, 3f));
            Assert.AreEqual(1 << 5, camera.cullingMask);
            Assert.AreEqual(3f, camera.depth);
            Assert.IsTrue(rig.FitAspect(role, 1f, 2f));
            Assert.AreEqual(new Rect(.25f, 0f, .5f, 1f), camera.rect);
            Assert.IsTrue(rig.FitAspect(role, 2f, 1f));
            Assert.IsFalse(rig.FitAspect(role, 0f, 1f));
            Assert.AreEqual(new Rect(0f, .25f, 1f, .5f), camera.rect);
            camera.orthographic = true;
            Assert.IsFalse(rig.SetFieldOfView(role, 70f));
            Object.DestroyImmediate(camera.gameObject);
            rig.Tick(0f);
            Assert.IsNull(rig.UICamera);
        }

        // Ignores cancellation intentionally, so the scope itself must release late arrivals.
        private sealed class DeferredAssets : IAssetService
        {
            private sealed class Handle<T> : IAssetHandle<T> where T : Object
            {
                public string Key { get; }
                public T Asset { get; }
                Object IAssetHandle.Asset => Asset;
                public int RefCount { get; private set; } = 1;
                public bool IsValid => RefCount > 0 && Asset;
                private readonly DeferredAssets _owner;
                public Handle(string key, T value, DeferredAssets owner)
                {
                    Key = key;
                    Asset = value;
                    _owner = owner;
                    ++owner.LoadedCount;
                }
                public IAssetHandle Retain() => throw new NotSupportedException();
                public void Dispose()
                {
                    if (--RefCount == 0) --_owner.LoadedCount;
                    else throw new InvalidOperationException("Handle released twice.");
                }
            }

            public readonly UniTaskCompletionSource<bool> Gate = new();
            public int LoadedCount { get; private set; }
            private readonly Object _asset;
            public DeferredAssets(Object asset) => _asset = asset;
            public async UniTask<IAssetHandle<T>> LoadAsync<T>(string key, CancellationToken ct = default) where T : Object
            {
                if (key == "wait") await Gate.Task;
                if (key == "missing") throw new InvalidOperationException("No such test asset.");
                return new Handle<T>(key, (T)_asset, this);
            }
            public UniTask PreloadAsync(string key, CancellationToken ct = default)
                => throw new NotSupportedException();
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ClosedOrCancelledScopeReturnsLateAssetEvenWhenProviderIgnoresCancellation(bool close)
        {
            var assets = new DeferredAssets(NewProfile());
            using var scope = new AssetScope("level", assets);
            using var cancellation = new CancellationTokenSource();
            var task = scope.LoadAsync<NovaRenderProfile>("wait", cancellation.Token);
            if (close) scope.Dispose();
            else cancellation.Cancel();
            assets.Gate.TrySetResult(true);
            Assert.Catch<OperationCanceledException>(() => task.GetAwaiter().GetResult());
            Assert.AreEqual(0, scope.HandleCount);
            Assert.AreEqual(0, assets.LoadedCount);
        }

        [Test]
        public void ScenePreloadRollsBackOnlyFailedBatchAndCloseKeepsOtherScopes()
        {
            var assets = new DeferredAssets(NewProfile());
            using var scopes = new AssetScopeService(assets);
            using var flow = new SceneFlowService(scopes);
            var global = scopes.GetOrCreate("session");
            var shared = global.LoadAsync<Object>("shared").GetAwaiter().GetResult();
            var scene = flow.GetSceneScope("Assets/Scenes/City.unity");
            Assert.AreSame(scene, flow.GetSceneScope("City"));
            scene.PreloadAsync(new[] { "sun", "ground" }).GetAwaiter().GetResult();
            Assert.Throws<InvalidOperationException>(() =>
                scene.PreloadAsync(new[] { "light", "missing" }).GetAwaiter().GetResult());
            Assert.AreEqual(2, scene.HandleCount);
            Assert.AreEqual(3, assets.LoadedCount);
            Assert.IsTrue(scopes.Close(scene.Key));
            Assert.IsTrue(scene.IsDisposed);
            Assert.IsFalse(scopes.TryGet(scene.Key, out _));
            Assert.AreEqual(1, assets.LoadedCount);
            Assert.IsTrue(global.Release(shared));
            Assert.IsFalse(global.Release(shared));
            Assert.AreEqual(0, assets.LoadedCount);
        }

        [Test]
        public void CancellationAtFirstProgressEventReleasesSceneGateBeforeEngineLoad()
        {
            using var scopes = new AssetScopeService(new DeferredAssets(NewProfile()));
            using var flow = new SceneFlowService(scopes);
            using var cancellation = new CancellationTokenSource();
            var original = flow.ActiveScene;
            flow.ProgressChanged += (_, progress) =>
            {
                if (progress == 0f) cancellation.Cancel();
            };
            Assert.Catch<OperationCanceledException>(() =>
                flow.LoadAsync("NeverLoadedInEditMode", ct: cancellation.Token).GetAwaiter().GetResult());
            Assert.IsFalse(flow.IsTransitioning);
            Assert.AreEqual(original, flow.ActiveScene);
            Assert.AreEqual(0, scopes.ScopeCount);
            Assert.IsFalse(flow.UnloadAsync("NeverLoadedInEditMode").GetAwaiter().GetResult());
        }
    }
}
