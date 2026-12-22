using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nova.Components
{
    /// <summary>
    /// A serializable collection of Sprite references. Unlike Unity's packed SpriteAtlas,
    /// this asset keeps the original Sprite assets and their names available at runtime.
    /// </summary>
    [CreateAssetMenu(fileName = "SpriteAtlas", menuName = "Nova/Assets/Sprite Atlas Asset")]
    public sealed class SpriteAtlasAsset : ScriptableObject
    {
        [SerializeField] private List<Sprite> _sprites = new List<Sprite>();
        [NonSerialized] private Dictionary<string, Sprite> _spritesByName;

        /// <summary>Sprites in their serialized, zero-based lookup order.</summary>
        public IReadOnlyList<Sprite> Sprites => _sprites;

        public int SpriteCount => _sprites != null ? _sprites.Count : 0;

        /// <summary>Returns the Sprite at the specified zero-based index, or null when out of range.</summary>
        public Sprite GetSpriteByIndex(int index)
        {
            if (_sprites == null || index < 0 || index >= _sprites.Count)
                return null;

            return _sprites[index];
        }

        /// <summary>Returns the first exact, case-sensitive Sprite name match, or null when absent.</summary>
        public Sprite GetSpriteByName(string spriteName)
        {
            if (string.IsNullOrEmpty(spriteName))
                return null;

            EnsureNameLookup();
            return _spritesByName.TryGetValue(spriteName, out var sprite) ? sprite : null;
        }

        private void EnsureNameLookup()
        {
            if (_spritesByName != null)
                return;

            _spritesByName = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            if (_sprites == null)
                return;

            for (var i = 0; i < _sprites.Count; i++)
            {
                var sprite = _sprites[i];
                if (sprite != null && !_spritesByName.ContainsKey(sprite.name))
                    _spritesByName.Add(sprite.name, sprite);
            }
        }

        private void OnValidate() => _spritesByName = null;

        /// <summary>Returns the first matching index, or -1 when the Sprite is not in this asset.</summary>
        public int IndexOf(Sprite sprite)
        {
            if (sprite == null || _sprites == null)
                return -1;

            return _sprites.IndexOf(sprite);
        }
    }
}
