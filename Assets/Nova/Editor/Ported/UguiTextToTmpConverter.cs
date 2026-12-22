#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Editor.Ported
{
    /// <summary>
    /// Preview-first conversion for selected scene / Prefab Stage objects. It creates a full-stretch TMP child and
    /// copies supported Text settings, and disables while retaining the
    /// original Text component so serialized component references and Undo remain possible.
    /// </summary>
    public sealed class UguiTextToTmpConverter : EditorWindow
    {
        private TMP_FontAsset _fontAsset;
        private bool _skipMissingGlyphs = true;
        private Vector2 _scroll;
        private List<ConversionPlan> _plans = new List<ConversionPlan>();
        private string _lastError;

        internal sealed class ConversionPlan
        {
            public Text Source;
            public string Path;
            public string Status;
            public string Warning;
            public bool CanConvert;
        }

        [MenuItem("Nova/UI/UGUI Text to TMP Conversion", false, 220)]
        public static void Open()
        {
            var window = GetWindow<UguiTextToTmpConverter>("UGUI → TMP");
            window.minSize = new Vector2(520, 400);
            window.RefreshPreview();
        }

        private void OnSelectionChange()
        {
            RefreshPreview();
            Repaint();
        }

        private void OnGUI()
        {
            EditorGUILayout.HelpBox(
                "先预览，再迁移当前选中 GameObject 及其子级中的 UGUI Text。TMP 会作为全拉伸子节点创建，原 Text 保留并禁用。现有子物体和 GameObject 引用保持不变，但层级会新增 TMP 子对象。脚本若直接读写旧 Text 组件，迁移后仍会访问被禁用的旧组件，请先检查相关脚本并在版本控制中复核。字形检查只覆盖当前序列化文本，不含运行时多语言或动态拼接内容。可用 Undo 回退。",
                MessageType.Warning);

            _fontAsset = (TMP_FontAsset)EditorGUILayout.ObjectField("TMP 字体资产", _fontAsset, typeof(TMP_FontAsset), false);
            _skipMissingGlyphs = EditorGUILayout.ToggleLeft("跳过字体缺字的 Text", _skipMissingGlyphs);
            var ready = _plans.Count(p => p.CanConvert);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("刷新预览")) RefreshPreview();
                using (new EditorGUI.DisabledScope(ready == 0 || _fontAsset == null))
                    if (GUILayout.Button("迁移可用项", GUILayout.Height(24))) ConvertAvailable();
            }

            if (_fontAsset == null)
                EditorGUILayout.HelpBox("请指定目标 TMP_FontAsset。工具不会静默猜测字体映射，也不会覆盖 TMP 默认字体。", MessageType.Info);

            if (!string.IsNullOrEmpty(_lastError)) EditorGUILayout.HelpBox(_lastError, MessageType.Error);
            EditorGUILayout.LabelField($"预览 {_plans.Count} 项，可迁移 {ready} 项", EditorStyles.boldLabel);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var plan in _plans)
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button(plan.Path, EditorStyles.linkLabel) && plan.Source != null)
                            EditorGUIUtility.PingObject(plan.Source.gameObject);
                        GUILayout.Label(plan.Status, EditorStyles.miniBoldLabel, GUILayout.Width(105));
                    }
                    if (!string.IsNullOrEmpty(plan.Warning)) EditorGUILayout.HelpBox(plan.Warning, plan.CanConvert ? MessageType.Warning : MessageType.Error);
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private void RefreshPreview()
        {
            _lastError = null;
            _plans.Clear();
            var roots = Selection.gameObjects;
            if (roots == null || roots.Length == 0) return;

            var found = new HashSet<Text>();
            foreach (var root in roots)
            {
                if (root == null) continue;
                if (EditorUtility.IsPersistent(root))
                {
                    _lastError = "当前选择包含 Project 资源。请打开 Prefab Stage，或在 Hierarchy 中选择场景实例。资产文件不会被直接改写。";
                    continue;
                }
                foreach (var text in root.GetComponentsInChildren<Text>(true))
                    if (text != null) found.Add(text);
            }

            foreach (var text in found.OrderBy(t => HierarchyPath(t.transform), StringComparer.Ordinal))
                _plans.Add(CreatePlan(text, _fontAsset, _skipMissingGlyphs));

            if (_plans.Count == 0 && string.IsNullOrEmpty(_lastError))
                _lastError = "所选对象及子级没有 UGUI Text 组件。";
        }

        internal static ConversionPlan CreatePlan(Text source, TMP_FontAsset fontAsset, bool skipMissingGlyphs)
        {
            var plan = new ConversionPlan { Source = source, Path = source == null ? "<missing>" : HierarchyPath(source.transform) };
            if (source == null) { plan.Status = "无效组件"; plan.Warning = "Text 组件已销毁。"; return plan; }
            if (source.GetComponentInChildren<TextMeshProUGUI>(true) != null)
            {
                plan.Status = "跳过"; plan.Warning = "对象或子级已存在 TextMeshProUGUI，避免重复迁移。"; return plan;
            }
            if (fontAsset == null)
            {
                plan.Status = "缺少字体"; plan.Warning = "请先指定 TMP_FontAsset。"; return plan;
            }

            var warnings = new List<string>();
            var missing = FindMissingCharacters(source, fontAsset);
            if (missing.Count > 0)
            {
                warnings.Add("目标字体缺少字符：" + string.Join(" ", missing.Take(12).Select(FormatCharacter)) +
                             (missing.Count > 12 ? $" 等 {missing.Count} 个" : string.Empty) + "。检查 TMP 字体回退表或选择覆盖完整的字体。");
                if (skipMissingGlyphs)
                {
                    plan.Status = "缺少字形";
                    plan.Warning = string.Join(" ", warnings);
                    return plan;
                }
            }

            if (source.font != null && source.material != null && source.material != source.font.material)
                warnings.Add("检测到自定义 UGUI 字体材质，不能直接复用到 TMP。迁移后需为 TMP 单独配置兼容材质。");
            if (source.GetComponents<IMeshModifier>().Length > 0)
                warnings.Add("对象带有 UGUI 网格特效（如 Outline、Shadow 或自定义渐变）。这些组件会保留，但可能仍绑定旧 Text，请迁移后检查效果。");
            if (!source.supportRichText && source.text != null && source.text.IndexOf('<') >= 0)
                warnings.Add("原 Text 未启用富文本，目标 TMP 也会保持关闭。");
            if (source.supportRichText && source.text != null &&
                (source.text.IndexOf("<sprite", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 source.text.IndexOf("<font", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 source.text.IndexOf("<material", StringComparison.OrdinalIgnoreCase) >= 0))
                warnings.Add("文本包含 TMP 专用的 Sprite、Font 或 Material 富文本标签。请确认目标 Sprite Asset、字体资产和材质引用已配置。");

            plan.Status = warnings.Count == 0 ? "就绪" : "就绪，有提示";
            plan.Warning = string.Join(" ", warnings);
            plan.CanConvert = true;
            return plan;
        }

        private static List<char> FindMissingCharacters(Text source, TMP_FontAsset fontAsset)
        {
            var result = new List<char>();
            var seen = new HashSet<char>();
            var content = source.supportRichText ? StripRichTextTags(source.text ?? string.Empty) : source.text ?? string.Empty;
            foreach (var character in content)
            {
                if (char.IsControl(character) || char.IsWhiteSpace(character) || !seen.Add(character)) continue;
                // Follow the TMP fallback chain when one is configured, so a valid fallback
                // font does not produce a false missing-glyph warning.
                if (!fontAsset.HasCharacter(character, true)) result.Add(character);
            }
            return result;
        }

        private static string StripRichTextTags(string text)
        {
            var inTag = false;
            var chars = new List<char>(text.Length);
            foreach (var c in text)
            {
                if (c == '<') { inTag = true; continue; }
                if (c == '>' && inTag) { inTag = false; continue; }
                if (!inTag) chars.Add(c);
            }
            return new string(chars.ToArray());
        }

        private static string FormatCharacter(char value) => $"'{value}' (U+{(int)value:X4})";

        private void ConvertAvailable()
        {
            if (_fontAsset == null)
            {
                _lastError = "没有指定 TMP_FontAsset，未执行迁移。";
                return;
            }

            RefreshPreview();
            var plans = _plans.Where(p => p.CanConvert).ToArray();
            if (plans.Length == 0) { _lastError = "没有可迁移项。"; return; }
            if (!EditorUtility.DisplayDialog("确认 UGUI → TMP 迁移",
                    $"将迁移 {plans.Length} 个 Text。旧 Text 组件会保留并禁用，TMP 会放在铺满原区域的子节点上，所有修改可通过 Undo 回退。\n\n继续前请检查脚本对旧 Text 组件的引用。",
                    "迁移", "取消")) return;

            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("UGUI Text to TMP Conversion");
            var converted = 0;
            var failed = new List<string>();
            foreach (var plan in plans)
            {
                try
                {
                    ConvertOne(plan.Source, _fontAsset);
                    converted++;
                }
                catch (Exception ex)
                {
                    failed.Add($"{plan.Path}: {ex.Message}");
                    Debug.LogError($"[Nova/UI] TMP 迁移失败 {plan.Path}\n{ex}", plan.Source);
                }
            }
            Undo.CollapseUndoOperations(group);
            RefreshPreview();

            _lastError = failed.Count == 0
                ? $"迁移完成 {converted} 项。原 Text 已禁用并保留，TMP 位于其全拉伸子节点，可使用 Undo 回退。请在 Game 视图检查字体、换行、垂直溢出和特效。"
                : $"成功 {converted} 项，失败 {failed.Count} 项。失败详情已输出到 Console。\n" + string.Join("\n", failed.Take(8));
            Debug.Log($"[Nova/UI] UGUI→TMP 完成 converted={converted} failed={failed.Count}");
        }

        private static void ConvertOne(Text source, TMP_FontAsset fontAsset)
        {
            if (source == null) throw new InvalidOperationException("Text 组件已销毁。");
            if (fontAsset == null) throw new InvalidOperationException("目标 TMP_FontAsset 为空。");
            if (source.GetComponentInChildren<TextMeshProUGUI>(true) != null) throw new InvalidOperationException("对象或子级已存在 TextMeshProUGUI。");

            var targetObject = new GameObject(source.gameObject.name + " (TMP)", typeof(RectTransform), typeof(CanvasRenderer));
            Undo.RegisterCreatedObjectUndo(targetObject, "Create TMP Text child");
            Undo.SetTransformParent(targetObject.transform, source.transform, "Parent TMP Text child");
            targetObject.layer = source.gameObject.layer;

            var targetRect = (RectTransform)targetObject.transform;
            targetRect.anchorMin = Vector2.zero;
            targetRect.anchorMax = Vector2.one;
            targetRect.offsetMin = Vector2.zero;
            targetRect.offsetMax = Vector2.zero;
            targetRect.anchoredPosition = Vector2.zero;
            targetRect.localScale = Vector3.one;
            targetRect.localRotation = Quaternion.identity;

            var target = Undo.AddComponent<TextMeshProUGUI>(targetObject);
            if (target == null) throw new InvalidOperationException("无法创建 TextMeshProUGUI 子对象。");

            Undo.RecordObject(target, "Copy UGUI Text settings to TMP");
            Undo.RecordObject(source, "Retain original UGUI Text");
            CopyTextSettings(source, target, fontAsset);

            // Keep component references valid and preserve the source for Undo/inspection.
            // Serialized scripts that reference the original Text component need manual review.
            source.enabled = false;
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            PrefabUtility.RecordPrefabInstancePropertyModifications(source);
            PrefabUtility.RecordPrefabInstancePropertyModifications(targetRect);
            EditorUtility.SetDirty(target);
            EditorUtility.SetDirty(source);
            EditorUtility.SetDirty(targetRect);
        }

        internal static void CopyTextSettings(Text source, TextMeshProUGUI target, TMP_FontAsset fontAsset)
        {
            target.text = source.text;
            target.font = fontAsset;
            target.fontSize = source.fontSize;
            target.fontStyle = ConvertFontStyle(source.fontStyle);
            target.color = source.color;
            target.alignment = ConvertAlignment(source.alignment);
            target.enableWordWrapping = source.horizontalOverflow == HorizontalWrapMode.Wrap;
            target.overflowMode = source.verticalOverflow == VerticalWrapMode.Overflow ? TextOverflowModes.Overflow : TextOverflowModes.Truncate;
            target.enableAutoSizing = source.resizeTextForBestFit;
            target.fontSizeMax = source.resizeTextMaxSize;
            target.fontSizeMin = source.resizeTextMinSize;
            target.lineSpacing = source.lineSpacing;
            target.richText = source.supportRichText;
            target.raycastTarget = source.raycastTarget;
            target.maskable = source.maskable;
            target.enabled = source.enabled;
        }

        internal static FontStyles ConvertFontStyle(FontStyle style)
        {
            switch (style)
            {
                case FontStyle.Bold: return FontStyles.Bold;
                case FontStyle.Italic: return FontStyles.Italic;
                case FontStyle.BoldAndItalic: return FontStyles.Bold | FontStyles.Italic;
                default: return FontStyles.Normal;
            }
        }

        internal static TextAlignmentOptions ConvertAlignment(TextAnchor alignment)
        {
            switch (alignment)
            {
                case TextAnchor.UpperLeft: return TextAlignmentOptions.TopLeft;
                case TextAnchor.UpperCenter: return TextAlignmentOptions.Top;
                case TextAnchor.UpperRight: return TextAlignmentOptions.TopRight;
                case TextAnchor.MiddleLeft: return TextAlignmentOptions.Left;
                case TextAnchor.MiddleCenter: return TextAlignmentOptions.Center;
                case TextAnchor.MiddleRight: return TextAlignmentOptions.Right;
                case TextAnchor.LowerLeft: return TextAlignmentOptions.BottomLeft;
                case TextAnchor.LowerCenter: return TextAlignmentOptions.Bottom;
                case TextAnchor.LowerRight: return TextAlignmentOptions.BottomRight;
                default: throw new ArgumentOutOfRangeException(nameof(alignment), alignment, "Unknown UGUI Text anchor.");
            }
        }

        private static string HierarchyPath(Transform transform)
        {
            if (transform == null) return "<missing>";
            var names = new Stack<string>();
            while (transform != null) { names.Push(transform.name); transform = transform.parent; }
            return string.Join("/", names.ToArray());
        }
    }
}
#endif
