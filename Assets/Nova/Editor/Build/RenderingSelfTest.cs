#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Text;
using Nova.Framework.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Nova.Editor.Build
{
    /// <summary>Runtime diagnostics smoke test and editor readout for Nova rendering metrics.</summary>
    public static class RenderingSelfTest
    {
        private static readonly List<string> Pass = new List<string>();
        private static readonly List<string> Fail = new List<string>();

        [MenuItem("Nova/AI/Self-Test Rendering Diagnostics")]
        public static void RunAll()
        {
            Pass.Clear();
            Fail.Clear();

            RenderDiagnosticsService diagnostics = null;
            try
            {
                diagnostics = new RenderDiagnosticsService();
                Check("diagnostics.created", !diagnostics.IsDisposed, "服务未创建");

                diagnostics.Tick(1f / 60f);
                diagnostics.Tick(1f / 60f);
                var snapshot = diagnostics.Capture();

                Check("frame_samples_recorded", diagnostics.SampleCount == 2,
                    "期望记录 2 帧，实际 " + diagnostics.SampleCount);
                Check("frame_time_positive", snapshot.AverageFrameTimeMilliseconds > 0f,
                    "平均帧耗时没有记录");
                Check("fps_from_samples", snapshot.FramesPerSecond > 59f && snapshot.FramesPerSecond < 61f,
                    "60 FPS 样本换算错误：" + snapshot.FramesPerSecond);
                Check("display_metrics", snapshot.ScreenWidth >= 0 && snapshot.ScreenHeight >= 0,
                    "屏幕分辨率为负数");
                Check("device_metadata", snapshot.DeviceModel != null && snapshot.GraphicsApi != null,
                    "设备信息为空");
                Check("memory_metrics", snapshot.TotalAllocatedMemoryBytes >= 0 && snapshot.ManagedUsedMemoryBytes >= 0,
                    "内存指标为负数");

                diagnostics.Tick(float.NaN);
                diagnostics.Tick(float.PositiveInfinity);
                diagnostics.Tick(0f);
                diagnostics.Tick(-1f);
                Check("invalid_delta_ignored", diagnostics.SampleCount == 2,
                    "NaN 或负帧时不应写入采样窗口");

                var reportSnapshot = diagnostics.Capture();
                Debug.Log("[RenderingSelfTest] " + FormatSnapshot(reportSnapshot));
                diagnostics.Tick(1f);
                for (var i = 0; i < 60; i++) diagnostics.Tick(1f / 50f);
                var recent = diagnostics.Capture();
                Check("rolling_window", diagnostics.SampleCount == 60 &&
                      Mathf.Abs(recent.PeakFrameTimeMilliseconds - 20f) < 0.01f &&
                      Mathf.Abs(recent.AverageFrameTimeMilliseconds - 20f) < 0.01f,
                    "60 帧窗口没有淘汰过期峰值");
                using (var basic = new RenderDiagnosticsService(false))
                {
                    var empty = basic.Capture();
                    Check("counters_optional", !empty.HasCpuFrameTime && !empty.HasGpuFrameTime &&
                          !empty.HasDrawCallCounter && !empty.HasSetPassCounter && empty.Triangles == -1 &&
                          empty.Batches == -1 && empty.Vertices == -1 && empty.FramesPerSecond == 0,
                        "关闭采样时不能产生有效计数器值");
                    basic.Dispose();
                    basic.Tick(0.1f);
                    Check("dispose_idempotent", basic.IsDisposed && basic.SampleCount == 0,
                        "已释放的服务仍在记录采样");
                }
                CheckRenderingAudit(diagnostics);
            }
            catch (Exception ex)
            {
                Fail.Add("exception: " + ex);
            }
            finally
            {
                diagnostics?.Dispose();
            }

            Report();
        }

        private static void CheckRenderingAudit(RenderDiagnosticsService diagnostics)
        {
            var preview = EditorSceneManager.NewPreviewScene();
            GameObject root = null;
            Mesh mesh = null;
            try
            {
                root = EditorUtility.CreateGameObjectWithHideFlags("NovaAuditFixture", HideFlags.HideAndDontSave);
                SceneManager.MoveGameObjectToScene(root, preview);
                var child = EditorUtility.CreateGameObjectWithHideFlags("Mesh", HideFlags.HideAndDontSave);
                SceneManager.MoveGameObjectToScene(child, preview);
                child.transform.SetParent(root.transform, false);
                var overlay = root.AddComponent<RenderDiagnosticsOverlay>();
                var script = MonoScript.FromMonoBehaviour(overlay);
                Check("overlay_monoscript", script != null && script.GetClass() == typeof(RenderDiagnosticsOverlay),
                    "诊断组件无法序列化为同名 MonoScript");
                overlay.Bind(diagnostics);
                overlay.Visible = false;
                UnityEngine.Object.DestroyImmediate(overlay);
                Check("overlay_shared_lifetime", !diagnostics.IsDisposed, "面板销毁时释放了外部共享服务");

                mesh = new Mesh { vertices = new Vector3[RenderingAudit.LargeMeshVertices] };
                child.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = child.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = new Material[] { null };
                renderer.shadowCastingMode = ShadowCastingMode.TwoSided;
                var light = root.AddComponent<Light>();
                light.type = LightType.Point;
                light.lightmapBakeType = LightmapBakeType.Realtime;
                light.shadows = LightShadows.Hard;
                root.AddComponent<ReflectionProbe>().mode = ReflectionProbeMode.Custom;
                root.AddComponent<Camera>().cullingMask = 1 << 0;
                child.AddComponent<Camera>().cullingMask = 1 << 0;
                var report = RenderingAudit.Inspect(child, root, root);
                Check("audit_overlapping_roots", report.Roots == 1 && report.Renderers == 1 &&
                      report.Lights == 1 && report.ReflectionProbes == 1 && report.Cameras == 2,
                    "父子重叠选择重复统计，或相机数量未统计");
                Check("audit_camera_depth_overlap", report.Findings.Exists(x => x.Rule == "CAMERA_DEPTH_OVERLAP"),
                    "未检测到相同深度、视口与图层下的相机组合风险");
                Check("audit_missing_material", report.Findings.Exists(x =>
                        x.Rule == "MATERIAL_MISSING" && x.Level == "Error" && x.Target.Contains("Mesh[")),
                    "缺少材质时应输出错误和对象路径");
                Check("audit_shadow_hints", report.Findings.Exists(x => x.Rule == "SHADOW_TWO_SIDED") &&
                      report.Findings.Exists(x => x.Rule == "SHADOW_POINT"), "未检测到双面投影或实时点光源投影");
                Check("audit_empty_probe", report.Findings.Exists(x => x.Rule == "PROBE_NO_TEXTURE"),
                    "未检测到自定义反射探针贴图缺失");
                Check("audit_large_mesh", report.Findings.Exists(x => x.Rule == "LOD_LARGE_MESH"),
                    "大网格缺少 LOD 时没有提示");
                var group = root.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(0.1f, new Renderer[] { renderer }) });
                var covered = RenderingAudit.Inspect(child);
                Check("audit_parent_lod", !covered.Findings.Exists(x => x.Rule == "LOD_LARGE_MESH"),
                    "部分选择时未识别父级 LODGroup 引用");
                var copy = JsonUtility.FromJson<RenderingAudit.Report>(JsonUtility.ToJson(report));
                Check("audit_json_roundtrip", copy.Errors == report.Errors && copy.Warnings == report.Warnings &&
                      copy.Findings.Count == report.Findings.Count, "巡检报告序列化后丢失结果");
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
                if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        private static string FormatSnapshot(RenderDiagnosticsSnapshot snapshot)
        {
            return string.Format(
                "FPS={0:0.0} frameMs={1:0.00} peakMs={2:0.00} drawCalls={3} setPass={4} " +
                "memoryMB={5:0.0} managedMB={6:0.0} resolution={7}x{8} quality={9} device={10} api={11}",
                snapshot.FramesPerSecond,
                snapshot.AverageFrameTimeMilliseconds,
                snapshot.PeakFrameTimeMilliseconds,
                snapshot.HasDrawCallCounter ? snapshot.DrawCalls.ToString() : "n/a",
                snapshot.HasSetPassCounter ? snapshot.SetPassCalls.ToString() : "n/a",
                snapshot.TotalAllocatedMemoryBytes / (1024f * 1024f),
                snapshot.ManagedUsedMemoryBytes / (1024f * 1024f),
                snapshot.ScreenWidth,
                snapshot.ScreenHeight,
                snapshot.QualityName,
                snapshot.DeviceModel,
                snapshot.GraphicsApi);
        }

        private static void Check(string name, bool condition, string detail)
        {
            if (condition) Pass.Add(name);
            else Fail.Add(name + (string.IsNullOrEmpty(detail) ? string.Empty : " — " + detail));
        }

        private static void Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine("========== Nova Rendering Diagnostics Self-Test ==========");
            sb.AppendLine("通过 " + Pass.Count + " 项，失败 " + Fail.Count + " 项");

            if (Fail.Count > 0)
            {
                sb.AppendLine("--- 失败 ---");
                foreach (var item in Fail) sb.AppendLine("  ✗ " + item);
                if (Application.isBatchMode) throw new InvalidOperationException(sb.ToString());
                Debug.LogError("[RenderingSelfTest]\n" + sb);
                return;
            }

            foreach (var item in Pass) sb.AppendLine("  ✓ " + item);
            Debug.Log("[RenderingSelfTest]\n" + sb);
        }
    }
}
#endif
