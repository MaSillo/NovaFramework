#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Nova.Framework.Services;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Nova.Components.Tests")]

namespace Nova.Editor.Build
{
    /// <summary>本次 Player 构建的最终结果。只有 Player 和发布清单均完成后才会成功。</summary>
    public sealed class PlayerBuildResult
    {
        public BuildTarget Target { get; }
        public string Output { get; }
        public BuildResult Status { get; }
        public bool Succeeded => Status == BuildResult.Succeeded;
        public string Error { get; }
        public string ManifestPath { get; }
        public int ExitCode { get; }

        public PlayerBuildResult(BuildTarget target, string output, BuildResult status,
            string error = null, string manifestPath = null, int failureCode = 1)
        {
            Target = target;
            Output = output;
            Status = status;
            Error = error;
            ManifestPath = manifestPath;
            ExitCode = Succeeded ? 0 : failureCode;
        }
    }

    /// <summary>
    /// 播放器构建入口。既可在编辑器菜单触发，也可被 CI / batchmode 调用：
    /// Unity.exe -batchmode -quit -projectPath &lt;proj&gt; -buildTarget Android \
    ///   -executeMethod Nova.Editor.Build.PlayerBuilder.BuildAndroidApk -logFile build.log
    ///
    /// HybridCLR 集成说明：
    /// 启用 HybridCLR 后，IL2CPP 构建前必须执行 GenerateAll（生成 link.xml、
    /// AOT 泛型引用、桥接函数）。否则热更代码在真机上会因泛型实例化
    /// 缺失而崩溃——这类崩溃只在真机出现，Editor 完全看不到。
    ///
    /// 这里通过反射调用 HybridCLR 的命令，原因：
    /// HybridCLR 是可选依赖，未安装时 Nova 仍要能编译和构建。
    /// </summary>
    public static class PlayerBuilder
    {
        public const string DefaultStartupScene = "Assets/Nova/Scenes/NovaStartup.unity";
        public const string AndroidOutput = "Builds/Android/NovaStartup.apk";
        public const string AndroidReleaseOutput = "Builds/Android/NovaStartup-Release.apk";
        public const string WindowsOutput = "Builds/Windows/NovaStartup.exe";
        public const string WebGLOutput = "Builds/WebGL";

        // 每次返回独立数组，其他场景通过显式列表构建，避免污染通用入口。
        public static string[] DefaultScenes
        {
            get
            {
                var profile = NovaBuildProfile.LoadOrDefault();
                return profile == null ? new[] { DefaultStartupScene } : profile.PlayerScenes;
            }
        }

        [MenuItem("Nova/Build/Android APK (Development)")]
        public static void BuildAndroidApk() => Build(BuildTarget.Android, AndroidOutput);

        [MenuItem("Nova/Build/Android APK With AssetBundles (Development)")]
        public static void BuildAndroidApkWithAssetBundles()
            => BuildWithAssetBundles(BuildTarget.Android, AndroidOutput);

        [MenuItem("Nova/Build/Android APK (Release)")]
        public static void BuildAndroidApkRelease() => Build(BuildTarget.Android, AndroidReleaseOutput, false);

        [MenuItem("Nova/Build/Windows (Development)")]
        public static void BuildWindows() => Build(BuildTarget.StandaloneWindows64, WindowsOutput);

        [MenuItem("Nova/Build/WebGL (Development)")]
        public static void BuildWebGL() => Build(BuildTarget.WebGL, WebGLOutput);

        [MenuItem("Nova/Build/WebGL With AssetBundles (Development)")]
        public static void BuildWebGLWithAssetBundles()
            => BuildWithAssetBundles(BuildTarget.WebGL, WebGLOutput);

        /// <summary>
        /// 一键完成资源与 Player 构建，适合本地交付和 CI。
        /// AssetBundle 会写入 StreamingAssets/AB，随后随 Player 一起进入包体。
        /// CDN 增量发布仍需单独把该目录上传到目标平台版本目录。
        /// </summary>
        public static PlayerBuildResult BuildWithAssetBundles(BuildTarget target, string output, bool development = true)
            => Complete(BuildWithResult(target, output, DefaultScenes, development, true));

