using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Contracts;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>Scene-local effect instances backed by Nova asset handles. Use on the Unity main thread.</summary>
    public interface IVfxService : IDisposable
    {
        int ActiveCount { get; }
        int IdleCount { get; }

        /// <summary>
        /// Plays a prefab at a world-space pose. The parent scene (or current scene) owns the effect.
        /// Cancellation applies until playback starts. Dispose the returned handle to stop early.
        /// A positive timeout also caps looping or non-particle effects. With zero timeout,
        /// non-particle effects remain active until explicitly returned or their scene unloads.
        /// </summary>
        UniTask<VfxHandle> PlayAsync(string key, Vector3 position, Quaternion rotation,
            Transform parent = null, float timeout = 0f, CancellationToken ct = default);

        /// <summary>Plays a prefab with optional sorting, particle mask, scale, speed, and timeout overrides.</summary>
        UniTask<VfxHandle> PlayAsync(string key, Vector3 position, Quaternion rotation,
            Transform parent, VfxPlayOptions options, CancellationToken ct = default);

        /// <summary>Advance timeouts and recycle completed particle systems once per frame.</summary>
        void Tick(float deltaTime);

        /// <summary>Release pooled instances and their AB references without stopping active effects.</summary>
        void Trim();
    }

    /// <summary>One playback only. A stale handle can never stop a later playback of the same clone.</summary>
    public sealed class VfxHandle : IDisposable
    {
        private VfxService _owner;
        internal VfxService.Slot Slot { get; private set; }
        internal float Remaining;
        internal readonly float Timeout;
        private readonly CancellationTokenSource _lifetime = new();
        private List<IDisposable> _resources;
        internal CancellationToken LifetimeToken => _lifetime.Token;

        internal VfxHandle(VfxService owner, VfxService.Slot slot, float timeout)
        {
            _owner = owner;
            Slot = slot;
            Remaining = Timeout = timeout;
        }

        public GameObject Instance => Slot?.Instance;
        public bool IsPlaying => Instance != null;

        public void Dispose() => _owner?.Release(this);

        /// <summary>Restarts particle systems or toggles a non-particle effect instance.</summary>
        [GameApi("重新播放当前特效句柄", Stability = ApiStability.Stable)]
        public bool Replay() => _owner != null && _owner.Replay(this);

        /// <summary>Deactivating returns the effect to its pool. Activating replays the current handle.</summary>
        [GameApi("启用时重播特效，禁用时停止并归还对象池", Stability = ApiStability.Stable)]
        public bool SetActive(bool active) => active ? Replay() : Stop();

        /// <summary>Directly toggles the current GameObject while keeping this playback and its resources alive.</summary>
        [GameApi("只切换特效 GameObject 激活状态并保留句柄和资源", Stability = ApiStability.Stable)]
        public bool SetEffectActive(bool active) => _owner != null && _owner.SetEffectActive(this, active);

        [GameApi("停止并归还当前特效；同时释放句柄拥有的材质和后处理资源", Stability = ApiStability.Stable)]
        public bool Stop()
        {
            if (_owner == null) return false;
            _owner.Release(this);
            return true;
        }

        [GameApi("设置特效内部 SortingGroup 的排序序号", Stability = ApiStability.Stable)]
        public bool SetSortingOrder(int sortingOrder) => _owner != null && _owner.SetSortingOrder(this, sortingOrder);
        [GameApi("设置当前特效粒子播放速度倍率", Stability = ApiStability.Stable)]
        public bool SetPlaybackSpeed(float speed) => _owner != null && _owner.SetPlaybackSpeed(this, speed);
        [GameApi("设置当前特效粒子 Renderer 的 SpriteMaskInteraction", Stability = ApiStability.Stable)]
        public bool SetParticleMaskInteraction(SpriteMaskInteraction interaction) =>
            _owner != null && _owner.SetParticleMaskInteraction(this, interaction);
        [GameApi("设置特效根节点或粒子 Renderer 的缩放覆盖", Stability = ApiStability.Stable)]
        public bool SetScale(Vector3 scale, VfxScaleMode mode = VfxScaleMode.Root) =>
            _owner != null && _owner.SetScale(this, scale, mode);
        /// <summary>Restores authored root and particle-renderer scales for the current playback.</summary>
        [GameApi("恢复特效 prefab 原始根节点和粒子 Renderer 缩放", Stability = ApiStability.Stable)]
        public bool ResetScale() => _owner != null && _owner.ResetScale(this);
        /// <summary>Sets the root transform's local scale directly.</summary>
        public bool SetLocalScale(Vector3 scale) => SetTransformScale(scale);
        /// <summary>Sets the root transform's local scale directly.</summary>
        [GameApi("直接设置特效根节点 localScale", Stability = ApiStability.Stable)]
        public bool SetTransformScale(Vector3 scale) => _owner != null && _owner.SetTransformScale(this, scale);
        /// <summary>Disables Play On Awake on every particle system in the current instance.</summary>
        [GameApi("关闭当前特效所有粒子系统的 Play On Awake", Stability = ApiStability.Stable)]
        public bool DisablePlayOnAwake() => _owner != null && _owner.DisablePlayOnAwake(this);
        [GameApi("通过 MaterialPropertyBlock 设置特效 Renderer 颜色", Stability = ApiStability.Stable)]
        public bool SetRendererColor(Renderer renderer, int property, Color color) =>
            _owner != null && _owner.SetRendererColor(this, renderer, property, color);
        [GameApi("通过 MaterialPropertyBlock 设置特效 Renderer 浮点属性", Stability = ApiStability.Stable)]
        public bool SetRendererFloat(Renderer renderer, int property, float value) =>
            _owner != null && _owner.SetRendererFloat(this, renderer, property, value);

        /// <summary>Overrides a single material slot without changing the shared asset.</summary>
        [GameApi("通过 MaterialPropertyBlock 设置特效指定材质槽颜色", Stability = ApiStability.Stable)]
        public bool SetRendererColor(Renderer renderer, int materialIndex, int property, Color color) =>
            _owner != null && materialIndex >= 0 && _owner.SetRendererColor(this, renderer, property, color, materialIndex);
        [GameApi("通过 MaterialPropertyBlock 设置特效指定材质槽浮点属性", Stability = ApiStability.Stable)]
        public bool SetRendererFloat(Renderer renderer, int materialIndex, int property, float value) =>
            _owner != null && materialIndex >= 0 && _owner.SetRendererFloat(this, renderer, property, value, materialIndex);

        /// <summary>Adds a weighted camera post effect that is released with this playback.</summary>
        [GameApi("把临时相机后处理绑定到当前特效生命周期", Stability = ApiStability.Stable)]
        public PostFxHandle PushPostFx(IPostFxService service, Camera camera, PostFxOptions options, float weight = 1f)
        {
            if (service == null) throw new ArgumentNullException(nameof(service));
            if (_owner == null) return null;
            var effect = service.Push(camera, options, weight);
            Own(effect);
            return effect;
        }

        /// <summary>Loads a material through Nova assets and retains it until replacement or return.</summary>
        [GameApi("通过 Nova 资源 key 异步替换特效 Renderer 材质槽，并在句柄结束时释放", Stability = ApiStability.Stable)]
        public UniTask<bool> SetMaterialAsync(Renderer renderer, int materialIndex, string key, CancellationToken ct = default) =>
            _owner != null ? _owner.SetMaterialAsync(this, renderer, materialIndex, key, ct) : UniTask.FromResult(false);

        /// <summary>Creates one owned material instance per slot. It is destroyed on return.</summary>
        [GameApi("获取特效材质槽的独立材质副本；副本由句柄在归还时销毁", Stability = ApiStability.Stable)]
        public Material GetMaterialInstance(Renderer renderer, int materialIndex = 0) =>
            _owner?.GetMaterialInstance(this, renderer, materialIndex);

        /// <summary>Transfers a temporary resource to this playback, including post effects.</summary>
        [GameApi("把临时资源交给特效句柄统一销毁", Stability = ApiStability.Stable)]
        public bool Own(IDisposable resource)
        {
            if (resource == null) return false;
            if (_owner == null) { resource.Dispose(); return false; }
            (_resources ??= new List<IDisposable>()).Add(resource);
            return true;
        }

        [GameApi("设置当前特效父节点并可选择保持世界坐标", Stability = ApiStability.Stable)]
        public bool SetParent(Transform parent, bool worldPositionStays = true)
        {
            var instance = Instance;
            if (!instance || (parent && parent.gameObject.scene != instance.scene)) return false;
            instance.transform.SetParent(parent, worldPositionStays);
            return true;
        }

        [GameApi("设置当前特效 localPosition", Stability = ApiStability.Stable)]
        public bool SetLocalPosition(Vector3 position)
        {
            if (!Instance) return false;
            Instance.transform.localPosition = position;
            return true;
        }

        [GameApi("设置当前特效 localRotation", Stability = ApiStability.Stable)]
        public bool SetLocalRotation(Quaternion rotation)
        {
            if (!Instance) return false;
            Instance.transform.localRotation = rotation;
            return true;
        }

        internal void Detach()
        {
            _owner = null;
            Slot = null;
            try { _lifetime.Cancel(); }
            catch (Exception error) { Debug.LogException(error); }
            finally { _lifetime.Dispose(); }
            if (_resources == null) return;
            for (var i = _resources.Count - 1; i >= 0; i--)
                try { _resources[i].Dispose(); }
                catch (Exception error) { Debug.LogException(error); }
            _resources.Clear();
        }
    }
}
