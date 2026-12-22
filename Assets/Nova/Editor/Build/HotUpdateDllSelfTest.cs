#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// 热更 dll 链路自测。
    ///
    /// 验证的是"热更包能不能真的跑起来"，不是"文件有没有生成"：
    ///   1. dll 产物   —— Nova.Hotfix.dll 存在且非空
    ///   2. 可加载     —— Assembly.Load 成功
    ///   3. 入口可调   —— 反射调用 HotfixEntry.SelfCheck 返回正确内容
    ///   4. 依赖完整   —— 热更 dll 引用的类型在 AOT 侧都能找到
    ///   5. 版本可读   —— 热更版本号能被读到（用于灰度）
    ///
    /// 注意：本自测用 Assembly.Load(byte[]) 模拟 HybridCLR 的加载过程。
    /// 真正的 HybridCLR 是解释执行 IL，这里是 JIT 加载，
    /// 但"dll 结构完整、类型可解析、方法可调用"这三点是共通的，
    /// 足以证明热更包本身没问题。
    ///
    /// 菜单：Nova → AI → Self-Test HotUpdate DLL
    /// </summary>
    public static class HotUpdateDllSelfTest
    {
        private static readonly List<string> Pass = new List<string>();
        private static readonly List<string> Fail = new List<string>();
        private static readonly StringBuilder Detail = new StringBuilder();

        private const string Target = "StandaloneWindows64";
        private const string HotfixDllName = "Nova.Hotfix.dll";

        [MenuItem("Nova/AI/Self-Test HotUpdate DLL")]
        public static void RunAll()
        {
            Pass.Clear();
            Fail.Clear();
            Detail.Clear();

            var dllDir = GetDllDir();

            TestDllExists(dllDir);
            TestDllLoadable(dllDir);
            TestEntryInvokable(dllDir);
            TestDependencies(dllDir);
            TestAllHotAssemblies(dllDir);

            Report();
        }

        // ── 5. 清单里所有热更程序集都要有产物且能加载 ────────

        private static void TestAllHotAssemblies(string dllDir)
        {
            var list = Nova.Framework.Services.HotUpdateAssemblyList.HotUpdateAssemblies;

            foreach (var name in list)
            {
                var path = Path.Combine(dllDir, name + ".dll");

                Check($"all.{name}_exists", File.Exists(path),
                    $"热更清单里的 {name} 没有 dll 产物");

                if (!File.Exists(path)) continue;

                try
                {
                    var asm = Assembly.Load(File.ReadAllBytes(path));

                    // 至少能拿到一个类型，证明 dll 结构完整
                    var types = asm.GetTypes();

                    Check($"all.{name}_loadable", types.Length > 0,
                        $"{name} 加载后没有任何类型");

                    Detail.AppendLine($"    {name}: {types.Length} 个类型");
                }
                catch (Exception ex)
                {
                    Check($"all.{name}_loadable", false,
                        $"{ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        private static string GetDllDir()
        {
            var proj = Directory.GetParent(Application.dataPath).ToString();

            return Path.Combine(proj, "HybridCLRData", "HotUpdateDlls", Target);
        }

        // ── 1. dll 产物 ──────────────────────────────────────

        private static void TestDllExists(string dllDir)
        {
            var path = Path.Combine(dllDir, HotfixDllName);

            Check("dll.dir_exists", Directory.Exists(dllDir),
                $"目录不存在：{dllDir}（需先执行 HybridCLR → CompileDll）");

            if (!Directory.Exists(dllDir)) return;

            Check("dll.hotfix_exists", File.Exists(path), path);

            if (!File.Exists(path)) return;

            var size = new FileInfo(path).Length;

            Check("dll.hotfix_non_empty", size > 0, $"大小={size}");

            Detail.AppendLine($"    {HotfixDllName}: {size} bytes");
            Detail.AppendLine($"    目录: {dllDir}");

            // AOT 侧程序集也应有产物
            foreach (var aotName in new[] { "Nova.Core.dll", "Nova.Framework.dll" })
            {
                var aotPath = Path.Combine(dllDir, aotName);
                var exists = File.Exists(aotPath);

                Check($"dll.aot_{Path.GetFileNameWithoutExtension(aotName).ToLower()}_exists", exists,
                    aotPath);

                if (exists)
                    Detail.AppendLine($"    {aotName}: {new FileInfo(aotPath).Length} bytes");
            }
        }

        // ── 2. 可加载 ────────────────────────────────────────

        private static void TestDllLoadable(string dllDir)
        {
            var path = Path.Combine(dllDir, HotfixDllName);

            if (!File.Exists(path)) { Fail.Add("load.dll_missing"); return; }

            try
            {
                var bytes = File.ReadAllBytes(path);
                var asm = Assembly.Load(bytes);

                // 注意：不调用 asm.GetName()。
                // 项目路径含中文，GetName 内部走 GetCodeBase
                // 会抛 "Illegal byte sequence" 的编码异常。
                var entryType = asm.GetType("Nova.Hotfix.HotfixEntry");

                Check("load.assembly_loaded", asm != null, "Assembly.Load 返回 null");
                Check("load.entry_type_found", entryType != null,
                    "Nova.Hotfix.HotfixEntry 未找到");
            }
            catch (Exception ex)
            {
                Check("load.assembly_loaded", false,
                    $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        // ── 3. 入口可调 ──────────────────────────────────────

        private static void TestEntryInvokable(string dllDir)
        {
            var path = Path.Combine(dllDir, HotfixDllName);

            if (!File.Exists(path)) { Fail.Add("entry.dll_missing"); return; }

            try
            {
                var asm = Assembly.Load(File.ReadAllBytes(path));
                var type = asm.GetType("Nova.Hotfix.HotfixEntry");

                if (type == null) { Fail.Add("entry.type_missing"); return; }

                // Run 方法必须存在（HybridCLR 加载后调的就是它）
                var run = type.GetMethod("Run",
                    BindingFlags.Public | BindingFlags.Static);

                Check("entry.run_method", run != null, "HotfixEntry.Run 未找到");

                // SelfCheck 返回内容验证
                var selfCheck = type.GetMethod("SelfCheck",
                    BindingFlags.Public | BindingFlags.Static);

                Check("entry.selfcheck_method", selfCheck != null, "SelfCheck 未找到");

                if (selfCheck != null)
                {
                    var result = selfCheck.Invoke(null, null) as string;

                    Check("entry.selfcheck_result",
                        !string.IsNullOrEmpty(result) && result.Contains("HotfixEntry"),
                        $"返回值={result ?? "(null)"}");

                    Detail.AppendLine($"    SelfCheck() → {result}");
                }

                // 版本号
                var versionField = type.GetField("Version",
                    BindingFlags.Public | BindingFlags.Static);

                Check("entry.version_field", versionField != null, "Version 字段未找到");

                if (versionField != null)
                    Detail.AppendLine($"    Version = {versionField.GetValue(null)}");

                // 入口不能是 MonoBehaviour
                var isMono = typeof(MonoBehaviour).IsAssignableFrom(type);

                Check("entry.not_monobehaviour", !isMono,
                    "热更入口不能继承 MonoBehaviour（HybridCLR 限制）");
            }
            catch (Exception ex)
            {
                Check("entry.invoke", false, $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        // ── 4. 依赖完整 ──────────────────────────────────────

        private static void TestDependencies(string dllDir)
        {
            var path = Path.Combine(dllDir, HotfixDllName);

            if (!File.Exists(path)) { Fail.Add("dep.dll_missing"); return; }

            try
            {
                var asm = Assembly.Load(File.ReadAllBytes(path));

                // 遍历引用的程序集，确认在当前 AppDomain 里都能找到。
                // 找不到说明热更 dll 引用了 AOT 侧没有的类型，
                // 这种包在真机上会加载失败。
                var refs = asm.GetReferencedAssemblies();
                var missing = new List<string>();

                foreach (var r in refs)
                {
                    var found = false;

                    foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        try
                        {
                            if (loaded.GetName().Name == r.Name) { found = true; break; }
                        }
                        catch
                        {
                            // 中文路径导致 GetName 抛异常，跳过该程序集
                        }
                    }

                    if (!found) missing.Add(r.Name);
                }

                Check("dep.all_resolvable", missing.Count == 0,
                    $"缺失依赖：{string.Join(", ", missing)}");

                Detail.AppendLine($"    引用程序集 {refs.Length} 个，缺失 {missing.Count} 个");
            }
            catch (Exception ex)
            {
                Check("dep.all_resolvable", false, ex.Message);
            }
        }

        // ── 报告 ─────────────────────────────────────────────

        private static void Check(string name, bool condition, string detail)
        {
            if (condition) Pass.Add(name);
            else Fail.Add(name + (string.IsNullOrEmpty(detail) ? "" : $" — {detail}"));
        }

        private static void Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine("========== 热更 DLL 链路自测 ==========");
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

                // 成功时也要输出细节（dll 大小、类型数等），便于人工核对
                if (Detail.Length > 0)
                {
                    sb.AppendLine("--- 细节 ---");
                    sb.Append(Detail);
                }

                Debug.Log("[HotUpdateDllSelfTest]\n" + sb);
            }
            else
            {
                Debug.LogError("[HotUpdateDllSelfTest]\n" + sb);
            }
        }
    }
}
#endif