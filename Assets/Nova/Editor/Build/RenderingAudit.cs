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
    /// <summary>只读巡检。扫描包含未激活的子对象，实时光照预算仅统计当前启用项。</summary>
    public static class RenderingAudit
    {
        public const string ReportPath = "Library/Nova/rendering-audit.json";
        public const int LargeMeshVertices = 20000;
        public const int LargeGroupVertices = 50000;
        public const int LargeGroupRenderers = 64;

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
            public string Scope;
            public int Roots, Renderers, ShadowCasters, LodGroups;
            public int Cameras;
            public long MeshVertices;
            public int Lights, RealtimeLights, RealtimeShadowLights;
            public int LightProbeGroups, ReflectionProbes, Warnings, Errors;
            public List<Finding> Findings = new List<Finding>();

            internal void Add(string rule, string target, string message, bool error = false)
            {
                if (error) Errors++;
                else Warnings++;
                Findings.Add(new Finding
                {
                    Rule = rule, Level = error ? "Error" : "Warning", Target = target, Message = message
                });
            }
        }

        [MenuItem("Nova/Rendering/Audit Active Scene")]
        public static void AuditActiveScene() => Publish(InspectActiveScene());

        [MenuItem("Nova/Rendering/Audit Startup Scene")]
        public static void AuditStartupScene()
        {
            var path = PlayerBuilder.DefaultStartupScene;
            if (!File.Exists(path)) throw new FileNotFoundException("Nova startup scene was not found.", path);
            var scene = SceneManager.GetSceneByPath(path);
            var openedForAudit = !scene.isLoaded;
            if (openedForAudit) scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                Publish(Scan(scene.GetRootGameObjects(), path));
            }
            finally
            {
                if (openedForAudit && scene.IsValid()) EditorSceneManager.CloseScene(scene, true);
            }
        }

        [MenuItem("Nova/Rendering/Audit Selection")]
        public static void AuditSelection() => Publish(Inspect(Selection.gameObjects));

        [MenuItem("Nova/Rendering/Audit Selection", true)]
        private static bool CanAuditSelection() => Selection.gameObjects.Length != 0;

        public static Report InspectActiveScene()
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("没有已加载的活动场景。");
            var scope = string.IsNullOrEmpty(scene.path) ? scene.name : scene.path;
            return Scan(scene.GetRootGameObjects(), scope);
        }

        /// <summary>支持场景物体、Prefab 或模型资源。包含父子重叠的选择只统计一次。</summary>
        public static Report Inspect(params GameObject[] roots) => Scan(roots, "Selection");

        public static void WriteReport(Report report, string path = ReportPath)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonUtility.ToJson(report, true), new UTF8Encoding(false));
        }

        private static Report Scan(GameObject[] input, string scope)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            var report = new Report { Scope = scope };
            var selected = new HashSet<GameObject>(input);
            var visited = new HashSet<GameObject>();
            var cameras = new HashSet<Camera>();
            foreach (var root in input)
            {
                if (root == null || !visited.Add(root)) continue;
                var parent = root.transform.parent;
                while (parent != null && !selected.Contains(parent.gameObject)) parent = parent.parent;
                if (parent != null) continue;
                report.Roots++;
                InspectRoot(root, report);
                foreach (var camera in root.GetComponentsInChildren<Camera>(true))
                    if (camera) cameras.Add(camera);
            }
            InspectCameras(cameras, scope, report);
            if (report.RealtimeShadowLights > 1)
                report.Add("LIGHT_SHADOW_BUDGET", scope,
                    $"有 {report.RealtimeShadowLights} 盏实时或混合灯生成阴影，建议在目标设备检查阴影贴图渲染开销。");
            if (report.RealtimeLights > 4)
                report.Add("LIGHT_BUDGET", scope,
                    $"有 {report.RealtimeLights} 盏实时或混合灯，检查重叠范围和剔除层。");
            return report;
        }

        private static void InspectCameras(IEnumerable<Camera> input, string scope, Report report)
        {
            var cameras = input.Where(camera => camera && camera.enabled && camera.gameObject.activeInHierarchy)
                .ToArray();
            report.Cameras = cameras.Length;
            for (var i = 0; i < cameras.Length; i++)
            {
                var camera = cameras[i];
                var path = ObjectPath(camera.transform);
                if (camera.cullingMask == 0)
                    report.Add("CAMERA_EMPTY_MASK", path, "相机 Culling Mask 为空，不会渲染场景图层。");

                for (var j = i + 1; j < cameras.Length; j++)
                {
                    var other = cameras[j];
                    if (Mathf.Abs(camera.depth - other.depth) > 0.001f ||
                        camera.targetDisplay != other.targetDisplay ||
                        (camera.cullingMask & other.cullingMask) == 0 ||
                        !Approximately(camera.rect, other.rect))
                        continue;

                    report.Add("CAMERA_DEPTH_OVERLAP", path + " | " + ObjectPath(other.transform),
                        $"启用相机 {camera.name} 与 {other.name} 的深度、视口和图层重叠。请检查 Clear Flags、URP Camera Stack 与预期合成顺序。");
                }
            }
        }

        private static bool Approximately(Rect a, Rect b)
        {
            return Mathf.Abs(a.x - b.x) < 0.001f && Mathf.Abs(a.y - b.y) < 0.001f &&
                   Mathf.Abs(a.width - b.width) < 0.001f && Mathf.Abs(a.height - b.height) < 0.001f;
        }

        private static void InspectRoot(GameObject root, Report report)
        {
            var covered = new HashSet<Renderer>();
            foreach (var group in root.GetComponentsInChildren<LODGroup>(true))
            {
                report.LodGroups++;
                AddLodRenderers(group, covered);
            }
            // 只选中模型的部分子节点时，仍认可祖先 LODGroup 的引用。
            if (root.transform.parent != null)
                foreach (var group in root.transform.parent.GetComponentsInParent<LODGroup>(true))
                    AddLodRenderers(group, covered);

            long ungroupedVertices = 0;
            var ungroupedRenderers = 0;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                report.Renderers++;
                var path = ObjectPath(renderer.transform);
                var materials = renderer.sharedMaterials;
                if (materials.Length == 0 && (renderer is MeshRenderer || renderer is SkinnedMeshRenderer))
                    report.Add("MATERIAL_MISSING", path, "没有材质槽，请检查网格材质引用。", true);
                var allTransparent = materials.Length != 0;
                for (var i = 0; i < materials.Length; i++)
                {
                    var material = materials[i];
                    if (material == null)
                    {
                        allTransparent = false;
                        report.Add("MATERIAL_MISSING", path, $"材质槽 {i} 为空。", true);
                        continue;
                    }
                    var shader = material.shader;
                    if (shader == null || shader.name == "Hidden/InternalErrorShader")
                        report.Add("SHADER_MISSING", path, $"材质槽 {i} 的 {material.name} 缺少有效 Shader。", true);
                    else if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null && !shader.isSupported)
                        report.Add("SHADER_UNSUPPORTED", path, $"{shader.name} 在当前图形设备上不受支持。");
                    allTransparent &= material.renderQueue >= (int)RenderQueue.Transparent;
                }

                if (renderer.enabled && renderer.gameObject.activeInHierarchy &&
                    renderer.shadowCastingMode != ShadowCastingMode.Off)
                {
                    report.ShadowCasters++;
                    if (allTransparent)
                        report.Add("SHADOW_TRANSPARENT", path, "透明队列物体开启投影，检查该效果是否需要阴影。");
                    if (renderer.shadowCastingMode == ShadowCastingMode.TwoSided)
                        report.Add("SHADOW_TWO_SIDED", path, "启用了双面投影，检查是否可以使用单面投影。");
                }

                Mesh mesh = null;
                if (renderer is SkinnedMeshRenderer skin) mesh = skin.sharedMesh;
                else if (renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter))
                    mesh = filter.sharedMesh;
                if (mesh == null) continue;
                report.MeshVertices += mesh.vertexCount;
                if (covered.Contains(renderer)) continue;
                ungroupedRenderers++;
                ungroupedVertices += mesh.vertexCount;
                if (mesh.vertexCount >= LargeMeshVertices)
                    report.Add("LOD_LARGE_MESH", path, $"{mesh.vertexCount} 个顶点未纳入有效 LODGroup，检查远景简化。");
            }
            if (ungroupedRenderers >= LargeGroupRenderers ||
                (ungroupedRenderers > 1 && ungroupedVertices >= LargeGroupVertices))
                report.Add("LOD_LARGE_GROUP", ObjectPath(root.transform),
                    $"{ungroupedRenderers} 个网格共 {ungroupedVertices} 个顶点未纳入 LOD，检查分区、剔除或远景合并。");

            foreach (var light in root.GetComponentsInChildren<Light>(true))
            {
                report.Lights++;
                if (!light.isActiveAndEnabled || light.lightmapBakeType == LightmapBakeType.Baked) continue;
                report.RealtimeLights++;
                if (light.cullingMask == 0)
                    report.Add("LIGHT_EMPTY_MASK", ObjectPath(light.transform), "灯光没有照亮任何图层。");
                if (light.shadows == LightShadows.None) continue;
                report.RealtimeShadowLights++;
                if (light.type == LightType.Point)
                    report.Add("SHADOW_POINT", ObjectPath(light.transform), "实时点光源投影需要多个方向的阴影贴图，建议检查预算。");
            }
            foreach (var probe in root.GetComponentsInChildren<ReflectionProbe>(true))
            {
                report.ReflectionProbes++;
                if (probe.mode == ReflectionProbeMode.Realtime && probe.refreshMode == ReflectionProbeRefreshMode.EveryFrame)
                    report.Add("PROBE_EVERY_FRAME", ObjectPath(probe.transform), "反射探针每帧刷新，考虑按需刷新或烘焙。");
                if (probe.mode == ReflectionProbeMode.Custom && probe.customBakedTexture == null)
                    report.Add("PROBE_NO_TEXTURE", ObjectPath(probe.transform), "自定义反射探针未设置贴图。");
            }
            foreach (var group in root.GetComponentsInChildren<LightProbeGroup>(true))
            {
                report.LightProbeGroups++;
                var positions = group.probePositions;
                if (positions == null || positions.Length == 0)
                    report.Add("PROBE_EMPTY_GROUP", ObjectPath(group.transform), "光照探针组没有探针。");
            }
        }

        private static void AddLodRenderers(LODGroup group, HashSet<Renderer> covered)
        {
            if (!group.enabled) return;
            foreach (var lod in group.GetLODs())
                foreach (var renderer in lod.renderers)
                    if (renderer != null) covered.Add(renderer);
        }

        private static string ObjectPath(Transform transform)
        {
            var path = string.Empty;
            var root = transform.root.gameObject;
            while (transform != null)
            {
                path = $"/{transform.name}[{transform.GetSiblingIndex()}]" + path;
                transform = transform.parent;
            }
            var source = EditorUtility.IsPersistent(root) ? AssetDatabase.GetAssetPath(root) : root.scene.path;
            return source + path;
        }

        private static void Publish(Report report)
        {
            WriteReport(report);
            var text = new StringBuilder($"[Nova] 渲染巡检 {report.Scope}，{report.Renderers} 个 Renderer，" +
                $"{report.Errors} 错误，{report.Warnings} 提示。报告 {ReportPath}");
            for (var i = 0; i < Math.Min(15, report.Findings.Count); i++)
            {
                var item = report.Findings[i];
                text.Append($"\n[{item.Level}][{item.Rule}] {item.Target} — {item.Message}");
            }
            if (report.Errors != 0) Debug.LogError(text.ToString());
            else if (report.Warnings != 0) Debug.LogWarning(text.ToString());
            else Debug.Log(text.ToString());
        }
    }
}
#endif
