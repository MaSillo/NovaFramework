#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Nova.Editor.Build
{
    /// <summary>只读检查活动场景的光照、探针、LOD 与遮挡剔除工作流，并应用移动端建议预算。</summary>
    public static class SceneLightingAudit
    {
        public const string ReportPath = "Library/Nova/scene-lighting-audit.json";
        public const int MobileRendererWarning = 200;
        public const int MobileReflectionProbeWarning = 4;
        public const int MobileRealtimeReflectionProbeWarning = 1;
        public const int MobileReflectionResolutionWarning = 256;
        public const int MobileLightProbePositionWarning = 512;
        public const int MobileLightmapCountWarning = 4;
        public const int MobileLightmapSizeWarning = 2048;

        [Serializable]
        public sealed class Finding
        {
            public string Rule;
            public string Level;
            public string Target;
            public string Message;
        }

        [Serializable]
        public sealed class Report
        {
            public string GeneratedAtUtc = DateTime.UtcNow.ToString("O");
            public string ScenePath;
            public string BuildTarget;
            public bool SceneDirty;
            public int Renderers;
            public int ActiveRenderers;
            public int StaticGiRenderers;
            public int BakedRenderers;
            public int LightProbeRenderers;
            public int ReflectionProbes;
            public int ActiveReflectionProbes;
            public int RealtimeReflectionProbes;
            public int MaxReflectionProbeResolution;
            public int LightProbeGroups;
            public int LightProbePositions;
            public int LodGroups;
            public int Lights;
            public int ActiveRealtimeOrMixedLights;
            public int ActiveShadowLights;
            public int OcclusionAreas;
            public int OccluderStaticObjects;
            public int OccludeeStaticObjects;
            public bool LightingSettingsFound;
            public bool BakedGiEnabled;
            public bool RealtimeGiEnabled;
            public bool AutoGenerateLighting;
            public bool LightingDataAssetFound;
            public string LightingDataAssetPath;
            public float LightmapResolution;
            public int LightmapMaxSize;
            public int LightmapCount;
            public int OcclusionDataBytes;
            public bool OcclusionBakeRunning;
            public int Warnings;
            public int Errors;
            public string ScopeNote =
                "组件数据来自指定已加载场景。LightmapSettings 和 StaticOcclusionCulling 的运行时编辑器状态是 Unity 当前已加载数据视图。报告是只读建议，须在目标设备和最终场景加载组合中复核。";
            public List<Finding> Findings = new List<Finding>();

            internal void Add(string rule, string target, string message, bool error = false)
            {
                if (error) Errors++;
                else Warnings++;
                Findings.Add(new Finding
                {
                    Rule = rule,
                    Level = error ? "Error" : "Warning",
                    Target = target,
                    Message = message
                });
            }
        }

        [MenuItem("Nova/Rendering/Audit Active Scene Lighting (Mobile Budget)")]
        public static void AuditActiveScene() => Publish(InspectActiveScene());

        public static Report InspectActiveScene() => InspectScene(SceneManager.GetActiveScene());

        /// <summary>
        /// Inspects one loaded scene without making it active or saving it. Loaded lightmap and
        /// occlusion data remain Unity's current multi-scene view and are identified as such in ScopeNote.
        /// </summary>
        public static Report InspectScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("指定场景无效或尚未加载，无法进行光照审计。");

            var report = new Report
            {
                ScenePath = string.IsNullOrEmpty(scene.path) ? scene.name : scene.path,
                BuildTarget = EditorUserBuildSettings.activeBuildTarget.ToString(),
                SceneDirty = scene.isDirty
            };

            var roots = scene.GetRootGameObjects();
            foreach (var root in roots)
            {
                if (!root) continue;
                InspectRoot(root, report);
            }

            InspectLightingSettings(scene, report);
            InspectLoadedLightingData(report);
            InspectBudgets(report);
            return report;
        }

        public static void WriteReport(Report report, string path = ReportPath)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonUtility.ToJson(report, true), new UTF8Encoding(false));
        }

        private static void InspectRoot(GameObject root, Report report)
        {
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer) continue;
                report.Renderers++;
                if (renderer.enabled && renderer.gameObject.activeInHierarchy) report.ActiveRenderers++;
                if (renderer.lightmapIndex >= 0) report.BakedRenderers++;
                if (renderer.lightProbeUsage != LightProbeUsage.Off) report.LightProbeRenderers++;

                var flags = GameObjectUtility.GetStaticEditorFlags(renderer.gameObject);
                if ((flags & StaticEditorFlags.ContributeGI) != 0) report.StaticGiRenderers++;
            }

            foreach (var probe in root.GetComponentsInChildren<ReflectionProbe>(true))
            {
                if (!probe) continue;
                report.ReflectionProbes++;
                if (probe.enabled && probe.gameObject.activeInHierarchy) report.ActiveReflectionProbes++;
                report.MaxReflectionProbeResolution = Mathf.Max(report.MaxReflectionProbeResolution, probe.resolution);
                if (probe.mode == ReflectionProbeMode.Realtime)
                {
                    report.RealtimeReflectionProbes++;
                    if (probe.enabled && probe.gameObject.activeInHierarchy &&
                        probe.refreshMode == ReflectionProbeRefreshMode.EveryFrame)
                        report.Add("REFLECTION_PROBE_EVERY_FRAME", ObjectPath(probe.transform),
                            "移动端预算检查发现实时反射探针每帧刷新。改为按需刷新、烘焙或减少探针覆盖范围。");
                }
                if (probe.mode == ReflectionProbeMode.Custom && !probe.customBakedTexture)
                    report.Add("REFLECTION_PROBE_MISSING_TEXTURE", ObjectPath(probe.transform),
                        "自定义反射探针没有配置 cubemap。");
            }

            foreach (var group in root.GetComponentsInChildren<LightProbeGroup>(true))
            {
                if (!group) continue;
                report.LightProbeGroups++;
                var positions = group.probePositions;
                var count = positions == null ? 0 : positions.Length;
                report.LightProbePositions += count;
                if (count == 0)
                    report.Add("LIGHT_PROBE_GROUP_EMPTY", ObjectPath(group.transform), "光照探针组没有探针位置。");
                else if (count < 4)
                    report.Add("LIGHT_PROBE_GROUP_SMALL", ObjectPath(group.transform),
                        $"光照探针组只有 {count} 个位置，无法覆盖常见的四面体插值体积。请确认是否为有意的边界布局。");
            }

            foreach (var lodGroup in root.GetComponentsInChildren<LODGroup>(true))
            {
                if (!lodGroup) continue;
                report.LodGroups++;
                InspectLodGroup(lodGroup, report);
            }

            foreach (var light in root.GetComponentsInChildren<Light>(true))
            {
                if (!light) continue;
                report.Lights++;
                if (!light.isActiveAndEnabled || light.lightmapBakeType == LightmapBakeType.Baked) continue;
                report.ActiveRealtimeOrMixedLights++;
                if (light.shadows != LightShadows.None) report.ActiveShadowLights++;
            }

            report.OcclusionAreas += root.GetComponentsInChildren<OcclusionArea>(true).Length;
            foreach (var gameObject in Enumerate(root.transform))
            {
                var flags = GameObjectUtility.GetStaticEditorFlags(gameObject);
                if ((flags & StaticEditorFlags.OccluderStatic) != 0) report.OccluderStaticObjects++;
                if ((flags & StaticEditorFlags.OccludeeStatic) != 0) report.OccludeeStaticObjects++;
            }
        }

        private static void InspectLodGroup(LODGroup group, Report report)
        {
            var path = ObjectPath(group.transform);
            var lods = group.GetLODs();
            if (lods == null || lods.Length == 0)
            {
                report.Add("LOD_GROUP_EMPTY", path, "LODGroup 没有 LOD 层级。", true);
                return;
            }

            var previousThreshold = float.PositiveInfinity;
            for (var i = 0; i < lods.Length; i++)
            {
                var lod = lods[i];
                if (float.IsNaN(lod.screenRelativeTransitionHeight) ||
                    lod.screenRelativeTransitionHeight < 0f || lod.screenRelativeTransitionHeight > 1f)
                    report.Add("LOD_THRESHOLD_INVALID", path,
                        $"LOD{i} 的屏幕相对切换阈值 {lod.screenRelativeTransitionHeight} 不在 0 到 1 范围内。", true);
                else if (lod.screenRelativeTransitionHeight >= previousThreshold)
                    report.Add("LOD_THRESHOLD_ORDER", path,
                        $"LOD{i} 阈值没有比前一级更低，远近层级可能无法按预期切换。", true);
                previousThreshold = lod.screenRelativeTransitionHeight;

                if (lod.renderers == null || lod.renderers.Length == 0)
                {
                    report.Add("LOD_RENDERER_EMPTY", path, $"LOD{i} 没有 Renderer 引用。", true);
                    continue;
                }
                var missing = lod.renderers.Count(renderer => !renderer);
                if (missing > 0)
                    report.Add("LOD_RENDERER_MISSING", path, $"LOD{i} 有 {missing} 个丢失的 Renderer 引用。", true);
            }
        }

        private static void InspectLightingSettings(Scene scene, Report report)
        {
            var settings = Lightmapping.GetLightingSettingsForScene(scene);
            if (!settings)
            {
                if (report.StaticGiRenderers > 0)
                    report.Add("LIGHTING_SETTINGS_MISSING", report.ScenePath,
                        $"有 {report.StaticGiRenderers} 个 Renderer 标记为参与 GI，但场景没有 LightingSettings 资源。");
                return;
            }

            report.LightingSettingsFound = true;
            report.BakedGiEnabled = settings.bakedGI;
            report.RealtimeGiEnabled = settings.realtimeGI;
            report.AutoGenerateLighting = settings.autoGenerate;
            report.LightmapResolution = settings.lightmapResolution;
            report.LightmapMaxSize = settings.lightmapMaxSize;
            if (report.StaticGiRenderers > 0 && !settings.bakedGI && !settings.realtimeGI)
                report.Add("LIGHTING_GI_DISABLED", report.ScenePath,
                    $"有 {report.StaticGiRenderers} 个 Renderer 标记为参与 GI，但 Baked GI 和 Realtime GI 均关闭。");
            if (settings.realtimeGI)
                report.Add("LIGHTING_REALTIME_GI", report.ScenePath,
                    "场景启用了 Realtime GI。请在目标移动设备检查 CPU、内存与平台支持，并确认这符合发布需求。");
            if (settings.lightmapMaxSize > MobileLightmapSizeWarning)
                report.Add("LIGHTMAP_ATLAS_LARGE", report.ScenePath,
                    $"Lightmap atlas 最大尺寸为 {settings.lightmapMaxSize}，高于移动端建议检查线 {MobileLightmapSizeWarning}。实际内存取决于 atlas 数量与纹理格式。");
        }

        private static void InspectLoadedLightingData(Report report)
        {
            var maps = LightmapSettings.lightmaps;
            report.LightmapCount = maps == null ? 0 : maps.Length;
            var dataAsset = Lightmapping.lightingDataAsset;
            report.LightingDataAssetFound = dataAsset;
            report.LightingDataAssetPath = dataAsset ? AssetDatabase.GetAssetPath(dataAsset) : string.Empty;
            report.OcclusionBakeRunning = StaticOcclusionCulling.isRunning;
            report.OcclusionDataBytes = Math.Max(0, StaticOcclusionCulling.umbraDataSize);

            if (report.BakedRenderers > 0 && report.LightmapCount == 0)
                report.Add("LIGHTMAP_DATA_MISSING", report.ScenePath,
                    $"{report.BakedRenderers} 个 Renderer 带有 lightmapIndex，但当前 Unity 已加载 lightmap 数据为空。请确认场景烘焙数据已保存并随场景发布。");
            if (report.LightmapCount > 0 && !report.LightingDataAssetFound)
                report.Add("LIGHTING_DATA_ASSET_MISSING", report.ScenePath,
                    "当前已加载 lightmap 数组非空，但没有找到 LightingDataAsset。请检查多场景加载和数据归属。");
            if (report.LightmapCount > MobileLightmapCountWarning)
                report.Add("LIGHTMAP_COUNT_HIGH", report.ScenePath,
                    $"当前已加载 {report.LightmapCount} 张 Lightmap，超过移动端建议检查线 {MobileLightmapCountWarning}。合并与压缩策略应结合场景空间和设备内存评估。");
            if (report.OcclusionBakeRunning)
                report.Add("OCCLUSION_BAKE_RUNNING", report.ScenePath,
                    "遮挡剔除烘焙仍在运行，当前报告中的 occlusion 数据大小可能尚未稳定。");
            else if (report.OcclusionDataBytes == 0 && report.OccluderStaticObjects > 0 && report.OccludeeStaticObjects > 0)
                report.Add("OCCLUSION_DATA_MISSING", report.ScenePath,
                    "场景标记了静态遮挡体和被遮挡体，但 Unity 当前没有已加载的遮挡数据。请确认已烘焙并保存 Occlusion Culling 数据。");
        }

        private static void InspectBudgets(Report report)
        {
            if (report.ActiveRenderers > MobileRendererWarning)
                report.Add("MOBILE_RENDERER_BUDGET", report.ScenePath,
                    $"当前启用 {report.ActiveRenderers} 个 Renderer，高于移动端建议检查线 {MobileRendererWarning}。请使用目标设备 Profiler 确认 CPU、GPU 和批次数。 ");
            if (report.ActiveReflectionProbes > MobileReflectionProbeWarning)
                report.Add("MOBILE_REFLECTION_PROBE_BUDGET", report.ScenePath,
                    $"当前启用 {report.ActiveReflectionProbes} 个反射探针，高于移动端建议检查线 {MobileReflectionProbeWarning}。");
            if (report.RealtimeReflectionProbes >= MobileRealtimeReflectionProbeWarning)
                report.Add("MOBILE_REALTIME_REFLECTION_PROBE", report.ScenePath,
                    $"场景包含 {report.RealtimeReflectionProbes} 个实时反射探针。移动端优先评估烘焙探针或按需刷新。");
            if (report.MaxReflectionProbeResolution > MobileReflectionResolutionWarning)
                report.Add("MOBILE_REFLECTION_RESOLUTION", report.ScenePath,
                    $"反射探针最大分辨率为 {report.MaxReflectionProbeResolution}，高于移动端建议检查线 {MobileReflectionResolutionWarning}。");
            if (report.LightProbePositions > MobileLightProbePositionWarning)
                report.Add("MOBILE_LIGHT_PROBE_BUDGET", report.ScenePath,
                    $"场景有 {report.LightProbePositions} 个光照探针位置，高于移动端建议检查线 {MobileLightProbePositionWarning}。请依据空间覆盖和烘焙插值效果精简布局。");
            if (report.ActiveRealtimeOrMixedLights > 4)
                report.Add("MOBILE_REALTIME_LIGHT_BUDGET", report.ScenePath,
                    $"场景有 {report.ActiveRealtimeOrMixedLights} 盏启用的实时或混合灯，其中 {report.ActiveShadowLights} 盏启用投影。建议减少重叠光照并在设备上测量阴影成本。");
            if (report.ActiveShadowLights > 1)
                report.Add("MOBILE_SHADOW_BUDGET", report.ScenePath,
                    $"有 {report.ActiveShadowLights} 盏启用的实时或混合投影灯。请确认目标质量档下的主光源数量和阴影距离。");
        }

        private static IEnumerable<GameObject> Enumerate(Transform root)
        {
            if (!root) yield break;
            yield return root.gameObject;
            for (var i = 0; i < root.childCount; i++)
                foreach (var child in Enumerate(root.GetChild(i))) yield return child;
        }

        private static string ObjectPath(Transform transform)
        {
            var segments = new Stack<string>();
            var root = transform.root;
            while (transform)
            {
                segments.Push($"{transform.name}[{transform.GetSiblingIndex()}]");
                transform = transform.parent;
            }
            var path = string.Join("/", segments);
            return root.gameObject.scene.path + "/" + path;
        }

        private static void Publish(Report report)
        {
            WriteReport(report);
            var text = new StringBuilder(
                $"[Nova] 场景光照审计 {report.ScenePath}，Renderer {report.Renderers}，Lightmap {report.LightmapCount}，" +
                $"光照探针位置 {report.LightProbePositions}，反射探针 {report.ReflectionProbes}，LODGroup {report.LodGroups}，" +
                $"{report.Errors} 错误，{report.Warnings} 提示。只读报告 {ReportPath}");
            foreach (var finding in report.Findings.Take(20))
                text.Append($"\n[{finding.Level}][{finding.Rule}] {finding.Target} — {finding.Message}");

            if (report.Errors > 0) Debug.LogError(text.ToString());
            else if (report.Warnings > 0) Debug.LogWarning(text.ToString());
            else Debug.Log(text.ToString());
        }
    }
}
#endif
