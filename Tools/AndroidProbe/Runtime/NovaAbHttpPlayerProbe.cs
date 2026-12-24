using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Framework.Assets;
using Nova.ReleaseCrypto.BouncyCastle;
using UnityEngine;
using UnityEngine.Networking;
using Paths = Nova.Framework.Assets.AssetBundlePathResolver;

// Imported only by the disposable Android validation project.
public sealed class NovaAbHttpPlayerProbe : MonoBehaviour, IReleaseManifestPublicKeyProvider
{
    public const string Key = "Assets/NovaValidation/Generated/Probe.txt";
    const string Url = "http://127.0.0.1:28765/";
    const string Marker = "NOVA_AB_HTTP_PLAYER|";
    static readonly string[] Stages = { "PREPARED_V1", "PREPARED_V2", "PREPARED_FAILURE", "PASS" };
    static readonly CancellationToken Token = CancellationToken.None;
    public string testModulus;
    public Shader surfaceShader;

    public bool TryGetPublicKey(string id, out RSAParameters key)
    {
        key = new RSAParameters { Modulus = Convert.FromBase64String(testModulus), Exponent = new byte[] { 1, 0, 1 } };
        return id == "probe";
    }

    static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    async void Start()
    {
        try
        {
            Paths.Initialize();
            var phase = PlayerPrefs.GetInt("phase", 0);
            Require(phase >= 0 && phase < Stages.Length, "Unexpected phase " + phase);
            if (phase > 0) await CheckAsset(phase == 1 ? "v1" : "v2");
            if (phase < 2)
            {
                var version = phase == 0 ? "v1" : "v2";
                await UpdateVersion(version);
                await CheckAsset(version);
                if (phase == 1) Require(!Directory.Exists(Paths.GetCacheRoot("v1")), "Obsolete V1 retained");
            }
            if (phase == 2)
            {
                await UpdateVersion("invalid");
                await UpdateVersion("corrupt");
                await UpdateVersion("failure");
                await CheckAsset("v2");
            }
            if (phase == 3) await CheckRendering();
            PlayerPrefs.SetInt("phase", phase + 1);
            PlayerPrefs.Save();
            Debug.Log(Marker + Stages[phase] + "|Android|active=" + Paths.CurrentVersion +
                      "|gpu=" + SystemInfo.graphicsDeviceName + "|api=" + SystemInfo.graphicsDeviceType);
        }
        catch (Exception error)
        {
            Debug.LogError(Marker + "FAIL|Android|" + error);
        }
    }

    async UniTask UpdateVersion(string version)
    {
        var updater = new BundleUpdater(new BundleDownloadOptions
        {
            RemoteBaseUrl = Url + version,
            RetryDelaySeconds = 0.2f,
            MaxRetry = 3,
            RequireManifestVerification = true,
            ManifestVerifier = new RsaPssSha256ReleaseManifestVerifier(this,
                m => m.platform == "Android" && m.version == version ? null : "Wrong platform or version",
                new BouncyCastleRsaPssSha256SignatureBackend())
        });
        RemoteBundleManifest manifest;
        try { manifest = await updater.FetchManifestAsync(Token); }
        catch (InvalidOperationException e) when (version == "invalid" && e.Message.Contains("signature is invalid"))
        {
            Debug.Log("NOVA_PROBE_REJECTED_SIGNATURE");
            return;
        }
        Require(version != "invalid", "Accepted invalid signature");
        var plan = updater.Plan(manifest, await AssetBundleProvider.LoadCatalogsForUpdateAsync(Token));
        Require(plan.ToDownload.Length == 1, "Expected a download for " + version);
        if (version == "v2")
        {
            var name = plan.ToDownload[0];
            using var req = UnityWebRequest.Get(Url + version + "/" + name);
            req.SetRequestHeader("Range", "bytes=0-127");
            await req.SendWebRequest().ToUniTask();
            Require(req.responseCode == 206 && req.downloadHandler.data.Length == 128, "No partial response");
            var temporary = Paths.GetCachedBundlePath(name, version) + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(temporary));
            File.WriteAllBytes(temporary, req.downloadHandler.data);
        }
        var report = await updater.DownloadAsync(manifest, plan);
        if (version == "corrupt" || version == "failure")
        {
            var reason = version == "failure" ? "404" : "crc mismatch";
            Require(report.Failed == 1 && report.Summary.Contains(reason), report.Summary);
            Require(Paths.CurrentVersion == "v2" && !File.Exists(Paths.GetCachedCatalogPath(version)),
                    "Failed update became active");
            Debug.Log("NOVA_PROBE_REJECTED_" + version + " " + report.Summary);
        }
        else Require(report.Success && report.Downloaded == 1, report.Summary);
    }

    static async UniTask CheckAsset(string expected)
    {
        Require(Paths.CurrentVersion == expected && File.ReadAllText(Paths.ActiveVersionPath).Trim() == expected,
                "Unexpected active version " + Paths.CurrentVersion);
        var provider = await AssetBundleProvider.CreateAsync(Token);
        var asset = await provider.LoadAsync(Key, typeof(TextAsset), Token) as TextAsset;
        Require(asset && asset.text == expected && provider.LoadedBundleCount == 1, "Unexpected asset " + expected);
        provider.Unload(Key);
        Require(provider.LoadedBundleCount == 0, "Unreleased Bundle");
        await UniTask.Yield();
    }

    // Check the actual framebuffer before and after restoring the camera layer.
    async UniTask CheckRendering()
    {
        var camera = Camera.main;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.green;
        camera.cullingMask = ~0;
        var originalDepth = camera.depth;
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.transform.position = camera.transform.position + camera.transform.forward * 3;
        cube.layer = 8;
        var material = new Material(surfaceShader) { color = Color.red };
        cube.GetComponent<Renderer>().sharedMaterial = material;
        var settings = camera.gameObject.AddComponent<Nova.Components.CameraRenderLayerSettings>();
        settings.CullingMask = ~(1 << cube.layer);
        settings.ApplyDepth = true;
        settings.Depth = originalDepth + 5;
        Require(Mathf.Approximately(camera.depth, originalDepth + 5), "Camera depth was not applied");
        await CheckPixel(true);
        settings.enabled = false;
        Require(camera.cullingMask == ~0 && Mathf.Approximately(camera.depth, originalDepth), "Camera state not restored");
        await CheckPixel(false);
        float sum = 0;
        for (int i = 0; i < 60; ++i)
        {
            await UniTask.DelayFrame(1);
            sum += Time.unscaledDeltaTime;
        }
        Debug.Log("NOVA_PROBE_FRAMES samples=60 meanMs=" + (sum * 1000f / 60f).ToString("F2"));
        Destroy(cube);
        Destroy(material);
    }

    async UniTask CheckPixel(bool hidden)
    {
        await UniTask.DelayFrame(5);
        await UniTask.WaitForEndOfFrame(this);
        var pixel = new Texture2D(1, 1);
        pixel.ReadPixels(new Rect(Screen.width / 2, Screen.height / 2, 1, 1), 0, 0);
        var color = pixel.GetPixel(0, 0);
        Destroy(pixel);
        Require(hidden ? color.g > 0.8f && color.r < 0.2f : color.r > 0.8f && color.g < 0.2f,
                "Unexpected framebuffer " + color);
        Debug.Log("NOVA_PROBE_PIXEL " + color + " quality=" + QualitySettings.GetQualityLevel() +
                  " resolution=" + Screen.width + "x" + Screen.height);
    }
}
