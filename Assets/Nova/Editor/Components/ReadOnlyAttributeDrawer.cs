using Nova.Components;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Components
{
    [CustomPropertyDrawer(typeof(ReadOnlyAttribute))]
    public sealed class ReadOnlyAttributeDrawer : PropertyDrawer
    {
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            return EditorGUI.GetPropertyHeight(property, label, true);
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            var previousEnabled = GUI.enabled;
            EditorGUI.BeginProperty(position, label, property);

            try
            {
                GUI.enabled = false;
                EditorGUI.PropertyField(position, property, label, true);
            }
            finally
            {
                GUI.enabled = previousEnabled;
                EditorGUI.EndProperty();
            }
        }
    }
}
