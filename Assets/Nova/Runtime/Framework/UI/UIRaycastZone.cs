using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>透明触摸区，无需字体或可见顶点即可接收射线检测。</summary>
    [AddComponentMenu("Nova/UI/Raycast Zone")]
    [RequireComponent(typeof(CanvasRenderer))]
    [DisallowMultipleComponent]
    public sealed class UIRaycastZone : MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh) => mesh.Clear();
    }
}
