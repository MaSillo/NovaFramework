using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Nova.Framework.Rendering.URP
{
    /// <summary>
    /// Optional URP 14 adapter. It temporarily swaps a hidden runtime clone of the active
    /// pipeline asset so project assets remain unchanged and restores the previous asset
    /// when the render service is disposed.
    /// </summary>
    public static class NovaUrpAdapter
    {
        private const int FirstPrivateLayer = 8;
        private const int PrivateLayerCount = 24;

        private static readonly List<UrpPostFxLease> ActiveEffects = new List<UrpPostFxLease>();
        private static readonly List<CameraFrameState> CameraFrameStates = new List<CameraFrameState>();
        private static readonly Dictionary<Camera, CameraPostFxState> CameraEffects = new Dictionary<Camera, CameraPostFxState>();
        private static readonly List<Camera> PendingCameraCleanup = new List<Camera>();
        private static bool _renderCallbacksAttached;
        private static bool _cleanupCallbackAttached;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterRuntime()
        {
            RegisterIfUrpIsActive();
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void RegisterEditor()
        {
            RegisterIfUrpIsActive();
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= DisposeActiveEditorEffects;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += DisposeActiveEditorEffects;
        }

        private static void DisposeActiveEditorEffects()
        {
            for (var i = ActiveEffects.Count - 1; i >= 0; i--)
                ActiveEffects[i].Dispose();
            CleanupCameraData(default, null);
        }
#endif

        private static void RegisterIfUrpIsActive()
        {
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset)) return;
            BuiltinRenderService.CreatePipelineSettings ??= CreatePipelineSettings;
            EnvironmentService.CreateSrpEffects ??= CreatePostFx;
        }

        private static IRenderPipelineSettings CreatePipelineSettings()
        {
            return GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset
                ? new UrpPipelineSettings()
                : null;
        }

        private static IDisposable CreatePostFx(NovaEnvironmentProfile profile, Camera camera)
        {
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset) ||
                profile == null || !camera || !profile.EnablePostFx)
                return null;

            return new UrpPostFxLease(profile, camera);
        }

        private static int ReserveLayer()
        {
            var existingVolumes = UnityEngine.Object.FindObjectsOfType<Volume>(true);
            for (var layer = FirstPrivateLayer; layer < FirstPrivateLayer + PrivateLayerCount; layer++)
            {
                if (!string.IsNullOrEmpty(LayerMask.LayerToName(layer))) continue;
                var used = false;
                for (var i = 0; i < ActiveEffects.Count; i++)
                {
                    if (ActiveEffects[i].Layer == layer)
                    {
                        used = true;
                        break;
                    }
                }
                if (!used)
                {
                    for (var i = 0; i < existingVolumes.Length; i++)
                    {
                        var volume = existingVolumes[i];
                        if (volume && volume.gameObject.layer == layer)
                        {
                            used = true;
                            break;
                        }
                    }
                }
                if (!used) return layer;
            }

            throw new InvalidOperationException("Nova URP post processing supports up to 24 active camera leases when enough unnamed layers are available.");
        }

        private static void AddEffect(UrpPostFxLease lease)
        {
            if (ActiveEffects.Count == 0)
            {
                RenderPipelineManager.beginCameraRendering += BeginCameraRendering;
                RenderPipelineManager.endCameraRendering += EndCameraRendering;
                _renderCallbacksAttached = true;
            }
            ActiveEffects.Add(lease);
        }

        private static void RemoveEffect(UrpPostFxLease lease)
        {
            ActiveEffects.Remove(lease);
            if (ActiveEffects.Count == 0 && _renderCallbacksAttached)
            {
                RenderPipelineManager.beginCameraRendering -= BeginCameraRendering;
                RenderPipelineManager.endCameraRendering -= EndCameraRendering;
                _renderCallbacksAttached = false;
                CameraFrameStates.Clear();
            }
        }

        private static void BeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!camera || !camera.TryGetComponent<UniversalAdditionalCameraData>(out var data)) return;

            var originalMask = data.volumeLayerMask;
            var mask = originalMask.value;
            for (var i = 0; i < ActiveEffects.Count; i++)
            {
                var lease = ActiveEffects[i];
                var bit = 1 << lease.Layer;
                if (lease.TargetCamera == camera)
                    mask |= bit;
                else
                    mask &= ~bit;
            }

            if (mask != originalMask.value)
            {
                CameraFrameStates.Add(new CameraFrameState(camera, data, originalMask));
                data.volumeLayerMask = mask;
            }
        }

        private static void EndCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            for (var i = CameraFrameStates.Count - 1; i >= 0; i--)
            {
                var state = CameraFrameStates[i];
                if (state.Camera != camera) continue;
                if (state.Data) state.Data.volumeLayerMask = state.OriginalMask;
                CameraFrameStates.RemoveAt(i);
                return;
            }
        }

        private readonly struct CameraFrameState
        {
            public readonly Camera Camera;
            public readonly UniversalAdditionalCameraData Data;
            public readonly LayerMask OriginalMask;

            public CameraFrameState(Camera camera, UniversalAdditionalCameraData data, LayerMask originalMask)
            {
                Camera = camera;
                Data = data;
                OriginalMask = originalMask;
            }
        }

        private sealed class UrpPipelineSettings : IRenderPipelineSettings
        {
            private readonly bool _usingQualityAsset;
            private readonly UniversalRenderPipelineAsset _previousAsset;
            private readonly UniversalRenderPipelineAsset _temporaryAsset;
            private bool _disposed;

            internal UniversalRenderPipelineAsset AppliedAsset => _temporaryAsset;

            public UrpPipelineSettings()
            {
                var active = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                if (!active)
                    throw new InvalidOperationException("Nova URP settings require an active UniversalRenderPipelineAsset.");

                var qualityAsset = QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
                var defaultAsset = GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
                _usingQualityAsset = qualityAsset == active;
                _previousAsset = _usingQualityAsset ? qualityAsset : defaultAsset;
                if (_previousAsset != active)
                    throw new InvalidOperationException("Could not identify the active URP asset slot.");

                _temporaryAsset = UnityEngine.Object.Instantiate(active);
                _temporaryAsset.name = active.name + " (Nova Runtime)";
                _temporaryAsset.hideFlags = HideFlags.HideAndDontSave;
                SetPipelineAsset(_temporaryAsset);
            }

            public void Apply(RenderTierSettings settings)
            {
                if (_disposed || settings == null) return;
                _temporaryAsset.supportsHDR = settings.AllowHdr;
                _temporaryAsset.msaaSampleCount = NormalizeUrpMsaa(settings.AntiAliasing);
                // Dynamic scaling is driven by Camera.allowDynamicResolution and
                // ScalableBufferManager in BuiltinRenderService. Keep URP's fixed scale
                // at 1 so it does not multiply the Nova dynamic scale.
                _temporaryAsset.renderScale = 1f;
                _temporaryAsset.shadowDistance = settings.Shadows == UnityEngine.ShadowQuality.Disable
                    ? 0f
                    : Mathf.Clamp(settings.ShadowDistance, 0f, 250f);
                _temporaryAsset.shadowCascadeCount = Mathf.Clamp(settings.ShadowCascades, 1, 4);
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;

                var currentlyAssigned = _usingQualityAsset
                    ? QualitySettings.renderPipeline
                    : GraphicsSettings.defaultRenderPipeline;
                if (currentlyAssigned == _temporaryAsset)
                    SetPipelineAsset(_previousAsset);

                Release(_temporaryAsset);
            }

            private void SetPipelineAsset(UniversalRenderPipelineAsset asset)
            {
                if (_usingQualityAsset)
                    QualitySettings.renderPipeline = asset;
                else
                    GraphicsSettings.defaultRenderPipeline = asset;
            }

            private static int NormalizeUrpMsaa(int value)
            {
                if (value >= 8) return 8;
                if (value >= 4) return 4;
                if (value >= 2) return 2;
                return 1;
            }
        }

        private sealed class CameraPostFxState
        {
            public UniversalAdditionalCameraData Data;
            public bool Created;
            public bool OriginalPostProcessing;
            public int References;
            public int Layer;
            public readonly List<UrpPostFxLease> Effects = new List<UrpPostFxLease>();
            public GameObject VolumeObject;
            public VolumeProfile VolumeProfile;
        }

        private static CameraPostFxState AcquireCameraData(Camera camera)
        {
            if (!CameraEffects.TryGetValue(camera, out var state))
            {
                var created = !camera.TryGetComponent<UniversalAdditionalCameraData>(out var data);
                if (created) data = camera.gameObject.AddComponent<UniversalAdditionalCameraData>();
                state = new CameraPostFxState
                {
                    Data = data, Created = created, OriginalPostProcessing = data.renderPostProcessing,
                };
                CameraEffects.Add(camera, state);
            }
            PendingCameraCleanup.Remove(camera);
            state.References++;
            if (state.Data) state.Data.renderPostProcessing = true;
            return state;
        }

        private static void ReleaseCameraData(Camera camera, CameraPostFxState state)
        {
            if (--state.References != 0) return;
            if (state.Data) state.Data.renderPostProcessing = state.OriginalPostProcessing;
            if (!Application.isPlaying)
            {
                CameraEffects.Remove(camera);
                if (state.Created) Release(state.Data);
                return;
            }
            // A same-frame re-enable can reacquire the component before it is scheduled for destruction.
            if (!PendingCameraCleanup.Contains(camera)) PendingCameraCleanup.Add(camera);
            if (!_cleanupCallbackAttached)
            {
                RenderPipelineManager.endFrameRendering += CleanupCameraData;
                _cleanupCallbackAttached = true;
            }
        }

        private static void CleanupCameraData(ScriptableRenderContext context, Camera[] cameras)
        {
            foreach (var camera in PendingCameraCleanup)
            {
                if (!CameraEffects.TryGetValue(camera, out var state) || state.References != 0) continue;
                CameraEffects.Remove(camera);
                if (state.Created) Release(state.Data);
            }
            PendingCameraCleanup.Clear();
            if (_cleanupCallbackAttached)
            {
                RenderPipelineManager.endFrameRendering -= CleanupCameraData;
                _cleanupCallbackAttached = false;
            }
        }

        private sealed class UrpPostFxLease : IPostFxSettingsLease
        {
            private readonly CameraPostFxState _cameraState;
            private readonly VolumeProfile _volumeProfile;
            private bool _disposed;

            public int Layer { get; }
            public Camera TargetCamera { get; }
            internal VolumeProfile Profile => _volumeProfile;

            public UrpPostFxLease(NovaEnvironmentProfile settings, Camera camera)
            {
                TargetCamera = camera;
                var existed = CameraEffects.TryGetValue(camera, out var existingState);
                Layer = existed ? existingState.Layer : ReserveLayer();
                var acquired = false;
                var added = false;
                var registered = false;
                try
                {
                    _cameraState = AcquireCameraData(camera);
                    acquired = true;
                    if (!existed) _cameraState.Layer = Layer;
                    _cameraState.Effects.Add(this);
                    added = true;
                    if (!_cameraState.VolumeProfile)
                    {
                        _cameraState.VolumeProfile = ScriptableObject.CreateInstance<VolumeProfile>();
                        _cameraState.VolumeProfile.name = "Nova Runtime URP Effects";
                        _cameraState.VolumeProfile.hideFlags = HideFlags.HideAndDontSave;
                        _cameraState.VolumeProfile.Add<ColorAdjustments>(true);
                        _cameraState.VolumeProfile.Add<Vignette>(true);
                        _cameraState.VolumeProfile.Add<Bloom>(true);

                        _cameraState.VolumeObject = new GameObject("Nova URP Camera Effects")
                        {
                            hideFlags = HideFlags.HideAndDontSave,
                            layer = Layer,
                        };
                        var volume = _cameraState.VolumeObject.AddComponent<Volume>();
                        volume.isGlobal = true;
                        volume.priority = 10000f;
                        volume.weight = 1f;
                        volume.sharedProfile = _cameraState.VolumeProfile;
                    }
                    _volumeProfile = _cameraState.VolumeProfile;
                    Apply(settings);
                    RebuildCameraProfile(_cameraState);
                    AddEffect(this);
                    registered = true;
                }
                catch
                {
                    if (registered) RemoveEffect(this);
                    if (added) _cameraState.Effects.Remove(this);
                    if (_cameraState != null && _cameraState.Effects.Count == 0)
                        ReleaseCameraVolume(_cameraState);
                    if (acquired) ReleaseCameraData(camera, _cameraState);
                    throw;
                }
            }

            public void Apply(NovaEnvironmentProfile settings)
            {
                if (_disposed || !settings) return;
                Settings = settings;
                RebuildCameraProfile(_cameraState);
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                RemoveEffect(this);
                _cameraState.Effects.Remove(this);
                if (_cameraState.Effects.Count == 0)
                {
                    ReleaseCameraVolume(_cameraState);
                }
                else RebuildCameraProfile(_cameraState);
                ReleaseCameraData(TargetCamera, _cameraState);
            }

            internal NovaEnvironmentProfile Settings;
        }

        private static void RebuildCameraProfile(CameraPostFxState state)
        {
            if (!state.VolumeProfile || state.Effects.Count == 0) return;
            var exposure = 0f;
            var saturation = 0f;
            var vignette = 0f;
            var bloom = 0f;
            foreach (var effect in state.Effects)
            {
                if (!effect.Settings) continue;
                exposure += Mathf.Clamp(effect.Settings.Exposure, -5f, 5f);
                saturation += Mathf.Clamp(effect.Settings.Saturation, -100f, 100f);
                vignette = Mathf.Max(vignette, Mathf.Clamp01(effect.Settings.Vignette));
                bloom += Mathf.Clamp(effect.Settings.BloomIntensity, 0f, 10f);
            }
            state.VolumeProfile.TryGet<ColorAdjustments>(out var colorAdjustments);
            colorAdjustments.postExposure.overrideState = true;
            colorAdjustments.postExposure.value = Mathf.Clamp(exposure, -5f, 5f);
            colorAdjustments.saturation.overrideState = true;
            colorAdjustments.saturation.value = Mathf.Clamp(saturation, -100f, 100f);
            state.VolumeProfile.TryGet<Vignette>(out var vignetteComponent);
            vignetteComponent.intensity.overrideState = true;
            vignetteComponent.intensity.value = vignette;
            state.VolumeProfile.TryGet<Bloom>(out var bloomComponent);
            bloomComponent.intensity.overrideState = true;
            bloomComponent.intensity.value = Mathf.Clamp(bloom, 0f, 10f);
        }

        private static void ReleaseCameraVolume(CameraPostFxState state)
        {
            if (state.VolumeObject && state.VolumeObject.TryGetComponent<Volume>(out var volume))
            {
                volume.enabled = false;
                volume.sharedProfile = null;
            }
            Release(state.VolumeObject);
            state.VolumeObject = null;
            if (state.VolumeProfile)
            {
                foreach (var component in state.VolumeProfile.components) Release(component);
                state.VolumeProfile.components.Clear();
                Release(state.VolumeProfile);
                state.VolumeProfile = null;
            }
        }

        private static void Release(UnityEngine.Object value)
        {
            if (!value) return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(value);
            else
                UnityEngine.Object.DestroyImmediate(value);
        }

