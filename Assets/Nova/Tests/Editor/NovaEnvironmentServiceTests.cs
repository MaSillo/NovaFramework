using Nova.Framework.Rendering;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Nova.Framework.Tests
{
    public sealed class NovaEnvironmentServiceTests
    {
        private EnvironmentService _service;
        private NovaEnvironmentProfile _profile;
        private Camera _camera;
        private Light _light;
        private AmbientMode _originalAmbientMode;
        private Color _originalAmbientSkyColor;
        private Color _originalAmbientLight;
        private Color _originalAmbientEquatorColor, _originalAmbientGroundColor;
        private float _originalAmbientIntensity, _originalReflectionIntensity;
        private int _originalReflectionBounces;
        private Material _originalSkybox;
        private bool _originalFog;
        private FogMode _originalFogMode;
        private Color _originalFogColor;
        private float _originalFogStart, _originalFogEnd, _originalFogDensity;

        [SetUp]
        public void SetUp()
        {
            _originalAmbientMode = RenderSettings.ambientMode;
            _originalAmbientSkyColor = RenderSettings.ambientSkyColor;
            _originalAmbientLight = RenderSettings.ambientLight;
            _originalAmbientEquatorColor = RenderSettings.ambientEquatorColor;
            _originalAmbientGroundColor = RenderSettings.ambientGroundColor;
            _originalAmbientIntensity = RenderSettings.ambientIntensity;
            _originalSkybox = RenderSettings.skybox;
            _originalReflectionIntensity = RenderSettings.reflectionIntensity;
            _originalReflectionBounces = RenderSettings.reflectionBounces;
            _originalFog = RenderSettings.fog;
            _originalFogMode = RenderSettings.fogMode;
            _originalFogColor = RenderSettings.fogColor;
            _originalFogStart = RenderSettings.fogStartDistance;
            _originalFogEnd = RenderSettings.fogEndDistance;
            _originalFogDensity = RenderSettings.fogDensity;
            _service = new EnvironmentService();
            _profile = ScriptableObject.CreateInstance<NovaEnvironmentProfile>();
            _camera = new GameObject("environment-test-camera").AddComponent<Camera>();
            _camera.enabled = false;
            _light = new GameObject("environment-test-sun").AddComponent<Light>();
            _light.type = LightType.Directional;
            _light.intensity = 1.2f;
        }

        [TearDown]
        public void TearDown()
        {
            _service.Dispose();
            RenderSettings.ambientSkyColor = _originalAmbientSkyColor;
            RenderSettings.ambientLight = _originalAmbientLight;
            RenderSettings.ambientMode = _originalAmbientMode;
            RenderSettings.ambientEquatorColor = _originalAmbientEquatorColor;
            RenderSettings.ambientGroundColor = _originalAmbientGroundColor;
            RenderSettings.ambientIntensity = _originalAmbientIntensity;
            RenderSettings.skybox = _originalSkybox;
            RenderSettings.reflectionIntensity = _originalReflectionIntensity;
            RenderSettings.reflectionBounces = _originalReflectionBounces;
            RenderSettings.fog = _originalFog;
            RenderSettings.fogMode = _originalFogMode;
            RenderSettings.fogColor = _originalFogColor;
            RenderSettings.fogStartDistance = _originalFogStart;
            RenderSettings.fogEndDistance = _originalFogEnd;
            RenderSettings.fogDensity = _originalFogDensity;
            Object.DestroyImmediate(_light.gameObject);
            Object.DestroyImmediate(_camera.gameObject);
            Object.DestroyImmediate(_profile);
        }

        [Test]
        public void EmptyProfile_OwnsNoSettings()
        {
            var fog = RenderSettings.fog;
            var mode = RenderSettings.ambientMode;
            Assert.IsTrue(_service.ApplyProfile(_profile, _camera, _light));
            Assert.AreEqual(fog, RenderSettings.fog);
            Assert.AreEqual(mode, RenderSettings.ambientMode);
            Assert.IsFalse(_service.PostFxActive);
            _light.intensity = 2.5f;
            _service.Restore();
            Assert.AreEqual(2.5f, _light.intensity);
        }

        [Test]
        public void ReapplyAndRestore_RecoversOriginalAmbientFogAndLight()
        {
            var mode = RenderSettings.ambientMode;
            var ambient = RenderSettings.ambientSkyColor;
            var fog = RenderSettings.fog;
            var fogStart = RenderSettings.fogStartDistance;
            var fogEnd = RenderSettings.fogEndDistance;
            var intensity = _light.intensity;
            var shadows = _light.shadows;
            _profile.OverrideAmbient = _profile.OverrideFog = _profile.OverrideMainLight = true;
            _profile.FogEnabled = !fog;
            _profile.FogStart = 70f;
            _profile.FogEnd = 20f;
            _profile.MainLightIntensity = 0.4f;
            _profile.MainLightShadows = LightShadows.Hard;
            Assert.IsTrue(_service.ApplyProfile(_profile, _camera, _light));
            Assert.AreEqual(AmbientMode.Flat, RenderSettings.ambientMode);
            Assert.AreNotEqual(fog, RenderSettings.fog);
            Assert.Greater(RenderSettings.fogEndDistance, RenderSettings.fogStartDistance);
            Assert.AreEqual(0.4f, _light.intensity);
            Assert.AreEqual(LightShadows.Hard, _light.shadows);

            // 即使调用方修改同一个 ScriptableObject，恢复也只使用接管时的快照。
            _profile.OverrideMainLight = false;
            Assert.IsTrue(_service.ApplyProfile(_profile, _camera, _light));
            Assert.AreEqual(intensity, _light.intensity);
            Assert.AreEqual(shadows, _light.shadows);
            Assert.IsTrue(_service.ApplyProfile(null));
            Assert.AreEqual(mode, RenderSettings.ambientMode);
            Assert.AreEqual(ambient, RenderSettings.ambientSkyColor);
            Assert.AreEqual(fog, RenderSettings.fog);
            Assert.AreEqual(fogStart, RenderSettings.fogStartDistance);
            Assert.AreEqual(fogEnd, RenderSettings.fogEndDistance);
            Assert.IsNull(_service.ActiveProfile);
            _service.Dispose();
            Assert.IsFalse(_service.ApplyProfile(_profile, _camera));
        }

        [Test]
        public void RestoreFromFlatAmbientMode_RecoversBothAmbientColorFields()
        {
            var expectedFlat = new Color(0.42f, 0.31f, 0.17f, 1f);
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = expectedFlat;
            _profile.OverrideAmbient = true;
            _profile.AmbientColor = Color.magenta;

            Assert.IsTrue(_service.ApplyProfile(_profile, _camera, _light));
            Assert.AreEqual(AmbientMode.Flat, RenderSettings.ambientMode);
            Assert.AreEqual(Color.magenta, RenderSettings.ambientLight);

            _service.Restore();
            Assert.AreEqual(AmbientMode.Flat, RenderSettings.ambientMode);
            Assert.AreEqual(expectedFlat, RenderSettings.ambientLight);
        }

        [Test]
        public void EnvironmentProfile_AppliesAndRestoresSkyboxAmbientSourceAndReflection()
        {
            var expectedSky = new Color(0.15f, 0.3f, 0.55f, 1f);
            var expectedEquator = new Color(0.25f, 0.2f, 0.1f, 1f);
            var expectedGround = new Color(0.05f, 0.04f, 0.03f, 1f);
            var originalSkybox = RenderSettings.skybox;
            var originalReflection = RenderSettings.reflectionIntensity;
            var originalBounces = RenderSettings.reflectionBounces;
            _profile.OverrideSkybox = true;
            _profile.Skybox = null;
            _profile.OverrideAmbient = true;
            _profile.AmbientSource = NovaAmbientSource.Trilight;
            _profile.AmbientSkyColor = expectedSky;
            _profile.AmbientEquatorColor = expectedEquator;
            _profile.AmbientGroundColor = expectedGround;
            _profile.AmbientIntensity = 1.7f;
            _profile.OverrideReflectionIntensity = true;
            _profile.ReflectionIntensity = 0.35f;
            _profile.ReflectionBounces = 3;

            Assert.IsTrue(_service.ApplyProfile(_profile, _camera, _light));
            Assert.IsNull(RenderSettings.skybox);
            Assert.AreEqual(AmbientMode.Trilight, RenderSettings.ambientMode);
            Assert.AreEqual(expectedSky, RenderSettings.ambientSkyColor);
            Assert.AreEqual(expectedEquator, RenderSettings.ambientEquatorColor);
            Assert.AreEqual(expectedGround, RenderSettings.ambientGroundColor);
            Assert.AreEqual(1.7f, RenderSettings.ambientIntensity, 0.001f);
            Assert.AreEqual(0.35f, RenderSettings.reflectionIntensity, 0.001f);
            Assert.AreEqual(3, RenderSettings.reflectionBounces);

            _service.Restore();
            Assert.AreSame(originalSkybox, RenderSettings.skybox);
            Assert.AreEqual(originalReflection, RenderSettings.reflectionIntensity, 0.001f);
            Assert.AreEqual(originalBounces, RenderSettings.reflectionBounces);
            Assert.AreEqual(_originalAmbientMode, RenderSettings.ambientMode);
            Assert.AreEqual(_originalAmbientSkyColor, RenderSettings.ambientSkyColor);
            Assert.AreEqual(_originalAmbientEquatorColor, RenderSettings.ambientEquatorColor);
            Assert.AreEqual(_originalAmbientGroundColor, RenderSettings.ambientGroundColor);
            Assert.AreEqual(_originalAmbientIntensity, RenderSettings.ambientIntensity, 0.001f);
        }

        [Test]
        public void BuiltinColorPass_AttachesOnlyWithSupportedShader_AndReleasesOnSwitch()
        {
            if (GraphicsSettings.currentRenderPipeline)
            {
                // 适配器由项目注册。在 SRP 环境下只验证不挂载 Built-in 组件。
                _profile.EnablePostFx = true;
                _service.ApplyProfile(_profile, _camera);
                Assert.IsNull(_camera.GetComponent<NovaBuiltinColorPass>());
                return;
            }
            _profile.EnablePostFx = true;
            _service.ApplyProfile(_profile, _camera);
            Assert.IsFalse(_service.PostFxActive);
            _profile.BuiltinPostFxShader = AssetDatabase.LoadAssetAtPath<Shader>(
                "Assets/Nova/Runtime/Framework/Rendering/Environment/NovaColorGrade.shader");
            Assert.IsNotNull(_profile.BuiltinPostFxShader);
            _profile.Exposure = 0.2f;
            _profile.Saturation = -25f;
            _profile.Vignette = 0.4f;
            _service.ApplyProfile(_profile, _camera);
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            {
                Assert.IsTrue(_profile.BuiltinPostFxShader.isSupported);
                Assert.IsTrue(_service.PostFxActive);
                Assert.IsNotNull(_camera.GetComponent<NovaBuiltinColorPass>());
            }
            else Assert.IsFalse(_service.PostFxActive);
            _service.Restore();
            Assert.IsNull(_camera.GetComponent<NovaBuiltinColorPass>());
            Assert.IsFalse(_service.PostFxActive);
        }
    }
}
