using UnityEngine;

namespace Nova.Components
{
    /// <summary>Applies a Camera culling mask and render depth while this component is enabled.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Camera))]
    [AddComponentMenu("Nova/Rendering/Camera Render Layer Settings")]
    public sealed class CameraRenderLayerSettings : MonoBehaviour
    {
        [SerializeField] private Camera _targetCamera;
        [SerializeField] private bool _applyCullingMask = true;
        [SerializeField] private LayerMask _cullingMask = ~0;
        [SerializeField] private bool _applyDepth;
        [SerializeField] private float _depth;

        private Camera _capturedCamera;
        private int _originalCullingMask;
        private float _originalDepth;
        private bool _hasOriginalCullingMask;
        private bool _hasOriginalDepth;

        public Camera TargetCamera
        {
            get => _targetCamera;
            set
            {
                if (_targetCamera == value) return;
                RestoreCapturedValues();
                _targetCamera = value;
                ApplySettings();
            }
        }

        public bool ApplyCullingMask
        {
            get => _applyCullingMask;
            set { if (_applyCullingMask != value) { _applyCullingMask = value; ApplySettings(); } }
        }

        public LayerMask CullingMask
        {
            get => _cullingMask;
            set { if (_cullingMask != value) { _cullingMask = value; ApplySettings(); } }
        }

        public bool ApplyDepth
        {
            get => _applyDepth;
            set { if (_applyDepth != value) { _applyDepth = value; ApplySettings(); } }
        }

        public float Depth
        {
            get => _depth;
            set { if (!Mathf.Approximately(_depth, value)) { _depth = value; ApplySettings(); } }
        }

        private void Reset()
        {
            _targetCamera = GetComponent<Camera>();
            _cullingMask = ~0;
        }

        private void OnEnable()
        {
            if (_targetCamera == null) _targetCamera = GetComponent<Camera>();
            ApplySettings();
        }

        private void OnDisable() => RestoreCapturedValues();

        private void OnValidate()
        {
            if (_targetCamera == null) _targetCamera = GetComponent<Camera>();
            if (isActiveAndEnabled) ApplySettings();
        }

        /// <summary>Applies enabled overrides and restores a setting when its override is turned off.</summary>
        public bool ApplySettings()
        {
            if (!isActiveAndEnabled)
            {
                RestoreCapturedValues();
                return false;
            }

            if (_capturedCamera != _targetCamera)
            {
                RestoreCapturedValues();
                _capturedCamera = _targetCamera;
            }

            if (_targetCamera == null) return false;

            if (_applyCullingMask)
            {
                if (!_hasOriginalCullingMask)
                {
                    _originalCullingMask = _targetCamera.cullingMask;
                    _hasOriginalCullingMask = true;
                }
                _targetCamera.cullingMask = _cullingMask.value;
            }
            else
            {
                RestoreCullingMask();
            }

            if (_applyDepth)
            {
                if (!_hasOriginalDepth)
                {
                    _originalDepth = _targetCamera.depth;
                    _hasOriginalDepth = true;
                }
                _targetCamera.depth = _depth;
            }
            else
            {
                RestoreDepth();
            }

            return true;
        }

        /// <summary>Includes or excludes one Unity GameObject layer from the configured camera mask.</summary>
        public bool SetLayerVisible(int layer, bool visible)
        {
            if (layer < 0 || layer > 31) return false;

            var mask = _cullingMask.value;
            var bit = 1 << layer;
            _cullingMask.value = visible ? mask | bit : mask & ~bit;
            ApplySettings();
            return true;
        }

        /// <summary>Includes or excludes a layer by its project-defined name.</summary>
        public bool SetLayerVisible(string layerName, bool visible)
        {
            if (string.IsNullOrWhiteSpace(layerName)) return false;
            var layer = LayerMask.NameToLayer(layerName);
            return SetLayerVisible(layer, visible);
        }

        private void RestoreCapturedValues()
        {
            RestoreCullingMask();
            RestoreDepth();
            _capturedCamera = null;
        }

        private void RestoreCullingMask()
        {
            if (!_hasOriginalCullingMask) return;
            if (_capturedCamera != null) _capturedCamera.cullingMask = _originalCullingMask;
            _hasOriginalCullingMask = false;
        }

        private void RestoreDepth()
        {
            if (!_hasOriginalDepth) return;
            if (_capturedCamera != null) _capturedCamera.depth = _originalDepth;
            _hasOriginalDepth = false;
        }
    }
}