        public static PlayerBuildResult Build(BuildTarget target, string output, bool development = true)
            => Build(target, output, DefaultScenes, development);

        /// <summary>Build a player with an explicit scene list, useful for custom applications and CI jobs.</summary>
        public static PlayerBuildResult Build(BuildTarget target, string output, string[] scenes, bool development = true)
            => Complete(BuildWithResult(target, output, scenes, development));

        private static PlayerBuildResult Complete(PlayerBuildResult result)
        {
            if (!result.Succeeded)
                Debug.LogError($"[Nova] Build failed target={result.Target} output={result.Output}\n{result.Error}");
            if (Application.isBatchMode) EditorApplication.Exit(result.ExitCode);
            return result;
        }

        /// <summary>流程宿主使用此入口，始终返回本次结果，不主动退出 batchmode 编辑器。</summary>
        public static PlayerBuildResult BuildWithResult(BuildTarget target, string output, string[] scenes,
            bool development = true, bool buildAssetBundles = false)
        {
            if (!IsActiveBuildTarget(target))
                return new PlayerBuildResult(target, output, BuildResult.Failed, BuildTargetMismatch(target), failureCode: 2);

            try
            {
                if (scenes == null || scenes.Length == 0)
                    throw new ArgumentException("At least one scene is required for a Player build.", nameof(scenes));
                if (string.IsNullOrWhiteSpace(output))
                    throw new ArgumentException("A Player build output path is required.", nameof(output));
                var usesBuiltinApplication = false;
                foreach (var scene in scenes)
                {
                    var asset = string.IsNullOrWhiteSpace(scene) ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(scene);
                    if (asset == null)
                        throw new InvalidDataException($"Player 场景不存在或无效：{scene}");
                    var path = AssetDatabase.GetAssetPath(asset);
                    if (string.Equals(path, DefaultStartupScene, StringComparison.OrdinalIgnoreCase))
                        usesBuiltinApplication = true;
                }

                var profile = NovaBuildProfile.LoadOrDefault();
                var contentVersion = profile != null ? profile.ContentVersion : PlayerSettings.bundleVersion;
                if (buildAssetBundles && !AssetBundleBuilder.Build(target, contentVersion))
                    throw new InvalidOperationException($"AssetBundle 资源阶段失败，终止 Player 构建 target={target}");

                var outputDirectory = Path.GetDirectoryName(output);
                if (!string.IsNullOrEmpty(outputDirectory)) Directory.CreateDirectory(outputDirectory);

                var projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
                if (string.IsNullOrEmpty(projectRoot))
                    throw new InvalidOperationException("Could not resolve Unity project root.");

                var hybridClr = IsHybridClrEnabled();
                var requireHybridClr = profile == null ? hybridClr : profile.RequireHybridClrForIl2Cpp;
                var failCompile = profile == null || profile.FailBuildOnHotUpdateCompileError;
                var requireBundlesForRelease = profile == null || profile.RequireAssetBundlesForRelease;
                var isIl2Cpp = IsIl2CppTarget(target);

                if (isIl2Cpp && requireHybridClr && !hybridClr)
                    throw new InvalidOperationException("当前 NovaBuildProfile 要求启用 HybridCLR，请先配置 HybridCLR 或关闭该要求。");

                // 静态构建由 Unity 直接链接业务层，不能把上次构建残留的 DLL 放进新包。
                var includePayload = usesBuiltinApplication && hybridClr;
                var prebuildStatus = "not-required";
                var prebuildSucceeded = true;
                if (isIl2Cpp && hybridClr)
                {
                    prebuildSucceeded = WithPlayerSettings(scenes, development,
                        () => RunHybridCLRPrebuild(requireHybridClr));
                    prebuildStatus = prebuildSucceeded ? "generated" : "skipped-or-unavailable";
                }

                var compileSucceeded = hybridClr && RunCompileHotUpdateDlls(target, development, failCompile ||
                    (isIl2Cpp && requireHybridClr));
                if (includePayload && !prebuildSucceeded)
                    throw new InvalidOperationException("本次 HybridCLR GenerateAll 未成功，已阻止打入旧 AOT 元数据。");
                if (!compileSucceeded && includePayload)
                    throw new InvalidOperationException("本次 HybridCLR 编译未成功，已阻止打入旧启动 DLL。");
                var hotUpdateDirectory = ResolveHotUpdateDllDirectory(target, projectRoot);
                var aotMetadataDirectory = ResolveAotMetadataDirectory(target, projectRoot);

                if (isIl2Cpp && requireHybridClr)
                {
                    NovaReleaseManifestUtility.ThrowIfMissingAssemblies(
                        Nova.Framework.Services.HotUpdateAssemblyList.HotUpdateAssemblies,
                        hotUpdateDirectory, "HybridCLR hot-update DLL");
                    NovaReleaseManifestUtility.ThrowIfMissingAssemblies(
                        Nova.Framework.Services.HotUpdateAssemblyList.AotMetaAssemblies,
                        aotMetadataDirectory, "HybridCLR AOT metadata DLL");
                    if (!prebuildSucceeded)
                        throw new InvalidOperationException("HybridCLR GenerateAll did not complete.");
                }

                // With HybridCLR, NovaStartup loads app assemblies from StreamingAssets/NovaApplication.
                // Stage only artifacts emitted for this exact target so an old platform DLL cannot be reused.
                var applicationStagingRoot = includePayload
                    ? NovaApplicationPayloadStager.Stage(projectRoot, hotUpdateDirectory, aotMetadataDirectory, isIl2Cpp)
                    : null;

                var bundleRoot = Path.Combine(projectRoot,
                    AssetBundleBuilder.OutputFolder.Replace('/', Path.DirectorySeparatorChar));
                var bundlesIncluded = IsMatchingCatalog(bundleRoot, target, contentVersion);
                if (!development && requireBundlesForRelease && !bundlesIncluded)
                    throw new InvalidOperationException(
                        $"Release build requires an AssetBundle catalog for {target} and content version " +
                        $"'{contentVersion}'. Run Build With AssetBundles or rebuild the matching catalog first.");

                if (bundlesIncluded)
                {
                    NovaReleaseManifestUtility.ClearHotUpdateStaging(bundleRoot);
                    if (compileSucceeded)
                        NovaReleaseManifestUtility.CopyAssemblies(
                            HotUpdateAssemblyList.HotUpdateAssemblies,
                            hotUpdateDirectory, bundleRoot, "hotfix/dll");
                    if (compileSucceeded && isIl2Cpp && prebuildSucceeded)
                        NovaReleaseManifestUtility.CopyAssemblies(
                            HotUpdateAssemblyList.AotMetaAssemblies,
                            aotMetadataDirectory, bundleRoot, "hotfix/aot");
                }

                var manifest = NovaReleaseManifestUtility.Create(contentVersion, target, development,
                    bundlesIncluded, bundleRoot, compileSucceeded, prebuildStatus);
                if (!hybridClr) manifest.hotUpdateCompileStatus = "not-required";
                if (includePayload)
                {
                    manifest.applicationPayloadIncluded = true;
                    manifest.applicationAssemblies = NovaApplicationPayloadStager.Describe(
                        applicationStagingRoot, "hotfix/dll", Nova.Framework.Services.HotUpdateAssemblyList.HotUpdateAssemblies);
                    manifest.applicationAotMetadataAssemblies = isIl2Cpp
                        ? NovaApplicationPayloadStager.Describe(applicationStagingRoot, "hotfix/aot",
                            Nova.Framework.Services.HotUpdateAssemblyList.AotMetaAssemblies)
                        : Array.Empty<NovaReleaseArtifact>();
                }
                NovaReleaseManifestUtility.WriteContentManifest(manifest, bundleRoot);

                // StreamingAssets contains the catalog, loose hot-update files and content manifest.
                // Refresh before BuildPlayer so the exact inventoried files enter the Player.
                if (bundlesIncluded || includePayload) AssetDatabase.Refresh();

                var options = new BuildPlayerOptions
                {
                    scenes = scenes,
                    locationPathName = output,
                    target = target,
                    options = development ? BuildOptions.Development : BuildOptions.None,
                };

                // A normal APK build must produce an installable .apk. Unity persists this editor setting,
                // so temporarily disable Gradle project export and restore the user's original setting.
                var buildApk = target == BuildTarget.Android &&
                               output.EndsWith(".apk", StringComparison.OrdinalIgnoreCase);
                var previousGradleExport = EditorUserBuildSettings.exportAsGoogleAndroidProject;
                BuildReport report;
                try
                {
                    if (buildApk)
                    {
                        EditorUserBuildSettings.exportAsGoogleAndroidProject = false;
                        Debug.Log("[Nova] Android APK output selected; Gradle project export disabled for this build");
                    }
                    report = WithPlayerStreamingAssets(AssetBundleBuilder.OutputFolder,
                        "Assets/StreamingAssets/" + NovaApplicationPayloadStager.StreamingFolder,
                        bundlesIncluded, includePayload,
                        () => WithPlayerSettings(scenes, development, () => BuildPipeline.BuildPlayer(options)));
                }
                finally
                {
                    if (buildApk)
                        EditorUserBuildSettings.exportAsGoogleAndroidProject = previousGradleExport;
                }

                if (report == null)
                    throw new InvalidOperationException("BuildPlayer 未返回本次构建报告。");
                var summary = report.summary;
                Debug.Log($"[Nova] Build result={summary.result} target={target} output={output} " +
                          $"size={summary.totalSize} errors={summary.totalErrors} warnings={summary.totalWarnings}");

                if (summary.result == BuildResult.Succeeded)
                {
                    manifest.playerFiles = NovaReleaseManifestUtility.DescribePlayerOutput(output);
                    if (manifest.playerFiles.Length == 0)
                        throw new InvalidDataException($"Player build succeeded but produced no files at '{output}'.");
                    manifest.generatedAtUtc = DateTime.UtcNow.ToString("o");
                    var manifestPath = GetReleaseManifestPath(output);
                    Directory.CreateDirectory(Path.GetDirectoryName(manifestPath) ?? projectRoot);
                    File.WriteAllText(manifestPath, manifest.ToJson(true));
                    Debug.Log($"[Nova] Release manifest written → {manifestPath} | " +
                              $"release={manifest.releaseId} bundles={manifest.bundles.Length} " +
                              $"hotfix={manifest.hotUpdateAssemblies.Length} aot={manifest.aotMetadataAssemblies.Length}");
                    return new PlayerBuildResult(target, output, BuildResult.Succeeded, manifestPath: manifestPath);
                }
                return new PlayerBuildResult(target, output, summary.result,
                    $"BuildPlayer {summary.result}, target={target}, errors={summary.totalErrors}");
            }
            catch (Exception exception)
            {
                return new PlayerBuildResult(target, output, BuildResult.Failed, exception.ToString());
            }
        }

