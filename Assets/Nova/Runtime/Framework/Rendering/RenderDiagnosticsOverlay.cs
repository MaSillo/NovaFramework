using Nova.Framework.Assets;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>可选调试面板。通过 Bind 复用已在主循环采样的服务，未绑定时自行采样。</summary>
    [AddComponentMenu("Nova/Rendering/Render Diagnostics Overlay")]
    [DisallowMultipleComponent]
    public sealed class RenderDiagnosticsOverlay : MonoBehaviour
    {
        [SerializeField] private bool _visible = true;
        [SerializeField] private Vector2 _position = new Vector2(12f, 12f);
        [SerializeField, Min(280f)] private float _width = 370f;
        [SerializeField, Range(0.1f, 2f)] private float _refreshSeconds = 0.25f;

        private RenderDiagnosticsService _service;
        private IRenderService _render;
        private static readonly string[] TierLabels = { "Auto", "Low", "Medium", "High" };
        private bool _ownsService;
        private float _refreshAt;
        private string _text;

        public bool Visible
        {
            get => _visible;
            set
            {
                _visible = value;
                if (!value) ResetSampling();
            }
        }

        /// <summary>传 null 恢复独立采样。共享的服务由调用方负责 Tick 和 Dispose。</summary>
        public void Bind(RenderDiagnosticsService service, IRenderService render = null)
        {
            ResetSampling();
            _service = service;
            _render = render;
        }

        private void Update()
        {
            if (!_visible)
            {
                ResetSampling();
                return;
            }
            if (_service == null)
            {
                _service = new RenderDiagnosticsService();
                _ownsService = true;
            }
            if (_service.IsDisposed)
            {
                _text = null;
                return;
            }
            if (_ownsService) _service.Tick(Time.unscaledDeltaTime);
            if (_text != null && Time.unscaledTime < _refreshAt) return;
            _refreshAt = Time.unscaledTime + Mathf.Max(0.1f, _refreshSeconds);
            var data = _service.Capture();
            var tier = _render?.ActiveProfile != null ? _render.ActiveTier.ToString() : data.QualityName;
            _text = $"Nova   {data.GraphicsApi}   {data.ScreenWidth}x{data.ScreenHeight}   {tier}\n" +
                    $"FPS {data.FramesPerSecond:0.0}   {data.AverageFrameTimeMilliseconds:0.0} ms   Peak {data.PeakFrameTimeMilliseconds:0.0} ms\n" +
                    $"CPU {TimeText(data.CpuMainThreadFrameTimeMilliseconds)}   GPU {TimeText(data.GpuFrameTimeMilliseconds)}   Cameras {data.CameraCount}\n" +
                    $"Draw {CountText(data.DrawCalls)}   SetPass {CountText(data.SetPassCalls)}   Batches {CountText(data.Batches)}\n" +
                    $"Tris {CountText(data.Triangles)}   Verts {CountText(data.Vertices)}   AB {NovaAssets.LoadedBundleCount}\n" +
                    $"Allocated {data.TotalAllocatedMemoryBytes / 1048576f:0.0} MiB   Managed {data.ManagedUsedMemoryBytes / 1048576f:0.0} MiB";
        }

        private static string TimeText(float value) => value < 0 ? "n/a" : value.ToString("0.0") + " ms";
        private static string CountText(long value) => value < 0 ? "n/a" : value.ToString();

        private void OnGUI()
        {
            if (!_visible || _text == null) return;
            var showTiers = _render?.ActiveProfile != null;
            var safe = Screen.safeArea;
            var height = showTiers ? 166f : 126f;
            var width = Mathf.Max(280f, _width);
            var x = Mathf.Max(0f, _position.x);
            var y = Mathf.Max(0f, _position.y);
            var scale = Mathf.Min(3f, Mathf.Min(safe.width, safe.height) / 420f);
            scale = Mathf.Min(scale, Mathf.Min(safe.width / (width + 2f * x), safe.height / (height + 2f * y)));
            if (scale <= 0f) return;
            var oldMatrix = GUI.matrix;
            try
            {
                GUI.matrix = Matrix4x4.TRS(new Vector3(safe.x, Screen.height - safe.yMax, 0f),
                    Quaternion.identity, new Vector3(scale, scale, 1f));
                GUI.Box(new Rect(x, y, width, height), GUIContent.none);
                GUI.Label(new Rect(x + 8f, y + 6f, width - 16f, 114f), _text);
                if (!showTiers) return;
                var requested = (int)_render.RequestedTier;
                var next = GUI.Toolbar(new Rect(x + 8f, y + 124f, width - 16f, 34f), requested, TierLabels);
                if (requested != next && _render.SetQualityTier((NovaRenderQualityTier)next, remember: false))
                    _refreshAt = 0f;
            }
            finally { GUI.matrix = oldMatrix; }
        }

        private void OnDisable() => ResetSampling();

        private void ResetSampling()
        {
            _text = null;
            if (!_ownsService) return;
            _service.Dispose();
            _service = null;
            _ownsService = false;
        }
    }
}
