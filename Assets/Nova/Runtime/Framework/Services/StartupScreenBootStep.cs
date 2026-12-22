using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Core.Logging;
using Nova.Framework.Assets;
using Nova.Framework.UI;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nova.Framework.Services
{
    /// <summary>来源于场景直引或资源系统的可选开始界面。</summary>
    public enum StartupScreenSource
    {
        None = 0,
        ScenePrefab = 1,
        AssetKey = 2,
    }

    /// <summary>启动开始界面的生命周期入口。关闭或释放时自动销毁实例并归还资源句柄。</summary>
    public interface IStartupScreenService : IDisposable
    {
        GameObject Instance { get; }
        bool IsOpen { get; }
        void Close();
    }

    /// <summary>
    /// 在所有基础服务、UI、模块和数据完成后，加载并显示可选开始界面。
    /// AssetKey 模式保留 AssetBundle 句柄，关闭实例后再释放句柄。
    /// </summary>
    public sealed class StartupScreenBootStep : IBootStep
    {
        private readonly StartupScreenSource _source;
        private readonly GameObject _scenePrefab;
        private readonly string _assetKey;
        private readonly UILayer _layer;

        public StartupScreenBootStep(
            StartupScreenSource source,
            GameObject scenePrefab,
            string assetKey,
            UILayer layer = UILayer.Module)
        {
            _source = source;
            _scenePrefab = scenePrefab;
            _assetKey = assetKey;
            _layer = layer;
        }

        public string Name => "startup.screen";
        public BootStage Stage => BootStage.Business;

        /// <summary>开始界面是可选入口，加载错误告警后仍允许单机主体继续启动。</summary>
        public BootPolicy Policy => BootPolicy.Continue;

        public async UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            if (_source == StartupScreenSource.None) return;

            IAssetHandle<GameObject> handle = null;
            GameObject instance = null;

            try
            {
                ct.ThrowIfCancellationRequested();

                GameObject prefab;
                if (_source == StartupScreenSource.ScenePrefab)
                {
                    prefab = _scenePrefab;
                    if (prefab == null)
                    {
                        Warn(ctx, "startup.screen.prefab_missing", "ScenePrefab source is selected but no prefab is assigned.");
                        return;
                    }
                }
                else if (_source == StartupScreenSource.AssetKey)
                {
                    if (string.IsNullOrWhiteSpace(_assetKey))
                    {
                        Warn(ctx, "startup.screen.key_missing", "AssetKey source is selected but the asset key is empty.");
                        return;
                    }

                    var assets = ctx.Resolve<IAssetService>();
                    handle = await assets.LoadAsync<GameObject>(_assetKey, ct);
                    ct.ThrowIfCancellationRequested();

                    if (handle == null || !handle.IsValid || handle.Asset == null)
                    {
                        Warn(ctx, "startup.screen.asset_missing", $"Asset '{_assetKey}' did not resolve to a GameObject prefab.");
                        handle?.Dispose();
                        return;
                    }

                    prefab = handle.Asset;
                }
                else
                {
                    Warn(ctx, "startup.screen.source_invalid", $"Unknown startup screen source '{_source}'.");
                    return;
                }

                var parent = UIRoot.Instance.GetLayer(_layer);
                instance = Object.Instantiate(prefab, parent, false);
                var service = new StartupScreenService(instance, handle);
                ctx.Services.Register<IStartupScreenService>(service);

                // The service now owns these references.
                instance = null;
                handle = null;

                ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Boot, "startup.screen.opened",
                    new[]
                    {
                        new LogField("source", _source.ToString()),
                        new LogField("layer", _layer.ToString()),
                        new LogField("key", _source == StartupScreenSource.AssetKey ? _assetKey : string.Empty),
                    }, null, null, null));
            }
            catch (OperationCanceledException)
            {
                DestroyInstance(instance);
                handle?.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                DestroyInstance(instance);
                handle?.Dispose();
                Warn(ctx, "startup.screen.failed", ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void Warn(BootContext ctx, string eventName, string reason)
        {
            ctx.Log.Write(new LogEntry(LogLevel.Warning, LogChannel.Boot, eventName,
                new[] { new LogField("reason", reason) }, null, null, null));
        }

        private static void DestroyInstance(GameObject instance)
        {
            if (instance == null) return;
            if (Application.isPlaying) Object.Destroy(instance);
            else Object.DestroyImmediate(instance);
        }

        private sealed class StartupScreenService : IStartupScreenService
        {
            private GameObject _instance;
            private IAssetHandle<GameObject> _handle;
            private bool _disposed;

            public StartupScreenService(GameObject instance, IAssetHandle<GameObject> handle)
            {
                _instance = instance;
                _handle = handle;
            }

            public GameObject Instance => _instance;
            public bool IsOpen => _instance != null;

            public void Close()
            {
                if (_instance != null)
                {
                    DestroyInstance(_instance);
                    _instance = null;
                }

                ReleaseHandle();
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                Close();
            }

            private void ReleaseHandle()
            {
                var handle = _handle;
                _handle = null;
                handle?.Dispose();
            }
        }
    }
}
