using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Framework.Assets;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    public interface IRenderResources
    {
        bool Validate(Material material);
        int Inspect(GameObject root);
        int MissingMaterials { get; }
        int MissingShaders { get; }
        bool SetColor(Renderer renderer, int property, Color color);
        bool SetFloat(Renderer renderer, int property, float value);
        UniTask WarmUpAsync(AssetScope scope, string key, CancellationToken ct = default);
    }

    /// <summary>Shared-material inspection and per-renderer overrides without cloning materials.</summary>
    public sealed class RenderResources : IRenderResources
    {
        private readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
        public int MissingMaterials { get; private set; }
        public int MissingShaders { get; private set; }

        public bool Validate(Material material)
        {
            if (!material) return false;
            var shader = material.shader;
            return shader && shader.isSupported && shader.name != "Hidden/InternalErrorShader";
        }

        public int Inspect(GameObject root)
        {
            if (!root) throw new ArgumentNullException(nameof(root));
            MissingMaterials = MissingShaders = 0;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var materials = renderer.sharedMaterials;
                if (materials.Length == 0) MissingMaterials++;
                foreach (var material in materials)
                    if (!material) MissingMaterials++;
                    else if (!Validate(material)) MissingShaders++;
            }
            return MissingMaterials + MissingShaders;
        }

        public bool SetColor(Renderer renderer, int property, Color color)
        {
            if (!renderer || !renderer.sharedMaterial || !renderer.sharedMaterial.HasProperty(property)) return false;
            renderer.GetPropertyBlock(_block);
            _block.SetColor(property, color);
            renderer.SetPropertyBlock(_block);
            return true;
        }

        public bool SetFloat(Renderer renderer, int property, float value)
        {
            if (!renderer || !renderer.sharedMaterial || !renderer.sharedMaterial.HasProperty(property)) return false;
            renderer.GetPropertyBlock(_block);
            _block.SetFloat(property, value);
            renderer.SetPropertyBlock(_block);
            return true;
        }

        // The caller owns the scope, including the variant collection and its bundle dependencies.
        public async UniTask WarmUpAsync(AssetScope scope, string key, CancellationToken ct = default)
        {
            if (scope == null) throw new ArgumentNullException(nameof(scope));
            var handle = await scope.LoadAsync<ShaderVariantCollection>(key, ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                if (!handle.Asset.isWarmedUp)
                {
                    // Compile a small batch each frame so an SVC with many variants does not
                    // turn a loading screen into one long synchronous shader compilation stall.
                    const int variantsPerFrame = 8;
                    while (!handle.Asset.WarmUpProgressively(variantsPerFrame))
                    {
                        ct.ThrowIfCancellationRequested();
                        await UniTask.Yield(PlayerLoopTiming.Update, ct);
                    }
                }
            }
            catch
            {
                scope.Release(handle);
                throw;
            }
        }
    }
}
