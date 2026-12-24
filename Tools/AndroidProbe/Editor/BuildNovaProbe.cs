using System;
using System.IO;
using Nova.Framework.Assets;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildNovaProbe
{
    public static void Build()
    {
        const string output = "Builds/AbProbe/";
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android || !File.Exists("probe-modulus.txt"))
            throw new InvalidOperationException("Run only in the Android probe build workspace.");
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "com.nova.validation.abhttp");
        PlayerSettings.Android.useCustomKeystore = false;
        PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
        PlayerSettings.Android.forceInternetPermission = true;
        EditorUserBuildSettings.buildAppBundle = false;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        var probe = new GameObject("Validation").AddComponent<NovaAbHttpPlayerProbe>();
        probe.testModulus = File.ReadAllText("probe-modulus.txt").Trim();
        probe.surfaceShader = Shader.Find("Unlit/Color");
        if (!probe.surfaceShader) throw new InvalidOperationException("Missing test shader.");
        const string path = "Assets/NovaValidation/Probe.unity";
        if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException(path);
        var asset = NovaAbHttpPlayerProbe.Key;
        Directory.CreateDirectory(Path.GetDirectoryName(asset));
        foreach (var version in new[] { "v1", "v2" })
        {
            File.WriteAllText(asset, version);
            AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var dir = output + "fixture/" + version;
            Directory.CreateDirectory(dir);
            const string name = "probe.bundle";
            var result = BuildPipeline.BuildAssetBundles(dir,
                new[] { new AssetBundleBuild { assetBundleName = name, assetNames = new[] { asset } } },
                BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle,
                BuildTarget.Android);
            if (!result) throw new IOException("Failed to build " + version);
            var file = Path.Combine(dir, name);
            var manifest = new RemoteBundleManifest
            {
                version = version, platform = "Android", generatedAt = DateTime.UtcNow.ToString("O"),
                bundles = new[] { new RemoteBundleEntry
                {
                    name = name, logicalName = name, hash = result.GetAssetBundleHash(name).ToString(),
                    size = new FileInfo(file).Length, sha256 = AssetBundleIntegrity.Sha256File(file),
                    crc = AssetBundleIntegrity.Crc32File(file), assets = new[] { asset }
                } }
            };
            File.WriteAllText(Path.Combine(dir, "payload.json"), JsonUtility.ToJson(manifest));
        }
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            target = BuildTarget.Android,
            scenes = new[] { path },
            locationPathName = output + "probe.apk",
            options = BuildOptions.None
        });
        if (report.summary.result != BuildResult.Succeeded) throw new IOException("APK build failed.");
    }
}
