using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>绕本地轴心镜像，不改变 RectTransform、UV 和深度。</summary>
    [AddComponentMenu("Nova/UI/Flip")]
    [DisallowMultipleComponent]
    public sealed class UIFlip : BaseMeshEffect
    {
        [SerializeField] private bool _horizontal;
        [SerializeField] private bool _vertical;

        public bool Horizontal
        {
            get => _horizontal;
            set { if (_horizontal != value) { _horizontal = value; graphic.SetVerticesDirty(); } }
        }

        public bool Vertical
        {
            get => _vertical;
            set { if (_vertical != value) { _vertical = value; graphic.SetVerticesDirty(); } }
        }

        public override void ModifyMesh(VertexHelper mesh)
        {
            if (!IsActive() || (!_horizontal && !_vertical)) return;
            var scale = new Vector3(_horizontal ? -1 : 1, _vertical ? -1 : 1, 1);
            var vertex = default(UIVertex);
            for (int i = 0; i < mesh.currentVertCount; i++)
            {
                mesh.PopulateUIVertex(ref vertex, i);
                vertex.position = Vector3.Scale(vertex.position, scale);
                mesh.SetUIVertex(vertex, i);
            }
        }
    }
}
