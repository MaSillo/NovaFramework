using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Nova.Framework.Rendering
{
    public interface IVisibilityService : IDisposable
    {
        int VisibleSegments { get; }
        int SubmittedInstances { get; }
        IDisposable Track(Transform root, float maxDistance = 0f, float radius = 0f);
        void Tick(Camera camera);
        int DrawInstances(Camera camera, Mesh mesh, Material material, Matrix4x4[] transforms, int layer = 0, int submesh = 0);
    }

    /// <summary>Opt-in, non-overlapping segment hierarchies. Native LODGroup still chooses mesh detail.</summary>
    public sealed class VisibilityService : IVisibilityService
    {
        private sealed class Segment : IDisposable, IComparable<Segment>
        {
            public VisibilityService Owner;
            public Transform Root;
            public Renderer[] Renderers;
            public bool[] Previous;
            public bool Hidden;
            public float Distance, Radius, MaxDistance;
            public int Order;
            public int CompareTo(Segment other)
            {
                int result = Distance.CompareTo(other.Distance);
                return result != 0 ? result : Order.CompareTo(other.Order);
            }
            public void Hide(bool hidden)
            {
                if (Hidden == hidden) return;
                Hidden = hidden;
                for (int i = 0; i < Renderers.Length; i++)
                {
                    var renderer = Renderers[i];
                    if (!renderer) continue;
                    if (hidden) Previous[i] = renderer.forceRenderingOff;
                    renderer.forceRenderingOff = hidden || Previous[i];
                }
            }
            public void Dispose()
            {
                Hide(false);
                Owner?._segments.Remove(this);
                Owner = null;
            }
        }

        private readonly List<Segment> _segments = new List<Segment>();
        private readonly IRenderService _render;
        private int _order;
        private int _frame = -1;
        private bool _disposed;
        private RenderTierSettings Settings => _render.ActiveProfile ? _render.ActiveProfile.GetSettings(_render.ActiveTier) : null;
        public int VisibleSegments { get; private set; }
        public int SubmittedInstances { get; private set; }
        public VisibilityService(IRenderService render) => _render = render ?? throw new ArgumentNullException(nameof(render));

        public IDisposable Track(Transform root, float maxDistance = 0f, float radius = 0f)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VisibilityService));
            if (!root) throw new ArgumentNullException(nameof(root));
            foreach (var item in _segments)
                if (item.Root && (root.IsChildOf(item.Root) || item.Root.IsChildOf(root)))
                    throw new ArgumentException("Segment hierarchies must not overlap.", nameof(root));
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            var segment = new Segment { Root = root, Owner = this, Renderers = renderers,
                Radius = Mathf.Max(0, radius), MaxDistance = Mathf.Max(0, maxDistance),
                Previous = new bool[renderers.Length], Order = _order++ };
            _segments.Add(segment);
            return segment;
        }

        public void Tick(Camera camera)
        {
            VisibleSegments = 0;
            if (_disposed || _segments.Count == 0) return;
            var settings = Settings;
            var origin = camera ? camera.transform.position : Vector3.zero;
            for (int i = _segments.Count - 1; i >= 0; i--)
            {
                var segment = _segments[i];
                if (!segment.Root) { segment.Dispose(); continue; }
                segment.Distance = Mathf.Max(0, Vector3.Distance(origin, segment.Root.position) - segment.Radius);
            }
            _segments.Sort();
            foreach (var segment in _segments)
            {
                float max = segment.MaxDistance > 0 ? segment.MaxDistance : settings?.VisibilityDistance ?? 0;
                bool hide = camera && ((max > 0 && segment.Distance > max) ||
                    (settings != null && VisibleSegments >= settings.SegmentBudget));
                segment.Hide(hide);
                if (!hide && segment.Root.gameObject.activeInHierarchy) VisibleSegments++;
            }
        }

        // Submit in priority order. Instancing is opt-in on the material; never modify a shared material here.
        public int DrawInstances(Camera camera, Mesh mesh, Material material, Matrix4x4[] transforms, int layer = 0, int submesh = 0)
        {
            if (_disposed || !camera || !mesh || !material || transforms == null || !material.enableInstancing ||
                !SystemInfo.supportsInstancing || layer < 0 || layer > 31 || submesh < 0 || submesh >= mesh.subMeshCount) return 0;
            if (_frame != Time.frameCount) { _frame = Time.frameCount; SubmittedInstances = 0; }
            int count = Mathf.Clamp((Settings?.InstanceBudget ?? 2048) - SubmittedInstances, 0, transforms.Length);
            var parameters = new RenderParams(material) { camera = camera, layer = layer, shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false, lightProbeUsage = LightProbeUsage.Off };
            for (int i = 0; i < count; i += 511)
                Graphics.RenderMeshInstanced(parameters, mesh, submesh, transforms, Mathf.Min(511, count - i), i);
            SubmittedInstances += count;
            return count;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            while (_segments.Count > 0) _segments[_segments.Count - 1].Dispose();
            VisibleSegments = 0;
        }
    }
}
