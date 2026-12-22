using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Logging;
using Nova.Framework.Assets;
using UnityEngine;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>
    /// UI 资源加载封装：把「按 key 加载图 → 塞进 Image」这组高频操作收敛成一个调用。
    ///
    /// 为什么需要它：
    /// 业务代码里直接写
    ///   var h = await NovaAssets.LoadAsync&lt;Sprite&gt;(key);
    ///   image.sprite = h.Asset;
    /// 有三个问题：
    ///   1. handle 忘了 Dispose → 引用计数不归零，包永远卸不掉
    ///   2. 异步返回时窗口可能已关闭 → 访问已销毁对象
    ///   3. 同一个 key 多个控件要 → 各自加载，浪费 IO
    ///
    /// 本类统一处理这三件事。
    ///
    /// 用法：
    /// <code>
    /// // 窗口里绑定一张图
    /// _iconHandle = await UIAsset.LoadSpriteAsync(_icon, "ui/hero/hero_1001");
    ///
    /// // 窗口关闭
    /// _iconHandle?.Dispose();
    /// </code>
    /// </summary>
    public static class UIAsset
    {
        /// <summary>
        /// 把 sprite 加载到 Image（自动设置 preserveAspect）。
        ///
        /// 返回的 handle 必须在控件销毁前 Dispose。
        /// 控件已销毁时自动 Dispose 并返回 null，不会崩。
        /// </summary>
        public static async UniTask<IAssetHandle<Sprite>> LoadSpriteAsync(
            Image target,
            string key,
            bool preserveAspect = true,
            CancellationToken ct = default)
        {
            if (target == null || string.IsNullOrEmpty(key)) return null;

            IAssetHandle<Sprite> handle;

            try
            {
                handle = await NovaAssets.LoadAsync<Sprite>(key, ct);
            }
            catch (Exception ex)
            {
                NovaLog.Error(LogChannel.Ui, "ui_asset.load_failed",
                    new[]
                    {
                        new LogField("key", key),
                        new LogField("error", ex.GetType().Name + ":" + ex.Message),
                    });
                return null;
            }

            // 加载是异步的，期间控件可能已被销毁（窗口关闭 / 列表回收）
            if (target == null)
            {
                handle?.Dispose();
                return null;
            }

            if (handle?.Asset == null)
            {
                handle?.Dispose();
                return null;
            }

            target.sprite = handle.Asset;
            target.preserveAspect = preserveAspect;
            target.color = Color.white;

            return handle;
        }

        /// <summary>
        /// 加载到 RawImage（直接用 Texture2D，不经过 Sprite 裁剪）。
        /// </summary>
        public static async UniTask<IAssetHandle<Texture2D>> LoadTextureAsync(
            RawImage target,
            string key,
            CancellationToken ct = default)
        {
            if (target == null || string.IsNullOrEmpty(key)) return null;

            IAssetHandle<Texture2D> handle;

            try
            {
                handle = await NovaAssets.LoadAsync<Texture2D>(key, ct);
            }
            catch (Exception ex)
            {
                NovaLog.Error(LogChannel.Ui, "ui_asset.load_failed",
                    new[]
                    {
                        new LogField("key", key),
                        new LogField("error", ex.GetType().Name + ":" + ex.Message),
                    });
                return null;
            }

            if (target == null || handle?.Asset == null)
            {
                handle?.Dispose();
                return null;
            }

            target.texture = handle.Asset;
            target.color = Color.white;

            return handle;
        }

        /// <summary>
        /// 批量加载到一组 Image（列表项场景）。
        ///
        /// 返回的句柄集合必须整体 Dispose。任一控件或资源失败时跳过该项，不中断整批。
        /// </summary>
        public static async UniTask<List<IAssetHandle<Sprite>>> LoadSpritesAsync(
            IReadOnlyList<Image> targets,
            IReadOnlyList<string> keys,
            bool preserveAspect = true,
            CancellationToken ct = default)
        {
            var handles = new List<IAssetHandle<Sprite>>();

            if (targets == null || keys == null) return handles;

            var count = Mathf.Min(targets.Count, keys.Count);

            for (var i = 0; i < count; i++)
            {
                if (ct.IsCancellationRequested) break;

                var handle = await LoadSpriteAsync(targets[i], keys[i], preserveAspect, ct);

                if (handle != null) handles.Add(handle);
            }

            return handles;
        }

        /// <summary>安全释放一组句柄。</summary>
        public static void Release(List<IAssetHandle<Sprite>> handles)
        {
            if (handles == null) return;

            foreach (var h in handles) h?.Dispose();

            handles.Clear();
        }

        /// <summary>安全释放单个句柄（null 安全）。</summary>
        public static void Release(IAssetHandle<Sprite> handle) => handle?.Dispose();

        /// <summary>安全释放单个句柄（Texture 版）。</summary>
        public static void Release(IAssetHandle<Texture2D> handle) => handle?.Dispose();
    }

    /// <summary>
    /// 图片句柄容器：窗口里持有一组图时用它统一管理释放。
    ///
    /// 好处：OnDispose 里只写一句 <c>_images.Dispose()</c>，
    /// 不会漏掉任何一张图的引用计数。
    /// </summary>
    public sealed class UIImageSet : IDisposable
    {
        private readonly List<IAssetHandle<Sprite>> _handles = new List<IAssetHandle<Sprite>>();
        private bool _disposed;

        /// <summary>加载并记录到集合。</summary>
        public async UniTask<bool> LoadAsync(Image target, string key, CancellationToken ct = default)
        {
            if (_disposed || target == null || string.IsNullOrEmpty(key)) return false;

            var handle = await UIAsset.LoadSpriteAsync(target, key, true, ct);

            if (handle == null) return false;

            _handles.Add(handle);
            return true;
        }

        /// <summary>清空所有已加载的图（如列表刷新前）。</summary>
        public void Clear()
        {
            foreach (var h in _handles) h?.Dispose();

            _handles.Clear();
        }

        public int Count => _handles.Count;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Clear();
        }
    }
}