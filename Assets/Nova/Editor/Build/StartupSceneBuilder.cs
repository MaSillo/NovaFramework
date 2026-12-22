#if UNITY_EDITOR
using System.IO;
using Nova.Framework.Services;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>打开框架的通用启动场景，文件不存在时创建一个最小离线入口。</summary>
    public static class StartupSceneBuilder
    {
        [MenuItem("Nova/Startup/Open or Create Startup Scene", false, 120)]
        public static void OpenOrCreate()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new System.InvalidOperationException("请先退出 Play Mode。");
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            const string path = PlayerBuilder.DefaultStartupScene;
            // 不覆盖使用者改过的启动场景，即使文件损坏或未导入也不重建它。
            if (File.Exists(path))
            {
                EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            AssetDatabase.Refresh();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var bootstrap = new GameObject(nameof(GameBootstrap)).AddComponent<GameBootstrap>();
            var settings = new SerializedObject(bootstrap);
            settings.FindProperty("_applicationMode").intValue = (int)ApplicationMode.Builtin;
            settings.ApplyModifiedPropertiesWithoutUndo();

            if (!EditorSceneManager.SaveScene(scene, path))
                throw new IOException("无法保存启动场景 " + path);
            Selection.activeObject = bootstrap.gameObject;
            Debug.Log("[Nova] 已创建通用启动场景 " + path);
        }
    }
}
#endif
