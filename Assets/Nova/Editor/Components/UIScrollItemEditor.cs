using System.Collections.Generic;
using Nova.Framework.UI;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Components
{
    [CustomEditor(typeof(UIScrollItem))]
    [CanEditMultipleObjects]
    public sealed class UIScrollItemEditor : UnityEditor.Editor
    {
        private SerializedProperty _names;
        private SerializedProperty _references;

        private void OnEnable()
        {
            _names = serializedObject.FindProperty("_names");
            _references = serializedObject.FindProperty("_references");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.LabelField("Scroll Item Bindings", EditorStyles.boldLabel);

            if (_names == null || _references == null)
            {
                EditorGUILayout.HelpBox("The serialized binding fields could not be found.", MessageType.Error);
                return;
            }

            bool hasPairMismatch;
            string layoutMessage;
            if (!TryGetUniformLayout(out hasPairMismatch, out layoutMessage))
            {
                EditorGUILayout.HelpBox(layoutMessage, MessageType.Warning);
                if (hasPairMismatch && GUILayout.Button("Repair Name and Reference Counts"))
                {
                    RepairSelectedPairs();
                    GUIUtility.ExitGUI();
                }

                return;
            }

            for (var i = 0; i < _names.arraySize; i++)
            {
                var nameProperty = _names.GetArrayElementAtIndex(i);
                var referenceProperty = _references.GetArrayElementAtIndex(i);
                DrawBindingRow(i, nameProperty, referenceProperty);
            }

            EditorGUILayout.Space();
            if (GUILayout.Button("Add Binding"))
            {
                AddBinding();
                serializedObject.ApplyModifiedProperties();
                GUIUtility.ExitGUI();
            }

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawBindingRow(int index, SerializedProperty nameProperty, SerializedProperty referenceProperty)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField((index + 1).ToString(), GUILayout.Width(24f));
                var previousMixedValue = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = nameProperty.hasMultipleDifferentValues;
                EditorGUI.BeginChangeCheck();
                var nextName = EditorGUILayout.TextField(nameProperty.stringValue, GUILayout.MinWidth(75f));
                if (EditorGUI.EndChangeCheck())
                    nameProperty.stringValue = nextName;
                EditorGUI.showMixedValue = previousMixedValue;

                var previousReference = referenceProperty.objectReferenceValue;
                EditorGUI.showMixedValue = referenceProperty.hasMultipleDifferentValues;
                EditorGUI.BeginChangeCheck();
                var nextReference = EditorGUILayout.ObjectField(
                    previousReference,
                    typeof(Object),
                    true,
                    GUILayout.MinWidth(120f));
                var referenceChanged = EditorGUI.EndChangeCheck();
                EditorGUI.showMixedValue = previousMixedValue;

                if (referenceChanged)
                {
                    referenceProperty.objectReferenceValue = nextReference;
                    AssignDefaultNameIfEmpty(nameProperty, nextReference);
                }

                DrawComponentSelector(referenceProperty, nameProperty);
                var currentReference = referenceProperty.objectReferenceValue;

                if (!referenceProperty.hasMultipleDifferentValues && currentReference != null &&
                    (nameProperty.hasMultipleDifferentValues || nameProperty.stringValue != currentReference.name) &&
                    GUILayout.Button("Auto", GUILayout.Width(42f)))
                {
                    nameProperty.stringValue = currentReference.name;
                }

                if (GUILayout.Button("Delete", GUILayout.Width(52f)))
                {
                    DeleteBinding(index);
                    serializedObject.ApplyModifiedProperties();
                    GUIUtility.ExitGUI();
                }
            }
        }

        private static void DrawComponentSelector(SerializedProperty referenceProperty, SerializedProperty nameProperty)
        {
            var currentReference = referenceProperty.objectReferenceValue;
            if (referenceProperty.hasMultipleDifferentValues)
                return;

            var gameObject = GetHostGameObject(currentReference);
            if (gameObject == null)
                return;

            string[] labels;
            var choices = GetReferenceChoices(gameObject, out labels);
            var selectedIndex = FindReferenceIndex(choices, currentReference);
            var nextIndex = EditorGUILayout.Popup(selectedIndex, labels, GUILayout.MinWidth(80f), GUILayout.MaxWidth(150f));
            if (nextIndex < 0 || nextIndex >= choices.Count || nextIndex == selectedIndex)
                return;

            var nextReference = choices[nextIndex];
            referenceProperty.objectReferenceValue = nextReference;
            AssignDefaultNameIfEmpty(nameProperty, nextReference);
        }

        private bool TryGetUniformLayout(out bool hasPairMismatch, out string message)
        {
            hasPairMismatch = false;
            message = null;
            var commonCount = -1;

            for (var i = 0; i < targets.Length; i++)
            {
                var item = targets[i] as UIScrollItem;
                if (item == null)
                    continue;

                var nameCount = item.Names == null ? 0 : item.Names.Count;
                var referenceCount = item.Length;
                if (nameCount != referenceCount)
                {
                    hasPairMismatch = true;
                    message = "Each binding needs one name and one reference. Repair the selected components before editing rows.";
                    return false;
                }

                if (commonCount < 0)
                    commonCount = nameCount;
                else if (commonCount != nameCount)
                {
                    message = "The selected components have different binding counts. Edit them individually so existing rows are preserved.";
                    return false;
                }
            }

            return true;
        }

        private void AddBinding()
        {
            var nameIndex = _names.arraySize;
            _names.InsertArrayElementAtIndex(nameIndex);
            _names.GetArrayElementAtIndex(nameIndex).stringValue = string.Empty;

            var referenceIndex = _references.arraySize;
            _references.InsertArrayElementAtIndex(referenceIndex);
            _references.GetArrayElementAtIndex(referenceIndex).objectReferenceValue = null;
        }

        private void DeleteBinding(int index)
        {
            DeleteArrayElement(_names, index);
            DeleteArrayElement(_references, index);
        }

        private static void DeleteArrayElement(SerializedProperty array, int index)
        {
            var previousSize = array.arraySize;
            array.DeleteArrayElementAtIndex(index);
            if (array.arraySize == previousSize)
                array.DeleteArrayElementAtIndex(index);
        }

        private void RepairSelectedPairs()
        {
            Undo.IncrementCurrentGroup();
            var undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Repair UIScrollItem Bindings");

            for (var i = 0; i < targets.Length; i++)
            {
                var item = targets[i] as UIScrollItem;
                if (item == null)
                    continue;

                var itemObject = new SerializedObject(item);
                itemObject.Update();
                var names = itemObject.FindProperty("_names");
                var references = itemObject.FindProperty("_references");
                if (names == null || references == null)
                    continue;

                var bindingCount = Mathf.Max(names.arraySize, references.arraySize);
                names.arraySize = bindingCount;
                references.arraySize = bindingCount;
                itemObject.ApplyModifiedProperties();
            }

            Undo.CollapseUndoOperations(undoGroup);
        }

        private static void AssignDefaultNameIfEmpty(SerializedProperty nameProperty, Object reference)
        {
            if (reference != null && string.IsNullOrEmpty(nameProperty.stringValue))
                nameProperty.stringValue = reference.name;
        }

        private static GameObject GetHostGameObject(Object reference)
        {
            var gameObject = reference as GameObject;
            if (gameObject != null)
                return gameObject;

            var component = reference as Component;
            return component == null ? null : component.gameObject;
        }

        private static List<Object> GetReferenceChoices(GameObject gameObject, out string[] labels)
        {
            var choices = new List<Object> { gameObject };
            var captions = new List<string> { "GameObject" };
            var typeCounts = new Dictionary<string, int>();
            var components = gameObject.GetComponents<Component>();

            for (var i = 0; i < components.Length; i++)
            {
                var component = components[i];
                if (component == null)
                    continue;

                var typeName = component.GetType().Name;
                int count;
                typeCounts.TryGetValue(typeName, out count);
                count++;
                typeCounts[typeName] = count;

                choices.Add(component);
                captions.Add(count == 1 ? typeName : typeName + " (" + count + ")");
            }

            labels = captions.ToArray();
            return choices;
        }

        private static int FindReferenceIndex(IList<Object> choices, Object reference)
        {
            for (var i = 0; i < choices.Count; i++)
            {
                if (choices[i] == reference)
                    return i;
            }

            return 0;
        }
    }
}