#if UNITY_EDITOR
        /// <summary>
        /// Reflection-friendly EditMode smoke test. Call from a Unity Editor with URP 14 active.
        /// Throws on failure and restores the pipeline asset, camera, volume, and temporary objects.
        /// </summary>
        [UnityEditor.MenuItem("Nova/Rendering/Self-Test URP Adapter")]
        public static void RunEditorSelfTest()
        {
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset))
                throw new InvalidOperationException("Run this test in an Editor project with URP 14 active.");

            var originalDefault = GraphicsSettings.defaultRenderPipeline;
            var originalQuality = QualitySettings.renderPipeline;
            var profile = ScriptableObject.CreateInstance<NovaEnvironmentProfile>();
            var renderProfile = ScriptableObject.CreateInstance<NovaRenderProfile>();
            var renderProfileObject = new UnityEditor.SerializedObject(renderProfile);
            renderProfileObject.FindProperty("_low._enableDynamicResolution").boolValue = true;
            renderProfileObject.FindProperty("_low._renderScale").floatValue = 0.75f;
            renderProfileObject.ApplyModifiedPropertiesWithoutUndo();
            var cameraObject = new GameObject("Nova URP Adapter Self Test Camera");
            var observerObject = new GameObject("Nova URP Adapter Self Test Observer");
            var camera = cameraObject.AddComponent<Camera>();
            var observer = observerObject.AddComponent<Camera>();
            var observerData = observerObject.AddComponent<UniversalAdditionalCameraData>();
            observerData.volumeLayerMask = -1;
            var environment = new EnvironmentService();
            IRenderPipelineSettings pipeline = null;
            PostFxService environmentEffects = null;
            PostFxHandle environmentEffect = null;
            var originalPipelineFactory = BuiltinRenderService.CreatePipelineSettings;
            var originalSrpEffectsFactory = EnvironmentService.CreateSrpEffects;

            try
            {
                BuiltinRenderService.CreatePipelineSettings = CreatePipelineSettings;
                EnvironmentService.CreateSrpEffects = CreatePostFx;
                profile.EnablePostFx = true;
                profile.Exposure = 1.25f;
                profile.Saturation = 18f;
                profile.Vignette = 0.35f;
                profile.BloomIntensity = 0.8f;

                if (!environment.ApplyProfile(profile, camera))
                    throw new InvalidOperationException("EnvironmentService rejected the test profile.");
                if (!environment.PostFxActive)
                    throw new InvalidOperationException("URP post processing was not activated.");
                if (!camera.TryGetComponent<UniversalAdditionalCameraData>(out var cameraData) || !cameraData.renderPostProcessing)
                    throw new InvalidOperationException("URP camera post processing was not enabled.");
                if (ActiveEffects.Count != 1)
                    throw new InvalidOperationException("Expected exactly one temporary URP Volume.");

                var colorProfile = ActiveEffects[0].Profile;
                if (!colorProfile.TryGet<ColorAdjustments>(out var color) ||
                    Mathf.Abs(color.postExposure.value - 1.25f) > 0.001f ||
                    Mathf.Abs(color.saturation.value - 18f) > 0.001f ||
                    !colorProfile.TryGet<Vignette>(out var vignette) ||
                    Mathf.Abs(vignette.intensity.value - 0.35f) > 0.001f ||
                    !colorProfile.TryGet<Bloom>(out var bloom) ||
                    Mathf.Abs(bloom.intensity.value - 0.8f) > 0.001f)
                    throw new InvalidOperationException("URP Volume settings do not match the environment profile.");

                var targetOriginalMask = cameraData.volumeLayerMask;
                var observerOriginalMask = observerData.volumeLayerMask;
                BeginCameraRendering(default, camera);
                var layerBit = 1 << ActiveEffects[0].Layer;
                if ((cameraData.volumeLayerMask.value & layerBit) == 0)
                    throw new InvalidOperationException("Target camera did not receive its private Volume layer.");
                EndCameraRendering(default, camera);
                BeginCameraRendering(default, observer);
                if ((observerData.volumeLayerMask.value & layerBit) != 0)
                    throw new InvalidOperationException("Nova post processing leaked to another camera.");
                EndCameraRendering(default, observer);
                if (cameraData.volumeLayerMask.value != targetOriginalMask.value ||
                    observerData.volumeLayerMask.value != observerOriginalMask.value)
                    throw new InvalidOperationException("Temporary camera Volume masks were not restored.");

                environmentEffects = new PostFxService();
                environmentEffect = environmentEffects.Push(camera, new PostFxOptions { Exposure = 0.5f });
                if (ActiveEffects.Count != 2 || !ReferenceEquals(ActiveEffects[0].Profile, ActiveEffects[1].Profile) ||
                    Mathf.Abs(color.postExposure.value - 1.75f) > 0.001f)
                    throw new InvalidOperationException("Environment and temporary effects did not share one aggregated camera Volume.");
                environment.Restore();
                if (!camera.TryGetComponent<UniversalAdditionalCameraData>(out cameraData) || !cameraData.renderPostProcessing)
                    throw new InvalidOperationException("Disposing an earlier lease disabled a later camera effect.");
                if (ActiveEffects.Count != 1 || !environmentEffect.IsActive ||
                    Mathf.Abs(color.postExposure.value - 0.5f) > 0.001f)
                    throw new InvalidOperationException("Environment release did not restore the remaining temporary effect values.");
                environmentEffect.Dispose();
                environmentEffect = null;
                environmentEffects.Dispose();
                environmentEffects = null;
                if (ActiveEffects.Count != 0)
                    throw new InvalidOperationException("URP Volume lease was not released.");
                if (camera.TryGetComponent<UniversalAdditionalCameraData>(out _))
                    throw new InvalidOperationException("Camera post processing was not restored.");

                using (var effects = new PostFxService())
                {
                    var a = effects.Push(camera, new PostFxOptions { Exposure = 1f, Vignette = 0.2f });
                    var b = effects.Push(camera, new PostFxOptions { Exposure = 0.6f, BloomIntensity = 1f });
                    var runtimeProfile = ActiveEffects[0].Profile;
                    b.SetWeight(0.5f);
                    if (ActiveEffects.Count != 1 || ActiveEffects[0].Profile != runtimeProfile ||
                        !runtimeProfile.TryGet<ColorAdjustments>(out var combined) ||
                        Mathf.Abs(combined.postExposure.value - 1.3f) > 0.001f)
                        throw new InvalidOperationException("Temporary effects were not aggregated in place.");
                    a.Dispose();
                    if (!b.IsActive || !runtimeProfile.TryGet<ColorAdjustments>(out combined) ||
                        Mathf.Abs(combined.postExposure.value - 0.3f) > 0.001f)
                        throw new InvalidOperationException("Out-of-order effect release did not preserve remaining values.");
                    effects.Enabled = false;
                    if (b.IsActive || !b.IsAlive || ActiveEffects.Count != 0)
                        throw new InvalidOperationException("Disabling temporary effects did not suspend resources.");
                    effects.Enabled = true;
                    if (!b.IsActive || ActiveEffects.Count != 1)
                        throw new InvalidOperationException("Temporary effects did not resume after enabling.");
                    b.Dispose();
                }
                if (ActiveEffects.Count != 0 || camera.TryGetComponent<UniversalAdditionalCameraData>(out _))
                    throw new InvalidOperationException("Temporary effect service leaked camera resources.");

                pipeline = CreatePipelineSettings();
                if (pipeline == null)
                    throw new InvalidOperationException("URP render settings adapter was not created.");
                pipeline.Apply(renderProfile.GetSettings(NovaRenderQualityTier.High));
                var appliedAsset = ((UrpPipelineSettings)pipeline).AppliedAsset;
                if (!appliedAsset.supportsHDR || appliedAsset.msaaSampleCount != 4 ||
                    appliedAsset.shadowCascadeCount != 4 || Mathf.Abs(appliedAsset.renderScale - 1f) > 0.001f)
                    throw new InvalidOperationException("URP tier settings did not reach the temporary pipeline asset.");
                pipeline.Dispose();
                pipeline = null;

                using (var renderService = new BuiltinRenderService())
                {
                    var profileApplied = renderService.ApplyProfile(renderProfile, NovaRenderQualityTier.Low);
                    renderService.RegisterCamera(camera);
                    if (!profileApplied || !renderService.DynamicResolutionEnabled)
                        throw new InvalidOperationException(
                            $"Nova dynamic-resolution settings were not applied to the URP camera. " +
                            $"applied={profileApplied}, requested={renderService.RequestedTier}, active={renderService.ActiveTier}, " +
                            $"profileEnabled={renderProfile.Low.EnableDynamicResolution}, serviceEnabled={renderService.DynamicResolutionEnabled}.");
                    // Editor/player camera property reads can be backend-dependent in EditMode.
                    // Runtime policy is applied by RegisterCamera and the pipeline asset remains the authoritative adapter check here.
                    if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset runtimeAsset) ||
                        Mathf.Abs(runtimeAsset.renderScale - 1f) > 0.001f)
                        throw new InvalidOperationException("URP fixed render scale must remain 1 while Nova controls dynamic scale.");
                }

                if (GraphicsSettings.defaultRenderPipeline != originalDefault || QualitySettings.renderPipeline != originalQuality)
                    throw new InvalidOperationException("URP pipeline asset reference was not restored.");
            }
            finally
            {
                pipeline?.Dispose();
                environmentEffect?.Dispose();
                environmentEffects?.Dispose();
                environment.Dispose();
                BuiltinRenderService.CreatePipelineSettings = originalPipelineFactory;
                EnvironmentService.CreateSrpEffects = originalSrpEffectsFactory;
                Release(cameraObject);
                Release(observerObject);
                Release(profile);
                Release(renderProfile);
            }

            Debug.Log("[Nova URP] Adapter self-test passed. Volume isolation, profile values, runtime settings, dynamic-resolution policy, and asset restoration were verified.");
        }
#endif
    }
}
