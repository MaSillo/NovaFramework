#if UNITY_2021_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nova.Framework.UI
{
    /// <summary>
    /// 可复用滚动列表项绑定器。
    ///
    /// Bind 按名称顺序复制引用，并记录本次绑定的业务数据。
    /// Deliver 通过 Delivered 事件向订阅者传递事件名和当前列表项。
    /// Clear 清空名称、引用、Data 和 FloatData，保留事件订阅。
    /// 若回调只适用于本次绑定，请在复用前退订。销毁组件时会清空全部订阅。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    public sealed class UIScrollItem : MonoBehaviour
    {
        [SerializeField, HideInInspector]
        private List<string> _names = new List<string>();

        [SerializeField, HideInInspector]
        private UnityEngine.Object[] _references = Array.Empty<UnityEngine.Object>();

        /// <summary>业务数据，可由 VirtualList 或业务模块写入。</summary>
        public object Data { get; private set; }

        /// <summary>列表项的浮点扩展数据，调用 Clear 时重置为零。</summary>
        public float FloatData { get; set; }

        /// <summary>事件名、列表项实例。</summary>
        public event Action<string, UIScrollItem> Delivered;

        public RectTransform RectTransform { get; private set; }

        public int Length => _references?.Length ?? 0;

        public IReadOnlyList<string> Names => _names;

        private void Awake() => EnsureRectTransform();

        private void OnEnable() => EnsureRectTransform();

        /// <summary>
        /// 按顺序绑定列表项的名称和引用。references 和 names 的相同位置应一一对应。
        /// </summary>
        public void Bind(IReadOnlyList<string> names, IReadOnlyList<UnityEngine.Object> references, object data = null)
        {
            EnsureRectTransform();

            _names.Clear();
            if (names != null)
            {
                for (var i = 0; i < names.Count; i++)
                    _names.Add(names[i] ?? string.Empty);
            }

            _references = references == null
                ? Array.Empty<UnityEngine.Object>()
                : new List<UnityEngine.Object>(references).ToArray();

            Data = data;
        }

        /// <summary>清理复用项状态，不销毁节点。</summary>
        public void Clear()
        {
            _names.Clear();
            _references = Array.Empty<UnityEngine.Object>();
            Data = null;
            FloatData = 0f;
        }

        /// <summary>按名称取绑定引用，名称不存在返回 null。</summary>
        public UnityEngine.Object Get(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var index = _names.IndexOf(name);
            return index < 0 ? null : Get(index + 1);
        }

        /// <summary>
        /// 索引从 1 开始，Get(1) 对应第一个引用。越界时返回 null。
        /// </summary>
        public UnityEngine.Object Get(int oneBasedIndex)
        {
            var index = oneBasedIndex - 1;
            if (_references == null || index < 0 || index >= _references.Length)
                return null;
            return _references[index];
        }

        /// <summary>向列表控制器派发一个项内事件。</summary>
        public void Deliver(string eventName)
        {
            if (string.IsNullOrEmpty(eventName)) return;
            Delivered?.Invoke(eventName, this);
        }

        private void EnsureRectTransform()
        {
            if (RectTransform == null) RectTransform = GetComponent<RectTransform>();
        }

        private void OnDestroy() => Delivered = null;
    }
}
#endif
