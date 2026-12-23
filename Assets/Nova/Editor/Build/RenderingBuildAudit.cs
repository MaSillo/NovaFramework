#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Nova.Framework.Assets;
using Nova.Framework.Rendering;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Nova.Editor.Build
{
    /// <summary>
    /// Read-only inspection of rendering assets that may be relevant to an AssetBundle or Player build.
    /// AssetDatabase dependencies and importer bundle tags are reported as editor facts only. They do not
    /// prove that a particular runtime catalog, hot-update manifest, or player build contains an asset.
    /// </summary>
    public static class RenderingBuildAudit
    {
        public const string ReportPath = "Library/Nova/rendering-build-audit.json";

        [Serializable]
        public sealed class Dependency
        {
            public string Path;
            public string Type;
            public string AssetBundleName;
            public string[] CatalogBundleNames = Array.Empty<string>();
            public string[] ManifestBundleNames = Array.Empty<string>();
            /// <summary>ExplicitCatalog, ImplicitDependencyCandidate, PlayerScript, BuildInput, or Unmapped.</summary>
            public string Inclusion = "Unmapped";
            /// <summary>Possible owners of an implicit dependency. Requires an actual bundle load to verify inclusion.</summary>
            public string[] ImplicitOwnerBundleNames = Array.Empty<string>();
        }

        [Serializable]
        public sealed class AssetRecord
        {
            public string Type;
            public string Path;
            /// <summary>Current AssetImporter label. This is not authoritative build ownership.</summary>
            public string AssetBundleName;
            /// <summary>Exact asset-to-bundle mapping declared by the selected generated catalog.</summary>
            public string[] CatalogBundleNames = Array.Empty<string>();
            /// <summary>Exact asset list ownership declared by the adjacent bundle-manifest.json, when present.</summary>
            public string[] ManifestBundleNames = Array.Empty<string>();
            public string ShaderName;
            public string ShaderPath;
            public bool ShaderSupportChecked;
            public bool ShaderSupported;
            public bool PostFxEnabled;
            public int VariantCount;
            public int ParticleSystemCount;
            public int ParticleRendererCount;
            public int TrailRendererCount;
            public int RendererCount;
            public Dependency[] DirectDependencies = Array.Empty<Dependency>();
            /// <summary>Recursive material, Shader, and texture dependencies, including package assets.</summary>
            public Dependency[] RenderingDependencies = Array.Empty<Dependency>();
        }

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
            public string BuildTarget;
            public string RenderPipeline;
            public string CatalogPath;
            public string ManifestPath;
            public bool CatalogFound;
            public bool BundleManifestFound;
            public string CatalogVersion;
            public string CatalogPlatform;
            public int CatalogBundleCount;
            public int CatalogMappedAssetCount;
            public int Materials;
            public int ShaderAssets;
            public int EnvironmentProfiles;
            public int ShaderVariantCollections;
            public int VfxPrefabs;
            public int AssetsWithExplicitBundleName;
            public int MissingOrInvalidShaders;
            public int UnsupportedShadersOnEditorDevice;
            public int Warnings;
            public int Errors;
            public string Interpretation =
                "AssetBundleName records the current AssetImporter label. CatalogBundleNames records exact entries in the selected generated catalog. " +
                "A dependency without an exact catalog entry may still be included by its owner bundle. ImplicitOwnerBundleNames lists candidates only. " +
                "Package rendering dependencies are included. Editor source dependencies do not prove compiled bundle contents, Shader variants, runtime or hot-update loading. " +
                "PerformanceBudget contains static estimates for enabled Build Settings scenes and does not prove target-device performance.";
            public RenderingPerformanceBudgetAudit.Report PerformanceBudget;
            public List<AssetRecord> Assets = new List<AssetRecord>();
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

        [MenuItem("Nova/Rendering/Audit Rendering Build Assets")]
        public static void AuditProject() => Publish(InspectProject());

        [MenuItem("Nova/Rendering/Audit Selected Rendering Assets")]
        public static void AuditSelection()
        {
            var paths = Selection.objects
                .Select(AssetDatabase.GetAssetPath)
                .Where(path => !string.IsNullOrEmpty(path))
                .ToArray();
            Publish(InspectPaths(paths, "Selection"));
        }

        [MenuItem("Nova/Rendering/Audit Selected Rendering Assets", true)]
        private static bool CanAuditSelection() => Selection.objects.Length > 0;

        public static Report InspectProject()
        {
            var paths = AssetDatabase.GetAllAssetPaths()
                .Where(IsProjectAsset)
                .ToArray();
            var report = InspectPaths(paths, "Assets");
            var budget = RenderingPerformanceBudgetAudit.InspectBuildScenes();
            report.PerformanceBudget = budget;
            foreach (var finding in budget.Findings)
                report.Add(finding.Rule,
                    string.IsNullOrEmpty(finding.Metric) ? finding.ScenePath : finding.ScenePath + " / " + finding.Metric,
                    finding.Message,
                    string.Equals(finding.Level, "Error", StringComparison.OrdinalIgnoreCase));
            return report;
        }

        /// <summary>Inspects the provided assets and folder contents without modifying project assets.</summary>
        public static Report InspectPaths(IEnumerable<string> inputPaths, string scope = "Custom")
            => InspectPaths(inputPaths, scope, null);

        /// <summary>Inspects against a specific generated catalog. A null catalog path uses the project build rules.</summary>
        public static Report InspectPaths(IEnumerable<string> inputPaths, string scope, string catalogPath)
        {
            if (inputPaths == null) throw new ArgumentNullException(nameof(inputPaths));

            var report = new Report
            {
                Scope = scope,
                BuildTarget = EditorUserBuildSettings.activeBuildTarget.ToString(),
                RenderPipeline = GraphicsSettings.currentRenderPipeline == null
                    ? "Built-in"
                    : GraphicsSettings.currentRenderPipeline.GetType().FullName
            };
            var catalog = LoadCatalog(report, catalogPath);

            var paths = ExpandPaths(inputPaths);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var path in paths)
            {
                if (!seen.Add(path)) continue;

                if (string.Equals(Path.GetExtension(path), ".mat", StringComparison.OrdinalIgnoreCase))
                    InspectMaterial(path, report);

                if (string.Equals(Path.GetExtension(path), ".prefab", StringComparison.OrdinalIgnoreCase))
                    InspectVfxPrefab(path, report);

                if (IsShaderAsset(path))
                    InspectShaderAsset(path, report);

                var extension = Path.GetExtension(path);
                if (extension.Equals(".asset", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".shadervariants", StringComparison.OrdinalIgnoreCase))
                {
                    var profile = AssetDatabase.LoadAssetAtPath<NovaEnvironmentProfile>(path);
                    if (profile != null)
                        InspectEnvironmentProfile(path, profile, report);

                    var variants = AssetDatabase.LoadAssetAtPath<ShaderVariantCollection>(path);
                    if (variants != null)
                        InspectVariantCollection(path, variants, report);
                }
            }

            report.Assets = report.Assets
                .OrderBy(asset => asset.Path, StringComparer.Ordinal)
                .ThenBy(asset => asset.Type, StringComparer.Ordinal)
                .ToList();
            report.AssetsWithExplicitBundleName = report.Assets.Count(asset => !string.IsNullOrEmpty(asset.AssetBundleName));
            ApplyCatalogOwnership(report, catalog);
            return report;
        }

        public static void WriteReport(Report report, string path = ReportPath)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonUtility.ToJson(report, true), new UTF8Encoding(false));
        }

        private static IEnumerable<string> ExpandPaths(IEnumerable<string> inputPaths)
        {
            var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawPath in inputPaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath)) continue;
                var path = rawPath.Replace('\\', '/');
                if (AssetDatabase.IsValidFolder(path))
                {
                    foreach (var child in AssetDatabase.GetAllAssetPaths())
                        if (child.StartsWith(path.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase) && IsProjectAsset(child))
                            expanded.Add(child);
                }
                else if (IsProjectAsset(path))
                {
                    expanded.Add(path);
                }
            }
            return expanded.OrderBy(path => path, StringComparer.Ordinal);
        }

        private static void InspectMaterial(string path, Report report)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null) return;

            report.Materials++;
            var record = CreateRecord("Material", path);
            var shader = material.shader;
            if (shader == null || shader.name == "Hidden/InternalErrorShader")
            {
                report.MissingOrInvalidShaders++;
                report.Add("MATERIAL_SHADER_MISSING", path, "材质没有有效 Shader 引用。", true);
            }
            else
            {
                record.ShaderName = shader.name;
                record.ShaderPath = AssetDatabase.GetAssetPath(shader);
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                {
                    record.ShaderSupportChecked = true;
                    record.ShaderSupported = shader.isSupported;
                    if (!record.ShaderSupported)
                    {
                        report.UnsupportedShadersOnEditorDevice++;
                        report.Add("MATERIAL_SHADER_UNSUPPORTED", path,
                            $"Shader '{shader.name}' 在当前 Editor 图形设备上不受支持。请对目标图形 API 单独验证。");
                    }
                }
            }
            InspectMissingTextureReferences(path, material, report);
            report.Assets.Add(record);
        }

        private static void InspectMissingTextureReferences(string path, Material material, Report report)
        {
            // An intentionally unassigned texture is valid. Report only serialized broken references.
            using (var serialized = new SerializedObject(material))
            {
                var textures = serialized.FindProperty("m_SavedProperties.m_TexEnvs");
                if (textures == null || !textures.isArray) return;
                for (var i = 0; i < textures.arraySize; i++)
                {
                    var entry = textures.GetArrayElementAtIndex(i);
                    var texture = entry.FindPropertyRelative("second.m_Texture");
                    if (texture == null || texture.objectReferenceValue != null || texture.objectReferenceInstanceIDValue == 0)
                        continue;
                    var property = entry.FindPropertyRelative("first")?.stringValue ?? "";
                    report.Add("MATERIAL_TEXTURE_REFERENCE_MISSING", path,
                        $"材质属性 '{property}' 存在已失效的贴图引用。", true);
                }
            }
        }

        private static void InspectShaderAsset(string path, Report report)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            var record = CreateRecord("Shader", path);
            report.ShaderAssets++;
            if (shader != null)
            {
                record.ShaderName = shader.name;
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                {
                    record.ShaderSupportChecked = true;
                    record.ShaderSupported = shader.isSupported;
                    if (!record.ShaderSupported)
                        report.Add("SHADER_UNSUPPORTED", path,
                            $"Shader '{shader.name}' 在当前 Editor 图形设备上不受支持。请对目标图形 API 单独验证。");
                }
            }
            report.Assets.Add(record);
        }

        private static void InspectEnvironmentProfile(string path, NovaEnvironmentProfile profile, Report report)
        {
            report.EnvironmentProfiles++;
            var record = CreateRecord("NovaEnvironmentProfile", path);
            record.PostFxEnabled = profile.EnablePostFx;
            if (profile.BuiltinPostFxShader != null)
            {
                record.ShaderName = profile.BuiltinPostFxShader.name;
                record.ShaderPath = AssetDatabase.GetAssetPath(profile.BuiltinPostFxShader);
            }

            if (profile.EnablePostFx && report.RenderPipeline == "Built-in" && profile.BuiltinPostFxShader == null)
                report.Add("ENV_POSTFX_SHADER_MISSING", path,
                    "已启用后处理，但 Built-in 管线配置没有引用后处理 Shader。", true);

            report.Assets.Add(record);
        }

        private static void InspectVariantCollection(string path, ShaderVariantCollection collection, Report report)
        {
            report.ShaderVariantCollections++;
            var record = CreateRecord("ShaderVariantCollection", path);
            record.VariantCount = collection.variantCount;
            if (collection.variantCount == 0)
                report.Add("SHADER_VARIANT_COLLECTION_EMPTY", path,
                    "此 ShaderVariantCollection 不包含变体，当前不会为 Shader 变体保留提供覆盖。请确认是否为预期空集合。");
            report.Assets.Add(record);
        }

        private static void InspectVfxPrefab(string path, Report report)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!prefab) return;
            var particles = prefab.GetComponentsInChildren<ParticleSystem>(true);
            var trails = prefab.GetComponentsInChildren<TrailRenderer>(true);
            var renderers = prefab.GetComponentsInChildren<Renderer>(true);
            if (particles.Length == 0 && trails.Length == 0) return;

            report.VfxPrefabs++;
            var record = CreateRecord("VfxPrefab", path);
            record.ParticleSystemCount = particles.Length;
            record.ParticleRendererCount = prefab.GetComponentsInChildren<ParticleSystemRenderer>(true).Length;
            record.TrailRendererCount = trails.Length;
            record.RendererCount = renderers.Length;
            var inspectedMaterials = new HashSet<Material>();
            foreach (var renderer in renderers)
            {
                var materials = renderer.sharedMaterials;
                for (var i = 0; i < materials.Length; i++)
                    if (!materials[i])
                        report.Add("VFX_RENDERER_MATERIAL_UNASSIGNED", path,
                            $"Renderer '{renderer.name}' 的材质槽 {i} 为空。请确认该 Renderer 是否需要绘制。");
                    else if (!materials[i].shader || materials[i].shader.name == "Hidden/InternalErrorShader")
                        report.Add("VFX_MATERIAL_SHADER_MISSING", path,
                            $"Renderer '{renderer.name}' 引用的材质 '{materials[i].name}' 没有有效 Shader。", true);
                    else if (inspectedMaterials.Add(materials[i]))
                        InspectMissingTextureReferences(AssetDatabase.GetAssetPath(materials[i]), materials[i], report);
            }
            report.Assets.Add(record);
        }

        private static AssetRecord CreateRecord(string type, string path)
        {
            var importer = AssetImporter.GetAtPath(path);
            var dependencies = GetDirectDependencies(path);

            var bundleName = importer?.assetBundleName ?? string.Empty;
            var report = new AssetRecord
            {
                Type = type,
                Path = path,
                AssetBundleName = bundleName,
                DirectDependencies = dependencies,
                RenderingDependencies = GetRenderingDependencies(path)
            };
            // The record is added by its caller. This helper only extracts importer and dependency facts.
            return report;
        }

        private static Dependency[] GetDirectDependencies(string path)
        {
            return AssetDatabase.GetDependencies(path, false)
                .Where(dependency => !string.Equals(dependency, path, StringComparison.OrdinalIgnoreCase))
                .Where(IsDependencyAsset)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(dependency => dependency, StringComparer.Ordinal)
                .Select(dependency => new Dependency
                {
                    Path = dependency,
                    Type = RenderingDependencyType(dependency),
                    AssetBundleName = AssetImporter.GetAtPath(dependency)?.assetBundleName ?? string.Empty
                })
                .ToArray();
        }

        private static Dependency[] GetRenderingDependencies(string path)
        {
            return AssetDatabase.GetDependencies(path, true)
                .Where(dependency => !string.Equals(dependency, path, StringComparison.OrdinalIgnoreCase))
                .Where(IsDependencyAsset)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(dependency =>
                {
                    var type = AssetDatabase.GetMainAssetTypeAtPath(dependency);
                    return IsShaderAsset(dependency) || type != null && (typeof(Material).IsAssignableFrom(type) ||
                        typeof(Shader).IsAssignableFrom(type) || typeof(Texture).IsAssignableFrom(type));
                })
                .OrderBy(dependency => dependency, StringComparer.Ordinal)
                .Select(dependency => new Dependency
                {
                    Path = dependency,
                    Type = RenderingDependencyType(dependency),
                    AssetBundleName = AssetImporter.GetAtPath(dependency)?.assetBundleName ?? string.Empty
                }).ToArray();
        }

        private static string RenderingDependencyType(string path)
        {
            if (IsShaderAsset(path)) return "Shader";
            return AssetDatabase.GetMainAssetTypeAtPath(path)?.Name ?? "Unknown";
        }

        private sealed class CatalogSnapshot
        {
            public readonly Dictionary<string, HashSet<string>> AssetOwners =
                new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, HashSet<string>> ManifestAssetOwners =
                new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> CatalogBundles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> ManifestBundles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, HashSet<string>> CatalogDependencies =
                new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, HashSet<string>> ManifestDependencies =
                new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            public bool Found;
        }

        private static CatalogSnapshot LoadCatalog(Report report, string selectedCatalogPath)
        {
            var snapshot = new CatalogSnapshot();
            var projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
            if (string.IsNullOrEmpty(projectRoot)) return snapshot;

            var catalogPath = string.IsNullOrWhiteSpace(selectedCatalogPath)
                ? ResolveCatalogPath(projectRoot, report.BuildTarget)
                : Path.IsPathRooted(selectedCatalogPath) ? selectedCatalogPath : Path.Combine(projectRoot, selectedCatalogPath);
            if (string.IsNullOrEmpty(catalogPath) || !File.Exists(catalogPath))
            {
                report.CatalogPath = string.IsNullOrEmpty(catalogPath) ? "" : ToProjectRelative(projectRoot, catalogPath);
                report.Interpretation += " No generated catalog for the active target was found, so AB ownership is not inferred from importer tags.";
                report.Add("AB_CATALOG_NOT_FOUND", report.CatalogPath,
                    $"未找到当前目标平台 '{report.BuildTarget}' 的已生成 AssetBundleCatalog。当前审计不会根据 importer 标签推断 AB 归属。");
                return snapshot;
            }

            report.CatalogPath = ToProjectRelative(projectRoot, catalogPath);
            try
            {
                var catalog = AssetBundleCatalog.FromJson(File.ReadAllText(catalogPath));
                snapshot.Found = true;
                report.CatalogFound = true;
                report.CatalogVersion = catalog.contentVersion ?? "";
                report.CatalogPlatform = catalog.platform ?? "";
                if (!string.IsNullOrEmpty(catalog.platform) &&
                    !string.Equals(catalog.platform, report.BuildTarget, StringComparison.OrdinalIgnoreCase))
                    report.Add("AB_CATALOG_PLATFORM_MISMATCH", report.CatalogPath,
                        $"Catalog 平台为 '{catalog.platform}'，当前 Editor 目标为 '{report.BuildTarget}'。", true);

                foreach (var bundle in catalog.bundles ?? Array.Empty<AssetBundleCatalog.BundleDesc>())
                {
                    if (string.IsNullOrWhiteSpace(bundle?.name)) continue;
                    if (!snapshot.CatalogBundles.Add(bundle.name))
                        report.Add("AB_CATALOG_DUPLICATE_BUNDLE", bundle.name,
                            "Catalog 包名重复，运行时包索引可能覆盖已有条目。", true);
                    snapshot.CatalogDependencies[bundle.name] = new HashSet<string>(
                        (bundle.deps ?? Array.Empty<string>()).Where(dependency => !string.IsNullOrWhiteSpace(dependency)),
                        StringComparer.OrdinalIgnoreCase);
                }
                report.CatalogBundleCount = snapshot.CatalogBundles.Count;
                foreach (var entry in snapshot.CatalogDependencies)
                    foreach (var dependency in entry.Value)
                        if (!snapshot.CatalogBundles.Contains(dependency))
                            report.Add("AB_CATALOG_MISSING_DEPENDENCY", entry.Key,
                                $"Catalog 依赖包 '{dependency}' 不存在于 catalog.bundles。", true);

                foreach (var entry in catalog.assets ?? Array.Empty<AssetBundleCatalog.AssetDesc>())
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.bundle)) continue;
                    var assetPath = NormalizeAssetPath(entry.asset);
                    if (string.IsNullOrEmpty(assetPath)) assetPath = NormalizeAssetPath(entry.key);
                    if (string.IsNullOrEmpty(assetPath)) continue;
                    if (!snapshot.AssetOwners.TryGetValue(assetPath, out var owners))
                    {
                        owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        snapshot.AssetOwners.Add(assetPath, owners);
                    }
                    owners.Add(entry.bundle);
                }
                report.CatalogMappedAssetCount = snapshot.AssetOwners.Count;

                foreach (var map in snapshot.AssetOwners)
                {
                    if (map.Value.Count > 1)
                        report.Add("AB_CATALOG_AMBIGUOUS_ASSET", map.Key,
                            $"AssetBundleCatalog 将同一资源映射到多个包：{string.Join(", ", map.Value.OrderBy(name => name, StringComparer.Ordinal))}。", true);
                    foreach (var owner in map.Value)
                        if (!snapshot.CatalogBundles.Contains(owner))
                            report.Add("AB_CATALOG_MISSING_BUNDLE", map.Key,
                                $"目录将资源指向包 '{owner}'，但 catalog.bundles 中没有该包。", true);
                }

                var manifestPath = Path.Combine(Path.GetDirectoryName(catalogPath) ?? projectRoot,
                    AssetBundleSplitter.ManifestName);
                report.ManifestPath = ToProjectRelative(projectRoot, manifestPath);
                if (!File.Exists(manifestPath)) return snapshot;

                report.BundleManifestFound = true;
                BundleManifest manifest;
                try
                {
                    manifest = JsonUtility.FromJson<BundleManifest>(File.ReadAllText(manifestPath));
                }
                catch (Exception exception)
                {
                    report.Add("AB_MANIFEST_INVALID", report.ManifestPath,
                        $"无法读取 Bundle Manifest：{exception.GetType().Name}: {exception.Message}", true);
                    return snapshot;
                }
                if (manifest == null)
                {
                    report.Add("AB_MANIFEST_INVALID", report.ManifestPath, "bundle-manifest.json 解析结果为空。", true);
                    return snapshot;
                }
                if (!string.IsNullOrEmpty(manifest.version) && !string.IsNullOrEmpty(catalog.contentVersion) &&
                    !string.Equals(manifest.version, catalog.contentVersion, StringComparison.Ordinal))
                    report.Add("AB_CATALOG_MANIFEST_VERSION_MISMATCH", report.ManifestPath,
                        $"Catalog 版本 '{catalog.contentVersion}' 与 Manifest 版本 '{manifest.version}' 不一致。", true);
                if (!string.IsNullOrEmpty(manifest.platform) && !string.IsNullOrEmpty(catalog.platform) &&
                    !string.Equals(manifest.platform, catalog.platform, StringComparison.OrdinalIgnoreCase))
                    report.Add("AB_CATALOG_MANIFEST_PLATFORM_MISMATCH", report.ManifestPath,
                        $"Catalog 平台 '{catalog.platform}' 与 Manifest 平台 '{manifest.platform}' 不一致。", true);

                foreach (var bundle in manifest.bundles ?? Array.Empty<BundleManifestEntry>())
                {
                    if (string.IsNullOrWhiteSpace(bundle?.name)) continue;
                    if (!snapshot.ManifestBundles.Add(bundle.name))
                        report.Add("AB_MANIFEST_DUPLICATE_BUNDLE", bundle.name, "Bundle Manifest 包名重复。", true);
                    snapshot.ManifestDependencies[bundle.name] = new HashSet<string>(
                        (bundle.deps ?? Array.Empty<string>()).Where(dependency => !string.IsNullOrWhiteSpace(dependency)),
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var rawAsset in bundle.assets ?? Array.Empty<string>())
                    {
                        var assetPath = NormalizeAssetPath(rawAsset);
                        if (string.IsNullOrEmpty(assetPath)) continue;
                        if (!snapshot.ManifestAssetOwners.TryGetValue(assetPath, out var owners))
                        {
                            owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            snapshot.ManifestAssetOwners.Add(assetPath, owners);
                        }
                        owners.Add(bundle.name);
                    }
                }

                foreach (var bundle in snapshot.CatalogBundles)
                    if (!snapshot.ManifestBundles.Contains(bundle))
                        report.Add("AB_CATALOG_MANIFEST_MISMATCH", report.CatalogPath,
                            $"Catalog 包 '{bundle}' 没有出现在同目录的 Bundle Manifest 中。", true);
                foreach (var bundle in snapshot.ManifestBundles)
                    if (!snapshot.CatalogBundles.Contains(bundle))
                        report.Add("AB_CATALOG_MANIFEST_MISMATCH", report.ManifestPath,
                            $"Manifest 包 '{bundle}' 没有出现在同目录的 AssetBundleCatalog 中。", true);

                foreach (var bundle in snapshot.CatalogBundles.Intersect(snapshot.ManifestBundles, StringComparer.OrdinalIgnoreCase))
                    if (!ReachableDependencies(snapshot.CatalogDependencies, bundle).SetEquals(
                        ReachableDependencies(snapshot.ManifestDependencies, bundle)))
                        report.Add("AB_CATALOG_MANIFEST_DEPENDENCY_MISMATCH", bundle,
                            "Catalog 与 Bundle Manifest 的可达依赖包不一致，运行时可能漏载依赖。", true);

                foreach (var catalogAsset in snapshot.AssetOwners)
                {
                    if (!snapshot.ManifestAssetOwners.TryGetValue(catalogAsset.Key, out var manifestOwners))
                    {
                        report.Add("AB_CATALOG_MANIFEST_ASSET_MISMATCH", catalogAsset.Key,
                            "Catalog 有该资源的明确包归属，但 Bundle Manifest 的 assets 列表没有此资源。", true);
                        continue;
                    }
                    if (!catalogAsset.Value.SetEquals(manifestOwners))
                        report.Add("AB_CATALOG_MANIFEST_ASSET_MISMATCH", catalogAsset.Key,
                            $"Catalog 包归属 [{string.Join(", ", catalogAsset.Value)}] 与 Manifest [{string.Join(", ", manifestOwners)}] 不一致。", true);
                }
                foreach (var manifestAsset in snapshot.ManifestAssetOwners)
                    if (!snapshot.AssetOwners.ContainsKey(manifestAsset.Key))
                        report.Add("AB_CATALOG_MANIFEST_ASSET_MISMATCH", manifestAsset.Key,
                            "Bundle Manifest 将该资源列为显式构建资产，但 Catalog 没有相应资源映射。", true);

                foreach (var bundle in manifest.bundles ?? Array.Empty<BundleManifestEntry>())
                {
                    if (bundle?.deps == null) continue;
                    foreach (var dependency in bundle.deps)
                        if (!string.IsNullOrWhiteSpace(dependency) && !snapshot.ManifestBundles.Contains(dependency))
                            report.Add("AB_MANIFEST_MISSING_DEPENDENCY", bundle.name,
                                $"Manifest 依赖包 '{dependency}' 不存在于该 Manifest 的 bundle 列表。", true);
                }
            }
            catch (Exception exception)
            {
                report.Add("AB_CATALOG_INVALID", report.CatalogPath,
                    $"无法读取 AB 目录：{exception.GetType().Name}: {exception.Message}", true);
            }
            return snapshot;
        }

        private static string ResolveCatalogPath(string projectRoot, string buildTarget)
        {
            string configuredPath = null;
            var rulePath = Path.Combine(projectRoot,
                AssetBundleSplitter.RulePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(rulePath))
            {
                try
                {
                    var rules = BundleRuleSet.FromJson(File.ReadAllText(rulePath));
                    var outputRoot = string.IsNullOrWhiteSpace(rules.outputRoot) ? "ServerData" : rules.outputRoot;
                    if (!Path.IsPathRooted(outputRoot)) outputRoot = Path.Combine(projectRoot, outputRoot);
                    configuredPath = Path.Combine(outputRoot, buildTarget, rules.version ?? "", AssetBundleSplitter.CatalogName);
                }
                catch
                {
                    // Keep the conventional StreamingAssets catalog fallback available when rules are invalid.
                }
            }

            if (!string.IsNullOrEmpty(configuredPath) && File.Exists(configuredPath)) return configuredPath;
            var streamingCatalog = Path.Combine(projectRoot, "Assets", "StreamingAssets", "AB", AssetBundleBuilder.CatalogFile);
            return File.Exists(streamingCatalog) ? streamingCatalog : configuredPath ?? streamingCatalog;
        }

        private static void ApplyCatalogOwnership(Report report, CatalogSnapshot snapshot)
        {
            if (!snapshot.Found) return;
            foreach (var asset in report.Assets)
            {
                if (snapshot.AssetOwners.TryGetValue(NormalizeAssetPath(asset.Path), out var assetOwners))
                    asset.CatalogBundleNames = assetOwners.OrderBy(name => name, StringComparer.Ordinal).ToArray();
                if (snapshot.ManifestAssetOwners.TryGetValue(NormalizeAssetPath(asset.Path), out var manifestOwners))
                    asset.ManifestBundleNames = manifestOwners.OrderBy(name => name, StringComparer.Ordinal).ToArray();
                var missingDependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var implicitOwners = FindImplicitOwners(asset.Path, snapshot);
                foreach (var dependency in asset.DirectDependencies.Concat(asset.RenderingDependencies))
                {
                    if (snapshot.AssetOwners.TryGetValue(NormalizeAssetPath(dependency.Path), out var dependencyOwners))
                        dependency.CatalogBundleNames = dependencyOwners.OrderBy(name => name, StringComparer.Ordinal).ToArray();
                    if (snapshot.ManifestAssetOwners.TryGetValue(NormalizeAssetPath(dependency.Path), out var dependencyManifestOwners))
                        dependency.ManifestBundleNames = dependencyManifestOwners.OrderBy(name => name, StringComparer.Ordinal).ToArray();

                    if (dependency.Type == nameof(MonoScript)) dependency.Inclusion = "PlayerScript";
                    else if (IsShaderSourceInput(dependency.Path)) dependency.Inclusion = "BuildInput";
                    else if (dependency.CatalogBundleNames.Length > 0) dependency.Inclusion = "ExplicitCatalog";
                    else if (implicitOwners.TryGetValue(dependency.Path, out var candidateOwners) && candidateOwners.Count > 0)
                    {
                        dependency.Inclusion = "ImplicitDependencyCandidate";
                        dependency.ImplicitOwnerBundleNames = candidateOwners.OrderBy(name => name, StringComparer.Ordinal).ToArray();
                    }
                    else dependency.Inclusion = "Unmapped";

                    if (dependency.Inclusion == "PlayerScript" || dependency.Inclusion == "BuildInput") continue;
                    foreach (var owner in asset.CatalogBundleNames)
                    {
                        if (dependency.CatalogBundleNames.Length == 0 ||
                            dependency.CatalogBundleNames.Any(bundle => string.Equals(owner, bundle, StringComparison.OrdinalIgnoreCase) ||
                                ReachableDependencies(snapshot.CatalogDependencies, owner).Contains(bundle))) continue;
                        if (!missingDependencies.Add(owner + "|" + dependency.Path)) continue;
                        report.Add("AB_RENDER_DEPENDENCY_UNREACHABLE", asset.Path,
                            $"资源依赖 '{dependency.Path}' 在包 [{string.Join(", ", dependency.CatalogBundleNames)}]，" +
                            $"但其所属包 '{owner}' 的 Catalog 依赖链无法到达这些包。", true);
                    }
                }
            }
        }

        private static Dictionary<string, HashSet<string>> FindImplicitOwners(string rootPath, CatalogSnapshot snapshot)
        {
            var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<(string Path, string Bundle)>();
            pending.Push((rootPath, ""));
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!visited.Add(current.Path + "|" + current.Bundle)) continue;
                var isExplicit = snapshot.AssetOwners.TryGetValue(NormalizeAssetPath(current.Path), out var owners);
                if (!isExplicit && !string.IsNullOrEmpty(current.Bundle))
                {
                    if (!result.TryGetValue(current.Path, out var candidates))
                    {
                        candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        result.Add(current.Path, candidates);
                    }
                    candidates.Add(current.Bundle);
                }
                foreach (var dependency in AssetDatabase.GetDependencies(current.Path, false))
                {
                    if (string.Equals(dependency, current.Path, StringComparison.OrdinalIgnoreCase) ||
                        !IsDependencyAsset(dependency) || IsShaderSourceInput(dependency) ||
                        AssetDatabase.GetMainAssetTypeAtPath(dependency) == typeof(MonoScript)) continue;
                    if (isExplicit)
                        foreach (var owner in owners) pending.Push((dependency, owner));
                    else pending.Push((dependency, current.Bundle));
                }
            }
            return result;
        }

        private static HashSet<string> ReachableDependencies(Dictionary<string, HashSet<string>> graph, string owner)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { owner };
            var pending = new Stack<string>();
            pending.Push(owner);
            while (pending.Count > 0)
            {
                if (!graph.TryGetValue(pending.Pop(), out var dependencies)) continue;
                foreach (var dependency in dependencies)
                {
                    if (!string.Equals(dependency, owner, StringComparison.OrdinalIgnoreCase)) result.Add(dependency);
                    if (visited.Add(dependency)) pending.Push(dependency);
                }
            }
            return result;
        }

        private static string NormalizeAssetPath(string path)
        {
            return string.IsNullOrWhiteSpace(path) ? "" : path.Replace('\\', '/').TrimStart('/');
        }

        private static string ToProjectRelative(string projectRoot, string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            var normalizedRoot = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var normalizedPath = Path.GetFullPath(path);
            return normalizedPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                ? normalizedPath.Substring(normalizedRoot.Length).Replace('\\', '/')
                : normalizedPath;
        }

        private static bool IsProjectAsset(string path)
        {
            return !string.IsNullOrEmpty(path) && path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                   !path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDependencyAsset(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                 path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) &&
                !path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsShaderSourceInput(string path)
        {
            var extension = Path.GetExtension(path);
            return extension.Equals(".hlsl", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".cginc", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".glslinc", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".shadersubgraph", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsShaderAsset(string path)
        {
            var extension = Path.GetExtension(path);
            return extension.Equals(".shader", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".shadergraph", StringComparison.OrdinalIgnoreCase);
        }

        private static void Publish(Report report)
        {
            report.AssetsWithExplicitBundleName = report.Assets.Count(asset => !string.IsNullOrEmpty(asset.AssetBundleName));
            WriteReport(report);

            var text = new StringBuilder(
                $"[Nova] 渲染构建资源预检 {report.Scope}，材质 {report.Materials}，Shader 资源 {report.ShaderAssets}，" +
                $"环境配置 {report.EnvironmentProfiles}，VFX 预制体 {report.VfxPrefabs}，变体集合 {report.ShaderVariantCollections}，" +
                $"显式 AB 标签 {report.AssetsWithExplicitBundleName}，Catalog {(report.CatalogFound ? "已找到" : "未找到")}，" +
                $"Bundle Manifest {(report.BundleManifestFound ? "已找到" : "未找到")}，{report.Errors} 错误，" +
                $"{report.Warnings} 提示，性能预算场景 {report.PerformanceBudget?.ScenesInspected ?? 0} 个。报告 {ReportPath}");
            foreach (var finding in report.Findings.Take(15))
                text.Append($"\n[{finding.Level}][{finding.Rule}] {finding.Target} — {finding.Message}");

            if (report.Errors > 0) Debug.LogError(text.ToString());
            else if (report.Warnings > 0) Debug.LogWarning(text.ToString());
            else Debug.Log(text.ToString());
        }
    }
}
#endif
