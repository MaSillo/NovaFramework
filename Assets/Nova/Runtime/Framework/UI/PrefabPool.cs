using System;
using System.Collections.Generic;
using Nova.Core.Logging;
using UnityEngine;

namespace Nova.Framework.UI
{
    /// <summary>
    /// GameObject 对象池。
    ///
    /// 与 Core 层的通用 ObjectPool 分工不同：
    /// - ObjectPool（Core）：池化普通 C# 对象，无 Unity 依赖
    /// - PrefabPool（UI）：池化 GameObject，处理父子关系、激活状态、场景销毁
    /// </summary>
    public sealed class PrefabPool : MonoBehaviour
    {
        private GameObject _template;
        private Transform _parent;
        private Transform _poolRoot;

        private readonly Stack<GameObject> _idle = new Stack<GameObject>();
        private readonly HashSet<GameObject> _inUse = new HashSet<GameObject>();

        /// <summary>池容量上限，超出直接销毁。</summary>
        public int MaxSize { get; set; } = 64;

        public int IdleCount => _idle.Count;

        public int InUseCount => _inUse.Count;

        public int TotalCount => _idle.Count + _inUse.Count;

        public static PrefabPool Create(Transform parent, GameObject template, string poolName = null)
        {
            var root = new GameObject(poolName ?? (template != null ? template.name + "_Pool" : "PrefabPool"));
            // Add the component while the new root is active in the scene. Unity
            // only guarantees OnDestroy for behaviours on objects that have been
            // active, while this pool root is intentionally inactive afterwards.
            var pool = root.AddComponent<PrefabPool>();
            pool._template = template;
            pool._parent = parent;
            pool._poolRoot = root.transform;

            root.transform.SetParent(parent, false);
            root.SetActive(false); // 池根关闭，减少激活开销

            return pool;
        }

        /// <summary>从池里取一个（没有则实例化）。</summary>
        public GameObject Rent(Transform attachTo = null)
        {
            GameObject go;

            if (_idle.Count > 0)
            {
                go = _idle.Pop();
            }
            else
            {
                if (_template == null)
                {
                    NovaLog.Error(LogChannel.Ui, "prefab_pool.no_template");
                    return null;
                }

                go = Instantiate(_template);
            }

            var targetParent = attachTo != null ? attachTo : (_parent != null ? _parent : transform);
            go.transform.SetParent(targetParent, false);
            go.SetActive(true);

            _inUse.Add(go);
            return go;
        }

        /// <summary>归还。</summary>
        public void Return(GameObject go)
        {
            if (go == null) return;

            if (!_inUse.Remove(go))
            {
                NovaLog.Warn(LogChannel.Ui, "prefab_pool.not_from_pool",
                    new[] { new LogField("name", go.name) });
                return;
            }

            go.SetActive(false);
            go.transform.SetParent(_poolRoot, false);

            if (_idle.Count >= MaxSize)
            {
                Destroy(go);
                return;
            }

            _idle.Push(go);
        }

        /// <summary>全部归还（如列表刷新前）。</summary>
        public void ReturnAll()
        {
            if (_inUse.Count == 0) return;

            var copy = new List<GameObject>(_inUse);

            foreach (var go in copy) Return(go);
        }

        public void Clear()
        {
            foreach (var go in _inUse)
                if (go != null) Destroy(go);

            _inUse.Clear();

            while (_idle.Count > 0)
            {
                var go = _idle.Pop();
                if (go != null) Destroy(go);
            }
        }

        public string Describe() => $"total={TotalCount} idle={IdleCount} inUse={InUseCount} max={MaxSize}";

        private void OnDestroy() => Clear();
    }
}
