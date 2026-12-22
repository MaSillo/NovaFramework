#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using Nova.Framework.Events;
using Nova.Framework.Services;
using Nova.Framework.UI;
using UnityEditor;
using UnityEngine.EventSystems;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 通用 UGUI 组件的最小回归集。
    /// 覆盖输入根节点、滚动项、文本、触摸和滚动动画组件。
    /// </summary>
    public static class UIComponentSelfTest
    {
        private static int _passed;
        private static int _failed;

        [MenuItem("Nova/AI/Self-Test UI Components", false, 220)]
        public static void Run()
        {
            _passed = 0;
            _failed = 0;

            TestUIRootInput();
            TestScrollItem();
            TestLetterSpacing();
            TestLocalizedText();
            TestTouchTrigger();
            TestScrollRectAnimator();

            var summary = $"[UIComponentSelfTest] passed={_passed} failed={_failed}";
            if (_failed > 0) Debug.LogError(summary);
            else Debug.Log(summary);
        }

        private static void TestUIRootInput()
        {
            if (UnityEngine.Object.FindObjectOfType<UIRoot>() != null)
            {
                Check("uiroot.existing_root_has_event_system", UnityEngine.Object.FindObjectOfType<EventSystem>() != null);
                Check("uiroot.existing_root_has_input_module", UnityEngine.Object.FindObjectOfType<StandaloneInputModule>() != null);
                return;
            }

            var root = UIRoot.Instance;
            try
            {
                var systems = UnityEngine.Object.FindObjectsOfType<EventSystem>().Length;
                var modules = UnityEngine.Object.FindObjectsOfType<StandaloneInputModule>().Length;
                Check("uiroot.creates_event_system", systems == 1);
                Check("uiroot.creates_input_module", modules == 1);

                UIRoot.Initialize();
                Check("uiroot.event_system_is_idempotent",
                    UnityEngine.Object.FindObjectsOfType<EventSystem>().Length == systems &&
                    UnityEngine.Object.FindObjectsOfType<StandaloneInputModule>().Length == modules);
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root.gameObject);
            }
        }

        private static void TestScrollItem()
        {
            var root = new GameObject("Nova_UIComponentSelfTest_Item", typeof(RectTransform));
            try
            {
                var childA = new GameObject("A");
                var childB = new GameObject("B");
                childA.transform.SetParent(root.transform);
                childB.transform.SetParent(root.transform);

                var item = root.AddComponent<UIScrollItem>();
                var delivered = string.Empty;
                item.Delivered += (name, sender) => delivered = name + ":" + sender.Data;
                item.Bind(
                    new[] { "title", "icon" },
                    new UnityEngine.Object[] { childA, childB },
                    "row-7");

                Check("scroll.length", item.Length == 2);
                Check("scroll.rect_transform", item.RectTransform != null);
                Check("scroll.name_lookup", item.Get("title") == childA);
                Check("scroll.one_based_lookup", item.Get(2) == childB);
                Check("scroll.invalid_lookup", item.Get(0) == null && item.Get("missing") == null);
                item.Deliver("clicked");
                Check("scroll.deliver", delivered == "clicked:row-7");

                item.Clear();
                Check("scroll.clear", item.Length == 0 && item.Data == null && item.Get(1) == null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static void TestLetterSpacing()
        {
            var root = new GameObject("Nova_UIComponentSelfTest_Text");
            try
            {
                var text = root.AddComponent<Text>();
                var effect = root.AddComponent<UITextLetterSpacing>();
                using (var helper = new VertexHelper())
                {
                    var quad = new UIVertex[4]
                    {
                        MakeVertex(0f, 0f), MakeVertex(0f, 10f),
                        MakeVertex(10f, 10f), MakeVertex(10f, 0f),
                    };
                    helper.AddUIVertexQuad(quad);
                    helper.AddUIVertexQuad(new UIVertex[]
                    {
                        MakeVertex(12f, 0f), MakeVertex(12f, 10f),
                        MakeVertex(22f, 10f), MakeVertex(22f, 0f),
                    });

                    effect.Spacing = 3f;
                    effect.ModifyMesh(helper);
                    var stream = new List<UIVertex>();
                    helper.GetUIVertexStream(stream);
                    Check("spacing.vertex_count", stream.Count == 12);
                    Check("spacing.first_quad_unchanged", Mathf.Approximately(stream[0].position.x, 0f));
                    Check("spacing.second_quad_shifted", Mathf.Approximately(stream[6].position.x, 15f));
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static void TestLocalizedText()
        {
            var events = new EventBus();
            var language = new LangService(events);
            language.LoadJson(Language.ChineseSimplified, "{\"localization.title\":\"组件标题\"}");
            language.LoadJson(Language.English, "{\"localization.title\":\"Component Title\"}");

            var root = new GameObject("Nova_UIComponentSelfTest_LocalizedText");
            try
            {
                var text = root.AddComponent<Text>();
                var localized = root.AddComponent<UILocalizedText>();
                localized.Key = "localization.title";
                localized.Initialize(language, events);
                Check("localized.initial", text.text == "组件标题");
                Check("localized.subscribed", events.SubscriberCount == 1);

                language.SetLanguage(Language.English);
                Check("localized.language_event", text.text == "Component Title");

                root.SetActive(false);
                if (!Application.isPlaying) InvokeEditModeLifecycle(localized, "OnDisable");
                Check("localized.unsubscribed", events.SubscriberCount == 0);
                language.SetLanguage(Language.ChineseSimplified);
                Check("localized.disabled_no_update", text.text == "Component Title");

                root.SetActive(true);
                if (!Application.isPlaying) InvokeEditModeLifecycle(localized, "OnEnable");
                Check("localized.reenabled", text.text == "组件标题" && events.SubscriberCount == 1);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                events.Clear();
                language.Dispose();
            }
        }

        private static void TestTouchTrigger()
        {
            var target = new GameObject("Nova_UIComponentSelfTest_Touch", typeof(RectTransform),
                typeof(CanvasRenderer), typeof(Image));
            var noGraphic = new GameObject("Nova_UIComponentSelfTest_NoGraphic", typeof(RectTransform));
            try
            {
                var trigger = TouchTrigger.Ensure(target);
                Check("touch.ensure_adds_trigger", trigger != null && target.GetComponent<TouchTrigger>() == trigger);
                Check("touch.ensure_is_idempotent", TouchTrigger.Ensure(target) == trigger);
                Check("touch.ensure_requires_graphic", TouchTrigger.Ensure(noGraphic) == null);

                var longPressCount = 0;
                trigger.OnLongPress += () => longPressCount++;
                trigger.OnPointerDown(new PointerEventData(null));
                SetPrivateField(trigger, "_pressStart", Time.unscaledTime - 1f);
                InvokePrivateMethod(trigger, "Update");
                InvokePrivateMethod(trigger, "Update");
                trigger.OnPointerUp(new PointerEventData(null));
                InvokePrivateMethod(trigger, "Update");
                Check("touch.long_press_once_and_reset", longPressCount == 1);

                var clickCount = 0;
                var multiClickCount = 0;
                trigger.OnClick += () => clickCount++;
                trigger.OnMultiClick += count => multiClickCount += count;
                SetPrivateField(trigger, "_enableLongPress", false);
                SetPrivateField(trigger, "_enableMultiClick", true);
                SetPrivateField(trigger, "_mutiClickCount", 3);
                SetPrivateField(trigger, "_multiClickWindow", 5f);
                SetPrivateField(trigger, "_clickThrottle", 0f);
                trigger.OnPointerClick(new PointerEventData(null));
                trigger.OnPointerClick(new PointerEventData(null));
                trigger.OnPointerClick(new PointerEventData(null));
                Check("touch.multi_click_window", clickCount == 3 && multiClickCount == 3);

                SetPrivateField(trigger, "_enableMultiClick", false);
                SetPrivateField(trigger, "_clickThrottle", 10f);
                trigger.OnPointerClick(new PointerEventData(null));
                Check("touch.click_throttle_previous_click", clickCount == 3);
                SetPrivateField(trigger, "_lastClickTime", Time.unscaledTime - 11f);
                trigger.OnPointerClick(new PointerEventData(null));
                trigger.OnPointerClick(new PointerEventData(null));
                Check("touch.click_throttle", clickCount == 4);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(noGraphic);
            }
        }

        private static void TestScrollRectAnimator()
        {
            var root = new GameObject("Nova_UIComponentSelfTest_ScrollAnimator",
                typeof(RectTransform), typeof(ScrollRect));
            try
            {
                var viewportObject = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
                viewportObject.transform.SetParent(root.transform, false);
                var contentObject = new GameObject("Content", typeof(RectTransform));
                contentObject.transform.SetParent(viewportObject.transform, false);

                var scroll = root.GetComponent<ScrollRect>();
                scroll.viewport = viewportObject.GetComponent<RectTransform>();
                scroll.content = contentObject.GetComponent<RectTransform>();

                var activeItem = new GameObject("ActiveItem", typeof(RectTransform));
                activeItem.transform.SetParent(contentObject.transform, false);
                var inactiveItem = new GameObject("InactiveItem", typeof(RectTransform));
                inactiveItem.transform.SetParent(contentObject.transform, false);
                inactiveItem.SetActive(false);

                var activeRect = activeItem.GetComponent<RectTransform>();
                var animator = ScrollRectAnimator.For(scroll)
                    .Configure(delay: 60f, duration: 0.1f, startAlpha: 0f, endAlpha: 1f,
                        startScale: 0.8f, endScale: 1f);
                animator.Play();

                var group = activeItem.GetComponent<CanvasGroup>();
                Check("scroll_animator.running", animator.IsRunning);
                Check("scroll_animator.active_items_prepared", group != null && Mathf.Approximately(group.alpha, 0f) &&
                    Vector3.Distance(activeRect.localScale, Vector3.one * 0.8f) < 0.001f);
                Check("scroll_animator.skips_inactive_items", inactiveItem.GetComponent<CanvasGroup>() == null);

                animator.Stop();
                Check("scroll_animator.stop", !animator.IsRunning);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static void InvokeEditModeLifecycle(UILocalizedText component, string methodName)
        {
            // MonoBehaviour lifecycle callbacks are not dispatched for ordinary components
            // in Edit Mode. Invoke the callback body directly here. Play Mode uses Unity's
            // actual SetActive lifecycle dispatch.
            InvokePrivateMethod(component, methodName);
        }

        private static void InvokePrivateMethod(object target, string methodName)
        {
            var method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (method == null) throw new MissingMethodException(target.GetType().FullName, methodName);
            method.Invoke(target, null);
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            var field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(target.GetType().FullName, fieldName);
            field.SetValue(target, value);
        }

        private static UIVertex MakeVertex(float x, float y)
        {
            var vertex = UIVertex.simpleVert;
            vertex.position = new Vector3(x, y, 0f);
            return vertex;
        }

        private static void Check(string name, bool condition)
        {
            if (condition) _passed++;
            else
            {
                _failed++;
                Debug.LogError("[UIComponentSelfTest] FAIL " + name);
            }
        }
    }
}
#endif
