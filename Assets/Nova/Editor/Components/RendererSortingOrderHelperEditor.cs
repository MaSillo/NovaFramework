using Nova.Components;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Components
{
    [CustomEditor(typeof(RendererSortingOrderHelper))]
    public sealed class RendererSortingOrderHelperEditor : UnityEditor.Editor
    {
        private SerializedProperty _entries;
        private SerializedProperty _selectedRenderer;
        private SerializedProperty _selectedSortingLayerId;
        private SerializedProperty _selectedOrder;
        private SerializedProperty _sequenceSortingLayerId;
        private SerializedProperty _sequenceOrder;

        private void OnEnable()
        {
            _entries = serializedObject.FindProperty("_entries");
            _selectedRenderer = serializedObject.FindProperty("_selectedRenderer");
            _selectedSortingLayerId = serializedObject.FindProperty("_selectedSortingLayerId");
            _selectedOrder = serializedObject.FindProperty("_selectedOrder");
            _sequenceSortingLayerId = serializedObject.FindProperty("_sequenceSortingLayerId");
            _sequenceOrder = serializedObject.FindProperty("_sequenceOrder");
        }

        public override void OnInspectorGUI()
        {
            if (targets.Length > 1)
            {
                EditorGUILayout.HelpBox("Batch actions are disabled while multiple helpers are selected.", MessageType.Info);
                DrawDefaultInspector();
                return;
            }

            serializedObject.Update();
            EditorGUILayout.PropertyField(_selectedRenderer);
            DrawSortingLayerField("Selected Sorting Layer", _selectedSortingLayerId);
            EditorGUILayout.PropertyField(_selectedOrder);

            if (GUILayout.Button("Read Order From Selected Renderer"))
            {
                serializedObject.ApplyModifiedProperties();
                var helper = (RendererSortingOrderHelper)target;
                Undo.RecordObject(helper, "Read Renderer Sorting Order");
                helper.SyncSelectedOrder();
                MarkChanged(helper);
                serializedObject.Update();
            }

            if (GUILayout.Button("Read Sorting Layer From Selected Renderer"))
            {
                serializedObject.ApplyModifiedProperties();
                var helper = (RendererSortingOrderHelper)target;
                Undo.RecordObject(helper, "Read Renderer Sorting Layer");
                helper.SyncSelectedSortingLayer();
                MarkChanged(helper);
                serializedObject.Update();
            }

            if (GUILayout.Button("Apply Order To Selected Renderer"))
            {
                serializedObject.ApplyModifiedProperties();
                var helper = (RendererSortingOrderHelper)target;
                var renderer = helper.SelectedRenderer;
                if (renderer != null)
                {
                    Undo.RecordObject(renderer, "Apply Renderer Sorting Order");
                    helper.ApplySelectedOrder();
                    MarkChanged(renderer);
                }
                serializedObject.Update();
            }

            if (GUILayout.Button("Apply Sorting Layer To Selected Renderer"))
            {
                serializedObject.ApplyModifiedProperties();
                var helper = (RendererSortingOrderHelper)target;
                var renderer = helper.SelectedRenderer;
                if (renderer != null)
                {
                    Undo.RecordObject(renderer, "Apply Renderer Sorting Layer");
                    helper.ApplySelectedSortingLayer();
                    MarkChanged(renderer);
                }
                serializedObject.Update();
            }

            EditorGUILayout.Space();
            DrawSortingLayerField("Sequence Sorting Layer", _sequenceSortingLayerId);
            EditorGUILayout.PropertyField(_sequenceOrder);
            if (GUILayout.Button("Set Sequence Order On All Child Renderers"))
            {
                serializedObject.ApplyModifiedProperties();
                var helper = (RendererSortingOrderHelper)target;
                var renderers = helper.GetChildRenderers(includeInactive: true);
                Undo.RecordObjects(renderers, "Set Renderer Sorting Orders");
                helper.ApplySequenceOrderToChildren();
                for (var i = 0; i < renderers.Length; i++)
                    MarkChanged(renderers[i]);
                serializedObject.Update();
            }

            if (GUILayout.Button("Set Sequence Sorting Layer And Order On All Child Renderers"))
            {
                serializedObject.ApplyModifiedProperties();
                var helper = (RendererSortingOrderHelper)target;
                var renderers = helper.GetChildRenderers(includeInactive: true);
                Undo.RecordObjects(renderers, "Set Renderer Sorting Layers And Orders");
                helper.ApplySequenceSortingToChildren();
                for (var i = 0; i < renderers.Length; i++)
                    MarkChanged(renderers[i]);
                serializedObject.Update();
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Recorded Child Renderers", EditorStyles.boldLabel);
            for (var i = 0; i < _entries.arraySize; i++)
            {
                var entry = _entries.GetArrayElementAtIndex(i);
                var rendererProperty = entry.FindPropertyRelative("_renderer");
                var sortingLayerProperty = entry.FindPropertyRelative("_sortingLayerId");
                var orderProperty = entry.FindPropertyRelative("_sortingOrder");

                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.PropertyField(rendererProperty);
                DrawSortingLayerField("Sorting Layer", sortingLayerProperty);
                EditorGUILayout.PropertyField(orderProperty);
                if (GUILayout.Button("Apply Recorded Sorting Layer And Order"))
                {
                    var helper = (RendererSortingOrderHelper)target;
                    var renderer = rendererProperty.objectReferenceValue as Renderer;
                    serializedObject.ApplyModifiedProperties();
                    if (renderer != null)
                    {
                        Undo.RecordObject(renderer, "Apply Recorded Sorting Layer And Order");
                        helper.ApplyEntry(i);
                        MarkChanged(renderer);
                    }
                    serializedObject.Update();
                }
                EditorGUILayout.EndVertical();
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Collect Child Renderers"))
            {
                serializedObject.ApplyModifiedProperties();
                var helper = (RendererSortingOrderHelper)target;
                Undo.RecordObject(helper, "Collect Child Renderers");
                helper.CollectChildRenderers();
                MarkChanged(helper);
                serializedObject.Update();
            }

            if (GUILayout.Button("Clear List"))
            {
                Undo.RecordObject(target, "Clear Renderer List");
                _entries.ClearArray();
                serializedObject.ApplyModifiedProperties();
                MarkChanged(target);
                serializedObject.Update();
            }
            EditorGUILayout.EndHorizontal();

            serializedObject.ApplyModifiedProperties();
        }

        private static void MarkChanged(Object targetObject)
        {
            if (targetObject == null)
                return;

            EditorUtility.SetDirty(targetObject);
            if (PrefabUtility.IsPartOfPrefabInstance(targetObject))
                PrefabUtility.RecordPrefabInstancePropertyModifications(targetObject);
        }

        private static void DrawSortingLayerField(string label, SerializedProperty property)
        {
            var layers = SortingLayer.layers;
            var names = new string[layers.Length];
            var ids = new int[layers.Length];
            for (var i = 0; i < layers.Length; i++)
            {
                names[i] = layers[i].name;
                ids[i] = layers[i].id;
            }

            if (layers.Length == 0)
            {
                EditorGUILayout.HelpBox("This project has no Sorting Layers.", MessageType.Warning);
                return;
            }

            var index = System.Array.IndexOf(ids, property.intValue);
            if (index < 0) index = 0;
            var nextIndex = EditorGUILayout.IntPopup(label, index, names, BuildIndices(names.Length));
            if (nextIndex >= 0 && nextIndex < ids.Length)
                property.intValue = ids[nextIndex];
        }

        private static int[] BuildIndices(int count)
        {
            var indices = new int[count];
            for (var i = 0; i < count; i++) indices[i] = i;
            return indices;
        }
    }
}
