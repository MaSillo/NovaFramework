using Nova.Framework.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Editor.Components
{
    [CustomEditor(typeof(UILoopScrollList))]
    public sealed class UILoopScrollListEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            DrawDefaultInspector();

            var scrollProperty = serializedObject.FindProperty("_scroll");
            var viewportProperty = serializedObject.FindProperty("_viewport");
            var contentProperty = serializedObject.FindProperty("_content");
            var templateProperty = serializedObject.FindProperty("_template");

            EditorGUILayout.Space();
            if (GUILayout.Button("Auto Assign ScrollRect References"))
            {
                var list = (UILoopScrollList)target;
                var scroll = list.GetComponent<ScrollRect>();
                if (scroll != null)
                {
                    scrollProperty.objectReferenceValue = scroll;
                    if (scroll.viewport != null)
                        viewportProperty.objectReferenceValue = scroll.viewport;
                    if (scroll.content != null)
                        contentProperty.objectReferenceValue = scroll.content;
                    serializedObject.ApplyModifiedProperties();
                    EditorUtility.SetDirty(list);
                }
            }

            serializedObject.ApplyModifiedProperties();

            var currentScroll = scrollProperty.objectReferenceValue as ScrollRect;
            var currentContent = contentProperty.objectReferenceValue as RectTransform;
            var currentTemplate = templateProperty.objectReferenceValue as GameObject;
            if (currentScroll == null)
                EditorGUILayout.HelpBox("Add a ScrollRect to this GameObject, then assign it here or use Auto Assign.", MessageType.Warning);
            else if (currentContent == null)
                EditorGUILayout.HelpBox("Assign the ScrollRect Content RectTransform before providing data.", MessageType.Warning);
            else if (currentScroll.content != currentContent)
                EditorGUILayout.HelpBox("The assigned Content differs from ScrollRect.content. The loop list uses its assigned Content.", MessageType.Info);

            if (currentTemplate != null && currentTemplate.GetComponent<RectTransform>() == null)
                EditorGUILayout.HelpBox("The row template needs a RectTransform.", MessageType.Error);

            EditorGUILayout.HelpBox("Provide OnItemRender, then call SetData. Rows wrap over the data and recycle while scrolling.", MessageType.None);
        }
    }
}
