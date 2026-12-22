using System;
using System.Collections.Generic;
using Nova.Components.Lean;
using UnityEngine;

namespace Nova.Components
{
    /// <summary>One lifetime per owner. Groups tick here, pooled descriptors tick in LeanTween.</summary>
    [AddComponentMenu(""), DisallowMultipleComponent]
    internal sealed class NTweenScope : MonoBehaviour
    {
        private readonly List<NTweenGroup> _active = new List<NTweenGroup>();
        private readonly List<NTweenGroup> _frame = new List<NTweenGroup>();
        private readonly List<LTDescr> _native = new List<LTDescr>();

        internal int Count => _active.Count + _native.Count;

        internal static NTweenScope Require(GameObject owner)
        {
            if (owner.TryGetComponent<NTweenScope>(out var scope)) return scope;
            scope = owner.AddComponent<NTweenScope>();
            scope.hideFlags = HideFlags.HideInInspector | HideFlags.DontSave;
            return scope;
        }

        internal bool Cancel(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            for (int i = 0; i < _active.Count; i++)
            {
                if (_active[i].Key != key) continue;
                _active[i].Cancel();
                return true;
            }
            for (int i = 0; i < _native.Count; i++)
            {
                if (_native[i].OwnerKey != key) continue;
                _native[i].Abort();
                return true;
            }
            return false;
        }

        internal void Attach(NTweenGroup group)
        {
            Cancel(group.Key);
            _active.Add(group);
            enabled = true;
        }

        internal void Attach(LTDescr tween)
        {
            Cancel(tween.OwnerKey);
            _native.Add(tween);
            enabled = true;
        }

        internal void Detach(NTweenGroup group)
        {
            _active.Remove(group);
            if (Count == 0 && enabled) enabled = false;
        }

        internal void Detach(LTDescr tween)
        {
            _native.Remove(tween);
            if (Count == 0 && enabled) enabled = false;
        }

        internal void CancelAll()
        {
            if (Count == 0) return;
            // Detaching mutates both lists. An id includes the pool generation, so a slot recycled
            // or transferred to a different owner during cleanup cannot cancel its replacement.
            var groups = _active.ToArray();
            var ids = _native.Count == 0 ? Array.Empty<int>() : new int[_native.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = _native[i].id;
            foreach (var group in groups) group.Cancel();
            foreach (int id in ids)
            {
                var tween = LeanTween.FindLive(id);
                if (tween != null && _native.Contains(tween)) tween.Abort();
            }
        }

        private void OnDisable() => CancelAll();

        private void Update()
        {
            if (_active.Count == 0) return;
            // Callbacks can cancel siblings or start a replacement. New groups tick on the next Update.
            _frame.AddRange(_active);
            for (int i = 0; i < _frame.Count; i++)
            {
                var group = _frame[i];
                try { group.Tick(); }
                catch (Exception exception)
                {
                    group.Cancel();
                    Debug.LogException(exception, this);
                }
            }
            _frame.Clear();
        }
    }
}
