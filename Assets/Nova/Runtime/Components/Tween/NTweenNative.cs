using System;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Components.Lean
{
    public partial class LeanTween
    {
        // Discard the pool between sessions, including when Enter Play Mode skips domain reload.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearRuntime()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= onLevelWasLoaded54;
            tweens = null;
            sequences = null;
            tweensFinished = tweensFinishedIds = null;
            d = null;
            eventListeners = null;
            goListeners = null;
            eventsMaxSearch = startSearch = 0;
            frameRendered = tweenMaxSearch = -1;
            dtEstimated = -1f;
            dtManual = dtActual = 0f;
        }

        internal static LTDescr FindLive(int id)
        {
            if (tweens == null || id < 0) return null;
            int slot = id & 0xffff;
            if (slot >= tweens.Length) return null;
            var item = tweens[slot];
            return item.toggle && item.id == id ? item : null;
        }
    }

    public partial class LTDescr
    {
        private NTweenScope _scope;
        private Component _required;
        private bool _requiresComponent;
        internal string OwnerKey { get; private set; }
        internal bool TargetsAlive => trans != null &&
            (ReferenceEquals(_scope, null) || (_scope != null && _scope.isActiveAndEnabled)) &&
            (!_requiresComponent || _required != null) &&
            ((type != TweenAction.FOLLOW && type != TweenAction.MOVE_TO_TRANSFORM) || toTrans != null);

        internal void AttachTo(GameObject owner)
        {
            if (Application.IsPlaying(owner)) Bind(owner);
            switch (type)
            {
                case TweenAction.ALPHA_VERTEX: Require(owner.GetComponent<MeshFilter>()); break;
                case TweenAction.CANVASGROUP_ALPHA: Require(owner.GetComponent<CanvasGroup>()); break;
                case TweenAction.CANVAS_PLAYSPRITE: Require(owner.GetComponent<Image>()); break;
                case TweenAction.TEXT_ALPHA:
                case TweenAction.TEXT_COLOR: Require(owner.GetComponent<Text>()); break;
                case TweenAction.CANVAS_COLOR:
                case TweenAction.CANVAS_ALPHA:
                    var image = owner.GetComponent<Image>();
                    Require(image != null ? (Component)image : owner.GetComponent<RawImage>());
                    break;
            }
        }

        internal LTDescr Require(Component component)
        {
            _required = component;
            _requiresComponent = true;
            return this;
        }

        private void ReleaseBinding()
        {
            if (_scope != null) _scope.Detach(this);
            _scope = null;
            OwnerKey = null;
            _required = null;
            _requiresComponent = false;
        }

        /// <summary>Transfer lifetime to a view or pooled object. Optional keys also replace matching Nova groups.</summary>
        public LTDescr Bind(GameObject owner, string key = null)
        {
            if (!toggle) return this;
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (_scope != null) _scope.Detach(this);
            _scope = NTweenScope.Require(owner);
            OwnerKey = key;
            _scope.Attach(this);
            return this;
        }

        internal void Abort(bool invokeCompletion = false)
        {
            if (!toggle) return;
            // Save callbacks before returning this slot to the pool. User code can reuse it immediately.
            var done = _optional.onComplete;
            var doneWithArgument = _optional.onCompleteObject;
            var parameter = _optional.onCompleteParam;
            destroyOnComplete = false;
            LeanTween.removeTween(id & 0xffff, id);
            if (!invokeCompletion) return;
            if (done != null) done();
            else doneWithArgument?.Invoke(parameter);
        }

        public LTDescr Ease(NTweenEase ease) => setEase((LeanTweenType)(int)ease);
        public LTDescr Ease(LeanTweenType ease) => setEase(ease);
        public LTDescr Curve(AnimationCurve curve) => setEase(curve);
        public LTDescr Delay(float seconds) => setDelay(seconds);
        public LTDescr From(float value) => setFrom(value);
        public LTDescr From(Vector3 value) => setFrom(value);
        public LTDescr Repeat(int plays = -1) => setLoopClamp(plays);
        public LTDescr PingPong(int cycles = -1) => setLoopPingPong(cycles);
        public LTDescr Unscaled(bool enabled = true) => setIgnoreTimeScale(enabled);
        public LTDescr OnStart(Action callback) => setOnStart(callback);
        public LTDescr OnUpdate(Action<float> callback) => setOnUpdate(callback);
        public LTDescr OnRatio(Action<float, float> callback) => setOnUpdateRatio(callback);
        public LTDescr OnVector2(Action<Vector2> callback) => setOnUpdateVector2(callback);
        public LTDescr OnVector3(Action<Vector3> callback) => setOnUpdateVector3(callback);
        public LTDescr OnColor(Action<Color> callback) => setOnUpdateColor(callback);
        public LTDescr OnComplete(Action callback) => setOnComplete(callback);
        public LTDescr DestroyOnComplete(bool enabled = true) => setDestroyOnComplete(enabled);
        public LTDescr Orient(bool enabled = true) => setOrientToPath(enabled);
        public LTDescr Orient2D(bool enabled = true) => setOrientToPath2d(enabled);
        public LTDescr Axis(Vector3 axis) => setAxis(axis);
        public LTDescr Point(Vector3 point) => setPoint(point);
        public LTDescr Duration(float seconds) => setTime(seconds);
        public LTDescr Frames(bool enabled = true) => setUseFrames(enabled);
        public LTDescr Manual(bool enabled = true) => setUseManualTime(enabled);
        public LTDescr Recursive(bool enabled = true) => setRecursive(enabled);
        public LTDescr Punch() => setEasePunch();
        public LTDescr Shake() => setEaseShake();
        public LTDescr Spring() => setEaseSpring();
        public LTDescr Speed(float unitsPerSecond) => setSpeed(unitsPerSecond);
        public LTDescr Pause() => pause();
        public LTDescr Resume() => resume();
        public void Cancel(bool invokeCompletion = false) => Abort(invokeCompletion);
    }
}
