using System;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>设备画质档位。Auto 根据设备基础信息选择一个具体档位。</summary>
    public enum NovaRenderQualityTier
    {
        Auto = 0,
        Low = 1,
        Medium = 2,
        High = 3,
    }

    /// <summary>
    /// Nova 渲染控制契约。业务代码通过该接口切换质量配置和注册相机，
    /// Built-in 与未来 SRP 后端可以实现相同调用面。
    /// </summary>
    public interface IRenderService : IDisposable
    {
        NovaRenderProfile ActiveProfile { get; }
        NovaRenderQualityTier ActiveTier { get; }
        bool DynamicResolutionEnabled { get; }
        float RenderScale { get; }

        /// <summary>应用 Profile。传入 Auto 时由 Profile 根据设备信息选档。</summary>
        bool ApplyProfile(NovaRenderProfile profile, NovaRenderQualityTier tier = NovaRenderQualityTier.Auto);

        /// <summary>切换当前 Profile 中的质量档位。</summary>
        bool SetQualityTier(NovaRenderQualityTier tier, bool remember = false);
        NovaRenderQualityTier RequestedTier { get; }
        event Action<NovaRenderQualityTier> TierChanged;

        /// <summary>
        /// 设置 0.5 到 1.0 的动态分辨率比例。只有当前档位启用动态分辨率时有效。
        /// 返回 false 表示未启用或服务已释放。
        /// </summary>
        bool SetRenderScale(float scale);

        /// <summary>注册相机并应用当前 HDR、MSAA 与动态分辨率策略。</summary>
        void RegisterCamera(Camera camera);

        /// <summary>注销相机，并恢复注册前的相机属性。</summary>
        void UnregisterCamera(Camera camera);
    }
}
