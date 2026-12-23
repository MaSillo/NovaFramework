#if UNITY_EDITOR
using System;
using Nova.Framework.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Nova.Editor.Build
{
    /// <summary>Builds an Inspector-configured sequence prefab without changing the user's scene.</summary>
    public static class VfxOrchestrationSampleBuilder
    {
        private const string Root = "Assets/Nova/Examples/Rendering/Vfx";
        private const string Effect = Root + "/NovaVfxPulse.prefab";
        public const string Output = Root + "/NovaVfxSequenceLauncher.prefab";

        [MenuItem("Nova/Rendering/Create VFX Sequence Sample")]
        public static void Create()
        {
            if (!AssetDatabase.LoadAssetAtPath<GameObject>(Effect))
                throw new InvalidOperationException("Create the VFX sample assets before creating its sequence sample.");
            var preview = EditorSceneManager.NewPreviewScene();
            GameObject root = null;
            try
            {
                root = new GameObject("NovaVfxSequenceLauncher");
                SceneManager.MoveGameObjectToScene(root, preview);
                var sequence = root.AddComponent<NovaVfxSequence>();
                sequence.Steps.Add(new VfxSequenceCue
                {
                    AssetKey = Effect, LocalPosition = Vector3.left * .4f, Duration = 1f
                });
                sequence.Steps.Add(new VfxSequenceCue
                {
                    AssetKey = Effect, LocalPosition = Vector3.right * .4f, DelayBefore = .2f, Duration = 1f
                });
                var serialized = new SerializedObject(sequence);
                serialized.FindProperty("_playOnEnable").boolValue = true;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.SaveAsPrefabAsset(root, Output);
            }
            finally
            {
                if (root) UnityEngine.Object.DestroyImmediate(root);
                EditorSceneManager.ClosePreviewScene(preview);
            }
            Debug.Log("[Nova] VFX sequence sample created at " + Output);
        }
    }
}
#endif
