using UnityEngine;

namespace Nova.Framework.Rendering
{
    [DefaultExecutionOrder(10000)]
    [DisallowMultipleComponent]
    public sealed class NovaCameraShakeDriver : MonoBehaviour
    {
        private float _duration;
        private float _elapsed;
        private float _positionAmplitude;
        private float _rotationAmplitude;
        private float _frequency;
        private Vector3 _lastPositionOffset;
        private Quaternion _lastRotationOffset = Quaternion.identity;
        private bool _hasOffset;
        private Vector3 _appliedPosition;
        private Quaternion _appliedRotation;

        public void StartShake(float duration, float positionAmplitude, float rotationAmplitude, float frequency)
        {
            RemovePreviousOffset();
            _duration = Mathf.Max(0f, duration);
            _elapsed = 0f;
            _positionAmplitude = Mathf.Max(0f, positionAmplitude);
            _rotationAmplitude = Mathf.Max(0f, rotationAmplitude);
            _frequency = Mathf.Max(0.1f, frequency);
        }

        public void StopShake()
        {
            RemovePreviousOffset();
            _duration = 0f;
            _elapsed = 0f;
        }

        private void LateUpdate()
        {
            if (_duration <= 0f)
                return;

            RemovePreviousOffset();
            _elapsed += Time.unscaledDeltaTime;
            if (_elapsed >= _duration)
            {
                _duration = 0f;
                return;
            }

            var remaining = 1f - Mathf.Clamp01(_elapsed / _duration);
            var time = Time.unscaledTime * _frequency;
            var x = Mathf.PerlinNoise(time, 0.137f) * 2f - 1f;
            var y = Mathf.PerlinNoise(0.731f, time) * 2f - 1f;
            var z = Mathf.PerlinNoise(time, 0.913f) * 2f - 1f;
            _lastPositionOffset = new Vector3(x, y, z) * (_positionAmplitude * remaining);

            var rx = Mathf.PerlinNoise(time, 0.311f) * 2f - 1f;
            var ry = Mathf.PerlinNoise(0.521f, time) * 2f - 1f;
            var rz = Mathf.PerlinNoise(time, 0.817f) * 2f - 1f;
            _lastRotationOffset = Quaternion.Euler(
                rx * _rotationAmplitude * remaining,
                ry * _rotationAmplitude * remaining,
                rz * _rotationAmplitude * remaining);

            transform.position += _lastPositionOffset;
            transform.rotation *= _lastRotationOffset;
            _appliedPosition = transform.position;
            _appliedRotation = transform.rotation;
            _hasOffset = true;
        }

        private void OnPostRender() => RemovePreviousOffset();
        private void OnDisable() => RemovePreviousOffset();

        private void RemovePreviousOffset()
        {
            if (!_hasOffset)
                return;

            // A gameplay follow script may have replaced the pose in the meantime.
            if (transform.position == _appliedPosition) transform.position -= _lastPositionOffset;
            if (transform.rotation == _appliedRotation) transform.rotation *= Quaternion.Inverse(_lastRotationOffset);
            _lastPositionOffset = Vector3.zero;
            _lastRotationOffset = Quaternion.identity;
            _hasOffset = false;
        }
    }
}
