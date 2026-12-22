#if UNITY_2021_3_OR_NEWER
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>
    /// UGUI 文本逐字间距效果。
    ///
    /// 按每六个顶点组成一个字符四边形处理顶点流。
    /// 每个完整四边形水平偏移 Spacing 乘以从零开始的字符索引，
    /// 保留三角形拓扑，末尾不足六个的顶点保持原位。
    /// </summary>
    [AddComponentMenu("Nova/UI/Text Letter Spacing")]
    [RequireComponent(typeof(Graphic))]
    public sealed class UITextLetterSpacing : BaseMeshEffect
    {
        [SerializeField]
        private float _spacing;

        /// <summary>相邻字符的额外水平间距，单位为 Canvas 本地坐标。</summary>
        public float Spacing
        {
            get => _spacing;
            set
            {
                if (Mathf.Approximately(_spacing, value)) return;
                _spacing = value;
                graphic?.SetVerticesDirty();
            }
        }

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive() || vh.currentVertCount < 6 || Mathf.Approximately(_spacing, 0f)) return;

            var stream = new System.Collections.Generic.List<UIVertex>();
            vh.GetUIVertexStream(stream);

            // UGUI Text 默认每个字符生成 6 个顶点。若顶点数不是 6 的整数倍，
            // 仍只处理完整四边形，避免破坏非 Text Graphic 的自定义拓扑。
            var quadCount = stream.Count / 6;
            for (var quad = 0; quad < quadCount; quad++)
            {
                var offset = new Vector3(_spacing * quad, 0f, 0f);
                var start = quad * 6;
                for (var i = 0; i < 6; i++)
                {
                    var vertex = stream[start + i];
                    vertex.position += offset;
                    stream[start + i] = vertex;
                }
            }

            vh.Clear();
            vh.AddUIVertexTriangleStream(stream);
        }

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            base.OnValidate();
            graphic?.SetVerticesDirty();
        }
#endif
    }
}
#endif
