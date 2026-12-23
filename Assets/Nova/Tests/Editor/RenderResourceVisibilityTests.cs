using System;
using System.Collections.Generic;
using Nova.Framework.Rendering;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class RenderResourceVisibilityTests
    {
        private readonly List<Object> _objects = new List<Object>();

        private GameObject NewObject(string name, Vector3 position = default)
        {
            var value = new GameObject(name);
            value.transform.position = position;
            _objects.Add(value);
            return value;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var item in _objects)
                if (item) Object.DestroyImmediate(item);
            _objects.Clear();
        }

        [Test]
        public void VisibilityHidesByDistanceAndRestoresPreviousRendererState()
        {
            var camera = NewObject("Camera").AddComponent<Camera>();
            var root = NewObject("Segment", new Vector3(20f, 0f, 0f));
            var renderer = root.AddComponent<MeshRenderer>();
            renderer.forceRenderingOff = true;

            var render = new BuiltinRenderService();
            Assert.IsNotNull(render, "Render backend construction unexpectedly returned null.");
            using (render)
            using (var service = new VisibilityService(render))
            {
                service.Track(root.transform, maxDistance: 10f);
                service.Tick(camera);
                Assert.AreEqual(0, service.VisibleSegments);
                Assert.IsTrue(renderer.forceRenderingOff);

                root.transform.position = Vector3.right;
                service.Tick(camera);
                Assert.AreEqual(1, service.VisibleSegments);
                Assert.IsTrue(renderer.forceRenderingOff, "Visibility restore must preserve the caller's pre-existing hidden state.");
            }
        }

        [Test]
        public void VisibilityBudgetKeepsNearestSegmentAndRejectsOverlappingRoots()
        {
            var camera = NewObject("Camera").AddComponent<Camera>();
            var near = NewObject("Near", new Vector3(2f, 0f, 0f));
            var far = NewObject("Far", new Vector3(8f, 0f, 0f));
            var nested = NewObject("Nested");
            nested.transform.SetParent(near.transform, false);
            var nearRenderer = near.AddComponent<MeshRenderer>();
            var farRenderer = far.AddComponent<MeshRenderer>();
            var profile = ScriptableObject.CreateInstance<NovaRenderProfile>();
            _objects.Add(profile);
            var serialized = new UnityEditor.SerializedObject(profile);
            serialized.FindProperty("_low._segmentBudget").intValue = 1;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            using (var render = new BuiltinRenderService())
            {
                Assert.IsTrue(render.ApplyProfile(profile, NovaRenderQualityTier.Low));
                using (var service = new VisibilityService(render))
                {
                    service.Track(near.transform);
                    service.Track(far.transform);
                    Assert.Throws<ArgumentException>(() => service.Track(nested.transform));
                    service.Tick(camera);
                    Assert.AreEqual(1, service.VisibleSegments);
                    Assert.IsFalse(nearRenderer.forceRenderingOff);
                    Assert.IsTrue(farRenderer.forceRenderingOff);
                }
            }
        }

        [Test]
        public void VisibilityRemovesDestroyedRootsAndDisposedRegistrations()
        {
            var camera = NewObject("Camera").AddComponent<Camera>();
            var root = NewObject("Segment");
            var renderer = root.AddComponent<MeshRenderer>();
            var render = new BuiltinRenderService();
            var service = new VisibilityService(render);
            var registration = service.Track(root.transform);

            service.Tick(camera);
            Assert.AreEqual(1, service.VisibleSegments);
            registration.Dispose();
            registration.Dispose();
            service.Tick(camera);
            Assert.AreEqual(0, service.VisibleSegments);

            service.Track(root.transform);
            Object.DestroyImmediate(root);
            service.Tick(camera);
            Assert.AreEqual(0, service.VisibleSegments);
            service.Dispose();
            service.Dispose();
            render.Dispose();
            Assert.IsTrue(renderer == null);
        }

        [Test]
        public void RenderResourcesInspectsMaterialsAndPreservesExistingPropertyBlockValues()
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (!shader) Assert.Ignore("No compatible test shader is available in this Editor.");

            var material = new Material(shader);
            _objects.Add(material);
            var root = NewObject("Renderer Root");
            var renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            var propertyName = material.HasProperty("_BaseColor") ? "_BaseColor" : "_Color";
            var propertyId = Shader.PropertyToID(propertyName);
            if (!material.HasProperty(propertyId)) Assert.Ignore("The available shader has no color property for the test.");

            var block = new MaterialPropertyBlock();
            block.SetFloat(Shader.PropertyToID("_NovaExistingValue"), 3f);
            renderer.SetPropertyBlock(block);

            var resources = new RenderResources();
            Assert.IsTrue(resources.Validate(material));
            Assert.AreEqual(0, resources.Inspect(root));
            Assert.IsTrue(resources.SetColor(renderer, propertyId, Color.magenta));
            renderer.GetPropertyBlock(block);
            Assert.AreEqual(3f, block.GetFloat(Shader.PropertyToID("_NovaExistingValue")), 0.001f);
            Assert.AreEqual(Color.magenta, block.GetColor(propertyId));
            Assert.IsFalse(resources.SetFloat(null, propertyId, 1f));

            renderer.sharedMaterial = null;
            Assert.AreEqual(1, resources.Inspect(root));
            Assert.AreEqual(1, resources.MissingMaterials);
        }

        [Test]
        public void VisibilityRejectsInvalidInstancingInputsWithoutCountingSubmissions()
        {
            var camera = NewObject("Camera").AddComponent<Camera>();
            var mesh = new Mesh();
            _objects.Add(mesh);
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (!shader) Assert.Ignore("No compatible test shader is available in this Editor.");
            var material = new Material(shader) { enableInstancing = false };
            _objects.Add(material);
            var matrices = new[] { Matrix4x4.identity };

            using (var render = new BuiltinRenderService())
            using (var service = new VisibilityService(render))
            {
                Assert.AreEqual(0, service.DrawInstances(camera, mesh, material, matrices));
                Assert.AreEqual(0, service.SubmittedInstances);
                Assert.AreEqual(0, service.DrawInstances(camera, mesh, material, matrices, submesh: 1));
                Assert.AreEqual(0, service.SubmittedInstances);
            }
        }
    }
}
