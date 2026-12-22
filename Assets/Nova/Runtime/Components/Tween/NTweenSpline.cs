using System;
using UnityEngine;

namespace Nova.Components
{
    public sealed partial class NTweenGroup
    {
        /// <summary>
        /// Move in world space over a snapshot of a Catmull-Rom path. The first and last points
        /// control tangents. Travel starts at points[1] and ends at points[points.Length - 2].
        /// For a simple reward flight use new[] { start, start, end, end }.
        /// </summary>
        /// <remarks>
        /// Each segment spans an equal fraction of normalized progress. From(float) changes the
        /// initial progress, applied at stage entry even during Delay. PingPong returns to it.
        /// Easing overshoot is clamped to the path. Optional orientation aligns +Z to the
        /// increasing path tangent even on the return leg.
        /// </remarks>
        public NTweenGroup MoveSpline(Transform target, Vector3[] points, float seconds,
            NTweenEase ease = NTweenEase.Linear, bool orientToPath = false) =>
            Spline(target, points, seconds, ease, orientToPath, false);

        /// <summary>Move and optionally orient along a path in the target parent's coordinate space.</summary>
        public NTweenGroup MoveSplineLocal(Transform target, Vector3[] points, float seconds,
            NTweenEase ease = NTweenEase.Linear, bool orientToPath = false) =>
            Spline(target, points, seconds, ease, orientToPath, true);

        private NTweenGroup Spline(Transform target, Vector3[] points, float seconds,
            NTweenEase ease, bool orientToPath, bool local)
        {
            if (points == null) throw new ArgumentNullException(nameof(points));
            if (points.Length < 4)
                throw new ArgumentException("Include a control point before the start and after the end.", nameof(points));

            var path = (Vector3[])points.Clone();
            return Add(target, 1f, seconds, ease, () => 0f, progress =>
            {
                progress = Mathf.Clamp01(progress);
                var position = SplinePosition(path, progress);
                if (local) target.localPosition = position;
                else target.position = position;
                if (!orientToPath) return;
                float step = 0.01f / (path.Length - 3);
                var tangent = SplinePosition(path, progress + step) - SplinePosition(path, progress - step);
                if (tangent.sqrMagnitude < 1e-10f) return;
                var up = Mathf.Abs(tangent.normalized.y) > 0.999f ? Vector3.forward : Vector3.up;
                var rotation = Quaternion.LookRotation(tangent, up);
                if (local) target.localRotation = rotation;
                else target.rotation = rotation;
            }, Mathf.LerpUnclamped).From(0f);
        }

        private static Vector3 SplinePosition(Vector3[] path, float progress)
        {
            if (progress <= 0f) return path[1];
            if (progress >= 1f) return path[path.Length - 2];

            float segment = progress * (path.Length - 3);
            int i = Mathf.FloorToInt(segment);
            float t = segment - i;
            var start = path[i + 1];
            var end = path[i + 2];
            var tangentIn = (end - path[i]) * 0.5f;
            var tangentOut = (path[i + 3] - start) * 0.5f;
            var delta = end - start;
            return start + t * (tangentIn + t * (3f * delta - 2f * tangentIn - tangentOut
                + t * (tangentIn + tangentOut - 2f * delta)));
        }
    }
}
