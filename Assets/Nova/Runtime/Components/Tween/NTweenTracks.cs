using System;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Components
{
    public sealed partial class NTweenGroup
    {
        private abstract class Track
        {
            internal Component Target;
            internal bool RequiresTarget;
            internal float Duration;
            internal float Delay;
            internal int Cycles;
            internal int Plays = 1;
            internal NTweenEase Ease;
            internal AnimationCurve CustomCurve;
            internal Action StartCallback;
            internal Action<float> UpdateCallback;
            internal Action CompleteCallback;
            private bool _finalApplied;
            private bool _finished;

            internal float Length => Cycles < 0 || Plays < 0 ? float.PositiveInfinity :
                Delay + Duration * (Cycles == 0 ? Plays : 2f * Cycles);

            internal abstract void Prime();
            protected abstract void Apply(float t);

            internal void Sample(float time, NTweenGroup group)
            {
                if (_finished || time < Delay) return;
                if (StartCallback != null)
                {
                    var start = StartCallback;
                    StartCallback = null;
                    start();
                    if (!group.CanContinue()) return;
                }
                bool final = time >= Length;
                float progress = Cycles == 0 ? 1f : 0f;
                if (!final)
                {
                    float position = (time - Delay) / Duration;
                    progress = Cycles != 0 ? Mathf.PingPong(position, 1f)
                        : Plays != 1 ? Mathf.Repeat(position, 1f) : Mathf.Clamp01(position);
                }

                // Preserve which final callbacks ran when a callback pauses at the end of a track.
                if (!_finalApplied)
                {
                    _finalApplied = final;
                    Apply(CustomCurve == null ? nTween.Evaluate(Ease, progress) : CustomCurve.Evaluate(progress));
                    if (!RequiresTarget && !group.CanContinue()) return;
                    if (group._state != State.Playing) return;
                }
                if (UpdateCallback != null)
                {
                    var update = UpdateCallback;
                    if (final) UpdateCallback = null;
                    update(progress);
                    if (!group.CanContinue()) return;
                }
                if (!final) return;
                _finished = true;
                if (CompleteCallback != null)
                {
                    var complete = CompleteCallback;
                    CompleteCallback = null;
                    complete();
                    group.CanContinue();
                }
            }
        }

        private sealed class Track<T> : Track
        {
            internal T Start;
            internal T End;
            internal Func<T> Read;
            internal Func<T, T, float, T> Lerp;
            internal Action<T> Write;

            internal override void Prime()
            {
                if (RequiresTarget && Read == null) Apply(CustomCurve == null ? 0f : CustomCurve.Evaluate(0f));
            }

            protected override void Apply(float t)
            {
                if (Read != null)
                {
                    Start = Read();
                    Read = null;
                }
                Write(t == 0f ? Start : t == 1f ? End : Lerp(Start, End, t));
            }
        }

        private NTweenGroup Add<T>(Component target, T to, float seconds, NTweenEase ease,
            Func<T> read, Action<T> write, Func<T, T, float, T> lerp)
        {
            RequireBuilding();
            var track = new Track<T>
            {
                Target = target, RequiresTarget = read != null, End = to,
                Duration = Seconds(seconds), Ease = ease, Read = read, Write = write, Lerp = lerp
            };
            if (_building == null)
            {
                _building = new Stage();
                _stages.Add(_building);
            }
            _building.Tracks.Add(track);
            return this;
        }

        private Track LastTrack()
        {
            RequireBuilding();
            if (_building == null) throw new InvalidOperationException("Add a track first.");
            return _building.Tracks[_building.Tracks.Count - 1];
        }

        private NTweenGroup SetFrom<T>(T from)
        {
            if (!(LastTrack() is Track<T> track))
                throw new ArgumentException("From must match the last track's value type.");
            track.Start = from;
            track.Read = null;
            return this;
        }

        public NTweenGroup From(float value) => SetFrom(value);
        public NTweenGroup From(Vector2 value) => SetFrom(value);
        public NTweenGroup From(Vector3 value) => SetFrom(value);
        public NTweenGroup From(Color value) => SetFrom(value);

        public NTweenGroup Delay(float seconds)
        {
            LastTrack().Delay = Seconds(seconds);
            return this;
        }

        /// <summary>Override easing for the last track, including the curve's start and end values.</summary>
        public NTweenGroup Curve(AnimationCurve curve)
        {
            if (curve == null) throw new ArgumentNullException(nameof(curve));
            if (curve.length == 0) throw new ArgumentException("Add a key to the tween curve.", nameof(curve));
            LastTrack().CustomCurve = new AnimationCurve(curve.keys)
            {
                preWrapMode = curve.preWrapMode,
                postWrapMode = curve.postWrapMode
            };
            return this;
        }

        /// <summary>Run once when the last track's delay elapses, before it reads its live start.</summary>
        public NTweenGroup OnStart(Action callback)
        {
            LastTrack().StartCallback = callback ?? throw new ArgumentNullException(nameof(callback));
            return this;
        }

        /// <summary>After each write, report the last track's normalized progress before easing.</summary>
        public NTweenGroup OnUpdate(Action<float> callback)
        {
            LastTrack().UpdateCallback = callback ?? throw new ArgumentNullException(nameof(callback));
            return this;
        }

        /// <summary>Run once after all repeats of the last track, even if sibling tracks still run.</summary>
        public NTweenGroup OnTrackComplete(Action callback)
        {
            LastTrack().CompleteCallback = callback ?? throw new ArgumentNullException(nameof(callback));
            return this;
        }

        /// <summary>Restart from the same start for this many total plays. -1 repeats indefinitely.
        /// Repeat and PingPong replace each other. Initial delay applies only once.</summary>
        public NTweenGroup Repeat(int plays = -1)
        {
            var track = LastTrack();
            if (plays < -1 || plays == 0 || (plays == -1 && track.Duration == 0f))
                throw new ArgumentOutOfRangeException(nameof(plays));
            track.Plays = plays;
            track.Cycles = 0;
            return this;
        }

        /// <summary>One cycle goes out and back. Use -1 for continuous ping-pong until cancelled.</summary>
        public NTweenGroup PingPong(int cycles = 1)
        {
            var track = LastTrack();
            if (cycles < -1 || (cycles == -1 && track.Duration == 0f))
                throw new ArgumentOutOfRangeException(nameof(cycles));
            track.Plays = 1;
            track.Cycles = cycles;
            return this;
        }

        public NTweenGroup Value(float from, float to, float seconds, Action<float> update,
            NTweenEase ease = NTweenEase.Linear) =>
            Add(null, to, seconds, ease, null, update ?? throw new ArgumentNullException(nameof(update)),
                Mathf.LerpUnclamped).From(from);

        public NTweenGroup Move(Transform target, Vector3 to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.position, v => target.position = v, Vector3.LerpUnclamped);

        public NTweenGroup MoveLocal(Transform target, Vector3 to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.localPosition, v => target.localPosition = v, Vector3.LerpUnclamped);

        public NTweenGroup MoveX(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Axis(target, 0, false, to, seconds, ease);

        public NTweenGroup MoveY(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Axis(target, 1, false, to, seconds, ease);

        public NTweenGroup MoveZ(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Axis(target, 2, false, to, seconds, ease);

        public NTweenGroup MoveLocalX(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Axis(target, 0, true, to, seconds, ease);

        public NTweenGroup MoveLocalY(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Axis(target, 1, true, to, seconds, ease);

        public NTweenGroup MoveLocalZ(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Axis(target, 2, true, to, seconds, ease);

        private NTweenGroup Axis(Transform target, int axis, bool local, float to, float seconds, NTweenEase ease)
        {
            return Add(target, to, seconds, ease, () => (local ? target.localPosition : target.position)[axis], v =>
            {
                var p = local ? target.localPosition : target.position;
                p[axis] = v;
                if (local) target.localPosition = p;
                else target.position = p;
            }, Mathf.LerpUnclamped);
        }

        public NTweenGroup Scale(Transform target, Vector3 to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.localScale, v => target.localScale = v, Vector3.LerpUnclamped);

        public NTweenGroup ScaleX(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            ScaleAxis(target, 0, to, seconds, ease);

        public NTweenGroup ScaleY(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            ScaleAxis(target, 1, to, seconds, ease);

        public NTweenGroup ScaleZ(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            ScaleAxis(target, 2, to, seconds, ease);

        private NTweenGroup ScaleAxis(Transform target, int axis, float to, float seconds, NTweenEase ease) =>
            Add(target, to, seconds, ease, () => target.localScale[axis], v =>
            {
                var scale = target.localScale;
                scale[axis] = v;
                target.localScale = scale;
            }, Mathf.LerpUnclamped);

        public NTweenGroup RotateX(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            RotateAxis(target, 0, false, to, seconds, ease);

        /// <summary>Animate a world Euler angle in degrees. Use From(0f) for an explicit multi-turn spin.</summary>
        public NTweenGroup RotateY(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            RotateAxis(target, 1, false, to, seconds, ease);

        /// <summary>Animate a world Euler angle in degrees, preserving full revolutions.</summary>
        public NTweenGroup RotateZ(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            RotateAxis(target, 2, false, to, seconds, ease);

        public NTweenGroup RotateLocalX(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            RotateAxis(target, 0, true, to, seconds, ease);

        public NTweenGroup RotateLocalY(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            RotateAxis(target, 1, true, to, seconds, ease);

        public NTweenGroup RotateLocalZ(Transform target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            RotateAxis(target, 2, true, to, seconds, ease);

        private NTweenGroup RotateAxis(Transform target, int axis, bool local, float to, float seconds, NTweenEase ease)
        {
            // Unity canonicalizes Y and Z when X crosses a pole. Reusing that representation on
            // the next X write would flip an otherwise continuous single-axis rotation.
            Vector3? initialXFrame = null;
            Vector3 ReadAngles() => local ? target.localEulerAngles : target.eulerAngles;
            return Add(target, to, seconds, ease, () => ReadAngles()[axis], v =>
            {
                var angles = initialXFrame ?? ReadAngles();
                if (axis == 0) initialXFrame = angles;
                angles[axis] = v;
                if (local) target.localEulerAngles = angles;
                else target.eulerAngles = angles;
            }, Mathf.LerpUnclamped);
        }

        public NTweenGroup Rotate(Transform target, Vector3 to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.eulerAngles, v => target.eulerAngles = v, LerpAngles);

        public NTweenGroup RotateLocal(Transform target, Vector3 to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.localEulerAngles, v => target.localEulerAngles = v, LerpAngles);

        private static Vector3 LerpAngles(Vector3 a, Vector3 b, float t) =>
            a + new Vector3(Mathf.DeltaAngle(a.x, b.x), Mathf.DeltaAngle(a.y, b.y), Mathf.DeltaAngle(a.z, b.z)) * t;

        public NTweenGroup Anchor(RectTransform target, Vector2 to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.anchoredPosition, v => target.anchoredPosition = v, Vector2.LerpUnclamped);

        public NTweenGroup Size(RectTransform target, Vector2 to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.sizeDelta, v => target.sizeDelta = v, Vector2.LerpUnclamped);

        public NTweenGroup Fade(CanvasGroup target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.alpha, v => target.alpha = Mathf.Clamp01(v), Mathf.LerpUnclamped);

        public NTweenGroup Fade(Graphic target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.color.a, v =>
            {
                Color c = target.color;
                c.a = Mathf.Clamp01(v);
                target.color = c;
            }, Mathf.LerpUnclamped);

        public NTweenGroup Tint(Graphic target, Color to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.color, v => target.color = v, Color.LerpUnclamped);

        public NTweenGroup Fill(Image target, float to, float seconds, NTweenEase ease = NTweenEase.Linear) =>
            Add(target, to, seconds, ease, () => target.fillAmount, v => target.fillAmount = v, Mathf.LerpUnclamped);
    }
}
