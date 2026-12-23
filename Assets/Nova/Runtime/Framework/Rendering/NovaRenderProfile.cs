using System;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>
    /// Nova 通用渲染配置。不同项目可建立多个 Asset，并按 Low、Medium、High
    /// 为目标设备配置全局画质参数。
    /// </summary>
    [CreateAssetMenu(fileName = "NovaRenderProfile", menuName = "Nova/Rendering/Render Profile")]
    public sealed class NovaRenderProfile : ScriptableObject
    {
        [SerializeField] private RenderTierSettings _low = RenderTierSettings.CreateLow();
        [SerializeField] private RenderTierSettings _medium = RenderTierSettings.CreateMedium();
        [SerializeField] private RenderTierSettings _high = RenderTierSettings.CreateHigh();

        [Header("Auto 档位判定")]
        [SerializeField, Min(1)] private int _mediumMemoryMb = 4096;
        [SerializeField, Min(1)] private int _highMemoryMb = 8192;
        [SerializeField, Min(1)] private int _mediumCpuCores = 4;
        [SerializeField, Min(1)] private int _highCpuCores = 8;

        public RenderTierSettings Low => _low;
        public RenderTierSettings Medium => _medium;
        public RenderTierSettings High => _high;

        /// <summary>返回具体档位设置。传入 Auto 时先检测设备。</summary>
        public RenderTierSettings GetSettings(NovaRenderQualityTier tier)
        {
            switch (ResolveTier(tier))
            {
                case NovaRenderQualityTier.Low: return _low ?? RenderTierSettings.CreateLow();
                case NovaRenderQualityTier.High: return _high ?? RenderTierSettings.CreateHigh();
                default: return _medium ?? RenderTierSettings.CreateMedium();
            }
        }

        /// <summary>将 Auto 解析成 Low、Medium 或 High。</summary>
        public NovaRenderQualityTier ResolveTier(NovaRenderQualityTier requested)
        {
            if (requested != NovaRenderQualityTier.Auto)
                return requested;

            var memoryMb = SystemInfo.systemMemorySize;
            var cores = SystemInfo.processorCount;
            var graphicsMemoryMb = SystemInfo.graphicsMemorySize;

            // 部分 Android 驱动返回 0 显存。此时使用系统内存和 CPU 核心数判断。
            var effectiveMemoryMb = graphicsMemoryMb > 0
                ? Mathf.Min(memoryMb, graphicsMemoryMb * 2)
                : memoryMb;

            if (effectiveMemoryMb >= Mathf.Max(_highMemoryMb, _mediumMemoryMb) &&
                cores >= Mathf.Max(_highCpuCores, _mediumCpuCores))
                return NovaRenderQualityTier.High;

            if (effectiveMemoryMb >= _mediumMemoryMb && cores >= _mediumCpuCores)
                return NovaRenderQualityTier.Medium;

            return NovaRenderQualityTier.Low;
        }

        private void OnValidate()
        {
            if (_low == null) _low = RenderTierSettings.CreateLow();
            if (_medium == null) _medium = RenderTierSettings.CreateMedium();
            if (_high == null) _high = RenderTierSettings.CreateHigh();

            _mediumMemoryMb = Mathf.Max(1, _mediumMemoryMb);
            _highMemoryMb = Mathf.Max(_mediumMemoryMb, _highMemoryMb);
            _mediumCpuCores = Mathf.Max(1, _mediumCpuCores);
            _highCpuCores = Mathf.Max(_mediumCpuCores, _highCpuCores);

            _low.Validate();
            _medium.Validate();
            _high.Validate();
        }
    }

    /// <summary>可序列化的 Unity 通用画质设置。</summary>
    [Serializable]
    public sealed class RenderTierSettings
    {
        [SerializeField, Range(30, 240)] private int _targetFrameRate = 60;
        [SerializeField, Range(0, 4)] private int _vSyncCount;
        [SerializeField] private int _antiAliasing = 2;
        [SerializeField] private ShadowQuality _shadows = ShadowQuality.HardOnly;
        [SerializeField, Range(0f, 250f)] private float _shadowDistance = 35f;
        [SerializeField, Range(0, 4)] private int _shadowCascades = 2;
        [SerializeField, Range(0.1f, 2f)] private float _lodBias = 1f;
        [SerializeField, Range(0, 8)] private int _maximumLodLevel;
        [SerializeField] private bool _allowHdr;
        [SerializeField] private bool _enablePostFx = true;
        [SerializeField] private bool _enableDynamicResolution;
        [SerializeField, Range(0.5f, 1f)] private float _renderScale = 1f;

        [SerializeField, Min(0)] private int _segmentBudget = 24;
        [SerializeField, Min(0)] private float _visibilityDistance = 120f;
        [SerializeField, Min(0)] private int _instanceBudget = 2048;
        public int SegmentBudget => Mathf.Max(0, _segmentBudget);
        public float VisibilityDistance => Mathf.Max(0, _visibilityDistance);
        public int InstanceBudget => Mathf.Max(0, _instanceBudget);

        public int TargetFrameRate => _targetFrameRate;
        public int VSyncCount => _vSyncCount;
        public int AntiAliasing => _antiAliasing;
        public ShadowQuality Shadows => _shadows;
        public float ShadowDistance => _shadowDistance;
        public int ShadowCascades => _shadowCascades;
        public float LodBias => _lodBias;
        public int MaximumLodLevel => _maximumLodLevel;
        public bool AllowHdr => _allowHdr;
        /// <summary>Allows temporary camera effects owned by PostFxService for this tier.</summary>
        public bool EnablePostFx => _enablePostFx;
        public bool EnableDynamicResolution => _enableDynamicResolution;
        public float RenderScale => _renderScale;

        internal static RenderTierSettings CreateLow() => new RenderTierSettings
        {
            _segmentBudget = 12, _visibilityDistance = 75f, _instanceBudget = 512,
            _targetFrameRate = 30,
            _vSyncCount = 0,
            _antiAliasing = 0,
            _shadows = ShadowQuality.Disable,
            _shadowDistance = 15f,
            _shadowCascades = 0,
            _lodBias = 0.65f,
            _maximumLodLevel = 1,
            _allowHdr = false,
            _enablePostFx = false,
            _enableDynamicResolution = true,
            _renderScale = 0.75f,
        };

        internal static RenderTierSettings CreateMedium() => new RenderTierSettings
        {
            _targetFrameRate = 60,
            _vSyncCount = 0,
            _antiAliasing = 2,
            _shadows = ShadowQuality.HardOnly,
            _shadowDistance = 35f,
            _shadowCascades = 2,
            _lodBias = 1f,
            _maximumLodLevel = 0,
            _allowHdr = false,
            _enableDynamicResolution = false,
            _renderScale = 1f,
        };

        internal static RenderTierSettings CreateHigh() => new RenderTierSettings
        {
            _targetFrameRate = 60,
            _vSyncCount = 1,
            _antiAliasing = 4,
            _segmentBudget = 48, _visibilityDistance = 200f, _instanceBudget = 4096,
            _shadows = ShadowQuality.All,
            _shadowDistance = 70f,
            _shadowCascades = 4,
            _lodBias = 1.5f,
            _maximumLodLevel = 0,
            _allowHdr = true,
            _enableDynamicResolution = false,
            _renderScale = 1f,
        };

        internal void Validate()
        {
            _targetFrameRate = Mathf.Clamp(_targetFrameRate, 30, 240);
            _vSyncCount = Mathf.Clamp(_vSyncCount, 0, 4);
            _antiAliasing = NormalizeAntiAliasing(_antiAliasing);
            _shadowDistance = Mathf.Clamp(_shadowDistance, 0f, 250f);
            _shadowCascades = NormalizeShadowCascades(_shadowCascades);
            _lodBias = Mathf.Clamp(_lodBias, 0.1f, 2f);
            _maximumLodLevel = Mathf.Clamp(_maximumLodLevel, 0, 8);
            _renderScale = Mathf.Clamp(_renderScale, 0.5f, 1f);
        }

        internal static int NormalizeAntiAliasing(int value)
        {
            if (value <= 0) return 0;
            if (value <= 2) return 2;
            if (value <= 4) return 4;
            return 8;
        }

        internal static int NormalizeShadowCascades(int value)
        {
            if (value <= 0) return 0;
            if (value <= 2) return 2;
            return 4;
        }
    }
}
