using UnityEditor;
using UnityEngine;

/// <summary>
/// Draws a shader property only when every selected material has all required keywords enabled.
/// Use the ShaderLab property attribute syntax <c>[HideDisabled(KEYWORD)]</c> or
/// <c>[HideDisabled(KEYWORD_A,KEYWORD_B)]</c>.
/// </summary>
public sealed class HideDisabledDrawer : MaterialPropertyDrawer
{
    private readonly string[] requiredKeywords;

    public HideDisabledDrawer(string keyword)
    {
        requiredKeywords = new[] { keyword };
    }

    public HideDisabledDrawer(string keyword1, string keyword2)
    {
        requiredKeywords = new[] { keyword1, keyword2 };
    }

    public override void OnGUI(Rect position, MaterialProperty prop, string label, MaterialEditor editor)
    {
        if (editor != null && ShouldDisplay(editor))
            editor.DefaultShaderProperty(position, prop, label);
    }

    public override float GetPropertyHeight(MaterialProperty prop, string label, MaterialEditor editor)
    {
        return ShouldDisplay(editor) ? MaterialEditor.GetDefaultPropertyHeight(prop) : 0f;
    }

    private bool ShouldDisplay(MaterialEditor editor)
    {
        if (editor == null || editor.targets == null || editor.targets.Length == 0)
            return true;

        foreach (var target in editor.targets)
        {
            var material = target as Material;
            if (material == null)
                continue;

            foreach (var keyword in requiredKeywords)
            {
                if (string.IsNullOrEmpty(keyword) || !material.IsKeywordEnabled(keyword))
                    return false;
            }
        }

        return true;
    }
}
