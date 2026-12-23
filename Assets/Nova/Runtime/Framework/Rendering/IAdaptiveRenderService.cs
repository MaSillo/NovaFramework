using System;

namespace Nova.Framework.Rendering
{
    /// <summary>
    /// Optional frame-time driven render quality policy. It is disabled by default and
    /// never owns or disposes the injected render service.
    /// </summary>
    public interface IAdaptiveRenderService : IDisposable
    {
        bool Enabled { get; set; }

        /// <summary>
        /// Feed one unscaled frame duration in seconds. Returns true when a render scale
        /// or quality tier was changed.
        /// </summary>
        bool Sample(float frameDurationSeconds);

        /// <summary>Clears accumulated frame-time measurements and any active cooldown.</summary>
        void Reset();
    }
}
