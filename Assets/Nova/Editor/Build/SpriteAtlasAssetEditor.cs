#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using Nova.Components;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Nova.Editor.Build
{
    [CustomEditor(typeof(SpriteAtlasAsset))]
    [CanEditMultipleObjects]
    public sealed class SpriteAtlasAssetEditor : UnityEditor.Editor
    {
        private SerializedProperty _sprites;
        private ReorderableList _list;

        private void OnEnable()
        {
            _sprites = serializedObject.FindProperty("_sprites");
            _list = new ReorderableList(serializedObject, _sprites, true, true, true, true)
            {
                drawHeaderCallback = rect => EditorGUI.LabelField(rect, "Sprites (lookup order)"),
                drawElementCallback = (rect, index, active, focused) =>
                {
                    rect.y += 2f;
                    rect.height = EditorGUIUtility.singleLineHeight;
                    EditorGUI.PropertyField(rect, _sprites.GetArrayElementAtIndex(index), GUIContent.none);
                },
                elementHeight = EditorGUIUtility.singleLineHeight + 4f,
                onAddCallback = list =>
                {
                    var index = _sprites.arraySize++;
                    _sprites.GetArrayElementAtIndex(index).objectReferenceValue = null;
                },
            };
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.HelpBox(
                "拖入 Sprite 图片或 Sprite 资源。普通 Texture 图片会自动切换为 Sprite (2D and UI)，Sprite Multiple 图片会加入全部切片。",
                MessageType.Info);

            var dropRect = GUILayoutUtility.GetRect(0f, 48f, GUILayout.ExpandWidth(true));
            GUI.Box(dropRect, "将图片或 Sprite 拖到这里添加到图集", EditorStyles.helpBox);
            HandleDrop(dropRect);

            _list.DoLayoutList();
            serializedObject.ApplyModifiedProperties();
        }

        private void HandleDrop(Rect dropRect)
        {
            var current = Event.current;
            if (!dropRect.Contains(current.mousePosition))
                return;

            var canAccept = DragAndDrop.objectReferences.Any(IsSupportedDropObject);
            if (current.type == EventType.DragUpdated)
            {
                DragAndDrop.visualMode = canAccept ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
                current.Use();
                return;
            }

            if (current.type != EventType.DragPerform || !canAccept)
                return;

            DragAndDrop.AcceptDrag();
            serializedObject.ApplyModifiedProperties();
            serializedObject.Update();

            var added = AddDraggedObjects(DragAndDrop.objectReferences);
            serializedObject.ApplyModifiedProperties();
            if (added > 0)
            {
                foreach (var selected in targets)
                    EditorUtility.SetDirty(selected);
            }

            current.Use();
        }

        private static bool IsSupportedDropObject(Object value)
            => value is Sprite || value is Texture2D;

        private int AddDraggedObjects(IEnumerable<Object> values)
        {
            var added = 0;
            foreach (var value in values)
            {
                var sprites = ResolveSprites(value).ToArray();
                foreach (var sprite in sprites)
                {
                    if (sprite == null || ContainsSprite(sprite))
                        continue;

                    Undo.RecordObjects(targets, "Add Sprites to Nova Atlas Asset");
                    var index = _sprites.arraySize++;
                    _sprites.GetArrayElementAtIndex(index).objectReferenceValue = sprite;
                    added++;
                }
            }

            return added;
        }

        private bool ContainsSprite(Sprite sprite)
        {
            for (var i = 0; i < _sprites.arraySize; i++)
                if (_sprites.GetArrayElementAtIndex(i).objectReferenceValue == sprite)
                    return true;
            return false;
        }

        private static IEnumerable<Sprite> ResolveSprites(Object value)
        {
            if (value is Sprite sprite)
            {
                yield return sprite;
                yield break;
            }

            if (!(value is Texture2D texture))
                yield break;

            var path = AssetDatabase.GetAssetPath(texture);
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer != null && importer.textureType != TextureImporterType.Sprite)
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.SaveAndReimport();
            }

            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
                if (asset is Sprite importedSprite)
                    yield return importedSprite;
        }
    }

    public static class SpriteAtlasAssetMenu
    {
        private const string DefaultFolder = "Assets/Nova/Atlases";

        [MenuItem("Nova/Resources/Create Sprite Atlas Asset")]
        [MenuItem("Assets/Create/Nova/Sprite Atlas Asset", false, 220)]
        public static void CreateAsset()
        {
            var folder = GetSelectedFolder();
            if (!AssetDatabase.IsValidFolder(folder))
            {
                EnsureDefaultFolder();
                folder = DefaultFolder;
            }

            var path = AssetDatabase.GenerateUniqueAssetPath(folder + "/NewSpriteAtlas.asset");
            var asset = ScriptableObject.CreateInstance<SpriteAtlasAsset>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            EditorUtility.FocusProjectWindow();
            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
        }

        private static string GetSelectedFolder()
        {
            var path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (string.IsNullOrEmpty(path))
                return DefaultFolder;

            if (!AssetDatabase.IsValidFolder(path))
                path = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/');

            return path ?? DefaultFolder;
        }

        private static void EnsureDefaultFolder()
        {
            if (AssetDatabase.IsValidFolder("Assets/Nova"))
                AssetDatabase.CreateFolder("Assets/Nova", "Atlases");
        }
    }
}
#endif
