using System;
using System.Collections.Generic;
using Nova.Core.Logging;

namespace Nova.Core.Pooling
{
    public interface IObjectPool<T> where T : class
    {
        T Get();
        void Release(T item);
        int CountInactive { get; }
        void Clear();
    }

    /// <summary>
    /// 通用对象池。用于事件快照列表、UI 列表项、临时缓冲等高频分配场景。
    /// 回池校验：重复归还直接报错，避免同一个对象被两个持有者共享。
    /// </summary>
    public sealed class ObjectPool<T> : IObjectPool<T> where T : class
    {
        private readonly Stack<T> _inactive = new();
        private readonly HashSet<T> _inPool = new(ReferenceEqualityComparer<T>.Instance);
        private readonly Func<T> _create;
        private readonly Action<T> _onGet;
        private readonly Action<T> _onRelease;
        private readonly int _maxSize;

        public ObjectPool(Func<T> create, Action<T> onGet = null, Action<T> onRelease = null, int maxSize = 256)
        {
            _create = create ?? throw new ArgumentNullException(nameof(create));
            _onGet = onGet;
            _onRelease = onRelease;
            _maxSize = maxSize;
        }

        public int CountInactive => _inactive.Count;

        public T Get()
        {
            T item;
            if (_inactive.Count > 0)
            {
                item = _inactive.Pop();
                _inPool.Remove(item);
            }
            else
            {
                item = _create();
            }

            _onGet?.Invoke(item);
            return item;
        }

        public void Release(T item)
        {
            if (item == null) return;

            if (_inPool.Contains(item))
            {
                NovaLog.SafeError(LogChannel.Core, "pool.double_release",
                    ("type", typeof(T).Name));
                return;
            }

            _onRelease?.Invoke(item);

            if (_inactive.Count >= _maxSize) return;

            _inPool.Add(item);
            _inactive.Push(item);
        }

        public void Clear()
        {
            _inactive.Clear();
            _inPool.Clear();
        }

        private sealed class ReferenceEqualityComparer<TRef> : IEqualityComparer<TRef> where TRef : class
        {
            public static readonly ReferenceEqualityComparer<TRef> Instance = new();
            public bool Equals(TRef x, TRef y) => ReferenceEquals(x, y);
            public int GetHashCode(TRef obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }
}