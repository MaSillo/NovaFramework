using System;
using System.Collections.Generic;
using Nova.Core.Logging;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>
    /// UI 根节点。四层 Canvas 容器，提供层与层内偏移。
    /// 框架统一创建各层 Canvas，业务窗口直接挂到对应层。
    /// </summary>
    public sealed class UIRoot : MonoBehaviour
    {
        private static UIRoot _instance;

        public static UIRoot Instance
        {
            get
            {
                if (_instance != null) return _instance;

                // 先找场景里已存在的 UIRoot。
                //
                // 为什么必须查：
                // _instance 是静态字段，域重载会把它清空，但**不会清掉场景里的对象**。
                // 于是「场景里已有一个 UIRoot + 静态字段为 null」这一组合非常常见
                // （进出 Play、Editor 里跑过 UI 自测、场景保存过 UI 根节点）。
                // 此时直接 new 就会叠出第二套四层 Canvas，表现为：
                //   - UI 重影
                //   - 下层的按钮点不到（射线被上层新 Canvas 挡住）
                //   - Canvas / GraphicRaycaster 内存翻倍
                //
                // 实测代价：本工程场景里曾累计堆积约 50 组重复 [UIRoot]。
                _instance = FindObjectOfType<UIRoot>();

                if (_instance != null)
                {
                    // 复用旧根：Build 内部会补齐缺失的层，不会重复创建。
                    _instance.Build();
                    return _instance;
                }

                _instance = Create();
                return _instance;
            }
        }

        private readonly Dictionary<UILayer, Transform> _layers = new();

        [Header("UI 渲染配置")]
        [SerializeField] private RenderMode _renderMode = RenderMode.ScreenSpaceOverlay;
        [SerializeField] private Camera _uiCamera;
        [SerializeField, Min(0.01f)] private float _planeDistance = 100f;
        [SerializeField] private bool _overrideCameraDepth;
        [SerializeField] private float _cameraDepth;

        public RenderMode CanvasRenderMode => _renderMode;
        public Camera UICamera => _uiCamera != null ? _uiCamera : FindUICamera();

        public bool IsInitialized { get; private set; }

        public static void Initialize()
        {
            _ = Instance;
        }

        private static UIRoot Create()
        {
            var go = new GameObject("[UIRoot]");
            if (Application.isPlaying) DontDestroyOnLoad(go);
            var root = go.AddComponent<UIRoot>();
            root.Build();
            return root;
        }

        private void Build()
        {
            EnsureEventSystem();
            var layers = (UILayer[])Enum.GetValues(typeof(UILayer));
            if (IsInitialized && _layers.Count == layers.Length)
            {
                var allLayersReady = true;
                foreach (var layer in layers)
                {
                    if (_layers.TryGetValue(layer, out var existingLayer) && existingLayer != null) continue;
                    allLayersReady = false;
                    break;
                }

                if (allLayersReady) return;
            }

            foreach (UILayer layer in layers)
            {
                // 复用已存在的层节点。
                //
                // 复用场景里的旧 UIRoot 时，它的 Layer_* 子节点还在，
                // 如果这里无条件 new，会在同一个根下再挂一套同名的层，
                // 结果和「两个 UIRoot」一样糟——同一个 Canvas 下叠两个 GraphicRaycaster。
                var existing = transform.Find("Layer_" + layer);

                if (existing != null)
                {
                    _layers[layer] = existing;
                    var existingCanvas = existing.GetComponent<Canvas>();
                    if (existingCanvas == null) existingCanvas = existing.gameObject.AddComponent<Canvas>();
                    ConfigureCanvas(existingCanvas);
                    EnsureLayerComponents(existing.gameObject);
                    continue;
                }

                var layerGo = new GameObject($"Layer_{layer}");
                layerGo.transform.SetParent(transform, false);

                var canvas = layerGo.AddComponent<Canvas>();
                canvas.sortingOrder = (int)layer;
                ConfigureCanvas(canvas);

                var scaler = layerGo.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1080f, 1920f);
                // 默认竖屏设计基准是 1080x1920。按高度缩放时，
                // 横屏也会保留完整的竖向交互区，宽度在两侧自然扩展。
                scaler.matchWidthOrHeight = 1f;

                layerGo.AddComponent<GraphicRaycaster>();
                _layers[layer] = layerGo.transform;
            }

            IsInitialized = true;
            NovaLog.Info(LogChannel.Ui, "ui.root.built",
                new[] { new LogField("layers", _layers.Count) });
        }

        /// <summary>对已存在与新建 Canvas 应用同一套 UI 渲染模式和相机参数。</summary>
        public void ConfigureCanvas(Canvas canvas)
        {
            if (canvas == null) return;

            var camera = UICamera;
            var mode = _renderMode;
            if (mode == RenderMode.ScreenSpaceCamera && camera == null)
            {
                NovaLog.Warn(LogChannel.Ui, "ui.root.camera_missing",
                    new[] { new LogField("renderMode", mode.ToString()) });
                mode = RenderMode.ScreenSpaceOverlay;
            }

            canvas.renderMode = mode;
            canvas.worldCamera = mode == RenderMode.ScreenSpaceOverlay ? null : camera;
            canvas.planeDistance = _planeDistance;

            if (camera != null && _overrideCameraDepth)
                camera.depth = _cameraDepth;
        }

        /// <summary>运行时切换 UI 渲染配置，并立即更新已创建的层 Canvas。</summary>
        public void ConfigureRendering(RenderMode renderMode, Camera camera = null,
            float planeDistance = 100f, float? cameraDepth = null)
        {
            _renderMode = renderMode;
            _uiCamera = camera;
            _planeDistance = Mathf.Max(0.01f, planeDistance);
            _overrideCameraDepth = cameraDepth.HasValue;
            if (cameraDepth.HasValue) _cameraDepth = cameraDepth.Value;

            foreach (var layer in _layers.Values)
            {
                var canvas = layer != null ? layer.GetComponent<Canvas>() : null;
                ConfigureCanvas(canvas);
            }
        }

        private Camera FindUICamera()
        {
            var cameraTransform = transform.Find("UICamera");
            if (cameraTransform != null) _uiCamera = cameraTransform.GetComponent<Camera>();
            return _uiCamera;
        }

        private static void EnsureLayerComponents(GameObject layerGo)
        {
            var scaler = layerGo.GetComponent<CanvasScaler>();
            if (scaler == null)
            {
                scaler = layerGo.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1080f, 1920f);
                scaler.matchWidthOrHeight = 1f;
            }

            if (layerGo.GetComponent<GraphicRaycaster>() == null)
                layerGo.AddComponent<GraphicRaycaster>();
        }

        private void OnValidate()
        {
            if (!IsInitialized) return;
            foreach (var layer in _layers.Values)
            {
                var canvas = layer != null ? layer.GetComponent<Canvas>() : null;
                ConfigureCanvas(canvas);
            }
        }

        /// <summary>创建旧输入系统的事件系统，确保框架代码创建的 Button 可交互。</summary>
        private void EnsureEventSystem()
        {
            var eventSystem = FindObjectOfType<EventSystem>();
            if (eventSystem == null)
            {
                eventSystem = gameObject.AddComponent<EventSystem>();
                NovaLog.Info(LogChannel.Ui, "ui.event_system.created");
            }

            if (!eventSystem.enabled) eventSystem.enabled = true;

            // Preserve an existing input module (including Input System UI modules).
            // Scenes that contain an EventSystem without a module still need a UGUI fallback.
            var inputModule = eventSystem.GetComponent<BaseInputModule>();
            if (inputModule == null)
            {
                inputModule = eventSystem.gameObject.AddComponent<StandaloneInputModule>();
                NovaLog.Info(LogChannel.Ui, "ui.input_module.created",
                    new[] { new LogField("inputModule", nameof(StandaloneInputModule)) });
            }
            else if (!inputModule.enabled)
            {
                inputModule.enabled = true;
            }
        }
        /// <summary>取某层的父节点。UIWindowBase 挂载时使用。</summary>
        public Transform GetLayer(UILayer layer)
        {
            if (_layers.TryGetValue(layer, out var t)) return t;
            throw new InvalidOperationException($"UI layer '{layer}' not built");
        }
    }
}

