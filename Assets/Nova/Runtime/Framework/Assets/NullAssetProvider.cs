using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using UnityEngine;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// 空资源提供者。用于冒烟测试，跳过资源加载并返回 null。
    /// 需要加载真实资源时，请使用 AssetBundleProvider 等资源提供者。
    /// </summary>
    public sealed class NullAssetProvider : IAssetProvider
    {
        public async UniTask<UnityEngine.Object> LoadAsync(string key, Type assetType, CancellationToken ct)
        {
            NovaLog.Warn(LogChannel.Asset, "asset.null_provider",
                new[] { new LogField("key", key), new LogField("type", assetType.Name) });
            await UniTask.Yield();
            return null;
        }

        public void Unload(string key) { }
    }
}