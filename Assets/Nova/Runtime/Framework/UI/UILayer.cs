using System;
using UnityEngine;

namespace Nova.Framework.UI
{
    /// <summary>
    /// 四层 UI 渲染顺序。枚举值标识层级，窗口排序值由 UILayerConfig 计算。
    /// </summary>
    public enum UILayer
    {
        /// <summary>场景层：3D 场景、主城、战斗。</summary>
        Scene = 0,

        /// <summary>场景 UI 层：大厅、顶部栏、底部栏。</summary>
        SceneUI = 70,

        /// <summary>模块层：业务窗口默认层。</summary>
        Module = 140,

        /// <summary>顶层：Loading、系统级浮层。</summary>
        Top = 210,
    }

    public static class UILayerConfig
    {
        /// <summary>每层预留的主窗口排序槽数。</summary>
        public const int MaxWindowsPerLayer = 50;

        /// <summary>每个主窗口槽预留的排序间隔数，包含主窗口基准位置。</summary>
        public const int AttachedSlotsPerWindow = 5;

        /// <summary>相邻 Canvas 或 SortingGroup 的排序步长。</summary>
        public const int OrderInterval = 30;

        /// <summary>主窗口排序槽宽度，等于附属槽数 × 排序步长。</summary>
        public const int WindowOrderStride = AttachedSlotsPerWindow * OrderInterval;

        /// <summary>单层预留区间宽度。每个主窗口槽占一个 WindowOrderStride。</summary>
        public const int LayerOrderRange = MaxWindowsPerLayer * WindowOrderStride;

        /// <summary>Unity Canvas 和 SortingGroup 实际保存为 signed short 的安全排序范围。</summary>
        public const int MinNativeSortingOrder = short.MinValue;
        public const int MaxNativeSortingOrder = short.MaxValue;

        /// <summary>
        /// 窗口 Canvas 必须高于 UIRoot 的固定父 Canvas（0/70/140/210）。
        /// 窗口的逻辑排序值由 UIManager 映射到该范围及以上。
        /// </summary>
        public const int MinWindowNativeSortingOrder = (int)UILayer.Top + 1;

        /// <summary>隐藏位置。显示/隐藏靠位置偏移，不靠 SetActive。</summary>
        public static readonly Vector2 HidePosition = new(100000f, 100000f);

        /// <summary>被全屏窗口临时压制时使用的位置。</summary>
        public static readonly Vector2 FullScreenHidePosition = new(150000f, 100000f);

        public static readonly Vector2 ShowPosition = Vector2.zero;

        /// <summary>返回稳定的层级序号。枚举原值继续保留以兼容已序列化配置。</summary>
        public static int LayerRank(UILayer layer)
        {
            switch (layer)
            {
                case UILayer.Scene: return 0;
                case UILayer.SceneUI: return 1;
                case UILayer.Module: return 2;
                case UILayer.Top: return 3;
                default: throw new ArgumentOutOfRangeException(nameof(layer), layer, "未知的 UI 层级。");
            }
        }

        /// <summary>该层第一个窗口的排序基准。首层从一个排序步长开始，各层相隔一个预留区间。</summary>
        public static int Start(UILayer layer) => OrderInterval + LayerRank(layer) * LayerOrderRange;

        /// <summary>
        /// 层内主窗口序号 → 预留排序槽。每层预留 50 个主窗口槽，每槽宽 5×30。
        /// 超出预留数量的窗口由 UIManager 根据当前层末尾动态顺延，防止与后续层级碰撞。
        /// </summary>
        public static int SortingOrder(UILayer layer, int indexInLayer)
        {
            var index = Math.Max(0, Math.Min(indexInLayer, MaxWindowsPerLayer - 1));
            return Start(layer) + index * WindowOrderStride;
        }

        /// <summary>父窗口内附属项排序。默认每个主窗口预留四个 30 点附属间隔。</summary>
        public static int AttachedSortingOrder(int parentOrder, int childIndex)
        {
            var offset = Math.Max(0, childIndex) + 1;
            return parentOrder + offset * OrderInterval;
        }

        public static bool IsValidLayer(int value)
            => value == (int)UILayer.Scene
            || value == (int)UILayer.SceneUI
            || value == (int)UILayer.Module
            || value == (int)UILayer.Top;
    }

    /// <summary>
    /// 期望状态。只表达“管理者想不想让它开”，与实际可见性、实例存在性是三件事。
    /// </summary>
    public enum WindowDesire
    {
        Close = 0,
        Open = 2,
    }

    public enum UIWindowState
    {
        None = 0,
        Loading = 1,
        Loaded = 2,
        Ready = 3,
        Shown = 4,
        Hidden = 5,
        Disposing = 6,
        Disposed = 7,
    }

    public enum OpenResult
    {
        Ok = 0,
        NotFound = 1,
        Canceled = 2,
        Failed = 3,
    }

    [System.AttributeUsage(System.AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class UIWindowAttribute : System.Attribute
    {
        public UIWindowAttribute(string moduleName) => ModuleName = moduleName;

        /// <summary>模块键，形如 ui_hero_main。</summary>
        public string ModuleName { get; }
    }

    /// <summary>打开参数。禁止用可变全局传参。</summary>
    public sealed class OpenArgs
    {
        public static readonly OpenArgs Empty = new();

        public object Payload { get; set; }

        /// <summary>不进入缓存与栈，仅作为附属窗口。</summary>
        public bool Attached { get; set; }

        /// <summary>附属窗口的主窗口名称，用于继承主窗口附近的排序。</summary>
        public string ParentModule { get; set; }
    }
}
