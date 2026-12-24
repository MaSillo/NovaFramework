using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Diagnostics;

namespace Nova.Framework.Data
{
    /// <summary>
    /// 数据分片基类。子类只需实现「怎么加载」和「怎么清空」，
    /// 懒加载、脏标记、重置策略由基类统一处理。
    ///
    /// 在实现类上标记 [Part("key")]，应用通过 IPlayerPartRegistry 注册。
    /// </summary>
    public abstract class PartDataBase : IPartData
    {
        private IPlayerStore _owner;
        private bool _loaded;

        public string PartKey { get; private set; } = string.Empty;

        public bool IsLoaded => _loaded;

        /// <summary>未声明时默认 Full（稳妥优先：宁可多清，不要漏清）。</summary>
        public virtual ResetPolicy ResetPolicy => ResetPolicy.Full;

        internal void Attach(IPlayerStore owner, string key)
        {
            _owner = owner;
            PartKey = key;
        }

        public async UniTask LoadAsync(CancellationToken ct)
        {
            if (_loaded) return;

            using var span = Trace.Begin("data.part.load", PartKey);

            await OnLoadAsync(ct);

            _loaded = true;
            span.AddField("loaded", true);
        }

        /// <summary>子类实现：从服务器/配置装载数据。</summary>
        protected abstract UniTask OnLoadAsync(CancellationToken ct);

        public void Clear()
        {
            if (!_loaded) return;

            OnClear();
            _loaded = false;
        }

        /// <summary>子类实现：清空自身数据。</summary>
        protected abstract void OnClear();

        /// <summary>标记数据已变更，由 PlayerStore 在 Commit 时合并派发。</summary>
        protected void MarkDirty() => _owner?.MarkDirty();
    }
}
