using UnityEngine;

namespace Nova.Framework.Rendering
{
    public enum NovaAmbientSource
    {
        Flat = 0,
        Trilight = 1,
        Skybox = 2,
    }

    /// <summary>每组独立启用。默认保持场景的灯光、雾和相机效果不变。</summary>
    [CreateAssetMenu(fileName = "NovaEnvironmentProfile", menuName = "Nova/Rendering/Environment Profile")]
    public sealed class NovaEnvironmentProfile : ScriptableObject
    {
        [Header("天空盒")]
        public bool OverrideSkybox;
        public Material Skybox;
        [Tooltip("更换天空盒后请求 Unity 更新环境光探针。该操作可能产生额外开销。")]
        public bool UpdateEnvironmentLighting;

        [Header("环境光")]
        public bool OverrideAmbient;
        public NovaAmbientSource AmbientSource = NovaAmbientSource.Flat;
        [ColorUsage(false, true)] public Color AmbientColor = Color.gray;
        [ColorUsage(false, true)] public Color AmbientSkyColor = Color.gray;
        [ColorUsage(false, true)] public Color AmbientEquatorColor = Color.gray;
        [ColorUsage(false, true)] public Color AmbientGroundColor = Color.gray;
        [Range(0f, 8f)] public float AmbientIntensity = 1f;

        [Header("反射")]
        public bool OverrideReflectionIntensity;
        [Range(0f, 1f)] public float ReflectionIntensity = 1f;
        [Range(0, 5)] public int ReflectionBounces = 1;

        [Header("雾")]
        public bool OverrideFog;
        public bool FogEnabled = true;
        public Color FogColor = Color.gray;
        public FogMode FogMode = UnityEngine.FogMode.Linear;
        [Min(0f)] public float FogStart = 15f;
        [Min(0f)] public float FogEnd = 120f;
        [Range(0f, 1f)] public float FogDensity = 0.01f;

        [Header("主灯 · 场景 Sun 或调用方传入的 Light")]
        public bool OverrideMainLight;
        public Color MainLightColor = Color.white;
        [Min(0f)] public float MainLightIntensity = 1f;
        public LightShadows MainLightShadows = LightShadows.None;

        [Header("相机后处理")]
        public bool EnablePostFx;
        [Tooltip("Built-in 项目请直接引用 NovaColorGrade.shader，确保随配置打包。")]
        public Shader BuiltinPostFxShader;
        [Range(-5f, 5f)] public float Exposure;
        [Range(-100f, 100f)] public float Saturation;
        [Range(0f, 1f)] public float Vignette;
        [Tooltip("URP 适配器使用。Built-in 轻量调色不包含 Bloom。")]
        [Range(0f, 10f)] public float BloomIntensity;
    }
}
