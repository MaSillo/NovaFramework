using System;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>
    /// Applies sustained frame-time feedback in small steps. Dynamic resolution is
    /// adjusted before quality tiers are changed, and recovery has a separate threshold.
    /// </summary>
    public sealed class AdaptiveRenderService : IAdaptiveRenderService
    {
        private readonly IRenderService _render;
        private readonly AdaptiveRenderOptions _options;
        private float _overBudgetTime;
        private float _recoveryTime;
        private float _cooldownRemaining;
        private bool _disposed;

        public bool Enabled { get; set; }

        public AdaptiveRenderService(
            IRenderService render,
            bool enabled = false,
            AdaptiveRenderOptions? options = null)
        {
            _render = render ?? throw new ArgumentNullException(nameof(render));
            _options = options ?? AdaptiveRenderOptions.Default;
            Enabled = enabled;
        }

        public bool Sample(float frameDurationSeconds)
        {
            if (_disposed || !Enabled || float.IsNaN(frameDurationSeconds) ||
                float.IsInfinity(frameDurationSeconds) || frameDurationSeconds <= 0f)
                return false;

            if (_render.ActiveProfile == null || _render.ActiveTier == NovaRenderQualityTier.Auto)
            {
                ResetMeasurements();
                return false;
            }

            if (_cooldownRemaining > 0f)
            {
                _cooldownRemaining = Mathf.Max(0f, _cooldownRemaining - frameDurationSeconds);
                ResetMeasurements();
                return false;
            }

            var settings = _render.ActiveProfile.GetSettings(_render.ActiveTier);
            var targetFrameSeconds = 1f / Mathf.Max(1, settings.TargetFrameRate);
            var frameIsOverBudget = frameDurationSeconds > targetFrameSeconds * _options.OverBudgetFactor;
            var frameIsComfortable = frameDurationSeconds < targetFrameSeconds * _options.RecoveryFactor;

            if (frameIsOverBudget)
            {
                _overBudgetTime += frameDurationSeconds;
                _recoveryTime = 0f;
                if (_overBudgetTime < _options.OverBudgetDurationSeconds) return false;

                ResetMeasurements();
                return Degrade() && StartCooldown();
            }

            if (frameIsComfortable)
            {
                _recoveryTime += frameDurationSeconds;
                _overBudgetTime = 0f;
                if (_recoveryTime < _options.RecoveryDurationSeconds) return false;

                ResetMeasurements();
                return Recover() && StartCooldown();
            }

            ResetMeasurements();
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Enabled = false;
            ResetMeasurements();
            _cooldownRemaining = 0f;
        }

        /// <summary>Clears the current stability window and cooldown without changing quality.</summary>
        public void Reset()
        {
            if (_disposed) return;
            ResetMeasurements();
            _cooldownRemaining = 0f;
        }

        private bool Degrade()
        {
            if (_render.DynamicResolutionEnabled && _render.RenderScale > _options.MinimumRenderScale + 0.001f)
            {
                var nextScale = Mathf.Max(_options.MinimumRenderScale,
                    _render.RenderScale - _options.RenderScaleStep);
                if (_render.SetRenderScale(nextScale)) return true;
            }

            var nextTier = GetLowerTier(_render.ActiveTier);
            return nextTier != _render.ActiveTier && _render.SetQualityTier(nextTier);
        }

        private bool Recover()
        {
            if (_render.DynamicResolutionEnabled && _render.ActiveProfile != null)
            {
                var profileScale = _render.ActiveProfile.GetSettings(_render.ActiveTier).RenderScale;
                if (_render.RenderScale < profileScale - 0.001f)
                {
                    var nextScale = Mathf.Min(profileScale,
                        _render.RenderScale + _options.RenderScaleStep);
                    if (_render.SetRenderScale(nextScale)) return true;
                }
            }

            var nextTier = GetHigherTier(_render.ActiveTier);
            return nextTier != _render.ActiveTier && _render.SetQualityTier(nextTier);
        }

        private bool StartCooldown()
        {
            _cooldownRemaining = _options.CooldownSeconds;
            return true;
        }

        private void ResetMeasurements()
        {
            _overBudgetTime = 0f;
            _recoveryTime = 0f;
        }

        private static NovaRenderQualityTier GetLowerTier(NovaRenderQualityTier tier)
        {
            switch (tier)
            {
                case NovaRenderQualityTier.High: return NovaRenderQualityTier.Medium;
                case NovaRenderQualityTier.Medium: return NovaRenderQualityTier.Low;
                default: return tier;
            }
        }

        private static NovaRenderQualityTier GetHigherTier(NovaRenderQualityTier tier)
        {
            switch (tier)
            {
                case NovaRenderQualityTier.Low: return NovaRenderQualityTier.Medium;
                case NovaRenderQualityTier.Medium: return NovaRenderQualityTier.High;
                default: return tier;
            }
        }
    }
}
