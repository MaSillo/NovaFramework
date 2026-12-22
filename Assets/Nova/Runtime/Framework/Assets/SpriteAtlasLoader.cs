using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.U2D;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// A loaded Unity SpriteAtlas and its Nova asset reference. Keep this handle alive while
    /// sprites returned from it are used, then dispose it when those sprites are no longer needed.
    /// </summary>
    public sealed class SpriteAtlasHandle : IDisposable
    {
        private IAssetHandle<SpriteAtlas> _assetHandle;
        private Sprite[] _spritesByIndex;
        private bool _disposed;

        internal SpriteAtlasHandle(IAssetHandle<SpriteAtlas> assetHandle)
        {
            _assetHandle = assetHandle ?? throw new ArgumentNullException(nameof(assetHandle));
        }

        public string Key => _assetHandle?.Key;

        public bool IsValid => !_disposed && _assetHandle != null && _assetHandle.IsValid;

        public int SpriteCount => IsValid ? _assetHandle.Asset.spriteCount : 0;

        /// <summary>Returns a sprite by its exact Unity Sprite name, or null when not found.</summary>
        public Sprite GetSpriteByName(string spriteName)
        {
            EnsureNotDisposed();
            if (string.IsNullOrEmpty(spriteName))
                return null;

            return _assetHandle.Asset.GetSprite(spriteName);
        }

        /// <summary>Returns a sprite by its zero-based position in the atlas, or null if out of range.</summary>
        public Sprite GetSpriteByIndex(int index)
        {
            EnsureNotDisposed();
            if (index < 0 || index >= SpriteCount)
                return null;

            if (_spritesByIndex == null)
            {
                _spritesByIndex = new Sprite[SpriteCount];
                var written = _assetHandle.Asset.GetSprites(_spritesByIndex);
                if (written != _spritesByIndex.Length)
                {
                    Array.Resize(ref _spritesByIndex, written);
                }
            }

            return index < _spritesByIndex.Length ? _spritesByIndex[index] : null;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _spritesByIndex = null;
            _assetHandle?.Dispose();
            _assetHandle = null;
        }

        private void EnsureNotDisposed()
        {
            if (_disposed || _assetHandle == null)
                throw new ObjectDisposedException(nameof(SpriteAtlasHandle));
        }
    }

    /// <summary>
    /// Loads Unity SpriteAtlas assets through Nova's catalog-backed AssetBundle service.
    /// The key is the atlas asset path recorded in AssetBundleCatalog, including its extension.
    /// </summary>
    public static class SpriteAtlasLoader
    {
        public static async UniTask<SpriteAtlasHandle> LoadAsync(
            string key,
            CancellationToken cancellationToken = default)
            => await LoadAsync(NovaAssets.Service, key, cancellationToken);

        /// <summary>Loads through an explicit service, useful when the game owns an injected asset service.</summary>
        public static async UniTask<SpriteAtlasHandle> LoadAsync(
            IAssetService assetService,
            string key,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException("SpriteAtlas asset key is required.", nameof(key));
            if (assetService == null)
                throw new InvalidOperationException("Nova asset service is unavailable. Initialize NovaAssets or pass an IAssetService.");

            var assetHandle = await assetService.LoadAsync<SpriteAtlas>(key, cancellationToken);
            if (assetHandle == null || assetHandle.Asset == null)
            {
                assetHandle?.Dispose();
                throw new InvalidOperationException($"SpriteAtlas asset could not be loaded: {key}");
            }

            return new SpriteAtlasHandle(assetHandle);
        }
    }
}
