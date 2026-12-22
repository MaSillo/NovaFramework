using System;

namespace Nova.Framework.Events
{
    /// <summary>
    /// 事件契约集中定义。所有事件必须为 readonly struct 并实现 <see cref="IGameEvent"/>。
    /// 禁止字符串事件名；订阅与发布都从这里取类型。
    /// </summary>
    public static class GameEvents
    {
        /// <summary>UIManager 每帧收敛后的一帧快照。</summary>
        public readonly struct UiConverged : IGameEvent
        {
            public readonly int Opened;
            public readonly int Closed;
            public readonly int Visible;
            public readonly int Live;

            public UiConverged(int opened, int closed, int visible, int live)
            {
                Opened = opened;
                Closed = closed;
                Visible = visible;
                Live = live;
            }
        }

        /// <summary>某个窗口已显示。</summary>
        public readonly struct WindowShown : IGameEvent
        {
            public readonly string Module;

            public WindowShown(string module) => Module = module;
        }

        /// <summary>某个窗口已隐藏。</summary>
        public readonly struct WindowHidden : IGameEvent
        {
            public readonly string Module;

            public WindowHidden(string module) => Module = module;
        }

        /// <summary>某个窗口已关闭并销毁。</summary>
        public readonly struct WindowClosed : IGameEvent
        {
            public readonly string Module;

            public WindowClosed(string module) => Module = module;
        }

        /// <summary>数据已提交。一次网络包的多处修改合并成一次事件。</summary>
        public readonly struct DataCommitted : IGameEvent
        {
            public readonly int LoadedParts;
            public readonly int TotalParts;

            public DataCommitted(int loadedParts, int totalParts)
            {
                LoadedParts = loadedParts;
                TotalParts = totalParts;
            }
        }

        /// <summary>数据已重置（重连 / 切服 / 场景销毁）。</summary>
        public readonly struct DataReset : IGameEvent
        {
            public readonly int Policy;
            public readonly int ClearedParts;
            public readonly string Reason;

            public DataReset(int policy, int clearedParts, string reason)
            {
                Policy = policy;
                ClearedParts = clearedParts;
                Reason = reason;
            }
        }

        /// <summary>语言已切换。UI 应据此刷新文本。</summary>
        public readonly struct LangChanged : IGameEvent
        {
            public readonly int Language;
            public readonly int KeyCount;

            public LangChanged(int language, int keyCount)
            {
                Language = language;
                KeyCount = keyCount;
            }
        }
    }
}