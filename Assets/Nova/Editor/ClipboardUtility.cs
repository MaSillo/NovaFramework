using UnityEditor;

namespace Nova.Editor.Utilities
{
    /// <summary>Provides editor-only access to the operating system clipboard.</summary>
    public static class ClipboardUtility
    {
        /// <summary>Reads or replaces the clipboard text. Assigning null clears the clipboard.</summary>
        public static string Text
        {
            get => EditorGUIUtility.systemCopyBuffer;
            set => EditorGUIUtility.systemCopyBuffer = value ?? string.Empty;
        }

        public static string Paste() => Text;

        public static void Copy(string text) => Text = text;
    }
}
