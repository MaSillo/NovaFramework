using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nova.Framework.Assets
{
    /// <summary>
    /// Owns asset handles for one screen, scene, or gameplay feature. Handles returned
    /// from LoadAsync are borrowed from this scope and are released when the scope closes.
    /// </summary>
    public sealed class AssetScope : IDisposable
    {
        private readonly object _sync = new object();
        private readonly IAssetService _assets;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly List<IAssetHandle> _handles = new List<IAssetHandle>();
        private bool _disposed;

        public AssetScope(string key, IAssetService assets)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Scope key is required.", nameof(key));
            Key = key.Trim();
            _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        }

        public string Key { get; }
        public bool IsDisposed { get { lock (_sync) return _disposed; } }
        public int HandleCount { get { lock (_sync) return _handles.Count; } }

        /// <summary>Loads an asset and keeps its handle alive until Release or Dispose.</summary>
        public async UniTask<IAssetHandle<T>> LoadAsync<T>(string key, CancellationToken ct = default)
            where T : Object
        {
            CancellationTokenSource linked;
            lock (_sync)
            {
                ThrowIfDisposed();
                linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
            }

            IAssetHandle<T> handle = null;
            try
            {
                handle = await _assets.LoadAsync<T>(key, linked.Token);
                lock (_sync)
                {
                    linked.Token.ThrowIfCancellationRequested();
                    if (handle == null || !handle.IsValid) throw new InvalidOperationException($"Asset failed: {key}");
                    if (_disposed)
                    {
                        throw new ObjectDisposedException(nameof(AssetScope), $"Scope '{Key}' closed while loading '{key}'.");
                    }

                    _handles.Add(handle);
                    return handle;
                }
            }
            catch
            {
                handle?.Dispose();
                throw;
            }
            finally
            {
                linked.Dispose();
            }
        }

        public async UniTask PreloadAsync(IEnumerable<string> keys, CancellationToken ct = default)
        {
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            var acquired = new List<IAssetHandle>();
            try
            {
                foreach (var key in keys) acquired.Add(await LoadAsync<Object>(key, ct));
            }
            catch
            {
                for (int i = acquired.Count - 1; i >= 0; --i) Release(acquired[i]);
                throw;
            }
        }

        /// <summary>Releases a handle early. The handle may be released only once.</summary>
        public bool Release(IAssetHandle handle)
        {
            if (handle == null) return false;
            lock (_sync)
            {
                if (!_handles.Remove(handle)) return false;
            }

            handle.Dispose();
            return true;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AssetScope), $"Scope '{Key}' is closed.");
        }

        public void Dispose()
        {
            IAssetHandle[] handles;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                handles = _handles.ToArray();
                _handles.Clear();
            }

            _lifetime.Cancel();
            for (var i = handles.Length - 1; i >= 0; i--)
                handles[i]?.Dispose();

            _lifetime.Dispose();
        }
    }

    /// <summary>Creates and closes asset scopes by application-owned key.</summary>
    public interface IAssetScopeService
    {
        AssetScope GetOrCreate(string key);
        bool TryGet(string key, out AssetScope scope);
        bool Close(string key);
        void CloseAllExcept(string key);
        int ScopeCount { get; }
    }

    /// <summary>Lifecycle registry used by scene and feature services to release resources deterministically.</summary>
    public sealed class AssetScopeService : IAssetScopeService, IDisposable
    {
        private readonly object _sync = new object();
        private readonly IAssetService _assets;
        private readonly Dictionary<string, AssetScope> _scopes = new Dictionary<string, AssetScope>(StringComparer.Ordinal);
        private bool _disposed;

        public AssetScopeService(IAssetService assets)
            => _assets = assets ?? throw new ArgumentNullException(nameof(assets));

        public int ScopeCount { get { lock (_sync) return _scopes.Count; } }

        public AssetScope GetOrCreate(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Scope key is required.", nameof(key));
            key = key.Trim();
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(AssetScopeService));
                if (_scopes.TryGetValue(key, out var existing) && !existing.IsDisposed) return existing;
                var scope = new AssetScope(key, _assets);
                _scopes[key] = scope;
                return scope;
            }
        }

        public bool TryGet(string key, out AssetScope scope)
        {
            lock (_sync)
            {
                if (_scopes.TryGetValue(key?.Trim() ?? string.Empty, out scope) && !scope.IsDisposed) return true;
                scope = null;
                return false;
            }
        }

        public bool Close(string key)
        {
            key = key?.Trim();
            AssetScope scope;
            lock (_sync)
            {
                if (!_scopes.TryGetValue(key ?? string.Empty, out scope)) return false;
                _scopes.Remove(key);
            }

            scope.Dispose();
            return true;
        }

        public void CloseAllExcept(string key)
        {
            List<AssetScope> closing = new List<AssetScope>();
            lock (_sync)
            {
                var normalizedKey = key?.Trim() ?? string.Empty;
                var keys = new List<string>();
                foreach (var pair in _scopes)
                    if (!string.Equals(pair.Key, normalizedKey, StringComparison.Ordinal)) keys.Add(pair.Key);

                for (var i = 0; i < keys.Count; i++)
                {
                    closing.Add(_scopes[keys[i]]);
                    _scopes.Remove(keys[i]);
                }
            }

            for (var i = closing.Count - 1; i >= 0; i--) closing[i].Dispose();
        }

        public void Dispose()
        {
            AssetScope[] scopes;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                scopes = new AssetScope[_scopes.Count];
                _scopes.Values.CopyTo(scopes, 0);
                _scopes.Clear();
            }

            for (var i = scopes.Length - 1; i >= 0; i--) scopes[i].Dispose();
        }
    }
}
