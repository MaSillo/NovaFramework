#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Editor.Ported
{
    /// <summary>Small deterministic checks for the editor tools' mapping and filtering logic.</summary>
    public static class EditorToolsSelfTest
    {
        [MenuItem("Nova/AI/Self-Test Editor Tools", false, 230)]
        public static void Run()
        {
            var passed = 0;
            var failed = new List<string>();
            void Check(string name, bool condition)
            {
                if (condition) passed++;
                else failed.Add(name);
            }

            Check("dependency.accept_prefab", AssetDependencyExplorer.IsReferenceCandidate("Assets/UI/Main.prefab"));
            Check("dependency.accept_scene", AssetDependencyExplorer.IsReferenceCandidate("Assets/Scenes/Main.unity"));
            Check("dependency.accept_material", AssetDependencyExplorer.IsReferenceCandidate("Assets/Art/UI.mat"));
            Check("dependency.reject_meta", !AssetDependencyExplorer.IsReferenceCandidate("Assets/UI/Main.prefab.meta"));
            Check("dependency.reject_texture_candidate", !AssetDependencyExplorer.IsReferenceCandidate("Assets/UI/Icon.png"));
            Check("dependency.match_case_insensitive", AssetDependencyExplorer.ContainsDependency(
                new[] { "Assets/UI/Main.prefab", "Assets/UI/Icon.png" }, "assets/ui/icon.PNG"));
            Check("dependency.no_false_match", !AssetDependencyExplorer.ContainsDependency(
                new[] { "Assets/UI/IconLong.png" }, "Assets/UI/Icon.png"));
            Check("dependency.csv_escapes_quotes", AssetDependencyExplorer.Csv("Assets/A\"B.prefab") == "\"Assets/A\"\"B.prefab\"");

            Check("tmp.alignment_top_left", UguiTextToTmpConverter.ConvertAlignment(TextAnchor.UpperLeft) == TextAlignmentOptions.TopLeft);
            Check("tmp.alignment_middle_center", UguiTextToTmpConverter.ConvertAlignment(TextAnchor.MiddleCenter) == TextAlignmentOptions.Center);
            Check("tmp.alignment_bottom_right", UguiTextToTmpConverter.ConvertAlignment(TextAnchor.LowerRight) == TextAlignmentOptions.BottomRight);
            Check("tmp.style_bold", UguiTextToTmpConverter.ConvertFontStyle(FontStyle.Bold) == FontStyles.Bold);
            Check("tmp.style_italic", UguiTextToTmpConverter.ConvertFontStyle(FontStyle.Italic) == FontStyles.Italic);
            Check("tmp.style_bold_italic", UguiTextToTmpConverter.ConvertFontStyle(FontStyle.BoldAndItalic) == (FontStyles.Bold | FontStyles.Italic));
            Check("tmp.style_normal", UguiTextToTmpConverter.ConvertFontStyle(FontStyle.Normal) == FontStyles.Normal);

            var go = new GameObject("NovaEditorToolsSelfTest", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            try
            {
                var text = go.GetComponent<Text>();
                text.text = "Nova <b>Test</b>";
                text.fontSize = 22;
                text.fontStyle = FontStyle.BoldAndItalic;
                text.alignment = TextAnchor.LowerRight;
                text.horizontalOverflow = HorizontalWrapMode.Wrap;
                text.verticalOverflow = VerticalWrapMode.Overflow;
                text.resizeTextForBestFit = true;
                text.resizeTextMinSize = 12;
                text.resizeTextMaxSize = 32;
                text.lineSpacing = 1.5f;
                text.supportRichText = true;
                text.raycastTarget = false;
                text.maskable = false;
                text.color = new Color(0.2f, 0.4f, 0.6f, 0.8f);

                var missingFontPlan = UguiTextToTmpConverter.CreatePlan(text, null, true);
                Check("tmp.preview_requires_explicit_font", !missingFontPlan.CanConvert && missingFontPlan.Status == "缺少字体");

                var tmpObject = new GameObject("TMP Target", typeof(RectTransform), typeof(CanvasRenderer));
                tmpObject.transform.SetParent(go.transform, false);
                var tmpRect = (RectTransform)tmpObject.transform;
                tmpRect.anchorMin = Vector2.zero;
                tmpRect.anchorMax = Vector2.one;
                tmpRect.offsetMin = Vector2.zero;
                tmpRect.offsetMax = Vector2.zero;
                var tmp = tmpObject.AddComponent<TextMeshProUGUI>();
                var targetFont = TMP_Settings.defaultFontAsset;
                UguiTextToTmpConverter.CopyTextSettings(text, tmp, targetFont);
                Check("tmp.target_is_child", tmp.transform.parent == text.transform);
                Check("tmp.target_stretches_to_source_rect", tmpRect.anchorMin == Vector2.zero && tmpRect.anchorMax == Vector2.one &&
                                                            tmpRect.offsetMin == Vector2.zero && tmpRect.offsetMax == Vector2.zero);
                Check("tmp.copy_text_and_font_size", tmp.text == text.text && tmp.font == targetFont && Mathf.Approximately(tmp.fontSize, text.fontSize));
                Check("tmp.copy_style_and_alignment", tmp.fontStyle == (FontStyles.Bold | FontStyles.Italic) &&
                                                       tmp.alignment == TextAlignmentOptions.BottomRight);
                Check("tmp.copy_wrap_and_overflow", tmp.enableWordWrapping && tmp.overflowMode == TextOverflowModes.Overflow);
                Check("tmp.copy_auto_size", tmp.enableAutoSizing && Mathf.Approximately(tmp.fontSizeMin, 12) && Mathf.Approximately(tmp.fontSizeMax, 32));
                Check("tmp.copy_rich_text_and_line_spacing", tmp.richText && Mathf.Approximately(tmp.lineSpacing, text.lineSpacing));
                Check("tmp.copy_graphic_flags", !tmp.raycastTarget && !tmp.maskable && tmp.color == text.color);
                Check("tmp.retain_source_enabled_during_preview_copy", text.enabled);

                var duplicatePlan = UguiTextToTmpConverter.CreatePlan(text, null, true);
                Check("tmp.preview_skips_duplicate_child_component", !duplicatePlan.CanConvert && duplicatePlan.Status == "跳过");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }

            var total = passed + failed.Count;
            if (failed.Count == 0)
                Debug.Log($"[EditorToolsSelfTest] 通过 {passed}/{total} 项，失败 0 项");
            else
                Debug.LogError($"[EditorToolsSelfTest] 通过 {passed}/{total} 项，失败 {failed.Count} 项\n - " + string.Join("\n - ", failed));
        }
    }
}
#endif

