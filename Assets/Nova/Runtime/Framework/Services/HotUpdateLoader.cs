using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using UnityEngine;

namespace Nova.Framework.Services
{
    /// <summary>热更加载结果。</summary>
    public enum HotUpdateLoadResult
    {
        Success = 0,

        /// <summary>非热更环境（Editor / Mono），跳过加载。</summary>
        Skipped = 1,

        /// <summary>HybridCLR 运行时不可用（未安装或未初始化）。</summary>
        RuntimeUnavailable = 2,

        /// <summary>元数据 dll 加载失败。</summary>
        MetadataFailed = 3,

        /// <summary>热更 dll 加载失败。</summary>
        AssemblyFailed = 4,

        /// <summary>找不到入口方法。</summary>
        EntryNotFound = 5,
    }

    /// <summary>
    /// 热更加载器。
    ///
    /// 流程（HybridCLR 标准流程）：
    ///   1. 加载 AOT 补充元数据（让解释器知道泛型实例化信息）
    ///   2. 加载热更程序集 dll
    ///   3. 反射调用热更入口
    ///
    /// 关键设计：**热更失败必须可降级**。
    /// 加载失败时不能白屏，要能提示玩家"版本异常，请重启"或回退到包内版本。
    ///
    /// 注意：本类不直接引用 HybridCLR 的 API，而是通过反射调用。
    /// 原因：HybridCLR 是可选依赖，未安装时框架仍要能编译和运行（Editor 调试）。
    /// </summary>
    public interface IHotUpdateLoader
    {
        /// <summary>是否处于热更环境。</summary>
        bool IsHotUpdateEnabled { get; }

        /// <summary>已加载的热更程序集。</summary>
        IReadOnlyList<Assembly> LoadedAssemblies { get; }

        /// <summary>加载热更内容。</summary>
        UniTask<HotUpdateLoadResult> LoadAsync(CancellationToken ct = default);

        /// <summary>调用热更入口方法。</summary>
        UniTask<bool> InvokeEntryAsync(string typeName, string methodName, CancellationToken ct = default);
    }

    public sealed class HotUpdateLoader : IHotUpdateLoader
    {
        /// <summary>热更 dll 的字节提供者（由资源层实现：从 AB 或本地读）。</summary>
        public delegate UniTask<byte[]> DllProvider(string dllName, CancellationToken ct);

        private readonly DllProvider _provider;
        private readonly List<Assembly> _loaded = new List<Assembly>();

        /// <summary>热更入口类型全名（约定：Nova.Hotfix.Entry）。</summary>
        public string EntryTypeName { get; set; } = "Nova.Hotfix.HotfixEntry";

        /// <summary>热更入口方法名（约定：Run）。</summary>
        public string EntryMethodName { get; set; } = "Run";

        public HotUpdateLoader(DllProvider provider) => _provider = provider;

        /// <summary>
        /// 是否处于热更环境。
        ///
        /// Editor 下永远不走热更：Editor 直接编译源码，
        /// 加载 dll 会导致类型重复定义。
        /// </summary>
        public bool IsHotUpdateEnabled
        {
            get
            {
#if UNITY_EDITOR
                return false;
#else
                return true;
#endif
            }
        }

        public IReadOnlyList<Assembly> LoadedAssemblies => _loaded;

        public async UniTask<HotUpdateLoadResult> LoadAsync(CancellationToken ct = default)
        {
            if (!IsHotUpdateEnabled)
            {
                NovaLog.Info(LogChannel.Ai, "hotfix.skipped",
                    new[] { new LogField("reason", "editor or mono") });
                return HotUpdateLoadResult.Skipped;
            }

            // 1. 校验配置
            var configError = HotUpdateAssemblyList.Validate();

            if (configError != null)
            {
                NovaLog.Error(LogChannel.Ai, "hotfix.config_invalid",
                    new[] { new LogField("detail", configError) });
                return HotUpdateLoadResult.RuntimeUnavailable;
            }

            // 2. IL2CPP 必须在执行业务程序集前装载清单中的补充元数据。Mono 不分发这些文件。
#if ENABLE_IL2CPP
            if (!await LoadAotMetadataAsync(ct))
            {
                NovaLog.Error(LogChannel.Ai, "hotfix.metadata_failed");
                return HotUpdateLoadResult.MetadataFailed;
            }
#endif

            // 3. 按顺序加载热更程序集
            foreach (var name in HotUpdateAssemblyList.HotUpdateAssemblies)
            {
                ct.ThrowIfCancellationRequested();

                var asm = await LoadAssemblyAsync(name, ct);

                if (asm == null)
                {
                    NovaLog.Error(LogChannel.Ai, "hotfix.assembly_failed",
                        new[] { new LogField("assembly", name) });
                    return HotUpdateLoadResult.AssemblyFailed;
                }

                _loaded.Add(asm);

                NovaLog.Info(LogChannel.Ai, "hotfix.assembly_loaded",
                    new[] { new LogField("assembly", name) });
            }

            NovaLog.Info(LogChannel.Ai, "hotfix.loaded",
                new[] { new LogField("count", _loaded.Count) });

            return HotUpdateLoadResult.Success;
        }

