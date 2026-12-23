using System.Linq;
using System.Reflection;
using Nova.Framework.Rendering;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class NovaRenderBudgetProfileTests
    {
        private NovaRenderBudgetProfile _profile;

        [SetUp]
        public void SetUp() => _profile = ScriptableObject.CreateInstance<NovaRenderBudgetProfile>();

        [TearDown]
        public void TearDown()
        {
            if (_profile) Object.DestroyImmediate(_profile);
        }

        [Test]
        public void RuntimeBudgetReportsNearLimitAndExceededActiveVfx()
        {
            using var diagnostics = new RenderDiagnosticsService(collectProfilerCounters: false);
            var findings = _profile.EvaluateRuntime(diagnostics.Capture(), _profile.MaxActiveVfx);
            Assert.That(findings.Any(finding => finding.Metric == "ActiveVfx" && finding.Level == "Warning"), Is.True);

            findings = _profile.EvaluateRuntime(diagnostics.Capture(), _profile.MaxActiveVfx + 1);
            Assert.That(findings.Any(finding => finding.Metric == "ActiveVfx" && finding.Message.Contains("above")), Is.True);
        }

        [Test]
        public void RuntimeBudgetCanBeDisabledPerMetric()
        {
            var serialized = new SerializedObject(_profile);
            serialized.FindProperty("_maxActiveVfx").intValue = 0;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            using var diagnostics = new RenderDiagnosticsService(collectProfilerCounters: false);
            var findings = _profile.EvaluateRuntime(diagnostics.Capture(), int.MaxValue);
            Assert.That(findings.Any(finding => finding.Metric == "ActiveVfx"), Is.False);
        }

        [Test]
        public void RuntimeBudgetCoversDrawCallsSetPassTrianglesAndVertices()
        {
            SetInt("_maxDrawCalls", 100);
            SetInt("_maxSetPassCalls", 50);
            SetLong("_maxTrianglesPerScene", 1000);
            SetLong("_maxVerticesPerScene", 2000);

            var snapshot = CreateSnapshot(drawCalls: 110, setPassCalls: 55, triangles: 1100, vertices: 2200);
            var findings = _profile.EvaluateRuntime(snapshot, 0);
            CollectionAssert.AreEquivalent(new[] { "DrawCalls", "SetPassCalls", "Triangles", "Vertices" },
                findings.Select(finding => finding.Metric));
        }

        [Test]
        public void UnsupportedRuntimeCountersAreSkipped()
        {
            SetInt("_maxDrawCalls", 1);
            SetInt("_maxSetPassCalls", 1);
            SetLong("_maxTrianglesPerScene", 1);
            SetLong("_maxVerticesPerScene", 1);
            var findings = _profile.EvaluateRuntime(CreateSnapshot(-1, -1, -1, -1), 0);
            Assert.That(findings.Any(finding => finding.Metric == "DrawCalls"), Is.False);
            Assert.That(findings.Any(finding => finding.Metric == "SetPassCalls"), Is.False);
            Assert.That(findings.Any(finding => finding.Metric == "Triangles"), Is.False);
            Assert.That(findings.Any(finding => finding.Metric == "Vertices"), Is.False);
        }

        [Test]
        public void WarningRatioAndFailBuildOnExceededAreApplied()
        {
            SetInt("_maxDrawCalls", 100);
            SetBool("_failBuildOnExceeded", true);
            SetFloat("_warningRatio", 0.9f);
            var near = _profile.EvaluateRuntime(CreateSnapshot(90, -1, -1, -1), 0);
            Assert.That(near.Single(finding => finding.Metric == "DrawCalls").Level, Is.EqualTo("Warning"));
            var exceeded = _profile.EvaluateRuntime(CreateSnapshot(101, -1, -1, -1), 0);
            Assert.That(exceeded.Single(finding => finding.Metric == "DrawCalls").Level, Is.EqualTo("Error"));
        }

        private void SetInt(string name, int value)
        {
            var serialized = new SerializedObject(_profile);
            serialized.FindProperty(name).intValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private void SetLong(string name, long value)
        {
            var serialized = new SerializedObject(_profile);
            serialized.FindProperty(name).longValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private void SetFloat(string name, float value)
        {
            var serialized = new SerializedObject(_profile);
            serialized.FindProperty(name).floatValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private void SetBool(string name, bool value)
        {
            var serialized = new SerializedObject(_profile);
            serialized.FindProperty(name).boolValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static RenderDiagnosticsSnapshot CreateSnapshot(long drawCalls, long setPassCalls, long triangles, long vertices)
        {
            var constructor = typeof(RenderDiagnosticsSnapshot).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic, null,
                new[] { typeof(float), typeof(float), typeof(float), typeof(float), typeof(float),
                    typeof(long), typeof(long), typeof(long), typeof(long), typeof(long), typeof(long),
                    typeof(long), typeof(long), typeof(long), typeof(int), typeof(int), typeof(float),
                    typeof(int), typeof(int), typeof(string), typeof(int), typeof(ShadowResolution),
                    typeof(int), typeof(int), typeof(int), typeof(string), typeof(string), typeof(string) }, null);
            Assert.That(constructor, Is.Not.Null);
            return (RenderDiagnosticsSnapshot)constructor.Invoke(new object[] {
                0f, 0f, 0f, -1f, -1f, 0L, 0L, 0L, 0L, drawCalls, setPassCalls, -1L,
                triangles, vertices, 1, 1, 96f, 1, 0, string.Empty, 0, ShadowResolution.Low,
                60, 0, 0, string.Empty, string.Empty, string.Empty
            });
        }
    }
}
