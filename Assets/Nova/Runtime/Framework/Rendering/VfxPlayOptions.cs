using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>Controls common UI and gameplay VFX adjustments for one playback.</summary>
    [System.Serializable]
    public struct VfxPlayOptions
    {
        public float Timeout;
        public bool OverrideScale;
        public Vector3 Scale;
        public VfxScaleMode ScaleMode;
        public bool OverrideSortingOrder;
        public int SortingOrder;
        public bool OverrideMaskInteraction;
        public SpriteMaskInteraction MaskInteraction;
        public bool OverridePlaybackSpeed;
        public float PlaybackSpeed;
        /// <summary>
        /// Applies the 720x1280 portrait-width rule to particle-renderer transforms.
        /// Narrower aspect ratios scale particle renderers down proportionally. Wider ratios keep
        /// the authored scale. Disabled by default.
        /// </summary>
        public bool AdaptParticleScaleToScreenWidth;


        public static VfxPlayOptions Default => new VfxPlayOptions { Scale = Vector3.one, PlaybackSpeed = 1f };
    }

    /// <summary>Chooses which transform receives the VFX scale multiplier.</summary>
    public enum VfxScaleMode
    {
        Root = 0,
        ParticleRenderers = 1,
        RootAndParticleRenderers = 2,
    }
}