        // ── HybridCLR 集成 ───────────────────────────────────

        internal static bool IsHybridClrEnabled()
        {
            var type = Type.GetType("HybridCLR.Editor.Settings.HybridCLRSettings, HybridCLR.Editor");
            if (type == null) return false;
            var instance = type.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (instance == null || !(type.GetField("enable")?.GetValue(instance) is bool enabled))
                throw new InvalidOperationException("无法读取 HybridCLR 启用状态，终止启动 DLL 打包。");
            return enabled;
        }

        private static bool IsIl2CppTarget(BuildTarget target)
        {
            // WebGL 强制 IL2CPP；Android/Standalone 取决于项目设置
            if (target == BuildTarget.WebGL) return true;

            var group = BuildPipeline.GetBuildTargetGroup(target);

            // Unity 2022 里 BuildTargetGroup 没有 ToNamedBuildTarget 扩展，
            // 需要用 NamedBuildTarget.FromBuildTargetGroup 转换。
            var named = NamedBuildTarget.FromBuildTargetGroup(group);
            var backend = PlayerSettings.GetScriptingBackend(named);

            return backend == ScriptingImplementation.IL2CPP;
        }

        /// <summary>
        /// 执行 HybridCLR 构建前处理。
        ///
        /// GenerateAll 做三件事：
        ///   1. 生成 link.xml（防止 AOT 裁剪掉热更需要的类型）
        ///   2. 生成 AOTGenericReferences.cs（泛型实例化清单）
        ///   3. 生成桥接函数
        ///
        /// 本项目的 GenerateAll 会先生成本次裁剪 DLL，再生成桥接与泛型引用。
        /// 首次构建也执行完整流程，生成后按清单校验，不依赖上次构建的缓存。
        /// </summary>
        private static bool RunHybridCLRPrebuild(bool required)
        {
            var type = Type.GetType("HybridCLR.Editor.Commands.PrebuildCommand, HybridCLR.Editor");

            if (type == null)
            {
                return HybridClrUnavailable(required, "HybridCLR 未安装，跳过 GenerateAll");
            }

            var method = type.GetMethod("GenerateAll",
                BindingFlags.Public | BindingFlags.Static);

            if (method == null)
            {
                return HybridClrUnavailable(required, "HybridCLR.PrebuildCommand.GenerateAll 未找到");
            }

            Debug.Log("[Nova] 执行 HybridCLR GenerateAll（link.xml / AOT 泛型引用 / 桥接函数）");

            try
            {
                method.Invoke(null, null);
                Debug.Log("[Nova] HybridCLR GenerateAll 完成");
                return true;
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException tie ? tie.InnerException : ex;

                if (required)
                    throw new InvalidOperationException(
                        $"HybridCLR GenerateAll 失败，终止构建：{inner?.Message}", inner);
                Debug.LogWarning($"[Nova] HybridCLR GenerateAll failed, strict gate is disabled: {inner?.Message}");
                return false;
            }
        }

