using Nova.Framework.UI;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Components
{
    /// <summary>
    /// Inspector for <see cref="UIGradient"/>.
    ///
    /// The runtime component keeps a compact Vector2 offset. The Inspector
    /// exposes the axes used by the runtime gradient effect:
    /// diagonal gradients edit horizontal and vertical offsets separately,
    /// while the other modes expose the vertical offset used by the runtime.
    /// </summary>
    [CustomEditor(typeof(UIGradient))]
    [CanEditMultipleObjects]
    public sealed class UIGradientEditor : UnityEditor.Editor
    {
        private SerializedProperty _direction;
        private SerializedProperty _space;
        private SerializedProperty _first;
        private SerializedProperty _second;
        private SerializedProperty _third;
        private SerializedProperty _fourth;
        private SerializedProperty _rotation;
        private SerializedProperty _offset;
        private SerializedProperty _ignoreAspectRatio;
        private SerializedProperty _colorSpace;

        private void OnEnable()
        {
            _direction = serializedObject.FindProperty("_direction");
            _space = serializedObject.FindProperty("_space");
            _first = serializedObject.FindProperty("_first");
            _second = serializedObject.FindProperty("_second");
            _third = serializedObject.FindProperty("_third");
            _fourth = serializedObject.FindProperty("_fourth");
            _rotation = serializedObject.FindProperty("_rotation");
            _offset = serializedObject.FindProperty("_offset");
            _ignoreAspectRatio = serializedObject.FindProperty("_ignoreAspectRatio");
            _colorSpace = serializedObject.FindProperty("_colorSpace");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.PropertyField(_direction);
            var direction = (UIGradient.Direction)_direction.enumValueIndex;
            switch (direction)
            {
                case UIGradient.Direction.Horizontal:
                    EditorGUILayout.PropertyField(_first, new GUIContent("Left"));
                    EditorGUILayout.PropertyField(_second, new GUIContent("Right"));
                    break;
                case UIGradient.Direction.Vertical:
                    EditorGUILayout.PropertyField(_first, new GUIContent("Top"));
                    EditorGUILayout.PropertyField(_second, new GUIContent("Bottom"));
                    break;
                case UIGradient.Direction.Angle:
                    EditorGUILayout.PropertyField(_first, new GUIContent("Color 1"));
                    EditorGUILayout.PropertyField(_second, new GUIContent("Color 2"));
                    break;
                case UIGradient.Direction.Diagonal:
                    DrawDiagonalColors();
                    break;
            }

            if (direction == UIGradient.Direction.Angle || direction == UIGradient.Direction.Diagonal)
                EditorGUILayout.PropertyField(_rotation, new GUIContent("Rotation"));

            if (direction == UIGradient.Direction.Diagonal)
            {
                EditorGUILayout.PropertyField(_offset.FindPropertyRelative("y"), new GUIContent("Vertical Offset"));
                EditorGUILayout.PropertyField(_offset.FindPropertyRelative("x"), new GUIContent("Horizontal Offset"));
            }
            else
            {
                EditorGUILayout.PropertyField(_offset.FindPropertyRelative("y"), new GUIContent("Offset"));
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Advanced Options", EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            EditorGUILayout.PropertyField(_space, new GUIContent("Gradient Style"));
            EditorGUILayout.PropertyField(_colorSpace, new GUIContent("Color Space"));
            EditorGUILayout.PropertyField(_ignoreAspectRatio, new GUIContent("Ignore Aspect Ratio"));
            EditorGUI.indentLevel--;

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawDiagonalColors()
        {
            var rect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight * 2f + 4f);
            rect = EditorGUI.PrefixLabel(rect, new GUIContent("Diagonal Colors"));
            var width = rect.width * 0.5f;
            var line = EditorGUIUtility.singleLineHeight;
            EditorGUI.PropertyField(new Rect(rect.x, rect.y, width, line), _third, GUIContent.none);
            EditorGUI.PropertyField(new Rect(rect.x + width, rect.y, width, line), _fourth, GUIContent.none);
            EditorGUI.PropertyField(new Rect(rect.x, rect.y + line + 2f, width, line), _first, GUIContent.none);
            EditorGUI.PropertyField(new Rect(rect.x + width, rect.y + line + 2f, width, line), _second, GUIContent.none);
        }
    }
}
