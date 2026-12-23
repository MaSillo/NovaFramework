using System;
using System.Collections.Generic;
using Nova.Core.Contracts;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Nova.Framework.Rendering
{
    /// <summary>Optional SRP effects can update their owned runtime settings without recreating resources.</summary>
    public interface IPostFxSettingsLease : IDisposable
    {
        void Apply(NovaEnvironmentProfile profile);
    }

    /// <summary>Temporary effect values. Exposure and saturation are deltas from neutral.</summary>
    [Serializable]
    public struct PostFxOptions
    {
        [Range(-5f, 5f)] public float Exposure;
        [Range(-100f, 100f)] public float Saturation;
        [Range(0f, 1f)] public float Vignette;
        [Range(0f, 10f)] public float BloomIntensity;
        [Tooltip("Reference NovaColorGrade.shader directly in Built-in projects so it is included in the build.")]
        public Shader BuiltinShader;
    }

    public interface IPostFxService : IDisposable
    {
        /// <summary>Disabling releases rendering resources and preserves live handles for re-enabling.</summary>
        bool Enabled { get; set; }
        int Count { get; }
        PostFxHandle Push(Camera camera, PostFxOptions options, float weight = 1f);
        bool TryGetCombinedSettings(Camera camera, out PostFxOptions options);
    }

    /// <summary>One temporary contribution. Dispose in any order. Weight zero pauses its contribution.</summary>
    public sealed class PostFxHandle : IDisposable
    {
        internal PostFxService Owner;
        internal readonly Camera Camera;
        internal readonly PostFxOptions Options;
        internal float Weight;

        internal PostFxHandle(PostFxService owner, Camera camera, PostFxOptions options, float weight)
        {
            Owner = owner;
            Camera = camera;
            Options = options;
            Weight = weight;
        }

        public bool IsAlive => Owner != null;
        public bool IsActive => Owner != null && Weight > 0f && Owner.IsActive(Camera);
        public bool SetWeight(float weight) => Owner != null && Owner.SetWeight(this, weight);
        public void Dispose() => Owner?.Release(this);
    }

    /// <summary>
    /// Main-thread camera effects with independent ownership. Exposure, saturation and bloom are
    /// summed, vignette uses the strongest contribution. Values are clamped after aggregation.
    /// Each camera owns a temporary profile and material or SRP lease. Shared assets remain unchanged.
    /// </summary>
    public sealed class PostFxService : IPostFxService
    {
        private sealed class CameraState
        {
            public Camera Camera;
            public readonly List<PostFxHandle> Handles = new List<PostFxHandle>();
            public EnvironmentService Backend;
            public NovaEnvironmentProfile Profile;
        }

        private readonly Dictionary<Camera, CameraState> _cameras = new Dictionary<Camera, CameraState>();
        private readonly IRenderService _render;
        private bool _enabled = true;
        private bool _disposed;

        public PostFxService(IRenderService render = null)
        {
            _render = render;
            if (_render != null) _render.TierChanged += OnTierChanged;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
#if UNITY_EDITOR
            UnityEditor.SceneManagement.EditorSceneManager.sceneClosed += OnSceneUnloaded;
#endif
        }

        [GameApi("启用或暂停临时后处理资源；暂停时保留贡献句柄", Stability = ApiStability.Stable)]
        public bool Enabled
        {
            get => _enabled && !_disposed;
            set
            {
                if (_disposed || _enabled == value) return;
                _enabled = value;
                RebuildAll();
            }
        }

        [GameApi("当前后处理贡献句柄数量", Stability = ApiStability.Stable)]
        public int Count { get; private set; }

        [GameApi("向相机添加一个可加权、可释放的临时后处理贡献", Stability = ApiStability.Stable)]
        public PostFxHandle Push(Camera camera, PostFxOptions options, float weight = 1f)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PostFxService));
            if (!camera) throw new ArgumentNullException(nameof(camera));
            if (!Finite(options.Exposure) || !Finite(options.Saturation) || !Finite(options.Vignette) ||
                !Finite(options.BloomIntensity) || !Finite(weight))
                throw new ArgumentException("Post effect values must be finite.", nameof(options));

            if (!_cameras.TryGetValue(camera, out var state))
            {
                state = new CameraState { Camera = camera };
                _cameras.Add(camera, state);
            }
            var handle = new PostFxHandle(this, camera, options, Mathf.Clamp01(weight));
            state.Handles.Add(handle);
            Count++;
            try
            {
                Rebuild(state);
                return handle;
            }
            catch
            {
                state.Handles.Remove(handle);
                handle.Owner = null;
                Count--;
                if (state.Handles.Count == 0)
                {
                    _cameras.Remove(camera);
                    ReleaseBackend(state);
                }
                else
                {
                    try { Rebuild(state); }
                    catch { /* Preserve the original allocation error after best-effort rollback. */ }
                }
                throw;
            }
        }

        public bool TryGetCombinedSettings(Camera camera, out PostFxOptions options)
        {
            if (camera && _cameras.TryGetValue(camera, out var state))
            {
                options = Combine(state);
                return true;
            }
            options = default;
            return false;
        }

        internal bool IsActive(Camera camera) => camera && _cameras.TryGetValue(camera, out var state) &&
                                                state.Backend != null && state.Backend.PostFxActive;

        internal bool SetWeight(PostFxHandle handle, float weight)
        {
            if (_disposed || handle.Owner != this || !Finite(weight)) return false;
            weight = Mathf.Clamp01(weight);
            if (handle.Weight == weight) return true;
            if (!_cameras.TryGetValue(handle.Camera, out var state)) return false;
            var previous = handle.Weight;
            handle.Weight = weight;
            try { Rebuild(state); }
            catch
            {
                handle.Weight = previous;
                try { Rebuild(state); }
                catch { /* Preserve the original backend error after best-effort rollback. */ }
                throw;
            }
            return true;
        }

        internal void Release(PostFxHandle handle)
        {
            if (handle.Owner != this) return;
            handle.Owner = null;
            if (!_cameras.TryGetValue(handle.Camera, out var state) || !state.Handles.Remove(handle)) return;
            Count--;
            if (state.Handles.Count == 0)
            {
                _cameras.Remove(handle.Camera);
                ReleaseBackend(state);
            }
            else Rebuild(state);
        }

        private bool QualityAllowsEffects => _render == null || !_render.ActiveProfile ||
            _render.ActiveProfile.GetSettings(_render.ActiveTier).EnablePostFx;

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static PostFxOptions Combine(CameraState state)
        {
            var result = new PostFxOptions();
            foreach (var handle in state.Handles)
            {
                if (handle.Weight <= 0f) continue;
                var value = handle.Options;
                result.Exposure += Mathf.Clamp(value.Exposure, -5f, 5f) * handle.Weight;
                result.Saturation += Mathf.Clamp(value.Saturation, -100f, 100f) * handle.Weight;
                result.BloomIntensity += Mathf.Clamp(value.BloomIntensity, 0f, 10f) * handle.Weight;
                result.Vignette = Mathf.Max(result.Vignette, Mathf.Clamp01(value.Vignette) * handle.Weight);
                // If callers supply different Built-in shaders, the newest nonzero contribution selects it.
                if (value.BuiltinShader) result.BuiltinShader = value.BuiltinShader;
            }
            result.Exposure = Mathf.Clamp(result.Exposure, -5f, 5f);
            result.Saturation = Mathf.Clamp(result.Saturation, -100f, 100f);
            result.BloomIntensity = Mathf.Clamp(result.BloomIntensity, 0f, 10f);
            return result;
        }

        private void Rebuild(CameraState state)
        {
            if (!_enabled || !QualityAllowsEffects || !state.Camera)
            {
                ReleaseBackend(state);
                return;
            }
            bool hasContribution = false;
            foreach (var handle in state.Handles)
                if (handle.Weight > 0f) { hasContribution = true; break; }
            if (!hasContribution)
            {
                ReleaseBackend(state);
                return;
            }

            var options = Combine(state);
            if (state.Profile && state.Backend != null)
            {
                ApplyOptions(state.Profile, options);
                if (state.Backend.RefreshPostFx()) return;
            }
            var profile = ScriptableObject.CreateInstance<NovaEnvironmentProfile>();
            profile.name = "Nova Temporary Camera Effects";
            profile.hideFlags = HideFlags.HideAndDontSave;
            ApplyOptions(profile, options);
            var backend = new EnvironmentService();
            try { backend.ApplyProfile(profile, state.Camera); }
            catch
            {
                backend.Dispose();
                ReleaseObject(profile);
                throw;
            }
            // Acquire the replacement before releasing the old SRP lease so camera state stays owned.
            ReleaseBackend(state);
            state.Backend = backend;
            state.Profile = profile;
        }

        private static void ApplyOptions(NovaEnvironmentProfile profile, PostFxOptions options)
        {
            profile.EnablePostFx = true;
            profile.Exposure = options.Exposure;
            profile.Saturation = options.Saturation;
            profile.Vignette = options.Vignette;
            profile.BloomIntensity = options.BloomIntensity;
            profile.BuiltinPostFxShader = options.BuiltinShader;
        }

        private static void ReleaseBackend(CameraState state)
        {
            state.Backend?.Dispose();
            state.Backend = null;
            ReleaseObject(state.Profile);
            state.Profile = null;
        }

        private static void ReleaseObject(Object value)
        {
            if (!value) return;
            if (Application.isPlaying) Object.Destroy(value);
            else Object.DestroyImmediate(value);
        }

        private void OnTierChanged(NovaRenderQualityTier tier) => RebuildAll();

        private void RebuildAll()
        {
            foreach (var state in _cameras.Values) Rebuild(state);
        }

        private void OnSceneUnloaded(Scene scene)
        {
            var removed = new List<Camera>();
            foreach (var pair in _cameras)
            {
                var state = pair.Value;
                if (state.Camera && state.Camera.gameObject.scene != scene) continue;
                ReleaseBackend(state);
                foreach (var handle in state.Handles) handle.Owner = null;
                Count -= state.Handles.Count;
                removed.Add(pair.Key);
            }
            foreach (var camera in removed) _cameras.Remove(camera);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_render != null) _render.TierChanged -= OnTierChanged;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
#if UNITY_EDITOR
            UnityEditor.SceneManagement.EditorSceneManager.sceneClosed -= OnSceneUnloaded;
#endif
            foreach (var state in _cameras.Values)
            {
                ReleaseBackend(state);
                foreach (var handle in state.Handles) handle.Owner = null;
            }
            _cameras.Clear();
            Count = 0;
        }
    }
}
