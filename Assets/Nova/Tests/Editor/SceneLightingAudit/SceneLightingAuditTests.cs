using System;
using System.Collections.Generic;
using System.Linq;
using Nova.Editor.Build;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    /// <summary>Each case owns only a preview scene and preserves the previous active scene.</summary>
    public sealed class SceneLightingAuditTests
    {
        private Scene _previousActiveScene;
        private Scene _fixtureScene;
        private bool _previousSceneDirty;
        private int[] _previousRootIds;
        private readonly List<Object> _temporaryResources = new List<Object>();

        [SetUp]
        public void SetUp()
        {
            _previousActiveScene = SceneManager.GetActiveScene();
            _previousSceneDirty = _previousActiveScene.IsValid() && _previousActiveScene.isDirty;
            _previousRootIds = _previousActiveScene.IsValid()
                ? _previousActiveScene.GetRootGameObjects().Select(root => root.GetInstanceID()).ToArray()
                : Array.Empty<int>();
            _fixtureScene = EditorSceneManager.NewPreviewScene();
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (_previousActiveScene.IsValid() && _previousActiveScene.isLoaded)
                    SceneManager.SetActiveScene(_previousActiveScene);
                if (_fixtureScene.IsValid() && _fixtureScene.isLoaded)
                    EditorSceneManager.ClosePreviewScene(_fixtureScene);
                foreach (var resource in _temporaryResources)
                    if (resource) Object.DestroyImmediate(resource);
                _temporaryResources.Clear();
            }
            finally
            {
                if (_previousActiveScene.IsValid() && _previousActiveScene.isLoaded)
                {
                    Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(_previousActiveScene));
                    Assert.That(_previousActiveScene.isDirty, Is.EqualTo(_previousSceneDirty),
                        "The audit fixture must not change the original scene's dirty state.");
                    CollectionAssert.AreEqual(_previousRootIds,
                        _previousActiveScene.GetRootGameObjects().Select(root => root.GetInstanceID()).ToArray(),
                        "The audit fixture must not add or remove roots in the original scene.");
                }
            }
        }

        [Test]
        public void InspectSceneRejectsInvalidScene()
        {
            Assert.Throws<InvalidOperationException>(() => SceneLightingAudit.InspectScene(default));
        }

        [Test]
        public void InspectSceneDoesNotActivateOrModifyItsTargetScene()
        {
            NewObject("Target renderer").AddComponent<MeshRenderer>();
            var dirty = _fixtureScene.isDirty;
            if (_previousActiveScene.IsValid() && _previousActiveScene.isLoaded)
                SceneManager.SetActiveScene(_previousActiveScene);
            var activeBefore = SceneManager.GetActiveScene();

            var report = SceneLightingAudit.InspectScene(_fixtureScene);

            Assert.That(report.Renderers, Is.EqualTo(1));
            Assert.That(report.SceneDirty, Is.EqualTo(dirty));
            Assert.That(_fixtureScene.isDirty, Is.EqualTo(dirty));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(activeBefore));
        }

        [Test]
        public void RealtimeReflectionProbeFindsEveryFrameRefreshAndMobileResolution()
        {
            var probe = NewObject("Realtime probe").AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.EveryFrame;
            probe.resolution = 512;

            var report = SceneLightingAudit.InspectScene(_fixtureScene);

            Assert.That(report.ReflectionProbes, Is.EqualTo(1));
            Assert.That(report.ActiveReflectionProbes, Is.EqualTo(1));
            Assert.That(report.RealtimeReflectionProbes, Is.EqualTo(1));
            Assert.That(report.MaxReflectionProbeResolution, Is.EqualTo(512));
            AssertFinding(report, "REFLECTION_PROBE_EVERY_FRAME", "Realtime probe");
            AssertFinding(report, "MOBILE_REALTIME_REFLECTION_PROBE");
            AssertFinding(report, "MOBILE_REFLECTION_RESOLUTION");
        }

        [Test]
        public void CustomReflectionProbeReportsMissingCubemapAndAcceptsAssignedCubemap()
        {
            var probe = NewObject("Custom probe").AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Custom;
            probe.customBakedTexture = null;
            AssertFinding(SceneLightingAudit.InspectScene(_fixtureScene),
                "REFLECTION_PROBE_MISSING_TEXTURE", "Custom probe");

            var cubemap = new Cubemap(16, TextureFormat.RGBA32, false) { name = "Audit test cubemap" };
            _temporaryResources.Add(cubemap);
            probe.customBakedTexture = cubemap;
            Assert.That(SceneLightingAudit.InspectScene(_fixtureScene).Findings
                .Any(finding => finding.Rule == "REFLECTION_PROBE_MISSING_TEXTURE"), Is.False);
        }

        [Test]
        public void DisabledReflectionProbeDoesNotCountAsActiveOrWarnAboutEveryFrame()
        {
            var probe = NewObject("Disabled probe").AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.EveryFrame;
            probe.enabled = false;

            var report = SceneLightingAudit.InspectScene(_fixtureScene);

            Assert.That(report.ReflectionProbes, Is.EqualTo(1));
            Assert.That(report.ActiveReflectionProbes, Is.Zero);
            Assert.That(report.Findings.Any(finding => finding.Rule == "REFLECTION_PROBE_EVERY_FRAME"), Is.False);
        }

        [Test]
        public void LightProbeGroupsReportEmptySmallAndOverBudgetLayouts()
        {
            NewObject("Empty probes").AddComponent<LightProbeGroup>().probePositions = Array.Empty<Vector3>();
            NewObject("Small probes").AddComponent<LightProbeGroup>().probePositions = new[]
            {
                Vector3.zero, Vector3.right, Vector3.up
            };
            var count = SceneLightingAudit.MobileLightProbePositionWarning + 1;
            NewObject("Dense probes").AddComponent<LightProbeGroup>().probePositions = Enumerable.Range(0, count)
                .Select(index => new Vector3(index % 9, index / 9 % 9, index / 81)).ToArray();

            var report = SceneLightingAudit.InspectScene(_fixtureScene);

            Assert.That(report.LightProbeGroups, Is.EqualTo(3));
            Assert.That(report.LightProbePositions, Is.EqualTo(count + 3));
            AssertFinding(report, "LIGHT_PROBE_GROUP_EMPTY", "Empty probes");
            AssertFinding(report, "LIGHT_PROBE_GROUP_SMALL", "Small probes");
            AssertFinding(report, "MOBILE_LIGHT_PROBE_BUDGET");
        }

        [Test]
        public void ValidLodGroupHasNoLodFindings()
        {
            var group = NewObject("Valid LOD").AddComponent<LODGroup>();
            var near = NewObject("Near renderer").AddComponent<MeshRenderer>();
            var far = NewObject("Far renderer").AddComponent<MeshRenderer>();
            near.transform.SetParent(group.transform);
            far.transform.SetParent(group.transform);
            group.SetLODs(new[] { new LOD(0.6f, new Renderer[] { near }), new LOD(0.2f, new Renderer[] { far }) });

            var report = SceneLightingAudit.InspectScene(_fixtureScene);

            Assert.That(report.LodGroups, Is.EqualTo(1));
            Assert.That(report.Findings.Any(finding => finding.Rule.StartsWith("LOD_", StringComparison.Ordinal)), Is.False,
                JsonUtility.ToJson(report));
        }

        [Test]
        public void EmptyLodGroupIsAnError()
        {
            var group = NewObject("Empty LOD").AddComponent<LODGroup>();
            group.SetLODs(Array.Empty<LOD>());

            var report = SceneLightingAudit.InspectScene(_fixtureScene);

            AssertFinding(report, "LOD_GROUP_EMPTY", "Empty LOD", "Error");
        }

        [Test]
        public void LodGroupReportsEmptyAndMissingRendererReferences()
        {
            var group = NewObject("Incomplete LOD").AddComponent<LODGroup>();
            group.SetLODs(new[]
            {
                new LOD(0.6f, Array.Empty<Renderer>()),
                new LOD(0.2f, new Renderer[] { null })
            });

            var report = SceneLightingAudit.InspectScene(_fixtureScene);

            AssertFinding(report, "LOD_RENDERER_EMPTY", "Incomplete LOD", "Error");
            AssertFinding(report, "LOD_RENDERER_MISSING", "Incomplete LOD", "Error");
        }

        [Test]
        public void RendererActivityAndStaticOcclusionFlagsAreCountedFromTheSpecifiedScene()
        {
            var active = NewObject("Active static renderer");
            active.AddComponent<MeshRenderer>();
            GameObjectUtility.SetStaticEditorFlags(active,
                StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
            var disabled = NewObject("Disabled renderer").AddComponent<MeshRenderer>();
            disabled.enabled = false;
            var inactive = NewObject("Inactive renderer");
            inactive.AddComponent<MeshRenderer>();
            inactive.SetActive(false);
            NewObject("Occlusion area").AddComponent<OcclusionArea>();

            var report = SceneLightingAudit.InspectScene(_fixtureScene);

            Assert.That(report.Renderers, Is.EqualTo(3));
            Assert.That(report.ActiveRenderers, Is.EqualTo(1));
            Assert.That(report.OccluderStaticObjects, Is.EqualTo(1));
            Assert.That(report.OccludeeStaticObjects, Is.EqualTo(1));
            Assert.That(report.OcclusionAreas, Is.EqualTo(1));
        }

        private GameObject NewObject(string name)
        {
            var gameObject = new GameObject(name);
            SceneManager.MoveGameObjectToScene(gameObject, _fixtureScene);
            return gameObject;
        }

        private static void AssertFinding(SceneLightingAudit.Report report, string rule,
            string targetContains = null, string level = "Warning")
        {
            Assert.That(report.Findings.Any(finding => finding.Rule == rule && finding.Level == level &&
                (targetContains == null || finding.Target.Contains(targetContains))), Is.True,
                $"Expected {rule} ({level}) for '{targetContains}'. {JsonUtility.ToJson(report)}");
        }
    }
}
