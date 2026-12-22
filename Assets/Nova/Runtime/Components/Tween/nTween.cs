using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Nova.Components
{
    /// <summary>Inspector-authored tracks using the same owner and group lifetime as the fluent API.</summary>
    [AddComponentMenu("Nova/Animation/nTween")]
    public sealed partial class nTween : MonoBehaviour
    {
        public enum TrackKind
        {
            Scale, Move, MoveLocal, Rotate, RotateLocal, Anchor, Size, FadeCanvas, FadeGraphic, Tint, Fill,
            ScaleX, RotateY, RotateZ,
            // Append only. Existing prefab tracks store these numeric IDs.
            MoveX, MoveY, MoveZ, MoveLocalX, MoveLocalY, MoveLocalZ, ScaleY, ScaleZ,
            RotateX, RotateLocalX, RotateLocalY, RotateLocalZ, MoveSpline, MoveSplineLocal
        }

        [Serializable]
        public sealed class Track
        {
            [Tooltip("Start after all tracks in the previous stage finish.")]
            public bool NextStage;
            public TrackKind Kind;
            [Tooltip("Leave empty to animate this player's GameObject.")]
            public GameObject Target;
            [Min(0f)] public float Duration = 0.25f;
            [Min(0f)] public float Delay;
            [Tooltip("0 plays once. Each positive cycle goes out and back. -1 repeats until stopped and requires a positive duration.")]
            [Min(-1)] public int PingPongCycles;
            [Tooltip("Total plays including the first. 0 disables restart. -1 runs until stopped. Cannot combine with ping-pong.")]
            [Min(-1)] public int RestartPlays;
            public NTweenEase Ease = NTweenEase.Linear;
            public bool UseCurve;
            public AnimationCurve Curve;
            [Tooltip("First and last points control tangents. The second and penultimate points are the start and end.")]
            public Vector3[] SplinePoints = Array.Empty<Vector3>();
            [Tooltip("Align forward (+Z) with the path tangent.")]
            public bool OrientToPath;

            [Tooltip("Specify a fixed start for repeatable playback. Otherwise use the live value when this track starts.")]
            public bool ExplicitFrom;
            public Vector3 FromVector;
            public Vector3 ToVector = Vector3.one;
            public Vector2 FromPoint;
            public Vector2 ToPoint;
            public float FromValue;
            public float ToValue = 1f;
            public Color FromColor = UnityEngine.Color.clear;
            public Color ToColor = UnityEngine.Color.white;

            public static bool IsTimingValid(float duration, float delay, int cycles) =>
                IsTimingValid(duration, delay, cycles, 0);

            public static bool IsTimingValid(float duration, float delay, int cycles, int restartPlays) =>
                duration >= 0f && duration < float.PositiveInfinity &&
                delay >= 0f && delay < float.PositiveInfinity &&
                (cycles == 0 || restartPlays == 0) &&
                (cycles >= 0 || (cycles == -1 && duration > 0f)) &&
                (restartPlays >= 0 || (restartPlays == -1 && duration > 0f));

            public enum ValueKind { Vector, Point, Color, Scalar, Degrees, Normalized, Spline }

            public static ValueKind ValueFor(TrackKind kind)
            {
                switch (kind)
                {
                    case TrackKind.Anchor:
                    case TrackKind.Size: return ValueKind.Point;
                    case TrackKind.Tint: return ValueKind.Color;
                    case TrackKind.FadeCanvas:
                    case TrackKind.FadeGraphic:
                    case TrackKind.Fill: return ValueKind.Normalized;
                    case TrackKind.MoveSpline:
                    case TrackKind.MoveSplineLocal: return ValueKind.Spline;
                    case TrackKind.RotateX:
                    case TrackKind.RotateY:
                    case TrackKind.RotateZ:
                    case TrackKind.RotateLocalX:
                    case TrackKind.RotateLocalY:
                    case TrackKind.RotateLocalZ: return ValueKind.Degrees;
                    case TrackKind.Scale:
                    case TrackKind.Move:
                    case TrackKind.MoveLocal:
                    case TrackKind.Rotate:
                    case TrackKind.RotateLocal: return ValueKind.Vector;
                    default: return ValueKind.Scalar;
                }
            }

            public static Type TargetType(TrackKind kind)
            {
                switch (kind)
                {
                    case TrackKind.Anchor:
                    case TrackKind.Size: return typeof(RectTransform);
                    case TrackKind.FadeCanvas: return typeof(CanvasGroup);
                    case TrackKind.FadeGraphic:
                    case TrackKind.Tint: return typeof(Graphic);
                    case TrackKind.Fill: return typeof(Image);
                    default: return typeof(Transform);
                }
            }

            public Component ResolveTarget(GameObject owner)
            {
                if (Target != null) return Target.GetComponent(TargetType(Kind));
                // An empty field may deserialize as an editor wrapper with ID 0.
                // Destroyed external targets retain a nonzero ID and must never fall back to self.
                if (!ReferenceEquals(Target, null) && Target.GetInstanceID() != 0) return null;
                return owner != null ? owner.GetComponent(TargetType(Kind)) : null;
            }

            internal bool Append(NTweenGroup group, GameObject owner, bool first)
            {
                var target = ResolveTarget(owner);
                if (target == null || !IsTimingValid(Duration, Delay, PingPongCycles, RestartPlays)) return false;
                if (UseCurve && (Curve == null || Curve.length == 0)) return false;
                var valueKind = ValueFor(Kind);
                if (valueKind == ValueKind.Spline && (SplinePoints == null || SplinePoints.Length < 4))
                    return false;

                if (!first && NextStage) group.Then();
                switch (Kind)
                {
                    case TrackKind.Scale: group.Scale((Transform)target, ToVector, Duration, Ease); break;
                    case TrackKind.ScaleX: group.ScaleX((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.ScaleY: group.ScaleY((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.ScaleZ: group.ScaleZ((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.Move: group.Move((Transform)target, ToVector, Duration, Ease); break;
                    case TrackKind.MoveLocal: group.MoveLocal((Transform)target, ToVector, Duration, Ease); break;
                    case TrackKind.MoveX: group.MoveX((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.MoveY: group.MoveY((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.MoveZ: group.MoveZ((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.MoveLocalX: group.MoveLocalX((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.MoveLocalY: group.MoveLocalY((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.MoveLocalZ: group.MoveLocalZ((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.MoveSpline: group.MoveSpline((Transform)target, SplinePoints, Duration, Ease, OrientToPath); break;
                    case TrackKind.MoveSplineLocal: group.MoveSplineLocal((Transform)target, SplinePoints, Duration, Ease, OrientToPath); break;
                    case TrackKind.Rotate: group.Rotate((Transform)target, ToVector, Duration, Ease); break;
                    case TrackKind.RotateLocal: group.RotateLocal((Transform)target, ToVector, Duration, Ease); break;
                    case TrackKind.RotateX: group.RotateX((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.RotateY: group.RotateY((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.RotateZ: group.RotateZ((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.RotateLocalX: group.RotateLocalX((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.RotateLocalY: group.RotateLocalY((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.RotateLocalZ: group.RotateLocalZ((Transform)target, ToValue, Duration, Ease); break;
                    case TrackKind.Anchor: group.Anchor((RectTransform)target, ToPoint, Duration, Ease); break;
                    case TrackKind.Size: group.Size((RectTransform)target, ToPoint, Duration, Ease); break;
                    case TrackKind.FadeCanvas: group.Fade((CanvasGroup)target, ToValue, Duration, Ease); break;
                    case TrackKind.FadeGraphic: group.Fade((Graphic)target, ToValue, Duration, Ease); break;
                    case TrackKind.Tint: group.Tint((Graphic)target, ToColor, Duration, Ease); break;
                    case TrackKind.Fill: group.Fill((Image)target, ToValue, Duration, Ease); break;
                    default: return false;
                }

                if (ExplicitFrom)
                {
                    switch (valueKind)
                    {
                        case ValueKind.Point: group.From(FromPoint); break;
                        case ValueKind.Color: group.From(FromColor); break;
                        case ValueKind.Vector: group.From(FromVector); break;
                        default: group.From(FromValue); break;
                    }
                }
                if (UseCurve) group.Curve(Curve);
                if (Delay > 0f) group.Delay(Delay);
                if (PingPongCycles != 0) group.PingPong(PingPongCycles);
                if (RestartPlays != 0) group.Repeat(RestartPlays);
                return true;
            }
        }

        [Tooltip("Players sharing an owner and a non-empty key replace each other. Leave blank for independent playback.")]
        public string GroupKey;
        public bool PlayOnEnable;
        public bool UseUnscaledTime = true;
        public Track[] Tracks = Array.Empty<Track>();
        public UnityEvent OnCompleted = new UnityEvent();

        private NTweenGroup _current;
        public NTweenGroup Current => _current != null && _current.IsActive ? _current : null;

        public void Play()
        {
            if (!Application.IsPlaying(gameObject) || !isActiveAndEnabled) return;
            Stop();
            if (Tracks == null || Tracks.Length == 0) return;

            var group = Group(gameObject, string.IsNullOrEmpty(GroupKey) ? null : GroupKey)
                .UseUnscaledTime(UseUnscaledTime);
            for (int i = 0; i < Tracks.Length; i++)
            {
                if (Tracks[i] != null && Tracks[i].Append(group, gameObject, i == 0)) continue;
                group.Cancel();
                Debug.LogWarning($"nTween: invalid track {i + 1} or missing target component. Group skipped.", this);
                return;
            }

            _current = group;
            group.OnComplete(() =>
            {
                if (_current != group) return;
                _current = null; // Listeners may immediately play a new group.
                if (this != null && isActiveAndEnabled) OnCompleted?.Invoke();
            }).Play();
        }

        public void Pause() => Current?.Pause();
        public void Resume() => Current?.Resume();

        public void Stop()
        {
            var group = _current;
            _current = null;
            group?.Cancel();
        }

        private void OnEnable()
        {
            if (PlayOnEnable) Play();
        }

        private void OnDisable() => Stop();
    }
}

