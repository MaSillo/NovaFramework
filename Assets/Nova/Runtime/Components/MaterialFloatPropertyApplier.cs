using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nova.Components
{
    /// <summary>Applies serialized float overrides through a Renderer property block.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Nova/Rendering/Material Float Property Applier")]
    public sealed class MaterialFloatPropertyApplier : MonoBehaviour
    {
        [Serializable]
        public sealed class FloatProperty
        {
            public string propertyName;
            public float value;

            public FloatProperty() { }

            public FloatProperty(string propertyName, float value)
            {
                this.propertyName = propertyName;
                this.value = value;
            }
        }

        [SerializeField] private List<FloatProperty> _properties = new List<FloatProperty>();

        private MaterialPropertyBlock _originalPropertyBlock;
        private MaterialPropertyBlock _workingPropertyBlock;
        private Renderer _renderer;

        public IReadOnlyList<FloatProperty> Properties => _properties;

        private void OnEnable()
        {
            CacheRenderer();
            CaptureOriginalPropertyBlock();
            ApplyProperties();
        }

        private void OnDisable()
        {
            RestoreOriginalPropertyBlock();
            _originalPropertyBlock = null;
            _workingPropertyBlock = null;
        }

        private void OnValidate()
        {
            if (_properties == null)
                _properties = new List<FloatProperty>();

            if (!isActiveAndEnabled)
                return;

            if (_originalPropertyBlock == null)
                CaptureOriginalPropertyBlock();
            ApplyProperties();
        }

        /// <summary>Sets or adds a float override and immediately reapplies the property block.</summary>
        public void SetFloatValue(string propertyName, float value)
        {
            if (string.IsNullOrWhiteSpace(propertyName))
                throw new ArgumentException("A shader property name is required.", nameof(propertyName));

            if (_properties == null)
                _properties = new List<FloatProperty>();

            var found = false;
            for (var i = 0; i < _properties.Count; i++)
            {
                var property = _properties[i];
                if (property == null || property.propertyName != propertyName)
                    continue;

                property.value = value;
                found = true;
            }

            if (!found)
                _properties.Add(new FloatProperty(propertyName, value));

            if (isActiveAndEnabled)
                ApplyProperties();
        }

        /// <summary>Rebuilds the override block from the values captured when this component was enabled.</summary>
        public void ApplyProperties()
        {
            CacheRenderer();
            if (_renderer == null)
                return;

            if (_originalPropertyBlock == null)
                CaptureOriginalPropertyBlock();

            if (_workingPropertyBlock == null)
                _workingPropertyBlock = new MaterialPropertyBlock();

            // Restore the captured base first so removed or renamed entries do not remain stuck on the renderer.
            _renderer.SetPropertyBlock(_originalPropertyBlock);
            _renderer.GetPropertyBlock(_workingPropertyBlock);

            if (_properties != null)
            {
                for (var i = 0; i < _properties.Count; i++)
                {
                    var property = _properties[i];
                    if (property == null || string.IsNullOrWhiteSpace(property.propertyName))
                        continue;

                    _workingPropertyBlock.SetFloat(property.propertyName, property.value);
                }
            }

            _renderer.SetPropertyBlock(_workingPropertyBlock);
        }

        private void CaptureOriginalPropertyBlock()
        {
            CacheRenderer();
            if (_renderer == null)
                return;

            _originalPropertyBlock = new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_originalPropertyBlock);
        }

        private void RestoreOriginalPropertyBlock()
        {
            CacheRenderer();
            if (_renderer != null && _originalPropertyBlock != null)
                _renderer.SetPropertyBlock(_originalPropertyBlock);
        }

        private void CacheRenderer()
        {
            if (_renderer == null)
                _renderer = GetComponent<Renderer>();
        }
    }
}