        /// <summary>
        /// HybridCLR GenerateAll builds linker inputs from EditorBuildSettings.scenes.
        /// Scope that list to this Player build, then restore the editor's exact list even on failure.
        /// </summary>
        internal static T WithPlayerSettings<T>(string[] scenePaths, bool development, Func<T> action)
        {
            if (scenePaths == null || scenePaths.Length == 0)
                throw new ArgumentException("At least one scene is required.", nameof(scenePaths));
            if (action == null) throw new ArgumentNullException(nameof(action));

            var previousScenes = Array.ConvertAll(EditorBuildSettings.scenes,
                scene => new EditorBuildSettingsScene(scene.path, scene.enabled));
            var previousDevelopment = EditorUserBuildSettings.development;
            try
            {
                var scopedScenes = new EditorBuildSettingsScene[scenePaths.Length];
                for (var i = 0; i < scenePaths.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(scenePaths[i]))
                        throw new ArgumentException("Build scene paths cannot be empty.", nameof(scenePaths));
                    scopedScenes[i] = new EditorBuildSettingsScene(scenePaths[i], true);
                }

                EditorBuildSettings.scenes = scopedScenes;
                EditorUserBuildSettings.development = development;
                return action();
            }
            finally
            {
                try { EditorBuildSettings.scenes = previousScenes; }
                finally { EditorUserBuildSettings.development = previousDevelopment; }
            }
        }

