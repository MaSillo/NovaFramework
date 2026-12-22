using System;
using System.IO;
using System.Linq;
using Nova.Editor.Analyzers;
using Nova.Framework.Services;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Nova.Editor.Build
{
    public static class NovaProjectCheck
    {
        [MenuItem("Nova/AI/Check Project and Refresh Knowledge")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("请停止播放后再执行工程检查。");
            var startup = PlayerBuilder.DefaultStartupScene;
            if (!File.Exists(startup)) throw new FileNotFoundException(startup);
            var scene = SceneManager.GetSceneByPath(startup);
            var openedForCheck = !scene.isLoaded;
            if (openedForCheck)
                scene = EditorSceneManager.OpenScene(startup, OpenSceneMode.Additive);
            try
            {
                var nodes = scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<Transform>(true)).ToArray();
                var boots = nodes.SelectMany(t => t.GetComponents<GameBootstrap>()).ToArray();
                if (boots.Length != 1 || !boots[0].enabled || !boots[0].gameObject.activeInHierarchy)
                    throw new InvalidOperationException("启动场景需要一个已启用的 GameBootstrap。");
                foreach (var node in nodes)
                    if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(node.gameObject) > 0)
                        throw new InvalidOperationException("启动场景有丢失的脚本，节点 " + node.name);
            }
            finally
            {
                if (openedForCheck && scene.IsValid()) EditorSceneManager.CloseScene(scene, true);
            }

            var layers = NovaLayerDependencyValidator.ValidateCurrentProject();
            if (!layers.passed) throw new InvalidOperationException("分层检查失败，请查看 Console。");
            CallGraphBuilder.Generate();
            ApiManifestGenerator.Generate();
            var skills = SkillContractValidator.ValidateSkills(Path.Combine(Application.dataPath, "Nova", "Skills"), true);
            if (!skills.IsValid || skills.Skills.Count == 0)
                throw new InvalidOperationException("Skill 检查失败\n" + string.Join("\n", skills.Errors));
            foreach (var warning in skills.Warnings) Debug.LogWarning(warning);
            AssetDatabase.Refresh();
            Debug.Log($"[NovaProjectCheck] PASS startup={startup} skills={skills.Skills.Count} warnings={skills.Warnings.Count}");
        }
    }
}
