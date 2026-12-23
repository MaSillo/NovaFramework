using System;
using System.IO;
using System.Linq;
using Nova.Editor.Build;
using Nova.Framework.Assets;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class RenderingBuildAuditTests
    {
        private string _root;
        private string _prefabPath;
        private string _materialPath;
        private string _texturePath;
        private string _shaderPath;
        private Material _material;

        [SetUp]
        public void SetUp()
        {
            _root = "Assets/__NovaRenderingAuditTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_root));
            _shaderPath = _root + "/Fixture.shader";
            File.WriteAllText(_shaderPath, "Shader \"Hidden/NovaTests/AuditFixture\" { Properties { _MainTex (\"Texture\", 2D) = \"white\" {} } SubShader { Pass { } } }");
            AssetDatabase.ImportAsset(_shaderPath, ImportAssetOptions.ForceSynchronousImport);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(_shaderPath);
            Assert.That(shader, Is.Not.Null);
            _texturePath = _root + "/FixtureTexture.asset";
            var texture = new Texture2D(2, 2) { name = "Audit fixture texture" };
            AssetDatabase.CreateAsset(texture, _texturePath);
            _materialPath = _root + "/Fixture.mat";
            _material = new Material(shader) { name = "Audit fixture material", mainTexture = texture };
            AssetDatabase.CreateAsset(_material, _materialPath);
            _prefabPath = _root + "/Fixture.prefab";
            var instance = new GameObject("Audit fixture VFX");
            try
            {
                instance.AddComponent<ParticleSystem>();
                instance.GetComponent<ParticleSystemRenderer>().sharedMaterial = _material;
                PrefabUtility.SaveAsPrefabAsset(instance, _prefabPath);
            }
            finally { Object.DestroyImmediate(instance); }
            AssetDatabase.SaveAssets();
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_root)) AssetDatabase.DeleteAsset(_root);
        }

        private AssetBundleCatalog Catalog(bool explicitMaterial = false, params string[] dependencies)
        {
            return new AssetBundleCatalog
            {
                contentVersion = "audit-test",
                platform = EditorUserBuildSettings.activeBuildTarget.ToString(),
                bundles = explicitMaterial
                    ? new[] { new AssetBundleCatalog.BundleDesc { name = "fx.bundle", deps = dependencies },
                        new AssetBundleCatalog.BundleDesc { name = "materials.bundle" } }
                    : new[] { new AssetBundleCatalog.BundleDesc { name = "fx.bundle", deps = dependencies } },
                assets = explicitMaterial
                    ? new[] { new AssetBundleCatalog.AssetDesc { key = "fx", asset = _prefabPath, bundle = "fx.bundle" },
                        new AssetBundleCatalog.AssetDesc { key = "material", asset = _materialPath, bundle = "materials.bundle" } }
                    : new[] { new AssetBundleCatalog.AssetDesc { key = "fx", asset = _prefabPath, bundle = "fx.bundle" } }
            };
        }

        private RenderingBuildAudit.Report Inspect(AssetBundleCatalog catalog, BundleManifest manifest = null)
        {
            var path = _root + "/AssetBundleCatalog.json";
            File.WriteAllText(path, catalog.ToJson(true));
            if (manifest != null) File.WriteAllText(_root + "/bundle-manifest.json", JsonUtility.ToJson(manifest));
            return RenderingBuildAudit.InspectPaths(new[] { _prefabPath }, "AuditTests", path);
        }

        [Test]
        public void ImplicitMaterialShaderAndTextureAreReportedWithoutRequiringCatalogEntries()
        {
            AssetImporter.GetAtPath(_materialPath).assetBundleName = "stale_editor_label";
            var report = Inspect(Catalog());
            Assert.That(report.Errors, Is.Zero, JsonUtility.ToJson(report));
            var effect = report.Assets.Single(record => record.Type == "VfxPrefab");
            CollectionAssert.AreEquivalent(new[] { _materialPath, _shaderPath, _texturePath },
                effect.RenderingDependencies.Select(dependency => dependency.Path));
            foreach (var dependency in effect.RenderingDependencies)
            {
                Assert.That(dependency.CatalogBundleNames, Is.Empty);
                Assert.That(dependency.Inclusion, Is.EqualTo("ImplicitDependencyCandidate"));
                CollectionAssert.AreEqual(new[] { "fx.bundle" }, dependency.ImplicitOwnerBundleNames);
            }
        }

        [Test]
        public void VfxVariantCollectorHasStablePipelineOutputAndPrefabMaterialVariants()
        {
            Assert.That(VfxShaderVariantCollector.GeneratedRootPath(false), Does.EndWith("NovaVfxVariants_BuiltIn.shadervariants"));
            Assert.That(VfxShaderVariantCollector.GeneratedRootPath(true), Does.EndWith("NovaVfxVariants_ScriptableRenderPipeline.shadervariants"));
            var material = _material;
            var variants = VfxShaderVariantCollector.GetExpectedVariants(material, false).ToArray();
            Assert.That(variants.Length, Is.GreaterThan(0));
            Assert.That(variants.Any(variant => variant.shader == material.shader), Is.True);
            var srpVariants = VfxShaderVariantCollector.GetExpectedVariants(material, true, out var srpNote).ToArray();
            Assert.That(srpVariants, Is.Empty,
                "Unity cannot construct an SRPDefaultUnlit ShaderVariant for this synthetic shader without a LightMode tag.");
            Assert.That(srpNote, Does.Contain("could not create"), srpNote);
        }

        [Test]
        public void VfxVariantCollectorDoesNotMixPassesFromDifferentPipelineSubShaders()
        {
            var multiPipelineShaderPath = _root + "/MultiPipeline.shader";
            File.WriteAllText(multiPipelineShaderPath,
                "Shader \"Hidden/NovaTests/MultiPipeline\" {\n" +
                "SubShader { Tags { \"RenderPipeline\" = \"UniversalPipeline\" }\n" +
                "Pass { Tags { \"LightMode\" = \"UniversalForward\" } } }\n" +
                "SubShader { Pass { Tags { \"LightMode\" = \"ForwardBase\" } } }\n" +
                "}");
            AssetDatabase.ImportAsset(multiPipelineShaderPath, ImportAssetOptions.ForceSynchronousImport);
            var multiPipelineShader = AssetDatabase.LoadAssetAtPath<Shader>(multiPipelineShaderPath);
            Assert.That(multiPipelineShader, Is.Not.Null, multiPipelineShaderPath);
            var multiPipelineMaterial = new Material(multiPipelineShader);
            try
            {
                var urpVariants = VfxShaderVariantCollector.GetExpectedVariants(
                    multiPipelineMaterial, true, "UniversalPipeline", out var urpNote).ToArray();
                Assert.That(urpVariants.Any(variant =>
                    variant.passType == UnityEngine.Rendering.PassType.ScriptableRenderPipeline), Is.True, urpNote);
                Assert.That(urpVariants.Any(variant =>
                    variant.passType == UnityEngine.Rendering.PassType.ForwardBase), Is.False,
                    "URP collection must skip the untagged Built-in fallback SubShader when an exact URP SubShader exists.");

                var builtInVariants = VfxShaderVariantCollector.GetExpectedVariants(
                    multiPipelineMaterial, false, null, out var builtInNote).ToArray();
                Assert.That(builtInVariants.Any(variant =>
                    variant.passType == UnityEngine.Rendering.PassType.ForwardBase), Is.True, builtInNote);
                Assert.That(builtInVariants.Any(variant =>
                    variant.passType == UnityEngine.Rendering.PassType.ScriptableRenderPipeline), Is.False,
                    "Built-in collection must skip the URP-tagged SubShader.");
            }
            finally
            {
                Object.DestroyImmediate(multiPipelineMaterial);
            }
        }

        [Test]
        public void VfxVariantCollectorMapsRuntimeSrpDepthPassesAndSkipsEditorOnlyPasses()
        {
            var shaderPath = _root + "/SrpDepthPasses.shader";
            File.WriteAllText(shaderPath,
                "Shader \"Hidden/NovaTests/SrpDepthPasses\" {\n" +
                "SubShader { Tags { \"RenderPipeline\" = \"UniversalPipeline\" }\n" +
                "Pass { Tags { \"LightMode\" = \"DepthOnly\" } }\n" +
                "Pass { Tags { \"LightMode\" = \"DepthNormals\" } }\n" +
                "Pass { Tags { \"LightMode\" = \"Picking\" } }\n" +
                "Pass { Tags { \"LightMode\" = \"SceneSelectionPass\" } }\n" +
                "} }");
            AssetDatabase.ImportAsset(shaderPath, ImportAssetOptions.ForceSynchronousImport);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath);
            Assert.That(shader, Is.Not.Null, shaderPath);
            var material = new Material(shader);
            try
            {
                var variants = VfxShaderVariantCollector.GetExpectedVariants(material, true,
                    "UniversalPipeline", out var note).ToArray();
                Assert.That(variants, Has.Length.EqualTo(1), note);
                Assert.That(variants[0].passType,
                    Is.EqualTo(UnityEngine.Rendering.PassType.ScriptableRenderPipeline));
                Assert.That(note, Is.Empty, note);
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void VfxVariantAuditReportsMissingCollection()
        {
            var findings = VfxShaderVariantAudit.Audit(new[] { _prefabPath }, null, false);
            Assert.That(findings.Any(finding => finding.Code == "VFX_SVC_MISSING"), Is.True);
        }

        [Test]
        public void VfxVariantAuditReportsCoverageForExplicitPackageShaderMaterial()
        {
            var shaderPath = AssetDatabase.GetAllAssetPaths()
                .FirstOrDefault(path => path.StartsWith("Packages/", StringComparison.Ordinal) &&
                    path.EndsWith("Particles/ParticlesSimpleLit.shader", StringComparison.OrdinalIgnoreCase));
            if (shaderPath == null) Assert.Ignore("URP ParticlesSimpleLit Shader is not installed.");
            _material.shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath);
            _material.shaderKeywords = Array.Empty<string>();
            Assert.That(_material.shader, Is.Not.Null, shaderPath);

            var collection = new ShaderVariantCollection();
            try
            {
                var variants = VfxShaderVariantCollector.GetExpectedVariants(_material, true,
                    "UniversalPipeline", out var inferenceNote).ToArray();
                Assert.That(variants, Is.Not.Empty, inferenceNote);
                var currentPipelineVariants = VfxShaderVariantCollector.GetExpectedVariants(
                    _material, true, out var currentPipelineNote).ToArray();
                Assert.That(currentPipelineVariants, Is.Not.Empty,
                    "The bool overload should detect the active URP asset. " + currentPipelineNote);
                var collected = VfxShaderVariantCollector.Collect(new[] { _prefabPath }, collection,
                    true);
                Assert.That(collected.VariantsAdded, Is.GreaterThan(0),
                    JsonUtility.ToJson(collected) + " " + inferenceNote);
                Assert.That(collection.Contains(variants[0]), Is.True,
                    "The package shader source should be resolved and its UniversalForward pass collected.");
                Assert.That(variants.All(variant =>
                    variant.passType != UnityEngine.Rendering.PassType.Normal), Is.True);
                var findings = VfxShaderVariantAudit.Audit(new[] { _prefabPath }, collection, true);
                Assert.That(findings.Any(finding => finding.Code == "VFX_SVC_PASS_COVERAGE_PARTIAL"), Is.False,
                    string.Join("\n", findings.Select(finding => finding.Message)));
                Assert.That(findings.Any(finding => finding.Code == "VFX_SVC_MISSING_MATERIAL_VARIANT"), Is.False,
                    string.Join("\n", findings.Select(finding => finding.Message)));
            }
            finally
            {
                Object.DestroyImmediate(collection);
            }
        }

        [Test]
        public void ImplicitTextureAndShaderFollowTheNearestExplicitMaterialBundle()
        {
            var report = Inspect(Catalog(true, "materials.bundle"));
            Assert.That(report.Errors, Is.Zero, JsonUtility.ToJson(report));
            var effect = report.Assets.Single(record => record.Type == "VfxPrefab");
            var material = effect.RenderingDependencies.Single(dependency => dependency.Path == _materialPath);
            Assert.That(material.Inclusion, Is.EqualTo("ExplicitCatalog"));
            foreach (var dependency in effect.RenderingDependencies.Where(dependency => dependency.Path != _materialPath))
                CollectionAssert.AreEqual(new[] { "materials.bundle" }, dependency.ImplicitOwnerBundleNames);
        }

        [Test]
        public void ExplicitMaterialInUnreachableBundleIsAnError()
        {
            var report = Inspect(Catalog(true));
            Assert.That(report.Findings.Any(finding => finding.Rule == "AB_RENDER_DEPENDENCY_UNREACHABLE" && finding.Level == "Error"), Is.True);
        }

        [Test]
        public void CatalogDependencyMustReferToAnExistingBundle()
        {
            var report = Inspect(Catalog(false, "missing.bundle"));
            Assert.That(report.Findings.Any(finding => finding.Rule == "AB_CATALOG_MISSING_DEPENDENCY"), Is.True);
        }

        [Test]
        public void IntentionallyUnassignedTexturesAreValid()
        {
            _material.mainTexture = null;
            EditorUtility.SetDirty(_material);
            AssetDatabase.SaveAssets();
            var report = Inspect(Catalog());
            Assert.That(report.Findings.Any(finding => finding.Rule == "MATERIAL_TEXTURE_REFERENCE_MISSING"), Is.False);
            Assert.That(report.Errors, Is.Zero, JsonUtility.ToJson(report));
        }

        [Test]
        public void CatalogAndManifestMustHaveTheSameReachableDependencies()
        {
            var catalog = Catalog(true, "materials.bundle");
            var manifest = new BundleManifest
            {
                version = catalog.contentVersion,
                platform = catalog.platform,
                bundles = new[]
                {
                    new BundleManifestEntry { name = "fx.bundle", assets = new[] { _prefabPath } },
                    new BundleManifestEntry { name = "materials.bundle", assets = new[] { _materialPath } }
                }
            };
            var report = Inspect(catalog, manifest);
            Assert.That(report.Findings.Any(finding => finding.Rule == "AB_CATALOG_MANIFEST_DEPENDENCY_MISMATCH"), Is.True);
        }

        [Test]
        public void MatchingManifestDoesNotRequireImplicitAssetsInItsExplicitAssetLists()
        {
            var catalog = Catalog(true, "materials.bundle");
            var manifest = new BundleManifest
            {
                version = catalog.contentVersion,
                platform = catalog.platform,
                bundles = new[]
                {
                    new BundleManifestEntry { name = "fx.bundle", assets = new[] { _prefabPath }, deps = new[] { "materials.bundle" } },
                    new BundleManifestEntry { name = "materials.bundle", assets = new[] { _materialPath } }
                }
            };
            var report = Inspect(catalog, manifest);
            Assert.That(report.Errors, Is.Zero, JsonUtility.ToJson(report));
        }

        [Test]
        public void PackageShaderDependenciesAreIncludedWhenTheProjectHasThem()
        {
            var shaderPath = AssetDatabase.GetAllAssetPaths()
                .FirstOrDefault(path => path.StartsWith("Packages/", StringComparison.Ordinal) &&
                    path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) &&
                    AssetDatabase.LoadAssetAtPath<Shader>(path) != null);
            if (shaderPath == null) Assert.Ignore("No package Shader is installed in this project.");
            _material.shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath);
            EditorUtility.SetDirty(_material);
            AssetDatabase.SaveAssets();
            var report = Inspect(Catalog());
            var effect = report.Assets.Single(record => record.Type == "VfxPrefab");
            Assert.That(effect.RenderingDependencies.Any(dependency => dependency.Path == shaderPath && dependency.Type == "Shader"), Is.True);
        }
    }
}
