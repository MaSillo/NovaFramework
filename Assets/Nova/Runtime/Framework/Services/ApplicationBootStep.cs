using System;
using System.IO;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Core.DI;
using UnityEngine;
using UnityEngine.Networking;

namespace Nova.Framework.Services
{
    public enum ApplicationMode
    {
        None = 0,
        Builtin = 1,
    }

    /// <summary>跨程序集装配契约。Framework 不需要引用业务类型。</summary>
    public interface INovaApplication : IDisposable
    {
        void LoadConfig(IServiceRegistry services);
        void Register(IServiceRegistry services, Font font);
        void Open(IServiceRegistry services, string startupWindow);
    }

    /// <summary>在 data.init 之后、UI 之前执行。只读随包分发的应用，不从远端或可写缓存执行代码。</summary>
    public sealed class ApplicationBootStep : IBootStep
    {
        public const string StreamingFolder = "NovaApplication";
        private readonly ApplicationMode _mode;

        public ApplicationBootStep(ApplicationMode mode) => _mode = mode;
        public string Name => "application.config";
        public BootStage Stage => BootStage.Data;
        public BootPolicy Policy => BootPolicy.Abort;

        public async UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            if (_mode != ApplicationMode.Builtin)
                throw new BootStepException(Name, "Unsupported application mode: " + _mode);

            var loader = CreateBuiltinLoader();
            ctx.Services.Register<IHotUpdateLoader>(loader);
            var entry = await ResolveBuiltinTypeAsync(loader, "Nova.Hotfix", loader.EntryTypeName, ct);
            var method = entry.GetMethod(loader.EntryMethodName, BindingFlags.Static | BindingFlags.Public,
                null, Type.EmptyTypes, null);
            if (method == null || !(method.Invoke(null, null) is INovaApplication app))
                throw new BootStepException(Name, "Missing INovaApplication factory: " + loader.EntryTypeName);
            ctx.Services.Register<INovaApplication>(app);
            app.LoadConfig(ctx.Services);
        }

        public static HotUpdateLoader CreateBuiltinLoader() => new HotUpdateLoader(ReadBuiltinAsync);

        public static async UniTask<Type> ResolveBuiltinTypeAsync(HotUpdateLoader loader,
            string assemblyName, string typeName, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            // Editor、静态链接的 Player 以及同一进程再次载入场景均复用已有的程序集。
            var entry = Type.GetType(typeName + ", " + assemblyName, false);
            if (entry == null && loader.IsHotUpdateEnabled)
            {
                var status = await loader.LoadAsync(ct);
                ct.ThrowIfCancellationRequested();
                if (status != HotUpdateLoadResult.Success)
                    throw new InvalidOperationException("Builtin DLL load failed: " + status);
                foreach (var assembly in loader.LoadedAssemblies)
                {
                    if (assembly.GetName().Name != assemblyName) continue;
                    entry = assembly.GetType(typeName);
                    break;
                }
            }
            return entry ?? throw new TypeLoadException(typeName + ", " + assemblyName);
        }

        private static async UniTask<byte[]> ReadBuiltinAsync(string relativePath, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var path = Application.streamingAssetsPath.TrimEnd('/') + "/" + StreamingFolder + "/" + relativePath + ".bytes";
            if (!path.Contains("://")) return File.ReadAllBytes(path);
            using var request = UnityWebRequest.Get(path);
            request.timeout = 30;
            await request.SendWebRequest().WithCancellation(ct);
            if (request.result != UnityWebRequest.Result.Success)
                throw new IOException(relativePath + ": " + request.error);
            return request.downloadHandler.data;
        }
    }
}
