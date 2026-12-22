using System;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace Nova.Framework.Services
{
    /// <summary>保留原有服务和外部模块的标记写法。扫描器统一读取 Core 基类。</summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Event,
                    AllowMultiple = false, Inherited = false)]
    public sealed class GameApiAttribute : Nova.Core.Contracts.GameApiAttribute
    {
        public GameApiAttribute(string summary) : base(summary) { }

        public new ApiStability Stability
        {
            get => (ApiStability)base.Stability;
            set => base.Stability = (Nova.Core.Contracts.ApiStability)value;
        }
    }

    public enum ApiStability
    {
        Stable = (int)Nova.Core.Contracts.ApiStability.Stable,
        Evolving = (int)Nova.Core.Contracts.ApiStability.Evolving,
        Internal = (int)Nova.Core.Contracts.ApiStability.Internal,
    }

    /// <summary>
    /// 业务模块声明。模块是比窗口更大的单位，通常包含数据、逻辑与一组窗口。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class GameModuleAttribute : Attribute
    {
        public GameModuleAttribute(string name) => Name = name;

        public string Name { get; }

        /// <summary>依赖的其他模块名。启动时按此排序，缺失即报错。</summary>
        public string[] Depends { get; set; } = Array.Empty<string>();

        /// <summary>是否属于热更程序集内容。</summary>
        public bool HotUpdate { get; set; } = true;
    }

    public enum ModuleState
    {
        Created = 0,
        Initialized = 1,
        Entered = 2,
        Disposed = 3,
    }

    public interface IGameModule
    {
        string Name { get; }
        ModuleState State { get; }

        /// <summary>一次性初始化：注册服务、订阅事件、创建数据分片。</summary>
        UniTask InitializeAsync(CancellationToken ct);

        /// <summary>进入：玩家登录后进入该模块的活跃状态。</summary>
        UniTask EnterAsync(CancellationToken ct);

        /// <summary>离开并释放。</summary>
        void Dispose();
    }
}
