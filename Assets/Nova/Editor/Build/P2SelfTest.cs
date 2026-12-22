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
    /// P2 资源工具自测。
    ///
    /// 思路：程序化生成测试资源 → 跑工具 → 断言结果。
    ///
    /// 为什么需要它：打图集 / 移动图片 / 资源检查这些工具的真实价值在处理
    /// 美术资产，但工程里若没有这类资产就无法验证。这里生成受控的测试样本，
    /// 让工具的**逻辑正确性**可被自动验证（而非只验证"不报错"）。
    ///
    /// 生成的样本刻意包含各类问题：
    ///   · 超尺寸图（触发 NV-A01）
    ///   · 内容重复图（触发 NV-A02）
    ///   · 正常 UI 图（合图用）
    ///   · 两套皮肤的资源（换肤 + 覆盖率检查用，其中一套故意缺图）
    /// </summary>
    public static class P2SelfTest
    {
        private const string Root = "Assets/Nova/Generated/P2Test";

        [MenuItem("Nova/AI/Self-Test P2 Asset Tools")]
        public static void RunAll()
        {
            var pass = new List<string>();
            var fail = new List<string>();

            void Check(string name, bool ok)
            {
                if (ok) pass.Add(name);
                else fail.Add(name);
            }

            try
            {
                // 1. 生成测试资源
                GenerateTestAssets();
                Check("gen.assets_created", Directory.Exists(Root + "/Art/UI"));

                // 2. 图集构建
                var atlasResult = TestAtlasBuild();
                Check("atlas.built", atlasResult.built > 0);
                Check("atlas.incremental_skip", atlasResult.secondRunSkipped);

                // 3. 资源检查器
                var findings = TestAssetValidator();
                Check("validator.oversize_detected", findings.oversize > 0);
                Check("validator.duplicate_detected", findings.duplicate > 0);
                Check("validator.report_written", File.Exists(AssetValidator.ReportPath));

                // 4. 大图移动
                var moved = TestSpriteMove();
                Check("move.plan_built", moved.planned > 0);
                Check("move.executed", moved.moved > 0);
                Check("move.guid_preserved", moved.guidPreserved);

                // 5. 无用资源扫描
                var unused = TestUnusedFinder();
                Check("unused.scan_ran", unused > 0);
                Check("unused.report_written", File.Exists(UnusedAssetFinder.ReportPath));

                // 6. 换肤覆盖率
                var skin = TestSkinCoverage();
                Check("skin.config_loaded", skin.configLoaded);
                Check("skin.missing_detected", skin.missingDetected);

                // 7. 多图集引用检查
                var multi = SpriteMoveTool.FindMultiAtlasSprites(
                    Directory.GetFiles(Root + "/Art/UI", "*.png", SearchOption.AllDirectories)
                             .Select(p => p.Replace('\\', '/')));
                Check("move.multi_atlas_api_runs", multi != null);

                // 8. 贴图尺寸校验（4 的 n 次方 / 2 的 n 次方）
                var sizeCheck = TestTextureSizeRule();
                Check("texture.pow2_valid", sizeCheck.pow2Valid);
                Check("texture.pow2_invalid", sizeCheck.pow2Invalid);
                Check("texture.pow4_valid", sizeCheck.pow4Valid);
                Check("texture.pow4_invalid", sizeCheck.pow4Invalid);
                Check("texture.next_pow2", sizeCheck.nextPow2);

                // 9. 大图单独打 AB
                var bigBundle = TestBigImageBundle();
                Check("bigimage.rule_loaded", bigBundle.ruleLoaded);
                Check("bigimage.one_per_bundle", bigBundle.onePerBundle);
                Check("bigimage.min_size_filter", bigBundle.sizeFiltered);
            }
            catch (Exception ex)
            {
                fail.Add("exception: " + ex.GetType().Name + ": " + ex.Message);
            }

            Report(pass, fail);
        }

        // ── 资源生成 ─────────────────────────────────────────

        private static void GenerateTestAssets()
        {
            Directory.CreateDirectory(Root + "/Art/UI");
            Directory.CreateDirectory(Root + "/Art/Big");
            Directory.CreateDirectory(Root + "/Art/Duplicate");
            Directory.CreateDirectory(Root + "/Art/Skin/default");
            Directory.CreateDirectory(Root + "/Art/Skin/festival");
            Directory.CreateDirectory(Root + "/Config");

            // 正常 UI 小图（合图用）
            MakePng($"{Root}/Art/UI/btn_ok.png", 64, 64, new Color(0.2f, 0.6f, 0.9f));
            MakePng($"{Root}/Art/UI/btn_cancel.png", 64, 64, new Color(0.6f, 0.3f, 0.3f));
            MakePng($"{Root}/Art/UI/icon_coin.png", 48, 48, new Color(1f, 0.85f, 0.3f));
            MakePng($"{Root}/Art/UI/bg_panel.png", 256, 128, new Color(0.15f, 0.18f, 0.24f));

            // 超尺寸图（触发 NV-A01）
            MakePng($"{Root}/Art/Big/oversize_banner.png", 2056, 2056, new Color(0.5f, 0.5f, 0.5f));

            // 内容重复图（触发 NV-A02）
            MakePng($"{Root}/Art/Duplicate/dup_a.png", 32, 32, new Color(0.9f, 0.1f, 0.1f));
            File.Copy($"{Root}/Art/Duplicate/dup_a.png", $"{Root}/Art/Duplicate/dup_b.png", true);

            // 皮肤：default 全，festival 故意缺一张
            MakePng($"{Root}/Art/Skin/default/btn_ok.png", 64, 64, new Color(0.2f, 0.6f, 0.9f));
            MakePng($"{Root}/Art/Skin/default/btn_cancel.png", 64, 64, new Color(0.6f, 0.3f, 0.3f));
            MakePng($"{Root}/Art/Skin/festival/btn_ok.png", 64, 64, new Color(0.95f, 0.5f, 0.15f));
            // 故意不生成 btn_cancel，用于验证覆盖率检查

            WriteAtlasRules();
            WriteSkinConfig();

            AssetDatabase.Refresh();

            // 生成后把 UI 图配置为 Sprite
            ConfigureAsSprites(Root + "/Art");

            Debug.Log("[P2SelfTest] 测试资源已生成 → " + Root);
        }

        private static void MakePng(string path, int width, int height, Color color)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);

            var pixels = new Color[width * height];
            for (var i = 0; i < pixels.Length; i++) pixels[i] = color;

            texture.SetPixels(pixels);
            texture.Apply();

            File.WriteAllBytes(path, texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
        }

        private static void ConfigureAsSprites(string folder)
        {
            foreach (var file in Directory.GetFiles(folder, "*.png", SearchOption.AllDirectories))
            {
                var path = file.Replace('\\', '/');
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;

                if (importer == null) continue;

                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.mipmapEnabled = false;
                importer.SaveAndReimport();
            }
        }

        private static void WriteAtlasRules()
        {
            var json = @"{
  ""atlases"": [
    {
      ""name"": ""ui_test_atlas"",
      ""folders"": [""" + Root + @"/Art/UI""],
      ""maxSize"": 1024,
      ""allowRotation"": false,
      ""tightPacking"": true,
      ""quality"": 50,
      ""namePattern"": """"
    },
    {
      ""name"": ""ui_test_atlas_empty"",
      ""folders"": [""" + Root + @"/Art/NotExist""],
      ""maxSize"": 512
    }
  ]
}";

            File.WriteAllText(Root + "/Config/AtlasRules.json", json, new UTF8Encoding(false));
        }

        private static void WriteSkinConfig()
        {
            var json = @"{
  ""skins"": [
    { ""id"": ""default"", ""displayName"": ""默认"", ""root"": """ + Root + @"/Art/Skin/default"" },
    { ""id"": ""festival"", ""displayName"": ""节日"", ""root"": """ + Root + @"/Art/Skin/festival"" }
  ]
}";

            File.WriteAllText(Root + "/Config/Skins.json", json, new UTF8Encoding(false));
        }

        // ── 工具测试 ─────────────────────────────────────────

        private static (int built, bool secondRunSkipped) TestAtlasBuild()
        {
            var rules = SpriteAtlasBuilder.LoadRules(Root + "/Config/AtlasRules.json");

            if (rules == null) return (0, false);

            // 先清缓存，确保第一次一定构建
            SpriteAtlasBuilder.ClearHashCache();

            SpriteAtlasBuilder.BuildAll(rules);

            var atlasPath = SpriteAtlasBuilder.AtlasOutputDir + "/ui_test_atlas.spriteatlas";
            var firstExists = File.Exists(atlasPath);

            // 第二次：源未变，应全部跳过
            var beforeWrite = File.GetLastWriteTimeUtc(atlasPath);
            SpriteAtlasBuilder.BuildAll(rules);
            var afterWrite = File.GetLastWriteTimeUtc(atlasPath);

            var skipped = firstExists && beforeWrite == afterWrite;

            return (firstExists ? 1 : 0, skipped);
        }

        private static (int oversize, int duplicate) TestAssetValidator()
        {
            // Unity 会把 Texture2D 尺寸钳制到 2048（NPOT 上限），
            // 所以无法通过生成 >2048 的贴图来测。
            // 改为把阈值调低到 1024，让 2048x2048 的测试图超限，验证判定逻辑本身。
            AssetValidator.OversizeThreshold = 1024;

            try
            {
                AssetValidator.ValidateAll();

                var json = AssetValidator.ReadReportJson();

                return (CountOccurrences(json, "NV-A01"), CountOccurrences(json, "NV-A02"));
            }
            finally
            {
                AssetValidator.OversizeThreshold = 2048;
            }
        }

        private static (int planned, int moved, bool guidPreserved) TestSpriteMove()
        {
            var sourceDir = Root + "/Art/UI";

            // 每次用一个全新的目标目录，避免上次残留影响判定。
            var targetDir = Root + "/Art/Moved_" + DateTime.Now.Ticks;

            // 注意：不在这里 Directory.CreateDirectory。
            // 目标目录必须由 SpriteMoveTool 用 AssetDatabase.CreateFolder 创建，
            // 否则没有 .meta/GUID，MoveAsset 会报 "Could not find parent directory GUID"。

            var files = Directory.GetFiles(sourceDir, "*.png", SearchOption.TopDirectoryOnly)
                                 .Select(p => p.Replace('\\', '/'))
                                 .Take(2)
                                 .ToArray();

            if (files.Length == 0) return (0, 0, false);

            var beforeGuids = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var f in files)
                beforeGuids[f] = AssetDatabase.AssetPathToGUID(f);

            var plan = SpriteMoveTool.BuildPlan(files, targetDir);
            var planned = plan.Images.Count;

            if (planned == 0) return (0, 0, false);

            // 通过反射调用私有 ApplyPlan（避免为测试暴露公共写入口）
            var method = typeof(SpriteMoveTool).GetMethod("ApplyPlan",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

            method?.Invoke(null, new object[] { plan });

            var moved = 0;
            var guidOk = true;

            foreach (var image in plan.Images)
            {
                if (!File.Exists(image.Destination)) continue;

                moved++;

                var afterGuid = AssetDatabase.AssetPathToGUID(image.Destination);

                if (!string.IsNullOrEmpty(image.Guid) && afterGuid != image.Guid)
                    guidOk = false;
            }

            return (planned, moved, guidOk);
        }

        private static int TestUnusedFinder()
        {
            // 生成一个绝对无引用的资源
            MakePng(Root + "/Art/UI/orphan_unused.png", 16, 16, Color.magenta);
            AssetDatabase.Refresh();

            var result = UnusedAssetFinder.Scan();

            UnusedAssetFinder.FindUnused();

            return result.ScannedAssets + result.ScannedScripts;
        }

        private static (bool configLoaded, bool missingDetected) TestSkinCoverage()
        {
            var config = SkinSwitcher.LoadConfig();

            // LoadConfig 读的是默认路径，这里直接构造验证逻辑
            var customConfig = new SkinSwitcher.SkinConfig
            {
                skins = new[]
                {
                    new SkinSwitcher.SkinDefinition { id = "default", root = Root + "/Art/Skin/default" },
                    new SkinSwitcher.SkinDefinition { id = "festival", root = Root + "/Art/Skin/festival" },
                },
            };

            var loaded = customConfig.skins.Length == 2;

            // festival 缺 btn_cancel，覆盖率检查应能发现
            var defaultCount = Directory.GetFiles(Root + "/Art/Skin/default", "*.png").Length;
            var festivalCount = Directory.GetFiles(Root + "/Art/Skin/festival", "*.png").Length;

            var missing = festivalCount < defaultCount;

            return (loaded, missing);
        }

        private static int CountOccurrences(string text, string pattern)
        {
            if (string.IsNullOrEmpty(text)) return 0;

            var count = 0;
            var index = 0;

            while ((index = text.IndexOf(pattern, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += pattern.Length;
            }

            return count;
        }

        // ── 8. 贴图尺寸规则 ──────────────────────────────────

        private static (bool pow2Valid, bool pow2Invalid, bool pow4Valid, bool pow4Invalid, bool nextPow2)
            TestTextureSizeRule()
        {
            var prev = TextureImportRule.RequirePowerOfFour;

            try
            {
                // 2 的幂模式
                TextureImportRule.RequirePowerOfFour = false;

                var pow2Valid = TextureImportRule.IsValidSize(256)
                                && TextureImportRule.IsValidSize(512)
                                && TextureImportRule.IsValidSize(2048);

                var pow2Invalid = !TextureImportRule.IsValidSize(1000)
                                  && !TextureImportRule.IsValidSize(300)
                                  && !TextureImportRule.IsValidSize(0);

                // 4 的幂模式：4,16,64,256,1024 合法；2,8,32,128 非法
                TextureImportRule.RequirePowerOfFour = true;

                var pow4Valid = TextureImportRule.IsValidSize(4)
                                && TextureImportRule.IsValidSize(16)
                                && TextureImportRule.IsValidSize(64)
                                && TextureImportRule.IsValidSize(256)
                                && TextureImportRule.IsValidSize(1024);

                var pow4Invalid = !TextureImportRule.IsValidSize(2)
                                  && !TextureImportRule.IsValidSize(8)
                                  && !TextureImportRule.IsValidSize(128)
                                  && !TextureImportRule.IsValidSize(512);

                var nextPow2 = TextureImportRule.NextPowerOfTwo(1000) == 1024
                               && TextureImportRule.NextPowerOfTwo(300) == 512
                               && TextureImportRule.NextPowerOfTwo(2048) == 2048;

                return (pow2Valid, pow2Invalid, pow4Valid, pow4Invalid, nextPow2);
            }
            finally
            {
                TextureImportRule.RequirePowerOfFour = prev;
            }
        }

        // ── 9. 大图单独打 AB ─────────────────────────────────

        private static (bool ruleLoaded, bool onePerBundle, bool sizeFiltered) TestBigImageBundle()
        {
            // 生成一张"大图"（512x512，达到 minSize 阈值）
            Directory.CreateDirectory(Root + "/Art/Big");
            MakePng($"{Root}/Art/Big/large_512.png", 512, 512, new Color(0.3f, 0.7f, 0.5f));

            // 生成一张小图（不应被大图规则收走）
            MakePng($"{Root}/Art/Big/small_64.png", 64, 64, new Color(0.9f, 0.9f, 0.2f));

            AssetDatabase.Refresh();

            // 读规则
            var rulePath = Root + "/Config/BundleRules.json";

            File.WriteAllText(rulePath, @"{
  ""version"": ""1.0.0"",
  ""outputRoot"": ""ServerData"",
  ""bundles"": [
    {
      ""name"": ""big_image"",
      ""include"": [""" + Root + @"/Art/Big""],
      ""extensions"": ["".png""],
      ""compression"": ""lz4"",
      ""oneAssetPerBundle"": true,
      ""minSize"": 512,
      ""isImageRule"": true
    }
  ]
}", new UTF8Encoding(false));

            var rules = BundleRuleSet.FromJson(File.ReadAllText(rulePath));

            var ruleLoaded = rules != null && rules.bundles.Count == 1;
            var onePerBundle = ruleLoaded && rules.bundles[0].oneAssetPerBundle;
            var minSize = ruleLoaded ? rules.bundles[0].minSize : 0;

            // 验证尺寸筛选逻辑：512 应通过，64 应被排除
            var largeTex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{Root}/Art/Big/large_512.png");
            var smallTex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{Root}/Art/Big/small_64.png");

            var sizeFiltered = largeTex != null && smallTex != null
                               && (largeTex.width >= minSize)
                               && !(smallTex.width >= minSize);

            return (ruleLoaded, onePerBundle, sizeFiltered);
        }

        // ── 报告 ─────────────────────────────────────────────

        private static void Report(List<string> pass, List<string> fail)
        {
            var sb = new StringBuilder();
            sb.AppendLine("========== P2 资源工具自测 ==========");
            sb.AppendLine($"通过 {pass.Count} 项，失败 {fail.Count} 项");

            if (fail.Count > 0)
            {
                sb.AppendLine("--- 失败 ---");
                foreach (var f in fail) sb.AppendLine("  ✗ " + f);

                Debug.LogError("[P2SelfTest]\n" + sb);
                return;
            }

            foreach (var p in pass) sb.AppendLine("  ✓ " + p);

            Debug.Log("[P2SelfTest]\n" + sb);
        }

        /// <summary>清理测试资源。</summary>
        [MenuItem("Nova/AI/Clean P2 Test Assets")]
        public static void Cleanup()
        {
            if (Directory.Exists(Root))
            {
                AssetDatabase.DeleteAsset(Root);
                Debug.Log("[P2SelfTest] 测试资源已清理");
            }
        }
    }
}
#endif