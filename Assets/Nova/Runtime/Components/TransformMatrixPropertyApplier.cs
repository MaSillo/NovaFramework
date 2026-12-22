using System.Collections.Generic;
using UnityEngine;

namespace Nova.Components
{
    /// <summary>Applies a transform's world-to-local matrix to configured renderers through property blocks.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Nova/Rendering/Transform Matrix Property Applier")]
    public sealed class TransformMatrixPropertyApplier : MonoBehaviour
    {
        [SerializeField] private Transform _matrixSource;
        [SerializeField] private string _propertyName = "_MaskMatrix";
        [SerializeField] private List<Renderer> _targetRenderers = new List<Renderer>();

        private readonly Dictionary<Renderer, MaterialPropertyBlock> _originalBlocks =
            new Dictionary<Renderer, MaterialPropertyBlock>();
        private MaterialPropertyBlock _workingBlock;
        private readonly HashSet<Renderer> _currentTargets = new HashSet<Renderer>();
        private readonly List<Renderer> _removedTargets = new List<Renderer>();

        public Transform MatrixSource
        {
            get => _matrixSource != null ? _matrixSource : transform;
            set => _matrixSource = value;
        }

        public string PropertyName
        {
            get => _propertyName;
            set => _propertyName = value;
        }

        public IReadOnlyList<Renderer> TargetRenderers => _targetRenderers;

        /// <summary>Replaces the targets and immediately refreshes the property blocks when active.</summary>
        public void SetTargetRenderers(params Renderer[] renderers)
        {
            if (_targetRenderers == null)
                _targetRenderers = new List<Renderer>();
            else
                _targetRenderers.Clear();

            if (renderers != null)
            {
                for (var i = 0; i < renderers.Length; i++)
                    _targetRenderers.Add(renderers[i]);
            }

            if (isActiveAndEnabled)
                ApplyMatrix();
        }

        private void OnEnable()
        {
            RestoreAllPropertyBlocks();
            ApplyMatrix();
        }

        private void OnDisable()
        {
            RestoreAllPropertyBlocks();
        }

        private void OnValidate()
        {
            if (_targetRenderers == null)
                _targetRenderers = new List<Renderer>();

            if (isActiveAndEnabled)
                ApplyMatrix();
        }

        private void Update()
        {
            ApplyMatrix();
        }

        /// <summary>Updates the configured matrix property on each target Renderer.</summary>
        public void ApplyMatrix()
        {
            if (string.IsNullOrWhiteSpace(_propertyName) || _targetRenderers == null)
                return;

            if (_workingBlock == null)
                _workingBlock = new MaterialPropertyBlock();

            var matrix = MatrixSource.worldToLocalMatrix;
            _currentTargets.Clear();

            for (var i = 0; i < _targetRenderers.Count; i++)
            {
                var renderer = _targetRenderers[i];
                if (renderer == null || !_currentTargets.Add(renderer))
                    continue;

                CaptureOriginalBlock(renderer);
                renderer.GetPropertyBlock(_workingBlock);
                _workingBlock.SetMatrix(_propertyName, matrix);
                renderer.SetPropertyBlock(_workingBlock);
            }

            RestoreRemovedTargets();
        }

        private void CaptureOriginalBlock(Renderer renderer)
        {
            if (_originalBlocks.ContainsKey(renderer))
                return;

            var original = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(original);
            _originalBlocks.Add(renderer, original);
        }

        private void RestoreRemovedTargets()
        {
            if (_originalBlocks.Count == 0)
                return;

            _removedTargets.Clear();
            foreach (var pair in _originalBlocks)
            {
                if (pair.Key == null)
                {
                    _removedTargets.Add(pair.Key);
                    continue;
                }

                if (_currentTargets.Contains(pair.Key))
                    continue;

                pair.Key.SetPropertyBlock(pair.Value);
                _removedTargets.Add(pair.Key);
            }

            for (var i = 0; i < _removedTargets.Count; i++)
                _originalBlocks.Remove(_removedTargets[i]);
        }

        private void RestoreAllPropertyBlocks()
        {
            foreach (var pair in _originalBlocks)
            {
                if (pair.Key != null)
                    pair.Key.SetPropertyBlock(pair.Value);
            }

            _originalBlocks.Clear();
        }
    }
}
