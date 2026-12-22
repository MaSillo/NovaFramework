// LeanTween 2.50 (f387a18039f1eae62ab3e0a706c3e1002a4dcb22). See ThirdPartyNotices/LeanTween-LICENSE.txt.
// Nova changes: stable sequence handles, descriptor generation checks and pre-playback timeline editing.
using System;
using UnityEngine;

namespace Nova.Components.Lean
{
    /// <summary>
    /// Schedule live LeanTween descriptors in their creation frame. Append advances the cursor.
    /// Insert schedules a member at the cursor without advancing it. Each method returns the root
    /// so that both chained calls and repeated calls on the original variable affect one sequence.
    /// </summary>
    public class LTSeq
    {
        // Keep the native traversal fields. The final cursor is private to this chain, so a
        // different sequence can never claim the cursor when its tween is null.
        public LTSeq previous;
        public LTSeq current;
        public LTDescr tween;
        public float totalDelay;
        public float timeScale;
        public uint counter;
        public bool toggle;
        internal int capturedId;

        private uint _id;
        private int _createdFrame;
        private bool _cancelled;
        private GameObject _owner;

        public int id => (int)(_id | counter << 16);

        private bool IsLive => tween != null && ReferenceEquals(LeanTween.FindLive(capturedId), tween);

        internal bool IsAvailable
        {
            get
            {
                if (toggle) return false;
                if (current == null || _cancelled) return true;
                if (current == this) return Time.frameCount != _createdFrame;
                for (var member = current.previous; member != null; member = member.previous)
                    if (member.IsLive) return false;
                return true;
            }
        }

        public void reset()
        {
            previous = null;
            current = null;
            tween = null;
            capturedId = -1;
            totalDelay = 0f;
            timeScale = 1f;
            toggle = false;
            _owner = null;
            _cancelled = false;
        }

        public void init(uint id, uint global_counter)
        {
            reset();
            _id = id;
            counter = global_counter;
            _createdFrame = Time.frameCount;
            current = this;
        }

        private void CheckBuilding()
        {
            if (_cancelled || current == null || _createdFrame != Time.frameCount)
                throw new InvalidOperationException("Build the sequence in its creation frame before playback.");
            if (!ReferenceEquals(_owner, null) && (_owner == null || !_owner.activeInHierarchy))
                throw new InvalidOperationException("The sequence owner must be active.");
        }

        private static float Seconds(float value)
        {
            if (!(value >= 0f && value < float.PositiveInfinity))
                throw new ArgumentOutOfRangeException(nameof(value), "Expected a finite non-negative duration.");
            return value;
        }

        private static float Duration(LTDescr item)
        {
            int plays = item.loopType == LeanTweenType.once ? 1 : item.loopCount;
            return Seconds(item.time * Mathf.Max(1, plays));
        }

        /// <summary>Transfer existing and future members, including callbacks, to one active owner.</summary>
        public LTSeq Bind(GameObject owner)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (!owner.activeInHierarchy) throw new ArgumentException("Bind to an active GameObject.", nameof(owner));
            CheckBuilding();
            _owner = owner;
            for (var member = current.previous; member != null; member = member.previous)
                if (member.IsLive) member.tween.Bind(owner);
            return this;
        }

        public LTSeq append(float delay)
        {
            CheckBuilding();
            current.totalDelay = Seconds(current.totalDelay + Seconds(delay));
            return this;
        }

        public LTSeq append(Action callback)
        {
            CheckBuilding();
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            return append(LeanTween.delayedCall(0f, callback));
        }

        public LTSeq append(Action<object> callback, object obj)
        {
            CheckBuilding();
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            return append(LeanTween.delayedCall(0f, callback)?.setOnCompleteParam(obj));
        }

        public LTSeq append(GameObject gameObject, Action callback)
        {
            CheckBuilding();
            if (gameObject == null) throw new ArgumentNullException(nameof(gameObject));
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            return append(LeanTween.delayedCall(gameObject, 0f, callback));
        }

        public LTSeq append(GameObject gameObject, Action<object> callback, object obj)
        {
            CheckBuilding();
            if (gameObject == null) throw new ArgumentNullException(nameof(gameObject));
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            return append(LeanTween.delayedCall(gameObject, 0f, callback)?.setOnCompleteParam(obj));
        }

