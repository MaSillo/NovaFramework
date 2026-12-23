using System.Collections.Generic;
using Nova.Framework.Rendering;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class CameraRigFollowTests
    {
        private readonly List<Object> _objects = new();

        private Camera CreateCamera()
        {
            var gameObject = new GameObject("Camera rig follow test camera");
            _objects.Add(gameObject);
            var camera = gameObject.AddComponent<Camera>();
            camera.enabled = false;
            return camera;
        }

        private Transform CreateTarget(string name, Vector3 position)
        {
            var gameObject = new GameObject(name);
            gameObject.transform.position = position;
            _objects.Add(gameObject);
            return gameObject.transform;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var item in _objects)
                if (item) Object.DestroyImmediate(item);
            _objects.Clear();
        }

        [Test]
        public void FollowClampsCameraPositionToBoundsAndClearingBoundsRestoresFreeFollow()
        {
            using var rig = new CameraRigService();
            var camera = CreateCamera();
            var target = CreateTarget("Follow target", new Vector3(10f, 5f, -10f));
            rig.SetWorldCamera(camera);

            Assert.IsTrue(rig.SetFollowBounds(new Bounds(Vector3.zero, new Vector3(4f, 2f, 6f))));
            Assert.IsTrue(rig.Follow(target, new Vector3(0f, 0f, -5f), Vector3.zero, 0f));
            rig.Tick(1f);

            Assert.AreEqual(new Vector3(2f, 1f, -3f), camera.transform.position);

            rig.ClearFollowBounds();
            rig.Tick(1f);
            Assert.AreEqual(new Vector3(10f, 5f, -15f), camera.transform.position);
        }

        [Test]
        public void FollowBoundsRejectNonFiniteValuesAndKeepPreviousBounds()
        {
            using var rig = new CameraRigService();
            var camera = CreateCamera();
            var target = CreateTarget("Bounded target", new Vector3(8f, -8f, 9f));
            rig.SetWorldCamera(camera);

            Assert.IsTrue(rig.SetFollowBounds(new Bounds(Vector3.zero, Vector3.one * 4f)));
            Assert.IsFalse(rig.SetFollowBounds(new Bounds(new Vector3(float.NaN, 0f, 0f), Vector3.one)));
            Assert.IsTrue(rig.Follow(target, Vector3.zero, Vector3.zero, 0f));
            rig.Tick(1f);

            Assert.AreEqual(new Vector3(2f, -2f, 2f), camera.transform.position);
        }

        [Test]
        public void FollowTargetsTracksLiveCenterAndCopiesInputArray()
        {
            using var rig = new CameraRigService();
            var camera = CreateCamera();
            var first = CreateTarget("First target", new Vector3(-2f, 0f, 2f));
            var second = CreateTarget("Second target", new Vector3(4f, 2f, 6f));
            rig.SetWorldCamera(camera);
            var targets = new[] { first, second };

            Assert.IsTrue(rig.FollowTargets(targets, new Vector3(0f, 0f, -4f), Vector3.zero, 0f));
            targets[0] = null;
            rig.Tick(1f);
            Assert.AreEqual(new Vector3(1f, 1f, 0f), camera.transform.position);

            second.position = new Vector3(8f, 4f, 10f);
            rig.Tick(1f);
            Assert.AreEqual(new Vector3(3f, 2f, 2f), camera.transform.position);
        }

        [Test]
        public void EmptyTargetGroupsAreRejectedAndStopOrReplacementChangesTheFollowSet()
        {
            using var rig = new CameraRigService();
            var camera = CreateCamera();
            var first = CreateTarget("First target", Vector3.forward * 3f);
            var replacement = CreateTarget("Replacement target", Vector3.right * 8f);
            rig.SetWorldCamera(camera);

            Assert.IsFalse(rig.FollowTargets(null, Vector3.zero, Vector3.zero));
            Assert.IsFalse(rig.FollowTargets(new Transform[0], Vector3.zero, Vector3.zero));
            Assert.IsFalse(rig.FollowTargets(new Transform[] { null }, Vector3.zero, Vector3.zero));
            Assert.IsTrue(rig.Follow(first, Vector3.zero, Vector3.zero, 0f));
            Assert.IsFalse(rig.FollowTargets(new Transform[0], Vector3.zero, Vector3.zero));
            rig.Tick(1f);
            Assert.AreEqual(first.position, camera.transform.position);

            Assert.IsTrue(rig.FollowTargets(new[] { replacement }, Vector3.zero, Vector3.zero, 0f));
            rig.Tick(1f);
            Assert.AreEqual(replacement.position, camera.transform.position);

            rig.StopFollowing();
            var stoppedPosition = camera.transform.position;
            replacement.position += Vector3.one * 5f;
            rig.Tick(1f);
            Assert.AreEqual(stoppedPosition, camera.transform.position);
        }
    }
}
