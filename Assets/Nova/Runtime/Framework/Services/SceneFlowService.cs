using System;
using System.Threading;
using System.IO;
using Cysharp.Threading.Tasks;
using Nova.Framework.Assets;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Nova.Framework.Services
{
    /// <summary>Minimal, serialized scene transition service with deterministic scope cleanup.</summary>
    public interface ISceneFlowService
    {
        AssetScope GetSceneScope(string sceneName);
        bool IsTransitioning { get; }
        Scene ActiveScene { get; }
        event Action<string, float> ProgressChanged;
        event Action<Scene> SceneLoaded;
        event Action<string> SceneUnloaded;
        UniTask<bool> LoadAsync(string sceneName, LoadSceneMode mode = LoadSceneMode.Single, CancellationToken ct = default);
        UniTask<bool> UnloadAsync(string sceneName, CancellationToken ct = default);
    }

    /// <remarks>
    /// Cancellation is honored while waiting for the transition gate and before Unity
    /// starts an operation. Once an AsyncOperation has started, the service awaits it to
    /// completion so a canceled caller cannot leave an unmanaged scene transition behind.
    /// Asset scopes use scene: plus the scene name as their owner key and are closed after unload.
    /// </remarks>
    public sealed class SceneFlowService : ISceneFlowService, IDisposable
    {
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly IAssetScopeService _scopes;
        private bool _disposed;

        public SceneFlowService(IAssetScopeService scopes)
        {
            _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
            SceneManager.sceneUnloaded += OnUnloaded;
        }

        // Reserve scene: keys so normal UI, login and persistent scopes survive Single loads.
        public AssetScope GetSceneScope(string sceneName)
        {
            ThrowIfDisposed();
            ValidateSceneName(sceneName);
            return _scopes.GetOrCreate("scene:" + ShortName(sceneName));
        }

        private static string ShortName(string address)
        {
            var name = Path.GetFileName(address);
            return name.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(name) : name;
        }

        private static Scene Lookup(string address)
            => address.Contains("/") ? SceneManager.GetSceneByPath(address) : SceneManager.GetSceneByName(ShortName(address));

        private void OnUnloaded(Scene scene)
        {
            _scopes.Close("scene:" + scene.name);
            SceneUnloaded?.Invoke(scene.name);
        }

        public bool IsTransitioning { get; private set; }
        public Scene ActiveScene => SceneManager.GetActiveScene();
        public event Action<string, float> ProgressChanged;
        public event Action<Scene> SceneLoaded;
        public event Action<string> SceneUnloaded;

        public async UniTask<bool> LoadAsync(
            string sceneName,
            LoadSceneMode mode = LoadSceneMode.Single,
            CancellationToken ct = default)
        {
            ValidateSceneName(sceneName);
            ThrowIfDisposed();
            await _gate.WaitAsync(ct);
            try
            {
                ThrowIfDisposed();
                ct.ThrowIfCancellationRequested();
                if (mode == LoadSceneMode.Additive && SceneManager.GetSceneByName(ShortName(sceneName)).isLoaded)
                    throw new InvalidOperationException("A scene with this name is already loaded.");
                IsTransitioning = true;
                ReportProgress(sceneName, 0f);
                ct.ThrowIfCancellationRequested();
                ThrowIfDisposed();
                var operation = SceneManager.LoadSceneAsync(sceneName, mode);
                if (operation == null)
                    throw new InvalidOperationException($"Unity could not start loading scene '{sceneName}'. Check Build Settings and scene address.");

                while (!operation.isDone)
                {
                    ReportProgress(sceneName, Mathf.Clamp01(operation.progress));
                    await UniTask.Yield(PlayerLoopTiming.Update);
                }

                if (_disposed) return false;
                var loaded = Lookup(sceneName);
                if (!loaded.IsValid() || !loaded.isLoaded)
                    throw new InvalidOperationException($"Scene '{sceneName}' completed its load operation but is not loaded.");

                GetSceneScope(sceneName);

                ReportProgress(sceneName, 1f);
                SceneLoaded?.Invoke(loaded);
                return true;
            }
            finally
            {
                IsTransitioning = false;
                _gate.Release();
            }
        }

        public async UniTask<bool> UnloadAsync(string sceneName, CancellationToken ct = default)
        {
            ValidateSceneName(sceneName);
            ThrowIfDisposed();
            await _gate.WaitAsync(ct);
            try
            {
                ThrowIfDisposed();
                ct.ThrowIfCancellationRequested();
                var scene = Lookup(sceneName);
                if (!scene.IsValid() || !scene.isLoaded)
                    return false;

                if (SceneManager.sceneCount <= 1)
                    throw new InvalidOperationException("Nova will not unload the only loaded scene.");

                IsTransitioning = true;
                ReportProgress(sceneName, 0f);
                var operation = SceneManager.UnloadSceneAsync(scene);
                if (operation == null)
                    throw new InvalidOperationException($"Unity could not start unloading scene '{sceneName}'.");

                while (!operation.isDone)
                {
                    ReportProgress(sceneName, Mathf.Clamp01(operation.progress));
                    await UniTask.Yield(PlayerLoopTiming.Update);
                }

                if (_disposed) return false;
                ReportProgress(sceneName, 1f);
                return true;
            }
            finally
            {
                IsTransitioning = false;
                _gate.Release();
            }
        }

        private void ReportProgress(string sceneName, float progress)
        {
            try { ProgressChanged?.Invoke(sceneName, Mathf.Clamp01(progress)); }
            catch (Exception ex) { Debug.LogException(ex); }
        }

        private static void ValidateSceneName(string sceneName)
        {
            if (string.IsNullOrWhiteSpace(sceneName))
                throw new ArgumentException("Scene name or path is required.", nameof(sceneName));
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SceneFlowService));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ProgressChanged = null;
            SceneLoaded = null;
            SceneUnloaded = null;
            SceneManager.sceneUnloaded -= OnUnloaded;
            // In-flight Unity operations still release this gate in finally. It has no native wait handle.
        }
    }
}
