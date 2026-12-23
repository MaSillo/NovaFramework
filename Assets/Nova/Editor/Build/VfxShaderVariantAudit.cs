#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Nova.Editor.Build
{
    public static class VfxShaderVariantAudit
    {
        [MenuItem("Nova/Rendering/Audit VFX Shader Variant Coverage")]
        public static void AuditProject()
        {
            var paths = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => !string.IsNullOrEmpty(path))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            var scriptablePipeline = GraphicsSettings.currentRenderPipeline != null;
            var outputPath = VfxShaderVariantCollector.GeneratedRootPath(scriptablePipeline);
            var collection = AssetDatabase.LoadAssetAtPath<ShaderVariantCollection>(outputPath);
            var findings = Audit(paths, collection, scriptablePipeline);
            if (findings.Count == 0)
            {
                Debug.Log($"[Nova] VFX Shader Variant coverage audit passed. Collection '{outputPath}', " +
                          $"{collection.variantCount} variants. Runtime keyword states not present in source prefab materials still require capture.");
                return;
            }

            foreach (var finding in findings)
                Debug.LogWarning($"[Nova][{finding.Code}] {finding.Path}: {finding.Message}");
            Debug.LogWarning($"[Nova] VFX Shader Variant coverage audit found {findings.Count} issue(s). Collection '{outputPath}'.");
        }

        public sealed class Finding
        {
            public string Code;
            public string Path;
            public string Message;
        }

        public static List<Finding> Audit(IEnumerable<string> prefabPaths, ShaderVariantCollection collection,
            bool scriptablePipeline)
        {
            var findings = new List<Finding>();
            if (prefabPaths == null) throw new ArgumentNullException(nameof(prefabPaths));
            if (!collection)
            {
                findings.Add(new Finding
                {
                    Code = "VFX_SVC_MISSING",
                    Path = VfxShaderVariantCollector.GeneratedRootPath(scriptablePipeline),
                    Message = "没有找到此渲染管线的 VFX ShaderVariantCollection，请运行 Collect VFX Shader Variants。"
                });
                return findings;
            }

            var checkedMaterials = new HashSet<int>();
            foreach (var path in prefabPaths.Where(path => !string.IsNullOrWhiteSpace(path))
                         .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path, StringComparer.Ordinal))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!prefab) continue;
                if (prefab.GetComponentInChildren<ParticleSystem>(true) == null &&
                    prefab.GetComponentInChildren<TrailRenderer>(true) == null) continue;

                foreach (var renderer in prefab.GetComponentsInChildren<Renderer>(true))
                foreach (var material in renderer.sharedMaterials)
                {
                    if (!material)
                    {
                        findings.Add(new Finding { Code = "VFX_SVC_MISSING_MATERIAL", Path = path,
                            Message = "Renderer has an empty material slot, so no shader variant can be collected." });
                        continue;
                    }
                    if (!material.shader)
                    {
                        findings.Add(new Finding { Code = "VFX_SVC_MISSING_SHADER", Path = path,
                            Message = $"Material '{material.name}' has no shader, so no shader variant can be collected." });
                        continue;
                    }
                    if (!checkedMaterials.Add(material.GetInstanceID())) continue;
                    var variants = VfxShaderVariantCollector.GetExpectedVariants(material, scriptablePipeline,
                        out var inferenceNote).ToArray();
                    if (!string.IsNullOrEmpty(inferenceNote))
                        findings.Add(new Finding { Code = "VFX_SVC_PASS_COVERAGE_PARTIAL", Path = path,
                            Message = $"Shader '{material.shader.name}' has incomplete static pass coverage. {inferenceNote}" });
                    foreach (var variant in variants)
                    {
                        if (collection.Contains(variant)) continue;
                        findings.Add(new Finding
                        {
                            Code = "VFX_SVC_MISSING_MATERIAL_VARIANT",
                            Path = path,
                            Message = $"Collection '{collection.name}' is missing shader '{material.shader.name}' " +
                                      $"for pass {variant.passType} and material keywords [{string.Join(", ", variant.keywords ?? Array.Empty<string>())}]."
                        });
                    }
                    if (variants.Length == 0)
                        findings.Add(new Finding { Code = "VFX_SVC_UNRESOLVED_SHADER", Path = path,
                            Message = $"Shader '{material.shader.name}' did not yield a constructible expected variant." });
                }
            }
            if (collection.variantCount == 0)
                findings.Add(new Finding
                {
                    Code = "VFX_SVC_EMPTY",
                    Path = AssetDatabase.GetAssetPath(collection),
                    Message = "集合为空，无法覆盖当前 VFX 材质变体。"
                });
            return findings;
        }
    }
}
#endif
