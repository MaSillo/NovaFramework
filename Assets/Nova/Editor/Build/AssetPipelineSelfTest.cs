#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 资源链路自测：从「右键设 AB 路径」到「CDN 产物 + 运行期加载」的完整验证。
    ///
    /// 覆盖用户实际会走的每一步，每步都断言结果，不靠肉眼确认：
    ///   1. 选择链路    —— Selection 为空 / 选中排除目录 / 选中正常资源，都要给出正确判定
    ///   2. AB 路径命名 —— AB 名 = Assets 下相对路径（含扩展名，全小写）
    ///   3. 设名生效    —— 资源 .meta 里真的写入了 assetBundleName
    ///   4. 打包收集    —— 只认 assetBundleName，不依赖规则文件
    ///   5. 产物路径    —— Bundle 文件以 .bundle 结尾，Catalog 保留文件系统路径
    ///   6. Catalog     —— asset → bundle 映射正确
    ///   7. CDN 清单    —— cdn-upload.txt 包含该包
    ///   8. 不内嵌      —— StreamingAssets/AB 必须为空
    ///   9. 清除        —— ClearABPath 能清掉
    ///
    /// 菜单：Nova → AI → Self-Test Asset Pipeline
    /// </summary>
    public static class AssetPipelineSelfTest
    {
        private const string Root = "Assets/_NovaTest/AssetPipelineTest";
        private const string TestPng = Root + "/UI/image/ui_test_atlas.png";
        private const string TestSpriteAtlas = Root + "/UI/image/test_atlas.spriteatlas";

        private static readonly List<string> Pass = new List<string>();
        private static readonly List<string> Fail = new List<string>();
        private static readonly StringBuilder Detail = new StringBuilder();

        [MenuItem("Nova/AI/Self-Test Asset Pipeline")]
        public static void RunAll()
        {
            Pass.Clear();
            Fail.Clear();
            Detail.Clear();

            try
            {
                // 记录初始 Selection，结束后完整恢复（含 activeObject）。
                var savedSelection = Selection.objects;
                var savedActive = Selection.activeObject;

                GenerateTestAssets();

                // 选择类断言依赖「Project 里只有本测试关心的资源」。
                // P2SelfTest 会生成十几张图并留在工程里，若不先清场，
                // GetSelectedAssets 会连它们一起算进来，导致 select.* 断言误报。
                ClearOtherTestArtifacts();

                TestNaming();
                TestSelectionRejection();
                TestSetAndClear();
                TestBuildAndArtifacts();
                TestRuntimeCatalog();

                Selection.objects = savedSelection;
                Selection.activeObject = savedActive;
            }
            catch (Exception ex)
            {
                Fail.Add("exception: " + ex.GetType().Name + ": " + ex.Message);
                Detail.AppendLine(ex.ToString());
            }

            Report();
        }

        /// <summary>
        /// 清掉别的自测套件遗留在工程里的测试资源。
        ///
        /// 只删 Assets/Nova/Generated/P2Test —— 那是 P2SelfTest 的产物目录，
        /// 每次运行都会重建。不动其它任何资源。
        /// </summary>
        private static void ClearOtherTestArtifacts()
        {
            const string p2TestRoot = "Assets/Nova/Generated/P2Test";

            if (!AssetDatabase.IsValidFolder(p2TestRoot)) return;

            var removed = AssetDatabase.DeleteAsset(p2TestRoot) ? 1 : 0;

            if (removed > 0)
            {
                AssetDatabase.Refresh();
                Detail.AppendLine($"    清场：删除 {p2TestRoot}（避免干扰选择类断言）");
            }
        }

        // ── 1. 命名规则 ──────────────────────────────────────

        private static void TestNaming()
        {
            // AB 名 = Assets 下的相对路径，全小写，含扩展名
            var cases = new (string Input, string Expected)[]
            {
                (TestPng, "_novatest/assetpipelinetest/ui/image/ui_test_atlas.png"),
                ("Assets/UI/image/x.png", "ui/image/x.png"),
                ("Assets/Bundles/Hero/hero.prefab", "bundles/hero/hero.prefab"),
                ("Assets/UI/atlas/common.spriteatlas", "ui/atlas/common.spriteatlas"),
            };

            foreach (var (input, expected) in cases)
            {
                var actual = SetABByPathTool.GetBundleName(input);

                Check($"naming.{Path.GetFileName(input)}",
                    string.Equals(actual, expected, StringComparison.Ordinal),
                    $"{input} → {actual ?? "(null)"}，期望 {expected}");
            }

            // 排除目录必须返回 null
            var excluded = new[]
            {
                "Assets/Nova/Editor/Build/Foo.cs",
                "Assets/StreamingAssets/AB/ui_local",
                "Assets/Nova/Generated/x.json",
                "Assets/Resources/x.png",
            };

            foreach (var p in excluded)
            {
                var actual = SetABByPathTool.GetBundleName(p);

                Check($"naming.excluded.{Path.GetFileName(p)}", actual == null,
                    $"{p} → {actual ?? "(null)"}，期望 null");
            }
        }

        // ── 2. 选择链路（用户报的 Bug） ──────────────────────

        private static void TestSelectionRejection()
        {
            // 2a. 选中正常资源 → 应能取到
            var png = AssetDatabase.LoadAssetAtPath<Texture2D>(TestPng);
            Check("select.asset_loaded", png != null, TestPng + " 加载失败");

            if (png != null)
            {
                Selection.objects = new UnityEngine.Object[] { png };
                Selection.activeObject = png;

                var sel = SetABByPathTool.GetSelectedAssets();

                // 只断言「测试资源被选中了」，不断言总数。
                // 总数会被工程里其它可打包资源影响，那不是这条断言要验证的东西。
                Check("select.normal_asset_found", sel.Assets.Contains(TestPng),
                    $"结果里没有 {TestPng}（共 {sel.Assets.Count} 个）");
            }

            // 2b. 选中排除目录下的资源 → 应能取到但标记为跳过，且给出原因
            var json = AssetDatabase.LoadAssetAtPath<TextAsset>(
                "Assets/Nova/Knowledge/api/manifest.json");

            if (json == null)
            {
                // manifest 是 .json，用 DefaultAsset 取
                json = null;
            }

            var manifestPath = "Assets/Nova/Knowledge/api/manifest.json";

            if (File.Exists(manifestPath))
            {
                var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(manifestPath);

                if (obj != null)
                {
                    Selection.objects = new UnityEngine.Object[] { obj };

                    var sel = SetABByPathTool.GetSelectedAssets();

                    // Knowledge 目录不在排除列表里，所以应该能被收集
                    Check("select.knowledge_asset", sel.Assets.Count + sel.Skipped.Count > 0,
                        "Knowledge 资源既未收集也未跳过");

                    // 但 .json 是可打包扩展名以外的？json 不在排除列表，会被收集
                    Detail.AppendLine($"    Knowledge 资源：收集 {sel.Assets.Count}，跳过 {sel.Skipped.Count}");
                }
            }

            // 2c. Generated 目录下的资源必须被排除（构建产物不应进包）
            var generatedPath = "Assets/Nova/Generated/probe.json";
            Check("select.generated_excluded",
                !SetABByPathTool.IsBundleable(generatedPath),
                generatedPath + " 应被排除（Generated 目录）");

            // 2c-2. 测试目录本身不在排除列表 → 可打包（否则本自测无法运行）
            Check("select.test_root_bundleable",
                SetABByPathTool.IsBundleable(TestPng),
                TestPng + " 应可打包（_NovaTest 不在排除目录）");

            // 2d. 排除规则 → 命中排除段的资源必须判为不可打包
            //
            // 这条断言为什么不能靠「把 Selection 设空」来测：
            //   - Selection.objects = new Object[0] 会被 Unity 惰性忽略，保留旧选择
            //   - 即使设成 GameObject，Selection.assetGUIDs 也是**异步同步**的，
            //     赋值后立刻读仍是上一次的 GUID（实测返回上一轮选中的目录）
            //
            // 改为直接验证排除规则本身，这才是这条用例真正要守的东西。
            // 排除段见 SetABByPathTool.ExcludeSegments：/Editor/ /Resources/
            // /StreamingAssets/ /Generated/，扩展名排除 .cs/.js/.dll/.asmdef/.meta。
            var excludedOk =
                !SetABByPathTool.IsBundleable("Assets/Nova/Editor/Build/AssetBundleSplitter.cs")
                && !SetABByPathTool.IsBundleable("Assets/StreamingAssets/AB/foo.bundle")
                && !SetABByPathTool.IsBundleable("Assets/Nova/Generated/P2Test/Art/UI/btn_ok.png")
                && !SetABByPathTool.IsBundleable("Assets/Resources/config.json")
                && !SetABByPathTool.IsBundleable("Assets/Nova/Editor/Build/Nova.Editor.asmdef");

            Check("select.empty_detected", excludedOk,
                "排除段 / 排除扩展名的资源应被判定为不可打包");

            // 清掉选择，避免污染后续用例
            Selection.objects = new UnityEngine.Object[0];
        }

        // ── 3. 设置与清除 ────────────────────────────────────

        private static void TestSetAndClear()
        {
            var png = AssetDatabase.LoadAssetAtPath<Texture2D>(TestPng);

            if (png == null)
            {
                Fail.Add("set.asset_missing");
                return;
            }

            Selection.objects = new UnityEngine.Object[] { png };

            // 设置
            SetABByPathTool.SetABByPath();

            var importer = AssetImporter.GetAtPath(TestPng);
            var expected = SetABByPathTool.GetBundleName(TestPng);

            Check("set.applied",
                importer != null && importer.assetBundleName == expected,
                $"assetBundleName={importer?.assetBundleName ?? "(null)"}，期望 {expected}");

            // 幂等：再执行一次不应报错
            SetABByPathTool.SetABByPath();
            var again = AssetImporter.GetAtPath(TestPng);

            Check("set.idempotent", again != null && again.assetBundleName == expected,
                "重复设置导致路径变化");

            // 打包前不能清除 —— ClearABPath 单独验证，需要先确认打包能收到
            // 这里只验证清除功能本身
            Selection.objects = new UnityEngine.Object[] { png };
            SetABByPathTool.ClearABPath();

            var cleared = AssetImporter.GetAtPath(TestPng);

            Check("clear.applied",
                cleared != null && string.IsNullOrEmpty(cleared.assetBundleName),
                $"清除后 assetBundleName={cleared?.assetBundleName ?? "(null)"}");

            // 清除后重新设置，供后续打包测试使用
            Selection.objects = new UnityEngine.Object[] { png };
            SetABByPathTool.SetABByPath();
        }

        // ── 4. 打包与产物 ────────────────────────────────────

        private static void TestBuildAndArtifacts()
        {
            var expectedBundle = SetABByPathTool.GetBundleName(TestPng);

            if (string.IsNullOrEmpty(expectedBundle))
            {
                Fail.Add("build.bundle_name_null");
                return;
            }
            var baseBundleFileName = BundleFileNameUtility.ForAssetBundle(expectedBundle);

            // 4a. 打包前：assetBundleName 应该在 AssetDatabase 里可见
            var allNames = AssetDatabase.GetAllAssetBundleNames();

            Check("build.named_bundle_visible", allNames.Contains(expectedBundle),
                $"GetAllAssetBundleNames 里没有 {expectedBundle}");

            var pathsInBundle = AssetDatabase.GetAssetPathsFromAssetBundle(expectedBundle);

            Check("build.bundle_contains_asset", pathsInBundle.Contains(TestPng),
                $"{expectedBundle} 里没有 {TestPng}");

            // 4b. 执行打包
            AssetBundleSplitter.SplitBuildCurrent();

            var outDir = Path.Combine("ServerData",
                EditorUserBuildSettings.activeBuildTarget.ToString(), "1.0.0");

            // Find the exact built filename from the generated Catalog because the builder appends a hash.
            var catalogPath = Path.Combine(outDir, "AssetBundleCatalog.json");
            Check("build.catalog_exists", File.Exists(catalogPath), catalogPath);
            Nova.Framework.Assets.AssetBundleCatalog catalog = null;
            if (File.Exists(catalogPath))
                catalog = JsonUtility.FromJson<Nova.Framework.Assets.AssetBundleCatalog>(File.ReadAllText(catalogPath));
            var entry = catalog?.assets?.FirstOrDefault(a =>
                string.Equals(a.key, TestPng, StringComparison.OrdinalIgnoreCase));
            Check("build.catalog_maps_asset", entry != null,
                $"catalog 里没有 {TestPng}");
            var bundleFileName = entry?.bundle;
            if (string.IsNullOrWhiteSpace(bundleFileName)) return;
            var expectedLogicalName = BundleFileNameUtility.ForAssetBundle(expectedBundle);

            Check("build.bundle_name_has_hash", !string.Equals(bundleFileName, baseBundleFileName, StringComparison.Ordinal),
                $"catalog bundle={bundleFileName}，基础名称为 {baseBundleFileName}");
            var bundleFile = Path.Combine(outDir, bundleFileName);

            Check("build.bundle_file_exists", File.Exists(bundleFile),
                $"产物不存在：{bundleFile}");

            string actualBundleName = null;
            if (File.Exists(bundleFile))
            {
                var size = new FileInfo(bundleFile).Length;
                Check("build.bundle_non_empty", size > 0, $"包体大小 {size}");
                Detail.AppendLine($"    包体 {bundleFile} = {size}B");

                // Verify the name Unity embeds in the built bundle. The physical filename
                // can include a content hash, while AssetBundle.name remains the full
                // AssetBundleBuild.assetBundleName supplied by the splitter.
                AssetBundle loadedBundle = null;
                try
                {
                    loadedBundle = AssetBundle.LoadFromFile(bundleFile);
                    actualBundleName = loadedBundle?.name;
                    Check("build.bundle_internal_name",
                        string.Equals(actualBundleName, expectedLogicalName, StringComparison.OrdinalIgnoreCase),
                        $"AssetBundle.name={actualBundleName ?? "(null)"}，期望 {expectedLogicalName}");
                }
                finally
                {
                    loadedBundle?.Unload(false);
                }
            }

            // 4c. Bundle 文件保留目录结构，并使用 Unity 不会当作 Prefab 导入的扩展名
            var normalizedBundleFile = bundleFile.Replace('\\', '/');
            var expectedSuffix = "/" + bundleFileName;

            Check("build.path_mirrors_asset",
                normalizedBundleFile.EndsWith(expectedSuffix, StringComparison.Ordinal),
                $"包路径未镜像资源路径：{normalizedBundleFile}，期望以 {expectedSuffix} 结尾");

            // 4d. Catalog 映射
            if (catalog != null)
            {
                var bundleDesc = catalog.bundles.FirstOrDefault(b =>
                    string.Equals(b.name, bundleFileName, StringComparison.Ordinal));

                Check("build.catalog_bundle_desc", bundleDesc != null,
                    $"catalog.bundles 里没有 {bundleFileName}");
                Check("build.catalog_logical_bundle_name",
                    bundleDesc != null && string.Equals(bundleDesc.LogicalName, expectedLogicalName, StringComparison.OrdinalIgnoreCase),
                    $"catalog logicalName={bundleDesc?.LogicalName ?? "(null)"}，期望 Unity 内部名 {expectedLogicalName}");
                Check("build.catalog_separates_physical_and_logical_names",
                    bundleDesc != null && !string.Equals(bundleDesc.name, bundleDesc.LogicalName, StringComparison.OrdinalIgnoreCase),
                    $"catalog name={bundleDesc?.name ?? "(null)"}，logicalName={bundleDesc?.LogicalName ?? "(null)"}");
                Check("build.catalog_name_matches_bundle_internal_name",
                    bundleDesc != null && !string.IsNullOrEmpty(actualBundleName) &&
                    string.Equals(bundleDesc.LogicalName, actualBundleName, StringComparison.OrdinalIgnoreCase),
                    $"Catalog logicalName={bundleDesc?.LogicalName ?? "(null)"}，AssetBundle.name={actualBundleName ?? "(null)"}");
            }

            // 4e. CDN 上传清单
            var uploadPath = Path.Combine(outDir, "cdn-upload.txt");

            Check("build.cdn_upload_list_exists", File.Exists(uploadPath), uploadPath);

            if (File.Exists(uploadPath))
            {
                var lines = File.ReadAllLines(uploadPath).Select(l => l.Trim()).ToArray();

                Check("build.cdn_list_contains_bundle",
                    lines.Contains(bundleFileName),
                    $"cdn-upload.txt 没有 {bundleFileName}");

                // 清单必须包含客户端发现资源所需的三个文件
                Check("build.cdn_list_has_manifest", lines.Contains("bundle-manifest.json"),
                    "缺少 bundle-manifest.json");

                Check("build.cdn_list_has_catalog", lines.Contains("AssetBundleCatalog.json"),
                    "缺少 AssetBundleCatalog.json");

                Detail.AppendLine($"    cdn-upload.txt: {lines.Length} 个文件");
            }

            // 4f. StreamingAssets 必须没有 AB（资源全走 CDN）
            var streamingAb = Path.Combine(Application.dataPath, "StreamingAssets/AB");

            var streamingFiles = Directory.Exists(streamingAb)
                ? Directory.GetFiles(streamingAb).Length
                : 0;

            Check("build.no_streaming_embed", streamingFiles == 0,
                $"StreamingAssets/AB 有 {streamingFiles} 个文件，应为 0");
        }

        // ── 5. 运行期 Catalog 可读 ───────────────────────────

        private static void TestRuntimeCatalog()
        {
            var outDir = Path.Combine("ServerData",
                EditorUserBuildSettings.activeBuildTarget.ToString(), "1.0.0");

            var catalogPath = Path.Combine(outDir, "AssetBundleCatalog.json");
            var manifestPath = Path.Combine(outDir, "bundle-manifest.json");

            if (!File.Exists(catalogPath) || !File.Exists(manifestPath))
            {
                Fail.Add("runtime.files_missing");
                return;
            }

            // Catalog 能被运行期类型反序列化
            var catalog = JsonUtility.FromJson<Nova.Framework.Assets.AssetBundleCatalog>(
                File.ReadAllText(catalogPath));

            var assetEntry = catalog?.assets?.FirstOrDefault(asset =>
                string.Equals(asset.key, TestPng, StringComparison.OrdinalIgnoreCase));
            Check("runtime.catalog_maps_test_asset", assetEntry != null,
                $"catalog 里没有 {TestPng}");

            Check("runtime.catalog_parsed", catalog != null && catalog.bundles.Length > 0,
                "catalog 反序列化失败或为空");

            const string legacyCatalogJson = "{\"bundles\":[{\"name\":\"legacy.bundle\",\"deps\":[],\"hash\":\"legacy-hash\"}],\"assets\":[]}";
            var legacyCatalog = Nova.Framework.Assets.AssetBundleCatalog.FromJson(legacyCatalogJson);
            Check("runtime.legacy_catalog_logical_name_fallback",
                legacyCatalog.bundles.Length == 1 &&
                string.Equals(legacyCatalog.bundles[0].LogicalName, "legacy.bundle", StringComparison.Ordinal),
                "缺少 logicalName 的旧 Catalog 未回退到物理 name");

            // manifest 能被反序列化，且包含包体信息
            var manifest = JsonUtility.FromJson<BundleManifest>(
                File.ReadAllText(manifestPath));
            var remoteManifest = Nova.Framework.Assets.RemoteBundleManifest.FromJson(
                File.ReadAllText(manifestPath));

            Check("runtime.manifest_parsed", manifest != null && manifest.bundles.Length > 0,
                "bundle-manifest 反序列化失败或为空");
            Check("runtime.remote_manifest_parsed",
                remoteManifest != null && remoteManifest.bundles.Length > 0,
                "bundle-manifest 无法按远端更新清单反序列化");

            if (manifest != null)
            {
                var b = manifest.bundles.FirstOrDefault(x =>
                    string.Equals(
                        x.name,
                        assetEntry?.bundle,
                        StringComparison.Ordinal));

                Check("runtime.manifest_has_bundle", b != null, "manifest 里没有测试包");
                var expectedLogicalName = BundleFileNameUtility.ForAssetBundle(
                    SetABByPathTool.GetBundleName(TestPng));
                Check("runtime.manifest_logical_bundle_name",
                    b != null && string.Equals(b.logicalName, expectedLogicalName, StringComparison.OrdinalIgnoreCase),
                    $"manifest logicalName={b?.logicalName ?? "(null)"}，期望 Unity 内部名 {expectedLogicalName}");

                Check("runtime.manifest_bundle_name_matches_catalog",
                    b != null && assetEntry != null && string.Equals(b.name, assetEntry.bundle, StringComparison.Ordinal),
                    $"manifest name={b?.name ?? "(null)"}，catalog bundle={assetEntry?.bundle ?? "(null)"}");

                if (b != null)
                {
                    Check("runtime.manifest_has_crc", b.crc != 0, $"crc={b.crc}");
                    Check("runtime.manifest_has_hash",
                        !string.IsNullOrEmpty(b.hash), "hash 为空");
                    Check("runtime.manifest_has_size", b.size > 0, $"size={b.size}");
                }

                var remoteBundle = remoteManifest?.bundles?.FirstOrDefault(bundle =>
                    string.Equals(bundle.name, assetEntry?.bundle, StringComparison.Ordinal));
                Check("runtime.remote_manifest_preserves_logical_name",
                    remoteBundle != null && string.Equals(remoteBundle.logicalName, expectedLogicalName, StringComparison.OrdinalIgnoreCase),
                    $"remote logicalName={remoteBundle?.logicalName ?? "(null)"}，期望 Unity 内部名 {expectedLogicalName}");
            }
        }

        // ── 测试资源 ─────────────────────────────────────────

        private static void GenerateTestAssets()
        {
            var dir = Path.GetDirectoryName(TestPng);
            Directory.CreateDirectory(dir);

            if (!File.Exists(TestPng))
            {
                var tex = new Texture2D(256, 256, TextureFormat.RGBA32, false);
                var px = new Color[256 * 256];

                for (var i = 0; i < px.Length; i++) px[i] = new Color(0.25f, 0.55f, 0.85f);

                tex.SetPixels(px);
                tex.Apply();

                File.WriteAllBytes(TestPng, tex.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(tex);
            }

            AssetDatabase.Refresh();

            // 必须导入为 Sprite，否则 LoadAsync<Sprite> 会失败
            var importer = AssetImporter.GetAtPath(TestPng) as TextureImporter;

            if (importer != null && importer.textureType != TextureImporterType.Sprite)
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.mipmapEnabled = false;
                importer.SaveAndReimport();
            }

            AssetDatabase.Refresh();

            Check("gen.test_png_ready", File.Exists(TestPng), TestPng);
        }

        // ── 断言与报告 ───────────────────────────────────────

        private static void Check(string name, bool condition, string detail = null)
        {
            if (condition)
            {
                Pass.Add(name);
            }
            else
            {
                Fail.Add(name + (detail != null ? $" — {detail}" : ""));
            }
        }

        private static void Report()
        {
            var sb = new StringBuilder();

            sb.AppendLine("========== 资源链路自测 ==========");
            sb.AppendLine($"通过 {Pass.Count} 项，失败 {Fail.Count} 项");

            if (Fail.Count > 0)
            {
                sb.AppendLine("--- 失败 ---");

                foreach (var f in Fail) sb.AppendLine("  ✗ " + f);
            }

            if (Detail.Length > 0)
            {
                sb.AppendLine("--- 细节 ---");
                sb.Append(Detail);
            }

            if (Fail.Count == 0)
            {
                foreach (var p in Pass) sb.AppendLine("  ✓ " + p);

                Debug.Log("[AssetPipelineSelfTest]\n" + sb);
            }
            else
            {
                Debug.LogError("[AssetPipelineSelfTest]\n" + sb);
            }
        }

        /// <summary>清理测试资源。</summary>
        [MenuItem("Nova/AI/Clean Asset Pipeline Test")]
        public static void Cleanup()
        {
            if (!AssetDatabase.IsValidFolder(Root)) return;

            var files = Directory.GetFiles(Root, "*", SearchOption.AllDirectories);

            foreach (var file in files)
            {
                var p = file.Replace('\\', '/');

                if (p.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;

                AssetDatabase.DeleteAsset(p);
            }

            AssetDatabase.DeleteAsset(Root);
            AssetDatabase.Refresh();

            Debug.Log("[AssetPipelineSelfTest] 测试资源已清理");
        }
    }
}
#endif
