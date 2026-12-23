using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Nova.Framework.Rendering
{
    public interface IEnvironmentService : IDisposable
    {
        NovaEnvironmentProfile ActiveProfile { get; }
        bool PostFxActive { get; }
        /// <summary>同步切换配置。传 null 恢复，对未配置的分组不做修改。</summary>
        bool ApplyProfile(NovaEnvironmentProfile profile, Camera camera = null, Light mainLight = null);
        void Restore();
    }

    /// <summary>主线程服务。每次切换前恢复服务持有的参数，跨场景请重新传入相机和灯光。</summary>
    public sealed class EnvironmentService : IEnvironmentService
    {
        /// <summary>可选 SRP 适配器。返回效果的所有权句柄，不支持时返回 null。</summary>
        public static Func<NovaEnvironmentProfile, Camera, IDisposable> CreateSrpEffects { get; set; }

        private bool _disposed;
        private Scene _scene;
        private bool _ownsAmbient, _ownsFog, _ownsSkybox, _ownsReflection;
        private AmbientMode _ambientMode;
        private Color _ambientSkyColor, _ambientLight, _ambientEquatorColor, _ambientGroundColor;
        private Color _fogColor, _lightColor;
        private bool _fog;
        private FogMode _fogMode;
        private float _ambientIntensity, _fogStart, _fogEnd, _fogDensity, _lightIntensity;
        private float _reflectionIntensity;
        private int _reflectionBounces;
        private Material _skybox;
        private Light _light;
        private LightShadows _lightShadows;
        private NovaBuiltinColorPass _pass;
        private Material _effect;
        private IDisposable _srpEffects;

        public NovaEnvironmentProfile ActiveProfile { get; private set; }
        public bool PostFxActive => _srpEffects != null || (_pass && _pass.enabled && _effect);

        public bool ApplyProfile(NovaEnvironmentProfile profile, Camera camera = null, Light mainLight = null)
        {
            if (_disposed) return false;
            Restore();
            if (!profile) return true;
            _scene = SceneManager.GetActiveScene();
            ActiveProfile = profile;

            try
            {
                if (profile.OverrideAmbient)
                {
                    _ambientMode = RenderSettings.ambientMode;
                    _ambientSkyColor = RenderSettings.ambientSkyColor;
                    _ambientLight = RenderSettings.ambientLight;
                    _ambientEquatorColor = RenderSettings.ambientEquatorColor;
                    _ambientGroundColor = RenderSettings.ambientGroundColor;
                    _ambientIntensity = RenderSettings.ambientIntensity;
                    _ownsAmbient = true;
                    ApplyAmbient(profile);
                }

                if (profile.OverrideSkybox)
                {
                    _skybox = RenderSettings.skybox;
                    _ownsSkybox = true;
                    RenderSettings.skybox = profile.Skybox;
                    if (profile.UpdateEnvironmentLighting) DynamicGI.UpdateEnvironment();
                }

                if (profile.OverrideReflectionIntensity)
                {
                    _reflectionIntensity = RenderSettings.reflectionIntensity;
                    _reflectionBounces = RenderSettings.reflectionBounces;
                    _ownsReflection = true;
                    RenderSettings.reflectionIntensity = Mathf.Clamp01(profile.ReflectionIntensity);
                    RenderSettings.reflectionBounces = Mathf.Clamp(profile.ReflectionBounces, 0, 5);
                }

                if (profile.OverrideFog)
                {
                    _fog = RenderSettings.fog;
                    _fogMode = RenderSettings.fogMode;
                    _fogColor = RenderSettings.fogColor;
                    _fogStart = RenderSettings.fogStartDistance;
                    _fogEnd = RenderSettings.fogEndDistance;
                    _fogDensity = RenderSettings.fogDensity;
                    _ownsFog = true;
                    RenderSettings.fog = profile.FogEnabled;
                    RenderSettings.fogMode = profile.FogMode;
                    RenderSettings.fogColor = profile.FogColor;
                    var start = Mathf.Max(0f, profile.FogStart);
                    RenderSettings.fogStartDistance = start;
                    RenderSettings.fogEndDistance = Mathf.Max(start + 0.01f, profile.FogEnd);
                    RenderSettings.fogDensity = Mathf.Clamp01(profile.FogDensity);
                }

                if (profile.OverrideMainLight)
                {
                    _light = mainLight ? mainLight : RenderSettings.sun;
                    if (_light)
                    {
                        _lightColor = _light.color;
                        _lightIntensity = _light.intensity;
                        _lightShadows = _light.shadows;
                        _light.color = profile.MainLightColor;
                        _light.intensity = Mathf.Max(0f, profile.MainLightIntensity);
                        _light.shadows = profile.MainLightShadows;
                    }
                }

                if (profile.EnablePostFx && camera) AttachEffects(profile, camera);
                return true;
            }
            catch
            {
                Restore();
                throw;
            }
        }

        private static void ApplyAmbient(NovaEnvironmentProfile profile)
        {
            switch (profile.AmbientSource)
            {
                case NovaAmbientSource.Trilight:
                    RenderSettings.ambientMode = AmbientMode.Trilight;
                    RenderSettings.ambientSkyColor = profile.AmbientSkyColor;
                    RenderSettings.ambientEquatorColor = profile.AmbientEquatorColor;
                    RenderSettings.ambientGroundColor = profile.AmbientGroundColor;
                    break;
                case NovaAmbientSource.Skybox:
                    RenderSettings.ambientMode = AmbientMode.Skybox;
                    break;
                default:
                    RenderSettings.ambientMode = AmbientMode.Flat;
                    RenderSettings.ambientLight = profile.AmbientColor;
                    break;
            }
            RenderSettings.ambientIntensity = Mathf.Clamp(profile.AmbientIntensity, 0f, 8f);
        }

        private void AttachEffects(NovaEnvironmentProfile profile, Camera camera)
        {
            if (GraphicsSettings.currentRenderPipeline)
            {
                _srpEffects = CreateSrpEffects?.Invoke(profile, camera);
                return;
            }

            var shader = profile.BuiltinPostFxShader;
            if (!shader || !shader.isSupported || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                return;
            _effect = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            if (!_effect.HasProperty("_MainTex") || !_effect.HasProperty("_Exposure") ||
                !_effect.HasProperty("_Saturation") || !_effect.HasProperty("_Vignette"))
            {
                Release(_effect);
                _effect = null;
                return;
            }
            ApplyColorSettings(profile);
            _pass = camera.gameObject.AddComponent<NovaBuiltinColorPass>();
            _pass.hideFlags = HideFlags.HideAndDontSave;
            _pass.Effect = _effect;
        }

        internal bool RefreshPostFx()
        {
            if (_disposed || !ActiveProfile) return false;
            if (_srpEffects is IPostFxSettingsLease lease)
            {
                lease.Apply(ActiveProfile);
                return true;
            }
            if (!_pass || !_effect || _effect.shader != ActiveProfile.BuiltinPostFxShader) return false;
            ApplyColorSettings(ActiveProfile);
            return true;
        }

        private void ApplyColorSettings(NovaEnvironmentProfile profile)
        {
            _effect.SetFloat("_Exposure", Mathf.Pow(2f, Mathf.Clamp(profile.Exposure, -5f, 5f)));
            _effect.SetFloat("_Saturation", 1f + Mathf.Clamp(profile.Saturation, -100f, 100f) * 0.01f);
            _effect.SetFloat("_Vignette", Mathf.Clamp01(profile.Vignette));
        }

        public void Restore()
        {
            // RenderSettings 属于当前激活场景，不将前场景的配置写入新场景。
            if ((_ownsAmbient || _ownsFog || _ownsSkybox || _ownsReflection) &&
                _scene == SceneManager.GetActiveScene())
            {
                if (_ownsAmbient)
                {
                    RenderSettings.ambientMode = _ambientMode;
                    RenderSettings.ambientSkyColor = _ambientSkyColor;
                    RenderSettings.ambientLight = _ambientLight;
                    RenderSettings.ambientEquatorColor = _ambientEquatorColor;
                    RenderSettings.ambientGroundColor = _ambientGroundColor;
                    RenderSettings.ambientIntensity = _ambientIntensity;
                }
                if (_ownsFog)
                {
                    RenderSettings.fog = _fog;
                    RenderSettings.fogMode = _fogMode;
                    RenderSettings.fogColor = _fogColor;
                    RenderSettings.fogStartDistance = _fogStart;
                    RenderSettings.fogEndDistance = _fogEnd;
                    RenderSettings.fogDensity = _fogDensity;
                }
                if (_ownsSkybox) RenderSettings.skybox = _skybox;
                if (_ownsReflection)
                {
                    RenderSettings.reflectionIntensity = _reflectionIntensity;
                    RenderSettings.reflectionBounces = _reflectionBounces;
                }
            }
            _ownsAmbient = _ownsFog = _ownsSkybox = _ownsReflection = false;
            _skybox = null;
            if (_light)
            {
                _light.color = _lightColor;
                _light.intensity = _lightIntensity;
                _light.shadows = _lightShadows;
            }
            _light = null;
            if (_pass)
            {
                _pass.enabled = false;
                _pass.Effect = null;
                Release(_pass);
            }
            _pass = null;
            Release(_effect);
            _effect = null;
            ActiveProfile = null;
            var handle = _srpEffects;
            _srpEffects = null;
            handle?.Dispose();
        }

        private static void Release(Object value)
        {
            if (!value) return;
            if (Application.isPlaying) Object.Destroy(value);
            else Object.DestroyImmediate(value);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Restore();
        }
    }
}