        /// <summary>
        /// Unity copies all of StreamingAssets. Scope both directories to this Player's manifest,
        /// restoring the original assets and GUIDs even when staging or BuildPlayer fails.
        /// </summary>
        internal static T WithPlayerStreamingAssets<T>(string bundlePath, string applicationPath,
            bool includeBundles, bool includeApplication, Func<T> action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            return WithStreamingFolder(bundlePath, includeBundles,
                () => WithStreamingFolder(applicationPath, includeApplication, action));
        }

        private static T WithStreamingFolder<T>(string assetPath, bool include, Func<T> action)
        {
            if (include || !Directory.Exists(assetPath)) return action();
            // Moving loose AB DLLs anywhere under Assets imports them as managed plugins.
            var staging = Path.GetFullPath("Library/NovaBuildStaging_" + Guid.NewGuid().ToString("N"));
            var staged = Path.Combine(staging, Path.GetFileName(assetPath));
            Directory.CreateDirectory(staging);
            try
            {
                Directory.Move(assetPath, staged);
                if (File.Exists(assetPath + ".meta")) File.Move(assetPath + ".meta", staged + ".meta");
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                return action();
            }
            finally
            {
                var conflict = Path.Combine(staging, "created-during-build");
                try
                {
                    if (Directory.Exists(staged))
                    {
                        // Keep both versions if a build callback wrote to the temporarily vacant path.
                        if (Directory.Exists(assetPath)) Directory.Move(assetPath, conflict);
                        else if (File.Exists(assetPath)) File.Move(assetPath, conflict);
                        if (File.Exists(staged + ".meta") && File.Exists(assetPath + ".meta"))
                            File.Move(assetPath + ".meta", conflict + ".meta");
                        Directory.Move(staged, assetPath);
                        if (File.Exists(staged + ".meta")) File.Move(staged + ".meta", assetPath + ".meta");
                    }
                }
                catch (IOException ex)
                {
                    throw new IOException($"Could not restore {assetPath}. Inspect {staging}.", ex);
                }
                finally
                {
                    AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                }
                if (Directory.GetFileSystemEntries(staging).Length != 0)
                    throw new IOException($"Build changed excluded content at {assetPath}. New files preserved at {staging}.");
                Directory.Delete(staging);
            }
        }

