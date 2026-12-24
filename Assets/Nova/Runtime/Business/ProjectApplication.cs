using System;
using System.IO;
using Nova.Core.DI;
using Nova.Framework.Events;
using Nova.Framework.Services;
using Nova.Framework.UI;
using Nova.Generated.Config;
using UnityEngine;

namespace Nova.Business
{
    /// <summary>
    /// NovaStartup 的业务入口。由 Nova.Hotfix.HotfixEntry.Run 创建。
    /// 在此装配项目专属模块和窗口，框架程序集无需反向引用业务层。
    /// </summary>
    public sealed class ProjectApplication : INovaApplication
    {
        private IGameScheme _config;

        /// <summary>在数据仓库就绪后，按打表工具生成的清单读取随包配置。</summary>
        public void LoadConfig(IServiceRegistry services)
        {
            if (!GameSchame.Init())
                throw new InvalidDataException("配置初始化失败。请重新打表并检查 Assets/Resources/Nova/ConfigTables。");

            _config = GameSchemeRuntime.Data;
            services.Register<IGameScheme>(_config);
        }

        /// <summary>UI 和通用业务服务已可用。模块会在本方法之后统一初始化并进入。</summary>
        public void Register(IServiceRegistry services, Font font)
        {
            // 先通过 services.Resolve<IPlayerPartRegistry>().Register<项目分片>() 登记分片。
            // 用 services.Resolve<IModuleManager>().Register(模块实例)，由模块初始化时加载分片。
            // 在 services.Resolve<UIManager>() 上注册窗口与互斥关系。font 可以为空。
        }

        /// <summary>默认不打开窗口。设置 GameBootstrap 的 Startup Window 后，按注册名打开首窗。</summary>
        public void Open(IServiceRegistry services, string startupWindow)
        {
            if (string.IsNullOrWhiteSpace(startupWindow)) return;

            var ui = services.Resolve<UIManager>();
            if (!((IWindowCommands)ui).TryOpen(startupWindow) || !ui.IsRequested(startupWindow))
                throw new InvalidOperationException("首窗打开失败，请检查窗口注册名 " + startupWindow);
        }

        public void Dispose()
        {
            if (_config != null && ReferenceEquals(_config, GameSchemeRuntime.Data))
                GameSchame.Clear();
            _config = null;
        }
    }
}
