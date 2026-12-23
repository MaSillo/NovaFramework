using System;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>Logical camera roles managed by Nova.</summary>
    public enum NovaCameraRole
    {
        World = 0,
        UI = 1,
        FX = 2,
    }

    /// <summary>
    /// Runtime camera registration and motion contract. The contract stays independent
    /// from a render pipeline so Built-in and optional SRP adapters can share callers.
    /// </summary>
    public interface ICameraRigService : IDisposable
    {
        Camera WorldCamera { get; }
        Camera UICamera { get; }
        Camera FxCamera { get; }

        Camera GetCamera(NovaCameraRole role);
        bool RegisterCamera(NovaCameraRole role, Camera camera);
        bool UnregisterCamera(NovaCameraRole role, Camera camera);
        bool SetWorldCamera(Camera camera);

        bool SetFieldOfView(NovaCameraRole role, float fieldOfView);
        bool SetViewport(NovaCameraRole role, Rect viewport);

        bool SetLayer(NovaCameraRole role, int cullingMask, float depth);
        bool FitAspect(NovaCameraRole role, float designAspect, float displayAspect);
        bool Follow(Transform target, Vector3 worldOffset, Vector3 aimOffset, float damping = 10f);
        /// <summary>Follows the average position of the supplied live targets.</summary>
        bool FollowTargets(Transform[] targets, Vector3 worldOffset, Vector3 aimOffset, float damping = 10f);
        /// <summary>Constrains the followed world-camera position to world-space bounds.</summary>
        bool SetFollowBounds(Bounds worldBounds);
        /// <summary>Removes the active world-camera follow bounds.</summary>
        void ClearFollowBounds();
        void StopFollowing();
        bool IsMoving { get; }
        void ShakeWorld(float duration, float positionAmplitude, float rotationAmplitude = 0f, float frequency = 22f);
        void StopWorldShake();

        /// <summary>Moves the current world camera to a world-space pose over time.</summary>
        bool MoveWorldCameraTo(Vector3 position, Quaternion rotation, float fieldOfView, float duration, Action completed = null);
        void CancelWorldCameraMove();

        /// <summary>Advances pose transitions. Call once per frame from a lifecycle-owned host.</summary>
        void Tick(float deltaTime);
    }
}
