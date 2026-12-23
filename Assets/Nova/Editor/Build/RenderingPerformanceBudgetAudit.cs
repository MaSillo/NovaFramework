#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Nova.Framework.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Nova.Editor.Build
{
    /// <summary>Read-only scene content estimates and runtime-budget configuration checks.</summary>
    public static class RenderingPerformanceBudgetAudit
    {
        public const string ReportPath = "Library/Nova/rendering-budget-audit.json";

        [Serializable]
        public sealed class SceneSummary
        {
            public string ScenePath;
            public int VfxComponents;
            public int ParticleSystems;
            public long ConfiguredParticleCapacity;
            public int Renderers;
            public int TransparentRenderers;
            public int UniqueMaterials;
            public long Triangles;
            public long Vertices;
        }

        [Serializable]
        public sealed class Finding
        {
            public string Rule;
            public string Level;
            public string ScenePath;
            public string Metric;
            public long Value;
            public long Limit;
            public string Message;
        }

        [Serializable]
        public sealed class Report
        {
            public string GeneratedAtUtc = DateTime.UtcNow.ToString("O");
            public string ProfilePath;
            public bool UsedDefaultProfile;
            public int ScenesInspected;
            public int Warnings;
            public int Errors;
            public string Interpretation =
                "Scene geometry and component counts are conservative editor estimates from enabled Build Settings scenes. " +
                "They do not predict visibility, GPU overdraw, actual draw calls, runtime-spawned objects, or device performance. " +
                "Draw calls, SetPass calls, triangles, vertices, and active VFX require runtime sampling on target devices.";
            public List<SceneSummary> Scenes = new List<SceneSummary>();
            public List<Finding> Findings = new List<Finding>();

            internal void Add(string rule, string scene, string metric, long value, long limit,
                string message, bool error = false)
            {
                if (error) Errors++;
                else Warnings++;
                Findings.Add(new Finding
                {
                    Rule = rule,
                    Level = error ? "Error" : "Warning",
                    ScenePath = scene ?? string.Empty,
                    Metric = metric ?? string.Empty,
                    Value = value,
                    Limit = limit,
                    Message = message
                });
            }
        }

        [MenuItem("Nova/Rendering/Audit Mobile Performance Budgets")]
        public static void AuditBuildScenes()
        {
            var report = InspectBuildScenes();
            Directory.CreateDirectory(Path.GetDirectoryName(ReportPath) ?? "Library/Nova");
            File.WriteAllText(ReportPath, JsonUtility.ToJson(report, true));

            var summary = $"[Nova] 移动端渲染预算审计：检查 {report.ScenesInspected} 个构建场景，" +
                          $"{report.Errors} 错误，{report.Warnings} 提示。报告 {ReportPath}";
            if (report.Errors > 0) Debug.LogError(summary);
            else if (report.Warnings > 0) Debug.LogWarning(summary);
            else Debug.Log(summary);
            foreach (var finding in report.Findings.Take(20))
                Debug.LogWarning($"[{finding.Level}][{finding.Rule}] {finding.ScenePath} {finding.Metric}: {finding.Message}");
        }

        public static Report InspectBuildScenes()
        {
            var report = new Report();
            var profile = ResolveProfile(report, out var ownsProfile);
            try
            {
                var buildScenes = EditorBuildSettings.scenes
                    .Where(scene => scene.enabled && !string.IsNullOrWhiteSpace(scene.path))
                    .Select(scene => scene.path.Replace('\\', '/'))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (buildScenes.Length == 0)
                {
                    report.Add("PERF_NO_BUILD_SCENES", string.Empty, "BuildScenes", 0, 1,
                        "没有启用的 Build Settings 场景，场景预算无法检查。", profile.FailBuildOnExceeded);
                    return report;
                }

                foreach (var path in buildScenes)
                {
                    SceneSummary scene;
                    try
                    {
                        scene = InspectScene(path);
                    }
                    catch (Exception exception)
                    {
                        report.Add("PERF_SCENE_UNREADABLE", path, "Scene", 0, 0,
                            $"无法只读检查该场景：{exception.GetType().Name}: {exception.Message}", profile.FailBuildOnExceeded);
                        continue;
                    }

                    report.Scenes.Add(scene);
                    report.ScenesInspected++;
                    EvaluateScene(profile, scene, report);
                }
            }
            finally
            {
                if (ownsProfile && profile) UnityEngine.Object.DestroyImmediate(profile);
            }
            return report;
        }

        /// <summary>Inspects one build scene while preserving the existing open and unsaved scenes.</summary>
        public static SceneSummary InspectScene(string scenePath)
        {
            if (string.IsNullOrWhiteSpace(scenePath)) throw new ArgumentException("Scene path is empty.", nameof(scenePath));
            var path = scenePath.Replace('\\', '/');
            var previousActive = SceneManager.GetActiveScene();
            var scene = SceneManager.GetSceneByPath(path);
            var openedByAudit = !scene.IsValid() || !scene.isLoaded;
            try
            {
                if (openedByAudit) scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                if (!scene.IsValid() || !scene.isLoaded)
                    throw new InvalidOperationException("Unity did not return a loaded scene.");
                return InspectLoadedScene(scene);
            }
            finally
            {
                if (openedByAudit && scene.IsValid() && scene.isLoaded)
                    EditorSceneManager.CloseScene(scene, true);
                if (previousActive.IsValid() && previousActive.isLoaded &&
                    SceneManager.GetActiveScene() != previousActive)
                    SceneManager.SetActiveScene(previousActive);
            }
        }

        private static SceneSummary InspectLoadedScene(Scene scene)
        {
            var summary = new SceneSummary { ScenePath = scene.path };
            var materials = new HashSet<Material>();
            foreach (var root in scene.GetRootGameObjects())
            {
                summary.VfxComponents += root.GetComponentsInChildren<NovaEffectItem>().Length;
                foreach (var particle in root.GetComponentsInChildren<ParticleSystem>())
                {
                    summary.ParticleSystems++;
                    summary.ConfiguredParticleCapacity += Math.Max(0, particle.main.maxParticles);
                }

                foreach (var renderer in root.GetComponentsInChildren<Renderer>())
                {
                    if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                    summary.Renderers++;
                    var rendererIsTransparent = false;
                    foreach (var material in renderer.sharedMaterials)
                    {
                        if (!material) continue;
                        materials.Add(material);
                        var shader = material.shader;
                        var queue = material.renderQueue >= 0 ? material.renderQueue : shader ? shader.renderQueue : -1;
                        if (queue >= 3000 || (shader && string.Equals(
                                material.GetTag("RenderType", false, string.Empty), "Transparent", StringComparison.OrdinalIgnoreCase)))
                            rendererIsTransparent = true;
                    }
                    if (rendererIsTransparent) summary.TransparentRenderers++;

                    Mesh mesh = null;
                    if (renderer is SkinnedMeshRenderer skinned) mesh = skinned.sharedMesh;
                    else if (renderer is MeshRenderer meshRenderer)
                    {
                        var filter = meshRenderer.GetComponent<MeshFilter>();
                        if (filter) mesh = filter.sharedMesh;
                    }
                    if (!mesh) continue;
                    summary.Vertices += mesh.vertexCount;
                    for (var subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
                        summary.Triangles += (long)mesh.GetIndexCount(subMesh) / 3L;
                }
            }
            summary.UniqueMaterials = materials.Count;
            return summary;
        }

        private static NovaRenderBudgetProfile ResolveProfile(Report report, out bool ownsProfile)
        {
            var paths = AssetDatabase.FindAssets("t:NovaRenderBudgetProfile")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => !string.IsNullOrEmpty(path))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            var profile = paths.Length > 0 ? AssetDatabase.LoadAssetAtPath<NovaRenderBudgetProfile>(paths[0]) : null;
            ownsProfile = !profile;
            report.UsedDefaultProfile = ownsProfile;
            if (profile)
            {
                report.ProfilePath = paths[0];
                if (paths.Length > 1)
                    report.Add("PERF_MULTIPLE_PROFILES", paths[0], "BudgetProfile", paths.Length, 1,
                        $"发现 {paths.Length} 个预算配置。当前审计使用路径排序后的第一个配置 '{paths[0]}'，请保留一个明确配置或改用独立审计入口。");
                return profile;
            }

            report.ProfilePath = "<Nova defaults>";
            return ScriptableObject.CreateInstance<NovaRenderBudgetProfile>();
        }

        private static void EvaluateScene(NovaRenderBudgetProfile profile, SceneSummary scene, Report report)
        {
            Add(profile, report, scene, "VfxComponents", scene.VfxComponents, profile.MaxVfxComponentsPerScene,
                "减少场景内的 NovaEffectItem 挂载点，或改由集中管理的系统按需创建。");
            Add(profile, report, scene, "ParticleSystems", scene.ParticleSystems, profile.MaxParticleSystemsPerScene,
                "复用粒子系统、合并低成本装饰，或按画质档裁剪组件。");
            Add(profile, report, scene, "ConfiguredParticleCapacity", scene.ConfiguredParticleCapacity,
                profile.MaxConfiguredParticleCapacityPerScene,
                "调低 ParticleSystem.main.maxParticles。该值是配置容量总和，不是同一帧的真实粒子数。");
            Add(profile, report, scene, "Renderers", scene.Renderers, profile.MaxRenderersPerScene,
                "裁剪不可见物件，合并静态网格，并核对 LOD 与遮挡设置。");
            Add(profile, report, scene, "TransparentRenderers", scene.TransparentRenderers,
                profile.MaxTransparentRenderersPerScene,
                "检查透明物件覆盖面积、排序和相机可见性。该数量只能提示 overdraw 风险，不能测量 GPU overdraw。");
            Add(profile, report, scene, "UniqueMaterials", scene.UniqueMaterials, profile.MaxMaterialsPerScene,
                "减少材质变体并共享兼容材质，检查 Renderer 的材质槽数量。");
            Add(profile, report, scene, "Triangles", scene.Triangles, profile.MaxTrianglesPerScene,
                "检查 Mesh、SkinnedMeshRenderer 和 LOD。统计包含当前启用对象引用的全部 LOD Renderer，属于保守估算。");
            Add(profile, report, scene, "Vertices", scene.Vertices, profile.MaxVerticesPerScene,
                "检查 Mesh、SkinnedMeshRenderer 和 LOD。实际顶点负载需在设备上采样。");
        }

        private static void Add(NovaRenderBudgetProfile profile, Report report, SceneSummary scene,
            string metric, long value, long limit, string action)
        {
            if (limit <= 0) return;
            var warningThreshold = Math.Max(1L, (long)Math.Ceiling(limit * (double)profile.WarningRatio));
            if (value < warningThreshold) return;
            var exceeded = value > limit;
            var error = exceeded && profile.FailBuildOnExceeded;
            var rule = exceeded ? "PERF_BUDGET_EXCEEDED" : "PERF_BUDGET_NEAR_LIMIT";
            var message = exceeded
                ? $"{metric} 为 {value}，超过配置预算 {limit}。{action}"
                : $"{metric} 为 {value}，接近配置预算 {limit}。{action}";
            report.Add(rule, scene.ScenePath, metric, value, limit, message, error);
        }
    }
}
#endif
