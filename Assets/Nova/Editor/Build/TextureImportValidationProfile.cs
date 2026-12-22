#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// Project-configurable, read-only expectations for texture import settings.
    /// </summary>
    [CreateAssetMenu(menuName = "Nova/Resources/Texture Import Validation Profile", fileName = "TextureImportValidationProfile")]
    public sealed class TextureImportValidationProfile : ScriptableObject
    {
        public List<TextureImportValidationRule> Rules = new List<TextureImportValidationRule>();
    }

    [Serializable]
    public sealed class TextureImportValidationRule
    {
        public string Name = "Texture rule";
        public string SearchRoot = "Assets";
        public string FileNameSuffix;

        public bool CheckTextureType;
        public TextureImporterType ExpectedTextureType = TextureImporterType.Default;

        public bool CheckMipmapEnabled;
        public bool ExpectedMipmapEnabled;

        public bool CheckReadable;
        public bool ExpectedReadable;

        public List<TexturePlatformImportValidationRule> PlatformRules = new List<TexturePlatformImportValidationRule>();
    }

    [Serializable]
    public sealed class TexturePlatformImportValidationRule
    {
        public string Name = "Platform rule";
        public string PlatformName = "Android";

        public bool CheckOverride;
        public bool ExpectedOverride;

        public bool CheckMaxTextureSize;
        public int ExpectedMaxTextureSize = 2048;

        public bool CheckCompression;
        public TextureImporterCompression ExpectedCompression = TextureImporterCompression.Compressed;

        public bool CheckFormat;
        public TextureImporterFormat ExpectedFormat = TextureImporterFormat.Automatic;
    }
}
#endif
