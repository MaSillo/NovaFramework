using UnityEngine;
using UnityEngine.UI;

namespace Nova.Components
{
    /// <summary>
    /// Applies a serialized sprite by index or name to a co-located UI Image or SpriteRenderer.
    /// </summary>
    [AddComponentMenu("Nova/UI/Sprite Switcher")]
    [DisallowMultipleComponent]
    public sealed class SpriteSwitcher : MonoBehaviour
    {
        /// <summary>The zero-based sprite index applied by Awake and Switch.</summary>
        public int UseIndex;

        /// <summary>Sprite choices available to this switcher.</summary>
        public Sprite[] SpriteList = new Sprite[0];

        /// <summary>Optional Nova .asset atlas used when an index or name is requested.</summary>
        public SpriteAtlasAsset AtlasAsset;

        private void Awake()
        {
            Switch(UseIndex);
        }

        /// <summary>Sets the co-located UI Image and records the selected index.</summary>
        public void Switch(int index)
        {
            var sprite = GetSpriteByIndex(index);
            if (sprite == null)
                return;

            UseIndex = index;
            var image = GetComponent<Image>();
            if (image != null)
                image.sprite = sprite;
        }

        /// <summary>Sets the co-located SpriteRenderer and records the selected index.</summary>
        public void SwitchSpriteRenderer(int index)
        {
            var sprite = GetSpriteByIndex(index);
            if (sprite == null)
                return;

            UseIndex = index;
            var spriteRenderer = GetComponent<SpriteRenderer>();
            if (spriteRenderer != null)
                spriteRenderer.sprite = sprite;
        }

        /// <summary>
        /// Sets the co-located UI Image to the first sprite with an exact, case-sensitive name match.
        /// This lookup does not change <see cref="UseIndex"/>.
        /// </summary>
        public void SwitchSpriteByName(string spriteName)
        {
            if (string.IsNullOrEmpty(spriteName))
                return;

            var atlasSprite = AtlasAsset != null ? AtlasAsset.GetSpriteByName(spriteName) : null;
            if (atlasSprite != null)
            {
                var atlasImage = GetComponent<Image>();
                if (atlasImage != null)
                    atlasImage.sprite = atlasSprite;
                return;
            }

            if (SpriteList == null)
                return;

            for (var i = 0; i < SpriteList.Length; i++)
            {
                var sprite = SpriteList[i];
                if (sprite == null || sprite.name != spriteName)
                    continue;

                var image = GetComponent<Image>();
                if (image != null)
                    image.sprite = sprite;
                return;
            }
        }

        private Sprite GetSpriteByIndex(int index)
        {
            if (AtlasAsset != null)
                return AtlasAsset.GetSpriteByIndex(index);

            return SpriteList != null && index >= 0 && index < SpriteList.Length
                ? SpriteList[index]
                : null;
        }
    }
}
