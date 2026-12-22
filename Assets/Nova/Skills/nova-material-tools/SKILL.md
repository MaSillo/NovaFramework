---
name: nova-material-tools
description: 使用 ShaderLab 的 HideDisabledDrawer 控制材质属性显示。
---

# Nova Material Tools

See [SKILL_INDEX.md](../SKILL_INDEX.md) for the Nova skill routing table. For general menu-driven Editor operations, use [nova-editor-tools](../nova-editor-tools/SKILL.md).

## HideDisabledDrawer

Use `HideDisabledDrawer` to hide a ShaderLab material property while one or more required shader keywords are disabled. The drawer is in the Editor-only `Nova.Editor.Ported` assembly and affects Material Inspector presentation only. It does not enable keywords, modify materials, or add runtime behavior.

Add the attribute to the property that depends on another toggle or keyword:

```shaderlab
Properties
{
    [Toggle(FEATURE_ON)] _FeatureEnabled ("Feature", Float) = 0
    [HideDisabled(FEATURE_ON)] _FeatureColor ("Feature Color", Color) = (1, 1, 1, 1)
}
```

For a property that requires two keywords, both must be enabled:

```shaderlab
[HideDisabled(FEATURE_ON,DETAIL_ON)] _DetailMap ("Detail Map", 2D) = "white" {}
```

With multiple materials selected, the property is shown only when every selected Material has every listed keyword enabled. Non-Material editor targets are ignored. When shown, the drawer reserves Unity's default height for the property. When hidden, it reserves zero height.

Use this in shader properties backed by keywords declared and controlled by that shader. The type must remain in an Editor assembly because `MaterialPropertyDrawer` depends on `UnityEditor`. Test both one-keyword and two-keyword constructors in the inspector.
