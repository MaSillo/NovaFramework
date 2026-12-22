using UnityEngine;

namespace Nova.Components
{
    /// <summary>Draws a GameObject's 2D or 3D collider bounds and sprite outline in the Scene view.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Nova/Debug/Bounds Visualizer")]
    public sealed class BoundsVisualizer : MonoBehaviour
    {
#if UNITY_EDITOR
        [SerializeField] private bool _drawColliderBounds = true;
        [SerializeField] private bool _drawSpriteBounds = true;
        [SerializeField] private Color _colliderColor = Color.blue;
        [SerializeField] private Color _spriteColor = Color.yellow;

        private Collider2D _collider2D;
        private Collider _collider3D;
        private SpriteRenderer _spriteRenderer;

        private void Reset() => CacheComponents();

        private void OnEnable() => CacheComponents();

        private void OnValidate() => CacheComponents();
#endif

#if UNITY_EDITOR
        private void OnDrawGizmos()
        {
            CacheComponents();
            var previousColor = Gizmos.color;

            try
            {
                if (_drawColliderBounds)
                {
                    Gizmos.color = _colliderColor;
                    if (_collider2D != null)
                        Gizmos.DrawWireCube(_collider2D.bounds.center, _collider2D.bounds.size);
                    if (_collider3D != null)
                        Gizmos.DrawWireCube(_collider3D.bounds.center, _collider3D.bounds.size);
                }

                if (!_drawSpriteBounds || _spriteRenderer == null) return;

                var corners = GetSpriteCorners(_spriteRenderer);
                if (corners.Length < 2) return;

                Gizmos.color = _spriteColor;
                for (var i = 0; i < corners.Length; i++)
                    Gizmos.DrawLine(corners[i], corners[(i + 1) % corners.Length]);
            }
            finally
            {
                Gizmos.color = previousColor;
            }
        }
#endif

        /// <summary>Returns the sprite's four world-space corners, or an empty array when no sprite is assigned.</summary>
        public static Vector3[] GetSpriteCorners(SpriteRenderer spriteRenderer)
        {
            if (spriteRenderer == null || spriteRenderer.sprite == null)
                return new Vector3[0];

            var bounds = spriteRenderer.sprite.bounds;
            var corners = new[]
            {
                new Vector3(bounds.min.x, bounds.min.y, 0f),
                new Vector3(bounds.min.x, bounds.max.y, 0f),
                new Vector3(bounds.max.x, bounds.max.y, 0f),
                new Vector3(bounds.max.x, bounds.min.y, 0f),
            };

            var spriteTransform = spriteRenderer.transform;
            for (var i = 0; i < corners.Length; i++)
                corners[i] = spriteTransform.TransformPoint(corners[i]);

            return corners;
        }

#if UNITY_EDITOR
        private void CacheComponents()
        {
            _collider2D = GetComponent<Collider2D>();
            _collider3D = GetComponent<Collider>();
            _spriteRenderer = GetComponent<SpriteRenderer>();
        }
#endif
    }
}
