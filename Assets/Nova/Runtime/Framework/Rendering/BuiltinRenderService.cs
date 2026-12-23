using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    public interface IRenderPipelineSettings : IDisposable
    {
        void Apply(RenderTierSettings settings);
    }

    /// <summary>
    /// Built-in Render Pipeline 后端。管理 Unity 通用 QualitySettings 与注册相机属性，
    /// 不依赖 URP 类型，因此业务可通过 IRenderService 保持管线无关。
    /// </summary>
    public sealed class BuiltinRenderService : IRenderService
    {
        private struct CameraState
        {
            public bool AllowHdr;
            public bool AllowMsaa;
            public bool AllowDynamicResolution;
        }

        private readonly Dictionary<Camera, CameraState> _cameraStates = new Dictionary<Camera, CameraState>();
        private readonly int _originalTargetFrameRate;
        private readonly int _originalVSyncCount;
        private readonly int _originalAntiAliasing;
        private readonly ShadowQuality _originalShadows;
        private readonly float _originalShadowDistance;
        private readonly int _originalShadowCascades;
        private readonly float _originalLodBias;
        private readonly int _originalMaximumLodLevel;
        private readonly float _originalWidthScale;
        private readonly float _originalHeightScale;

        private RenderTierSettings _activeSettings;
        private bool _disposed;
        private readonly string _preferenceKey;
        private readonly IRenderPipelineSettings _pipeline;
        public static Func<IRenderPipelineSettings> CreatePipelineSettings { get; set; }
        public event Action<NovaRenderQualityTier> TierChanged;
        public NovaRenderQualityTier RequestedTier { get; private set; }

        public NovaRenderQualityTier SavedOrDefault(NovaRenderQualityTier fallback)
        {
            if (string.IsNullOrEmpty(_preferenceKey)) return fallback;
            int tier = PlayerPrefs.GetInt(_preferenceKey, (int)fallback);
            return tier >= 0 && tier <= 3 ? (NovaRenderQualityTier)tier : fallback;
        }

        public NovaRenderProfile ActiveProfile { get; private set; }
        public NovaRenderQualityTier ActiveTier { get; private set; } = NovaRenderQualityTier.Auto;
        public bool DynamicResolutionEnabled => _activeSettings != null && _activeSettings.EnableDynamicResolution;
        public float RenderScale => DynamicResolutionEnabled
            ? ScalableBufferManager.widthScaleFactor
            : 1f;

        public BuiltinRenderService(string preferenceKey = null)
        {
            _preferenceKey = preferenceKey;
            _pipeline = CreatePipelineSettings?.Invoke();
            _originalTargetFrameRate = Application.targetFrameRate;
            _originalVSyncCount = QualitySettings.vSyncCount;
            _originalAntiAliasing = QualitySettings.antiAliasing;
            _originalShadows = QualitySettings.shadows;
            _originalShadowDistance = QualitySettings.shadowDistance;
            _originalShadowCascades = QualitySettings.shadowCascades;
            _originalLodBias = QualitySettings.lodBias;
            _originalMaximumLodLevel = QualitySettings.maximumLODLevel;
            _originalWidthScale = ScalableBufferManager.widthScaleFactor;
            _originalHeightScale = ScalableBufferManager.heightScaleFactor;
        }

        public bool ApplyProfile(NovaRenderProfile profile, NovaRenderQualityTier tier = NovaRenderQualityTier.Auto)
        {
            if (_disposed || profile == null || (uint)tier > 3) return false;
            RequestedTier = tier;

            ActiveProfile = profile;
            ActiveTier = profile.ResolveTier(tier);
            _activeSettings = profile.GetSettings(ActiveTier);
            ApplySettings(_activeSettings);
            ApplyRegisteredCameras();
            _pipeline?.Apply(_activeSettings);
            TierChanged?.Invoke(ActiveTier);
            return true;
        }

        public bool SetQualityTier(NovaRenderQualityTier tier, bool remember = false)
        {
            if (!ApplyProfile(ActiveProfile, tier)) return false;
            if (remember && !string.IsNullOrEmpty(_preferenceKey))
            {
                PlayerPrefs.SetInt(_preferenceKey, (int)tier);
                PlayerPrefs.Save();
            }
            return true;
        }

        public bool SetRenderScale(float scale)
        {
            if (_disposed || !DynamicResolutionEnabled || float.IsNaN(scale)) return false;
            scale = Mathf.Clamp(scale, 0.5f, 1f);
            ScalableBufferManager.ResizeBuffers(scale, scale);
            return true;
        }

        public void RegisterCamera(Camera camera)
        {
            if (_disposed || camera == null) return;
            if (!_cameraStates.ContainsKey(camera))
            {
                _cameraStates.Add(camera, new CameraState
                {
                    AllowHdr = camera.allowHDR,
                    AllowMsaa = camera.allowMSAA,
                    AllowDynamicResolution = camera.allowDynamicResolution,
                });
            }

            ApplyCameraSettings(camera);
        }

        public void UnregisterCamera(Camera camera)
        {
            if (ReferenceEquals(camera, null) || !_cameraStates.TryGetValue(camera, out var state)) return;
            if (camera)
            {
                camera.allowHDR = state.AllowHdr;
                camera.allowMSAA = state.AllowMsaa;
                camera.allowDynamicResolution = state.AllowDynamicResolution;
            }
            _cameraStates.Remove(camera);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var pair in _cameraStates)
            {
                var camera = pair.Key;
                if (!camera) continue;
                camera.allowHDR = pair.Value.AllowHdr;
                camera.allowMSAA = pair.Value.AllowMsaa;
                camera.allowDynamicResolution = pair.Value.AllowDynamicResolution;
            }
            _cameraStates.Clear();

            TierChanged = null;
            _pipeline?.Dispose();
            if (_activeSettings == null) return;
            Application.targetFrameRate = _originalTargetFrameRate;
            QualitySettings.vSyncCount = _originalVSyncCount;
            QualitySettings.antiAliasing = _originalAntiAliasing;
            QualitySettings.shadows = _originalShadows;
            QualitySettings.shadowDistance = _originalShadowDistance;
            QualitySettings.shadowCascades = _originalShadowCascades;
            QualitySettings.lodBias = _originalLodBias;
            QualitySettings.maximumLODLevel = _originalMaximumLodLevel;
            ScalableBufferManager.ResizeBuffers(_originalWidthScale, _originalHeightScale);
            ActiveProfile = null;
            _activeSettings = null;
        }

        private static void ApplySettings(RenderTierSettings settings)
        {
            if (settings == null) return;

            Application.targetFrameRate = Mathf.Clamp(settings.TargetFrameRate, 30, 240);
            QualitySettings.vSyncCount = Mathf.Clamp(settings.VSyncCount, 0, 4);
            QualitySettings.antiAliasing = RenderTierSettings.NormalizeAntiAliasing(settings.AntiAliasing);
            QualitySettings.shadows = settings.Shadows;
            QualitySettings.shadowDistance = Mathf.Clamp(settings.ShadowDistance, 0f, 250f);
            QualitySettings.shadowCascades = settings.Shadows == ShadowQuality.Disable
                ? 0
                : RenderTierSettings.NormalizeShadowCascades(settings.ShadowCascades);
            QualitySettings.lodBias = Mathf.Clamp(settings.LodBias, 0.1f, 2f);
            QualitySettings.maximumLODLevel = Mathf.Clamp(settings.MaximumLodLevel, 0, 8);

            if (settings.EnableDynamicResolution)
            {
                var scale = Mathf.Clamp(settings.RenderScale, 0.5f, 1f);
                ScalableBufferManager.ResizeBuffers(scale, scale);
            }
            else
            {
                ScalableBufferManager.ResizeBuffers(1f, 1f);
            }
        }

        private void ApplyRegisteredCameras()
        {
            foreach (var pair in _cameraStates)
                if (pair.Key) ApplyCameraSettings(pair.Key);
        }

        private void ApplyCameraSettings(Camera camera)
        {
            if (_activeSettings == null || camera == null) return;
            camera.allowHDR = _activeSettings.AllowHdr;
            camera.allowMSAA = _activeSettings.AntiAliasing > 0;
            camera.allowDynamicResolution = _activeSettings.EnableDynamicResolution;
        }
    }
}
