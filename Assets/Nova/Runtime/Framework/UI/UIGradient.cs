using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>UGUI 顶点渐变。Split 用于每字符四顶点的 Text，Fit 使用实际顶点范围。</summary>
    [AddComponentMenu("Nova/UI/Gradient")]
    [DisallowMultipleComponent]
    public sealed class UIGradient : BaseMeshEffect
    {
        public enum Direction { Horizontal, Vertical, Angle, Diagonal }
        public enum SpaceMode { Rect, Fit, Split }

        [SerializeField] private Direction _direction;
        [SerializeField] private SpaceMode _space;
        [SerializeField] private Color _first = Color.white;
        [SerializeField] private Color _second = Color.white;
        [SerializeField] private Color _third = Color.white;
        [SerializeField] private Color _fourth = Color.white;
        [SerializeField, Range(-180, 180)] private float _rotation;
        [SerializeField] private Vector2 _offset;
        [SerializeField] private bool _ignoreAspectRatio = true;
        [SerializeField] private ColorSpace _colorSpace = ColorSpace.Uninitialized;

        /// <summary>双色顺序为左、右或上、下。四角顺序为左下、右下、左上、右上。</summary>
        public void SetColors(Direction direction, Color first, Color second,
            Color? third = null, Color? fourth = null)
        {
            _direction = direction;
            _first = first;
            _second = second;
            _third = third ?? first;
            _fourth = fourth ?? second;
            graphic.SetVerticesDirty();
        }

        public void SetSpace(SpaceMode space, float rotation = 0, Vector2 offset = default,
            bool ignoreAspectRatio = true, ColorSpace colorSpace = ColorSpace.Uninitialized)
        {
            _space = space;
            _rotation = rotation;
            _offset = offset;
            _ignoreAspectRatio = ignoreAspectRatio;
            _colorSpace = colorSpace;
            graphic.SetVerticesDirty();
        }

        public override void ModifyMesh(VertexHelper mesh)
        {
            if (!IsActive() || mesh.currentVertCount == 0) return;
            var bounds = GetBounds(mesh);
            var axis = Vector2.right;
            if (_direction == Direction.Horizontal) axis = Vector2.down;
            if (_direction == Direction.Angle || _direction == Direction.Diagonal)
            {
                float radians = Mathf.Deg2Rad * _rotation;
                axis = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
                if (!_ignoreAspectRatio && bounds.width > 0 && bounds.height > 0)
                    axis = Vector2.Scale(axis, new Vector2(bounds.height, bounds.width)).normalized;
            }

            var vertex = default(UIVertex);
            for (int index = 0; index < mesh.currentVertCount; index++)
            {
                mesh.PopulateUIVertex(ref vertex, index);
                Vector2 p = _space == SpaceMode.Split
                    ? TextCorner(index) : Normalize(vertex.position, bounds);
                p -= Vector2.one * 0.5f;
                float y = 0.5f + _offset.y + p.x * axis.y + p.y * axis.x;
                Color tint;
                if (_direction == Direction.Diagonal)
                {
                    float x = 0.5f + _offset.x + p.x * axis.x - p.y * axis.y;
                    var bottom = Color.LerpUnclamped(_first, _second, x);
                    var top = Color.LerpUnclamped(_third, _fourth, x);
                    tint = Color.LerpUnclamped(bottom, top, y);
                }
                else tint = Color.LerpUnclamped(_second, _first, y);

                if (_colorSpace == ColorSpace.Linear) tint = tint.linear;
                if (_colorSpace == ColorSpace.Gamma) tint = tint.gamma;
                vertex.color = (Color)vertex.color * tint;
                mesh.SetUIVertex(vertex, index);
            }
        }

        private Rect GetBounds(VertexHelper mesh)
        {
            if (_space == SpaceMode.Rect) return graphic.rectTransform.rect;
            if (_space == SpaceMode.Split) return new Rect(0, 0, 1, 1);

            var vertex = default(UIVertex);
            mesh.PopulateUIVertex(ref vertex, 0);
            Vector2 min = vertex.position, max = min;
            for (int i = 1; i < mesh.currentVertCount; i++)
            {
                mesh.PopulateUIVertex(ref vertex, i);
                min = Vector2.Min(min, vertex.position);
                max = Vector2.Max(max, vertex.position);
            }
            return new Rect(min, max - min);
        }

        private static Vector2 TextCorner(int index)
        {
            int corner = index % 4;
            return new Vector2(corner == 1 || corner == 2 ? 1 : 0, corner < 2 ? 1 : 0);
        }

        private static Vector2 Normalize(Vector2 position, Rect bounds)
        {
            // 单行/退化网格在零尺寸轴取中点，避免 0/0 污染顶点颜色。
            return new Vector2(
                bounds.width > 0 ? (position.x - bounds.xMin) / bounds.width : 0.5f,
                bounds.height > 0 ? (position.y - bounds.yMin) / bounds.height : 0.5f);
        }
    }
}
