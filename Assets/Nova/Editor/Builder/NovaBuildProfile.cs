#if UNITY_EDITOR
using System.IO;
using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>Project-level gates and content version used by Nova Player releases.</summary>
    [CreateAssetMenu(menuName = "Nova/Build Profile", fileName = "NovaBuildProfile")]
    public sealed class NovaBuildProfile : ScriptableObject
    {
        public const string AssetPath = "Assets/Nova/Config/NovaBuildProfile.asset";

        [SerializeField] private string contentVersion = string.Empty;
        [SerializeField] private string startupScene = PlayerBuilder.DefaultStartupScene;
        [SerializeField] private string[] additionalScenes = Array.Empty<string>();
        [SerializeField] private bool requireHybridClrForIl2Cpp = true;
        [SerializeField] private bool failBuildOnHotUpdateCompileError = true;
        [SerializeField] private bool requireAssetBundlesForRelease = true;

        public string ContentVersion => string.IsNullOrWhiteSpace(contentVersion)
            ? PlayerSettings.bundleVersion
            : contentVersion.Trim();

        /// <summary>正式 Player 的首场景。未配置时回退到通用 NovaStartup。</summary>
        public string StartupScene => string.IsNullOrWhiteSpace(startupScene)
            ? PlayerBuilder.DefaultStartupScene
            : startupScene.Trim();

        /// <summary>正式 Player 场景清单。可通过显式场景参数覆盖。</summary>
        public string[] PlayerScenes
        {
            get
            {
                var scenes = new[] { StartupScene }
                    .Concat(additionalScenes ?? Array.Empty<string>())
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Select(path => path.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return scenes.Length == 0 ? new[] { PlayerBuilder.DefaultStartupScene } : scenes;
            }
        }

        public bool RequireHybridClrForIl2Cpp => requireHybridClrForIl2Cpp;
        public bool FailBuildOnHotUpdateCompileError => failBuildOnHotUpdateCompileError;
        public bool RequireAssetBundlesForRelease => requireAssetBundlesForRelease;

        public static NovaBuildProfile LoadOrDefault()
            => AssetDatabase.LoadAssetAtPath<NovaBuildProfile>(AssetPath);

        [MenuItem("Nova/Build/Create Build Profile")]
        public static void CreateDefaultProfile()
        {
            var existing = AssetDatabase.LoadAssetAtPath<NovaBuildProfile>(AssetPath);
            if (existing != null)
            {
                Selection.activeObject = existing;
                EditorGUIUtility.PingObject(existing);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(AssetPath) ?? "Assets/Nova/Config");
            var profile = CreateInstance<NovaBuildProfile>();
            profile.requireHybridClrForIl2Cpp = PlayerBuilder.IsHybridClrEnabled();
            AssetDatabase.CreateAsset(profile, AssetPath);
            AssetDatabase.SaveAssets();
            Selection.activeObject = profile;
            EditorGUIUtility.PingObject(profile);
            Debug.Log($"[Nova] Build profile created at {AssetPath}");
        }
    }
}
#endif
