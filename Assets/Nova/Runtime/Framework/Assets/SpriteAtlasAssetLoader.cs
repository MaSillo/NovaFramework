using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Components;
using UnityEngine;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// Loads a Nova SpriteAtlasAsset (.asset) through the catalog-backed asset service.
    /// The returned reference-counted handle must be disposed when its sprites are no longer used.
    /// </summary>
    public static class SpriteAtlasAssetLoader
    {
        public static UniTask<IAssetHandle<SpriteAtlasAsset>> LoadAsync(
            string key,
            CancellationToken cancellationToken = default)
            => LoadAsync(NovaAssets.Service, key, cancellationToken);

        public static async UniTask<IAssetHandle<SpriteAtlasAsset>> LoadAsync(
            IAssetService assetService,
            string key,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException("SpriteAtlasAsset key is required.", nameof(key));
            if (assetService == null)
                throw new InvalidOperationException("Nova asset service is unavailable. Initialize NovaAssets or pass an IAssetService.");

            var handle = await assetService.LoadAsync<SpriteAtlasAsset>(key, cancellationToken);
            if (handle == null || handle.Asset == null)
            {
                handle?.Dispose();
                throw new InvalidOperationException($"SpriteAtlasAsset could not be loaded: {key}");
            }

            return handle;
        }
    }
}