        public LTSeq append(LTDescr tween) => Add(tween, true);
        public LTSeq insert(LTDescr tween) => Add(tween, false);

        private LTSeq Add(LTDescr item, bool advance)
        {
            CheckBuilding();
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (!ReferenceEquals(LeanTween.FindLive(item.id), item) || item.passed != 0f)
                throw new InvalidOperationException("Append a live descriptor before it starts.");
            for (var member = current.previous; member != null; member = member.previous)
                if (member.IsLive && member.tween == item)
                    throw new ArgumentException("A descriptor can only be scheduled once.", nameof(item));

            float start = current.totalDelay;
            float finish = Seconds(start + Duration(item));
            if (_owner != null) item.Bind(_owner);
            current.tween = item.setDelay(start);
            current.capturedId = item.id;
            current = new LTSeq { previous = current, totalDelay = advance ? finish : start };
            return this;
        }

        private float CheckTimeline(float scale)
        {
            CheckBuilding();
            float end = current.totalDelay;
            Seconds(end * scale);
            for (var member = current.previous; member != null; member = member.previous)
            {
                var item = member.tween;
                if (!member.IsLive || item.passed != 0f || item.delay != member.totalDelay)
                    throw new InvalidOperationException("Only edit a complete, unplayed sequence.");
                if (item.speed >= 0f || item.type == TweenAction.FOLLOW ||
                    (item.loopType != LeanTweenType.once && item.loopCount <= 0))
                    throw new InvalidOperationException("Timeline edits require fixed, finite durations.");
                float finish = Seconds(item.delay + Duration(item));
                Seconds(finish * scale);
                end = Mathf.Max(end, finish);
            }
            return end;
        }

        /// <summary>Scale all existing times before playback. Future appended durations stay in seconds.</summary>
        public LTSeq setScale(float timeScale)
        {
            CheckTimeline(Seconds(timeScale));
            this.timeScale = timeScale;
            current.totalDelay *= timeScale;
            for (var member = current.previous; member != null; member = member.previous)
            {
                member.totalDelay *= timeScale;
                member.tween.setDelay(member.totalDelay);
                if (member.tween.time > 0f) member.tween.setTime(member.tween.time * timeScale);
            }
            return this;
        }

        /// <summary>
        /// Mirror scheduled intervals, gaps and callbacks around the timeline midpoint.
        /// Members keep their own direction, endpoints and easing. Use a single clock and
        /// finite durations, and call before the sequence's first update.
        /// </summary>
        public LTSeq reverse()
        {
            float end = CheckTimeline(1f);
            for (var member = current.previous; member != null; member = member.previous)
            {
                member.totalDelay = Mathf.Max(0f, end - (member.totalDelay + Duration(member.tween)));
                member.tween.setDelay(member.totalDelay);
            }
            current.totalDelay = end;
            return this;
        }

        internal void CancelMembers(bool callOnComplete = false)
        {
            if (_cancelled || current == null) return;
            _cancelled = true;
            toggle = true;
            try
            {
                // Callbacks may start replacements in the slots that have just been returned.
                // Always recheck the captured ID immediately before touching the next member.
                for (var member = current.previous; member != null; member = member.previous)
                    if (member.IsLive) member.tween.Abort(callOnComplete);
            }
            finally
            {
                toggle = false;
                _owner = null;
            }
        }

        public LTSeq Append(float delay) => append(delay);
        public LTSeq Append(LTDescr tween) => append(tween);
        public LTSeq Append(Action callback) => append(callback);
        public LTSeq Append(Action<object> callback, object obj) => append(callback, obj);
        public LTSeq Append(GameObject owner, Action callback) => append(owner, callback);
        public LTSeq Append(GameObject owner, Action<object> callback, object obj) => append(owner, callback, obj);
        public LTSeq Insert(LTDescr tween) => insert(tween);
        public LTSeq Reverse() => reverse();
        public LTSeq Scale(float factor) => setScale(factor);
        public void Cancel(bool callOnComplete = false) => CancelMembers(callOnComplete);
    }
}
