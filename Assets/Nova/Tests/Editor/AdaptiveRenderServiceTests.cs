using System;
using Nova.Framework.Rendering;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Tier = Nova.Framework.Rendering.NovaRenderQualityTier;

namespace Nova.Framework.Tests
{
    public sealed class AdaptiveRenderServiceTests
    {
        private sealed class FakeRenderService : IRenderService
        {
            public NovaRenderProfile ActiveProfile { get; private set; }
            public Tier ActiveTier { get; private set; } = Tier.Auto;
            public Tier RequestedTier { get; private set; } = Tier.Auto;
            public bool DynamicResolutionEnabled { get; private set; }
            public float RenderScale { get; private set; } = 1f;
            public event Action<Tier> TierChanged;

            public bool ApplyProfile(NovaRenderProfile profile, Tier tier = Tier.Auto)
            {
                if (profile == null || (uint)tier > 3) return false;
                ActiveProfile = profile;
                RequestedTier = tier;
                ActiveTier = profile.ResolveTier(tier);
                ApplyCurrentTier();
                TierChanged?.Invoke(ActiveTier);
                return true;
            }

            public bool SetQualityTier(Tier tier, bool remember = false)
                => ApplyProfile(ActiveProfile, tier);

            public bool SetRenderScale(float scale)
            {
                if (!DynamicResolutionEnabled || float.IsNaN(scale)) return false;
                RenderScale = Mathf.Clamp(scale, 0.5f, 1f);
                return true;
            }

            public void RegisterCamera(Camera camera) { }
            public void UnregisterCamera(Camera camera) { }
            public void Dispose() { }

            private void ApplyCurrentTier()
            {
                var settings = ActiveProfile.GetSettings(ActiveTier);
                DynamicResolutionEnabled = settings.EnableDynamicResolution;
                RenderScale = settings.RenderScale;
            }
        }

        private NovaRenderProfile _profile;

        [SetUp]
        public void SetUp()
        {
            _profile = ScriptableObject.CreateInstance<NovaRenderProfile>();
        }

        [TearDown]
        public void TearDown()
        {
            if (_profile) Object.DestroyImmediate(_profile);
        }

        [Test]
        public void DisabledByDefaultDoesNotChangeScaleOrTier()
        {
            var render = new FakeRenderService();
            render.ApplyProfile(_profile, Tier.Low);
            using var adaptive = new AdaptiveRenderService(render);

            Assert.IsFalse(adaptive.Enabled);
            for (var i = 0; i < 100; i++) adaptive.Sample(0.1f);

            Assert.AreEqual(Tier.Low, render.ActiveTier);
            Assert.AreEqual(_profile.Low.RenderScale, render.RenderScale, 0.001f);
        }

        [Test]
        public void SustainedOverBudgetLowersScaleBeforeTierAndHonorsCooldown()
        {
            var render = new FakeRenderService();
            render.ApplyProfile(_profile, Tier.Low);
            var options = new AdaptiveRenderOptions(
                overBudgetDurationSeconds: 0.1f,
                recoveryDurationSeconds: 0.2f,
                cooldownSeconds: 0.3f,
                renderScaleStep: 0.05f);
            using var adaptive = new AdaptiveRenderService(render, enabled: true, options: options);

            Assert.IsFalse(adaptive.Sample(0.06f));
            Assert.IsTrue(adaptive.Sample(0.06f));
            Assert.AreEqual(Tier.Low, render.ActiveTier, "Resolution should be adjusted before tier changes.");
            Assert.AreEqual(0.70f, render.RenderScale, 0.001f);

            for (var i = 0; i < 5; i++) Assert.IsFalse(adaptive.Sample(0.06f));
            Assert.AreEqual(0.70f, render.RenderScale, 0.001f, "The cooldown should suppress repeated adjustments.");

            var secondAdjustment = false;
            for (var i = 0; i < 10 && !secondAdjustment; i++)
                secondAdjustment = adaptive.Sample(0.06f);
            Assert.IsTrue(secondAdjustment, "A later sustained overload should adjust scale again after cooldown.");
            Assert.AreEqual(0.65f, render.RenderScale, 0.001f);
            Assert.AreEqual(Tier.Low, render.ActiveTier);
        }

        [Test]
        public void NoDynamicResolutionFallsBackToTierAndRecoversAfterSustainedHeadroom()
        {
            var serializedProfile = new SerializedObject(_profile);
            serializedProfile.FindProperty("_low").FindPropertyRelative("_enableDynamicResolution").boolValue = false;
            serializedProfile.FindProperty("_medium").FindPropertyRelative("_enableDynamicResolution").boolValue = false;
            serializedProfile.FindProperty("_high").FindPropertyRelative("_enableDynamicResolution").boolValue = false;
            serializedProfile.ApplyModifiedPropertiesWithoutUndo();

            var render = new FakeRenderService();
            render.ApplyProfile(_profile, Tier.Medium);
            Assert.IsFalse(render.DynamicResolutionEnabled);
            var options = new AdaptiveRenderOptions(
                overBudgetDurationSeconds: 0.1f,
                recoveryDurationSeconds: 0.2f,
                cooldownSeconds: 0.1f);
            using var adaptive = new AdaptiveRenderService(render, enabled: true, options: options);

            Assert.IsFalse(adaptive.Sample(0.06f));
            Assert.IsTrue(adaptive.Sample(0.06f));
            Assert.AreEqual(Tier.Low, render.ActiveTier, "When resolution scaling is unavailable, lower the quality tier.");
            Assert.IsFalse(render.DynamicResolutionEnabled);

            for (var i = 0; i < 40 && render.ActiveTier == Tier.Low; i++) adaptive.Sample(0.01f);
            Assert.AreEqual(Tier.Medium, render.ActiveTier, "Sustained headroom should restore the prior quality tier.");
        }

        [Test]
        public void InvalidAndDisposedSamplesAreIgnored()
        {
            var render = new FakeRenderService();
            render.ApplyProfile(_profile, Tier.Low);
            var adaptive = new AdaptiveRenderService(render, enabled: true);

            Assert.IsFalse(adaptive.Sample(float.NaN));
            Assert.IsFalse(adaptive.Sample(float.PositiveInfinity));
            Assert.IsFalse(adaptive.Sample(0f));
            adaptive.Dispose();
            Assert.IsFalse(adaptive.Sample(0.1f));
            Assert.AreEqual(_profile.Low.RenderScale, render.RenderScale, 0.001f);
        }

        [Test]
        public void ResetClearsPartialFrameWindowWithoutChangingQuality()
        {
            var render = new FakeRenderService();
            render.ApplyProfile(_profile, Tier.Low);
            var options = new AdaptiveRenderOptions(overBudgetDurationSeconds: 0.1f);
            using var adaptive = new AdaptiveRenderService(render, enabled: true, options: options);

            Assert.IsFalse(adaptive.Sample(0.06f));
            adaptive.Reset();
            Assert.AreEqual(Tier.Low, render.ActiveTier);
            Assert.AreEqual(0.75f, render.RenderScale, 0.001f);
            Assert.IsFalse(adaptive.Sample(0.06f));
            Assert.IsTrue(adaptive.Sample(0.06f));
            Assert.AreEqual(0.70f, render.RenderScale, 0.001f);
        }
    }
}
