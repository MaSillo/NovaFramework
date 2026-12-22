using System;
using System.Runtime.InteropServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Scripting;

namespace Nova.Framework.Assets
{
    /// <summary>Flushes persistentDataPath writes from WebGL's in-memory FS to IndexedDB.</summary>
    internal sealed class WebGlPersistentStorageSync : MonoBehaviour
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern void NovaSyncPersistentData(string gameObjectName, string callbackName);
#endif

        private static WebGlPersistentStorageSync _instance;
        private UniTaskCompletionSource _pending;

        /// <summary>
        /// Request a browser-side IndexedDB commit after a synchronous save API returns.
        /// The caller does not block the Unity main thread. Critical UI can await
        /// the exact same commit before reporting success.
        /// </summary>
        public static void RequestFlush()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            var instance = GetInstance();
            var commit = new UniTaskCompletionSource();
            instance._lastSave = commit.Task;
            CommitAsync(commit).Forget();
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private UniTask _lastSave;

        private static async UniTask CommitAsync(UniTaskCompletionSource commit)
        {
            try
            {
                await FlushAsync(CancellationToken.None);
                commit.TrySetResult();
            }
            catch (Exception error)
            {
                Debug.LogError("[Nova] WebGL persistent data sync failed: " + error);
                commit.TrySetException(error);
            }
        }
#endif

        public static UniTask WaitForSaveAsync()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (_instance != null) return _instance._lastSave;
#endif
            return UniTask.CompletedTask;
        }

        public static async UniTask FlushAsync(CancellationToken ct)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            ct.ThrowIfCancellationRequested();
            var instance = GetInstance();
            while (instance._pending != null)
            {
                try { await instance._pending.Task; }
                catch (Exception) { /* The preceding caller owns its failure. Retry this write. */ }
                ct.ThrowIfCancellationRequested();
            }

            var completion = new UniTaskCompletionSource();
            instance._pending = completion;
            try
            {
                NovaSyncPersistentData(instance.gameObject.name, nameof(OnSyncCompleted));
                // IDBFS sync cannot be cancelled once handed to the browser. Keep the
                // serialization gate until its callback arrives, even if the caller's
                // token is cancelled while the write is being flushed.
                await completion.Task;
            }
            finally
            {
                if (ReferenceEquals(instance._pending, completion))
                    instance._pending = null;
            }
#else
            await UniTask.CompletedTask;
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private static WebGlPersistentStorageSync GetInstance()
        {
            if (_instance != null) return _instance;

            var gameObject = new GameObject("NovaWebGlPersistentStorageSync");
            DontDestroyOnLoad(gameObject);
            _instance = gameObject.AddComponent<WebGlPersistentStorageSync>();
            return _instance;
        }

        [Preserve]
        public void OnSyncCompleted(string error)
        {
            var completion = _pending;
            if (completion == null) return;
            _pending = null;

            if (string.IsNullOrEmpty(error)) completion.TrySetResult();
            else completion.TrySetException(new InvalidOperationException("WebGL IndexedDB sync failed: " + error));
        }
#endif
    }
}
