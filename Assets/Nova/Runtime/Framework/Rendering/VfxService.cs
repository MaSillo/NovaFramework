using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Contracts;
using Nova.Framework.Assets;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Nova.Framework.Rendering
{
    /// <summary>
    /// Each pooled clone owns one handle for its exact prefab revision. Pools never cross scene
    /// boundaries. An inactive staging parent prevents OnEnable before positioning a new clone.
    /// </summary>
    public sealed class VfxService : IVfxService
    {
        internal sealed class Slot
        {
            internal Scene Scene;
            internal GameObject Instance;
            internal IAssetHandle<GameObject> Asset;
            internal ParticleSystem[] Particles;
            internal float[] ParticleSpeeds;
            internal bool[] ParticlePlayOnAwake;
            internal ParticleSystemRenderer[] ParticleRenderers;
            internal Vector3[] ParticleRendererScales;
            internal SpriteMaskInteraction[] ParticleMasks;
            internal TrailRenderer[] Trails;
            internal Renderer[] Renderers;
            internal VfxMaterialState Materials;
            internal Vector3 RootScale;
            internal SortingGroup Sorting;
            internal bool SortingAdded;
            internal bool SortingEnabled;
            internal int SortingOrder;
            internal Vector3 RootScaleMultiplier = Vector3.one;
            internal Vector3 ParticleScaleMultiplier = Vector3.one;
            internal bool HasDirectRootScale;
            internal Vector3 DirectRootScale;
            internal bool AdaptParticleScaleToScreenWidth;
            internal bool EffectInactive;

            internal bool HasFinished()
            {
                if (Particles.Length == 0) return false;
                foreach (var particle in Particles)
                    if (particle && particle.gameObject.activeInHierarchy && particle.IsAlive(false))
                        return false;
                return true;
            }

            internal void Destroy()
            {
                try { Materials?.Reset(); DestroyObject(Instance); }
                finally { Asset.Dispose(); }
            }
        }

        private sealed class ScenePool : IDisposable
        {
            internal readonly CancellationTokenSource Lifetime = new();
            internal GameObject Root;

            internal Transform GetRoot(Scene scene)
            {
                if (Root) return Root.transform;
                Root = new GameObject("[Nova] Idle VFX");
                Root.SetActive(false);
                if (Root.scene != scene) SceneManager.MoveGameObjectToScene(Root, scene);
                return Root.transform;
            }

            public void Dispose()
            {
                Lifetime.Cancel();
                Lifetime.Dispose();
                DestroyObject(Root);
            }
        }

        private readonly IAssetService _assets;
        private readonly Dictionary<Scene, ScenePool> _pools = new();
        private readonly List<VfxHandle> _active = new();
        private readonly List<Slot> _idle = new();
        private bool _disposed;

        public int ActiveCount => _active.Count;
        public int IdleCount => _idle.Count;
        public int MaxIdle { get; set; } = 32;

        public VfxService(IAssetService assets)
        {
            _assets = assets ?? throw new ArgumentNullException(nameof(assets));
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        [GameApi("按资源 key 播放场景特效；返回句柄必须在功能结束时 Dispose", Stability = ApiStability.Stable)]
        public async UniTask<VfxHandle> PlayAsync(string key, Vector3 position, Quaternion rotation,
            Transform parent = null, float timeout = 0f, CancellationToken ct = default)
        {
            return await PlayAsync(key, position, rotation, parent,
                new VfxPlayOptions { Timeout = timeout }, ct);
        }

        [GameApi("按资源 key 播放带选项的场景特效；句柄拥有 prefab、材质和后处理临时资源", Stability = ApiStability.Stable)]
        public async UniTask<VfxHandle> PlayAsync(string key, Vector3 position, Quaternion rotation,
            Transform parent, VfxPlayOptions options, CancellationToken ct = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VfxService));
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("VFX key is empty.", nameof(key));
            ValidateOptions(options);
            ct.ThrowIfCancellationRequested();
            bool attached = !ReferenceEquals(parent, null);
            if (attached && !parent) throw new OperationCanceledException("VFX parent was destroyed.");
            var scene = attached ? parent.gameObject.scene : SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("VFX requires a loaded scene.");

            if (!_pools.TryGetValue(scene, out var pool))
                _pools.Add(scene, pool = new ScenePool());
            using var linked = ct.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(ct, pool.Lifetime.Token) : null;
            var token = linked?.Token ?? pool.Lifetime.Token;

            // Always consult the revision-aware asset service first. A hot update can replace the
            // prefab for a key while instances of the previous revision are still on screen.
            var asset = await _assets.LoadAsync<GameObject>(key, token);
            Slot slot = null;
            try
            {
                token.ThrowIfCancellationRequested();
                if (!scene.isLoaded || (attached && (!parent || parent.gameObject.scene != scene)))
                    throw new OperationCanceledException("VFX owner left its scene.");
                if (asset == null || !asset.IsValid || !asset.Asset)
                    throw new InvalidOperationException($"Invalid VFX prefab '{key}'.");

                var root = pool.GetRoot(scene);
                slot = TakeIdle(scene, asset);
                if (slot == null)
                {
                    slot = new Slot { Scene = scene, Asset = asset };
                    asset = null; // transfer ownership to the slot
                    slot.Instance = Object.Instantiate(slot.Asset.Asset, root, false);
                    slot.Instance.SetActive(false);
                    slot.Particles = slot.Instance.GetComponentsInChildren<ParticleSystem>(true);
                    slot.ParticleSpeeds = new float[slot.Particles.Length];
                    slot.ParticlePlayOnAwake = new bool[slot.Particles.Length];
                    for (var i = 0; i < slot.Particles.Length; i++)
                    {
                        var main = slot.Particles[i].main;
                        slot.ParticleSpeeds[i] = main.simulationSpeed;
                        slot.ParticlePlayOnAwake[i] = main.playOnAwake;
                    }
                    slot.ParticleRenderers = slot.Instance.GetComponentsInChildren<ParticleSystemRenderer>(true);
                    slot.ParticleRendererScales = new Vector3[slot.ParticleRenderers.Length];
                    slot.ParticleMasks = new SpriteMaskInteraction[slot.ParticleRenderers.Length];
                    for (var i = 0; i < slot.ParticleRenderers.Length; i++)
                    {
                        slot.ParticleRendererScales[i] = slot.ParticleRenderers[i].transform.localScale;
                        slot.ParticleMasks[i] = slot.ParticleRenderers[i].maskInteraction;
                    }
                    slot.Trails = slot.Instance.GetComponentsInChildren<TrailRenderer>(true);
                    slot.Renderers = slot.Instance.GetComponentsInChildren<Renderer>(true);
                    slot.Materials = new VfxMaterialState(slot.Renderers);
                    slot.RootScale = slot.Asset.Asset.transform.localScale;
                    slot.Sorting = slot.Instance.GetComponent<SortingGroup>();
                    if (slot.Sorting)
                    {
                        slot.SortingEnabled = slot.Sorting.enabled;
                        slot.SortingOrder = slot.Sorting.sortingOrder;
                    }
                    foreach (var particle in slot.Particles)
                    {
                        var main = particle.main;
                        if (main.stopAction == ParticleSystemStopAction.Destroy ||
                            main.stopAction == ParticleSystemStopAction.Disable)
                            main.stopAction = ParticleSystemStopAction.None;
                    }
                    foreach (var trail in slot.Trails) trail.autodestruct = false;
                }

                var instance = slot.Instance;
                ResetOverrides(slot);
                instance.transform.SetParent(parent, false);
                instance.transform.localScale = slot.RootScale;
                instance.transform.SetPositionAndRotation(position, rotation);
                ApplyOptions(slot, options);
                instance.SetActive(true);
                token.ThrowIfCancellationRequested(); // OnEnable can dispose the service
                if (!instance) throw new OperationCanceledException("VFX instance was destroyed.");
                foreach (var trail in slot.Trails) if (trail) trail.Clear();
                foreach (var particle in slot.Particles)
                    if (particle && particle.gameObject.activeInHierarchy && !particle.isPlaying &&
                        !IsSubEmitter(particle, slot.Particles))
                        particle.Play(false);
                var handle = new VfxHandle(this, slot, options.Timeout);
                _active.Add(handle);
                slot = null;
                return handle;
            }
            finally
            {
                slot?.Destroy();
                asset?.Dispose();
            }
        }

        private static void ValidateOptions(VfxPlayOptions options)
        {
            if (!IsFinite(options.Timeout) || options.Timeout < 0f)
                throw new ArgumentOutOfRangeException(nameof(options), "VFX timeout must be finite and non-negative.");
            if (options.OverridePlaybackSpeed && (!IsFinite(options.PlaybackSpeed) || options.PlaybackSpeed < 0f))
                throw new ArgumentOutOfRangeException(nameof(options), "VFX playback speed must be finite and non-negative.");
            if (options.OverrideScale && (!IsFinite(options.Scale.x) || !IsFinite(options.Scale.y) || !IsFinite(options.Scale.z)))
                throw new ArgumentOutOfRangeException(nameof(options), "VFX scale must be finite.");
            if (options.ScaleMode < VfxScaleMode.Root || options.ScaleMode > VfxScaleMode.RootAndParticleRenderers)
                throw new ArgumentOutOfRangeException(nameof(options), "Unknown VFX scale mode.");
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static void ResetOverrides(Slot slot)
        {
            if (slot.Instance) slot.Instance.transform.localScale = slot.RootScale;
            for (var i = 0; i < slot.Particles.Length; i++)
            {
                var particle = slot.Particles[i];
                if (particle)
                {
                    var main = particle.main;
                    main.simulationSpeed = slot.ParticleSpeeds[i];
                    main.playOnAwake = slot.ParticlePlayOnAwake[i];
                }
            }
            for (var i = 0; i < slot.ParticleRenderers.Length; i++)
            {
                var renderer = slot.ParticleRenderers[i];
                if (!renderer) continue;
                renderer.transform.localScale = slot.ParticleRendererScales[i];
                renderer.maskInteraction = slot.ParticleMasks[i];
            }
            slot.RootScaleMultiplier = Vector3.one;
            slot.ParticleScaleMultiplier = Vector3.one;
            slot.HasDirectRootScale = false;
            slot.DirectRootScale = Vector3.zero;
            slot.AdaptParticleScaleToScreenWidth = false;
            slot.EffectInactive = false;
            ApplyScale(slot);
            slot.Materials.Reset();
            if (slot.Sorting)
            {
                slot.Sorting.enabled = slot.SortingAdded ? false : slot.SortingEnabled;
                if (!slot.SortingAdded) slot.Sorting.sortingOrder = slot.SortingOrder;
            }
        }

        private void ApplyOptions(Slot slot, VfxPlayOptions options)
        {
            slot.AdaptParticleScaleToScreenWidth = options.AdaptParticleScaleToScreenWidth;
            if (options.OverrideScale)
            {
                if (options.ScaleMode == VfxScaleMode.Root || options.ScaleMode == VfxScaleMode.RootAndParticleRenderers)
                {
                    slot.RootScaleMultiplier = options.Scale;
                    slot.HasDirectRootScale = false;
                }
                if (options.ScaleMode == VfxScaleMode.ParticleRenderers ||
                    options.ScaleMode == VfxScaleMode.RootAndParticleRenderers)
                    slot.ParticleScaleMultiplier = options.Scale;
            }
            ApplyScale(slot);
            if (options.OverrideSortingOrder) SetSortingOrder(slot, options.SortingOrder);
            if (options.OverrideMaskInteraction) SetParticleMaskInteraction(slot, options.MaskInteraction);
            if (options.OverridePlaybackSpeed) SetPlaybackSpeed(slot, options.PlaybackSpeed);
        }

        private static void SetSortingOrder(Slot slot, int sortingOrder)
        {
            if (!slot.Sorting)
            {
                slot.Sorting = slot.Instance.AddComponent<SortingGroup>();
                slot.SortingAdded = true;
            }
            slot.Sorting.enabled = true;
            slot.Sorting.sortingOrder = sortingOrder;
        }

        private static void SetPlaybackSpeed(Slot slot, float speed)
        {
            for (var i = 0; i < slot.Particles.Length; i++)
                if (slot.Particles[i]) { var main = slot.Particles[i].main; main.simulationSpeed = slot.ParticleSpeeds[i] * speed; }
        }

        private static void SetParticleMaskInteraction(Slot slot, SpriteMaskInteraction interaction)
        {
            foreach (var renderer in slot.ParticleRenderers) if (renderer) renderer.maskInteraction = interaction;
        }

        private static void SetScale(Slot slot, Vector3 scale, VfxScaleMode mode)
        {
            if (mode == VfxScaleMode.Root || mode == VfxScaleMode.RootAndParticleRenderers)
            {
                slot.RootScaleMultiplier = scale;
                slot.HasDirectRootScale = false;
            }
            if (mode == VfxScaleMode.ParticleRenderers || mode == VfxScaleMode.RootAndParticleRenderers)
                slot.ParticleScaleMultiplier = scale;
            ApplyScale(slot);
        }

        private static void ApplyScale(Slot slot)
        {
            if (slot.Instance)
                slot.Instance.transform.localScale = slot.HasDirectRootScale
                    ? slot.DirectRootScale
                    : Vector3.Scale(slot.RootScale, slot.RootScaleMultiplier);

            var adaptiveFactor = slot.AdaptParticleScaleToScreenWidth
                ? GetAdaptiveParticleScaleFactor(Screen.width, Screen.height)
                : 1f;
            var particleMultiplier = slot.ParticleScaleMultiplier * adaptiveFactor;
            for (var i = 0; i < slot.ParticleRenderers.Length; i++)
                if (slot.ParticleRenderers[i])
                    slot.ParticleRenderers[i].transform.localScale =
                        Vector3.Scale(slot.ParticleRendererScales[i], particleMultiplier);
        }

        private static float GetAdaptiveParticleScaleFactor(int width, int height)
        {
            if (width <= 0 || height <= 0) return 1f;
            const float designAspect = 720f / 1280f;
            var currentAspect = width / (float)height;
            return currentAspect <= designAspect ? currentAspect / designAspect : 1f;
        }

        private bool TryGetActiveSlot(VfxHandle handle, out Slot slot)
        {
            slot = handle?.Slot;
            return !_disposed && slot != null && slot.Instance && _active.Contains(handle);
        }

        internal bool Replay(VfxHandle handle)
        {
            if (!TryGetActiveSlot(handle, out var slot)) return false;
            handle.Remaining = handle.Timeout;
            slot.EffectInactive = false;
            if (!slot.Instance.activeSelf) slot.Instance.SetActive(true);
            foreach (var trail in slot.Trails) if (trail) trail.Clear();
            if (slot.Particles.Length == 0)
            {
                slot.Instance.SetActive(false);
                slot.Instance.SetActive(true);
                return true;
            }
            foreach (var particle in slot.Particles)
                if (particle && particle.gameObject.activeInHierarchy && !IsSubEmitter(particle, slot.Particles))
                {
                    particle.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                    particle.Play(false);
                }
            return true;
        }

        internal bool SetEffectActive(VfxHandle handle, bool active)
        {
            if (!TryGetActiveSlot(handle, out var slot)) return false;
            slot.EffectInactive = !active;
            slot.Instance.SetActive(active);
            return TryGetActiveSlot(handle, out var current) && current == slot;
        }

        internal bool ResetScale(VfxHandle handle)
        {
            if (!TryGetActiveSlot(handle, out var slot)) return false;
            slot.RootScaleMultiplier = Vector3.one;
            slot.ParticleScaleMultiplier = Vector3.one;
            slot.HasDirectRootScale = false;
            slot.DirectRootScale = Vector3.zero;
            ApplyScale(slot);
            return true;
        }

        internal bool SetTransformScale(VfxHandle handle, Vector3 scale)
        {
            if (!TryGetActiveSlot(handle, out var slot) || !IsFinite(scale.x) ||
                !IsFinite(scale.y) || !IsFinite(scale.z)) return false;
            slot.HasDirectRootScale = true;
            slot.DirectRootScale = scale;
            ApplyScale(slot);
            return true;
        }

        internal bool DisablePlayOnAwake(VfxHandle handle)
        {
            if (!TryGetActiveSlot(handle, out var slot)) return false;
            foreach (var particle in slot.Particles)
                if (particle)
                {
                    var main = particle.main;
                    main.playOnAwake = false;
                }
            return true;
        }

        internal bool SetSortingOrder(VfxHandle handle, int sortingOrder)
        {
            if (!TryGetActiveSlot(handle, out var slot)) return false;
            SetSortingOrder(slot, sortingOrder);
            return true;
        }

        internal bool SetPlaybackSpeed(VfxHandle handle, float speed)
        {
            if (!TryGetActiveSlot(handle, out var slot) || !IsFinite(speed) || speed < 0f) return false;
            SetPlaybackSpeed(slot, speed);
            return true;
        }

        internal bool SetParticleMaskInteraction(VfxHandle handle, SpriteMaskInteraction interaction)
        {
            if (!TryGetActiveSlot(handle, out var slot)) return false;
            SetParticleMaskInteraction(slot, interaction);
            return true;
        }

        internal bool SetScale(VfxHandle handle, Vector3 scale, VfxScaleMode mode)
        {
            if (!TryGetActiveSlot(handle, out var slot) || !IsFinite(scale.x) || !IsFinite(scale.y) || !IsFinite(scale.z) ||
                mode < VfxScaleMode.Root || mode > VfxScaleMode.RootAndParticleRenderers) return false;
            SetScale(slot, scale, mode);
            return true;
        }

        internal bool SetRendererColor(VfxHandle handle, Renderer renderer, int property, Color color, int materialIndex = -1)
            => TryGetActiveSlot(handle, out var slot) && slot.Materials.SetColor(renderer, materialIndex, property, color);

        internal bool SetRendererFloat(VfxHandle handle, Renderer renderer, int property, float value, int materialIndex = -1)
            => TryGetActiveSlot(handle, out var slot) && slot.Materials.SetFloat(renderer, materialIndex, property, value);

        internal Material GetMaterialInstance(VfxHandle handle, Renderer renderer, int materialIndex)
            => TryGetActiveSlot(handle, out var slot) ? slot.Materials.GetMaterialInstance(renderer, materialIndex) : null;

        internal async UniTask<bool> SetMaterialAsync(VfxHandle handle, Renderer renderer, int materialIndex,
            string key, CancellationToken ct)
        {
            if (!TryGetActiveSlot(handle, out var slot) ||
                !slot.Materials.TryBeginRequest(renderer, materialIndex, out var request)) return false;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, handle.LifetimeToken);
            var lease = await _assets.LoadAsync<Material>(key, linked.Token);
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                if (!TryGetActiveSlot(handle, out var current) || current != slot ||
                    lease == null || !lease.IsValid || !lease.Asset) return false;
                if (!slot.Materials.TrySetMaterial(renderer, materialIndex, request, lease)) return false;
                lease = null;
                return true;
            }
            finally { lease?.Dispose(); }
        }

        private static bool IsSubEmitter(ParticleSystem particle, ParticleSystem[] all)
        {
            foreach (var other in all)
            {
                if (!other) continue;
                var emitters = other.subEmitters;
                for (int i = 0; i < emitters.subEmittersCount; ++i)
                    if (emitters.GetSubEmitterSystem(i) == particle) return true;
            }
            return false;
        }

        private Slot TakeIdle(Scene scene, IAssetHandle<GameObject> asset)
        {
            for (var i = _idle.Count - 1; i >= 0; --i)
            {
                var slot = _idle[i];
                if (slot.Scene != scene ||
                    !string.Equals(slot.Asset.Key, asset.Key, StringComparison.OrdinalIgnoreCase)) continue;
                _idle.RemoveAt(i);
                if (slot.Instance && slot.Asset.Asset == asset.Asset) return slot;
                slot.Destroy();
            }
            return null;
        }

        [GameApi("推进特效超时和粒子完成回收；由 GameBootstrap 每帧调用一次", Stability = ApiStability.Stable)]
        public void Tick(float deltaTime)
        {
            if (_disposed) return;
            if (!IsFinite(deltaTime) || deltaTime < 0) deltaTime = 0;
            for (var i = _active.Count - 1; i >= 0; --i)
            {
                if (i >= _active.Count) continue; // another effect may stop during OnDisable
                var handle = _active[i];
                if (!handle.Instance)
                {
                    Release(handle);
                    continue;
                }
                if (handle.Slot.EffectInactive) continue;
                if (!handle.Instance.activeSelf ||
                    (handle.Remaining > 0 && (handle.Remaining -= deltaTime) <= 0) ||
                    handle.Slot.HasFinished())
                    Release(handle);
            }
            for (var i = _idle.Count - 1; i >= 0; --i)
            {
                var slot = _idle[i];
                if (slot.Instance) continue;
                _idle.RemoveAt(i);
                slot.Destroy();
            }
        }

        internal void Release(VfxHandle handle)
        {
            var slot = handle.Slot;
            if (slot == null) return;
            _active.Remove(handle);
            handle.Detach();
            if (!_disposed && slot.Instance && slot.Scene.isLoaded &&
                _pools.TryGetValue(slot.Scene, out var pool) && pool.Root)
            {
                foreach (var particle in slot.Particles)
                    if (particle) particle.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                ResetOverrides(slot);
                if (slot.Instance) slot.Instance.SetActive(false);
                if (slot.Instance && pool.Root && !_disposed && _idle.Count < MaxIdle)
                {
                    slot.Instance.transform.SetParent(pool.Root.transform, false);
                    _idle.Add(slot);
                    return;
                }
            }
            slot.Destroy();
        }

        [GameApi("释放空闲特效实例及其 AssetBundle 句柄，不影响正在播放的特效", Stability = ApiStability.Stable)]
        public void Trim()
        {
            while (_idle.Count > 0)
            {
                var slot = _idle[_idle.Count - 1];
                _idle.RemoveAt(_idle.Count - 1);
                slot.Destroy();
            }
        }

        private void OnSceneUnloaded(Scene scene)
        {
            if (!_pools.TryGetValue(scene, out var pool)) return;
            _pools.Remove(scene);
            pool.Dispose();
            for (var i = _active.Count - 1; i >= 0; --i)
                if (i < _active.Count && _active[i].Slot.Scene == scene) Release(_active[i]);
            for (var i = _idle.Count - 1; i >= 0; --i)
            {
                var slot = _idle[i];
                if (slot.Scene != scene) continue;
                _idle.RemoveAt(i);
                slot.Destroy();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            foreach (var pool in _pools.Values) pool.Dispose();
            _pools.Clear();
            while (_active.Count > 0) Release(_active[_active.Count - 1]);
            Trim();
        }

        private static void DestroyObject(GameObject go)
        {
            if (!go) return;
            if (Application.isPlaying) Object.Destroy(go);
            else Object.DestroyImmediate(go);
        }
    }
}
