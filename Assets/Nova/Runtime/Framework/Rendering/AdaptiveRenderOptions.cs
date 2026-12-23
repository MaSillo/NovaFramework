using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>Thresholds for the opt-in adaptive render policy.</summary>
    public readonly struct AdaptiveRenderOptions
    {
        public float OverBudgetFactor { get; }
        public float RecoveryFactor { get; }
        public float OverBudgetDurationSeconds { get; }
        public float RecoveryDurationSeconds { get; }
        public float CooldownSeconds { get; }
        public float RenderScaleStep { get; }
        public float MinimumRenderScale { get; }

        public static AdaptiveRenderOptions Default => new AdaptiveRenderOptions(
            overBudgetFactor: 1.1f,
            recoveryFactor: 0.8f,
            overBudgetDurationSeconds: 2f,
            recoveryDurationSeconds: 6f,
            cooldownSeconds: 8f,
            renderScaleStep: 0.05f,
            minimumRenderScale: 0.5f);

        public AdaptiveRenderOptions(
            float overBudgetFactor = 1.1f,
            float recoveryFactor = 0.8f,
            float overBudgetDurationSeconds = 2f,
            float recoveryDurationSeconds = 6f,
            float cooldownSeconds = 8f,
            float renderScaleStep = 0.05f,
            float minimumRenderScale = 0.5f)
        {
            OverBudgetFactor = Mathf.Max(1f, overBudgetFactor);
            RecoveryFactor = Mathf.Clamp(recoveryFactor, 0.1f, 0.99f);
            OverBudgetDurationSeconds = Mathf.Max(0.1f, overBudgetDurationSeconds);
            RecoveryDurationSeconds = Mathf.Max(0.1f, recoveryDurationSeconds);
            CooldownSeconds = Mathf.Max(0f, cooldownSeconds);
            RenderScaleStep = Mathf.Clamp(renderScaleStep, 0.01f, 0.25f);
            MinimumRenderScale = Mathf.Clamp(minimumRenderScale, 0.5f, 1f);
        }
    }
}
