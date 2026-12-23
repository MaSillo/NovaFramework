using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Nova.Framework.Rendering.HDRP
{
    /// <summary>
    /// Optional HDRP 14 post-processing backend. Pipeline assets, physical lighting,
    /// anti-aliasing and dynamic resolution remain owned by the HDRP project.
    /// </summary>
    public static class NovaHdrpAdapter
    {
        private static readonly Dictionary<Camera, CameraState> Cameras = new Dictionary<Camera, CameraState>();
        private static readonly List<EffectLease> Effects = new List<EffectLease>();
        private static readonly List<Camera> PendingCleanup = new List<Camera>();
        private static Func<NovaEnvironmentProfile, Camera, IDisposable> _fallback;
        private static bool _callbacksAttached;
        private static bool _cleanupAttached;
        private static readonly FrameSettingsField[] RequiredFields =
        {
            FrameSettingsField.Postprocess, FrameSettingsField.ColorGrading,
            FrameSettingsField.Vignette, FrameSettingsField.Bloom,
        };

        public static bool SupportsPipelineQualitySettings => false;
        public static bool SupportsDynamicResolution => false;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterRuntime() => Register();

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void RegisterEditor()
        {
            Register();
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= DisposeAll;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += DisposeAll;
            UnityEditor.EditorApplication.playModeStateChanged -= PlayModeChanged;
            UnityEditor.EditorApplication.playModeStateChanged += PlayModeChanged;
        }

        private static void PlayModeChanged(UnityEditor.PlayModeStateChange change)
        {
            if (change == UnityEditor.PlayModeStateChange.ExitingPlayMode ||
                change == UnityEditor.PlayModeStateChange.ExitingEditMode) DisposeAll();
        }
#endif

        /// <summary>Registers when HDRP is active. Call after a deliberate pipeline switch.</summary>
        public static bool Register()
        {
            if (!(GraphicsSettings.currentRenderPipeline is HDRenderPipelineAsset)) return false;
            if (EnvironmentService.CreateSrpEffects != CreateEffects)
            {
                _fallback = EnvironmentService.CreateSrpEffects;
                EnvironmentService.CreateSrpEffects = CreateEffects;
            }
            return true;
        }

        private static IDisposable CreateEffects(NovaEnvironmentProfile profile, Camera camera)
        {
            if (!(GraphicsSettings.currentRenderPipeline is HDRenderPipelineAsset))
                return _fallback?.Invoke(profile, camera);
            if (!profile || !camera || !profile.EnablePostFx) return null;
            return new EffectLease(profile, camera);
        }

        private static int ReserveLayer()
        {
            var volumes = UnityEngine.Object.FindObjectsOfType<Volume>(true);
            for (var layer = 8; layer < 32; layer++)
            {
                if (!string.IsNullOrEmpty(LayerMask.LayerToName(layer))) continue;
                var used = false;
                foreach (var effect in Effects) if (effect.Layer == layer) { used = true; break; }
                if (!used) foreach (var volume in volumes)
                    if (volume.gameObject.layer == layer) { used = true; break; }
                if (!used) return layer;
            }
            throw new InvalidOperationException("Nova HDRP requires an unused unnamed layer in 8..31 for camera-isolated effects.");
        }

        private sealed class CameraState
        {
            public HDAdditionalCameraData Data;
            public bool Created;
            public bool OriginalCustomSettings;
            public FrameSettings OriginalFrameSettings;
            public FrameSettingsOverrideMask OriginalOverrideMask;
            public int Layer;
            public int References;
            public VolumeProfile Profile;
            public GameObject VolumeObject;
            public readonly List<EffectLease> Leases = new List<EffectLease>();
        }

        private static CameraState Acquire(Camera camera, int layer)
        {
            if (!Cameras.TryGetValue(camera, out var state))
            {
                var created = !camera.TryGetComponent<HDAdditionalCameraData>(out var data);
                if (created)
                {
                    data = camera.gameObject.AddComponent<HDAdditionalCameraData>();
                    data.hideFlags = HideFlags.HideAndDontSave;
                    // HDRP cameras without HDAdditionalCameraData use all Volume layers.
                    data.volumeLayerMask = -1;
                }
                state = new CameraState
                {
                    Data = data, Created = created, Layer = layer,
                    OriginalCustomSettings = data.customRenderingSettings,
                    OriginalFrameSettings = data.renderingPathCustomFrameSettings,
                    OriginalOverrideMask = data.renderingPathCustomFrameSettingsOverrideMask,
                };
                Cameras.Add(camera, state);
            }
            PendingCleanup.Remove(camera);
            if (state.References++ == 0)
            {
                if (!state.OriginalCustomSettings) state.Data.renderingPathCustomFrameSettingsOverrideMask = default;
                state.Data.customRenderingSettings = true;
                foreach (var field in RequiredFields)
                {
                    state.Data.renderingPathCustomFrameSettings.SetEnabled(field, true);
                    state.Data.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)field] = true;
                }
            }
            return state;
        }

        private static void ReleaseCamera(Camera camera, CameraState state)
        {
            if (--state.References != 0) return;
            if (state.Data)
            {
                state.Data.customRenderingSettings = state.OriginalCustomSettings;
                state.Data.renderingPathCustomFrameSettings = state.OriginalFrameSettings;
                state.Data.renderingPathCustomFrameSettingsOverrideMask = state.OriginalOverrideMask;
            }
            if (!Application.isPlaying)
            {
                Cameras.Remove(camera);
                if (state.Created) Release(state.Data);
                return;
            }
            if (!PendingCleanup.Contains(camera)) PendingCleanup.Add(camera);
            if (_cleanupAttached) return;
            RenderPipelineManager.endFrameRendering += CleanupCameras;
            _cleanupAttached = true;
        }

        private static void CleanupCameras(ScriptableRenderContext context, Camera[] cameras)
        {
            foreach (var camera in PendingCleanup)
            {
                if (!Cameras.TryGetValue(camera, out var state) || state.References != 0) continue;
                Cameras.Remove(camera);
                if (state.Created) Release(state.Data);
            }
            PendingCleanup.Clear();
            if (!_cleanupAttached) return;
            RenderPipelineManager.endFrameRendering -= CleanupCameras;
            _cleanupAttached = false;
        }

        private sealed class EffectLease : IPostFxSettingsLease
        {
            public Camera Target { get; }
            public int Layer => _state.Layer;
            private readonly CameraState _state;
            private bool _disposed;
            internal PostFxOptions Values;

            public EffectLease(NovaEnvironmentProfile settings, Camera camera)
            {
                Target = camera;
                var layer = Cameras.TryGetValue(camera, out var existing) ? existing.Layer : ReserveLayer();
                _state = Acquire(camera, layer);
                try
                {
                    if (!_state.Profile)
                    {
                        _state.Profile = ScriptableObject.CreateInstance<VolumeProfile>();
                        _state.Profile.name = "Nova Runtime HDRP Effects";
                        _state.Profile.hideFlags = HideFlags.HideAndDontSave;
                        _state.Profile.Add<ColorAdjustments>(true);
                        _state.Profile.Add<Vignette>(true);
                        _state.Profile.Add<Bloom>(true);
                        _state.VolumeObject = new GameObject("Nova HDRP Camera Effects")
                        {
                            hideFlags = HideFlags.HideAndDontSave,
                            layer = layer,
                        };
                        var volume = _state.VolumeObject.AddComponent<Volume>();
                        volume.isGlobal = true;
                        volume.priority = 10000f;
                        volume.weight = 1f;
                        volume.sharedProfile = _state.Profile;
                    }
                    _state.Leases.Add(this);
                    Apply(settings);
                    Effects.Add(this);
                    if (!_callbacksAttached)
                    {
                        RenderPipelineManager.beginCameraRendering += BeginCameraRendering;
                        _callbacksAttached = true;
                    }
                }
                catch
                {
                    _state.Leases.Remove(this);
                    if (_state.Leases.Count == 0) ReleaseVolume(_state);
                    ReleaseCamera(camera, _state);
                    throw;
                }
            }

            public void Apply(NovaEnvironmentProfile settings)
            {
                if (_disposed || !settings) return;
                Values = settings.EnablePostFx ? new PostFxOptions
                {
                    Exposure = FiniteClamp(settings.Exposure, -5f, 5f),
                    Saturation = FiniteClamp(settings.Saturation, -100f, 100f),
                    Vignette = FiniteClamp(settings.Vignette, 0f, 1f),
                    BloomIntensity = FiniteClamp(settings.BloomIntensity, 0f, 10f),
                } : default;
                Rebuild(_state);
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                Effects.Remove(this);
                _state.Leases.Remove(this);
                if (_state.Leases.Count == 0) ReleaseVolume(_state);
                else Rebuild(_state);
                ReleaseCamera(Target, _state);
                if (Effects.Count != 0 || !_callbacksAttached) return;
                RenderPipelineManager.beginCameraRendering -= BeginCameraRendering;
                _callbacksAttached = false;
            }
        }

        private static float FiniteClamp(float value, float min, float max) =>
            float.IsNaN(value) || float.IsInfinity(value) ? 0f : Mathf.Clamp(value, min, max);

        private static void Rebuild(CameraState state)
        {
            var exposure = 0f;
            var saturation = 0f;
            var vignette = 0f;
            var bloom = 0f;
            foreach (var lease in state.Leases)
            {
                exposure += lease.Values.Exposure;
                saturation += lease.Values.Saturation;
                vignette = Mathf.Max(vignette, lease.Values.Vignette);
                bloom += lease.Values.BloomIntensity;
            }
            state.Profile.TryGet<ColorAdjustments>(out var color);
            color.postExposure.Override(Mathf.Clamp(exposure, -5f, 5f));
            color.saturation.Override(Mathf.Clamp(saturation, -100f, 100f));
            state.Profile.TryGet<Vignette>(out var darkening);
            darkening.intensity.Override(vignette);
            state.Profile.TryGet<Bloom>(out var glow);
            // HDRP 14 defines Bloom.intensity as a ClampedFloatParameter in 0..1.
            glow.intensity.Override(Mathf.Clamp01(bloom));
        }

        private static void BeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!camera || Effects.Count == 0 ||
                !(GraphicsSettings.currentRenderPipeline is HDRenderPipelineAsset)) return;
            var data = camera.GetComponent<HDAdditionalCameraData>();
            var baseData = data;
