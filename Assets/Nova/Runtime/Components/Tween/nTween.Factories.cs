using System;
using Nova.Components.Lean;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Components
{
    /// <summary>Immediate animations. Owners default to the target. Use Bind to transfer ownership.</summary>
    public sealed partial class nTween
    {
        public static LTDescr Play(RectTransform rectTransform, Sprite[] sprites) =>
            LeanTween.play(rectTransform, sprites);
        public static LTSeq Sequence(bool initSequence = true) =>
            LeanTween.sequence(initSequence);
        public static LTDescr Alpha(GameObject gameObject, float to, float time) =>
            LeanTween.alpha(gameObject, to, time);
        public static LTDescr Alpha(LTRect ltRect, float to, float time) =>
            LeanTween.alpha(ltRect, to, time);
        public static LTDescr TextAlpha(RectTransform rectTransform, float to, float time) =>
            LeanTween.textAlpha(rectTransform, to, time);
        public static LTDescr AlphaText(RectTransform rectTransform, float to, float time) =>
            LeanTween.alphaText(rectTransform, to, time);
        public static LTDescr AlphaCanvas(CanvasGroup canvasGroup, float to, float time) =>
            LeanTween.alphaCanvas(canvasGroup, to, time);
        public static LTDescr AlphaVertex(GameObject gameObject, float to, float time) =>
            LeanTween.alphaVertex(gameObject, to, time);
        public static LTDescr Color(GameObject gameObject, Color to, float time) =>
            LeanTween.color(gameObject, to, time);
        public static LTDescr TextColor(RectTransform rectTransform, Color to, float time) =>
            LeanTween.textColor(rectTransform, to, time);
        public static LTDescr ColorText(RectTransform rectTransform, Color to, float time) =>
            LeanTween.colorText(rectTransform, to, time);
        public static LTDescr DelayedCall(float delayTime, Action callback) =>
            LeanTween.delayedCall(delayTime, callback);
        public static LTDescr DelayedCall(float delayTime, Action<object> callback) =>
            LeanTween.delayedCall(delayTime, callback);
        public static LTDescr DelayedCall(GameObject gameObject, float delayTime, Action callback) =>
            LeanTween.delayedCall(gameObject, delayTime, callback);
        public static LTDescr DelayedCall(GameObject gameObject, float delayTime, Action<object> callback) =>
            LeanTween.delayedCall(gameObject, delayTime, callback);
        public static LTDescr DestroyAfter(LTRect rect, float delayTime) =>
            LeanTween.destroyAfter(rect, delayTime);
        public static LTDescr Move(GameObject gameObject, Vector3 to, float time) =>
            LeanTween.move(gameObject, to, time);
        public static LTDescr Move(GameObject gameObject, Vector2 to, float time) =>
            LeanTween.move(gameObject, to, time);
        public static LTDescr Move(GameObject gameObject, Vector3[] to, float time) =>
            LeanTween.move(gameObject, to, time);
        public static LTDescr Move(GameObject gameObject, LTBezierPath to, float time) =>
            LeanTween.move(gameObject, to, time);
        public static LTDescr Move(GameObject gameObject, LTSpline to, float time) =>
            LeanTween.move(gameObject, to, time);
        public static LTDescr MoveSpline(GameObject gameObject, Vector3[] to, float time) =>
            LeanTween.moveSpline(gameObject, to, time);
        public static LTDescr MoveSpline(GameObject gameObject, LTSpline to, float time) =>
            LeanTween.moveSpline(gameObject, to, time);
        public static LTDescr MoveSplineLocal(GameObject gameObject, Vector3[] to, float time) =>
            LeanTween.moveSplineLocal(gameObject, to, time);
        public static LTDescr Move(LTRect ltRect, Vector2 to, float time) =>
            LeanTween.move(ltRect, to, time);
        public static LTDescr MoveMargin(LTRect ltRect, Vector2 to, float time) =>
            LeanTween.moveMargin(ltRect, to, time);
        public static LTDescr MoveX(GameObject gameObject, float to, float time) =>
            LeanTween.moveX(gameObject, to, time);
        public static LTDescr MoveY(GameObject gameObject, float to, float time) =>
            LeanTween.moveY(gameObject, to, time);
        public static LTDescr MoveZ(GameObject gameObject, float to, float time) =>
            LeanTween.moveZ(gameObject, to, time);
        public static LTDescr MoveLocal(GameObject gameObject, Vector3 to, float time) =>
            LeanTween.moveLocal(gameObject, to, time);
        public static LTDescr MoveLocal(GameObject gameObject, Vector3[] to, float time) =>
            LeanTween.moveLocal(gameObject, to, time);
        public static LTDescr MoveLocalX(GameObject gameObject, float to, float time) =>
            LeanTween.moveLocalX(gameObject, to, time);
        public static LTDescr MoveLocalY(GameObject gameObject, float to, float time) =>
            LeanTween.moveLocalY(gameObject, to, time);
        public static LTDescr MoveLocalZ(GameObject gameObject, float to, float time) =>
            LeanTween.moveLocalZ(gameObject, to, time);
        public static LTDescr MoveLocal(GameObject gameObject, LTBezierPath to, float time) =>
            LeanTween.moveLocal(gameObject, to, time);
        public static LTDescr MoveLocal(GameObject gameObject, LTSpline to, float time) =>
            LeanTween.moveLocal(gameObject, to, time);
        public static LTDescr Move(GameObject gameObject, Transform to, float time) =>
            LeanTween.move(gameObject, to, time);
        public static LTDescr Rotate(GameObject gameObject, Vector3 to, float time) =>
            LeanTween.rotate(gameObject, to, time);
        public static LTDescr Rotate(LTRect ltRect, float to, float time) =>
            LeanTween.rotate(ltRect, to, time);
        public static LTDescr RotateLocal(GameObject gameObject, Vector3 to, float time) =>
            LeanTween.rotateLocal(gameObject, to, time);
        public static LTDescr RotateX(GameObject gameObject, float to, float time) =>
            LeanTween.rotateX(gameObject, to, time);
        public static LTDescr RotateY(GameObject gameObject, float to, float time) =>
            LeanTween.rotateY(gameObject, to, time);
        public static LTDescr RotateZ(GameObject gameObject, float to, float time) =>
            LeanTween.rotateZ(gameObject, to, time);
        public static LTDescr RotateAround(GameObject gameObject, Vector3 axis, float add, float time) =>
            LeanTween.rotateAround(gameObject, axis, add, time);
        public static LTDescr RotateAroundLocal(GameObject gameObject, Vector3 axis, float add, float time) =>
            LeanTween.rotateAroundLocal(gameObject, axis, add, time);
        public static LTDescr Scale(GameObject gameObject, Vector3 to, float time) =>
            LeanTween.scale(gameObject, to, time);
        public static LTDescr Scale(LTRect ltRect, Vector2 to, float time) =>
            LeanTween.scale(ltRect, to, time);
        public static LTDescr ScaleX(GameObject gameObject, float to, float time) =>
            LeanTween.scaleX(gameObject, to, time);
        public static LTDescr ScaleY(GameObject gameObject, float to, float time) =>
            LeanTween.scaleY(gameObject, to, time);
        public static LTDescr ScaleZ(GameObject gameObject, float to, float time) =>
            LeanTween.scaleZ(gameObject, to, time);
        public static LTDescr Value(GameObject gameObject, float from, float to, float time) =>
            LeanTween.value(gameObject, from, to, time);
        public static LTDescr Value(float from, float to, float time) =>
            LeanTween.value(from, to, time);
        public static LTDescr Value(GameObject gameObject, Vector2 from, Vector2 to, float time) =>
            LeanTween.value(gameObject, from, to, time);
        public static LTDescr Value(GameObject gameObject, Vector3 from, Vector3 to, float time) =>
            LeanTween.value(gameObject, from, to, time);
        public static LTDescr Value(GameObject gameObject, Color from, Color to, float time) =>
            LeanTween.value(gameObject, from, to, time);
        public static LTDescr Value(GameObject gameObject, Action<float> callOnUpdate, float from, float to, float time) =>
            LeanTween.value(gameObject, callOnUpdate, from, to, time);
        public static LTDescr Value(GameObject gameObject, Action<float, float> callOnUpdateRatio, float from, float to, float time) =>
            LeanTween.value(gameObject, callOnUpdateRatio, from, to, time);
        public static LTDescr Value(GameObject gameObject, Action<Color> callOnUpdate, Color from, Color to, float time) =>
            LeanTween.value(gameObject, callOnUpdate, from, to, time);
        public static LTDescr Value(GameObject gameObject, Action<Color, object> callOnUpdate, Color from, Color to, float time) =>
            LeanTween.value(gameObject, callOnUpdate, from, to, time);
        public static LTDescr Value(GameObject gameObject, Action<Vector2> callOnUpdate, Vector2 from, Vector2 to, float time) =>
            LeanTween.value(gameObject, callOnUpdate, from, to, time);
        public static LTDescr Value(GameObject gameObject, Action<Vector3> callOnUpdate, Vector3 from, Vector3 to, float time) =>
            LeanTween.value(gameObject, callOnUpdate, from, to, time);
        public static LTDescr Value(GameObject gameObject, Action<float, object> callOnUpdate, float from, float to, float time) =>
            LeanTween.value(gameObject, callOnUpdate, from, to, time);
        public static LTDescr DelayedSound(AudioClip audio, Vector3 pos, float volume) =>
            LeanTween.delayedSound(audio, pos, volume);
        public static LTDescr DelayedSound(GameObject gameObject, AudioClip audio, Vector3 pos, float volume) =>
            LeanTween.delayedSound(gameObject, audio, pos, volume);
        public static LTDescr Move(RectTransform rectTrans, Vector3 to, float time) =>
            LeanTween.move(rectTrans, to, time);
        public static LTDescr MoveX(RectTransform rectTrans, float to, float time) =>
            LeanTween.moveX(rectTrans, to, time);
        public static LTDescr MoveY(RectTransform rectTrans, float to, float time) =>
            LeanTween.moveY(rectTrans, to, time);
        public static LTDescr MoveZ(RectTransform rectTrans, float to, float time) =>
            LeanTween.moveZ(rectTrans, to, time);
        public static LTDescr Rotate(RectTransform rectTrans, float to, float time) =>
            LeanTween.rotate(rectTrans, to, time);
        public static LTDescr Rotate(RectTransform rectTrans, Vector3 to, float time) =>
            RotateRect(rectTrans, to, time);
        public static LTDescr RotateAround(RectTransform rectTrans, Vector3 axis, float to, float time) =>
            LeanTween.rotateAround(rectTrans, axis, to, time);
        public static LTDescr RotateAroundLocal(RectTransform rectTrans, Vector3 axis, float to, float time) =>
            LeanTween.rotateAroundLocal(rectTrans, axis, to, time);
        public static LTDescr Scale(RectTransform rectTrans, Vector3 to, float time) =>
            LeanTween.scale(rectTrans, to, time);
        public static LTDescr Size(RectTransform rectTrans, Vector2 to, float time) =>
            LeanTween.size(rectTrans, to, time);
        public static LTDescr Alpha(RectTransform rectTrans, float to, float time) =>
            LeanTween.alpha(rectTrans, to, time);
        public static LTDescr Color(RectTransform rectTrans, Color to, float time) =>
            LeanTween.color(rectTrans, to, time);
        public static LTDescr FollowDamp(Transform trans, Transform target, LeanProp prop, float smoothTime, float maxSpeed = -1f) =>
            LeanTween.followDamp(trans, target, prop, smoothTime, maxSpeed);
        public static LTDescr FollowSpring(Transform trans, Transform target, LeanProp prop, float smoothTime, float maxSpeed = -1f, float friction = 2f, float accelRate = 0.5f) =>
            LeanTween.followSpring(trans, target, prop, smoothTime, maxSpeed, friction, accelRate);
        public static LTDescr FollowBounceOut(Transform trans, Transform target, LeanProp prop, float smoothTime, float maxSpeed = -1f, float friction = 2f, float accelRate = 0.5f, float hitDamping = 0.9f) =>
            LeanTween.followBounceOut(trans, target, prop, smoothTime, maxSpeed, friction, accelRate, hitDamping);
        public static LTDescr FollowLinear(Transform trans, Transform target, LeanProp prop, float moveSpeed) =>
            LeanTween.followLinear(trans, target, prop, moveSpeed);

        public static LTSeq Sequence(GameObject owner) => Sequence().Bind(owner);

        private static LTDescr RotateRect(RectTransform rect, Vector3 to, float time)
        {
            var from = rect.localEulerAngles;
            return Value(rect.gameObject, value => rect.localEulerAngles = value, from, to, time)
                .Require(rect);
        }

        // Convenience overloads avoid GameObject lookups and preserve the target's lifetime.
        public static LTDescr Move(Transform target, Vector3 to, float seconds) =>
            Move(target.gameObject, to, seconds);
        public static LTDescr MoveLocal(Transform target, Vector3 to, float seconds) =>
            MoveLocal(target.gameObject, to, seconds);
        public static LTDescr Scale(Transform target, Vector3 to, float seconds) =>
            Scale(target.gameObject, to, seconds);
        public static LTDescr Scale(Transform target, float to, float seconds) =>
            Scale(target.gameObject, Vector3.one * to, seconds);
        public static LTDescr Rotate(Transform target, Vector3 to, float seconds) =>
            Rotate(target.gameObject, to, seconds);
        public static LTDescr Fade(CanvasGroup target, float to, float seconds) =>
            AlphaCanvas(target, to, seconds);
        public static LTDescr Fade(Graphic target, float to, float seconds) =>
            Value(target.gameObject, (float a) =>
            {
                var color = target.color;
                color.a = a;
                target.color = color;
            }, target.color.a, to, seconds).Require(target);
        public static LTDescr Tint(Graphic target, Color to, float seconds) =>
            Value(target.gameObject, (Color c) => target.color = c, target.color, to, seconds).Require(target);
        public static LTDescr Fill(Image target, float to, float seconds) =>
            Value(target.gameObject, (float v) => target.fillAmount = v, target.fillAmount, to, seconds).Require(target);

        /// <summary>Use the captured id for asynchronous control. LTDescr instances return to the pool.</summary>
        public static bool IsActive(int id) => LeanTween.isTweening(id);
        public static bool IsPaused(int id) => LeanTween.isPaused(id);
        public static void Pause(int id) => LeanTween.pause(id);
        public static void Resume(int id) => LeanTween.resume(id);
        public static void Cancel(int id, bool invokeCompletion = false) => LeanTween.cancel(id, invokeCompletion);
    }
}
