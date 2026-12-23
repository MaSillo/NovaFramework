#if UNITY_EDITOR
using System.IO;
using Nova.Framework.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Nova.Editor.Build
{
    /// <summary>Creates the portable VFX and NovaEffectItem sample assets used by rendering validation.</summary>
    public static class RenderingVfxSampleBuilder
    {
        private const string Root = "Assets/Nova/Examples/Rendering/Vfx";
        private const string TexturePath = Root + "/NovaVfxPulse.png";
        private const string MaterialPath = Root + "/NovaVfxPulse.mat";
        private const string EffectPath = Root + "/NovaVfxPulse.prefab";
        private const string LauncherPath = Root + "/NovaVfxSampleLauncher.prefab";
        private const string VariantsPath = Root + "/NovaVfxPulseVariants.shadervariants";
        private const string EffectBundle = "nova_vfx_sample_effect";
        private const string SharedBundle = "nova_vfx_sample_shared";

        [MenuItem("Nova/Rendering/Create VFX Sample Assets")]
        public static void Create()
        {
            EnsureFolder();
            var shaderName = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null
                ? "Universal Render Pipeline/Particles/Simple Lit"
                : "Sprites/Default";
            var shader = Shader.Find(shaderName);
            if (shader == null)
                throw new System.InvalidOperationException("The VFX sample shader is unavailable: " + shaderName);

            CreatePulseTexture();
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(TexturePath);
            var material = CreatePulseMaterial(texture, shader);
            CreateEffectPrefab(material);
            CreateLauncherPrefab();
            CreateSampleVariants();
            AssignBundle(MaterialPath, SharedBundle);
            AssignBundle(TexturePath, SharedBundle);
            AssignBundle(VariantsPath, SharedBundle);
            AssignBundle(EffectPath, EffectBundle);
            AssignBundle(LauncherPath, string.Empty);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[Nova] VFX 示例资源已生成。特效 key: " + EffectPath +
                      "，AB: " + EffectBundle + "，材质和贴图 AB: " + SharedBundle);
        }

        private static void EnsureFolder()
        {
            var parts = Root.Split('/');
            var current = parts[0];
            for (var i = 1; i < parts.Length; i++)
            {
                var next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }

        private static void CreatePulseTexture()
        {
            const int size = 128;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = "NovaVfxPulse",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color[size * size];
            var center = (size - 1) * 0.5f;
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var dx = (x - center) / center;
                var dy = (y - center) / center;
                var radius = Mathf.Sqrt(dx * dx + dy * dy);
                var core = Mathf.Clamp01(1f - radius);
                var alpha = Mathf.Pow(core, 1.65f) * Mathf.Clamp01((1f - radius) * 5.5f);
                pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
            }
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            File.WriteAllBytes(TexturePath, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(TexturePath, ImportAssetOptions.ForceSynchronousImport);
            var importer = AssetImporter.GetAtPath(TexturePath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Default;
                importer.alphaIsTransparency = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Bilinear;
                importer.mipmapEnabled = false;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }
        }

        private static Material CreatePulseMaterial(Texture2D texture, Shader shader)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (material == null)
            {
                material = new Material(shader) { name = "NovaVfxPulse" };
                AssetDatabase.CreateAsset(material, MaterialPath);
            }
            material.shader = shader;
            // A previously generated shader may leave keywords that do not exist on the
            // selected shader. Clear them before collecting variants for the sample.
            material.shaderKeywords = new string[0];
            material.mainTexture = texture;
            material.color = Color.white;
            EditorUtility.SetDirty(material);
            return material;
        }

        private static void CreateEffectPrefab(Material material)
        {
            var preview = EditorSceneManager.NewPreviewScene();
            GameObject root = null;
            try
            {
                root = new GameObject("NovaVfxPulse");
                SceneManager.MoveGameObjectToScene(root, preview);
                var particles = root.AddComponent<ParticleSystem>();
                var main = particles.main;
                main.duration = 0.7f;
                main.loop = false;
                main.playOnAwake = false;
                main.maxParticles = 96;
                main.simulationSpace = ParticleSystemSimulationSpace.Local;
                main.startLifetime = new ParticleSystem.MinMaxCurve(0.38f, 0.68f);
                main.startSpeed = new ParticleSystem.MinMaxCurve(1.3f, 2.4f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.2f, 0.42f);
                main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.2f, 0.95f, 1f, 1f),
                    new Color(1f, 0.2f, 0.75f, 1f));

                var emission = particles.emission;
                emission.rateOverTime = 0f;
                emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)30, (short)30) });
                var shape = particles.shape;
                shape.shapeType = ParticleSystemShapeType.Sphere;
                shape.radius = 0.12f;

                var size = particles.sizeOverLifetime;
                size.enabled = true;
                size.size = new ParticleSystem.MinMaxCurve(1f,
                    new AnimationCurve(new Keyframe(0f, 0.22f), new Keyframe(0.25f, 1f), new Keyframe(1f, 0f)));

                var particleRenderer = root.GetComponent<ParticleSystemRenderer>();
                particleRenderer.renderMode = ParticleSystemRenderMode.Billboard;
                particleRenderer.alignment = ParticleSystemRenderSpace.View;
                particleRenderer.sharedMaterial = material;
                particleRenderer.sortingFudge = 0.1f;
                PrefabUtility.SaveAsPrefabAsset(root, EffectPath);
            }
            finally
            {
                if (root != null) Object.DestroyImmediate(root);
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        private static void CreateLauncherPrefab()
        {
            var preview = EditorSceneManager.NewPreviewScene();
            GameObject root = null;
            try
            {
                root = new GameObject("NovaVfxSampleLauncher");
                SceneManager.MoveGameObjectToScene(root, preview);
                var item = root.AddComponent<NovaEffectItem>();
                var serialized = new SerializedObject(item);
                serialized.FindProperty("_assetKey").stringValue = EffectPath;
                serialized.FindProperty("_playOnEnable").boolValue = true;
                var options = serialized.FindProperty("_options");
                options.FindPropertyRelative("AdaptParticleScaleToScreenWidth").boolValue = true;
                options.FindPropertyRelative("ScaleMode").enumValueIndex = (int)VfxScaleMode.ParticleRenderers;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.SaveAsPrefabAsset(root, LauncherPath);
            }
            finally
            {
                if (root != null) Object.DestroyImmediate(root);
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        private static void CreateSampleVariants()
        {
            var collection = AssetDatabase.LoadAssetAtPath<ShaderVariantCollection>(VariantsPath);
            if (!collection)
            {
                collection = new ShaderVariantCollection { name = "NovaVfxPulseVariants" };
                AssetDatabase.CreateAsset(collection, VariantsPath);
            }
            collection.Clear();
            var result = VfxShaderVariantCollector.Collect(new[] { EffectPath }, collection,
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null);
            if (collection.variantCount == 0)
                throw new System.InvalidOperationException("The VFX sample shader yielded no collectable variants.");
            if (result.UnresolvedShaders != 0)
                Debug.LogWarning("[Nova] VFX sample collection contains partial pass coverage. See the Shader Variant coverage audit.");
            EditorUtility.SetDirty(collection);
        }

        private static void AssignBundle(string path, string bundleName)
        {
            var importer = AssetImporter.GetAtPath(path);
            if (importer == null) throw new System.InvalidOperationException("Could not import sample asset " + path);
            importer.assetBundleName = bundleName;
            importer.assetBundleVariant = string.Empty;
        }
    }
}
#endif
