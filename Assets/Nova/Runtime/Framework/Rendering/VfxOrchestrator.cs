using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Contracts;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>One VFX request used by the orchestration helpers.</summary>
    public readonly struct VfxPlayRequest
    {
        public readonly string AssetKey;
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;
        public readonly Transform Parent;
        public readonly VfxPlayOptions Options;
        /// <summary>Optional maximum playback time, passed to the shared service as a timeout.</summary>
        public readonly float Duration;

        public VfxPlayRequest(string assetKey, Vector3 position, Quaternion rotation,
            Transform parent = null, VfxPlayOptions options = default, float duration = 0f)
        {
            if (string.IsNullOrWhiteSpace(assetKey)) throw new ArgumentException("VFX asset key is empty.", nameof(assetKey));
            ValidateDuration(duration);
            AssetKey = assetKey;
            Position = position;
            Rotation = rotation;
            Parent = parent;
            Options = options;
            Duration = duration;
        }

        internal static void ValidateDuration(float duration)
        {
            if (duration < 0f || float.IsNaN(duration) || float.IsInfinity(duration))
                throw new ArgumentOutOfRangeException(nameof(duration));
        }

        public static VfxPlayRequest At(string assetKey, Transform parent, VfxPlayOptions options = default,
            float duration = 0f)
        {
            if (!parent) throw new ArgumentNullException(nameof(parent));
            return new VfxPlayRequest(assetKey, parent.position, parent.rotation, parent, options, duration);
        }
    }

    /// <summary>A timed or naturally-completing VFX step in a sequence.</summary>
    public sealed class VfxSequenceStep
    {
        public VfxPlayRequest Request { get; }
        public float DelayBefore { get; }
        public float Duration => Request.Duration;
        public Action<VfxHandle> OnStarted { get; }
        public Action<VfxHandle> OnCompleted { get; }

        public VfxSequenceStep(VfxPlayRequest request, float delayBefore = 0f,
            Action<VfxHandle> onStarted = null, Action<VfxHandle> onCompleted = null)
        {
            if (delayBefore < 0f || float.IsNaN(delayBefore) || float.IsInfinity(delayBefore))
                throw new ArgumentOutOfRangeException(nameof(delayBefore));
            Request = request;
            DelayBefore = delayBefore;
            OnStarted = onStarted;
            OnCompleted = onCompleted;
        }
    }

    /// <summary>
    /// Lightweight VFX choreography built on the existing IVfxService and VfxHandle lifecycle.
    /// It owns only the handles it starts and never introduces another resource-loading path.
    /// </summary>
    public sealed class VfxOrchestrator : IDisposable
    {
        private readonly IVfxService _service;
        private CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly HashSet<VfxHandle> _active = new HashSet<VfxHandle>();
        private bool _disposed;

        private sealed class Registration : IDisposable
        {
            private HashSet<VfxHandle> _handles;
            private readonly VfxHandle _handle;

            internal Registration(HashSet<VfxHandle> handles, VfxHandle handle)
            {
                _handles = handles;
                _handle = handle;
            }

            public void Dispose()
            {
                _handles?.Remove(_handle);
                _handles = null;
            }
        }

        public VfxOrchestrator(IVfxService service)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
        }

        public int ActiveCount => _active.Count;

        [GameApi("延迟播放一个特效，返回句柄由调用方负责销毁", Stability = ApiStability.Stable)]
        public async UniTask<VfxHandle> PlayDelayedAsync(VfxPlayRequest request, float delay,
            Action<VfxHandle> onStarted = null, CancellationToken ct = default)
        {
            ValidateDelay(delay);
            using (var linked = CreateLinked(ct))
            {
                if (delay > 0f)
                    await UniTask.Delay(TimeSpan.FromSeconds(delay), cancellationToken: linked.Token);
                var handle = await PlayAsync(request, linked.Token);
                try
                {
                    onStarted?.Invoke(handle);
                    linked.Token.ThrowIfCancellationRequested();
                    return handle;
                }
                catch { Release(handle); throw; }
            }
        }

        [GameApi("并行播放多个特效，可选等待完成后自动释放句柄", Stability = ApiStability.Stable)]
        public async UniTask<VfxHandle[]> PlayParallelAsync(IEnumerable<VfxPlayRequest> requests,
            bool autoDispose = false, CancellationToken ct = default)
        {
            if (requests == null) throw new ArgumentNullException(nameof(requests));
            ThrowIfDisposed();
            var list = requests.ToArray();
            if (list.Length == 0) return Array.Empty<VfxHandle>();
            using (var linked = CreateLinked(ct))
            {
                var handles = new VfxHandle[list.Length];
                try
                {
                    var tasks = new UniTask[list.Length];
                    for (var index = 0; index < list.Length; index++)
                        tasks[index] = PlayIntoAsync(list[index], handles, index, linked.Token);
                    await UniTask.WhenAll(tasks);
                    linked.Token.ThrowIfCancellationRequested();
                    if (autoDispose)
                        await UniTask.WhenAll(handles.Select(handle => WaitForCompletionAsync(handle, linked.Token)));
                    return handles;
                }
                catch
                {
                    // Other loads may still be pending when WhenAll reports the first failure.
                    // Cancel them before releasing started handles. PlayAsync disposes late results.
                    linked.Cancel();
                    foreach (var handle in handles) Release(handle);
                    throw;
                }
                finally
                {
                    if (autoDispose)
                        foreach (var handle in handles) Release(handle);
                }
            }
        }

        [GameApi("按步骤串行播放特效，支持每步延迟、完成回调和自动释放", Stability = ApiStability.Stable)]
        public async UniTask PlaySequenceAsync(IEnumerable<VfxSequenceStep> steps,
            Action<Exception> onFailed = null, CancellationToken ct = default)
        {
            if (steps == null) throw new ArgumentNullException(nameof(steps));
            try
            {
                using (var linked = CreateLinked(ct))
                {
                    foreach (var step in steps)
                    {
                        linked.Token.ThrowIfCancellationRequested();
                        if (step == null) continue;
                        if (step.DelayBefore > 0f)
                            await UniTask.Delay(TimeSpan.FromSeconds(step.DelayBefore), cancellationToken: linked.Token);
                        var handle = await PlayAsync(step.Request, linked.Token);
                        try
                        {
                            step.OnStarted?.Invoke(handle);
                            await WaitForCompletionAsync(handle, linked.Token);
                            linked.Token.ThrowIfCancellationRequested();
                            step.OnCompleted?.Invoke(handle);
                        }
                        finally { Release(handle); }
                    }
                }
            }
            catch (Exception exception)
            {
                if (!(exception is OperationCanceledException)) onFailed?.Invoke(exception);
                throw;
            }
        }

        [GameApi("取消当前编排器的待播放任务并停止其全部特效；随后可以重新播放", Stability = ApiStability.Stable)]
        public void StopAll()
        {
            if (_lifetime == null) return;
            var lifetime = _lifetime;
            _lifetime = _disposed ? null : new CancellationTokenSource();
            try { lifetime.Cancel(); }
            finally
            {
                lifetime.Dispose();
                foreach (var handle in _active.ToArray()) Release(handle);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            StopAll();
        }

        private async UniTask<VfxHandle> PlayAsync(VfxPlayRequest request, CancellationToken ct)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(request.AssetKey))
                throw new ArgumentException("VFX asset key is empty.", nameof(request));
            VfxPlayRequest.ValidateDuration(request.Duration);
            ct.ThrowIfCancellationRequested();
            var options = request.Options;
            if (request.Duration > 0f)
                options.Timeout = options.Timeout > 0f ? Mathf.Min(options.Timeout, request.Duration) : request.Duration;
            var handle = await _service.PlayAsync(request.AssetKey, request.Position, request.Rotation,
                request.Parent, options, ct);
            if (handle == null) throw new InvalidOperationException("The VFX service returned a null playback handle.");
            if (ct.IsCancellationRequested || _disposed)
            {
                handle.Dispose();
                ct.ThrowIfCancellationRequested();
                throw new ObjectDisposedException(nameof(VfxOrchestrator));
            }
            _active.Add(handle);
            handle.Own(new Registration(_active, handle));
            return handle;
        }

        private async UniTask PlayIntoAsync(VfxPlayRequest request, VfxHandle[] handles, int index, CancellationToken ct)
        {
            handles[index] = await PlayAsync(request, ct);
        }

        private async UniTask WaitForCompletionAsync(VfxHandle handle, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            while (handle != null && handle.IsPlaying)
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
        }

        private void Release(VfxHandle handle)
        {
            if (handle == null) return;
            _active.Remove(handle);
            handle.Dispose();
        }

        private CancellationTokenSource CreateLinked(CancellationToken ct)
        {
            ThrowIfDisposed();
            return ct.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VfxOrchestrator));
        }

        private static void ValidateDelay(float delay)
        {
            if (delay < 0f || float.IsNaN(delay) || float.IsInfinity(delay))
                throw new ArgumentOutOfRangeException(nameof(delay));
        }
    }
}