        public async UniTask<bool> InvokeEntryAsync(
            string typeName, string methodName, CancellationToken ct = default)
        {
            typeName ??= EntryTypeName;
            methodName ??= EntryMethodName;

            foreach (var asm in _loaded)
            {
                var type = asm.GetType(typeName);

                if (type == null) continue;

                var method = type.GetMethod(methodName,
                    BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic);

                if (method == null)
                {
                    NovaLog.Error(LogChannel.Ai, "hotfix.entry_missing_method",
                        new[]
                        {
                            new LogField("type", typeName),
                            new LogField("method", methodName),
                        });
                    return false;
                }

                try
                {
                    var result = method.Invoke(null, null);

                    // 支持返回 UniTask 的入口
                    if (result is UniTask task) await task;

                    NovaLog.Info(LogChannel.Ai, "hotfix.entry_invoked",
                        new[]
                        {
                            new LogField("type", typeName),
                            new LogField("method", methodName),
                        });

                    return true;
                }
                catch (Exception ex)
                {
                    var inner = ex is TargetInvocationException tie ? tie.InnerException : ex;

                    NovaLog.Error(LogChannel.Ai, "hotfix.entry_failed",
                        new[]
                        {
                            new LogField("type", typeName),
                            new LogField("error", inner?.GetType().Name + ":" + inner?.Message),
                        });

                    return false;
                }
            }

            NovaLog.Warn(LogChannel.Ai, "hotfix.entry_type_not_found",
                new[] { new LogField("type", typeName) });

            return false;
        }

        // ── 内部 ─────────────────────────────────────────────

        private async UniTask<bool> LoadAotMetadataAsync(CancellationToken ct)
        {
            foreach (var name in HotUpdateAssemblyList.AotMetaAssemblies)
            {
                ct.ThrowIfCancellationRequested();

                byte[] dll;

                try
                {
                    dll = await _provider(HotUpdateAssemblyList.AotMetaDllDir + "/" + name + ".dll", ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    NovaLog.Error(LogChannel.Ai, "hotfix.meta_fetch_failed",
                        new[]
                        {
                            new LogField("assembly", name),
                            new LogField("reason", ex.Message),
                        });
                    return false;
                }

                if (dll == null || dll.Length == 0 || !TryLoadMetadata(dll, name))
                {
                    NovaLog.Error(LogChannel.Ai, "hotfix.meta_load_failed",
                        new[] { new LogField("assembly", name) });
                    return false;
                }
            }

            NovaLog.Info(LogChannel.Ai, "hotfix.metadata_loaded",
                new[] { new LogField("count", HotUpdateAssemblyList.AotMetaAssemblies.Length) });
            return true;
        }

        private async UniTask<Assembly> LoadAssemblyAsync(string name, CancellationToken ct)
        {
            byte[] dll;

            try
            {
                dll = await _provider(HotUpdateAssemblyList.HotUpdateDllDir + "/" + name + ".dll", ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                NovaLog.Error(LogChannel.Ai, "hotfix.dll_fetch_failed",
                    new[]
                    {
                        new LogField("assembly", name),
                        new LogField("error", ex.Message),
                    });
                return null;
            }

            if (dll == null || dll.Length == 0) return null;

            return Assembly.Load(dll);
        }

        /// <summary>
        /// 通过反射调用 HybridCLR 的 LoadMetadataForAOTAssembly。
        ///
        /// 用反射而不是直接调用：HybridCLR 是可选依赖，
        /// 未安装时框架仍要能编译（Editor 调试不需要热更）。
        /// </summary>
        private static bool TryLoadMetadata(byte[] dll, string name)
        {
            try
            {
                var type = Type.GetType("HybridCLR.RuntimeApi, HybridCLR.Runtime");

                if (type == null)
                {
                    NovaLog.Warn(LogChannel.Ai, "hotfix.hybridclr_absent",
                        new[] { new LogField("assembly", name) });
                    return false;
                }

                var method = type.GetMethod("LoadMetadataForAOTAssembly",
                    BindingFlags.Public | BindingFlags.Static);

                if (method == null) return false;

                var parameters = method.GetParameters();
                if (parameters.Length != 2) return false;
                var mode = Enum.Parse(parameters[1].ParameterType, "Consistent");
                var result = method.Invoke(null, new[] { dll, mode });
                // 同一进程重复加载已补充的 AOT 程序集时，HybridCLR 会明确返回已加载。
                if (result != null && (Convert.ToInt32(result) == 0 ||
                    result.ToString() == "HOMOLOGOUS_ASSEMBLY_HAS_LOADED")) return true;
                NovaLog.Warn(LogChannel.Ai, "hotfix.meta_rejected", new[]
                {
                    new LogField("assembly", name),
                    new LogField("code", result?.ToString() ?? "null")
                });
                return false;
            }
            catch (Exception ex)
            {
                NovaLog.Warn(LogChannel.Ai, "hotfix.meta_exception",
                    new[]
                    {
                        new LogField("assembly", name),
                        new LogField("error", ex.GetType().Name + ":" + ex.Message),
                    });
                return false;
            }
        }
    }
}
