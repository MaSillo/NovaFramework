#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Nova.Framework.Services;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// HybridCLR 接入自测。
    ///
    /// 验证的是"接入是否真的可用"，不是"包有没有装上"：
    ///   1. 安装状态   —— libil2cpp 补丁就位、版本匹配
    ///   2. 兼容性     —— 当前 Unity 版本在支持范围内
    ///   3. 脚本后端   —— 必须是 IL2CPP（HybridCLR 的硬性前提）
    ///   4. 热更配置   —— 程序集清单合理，框架层不在热更里
    ///   5. 运行时 API —— RuntimeApi / LoadMetadataForAOTAssembly 可访问
    ///   6. 热更入口   —— HotfixEntry 能被找到
    ///
    /// 菜单：Nova → AI → Self-Test HybridCLR
    /// </summary>
    public static class HybridClrSelfTest
    {
        private static readonly List<string> Pass = new List<string>();
        private static readonly List<string> Fail = new List<string>();
        private static readonly StringBuilder Detail = new StringBuilder();

        [MenuItem("Nova/AI/Self-Test HybridCLR")]
        public static void RunAll()
        {
            Pass.Clear();
            Fail.Clear();
            Detail.Clear();

            TestPackageInstalled();
            TestCompatibility();
            TestScriptingBackend();
            TestHotUpdateConfig();
            TestRuntimeApi();
            TestHotfixEntry();

            Report();
        }

        // ── 1. 安装状态 ──────────────────────────────────────

        private static void TestPackageInstalled()
        {
            var controllerType = Type.GetType(
                "HybridCLR.Editor.Installer.InstallerController, HybridCLR.Editor");

            Check("install.editor_assembly", controllerType != null,
                "HybridCLR.Editor 程序集未找到");

            if (controllerType == null) return;

            var ctrl = Activator.CreateInstance(controllerType);
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;

            var hasInstalled = (bool)controllerType.GetMethod("HasInstalledHybridCLR", flags)
                .Invoke(ctrl, null);

            Check("install.libil2cpp_patched", hasInstalled,
                "libil2cpp 未打补丁（需执行 HybridCLR 安装器）");

            var installedVer = controllerType.GetProperty("InstalledLibil2cppVersion", flags)
                .GetValue(ctrl) as string;

            var pkgVer = controllerType.GetProperty("PackageVersion", flags)
                .GetValue(ctrl) as string;

            // 版本号格式可能带 v 前缀（v8.15.0 vs 8.15.0），归一化后比较
            var installedNorm = (installedVer ?? "").TrimStart('v', 'V');
            var pkgNorm = (pkgVer ?? "").TrimStart('v', 'V');

            Check("install.version_match",
                !string.IsNullOrEmpty(installedNorm) && installedNorm == pkgNorm,
                $"安装版本={installedVer ?? "(null)"} 包版本={pkgVer ?? "(null)"}");

            Detail.AppendLine($"    libil2cpp 版本: {installedVer ?? "(null)"}");
            Detail.AppendLine($"    包版本: {pkgVer ?? "(null)"}");
        }

        // ── 2. 兼容性 ────────────────────────────────────────

        private static void TestCompatibility()
        {
            var controllerType = Type.GetType(
                "HybridCLR.Editor.Installer.InstallerController, HybridCLR.Editor");

            if (controllerType == null) { Fail.Add("compat.type_missing"); return; }

            var ctrl = Activator.CreateInstance(controllerType);
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;

            var minVer = controllerType.GetMethod("GetCurrentUnityVersionMinCompatibleVersionStr", flags)
                .Invoke(ctrl, null) as string;

            var compat = controllerType.GetMethod("GetCompatibleType", flags)
                .Invoke(ctrl, null);

            var compatStr = compat != null ? compat.ToString() : "null";

            Check("compat.compatible", compatStr == "Compatible",
                $"兼容性={compatStr}（最小要求 {minVer}，当前 {Application.unityVersion}）");

            Detail.AppendLine($"    Unity: {Application.unityVersion}");
            Detail.AppendLine($"    最小兼容: {minVer ?? "(null)"}");
            Detail.AppendLine($"    兼容类型: {compatStr}");
        }

        // ── 3. 脚本后端 ──────────────────────────────────────

        private static void TestScriptingBackend()
        {
            // HybridCLR 只支持 IL2CPP；Mono 下热更无意义
            var backend = PlayerSettings.GetScriptingBackend(
                UnityEditor.Build.NamedBuildTarget.Standalone);

            var isIl2Cpp = backend == ScriptingImplementation.IL2CPP;

            Check("backend.standalone_il2cpp", isIl2Cpp,
                $"Standalone 后端={backend}，HybridCLR 要求 IL2CPP");

            var androidBackend = PlayerSettings.GetScriptingBackend(
                UnityEditor.Build.NamedBuildTarget.Android);

            Check("backend.android_il2cpp",
                androidBackend == ScriptingImplementation.IL2CPP,
                $"Android 后端={androidBackend}，HybridCLR 要求 IL2CPP");

            Detail.AppendLine($"    Standalone: {backend}");
            Detail.AppendLine($"    Android: {androidBackend}");
        }

        // ── 4. 热更配置 ──────────────────────────────────────

        private static void TestHotUpdateConfig()
        {
            // 我们自己的清单定义
            var list = HotUpdateAssemblyList.HotUpdateAssemblies;

            Check("config.list_not_empty", list != null && list.Length > 0,
                "热更程序集清单为空");

            // 框架层不能进热更
            var configError = HotUpdateAssemblyList.Validate();

            Check("config.validate", configError == null,
                configError ?? "");

            // 与 HybridCLR 设置对比
            var settingsType = Type.GetType(
                "HybridCLR.Editor.Settings.HybridCLRSettings, HybridCLR.Editor");

            if (settingsType == null) { Fail.Add("config.settings_missing"); return; }

            var settings = settingsType
                .GetProperty("Instance", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                .GetValue(null);

            var hotField = settingsType.GetField("hotUpdateAssemblies",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

            var hyHot = hotField.GetValue(settings) as string[];

            Check("config.hybridclr_hot_configured",
                hyHot != null && hyHot.Length > 0,
                "HybridCLR 设置里未配置热更程序集");

            if (hyHot != null)
                Detail.AppendLine($"    HybridCLR 热更程序集: {string.Join(", ", hyHot)}");

            // 检查 Nova.Hotfix 程序集是否真实存在
            var hotfixAsm = FindAssembly("Nova.Hotfix");

            Check("config.hotfix_assembly_exists", hotfixAsm != null,
                "Nova.Hotfix 程序集未编译");

            if (hotfixAsm != null)
                Detail.AppendLine($"    Nova.Hotfix: {hotfixAsm.GetName().Name}");

            // 入口类型可访问
            var entryType = hotfixAsm?.GetType("Nova.Hotfix.HotfixEntry");

            Check("config.entry_type_exists", entryType != null,
                "Nova.Hotfix.HotfixEntry 未找到");

            if (entryType != null)
            {
                var runMethod = entryType.GetMethod("Run",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);

                Check("config.entry_run_method", runMethod != null,
                    "HotfixEntry.Run 未找到（必须是 public static）");

                // 入口不能是 MonoBehaviour
                var isMono = typeof(MonoBehaviour).IsAssignableFrom(entryType);

                Check("config.entry_not_monobehaviour", !isMono,
                    "热更入口不能继承 MonoBehaviour（HybridCLR 限制）");
            }
        }

        // ── 5. 运行时 API ────────────────────────────────────

        private static void TestRuntimeApi()
        {
            var runtimeApi = Type.GetType("HybridCLR.RuntimeApi, HybridCLR.Runtime");

            Check("runtime.api_type", runtimeApi != null,
                "HybridCLR.RuntimeApi 未找到");

            if (runtimeApi == null) return;

            var loadMeta = runtimeApi.GetMethod("LoadMetadataForAOTAssembly",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);

            Check("runtime.load_metadata_method", loadMeta != null,
                "LoadMetadataForAOTAssembly 未找到");

            var modeType = Type.GetType("HybridCLR.HomologousImageMode, HybridCLR.Runtime");

            Check("runtime.homologous_mode", modeType != null,
                "HomologousImageMode 未找到");

            var errType = Type.GetType("HybridCLR.LoadImageErrorCode, HybridCLR.Runtime");

            Check("runtime.error_code_type", errType != null,
                "LoadImageErrorCode 未找到");
        }

        // ── 6. 热更入口 ──────────────────────────────────────

        private static void TestHotfixEntry()
        {
            var asm = FindAssembly("Nova.Hotfix");

            if (asm == null) { Fail.Add("entry.assembly_missing"); return; }

            var type = asm.GetType("Nova.Hotfix.HotfixEntry");

            if (type == null) { Fail.Add("entry.type_missing"); return; }

            // 直接调用 SelfCheck（Editor 下程序集已加载，可以直调）
            var selfCheck = type.GetMethod("SelfCheck",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);

            Check("entry.selfcheck_exists", selfCheck != null, "SelfCheck 未找到");

            if (selfCheck == null) return;

            try
            {
                var result = selfCheck.Invoke(null, null) as string;

                Check("entry.selfcheck_runs",
                    !string.IsNullOrEmpty(result) && result.Contains("HotfixEntry"),
                    $"返回值={result ?? "(null)"}");

                Detail.AppendLine($"    SelfCheck: {result}");
            }
            catch (Exception ex)
            {
                Check("entry.selfcheck_runs", false, ex.Message);
            }

            // 版本号
            var versionField = type.GetField("Version",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);

            if (versionField != null)
                Detail.AppendLine($"    热更版本: {versionField.GetValue(null)}");
        }

        // ── 辅助 ─────────────────────────────────────────────

        private static System.Reflection.Assembly FindAssembly(string name)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (asm.GetName().Name == name) return asm;
                }
                catch
                {
                    // 某些程序集的 GetName 会因路径编码问题抛异常，跳过
                }
            }

            return null;
        }

        private static void Check(string name, bool condition, string detail)
        {
            if (condition) Pass.Add(name);
            else Fail.Add(name + (string.IsNullOrEmpty(detail) ? "" : $" — {detail}"));
        }

        private static void Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine("========== HybridCLR 接入自测 ==========");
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
                Debug.Log("[HybridClrSelfTest]\n" + sb);
            }
            else
            {
                Debug.LogError("[HybridClrSelfTest]\n" + sb);
            }
        }
    }
}
#endif