#if UNITY_EDITOR
            if (!baseData && camera.cameraType == CameraType.SceneView && Camera.main)
                baseData = Camera.main.GetComponent<HDAdditionalCameraData>();
#endif
            var mask = baseData ? baseData.volumeLayerMask.value : -1;
            var anchor = baseData && baseData.volumeAnchorOverride ? baseData.volumeAnchorOverride : camera.transform;
            foreach (var effect in Effects)
            {
                var bit = 1 << effect.Layer;
                mask = effect.Target == camera ? mask | bit : mask & ~bit;
            }
            // HDRP updates Volumes before beginCameraRendering. Refresh its public per-camera
            // stack here, before post processing consumes it. Camera masks remain unchanged.
            // XR multipass stacks are outside this adapter's supported scope.
            var hdCamera = HDCamera.GetOrCreate(camera);
            if (hdCamera.volumeStack != null)
                VolumeManager.instance.Update(hdCamera.volumeStack, anchor, mask);
        }

        private static void ReleaseVolume(CameraState state)
        {
            if (state.VolumeObject && state.VolumeObject.TryGetComponent<Volume>(out var volume))
            {
                volume.enabled = false;
                volume.sharedProfile = null;
            }
            Release(state.VolumeObject);
            state.VolumeObject = null;
            if (!state.Profile) return;
            foreach (var component in state.Profile.components) Release(component);
            state.Profile.components.Clear();
            Release(state.Profile);
            state.Profile = null;
        }

        private static void DisposeAll()
        {
            for (var i = Effects.Count - 1; i >= 0; i--) Effects[i].Dispose();
            CleanupCameras(default, null);
        }

        private static void Release(UnityEngine.Object value)
        {
            if (!value) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(value);
            else UnityEngine.Object.DestroyImmediate(value);
        }
    }
}
