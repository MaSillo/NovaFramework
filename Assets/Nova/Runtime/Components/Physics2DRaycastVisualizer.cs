using UnityEngine;

namespace Nova.Components
{
    /// <summary>Draws a configurable 2D raycast from the GameObject in the Scene view.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Nova/Debug/Physics 2D Raycast Visualizer")]
    public sealed class Physics2DRaycastVisualizer : MonoBehaviour
    {
#if UNITY_EDITOR
        [SerializeField] private bool _drawRaycast;
        [SerializeField] private Vector2 _startOffset = new Vector2(0f, 0.01f);
        [SerializeField] private Vector2 _direction = Vector2.down;
        [SerializeField, Min(0f)] private float _distance = 0.2f;
        [SerializeField, Min(0f)] private float _markerRadius = 0.1f;
        [SerializeField] private LayerMask _layerMask;
        [SerializeField] private Color _originColor = Color.gray;
        [SerializeField] private Color _rayStartColor = Color.red;
        [SerializeField] private Color _hitColor = Color.green;

        private void Reset()
        {
            _layerMask = LayerMask.GetMask("Ground");
        }
#endif

#if UNITY_EDITOR
        private void OnDrawGizmos()
        {
            if (!_drawRaycast)
                return;

            var origin = (Vector2)transform.position + _startOffset;
            var previousColor = Gizmos.color;

            try
            {
                Gizmos.color = _originColor;
                Gizmos.DrawSphere(transform.position, _markerRadius);

                if (!TryGetHit(origin, _direction, _distance, _layerMask, out var hit) || hit.collider == null)
                    return;

                Gizmos.color = _rayStartColor;
                Gizmos.DrawSphere(origin, _markerRadius);
                Gizmos.DrawLine(origin, hit.point);
                Gizmos.color = _hitColor;
                Gizmos.DrawSphere(hit.point, _markerRadius);
            }
            finally
            {
                Gizmos.color = previousColor;
            }
        }
#endif

        /// <summary>Performs the same filtered raycast used by the Scene view diagnostic.</summary>
        public static bool TryGetHit(
            Vector2 origin,
            Vector2 direction,
            float distance,
            LayerMask layerMask,
            out RaycastHit2D hit)
        {
            hit = default;
            if (distance < 0f || direction.sqrMagnitude <= Mathf.Epsilon)
                return false;

            hit = Physics2D.Raycast(origin, direction.normalized, distance, layerMask);
            return hit.collider != null;
        }
    }
}
