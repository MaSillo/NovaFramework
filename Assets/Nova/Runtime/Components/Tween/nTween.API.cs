using UnityEngine;

namespace Nova.Components
{
    /// <summary>
    /// Starts fluent tween groups and single animations. Disabling or destroying a GameObject
    /// cancels both groups and individual animations bound to that owner.
    /// </summary>
    public sealed partial class nTween
    {
        public static NTweenGroup Group(GameObject owner, string key = null) =>
            new NTweenGroup(owner, key);

        public static bool Cancel(GameObject owner, string key)
        {
            if (owner == null || string.IsNullOrEmpty(key) ||
                !owner.TryGetComponent<NTweenScope>(out var scope)) return false;
            return scope.Cancel(key);
        }

        public static void CancelAll(GameObject owner)
        {
            if (owner != null && owner.TryGetComponent<NTweenScope>(out var scope))
                scope.CancelAll();
        }

        public static int ActiveCount(GameObject owner) =>
            owner != null && owner.TryGetComponent<NTweenScope>(out var scope) ? scope.Count : 0;

        /// <summary>Stops animation on an entire UI hierarchy when hiding or disposing a cached window.</summary>
        public static void CancelHierarchy(GameObject root)
        {
            if (root == null) return;
            var scopes = root.GetComponentsInChildren<NTweenScope>(true);
            foreach (var scope in scopes)
                if (scope != null) scope.CancelAll();
        }
    }
}
