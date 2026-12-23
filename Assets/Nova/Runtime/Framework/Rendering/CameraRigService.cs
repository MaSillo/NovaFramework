using System;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>
    /// Small camera registry and motion service suitable for mobile projects.
    /// It deliberately leaves camera stacking and compositing to the selected backend.
    /// </summary>
    public sealed class CameraRigService : ICameraRigService
    {
        private readonly Camera[] _cameras = new Camera[3];
        private readonly NovaCameraShakeDriver[] _shakeDrivers = new NovaCameraShakeDriver[3];

        private readonly IRenderService _render;
        private Transform[] _targets;
        private Vector3 _offset, _aim;
        private float _damping;
        private Bounds _followBounds;
        private bool _hasFollowBounds;
        public bool IsMoving => _moving;
        public CameraRigService(IRenderService render = null) => _render = render;

        private bool _moving;
        private float _moveElapsed;
        private float _moveDuration;
        private Vector3 _moveStartPosition;
        private Vector3 _moveTargetPosition;
        private Quaternion _moveStartRotation;
        private Quaternion _moveTargetRotation;
        private float _moveStartFov;
        private float _moveTargetFov;
        private Action _moveCompleted;
        private bool _disposed;

        public Camera WorldCamera => GetCamera(NovaCameraRole.World);
        public Camera UICamera => GetCamera(NovaCameraRole.UI);
        public Camera FxCamera => GetCamera(NovaCameraRole.FX);

        public Camera GetCamera(NovaCameraRole role)
        {
            var index = GetIndex(role);
            return index < 0 ? null : _cameras[index];
        }

        /// <summary>Registers or replaces a camera for a logical role.</summary>
        public bool RegisterCamera(NovaCameraRole role, Camera camera)
        {
            if (_disposed || camera == null)
                return false;

            var index = GetIndex(role);
            if (index < 0)
                return false;

            if (_cameras[index] == camera)
                return true;

            Detach(index);
            _cameras[index] = camera;
            _render?.RegisterCamera(camera);
            return true;
        }

        /// <summary>Unregisters a camera only when it is the currently registered instance.</summary>
        public bool UnregisterCamera(NovaCameraRole role, Camera camera)
        {
            var index = GetIndex(role);
            if (_disposed || index < 0 || camera == null || _cameras[index] != camera)
                return false;

            Detach(index);
            return true;
        }

        private void Detach(int index)
        {
            if (index == 0)
            {
                StopFollowing();
                CancelWorldCameraMove();
            }
            ReleaseShakeDriver(index);
            var old = _cameras[index];
            _cameras[index] = null;
            if (!ReferenceEquals(old, null) && Array.IndexOf(_cameras, old) < 0)
                _render?.UnregisterCamera(old);
        }

        public bool SetWorldCamera(Camera camera) => RegisterCamera(NovaCameraRole.World, camera);

        public bool SetFieldOfView(NovaCameraRole role, float fieldOfView)
        {
            var camera = GetCamera(role);
            if (camera == null || camera.orthographic)
                return false;

            camera.fieldOfView = Mathf.Clamp(fieldOfView, 1f, 179f);
            return true;
        }

        public bool SetViewport(NovaCameraRole role, Rect viewport)
        {
            var camera = GetCamera(role);
            if (camera == null)
                return false;

            camera.rect = ClampViewport(viewport);
            return true;
        }

        public bool SetLayer(NovaCameraRole role, int cullingMask, float depth)
        {
            var camera = GetCamera(role);
            if (!camera) return false;
            camera.cullingMask = cullingMask;
            camera.depth = depth;
            return true;
        }

        public bool FitAspect(NovaCameraRole role, float designAspect, float displayAspect)
        {
            if (!(designAspect > 0) || !(displayAspect > 0)) return false;
            float w = Mathf.Min(1f, designAspect / displayAspect);
            float h = Mathf.Min(1f, displayAspect / designAspect);
            return SetViewport(role, new Rect((1f - w) * .5f, (1f - h) * .5f, w, h));
        }

        public bool Follow(Transform target, Vector3 worldOffset, Vector3 aimOffset, float damping = 10f)
        {
            if (!target) return false;
            return FollowTargets(new[] { target }, worldOffset, aimOffset, damping);
        }

        /// <summary>Follows the live targets' center, ignoring destroyed or null entries.</summary>
        public bool FollowTargets(Transform[] targets, Vector3 worldOffset, Vector3 aimOffset, float damping = 10f)
        {
            if (targets == null || targets.Length == 0 || !WorldCamera) return false;

            var copy = new Transform[targets.Length];
            Array.Copy(targets, copy, targets.Length);
            if (!TryGetTargetCenter(copy, out _)) return false;

            CancelWorldCameraMove();
            _targets = copy;
            _offset = worldOffset;
            _aim = aimOffset;
            _damping = Mathf.Max(0, damping);
            return true;
        }

        /// <summary>Constrains the followed camera position to world-space bounds.</summary>
        public bool SetFollowBounds(Bounds worldBounds)
        {
            var center = worldBounds.center;
            var size = worldBounds.size;
            if (!IsFinite(center.x) || !IsFinite(center.y) || !IsFinite(center.z) ||
                !IsFinite(size.x) || !IsFinite(size.y) || !IsFinite(size.z) ||
                size.x < 0f || size.y < 0f || size.z < 0f)
                return false;

            _followBounds = worldBounds;
            _hasFollowBounds = true;
            return true;
        }

        public void ClearFollowBounds()
        {
            _hasFollowBounds = false;
            _followBounds = default;
        }

        public void StopFollowing() => _targets = null;

        public void ShakeWorld(float duration, float positionAmplitude, float rotationAmplitude = 0f, float frequency = 22f)
        {
            var camera = WorldCamera;
            if (_disposed || camera == null || duration <= 0f || (positionAmplitude <= 0f && rotationAmplitude <= 0f))
            {
                StopWorldShake();
                return;
            }

            var driver = GetOrCreateShakeDriver(camera);
            if (driver == null)
                return;

            driver.StartShake(duration, Mathf.Max(0f, positionAmplitude), Mathf.Max(0f, rotationAmplitude), Mathf.Max(0.1f, frequency));
        }

        public void StopWorldShake()
        {
            var driver = _shakeDrivers[(int)NovaCameraRole.World];
            if (driver != null)
                driver.StopShake();
        }

        public bool MoveWorldCameraTo(Vector3 position, Quaternion rotation, float fieldOfView, float duration, Action completed = null)
        {
            var camera = WorldCamera;
            if (_disposed || camera == null)
                return false;

            CancelWorldCameraMove();
            StopFollowing();
            _moveStartPosition = camera.transform.position;
            _moveStartRotation = camera.transform.rotation;
            _moveStartFov = camera.orthographic ? 0f : camera.fieldOfView;
            _moveTargetPosition = position;
            _moveTargetRotation = rotation;
            _moveTargetFov = camera.orthographic ? 0f : Mathf.Clamp(fieldOfView, 1f, 179f);
            _moveDuration = Mathf.Max(0f, duration);
            _moveElapsed = 0f;
            _moveCompleted = completed;
            _moving = _moveDuration > 0f;

            if (!_moving)
            {
                ApplyMove(camera, 1f);
                CompleteMove();
            }

            return true;
        }

        public void CancelWorldCameraMove()
        {
            _moving = false;
            _moveElapsed = 0f;
            _moveDuration = 0f;
            _moveCompleted = null;
        }

        /// <summary>Advances an ease-in/ease-out world camera pose transition.</summary>
        public void Tick(float deltaTime)
        {
            if (_disposed) return;
            for (int i = 0; i < _cameras.Length; i++)
                if (!ReferenceEquals(_cameras[i], null) && !_cameras[i]) Detach(i);
            if (!_moving)
            {
                if (WorldCamera && TryGetTargetCenter(_targets, out var targetCenter))
                {
                    var pose = WorldCamera.transform;
                    float blend = _damping <= 0 ? 1 : 1 - Mathf.Exp(-_damping * Mathf.Max(0, deltaTime));
                    var desiredPosition = targetCenter + _offset;
                    pose.position = ClampFollowPosition(Vector3.Lerp(pose.position, desiredPosition, blend));
                    var forward = targetCenter + _aim - pose.position;
                    if (forward.sqrMagnitude > .000001f) pose.rotation = Quaternion.LookRotation(forward);
                }
                else if (_targets != null)
                    StopFollowing();
                return;
            }

            var camera = WorldCamera;
            if (camera == null)
            {
                CancelWorldCameraMove();
                return;
            }

            _moveElapsed = Mathf.Min(_moveDuration, _moveElapsed + Mathf.Max(0f, deltaTime));
            var t = _moveDuration <= 0f ? 1f : Mathf.Clamp01(_moveElapsed / _moveDuration);
            var eased = t * t * (3f - 2f * t);
            ApplyMove(camera, eased);

            if (t >= 1f)
                CompleteMove();
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            CancelWorldCameraMove();
            for (var i = 0; i < _shakeDrivers.Length; i++)
            {
                Detach(i);
            }
        }

        private void ApplyMove(Camera camera, float t)
        {
            camera.transform.SetPositionAndRotation(
                Vector3.LerpUnclamped(_moveStartPosition, _moveTargetPosition, t),
                Quaternion.SlerpUnclamped(_moveStartRotation, _moveTargetRotation, t));
            if (!camera.orthographic)
                camera.fieldOfView = Mathf.LerpUnclamped(_moveStartFov, _moveTargetFov, t);
        }

        private void CompleteMove()
        {
            _moving = false;
            _moveElapsed = 0f;
            _moveDuration = 0f;
            var callback = _moveCompleted;
            _moveCompleted = null;
            callback?.Invoke();
        }

        private NovaCameraShakeDriver GetOrCreateShakeDriver(Camera camera)
        {
            var index = (int)NovaCameraRole.World;
            var driver = _shakeDrivers[index];
            if (driver != null && driver.gameObject == camera.gameObject)
                return driver;

            ReleaseShakeDriver(index);
            driver = camera.GetComponent<NovaCameraShakeDriver>();
            if (driver == null)
                driver = camera.gameObject.AddComponent<NovaCameraShakeDriver>();
            _shakeDrivers[index] = driver;
            return driver;
        }

        private void ReleaseShakeDriver(int index)
        {
            var driver = _shakeDrivers[index];
            _shakeDrivers[index] = null;
            if (driver == null)
                return;

            driver.StopShake();
            // The driver is safe to retain on the camera. It may be shared by another
            // service owner and contains no gameplay or pipeline state when idle.
        }

        private static int GetIndex(NovaCameraRole role)
        {
            var index = (int)role;
            return index >= 0 && index < 3 ? index : -1;
        }

        private static Rect ClampViewport(Rect viewport)
        {
            var xMin = Mathf.Clamp01(viewport.xMin);
            var yMin = Mathf.Clamp01(viewport.yMin);
            var xMax = Mathf.Clamp(viewport.xMax, xMin, 1f);
            var yMax = Mathf.Clamp(viewport.yMax, yMin, 1f);
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }

        private Vector3 ClampFollowPosition(Vector3 position)
        {
            if (!_hasFollowBounds)
                return position;

            var min = _followBounds.min;
            var max = _followBounds.max;
            return new Vector3(
                Mathf.Clamp(position.x, min.x, max.x),
                Mathf.Clamp(position.y, min.y, max.y),
                Mathf.Clamp(position.z, min.z, max.z));
        }

        private static bool TryGetTargetCenter(Transform[] targets, out Vector3 center)
        {
            center = Vector3.zero;
            if (targets == null)
                return false;

            var count = 0;
            for (var i = 0; i < targets.Length; i++)
            {
                if (!targets[i])
                    continue;

                center += targets[i].position;
                count++;
            }

            if (count == 0)
                return false;

            center /= count;
            return true;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

}
