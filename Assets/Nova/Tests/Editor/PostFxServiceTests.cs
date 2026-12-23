using System;
using System.Reflection;
using Nova.Framework.Rendering;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class PostFxServiceTests
    {
        private PostFxService _service;
        private Camera _camera;
        private Shader _shader;

        [SetUp]
        public void SetUp()
        {
            _service = new PostFxService();
            _camera = new GameObject("post-fx-test-camera").AddComponent<Camera>();
            _camera.enabled = false;
            _shader = AssetDatabase.LoadAssetAtPath<Shader>(
                "Assets/Nova/Runtime/Framework/Rendering/Environment/NovaColorGrade.shader");
        }

        [TearDown]
        public void TearDown()
        {
            _service.Dispose();
            if (_camera) Object.DestroyImmediate(_camera.gameObject);
        }

        [Test]
        public void Contributions_AggregateAndReleaseInAnyOrder()
        {
            using (var first = _service.Push(_camera, new PostFxOptions
                   { Exposure = 1.5f, Saturation = -20f, Vignette = 0.6f, BloomIntensity = 2f, BuiltinShader = _shader }))
            using (var second = _service.Push(_camera, new PostFxOptions
                   { Exposure = 0.5f, Saturation = 10f, Vignette = 0.2f, BloomIntensity = 0.8f, BuiltinShader = _shader }, 0.5f))
            {
                Assert.AreEqual(2, _service.Count);
                Assert.IsTrue(_service.TryGetCombinedSettings(_camera, out var combined));
                Assert.AreEqual(1.75f, combined.Exposure, 0.0001f);
                Assert.AreEqual(-15f, combined.Saturation, 0.0001f);
                Assert.AreEqual(0.6f, combined.Vignette, 0.0001f);
                Assert.AreEqual(2.4f, combined.BloomIntensity, 0.0001f);
                first.Dispose();
                Assert.IsFalse(first.IsAlive);
                Assert.IsTrue(second.IsAlive);
                Assert.IsTrue(_service.TryGetCombinedSettings(_camera, out combined));
                Assert.AreEqual(0.25f, combined.Exposure, 0.0001f);
                Assert.AreEqual(0.1f, combined.Vignette, 0.0001f);
                Assert.IsTrue(second.SetWeight(1f));
                Assert.IsTrue(_service.TryGetCombinedSettings(_camera, out combined));
                Assert.AreEqual(0.5f, combined.Exposure, 0.0001f);
            }
            Assert.AreEqual(0, _service.Count);
            Assert.IsFalse(_service.TryGetCombinedSettings(_camera, out _));
        }

        [Test]
        public void DisableAndZeroWeight_PreserveOwnershipAndAllowResume()
        {
            var handle = _service.Push(_camera, new PostFxOptions { Exposure = 1f, BuiltinShader = _shader });
            _service.Enabled = false;
            Assert.IsFalse(handle.IsActive);
            Assert.IsTrue(handle.IsAlive);
            Assert.AreEqual(1, _service.Count);
            Assert.IsTrue(handle.SetWeight(0f));
            _service.Enabled = true;
            Assert.IsFalse(handle.IsActive);
            Assert.IsTrue(_service.TryGetCombinedSettings(_camera, out var combined));
            Assert.AreEqual(0f, combined.Exposure);
            Assert.IsTrue(handle.SetWeight(1f));
            Assert.IsTrue(_service.TryGetCombinedSettings(_camera, out combined));
            Assert.AreEqual(1f, combined.Exposure);
            _service.Dispose();
            Assert.IsFalse(handle.IsAlive);
            Assert.IsFalse(handle.SetWeight(0.5f));
            handle.Dispose();
        }

        [Test]
        public void CamerasAndCopiedOptions_AreIndependent()
        {
            var secondObject = new GameObject("post-fx-second-camera");
            var secondCamera = secondObject.AddComponent<Camera>();
            secondCamera.enabled = false;
            try
            {
                var options = new PostFxOptions { Exposure = 0.8f, BuiltinShader = _shader };
                var first = _service.Push(_camera, options);
                options.Exposure = -0.4f;
                var second = _service.Push(secondCamera, options);
                Assert.IsTrue(_service.TryGetCombinedSettings(_camera, out var a));
                Assert.IsTrue(_service.TryGetCombinedSettings(secondCamera, out var b));
                Assert.AreEqual(0.8f, a.Exposure, 0.0001f);
                Assert.AreEqual(-0.4f, b.Exposure, 0.0001f);
                first.Dispose();
                Assert.IsTrue(second.IsAlive);
                Assert.AreEqual(1, _service.Count);
                second.Dispose();
            }
            finally { Object.DestroyImmediate(secondObject); }
        }

        [Test]
        public void InvalidValues_AreRejectedAndCombinedValuesAreBounded()
        {
            Assert.Throws<ArgumentNullException>(() => _service.Push(null, default));
            Assert.Throws<ArgumentException>(() => _service.Push(_camera, new PostFxOptions { Exposure = float.NaN }));
            Assert.Throws<ArgumentException>(() => _service.Push(_camera, default, float.PositiveInfinity));
            using (var a = _service.Push(_camera, new PostFxOptions { Exposure = 5f, Saturation = 100f, BloomIntensity = 10f }))
            using (var b = _service.Push(_camera, new PostFxOptions { Exposure = 5f, Saturation = 100f, BloomIntensity = 10f }))
            {
                Assert.IsFalse(a.SetWeight(float.NaN));
                Assert.IsTrue(_service.TryGetCombinedSettings(_camera, out var settings));
                Assert.AreEqual(5f, settings.Exposure);
                Assert.AreEqual(100f, settings.Saturation);
                Assert.AreEqual(10f, settings.BloomIntensity);
            }
            Assert.AreEqual(0, _service.Count);
        }

        [Test]
        public void QualityGate_SuspendsEffectsAndRetainsHandles()
        {
            var profile = ScriptableObject.CreateInstance<NovaRenderProfile>();
            using (var render = new BuiltinRenderService())
            using (var effects = new PostFxService(render))
            {
                try
                {
                    Assert.IsFalse(profile.Low.EnablePostFx);
                    Assert.IsTrue(profile.High.EnablePostFx);
                    Assert.IsTrue(render.ApplyProfile(profile, NovaRenderQualityTier.High));
                    var handle = effects.Push(_camera, new PostFxOptions { Vignette = 0.2f, BuiltinShader = _shader });
                    Assert.IsTrue(render.SetQualityTier(NovaRenderQualityTier.Low));
                    Assert.IsFalse(handle.IsActive);
                    Assert.IsTrue(handle.IsAlive);
                    Assert.AreEqual(1, effects.Count);
                    Assert.IsTrue(render.SetQualityTier(NovaRenderQualityTier.High));
                    Assert.IsTrue(effects.TryGetCombinedSettings(_camera, out var settings));
                    Assert.AreEqual(0.2f, settings.Vignette, 0.0001f);
                    handle.Dispose();
                }
                finally { Object.DestroyImmediate(profile); }
            }
        }

        [Test]
        public void SceneUnload_DetachesHandlesAndReleasesResources()
        {
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            var cameraObject = new GameObject("post-fx-scene-camera");
            try
            {
                SceneManager.MoveGameObjectToScene(cameraObject, scene);
                var camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                var handle = _service.Push(camera, new PostFxOptions { Exposure = 1f, BuiltinShader = _shader });
                typeof(PostFxService).GetMethod("OnSceneUnloaded", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(_service, new object[] { scene });
                Assert.IsFalse(handle.IsAlive);
                Assert.IsFalse(handle.IsActive);
                Assert.AreEqual(0, _service.Count);
                handle.Dispose();
            }
            finally
            {
                if (scene.isLoaded) UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
