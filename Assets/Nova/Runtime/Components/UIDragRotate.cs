using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Nova.Components
{
    /// <summary>Rotate a preview Transform from a UGUI pointer drag.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Graphic))]
    [AddComponentMenu("Nova/UI/Drag Rotate")]
    public sealed class UIDragRotate : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, ICancelHandler
    {
        [SerializeField] private Transform _target;
        [SerializeField, Min(0f)] private float _degreesPerPixel = 0.5f;
        [SerializeField] private bool _invertHorizontal;
        [SerializeField] private bool _rotateVertically;
        [SerializeField] private bool _invertVertical = true;
        [SerializeField] private bool _useLocalAxes;

        private int _pointerId;
        private bool _dragging;

        public Transform Target { get => _target; set => _target = value; }
        public float DegreesPerPixel { get => _degreesPerPixel; set => _degreesPerPixel = Mathf.Max(0f, value); }
        public bool RotateVertically { get => _rotateVertically; set => _rotateVertically = value; }
        public bool IsDragging => _dragging;

        private void Reset()
        {
            if (_target == null) _target = transform;
        }

        private void OnValidate() => _degreesPerPixel = Mathf.Max(0f, _degreesPerPixel);

        private void OnDisable() => _dragging = false;
        private void OnApplicationFocus(bool focused)
        {
            if (!focused) _dragging = false;
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (eventData == null || eventData.button != PointerEventData.InputButton.Left || _target == null)
                return;
            _pointerId = eventData.pointerId;
            _dragging = true;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (eventData == null || !_dragging || eventData.pointerId != _pointerId || _target == null)
                return;

            float horizontal = eventData.delta.x * (_invertHorizontal ? -1f : 1f) * _degreesPerPixel;
            float vertical = _rotateVertically
                ? eventData.delta.y * (_invertVertical ? -1f : 1f) * _degreesPerPixel
                : 0f;
            if (horizontal == 0f && vertical == 0f) return;

            var space = _useLocalAxes ? Space.Self : Space.World;
            if (horizontal != 0f) _target.Rotate(Vector3.up, horizontal, space);
            if (vertical != 0f) _target.Rotate(Vector3.right, vertical, space);
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            if (eventData != null && _dragging && eventData.pointerId == _pointerId)
                _dragging = false;
        }

        public void OnCancel(BaseEventData eventData) => _dragging = false;
    }
}
