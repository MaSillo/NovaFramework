using System;
using System.IO;
using System.Linq;
using Nova.Editor.Build;
using Nova.Framework.Rendering;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class RenderingPerformanceBudgetAuditTests
    {
        private string _folder;
        private string _scenePath;
        private string _guardScenePath;
        private Scene _guardScene;
        private Scene _fixtureScene;
        private Object _profile;

        [SetUp]
        public void SetUp()
        {
            _folder = "Assets/__NovaPerformanceAuditTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_folder));
            _scenePath = _folder + "/Fixture.unity";
            _guardScenePath = _folder + "/UnsavedGuard.unity";

            // Start from copies of a saved framework scene so the fixture never needs to
            // replace or save the editor's currently open scene.
            var templatePath = "Assets/Nova/Scenes/NovaStartup.unity";
            File.Copy(templatePath, _scenePath);
            File.Copy(templatePath, _guardScenePath);
            AssetDatabase.ImportAsset(_scenePath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(_guardScenePath, ImportAssetOptions.ForceSynchronousImport);

            _fixtureScene = EditorSceneManager.OpenScene(_scenePath, OpenSceneMode.Additive);
            EditorSceneManager.SetActiveScene(_fixtureScene);
            var root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            root.name = "Budget fixture";
            EditorSceneManager.SaveScene(_fixtureScene, _scenePath);
            EditorSceneManager.CloseScene(_fixtureScene, true);
            _fixtureScene = default;

            _guardScene = EditorSceneManager.OpenScene(_guardScenePath, OpenSceneMode.Additive);
            EditorSceneManager.SetActiveScene(_guardScene);
        }

        [TearDown]
        public void TearDown()
        {
            if (_profile) AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(_profile));
            if (_fixtureScene.IsValid() && _fixtureScene.isLoaded)
                EditorSceneManager.CloseScene(_fixtureScene, true);
            if (_guardScene.IsValid() && _guardScene.isLoaded)
            {
                var roots = _guardScene.GetRootGameObjects();
                foreach (var root in roots)
                    if (root.name == "Unsaved audit guard") Object.DestroyImmediate(root);
                // This is a disposable test-owned additive scene. Closing it discards the
                // unsaved test object without touching scenes that were open before the test.
                EditorSceneManager.CloseScene(_guardScene, true);
            }
            AssetDatabase.DeleteAsset(_folder);
        }

        [Test]
        public void InspectSceneRestoresOpenUnsavedSceneAndActiveScene()
        {
            var guard = new GameObject("Unsaved audit guard");
            SceneManager.MoveGameObjectToScene(guard, _guardScene);
            EditorSceneManager.MarkSceneDirty(_guardScene);
            Assert.That(_guardScene.isDirty, Is.True);
            var loadedSceneCount = SceneManager.sceneCount;

            var summary = RenderingPerformanceBudgetAudit.InspectScene(_scenePath);

            Assert.That(summary.ScenePath, Is.EqualTo(_scenePath));
            Assert.That(summary.Renderers, Is.GreaterThan(0));
            Assert.That(_guardScene.isLoaded, Is.True);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(_guardScene));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(loadedSceneCount));
            Assert.That(_guardScene.isDirty, Is.True);
            Assert.That(_guardScene.GetRootGameObjects().Any(root => root == guard), Is.True);
        }

        [Test]
        public void SceneBudgetWarningRatioAndFailBuildSettingAreHonored()
        {
            _profile = ScriptableObject.CreateInstance<NovaRenderBudgetProfile>();
            var path = _folder + "/Budget.asset";
            AssetDatabase.CreateAsset(_profile, path);
            SetLong("_maxTrianglesPerScene", 12);
            SetFloat("_warningRatio", 0.5f);
            SetBool("_failBuildOnExceeded", false);
            var method = typeof(RenderingPerformanceBudgetAudit).GetMethod("EvaluateScene",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var summary = new RenderingPerformanceBudgetAudit.SceneSummary
            {
                ScenePath = _scenePath,
                Triangles = 18,
            };

            var warningReport = new RenderingPerformanceBudgetAudit.Report();
            method.Invoke(null, new object[] { _profile, summary, warningReport });
            var finding = warningReport.Findings.Single(item => item.Metric == "Triangles");
            Assert.That(finding.Rule, Is.EqualTo("PERF_BUDGET_EXCEEDED"));
            Assert.That(finding.Level, Is.EqualTo("Warning"));
            Assert.That(warningReport.Errors, Is.Zero);

            SetBool("_failBuildOnExceeded", true);
            var errorReport = new RenderingPerformanceBudgetAudit.Report();
            method.Invoke(null, new object[] { _profile, summary, errorReport });
            Assert.That(errorReport.Findings.Single(item => item.Metric == "Triangles").Level, Is.EqualTo("Error"));
            Assert.That(errorReport.Errors, Is.EqualTo(1));
        }

        private void SetLong(string name, long value) => Set(name, property => property.longValue = value);
        private void SetFloat(string name, float value) => Set(name, property => property.floatValue = value);
        private void SetBool(string name, bool value) => Set(name, property => property.boolValue = value);

        private void Set(string name, Action<SerializedProperty> update)
        {
            var serialized = new SerializedObject(_profile);
            update(serialized.FindProperty(name));
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
