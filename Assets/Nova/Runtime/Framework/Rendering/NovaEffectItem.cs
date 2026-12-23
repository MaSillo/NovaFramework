using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Framework.Services;
using UnityEngine;
using UnityEngine.Events;

namespace Nova.Framework.Rendering
{
    [Serializable]
    public sealed class VfxCreatedEvent : UnityEvent<GameObject> { }

    /// <summary>Scene or UI anchor for one effect. The bootstrap owns the shared VFX service and its Tick.</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Nova/Rendering/Effect Item")]
    public sealed class NovaEffectItem : MonoBehaviour
    {
        [SerializeField] private GameBootstrap _bootstrap;
        [SerializeField] private string _assetKey;
        [SerializeField] private bool _playOnEnable;
        [SerializeField] private Transform _parent;
        [SerializeField] private Vector3 _localPosition;
        [SerializeField] private Vector3 _localEulerAngles;
        [SerializeField] private VfxPlayOptions _options = VfxPlayOptions.Default;
        [SerializeField] private VfxCreatedEvent _onCreated = new();
        private IVfxService _service;
        private CancellationTokenSource _pending;
        private int _request;

        public string AssetKey { get => _assetKey; set => _assetKey = value; }
        public VfxPlayOptions Options { get => _options; set => _options = value; }
        public VfxHandle Current { get; private set; }
        public bool IsPlaying => Current != null && Current.IsPlaying;
        public event Action<GameObject> Created;

        /// <summary>Injects a shared service for applications that do not use GameBootstrap.</summary>
        public void Initialize(IVfxService service)
        {
            Stop();
            _service = service ?? throw new ArgumentNullException(nameof(service));
        }

        private void OnEnable()
        {
            if (_playOnEnable) PlayAsync().Forget(error =>
            {
                if (!(error is OperationCanceledException)) Debug.LogException(error, this);
            });
        }

        public async UniTask<VfxHandle> PlayAsync(CancellationToken ct = default)
        {
            Stop();
            if (!isActiveAndEnabled) throw new InvalidOperationException("Enable the effect anchor before playing it.");
            if (string.IsNullOrWhiteSpace(_assetKey)) throw new InvalidOperationException("Effect asset key is empty.");
            var request = _request;
            var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _pending = pending;
            try
            {
                if (_service == null)
                {
                    if (!_bootstrap) _bootstrap = FindObjectOfType<GameBootstrap>();
                    if (!_bootstrap) throw new InvalidOperationException("Assign a GameBootstrap or call Initialize with a shared VFX service.");
                    while (_bootstrap && !_bootstrap.IsBooted)
                    {
                        pending.Token.ThrowIfCancellationRequested();
                        if (_bootstrap.LastResult != null && !_bootstrap.LastResult.Success)
                            throw new InvalidOperationException("Nova bootstrap failed before effect initialization.");
                        await UniTask.Yield(PlayerLoopTiming.Update, pending.Token);
                    }
                    if (!_bootstrap) throw new OperationCanceledException("Nova bootstrap was destroyed.");
                    _service = _bootstrap.Services.Resolve<IVfxService>();
                }
                var parent = _parent ? _parent : transform;
                var handle = await _service.PlayAsync(_assetKey, parent.TransformPoint(_localPosition),
                    parent.rotation * Quaternion.Euler(_localEulerAngles), parent, _options, pending.Token);
                if (_request != request || !this || !isActiveAndEnabled || pending.IsCancellationRequested)
                {
                    handle.Dispose();
                    throw new OperationCanceledException(pending.Token);
                }
                Current = handle;
                Created?.Invoke(handle.Instance);
                _onCreated?.Invoke(handle.Instance);
                return handle;
            }
            finally
            {
                if (ReferenceEquals(_pending, pending)) _pending = null;
                pending.Dispose();
            }
        }

        public bool Replay() => Current != null && Current.Replay();
        public bool SetRenderOrder(int order) => Current != null && Current.SetSortingOrder(order);
        public bool SetEffectActive(bool active) => Current != null && Current.SetEffectActive(active);
        /// <summary>Sets the effect parent while preserving its current world pose.</summary>
        public bool SetParent(Transform parent, bool worldPositionStays = true) =>
            Current != null && Current.SetParent(parent, worldPositionStays);
        /// <summary>Sets the effect local position.</summary>
        public bool SetLocalPos(Vector3 position) => Current != null && Current.SetLocalPosition(position);
        public bool SetLocalPosition(Vector3 position) => SetLocalPos(position);
        public bool SetLocalRotation(Quaternion rotation) => Current != null && Current.SetLocalRotation(rotation);
        public bool SetEffectPlaySpeed(float speed) => Current != null && Current.SetPlaybackSpeed(speed);
        public bool SetPlaybackSpeed(float speed) => SetEffectPlaySpeed(speed);
        public bool SetMaskInteraction(SpriteMaskInteraction interaction) =>
            Current != null && Current.SetParticleMaskInteraction(interaction);
        public bool SetParticleMaskInteraction(SpriteMaskInteraction interaction) => SetMaskInteraction(interaction);
        public bool ResetScale() => Current != null && Current.ResetScale();
        public bool SetLocalScale(Vector3 scale) => Current != null && Current.SetLocalScale(scale);
        public bool SetTransformScale(Vector3 scale) => Current != null && Current.SetTransformScale(scale);
        public bool DisablePlayOnAwake() => Current != null && Current.DisablePlayOnAwake();

        public void Stop()
        {
            _request++;
            var pending = _pending;
            _pending = null;
            pending?.Cancel();
            var current = Current;
            Current = null;
            current?.Dispose();
        }

        private void OnDisable() => Stop();
        private void OnDestroy() => Stop();
    }
}