        private static bool HybridClrUnavailable(bool required, string message)
        {
            if (required) throw new InvalidOperationException(message);
            Debug.LogWarning("[Nova] " + message);
            return false;
        }

        /// <summary>
        /// 编译热更 dll。
        ///
        /// 热更程序集已在 <see cref="HotUpdateAssemblyList"/> 中声明时，
        /// CompileDll 错误默认终止构建。NovaBuildProfile 可显式关闭这项门禁，
        /// 但不完整状态会记录到 Release Manifest，不能作为热更就绪的证据。
        /// </summary>
        private static bool RunCompileHotUpdateDlls(BuildTarget target, bool development, bool required)
        {
            var type = Type.GetType("HybridCLR.Editor.Commands.CompileDllCommand, HybridCLR.Editor");

            var requiresHotUpdate = HotUpdateAssemblyList.HotUpdateAssemblies != null &&
                                    HotUpdateAssemblyList.HotUpdateAssemblies.Length > 0;

            if (type == null)
            {
                if (required && IsIl2CppTarget(target) && requiresHotUpdate)
                    throw new InvalidOperationException(
                        "当前 Player 含热更程序集，但未找到 HybridCLR CompileDllCommand，终止构建。" +
                        "请先安装并配置 HybridCLR，或清空 HotUpdateAssemblyList 后再构建纯 AOT Player。");

                Debug.LogWarning("[Nova] HybridCLR 未安装，跳过热更 dll 编译。Release manifest 会标记为 unavailable。");
                return false;
            }

            var method = type.GetMethod("CompileDll",
                new[] { typeof(BuildTarget), typeof(bool) });

            if (method == null && required)
                throw new InvalidOperationException(
                    "已检测到 HybridCLR，但未找到 CompileDll(BuildTarget, bool)，终止构建。");
            if (method == null)
            {
                Debug.LogWarning("[Nova] HybridCLR CompileDll 方法不存在，跳过热更 dll 编译");
                return false;
            }

            Debug.Log($"[Nova] 编译热更 dll target={target} development={development}");

            try
            {
                method.Invoke(null, new object[] { target, development });
                Debug.Log("[Nova] 热更 dll 编译完成");
                return true;
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException tie ? tie.InnerException : ex;

                if (required)
                    throw new InvalidOperationException(
                        $"HybridCLR 热更 dll 编译失败，终止构建：{inner?.Message}", inner);
                Debug.LogWarning($"[Nova] HybridCLR 热更 dll 编译失败，严格门禁已关闭：{inner?.Message}");
                return false;
            }
        }

