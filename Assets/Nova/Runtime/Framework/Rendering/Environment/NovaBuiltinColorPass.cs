using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>仅供 EnvironmentService 在 Built-in 相机上挂载。</summary>
    [AddComponentMenu("")]
    [RequireComponent(typeof(Camera))]
    public sealed class NovaBuiltinColorPass : MonoBehaviour
    {
        internal Material Effect;

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (Effect) Graphics.Blit(source, destination, Effect, 0);
            else Graphics.Blit(source, destination);
        }
    }
}
