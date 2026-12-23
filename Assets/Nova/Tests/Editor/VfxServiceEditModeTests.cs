using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Framework.Assets;
using Nova.Framework.Rendering;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class VfxServiceEditModeTests
    {
        private sealed class Provider : IRevisionedAssetProvider
        {
            public GameObject Prefab;
            public string Revision = "v1";
            public int Releases;
            public UniTaskCompletionSource<AssetProviderLease> Pending;
            public Material Material;

            public string GetRevision(string key) => Revision;
            public AssetProviderLease Lease(Object asset = null) => new(asset ? asset : Prefab, Revision, () => Releases++);
            public UniTask<AssetProviderLease> LoadLeaseAsync(string key, Type assetType, CancellationToken ct)
                => Pending?.Task ?? UniTask.FromResult(Lease(assetType == typeof(Material) ? Material : Prefab));
            public UniTask<Object> LoadAsync(string key, Type assetType, CancellationToken ct)
                => throw new NotSupportedException();
            public void Unload(string key) => throw new NotSupportedException();
        }

        private Provider _provider;
        private AssetService _assets;
        private VfxService _vfx;
        private GameObject _prefab;

        [SetUp]
        public void SetUp()
        {
            _prefab = new GameObject("Test VFX");
            _prefab.SetActive(false);
            _provider = new Provider { Prefab = _prefab };
            _assets = new AssetService(_provider, policy: AssetCachePolicy.Immediate());
            _vfx = new VfxService(_assets);
        }

        [TearDown]
        public void TearDown()
        {
            _vfx.Dispose();
            _assets.Dispose();
            if (_provider.Prefab != _prefab) Object.DestroyImmediate(_provider.Prefab);
            Object.DestroyImmediate(_prefab);
        }

        private VfxHandle Play(float timeout = 0f, Transform parent = null) =>
            _vfx.PlayAsync("FX/Spark.prefab", Vector3.one, Quaternion.identity, parent, timeout)
                .GetAwaiter().GetResult();

        [Test]
        public void ManualAndTimedReturnsKeepOneLeaseUntilTrim()
        {
            var first = Play();
            var instance = first.Instance;
            _vfx.Tick(100);
            Assert.IsTrue(first.IsPlaying);
            first.Dispose();
            Assert.IsFalse(first.IsPlaying);
            Assert.AreEqual(1, _vfx.IdleCount);
            Assert.AreEqual(1, _assets.LoadedCount);

            var second = Play(1f);
            Assert.AreSame(instance, second.Instance);
            first.Dispose();
            _vfx.Tick(.5f);
            _vfx.Trim();
            Assert.IsTrue(second.IsPlaying);
            _vfx.Tick(.5f);
            Assert.IsFalse(second.IsPlaying);
            _vfx.Trim();
            Assert.AreEqual(0, _assets.LoadedCount);
            Assert.AreEqual(1, _provider.Releases);
        }

        [Test]
        public void DeadChildParticleReturnsItsRootToThePool()
        {
            var child = new GameObject("Particle");
            child.transform.SetParent(_prefab.transform);
            var particle = child.AddComponent<ParticleSystem>();
            var main = particle.main;
            main.playOnAwake = false;
            main.stopAction = ParticleSystemStopAction.Destroy;
            var handle = Play();
            var clone = handle.Instance.GetComponentInChildren<ParticleSystem>();
            Assert.AreEqual(ParticleSystemStopAction.None, clone.main.stopAction);
            clone.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            _vfx.Tick(.1f);
            Assert.AreEqual(0, _vfx.ActiveCount);
            Assert.AreEqual(1, _vfx.IdleCount);
        }

        [Test]
        public void EffectItemOptionsApplyAndRestoreSortingMaskScaleAndSpeed()
        {
            var child = new GameObject("Particle");
            child.transform.SetParent(_prefab.transform);
            child.transform.localScale = new Vector3(2f, 3f, 4f);
            var particle = child.AddComponent<ParticleSystem>();
            var main = particle.main;
            main.playOnAwake = false;
            main.simulationSpeed = 1.5f;
            var renderer = child.GetComponent<ParticleSystemRenderer>();
            renderer.maskInteraction = SpriteMaskInteraction.None;

            var options = VfxPlayOptions.Default;
            options.OverrideScale = true;
            options.Scale = new Vector3(2f, 2f, 2f);
            options.ScaleMode = VfxScaleMode.RootAndParticleRenderers;
            options.OverrideSortingOrder = true;
            options.SortingOrder = 1234;
            options.OverrideMaskInteraction = true;
            options.MaskInteraction = SpriteMaskInteraction.VisibleInsideMask;
            options.OverridePlaybackSpeed = true;
            options.PlaybackSpeed = 2f;

            var handle = _vfx.PlayAsync("FX/Spark.prefab", Vector3.zero, Quaternion.identity,
                null, options).GetAwaiter().GetResult();
            var clone = handle.Instance;
            var cloneParticle = clone.GetComponentInChildren<ParticleSystem>();
            var cloneRenderer = clone.GetComponentInChildren<ParticleSystemRenderer>();
            Assert.AreEqual(new Vector3(2f, 2f, 2f), clone.transform.localScale);
            Assert.AreEqual(new Vector3(4f, 6f, 8f), cloneRenderer.transform.localScale);
            Assert.AreEqual(SpriteMaskInteraction.VisibleInsideMask, cloneRenderer.maskInteraction);
            Assert.AreEqual(3f, cloneParticle.main.simulationSpeed);
            Assert.AreEqual(1234, clone.GetComponent<SortingGroup>().sortingOrder);
            Assert.IsTrue(handle.Replay());

            handle.Dispose();
            var reused = Play();
            Assert.AreSame(clone, reused.Instance);
            Assert.AreEqual(Vector3.one, reused.Instance.transform.localScale);
            Assert.AreEqual(new Vector3(2f, 3f, 4f),
                reused.Instance.GetComponentInChildren<ParticleSystemRenderer>().transform.localScale);
            Assert.AreEqual(SpriteMaskInteraction.None,
                reused.Instance.GetComponentInChildren<ParticleSystemRenderer>().maskInteraction);
            Assert.AreEqual(1.5f, reused.Instance.GetComponentInChildren<ParticleSystem>().main.simulationSpeed);
            Assert.IsFalse(reused.Instance.GetComponent<SortingGroup>().enabled);
        }

        [Test]
        public void EffectActiveTogglesObjectWithoutReturningPlaybackWhileSetActiveStillReturnsIt()
        {
            var handle = Play(.25f);
            var instance = handle.Instance;

            Assert.IsTrue(handle.SetEffectActive(false));
            Assert.IsFalse(instance.activeSelf);
            _vfx.Tick(5f);
            Assert.AreEqual(1, _vfx.ActiveCount);
            Assert.AreEqual(0, _vfx.IdleCount);
            Assert.AreSame(instance, handle.Instance);

            Assert.IsTrue(handle.SetEffectActive(true));
            Assert.IsTrue(instance.activeSelf);
            _vfx.Tick(.1f);
            Assert.IsTrue(handle.IsPlaying);
            _vfx.Tick(.15f);
            Assert.IsFalse(handle.IsPlaying);
            Assert.AreEqual(1, _vfx.IdleCount);

            var pooledHandle = Play();
            Assert.IsTrue(pooledHandle.SetActive(false));
            Assert.IsFalse(pooledHandle.IsPlaying);
            Assert.AreEqual(1, _vfx.IdleCount);
        }

        [Test]
        public void ResetScaleAndDirectScaleAliasesRestoreAuthoredTransforms()
        {
            var child = new GameObject("Scaled particle");
            child.transform.SetParent(_prefab.transform);
            child.transform.localScale = new Vector3(2f, 3f, 4f);
            child.AddComponent<ParticleSystem>();

            var handle = Play();
            var instance = handle.Instance;
            var particleRenderer = instance.GetComponentInChildren<ParticleSystemRenderer>();
            Assert.IsTrue(handle.SetScale(new Vector3(2f, 2f, 2f), VfxScaleMode.RootAndParticleRenderers));
            Assert.AreEqual(new Vector3(2f, 2f, 2f), instance.transform.localScale);
            Assert.AreEqual(new Vector3(4f, 6f, 8f), particleRenderer.transform.localScale);

            Assert.IsTrue(handle.SetLocalScale(new Vector3(5f, 6f, 7f)));
            Assert.AreEqual(new Vector3(5f, 6f, 7f), instance.transform.localScale);
            Assert.IsTrue(handle.SetTransformScale(new Vector3(8f, 9f, 10f)));
            Assert.AreEqual(new Vector3(8f, 9f, 10f), instance.transform.localScale);

            Assert.IsTrue(handle.ResetScale());
            Assert.AreEqual(Vector3.one, instance.transform.localScale);
            Assert.AreEqual(new Vector3(2f, 3f, 4f), particleRenderer.transform.localScale);
        }

        [Test]
        public void DisablePlayOnAwakeAndAdaptiveParticleScaleRestoreWhenReused()
        {
            var child = new GameObject("Adaptive particle");
            child.transform.SetParent(_prefab.transform);
            child.transform.localScale = new Vector3(2f, 3f, 4f);
            var particle = child.AddComponent<ParticleSystem>();
            var main = particle.main;
            main.playOnAwake = true;

            var options = VfxPlayOptions.Default;
            options.AdaptParticleScaleToScreenWidth = true;
            var handle = _vfx.PlayAsync("FX/Spark.prefab", Vector3.zero, Quaternion.identity,
                null, options).GetAwaiter().GetResult();
            var instance = handle.Instance;
            var cloneParticle = instance.GetComponentInChildren<ParticleSystem>();
            var cloneRenderer = instance.GetComponentInChildren<ParticleSystemRenderer>();
            const float designAspect = 720f / 1280f;
            var expectedFactor = Screen.width <= 0 || Screen.height <= 0
                ? 1f
                : Mathf.Min(1f, (Screen.width / (float)Screen.height) / designAspect);
            Assert.AreEqual(new Vector3(2f, 3f, 4f) * expectedFactor,
                cloneRenderer.transform.localScale);

            Assert.IsTrue(handle.SetScale(new Vector3(2f, 2f, 2f), VfxScaleMode.RootAndParticleRenderers));
            Assert.AreEqual(new Vector3(2f, 3f, 4f) * (2f * expectedFactor),
                cloneRenderer.transform.localScale);
            Assert.IsTrue(handle.ResetScale());
            Assert.AreEqual(Vector3.one, instance.transform.localScale);
            Assert.AreEqual(new Vector3(2f, 3f, 4f) * expectedFactor,
                cloneRenderer.transform.localScale);

            Assert.IsTrue(handle.DisablePlayOnAwake());
            Assert.IsFalse(cloneParticle.main.playOnAwake);
            handle.Dispose();

            var reused = Play();
            cloneParticle = reused.Instance.GetComponentInChildren<ParticleSystem>();
            cloneRenderer = reused.Instance.GetComponentInChildren<ParticleSystemRenderer>();
            Assert.IsTrue(cloneParticle.main.playOnAwake);
            Assert.AreEqual(new Vector3(2f, 3f, 4f), cloneRenderer.transform.localScale);
        }

        [Test]
        public void HandleRendererOverridesUsePropertyBlocksAndRestoreBeforeReuse()
        {
            var child = new GameObject("Renderable");
            child.transform.SetParent(_prefab.transform);
            var renderer = child.AddComponent<MeshRenderer>();
            var material = new Material(Shader.Find("Sprites/Default"));
            renderer.sharedMaterial = material;
            var property = Shader.PropertyToID("_Color");
            try
            {
                var handle = Play();
                var cloneRenderer = handle.Instance.GetComponentInChildren<MeshRenderer>();
                var changed = new Color(0.2f, 0.4f, 0.6f, 0.8f);
                Assert.IsTrue(handle.SetRendererColor(cloneRenderer, property, changed));
                var block = new MaterialPropertyBlock();
                cloneRenderer.GetPropertyBlock(block);
                var actual = block.GetColor(property);
                Assert.That(actual.r, Is.EqualTo(changed.r).Within(0.001f));
                Assert.That(actual.g, Is.EqualTo(changed.g).Within(0.001f));
                Assert.That(actual.b, Is.EqualTo(changed.b).Within(0.001f));
                Assert.That(actual.a, Is.EqualTo(changed.a).Within(0.001f));
                Assert.AreNotEqual(changed, material.GetColor(property));

                handle.Dispose();
                var reused = Play();
                cloneRenderer = reused.Instance.GetComponentInChildren<MeshRenderer>();
                block.Clear();
                cloneRenderer.GetPropertyBlock(block);
                Assert.IsTrue(block.isEmpty);
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void ReplacementMaterialUsesAssetLeaseAndReturnsOriginalSharedSlot()
        {
            var child = new GameObject("Material target");
            child.transform.SetParent(_prefab.transform);
            var renderer = child.AddComponent<MeshRenderer>();
            var original = new Material(Shader.Find("Sprites/Default"));
            _provider.Material = new Material(Shader.Find("Sprites/Default"));
            _provider.Material.name = "AB replacement";
            renderer.sharedMaterial = original;
            try
            {
                var handle = Play();
                var cloneRenderer = handle.Instance.GetComponentInChildren<MeshRenderer>();
                Assert.IsTrue(handle.SetMaterialAsync(cloneRenderer, 0, "FX/Materials/flash.mat")
                    .GetAwaiter().GetResult());
                Assert.AreSame(_provider.Material, cloneRenderer.sharedMaterial);
                var property = Shader.PropertyToID("_Color");
                var color = new Color(.3f, .5f, .7f, .9f);
                Assert.IsTrue(handle.SetRendererColor(cloneRenderer, 0, property, color));
                var mpb = new MaterialPropertyBlock();
                cloneRenderer.GetPropertyBlock(mpb, 0);
                Assert.That(mpb.GetColor(property).g, Is.EqualTo(color.g).Within(.001f));
                Assert.AreNotEqual(color, _provider.Material.GetColor(property));

                handle.Dispose();
                Assert.AreSame(original, cloneRenderer.sharedMaterial);
                Assert.AreEqual(1, _assets.LoadedCount); // the pooled prefab alone retains a lease

                var reused = Play();
                cloneRenderer = reused.Instance.GetComponentInChildren<MeshRenderer>();
                Assert.AreSame(original, cloneRenderer.sharedMaterial);
                cloneRenderer.GetPropertyBlock(mpb, 0);
                Assert.IsTrue(mpb.isEmpty);
                reused.Dispose();
                _vfx.Trim();
                Assert.AreEqual(0, _assets.LoadedCount);
            }
            finally
            {
                if (_provider.Material) Object.DestroyImmediate(_provider.Material);
                Object.DestroyImmediate(original);
                _provider.Material = null;
            }
        }

        [Test]
        public void MaterialLoadCanceledByEffectReturnReleasesLateAssetLease()
        {
            var child = new GameObject("Delayed material target");
            child.transform.SetParent(_prefab.transform);
            var original = new Material(Shader.Find("Sprites/Default"));
            child.AddComponent<MeshRenderer>().sharedMaterial = original;
            var lateMaterial = new Material(Shader.Find("Sprites/Default"));
            _provider.Material = lateMaterial;
            var handle = Play();
            _provider.Pending = new UniTaskCompletionSource<AssetProviderLease>();
            var pending = handle.SetMaterialAsync(handle.Instance.GetComponentInChildren<MeshRenderer>(), 0,
                "FX/Materials/late.mat");
            handle.Dispose();
            _provider.Pending.TrySetResult(_provider.Lease(lateMaterial));
            Assert.Catch<OperationCanceledException>(() => pending.GetAwaiter().GetResult());
            _vfx.Trim();
            Assert.AreEqual(0, _assets.LoadedCount);
            Assert.AreEqual(2, _provider.Releases); // prefab plus canceled material acquisition
            Object.DestroyImmediate(lateMaterial);
            Object.DestroyImmediate(original);
            _provider.Material = null;
        }

        [Test]
        public void HostSceneClosingReleasesBothBusyAndIdleInstances()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var owner = new GameObject("Scene owner");
                if (owner.scene != scene) SceneManager.MoveGameObjectToScene(owner, scene);
                var first = Play(parent: owner.transform);
                var second = Play(parent: owner.transform);
                second.Dispose();
                Assert.AreEqual(scene, first.Instance.scene);
                Assert.IsTrue(EditorSceneManager.ClosePreviewScene(scene));
                _vfx.Tick(.1f);
                Assert.IsFalse(first.IsPlaying);
                Assert.AreEqual(0, _vfx.ActiveCount + _vfx.IdleCount);
                Assert.AreEqual(0, _assets.LoadedCount);
            }
            finally
            {
                if (scene.isLoaded) EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [Test]
        public void UpdatedPrefabNeverRentsThePreviousRevision()
        {
            var active = Play();
            var idle = Play();
            var old = idle.Instance;
            idle.Dispose();
            _provider.Revision = "v2";
            _provider.Prefab = new GameObject("Updated");
            _provider.Prefab.SetActive(false);
            var updated = Play();
            Assert.AreNotSame(old, updated.Instance);
            StringAssert.StartsWith("Updated", updated.Instance.name);
            Assert.AreEqual(2, _assets.LoadedCount);
            Object.DestroyImmediate(active.Instance);
            _vfx.Tick(.1f);
            Assert.AreEqual(1, _assets.LoadedCount);
            Assert.AreEqual(1, _provider.Releases);
            _vfx.Dispose();
            Assert.AreEqual(2, _provider.Releases);
        }

        [TestCase("dispose")]
        [TestCase("parent")]
        [TestCase("cancel")]
        public void DelayedProviderCannotResurrectAbandonedPlayback(string reason)
        {
            var parent = new GameObject("Parent");
            using var cancellation = new CancellationTokenSource();
            try
            {
                _provider.Pending = new UniTaskCompletionSource<AssetProviderLease>();
                var task = _vfx.PlayAsync("FX/Spark.prefab", Vector3.zero, Quaternion.identity,
                    parent.transform, ct: cancellation.Token);
                if (reason == "dispose") _vfx.Dispose();
                if (reason == "parent") Object.DestroyImmediate(parent);
                if (reason == "cancel") cancellation.Cancel();
                _provider.Pending.TrySetResult(_provider.Lease());
                Assert.Catch<OperationCanceledException>(() => task.GetAwaiter().GetResult());
                Assert.AreEqual(0, _vfx.ActiveCount + _vfx.IdleCount);
                Assert.AreEqual(0, _assets.LoadedCount);
                Assert.AreEqual(1, _provider.Releases);
            }
            finally
            {
                if (parent) Object.DestroyImmediate(parent);
            }
        }
    }
}
