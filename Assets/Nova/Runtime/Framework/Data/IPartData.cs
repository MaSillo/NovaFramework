using System;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace Nova.Framework.Data
{
    /// <summary>数据重置范围。数值越大越彻底，Reset(upTo) 会清空所有 Policy ≤ upTo 的 Part。</summary>
    public enum ResetPolicy
    {
        /// <summary>仅场景级临时数据。</summary>
        Scene = 0,

        /// <summary>增量同步，保留本地数据（重连）。</summary>
        Incremental = 1,

        /// <summary>全量重置（切账号、切服）。</summary>
        Full = 2,
    }

    /// <summary>
    /// 数据分片契约。使用 Part 特性声明分片，由 PlayerStore 按需加载。
    /// 业务分片通过 IPlayerPartRegistry 显式注册。
    /// </summary>
    public interface IPartData
    {
        /// <summary>分片唯一键（[Part("hero")] 里的值）。</summary>
        string PartKey { get; }

        bool IsLoaded { get; }

        /// <summary>重置策略，决定哪些事件会清空它。</summary>
        ResetPolicy ResetPolicy { get; }

        UniTask LoadAsync(CancellationToken ct);

        void Clear();
    }

    /// <summary>声明分片键。默认启动流程仅扫描 PlayerStore 所在程序集。</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class PartAttribute : Attribute
    {
        public PartAttribute(string key) => Key = key;

        public string Key { get; }
    }
}
