using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nova.Framework.UI
{
    /// <summary>常用 UI Transform 与组件辅助方法。</summary>
    public static class UIUtil
    {
        /// <summary>获取组件，缺少时添加到目标 GameObject。抽象组件类型缺失时返回 null。</summary>
        public static T GetOrAddComponent<T>(GameObject target) where T : Component
        {
            if (target == null) return null;

            var component = target.GetComponent<T>();
            if (component != null) return component;
            return CanAddComponentType(typeof(T)) ? target.AddComponent<T>() : null;
        }

        /// <summary>获取组件，缺少时添加到组件所在的 GameObject。</summary>
        public static T GetOrAddComponent<T>(Component target) where T : Component
        {
            return target == null ? null : GetOrAddComponent<T>(target.gameObject);
        }

        /// <summary>按运行时类型获取或添加组件，兼容以 Type 描述组件的调用方。抽象组件类型缺失时返回 null。</summary>
        public static Component GetOrAddComponent(GameObject target, Type componentType)
        {
            if (target == null || !IsComponentType(componentType)) return null;

            var component = target.GetComponent(componentType);
            if (component != null) return component;
            return CanAddComponentType(componentType) ? target.AddComponent(componentType) : null;
        }

        /// <summary>在组件所在对象上按运行时类型获取或添加组件。</summary>
        public static Component GetOrAddComponent(Component target, Type componentType)
        {
            return target == null ? null : GetOrAddComponent(target.gameObject, componentType);
        }

        /// <summary>查找相对路径下的 Transform。路径遵循 <see cref="Transform.Find(string)"/> 语义。</summary>
        public static Transform FindChild(Transform root, string path)
        {
            return root == null || string.IsNullOrEmpty(path) ? null : root.Find(path);
        }

        /// <summary>查找相对路径下直接挂载的组件，找不到时返回 false。</summary>
        public static bool TryGetChildComponent<T>(Transform root, string path, out T component)
            where T : Component
        {
            component = null;
            var child = FindChild(root, path);
            if (child == null) return false;

            component = child.GetComponent<T>();
            return component != null;
        }

        /// <summary>按运行时类型查找相对路径下直接挂载的组件。</summary>
        public static bool TryGetChildComponent(Transform root, string path, Type componentType, out Component component)
        {
            component = null;
            if (!IsComponentType(componentType)) return false;

            var child = FindChild(root, path);
            if (child == null) return false;

            component = child.GetComponent(componentType) as Component;
            return component != null;
        }

        /// <summary>获取相对路径下直接挂载的组件，找不到时返回 null。</summary>
        public static T GetChildComponent<T>(Transform root, string path) where T : Component
        {
            return TryGetChildComponent(root, path, out T component) ? component : null;
        }

        /// <summary>按运行时类型获取相对路径下的组件，找不到时返回 null。</summary>
        public static Component GetChildComponent(Transform root, string path, Type componentType)
        {
            return TryGetChildComponent(root, path, componentType, out Component component) ? component : null;
        }

        /// <summary>获取相对路径下的 GameObject，找不到时返回 null。</summary>
        public static GameObject GetChildGameObject(Transform root, string path)
        {
            var child = FindChild(root, path);
            return child == null ? null : child.gameObject;
        }

        /// <summary>
        /// 修改 RectTransform 的 pivot，同时补偿位置以保持四个世界空间角点不变。
        /// pivot 可以超出 0 到 1 的常用范围，但不能包含 NaN 或无穷值。
        /// </summary>
        public static bool SetPivot(RectTransform rectTransform, Vector2 pivot)
        {
            if (rectTransform == null || !IsFinite(pivot.x) || !IsFinite(pivot.y)) return false;

            var corners = new Vector3[4];
            rectTransform.GetWorldCorners(corners);
            var firstCorner = corners[0];

            rectTransform.pivot = pivot;
            rectTransform.GetWorldCorners(corners);
            rectTransform.position += firstCorner - corners[0];
            return true;
        }

        /// <summary>以两个数值坐标修改 pivot，并保持世界空间角点不变。</summary>
        public static bool SetPivot(RectTransform rectTransform, float pivotX, float pivotY)
        {
            return SetPivot(rectTransform, new Vector2(pivotX, pivotY));
        }

        /// <summary>
        /// 设置物体及其所有后代的 layer，包括非激活节点。
        /// Unity layer 索引范围为 0 到 31，参数越界时不作修改并返回 false。
        /// </summary>
        public static bool SetLayerRecursively(GameObject root, int layer)
        {
            if (root == null || layer < 0 || layer > 31) return false;

            var pending = new Stack<Transform>();
            pending.Push(root.transform);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                current.gameObject.layer = layer;
                for (var index = 0; index < current.childCount; index++)
                {
                    pending.Push(current.GetChild(index));
                }
            }

            return true;
        }

        /// <summary>递归设置目标对象及其所有子节点的层。</summary>
        public static bool SetLayer(GameObject root, int layer)
        {
            return SetLayerRecursively(root, layer);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static bool IsComponentType(Type componentType)
        {
            return componentType != null && !componentType.ContainsGenericParameters && typeof(Component).IsAssignableFrom(componentType);
        }

        private static bool CanAddComponentType(Type componentType)
        {
            return IsComponentType(componentType) && !componentType.IsAbstract && !componentType.ContainsGenericParameters;
        }
    }
}
