---
name: nova-editor-utilities
description: 通过编辑器 ClipboardUtility 使用剪贴板。
---

# Nova Editor Utilities

See [SKILL_INDEX.md](../SKILL_INDEX.md) for the Nova skill routing table. For general menu-driven Editor operations, use [nova-editor-tools](../nova-editor-tools/SKILL.md).

## Clipboard

Use `Nova.Editor.Utilities.ClipboardUtility` from an Editor-only assembly. It reads and writes plain text through Unity's system clipboard.

```csharp
using Nova.Editor.Utilities;

ClipboardUtility.Copy("copied text");
var pastedText = ClipboardUtility.Paste();
ClipboardUtility.Text = "replacement text";
```

Assigning `null` clears the clipboard. This API belongs to `Nova.Editor` and must not be referenced by Runtime, Player, or Hotfix assemblies. Clipboard changes affect the user's system clipboard, so only copy data when the editor tool action explicitly requests it.