        private static bool IsMatchingCatalog(string bundleRoot, BuildTarget target, string contentVersion)
        {
            var path = Path.Combine(bundleRoot, AssetBundleBuilder.CatalogFile);
            if (!File.Exists(path)) return false;
            try
            {
                var catalog = Nova.Framework.Assets.AssetBundleCatalog.FromJson(File.ReadAllText(path));
                return catalog != null && catalog.bundles != null && catalog.bundles.Length > 0 &&
                       string.Equals(catalog.platform, target.ToString(), StringComparison.Ordinal) &&
                       string.Equals(catalog.contentVersion, contentVersion, StringComparison.Ordinal);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Nova] Existing AssetBundle catalog is unreadable: {ex.Message}");
                return false;
            }
        }

        private static string GetReleaseManifestPath(string output)
        {
            if (Directory.Exists(output))
                return Path.Combine(output, NovaReleaseManifestUtility.ReleaseManifestFile);
            return output + ".release.json";
        }

        internal static string ResolveHotUpdateDllDirectory(BuildTarget target, string projectRoot)
            => ResolveHybridClrOutputDirectory("GetHotUpdateDllsOutputDirByTarget", target,
                Path.Combine("HybridCLRData", "HotUpdateDlls", target.ToString()), projectRoot);

        internal static string ResolveAotMetadataDirectory(BuildTarget target, string projectRoot)
            => ResolveHybridClrOutputDirectory("GetAssembliesPostIl2CppStripDir", target,
                Path.Combine("HybridCLRData", "AssembliesPostIl2CppStrip", target.ToString()), projectRoot);

        private static string ResolveHybridClrOutputDirectory(string methodName, BuildTarget target,
            string fallbackRelativePath, string projectRoot)
        {
            try
            {
                var settingsUtil = Type.GetType("HybridCLR.Editor.SettingsUtil, HybridCLR.Editor");
                var method = settingsUtil?.GetMethod(methodName,
                    BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(BuildTarget) }, null);
                var configuredPath = method?.Invoke(null, new object[] { target }) as string;
                if (!string.IsNullOrWhiteSpace(configuredPath))
                    return Path.IsPathRooted(configuredPath)
                        ? Path.GetFullPath(configuredPath)
                        : Path.GetFullPath(Path.Combine(projectRoot, configuredPath));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Nova] Could not read HybridCLR output setting {methodName}: {ex.Message}");
            }

            return Path.GetFullPath(Path.Combine(projectRoot, fallbackRelativePath));
        }

        private static bool IsActiveBuildTarget(BuildTarget target)
            => EditorUserBuildSettings.activeBuildTarget == target;

        private static string BuildTargetMismatch(BuildTarget target)
        {
            var active = EditorUserBuildSettings.activeBuildTarget;
            var action = Application.isBatchMode
                ? $"请在 Unity 命令行添加 -buildTarget {target} 后重试。"
                : $"请先在 Build Settings 中切换到 {target}，再运行构建菜单。";

            return $"构建目标不匹配：当前活动目标为 {active}，请求目标为 {target}。{action}";
        }
    }
}
#endif


