using Nova.Framework.Rendering;
using NUnit.Framework;
using UnityEngine;

namespace Nova.Framework.Tests
{
    public sealed class RenderDiagnosticsEditModeTests
    {
        [Test]
        public void SampleWindowAveragesDurationAndDropsExpiredPeaks()
        {
            using var diagnostics = new RenderDiagnosticsService(false);
            diagnostics.Tick(0.01f);
            diagnostics.Tick(0.03f);
            var mixed = diagnostics.Capture();
            Assert.That(mixed.FramesPerSecond, Is.EqualTo(50f).Within(0.001f));
            Assert.That(mixed.PeakFrameTimeMilliseconds, Is.EqualTo(30f).Within(0.001f));
            for (var i = 0; i < 59; i++) diagnostics.Tick(0.02f);
            Assert.That(diagnostics.SampleCount, Is.EqualTo(60));
            Assert.That(diagnostics.Capture().PeakFrameTimeMilliseconds, Is.EqualTo(30f).Within(0.001f));
            diagnostics.Tick(0.02f);
            Assert.That(diagnostics.Capture().PeakFrameTimeMilliseconds, Is.EqualTo(20f).Within(0.001f));
        }

        [Test]
        public void InvalidSamplesAndMissingProfilerDataDoNotFabricateReadings()
        {
            using var diagnostics = new RenderDiagnosticsService(false);
            foreach (var value in new[] { 0f, -0.01f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
                diagnostics.Tick(value);
            var data = diagnostics.Capture();
            Assert.That(diagnostics.SampleCount, Is.Zero);
            Assert.That(data.FramesPerSecond, Is.Zero);
            Assert.That(data.HasCpuFrameTime || data.HasGpuFrameTime, Is.False);
            Assert.That(data.HasDrawCallCounter || data.HasSetPassCounter, Is.False);
            Assert.That(data.Triangles, Is.EqualTo(-1));
            Assert.That(data.Batches, Is.EqualTo(-1));
            Assert.That(data.Vertices, Is.EqualTo(-1));
        }

        [Test]
        public void RebindingOverlayNeverDisposesExternalSamplers()
        {
            using var first = new RenderDiagnosticsService(false);
            using var second = new RenderDiagnosticsService(false);
            var owner = new GameObject("NovaDiagnosticsTest");
            try
            {
                var overlay = owner.AddComponent<RenderDiagnosticsOverlay>();
                overlay.Bind(first);
                overlay.Bind(second);
                overlay.Visible = false;
                overlay.Visible = true;
            }
            finally { Object.DestroyImmediate(owner); }
            Assert.That(first.IsDisposed, Is.False);
            Assert.That(second.IsDisposed, Is.False);
            first.Dispose();
            first.Tick(0.01f);
            Assert.That(first.SampleCount, Is.Zero);
            Assert.DoesNotThrow(() => first.Dispose());
        }
    }
}
