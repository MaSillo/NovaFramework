using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Framework.Services;
using UnityEngine;
using UnityEngine.Events;

namespace Nova.Framework.Rendering
{
    /// <summary>Inspector data for one step in NovaVfxSequence.</summary>
    [Serializable]
    public sealed class VfxSequenceCue
    {
        public string AssetKey;
        public Transform Anchor;
        public Vector3 LocalPosition;
        public Vector3 LocalEulerAngles;
        [Min(0f)] public float DelayBefore;
        [Min(0f)] public float Duration;
        public VfxPlayOptions Options = VfxPlayOptions.Default;
    }

    /// <summary>An Inspector and animation-event bridge for an owned, sequential VFX operation.</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Nova/Rendering/VFX Sequence")]
    public sealed class NovaVfxSequence : MonoBehaviour
    {
        [SerializeField] private GameBootstrap _bootstrap;
        [SerializeField] private bool _playOnEnable;
        [SerializeField] private List<VfxSequenceCue> _steps = new List<VfxSequenceCue>();
        [SerializeField] private VfxCreatedEvent _onStepStarted = new VfxCreatedEvent();
        [SerializeField] private UnityEvent _onCompleted = new UnityEvent();
        private IVfxService _service;
        private CancellationTokenSource _pending;
        private VfxOrchestrator _orchestrator;

        public IList<VfxSequenceCue> Steps => _steps;
        public bool IsPlaying => _pending != null;
        public event Action<GameObject> StepStarted;
        public event Action Completed;

        /// <summary>Uses the application's shared, externally ticked service.</summary>
        public void Initialize(IVfxService service)
        {
            Stop();
            _service = service ?? throw new ArgumentNullException(nameof(service));
        }

        private void OnEnable()
        {
            if (_playOnEnable) Play();
        }

        /// <summary>Entry point for UnityEvent or Animator Animation Event.</summary>
        public void Play() => PlayAsync().Forget(error =>
        {
            if (!(error is OperationCanceledException)) Debug.LogException(error, this);
        });

        /// <summary>Starts one code-created cue through this component's normal ownership path.</summary>
        public void PlayCue(VfxSequenceCue cue)
        {
            if (cue == null) throw new ArgumentNullException(nameof(cue));
            PlayCueAsync(cue).Forget(error =>
            {
                if (!(error is OperationCanceledException)) Debug.LogException(error, this);
            });
        }

        public async UniTask PlayAsync(CancellationToken ct = default)
        {
            Stop();
            if (!isActiveAndEnabled) throw new InvalidOperationException("Enable the VFX sequence before playing it.");
            var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _pending = pending;
            VfxOrchestrator orchestrator = null;
            try
            {
                if (_service == null)
                {
                    if (!_bootstrap) _bootstrap = FindObjectOfType<GameBootstrap>();
                    if (!_bootstrap) throw new InvalidOperationException("Assign a GameBootstrap or initialize with a shared VFX service.");
                    while (_bootstrap && !_bootstrap.IsBooted)
                    {
                        pending.Token.ThrowIfCancellationRequested();
                        if (_bootstrap.LastResult != null && !_bootstrap.LastResult.Success)
                            throw new InvalidOperationException("Nova bootstrap failed before VFX sequence initialization.");
                        await UniTask.Yield(PlayerLoopTiming.Update, pending.Token);
                    }
                    if (!_bootstrap) throw new OperationCanceledException("Nova bootstrap was destroyed.");
                    _service = _bootstrap.Services.Resolve<IVfxService>();
                }

                pending.Token.ThrowIfCancellationRequested();
                orchestrator = new VfxOrchestrator(_service);
                _orchestrator = orchestrator;
                await orchestrator.PlaySequenceAsync(CreateSteps(), ct: pending.Token);
                pending.Token.ThrowIfCancellationRequested();
                Completed?.Invoke();
                _onCompleted?.Invoke();
            }
            finally
            {
                if (ReferenceEquals(_pending, pending)) _pending = null;
                if (ReferenceEquals(_orchestrator, orchestrator)) _orchestrator = null;
                orchestrator?.Dispose();
                pending.Dispose();
            }
        }

        private async UniTask PlayCueAsync(VfxSequenceCue cue, CancellationToken ct = default)
        {
            Stop();
            if (!isActiveAndEnabled) throw new InvalidOperationException("Enable the VFX sequence before playing it.");
            var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _pending = pending;
            VfxOrchestrator orchestrator = null;
            try
            {
                if (_service == null)
                {
                    if (!_bootstrap) _bootstrap = FindObjectOfType<GameBootstrap>();
                    if (!_bootstrap) throw new InvalidOperationException("Assign a GameBootstrap or initialize with a shared VFX service.");
                    while (_bootstrap && !_bootstrap.IsBooted)
                    {
                        pending.Token.ThrowIfCancellationRequested();
                        if (_bootstrap.LastResult != null && !_bootstrap.LastResult.Success)
                            throw new InvalidOperationException("Nova bootstrap failed before VFX sequence initialization.");
                        await UniTask.Yield(PlayerLoopTiming.Update, pending.Token);
                    }
                    if (!_bootstrap) throw new OperationCanceledException("Nova bootstrap was destroyed.");
                    _service = _bootstrap.Services.Resolve<IVfxService>();
                }

                pending.Token.ThrowIfCancellationRequested();
                orchestrator = new VfxOrchestrator(_service);
                _orchestrator = orchestrator;
                await orchestrator.PlaySequenceAsync(CreateSteps(new[] { cue }), ct: pending.Token);
                pending.Token.ThrowIfCancellationRequested();
                Completed?.Invoke();
                _onCompleted?.Invoke();
            }
            finally
            {
                if (ReferenceEquals(_pending, pending)) _pending = null;
                if (ReferenceEquals(_orchestrator, orchestrator)) _orchestrator = null;
                orchestrator?.Dispose();
                pending.Dispose();
            }
        }

        private IEnumerable<VfxSequenceStep> CreateSteps()
        {
            return CreateSteps(_steps.ToArray());
        }

        private IEnumerable<VfxSequenceStep> CreateSteps(IEnumerable<VfxSequenceCue> cues)
        {
            foreach (var cue in cues)
            {
                if (cue == null) continue;
                var anchor = cue.Anchor ? cue.Anchor : transform;
                yield return new VfxSequenceStep(
                    new VfxPlayRequest(cue.AssetKey, anchor.TransformPoint(cue.LocalPosition),
                        anchor.rotation * Quaternion.Euler(cue.LocalEulerAngles), anchor, cue.Options, cue.Duration),
                    cue.DelayBefore, handle =>
                    {
                        StepStarted?.Invoke(handle.Instance);
                        _onStepStarted?.Invoke(handle.Instance);
                    });
            }
        }

        public void Stop()
        {
            var pending = _pending;
            _pending = null;
            var orchestrator = _orchestrator;
            _orchestrator = null;
            try { pending?.Cancel(); }
            finally { orchestrator?.Dispose(); }
        }

        private void OnDisable() => Stop();
        private void OnDestroy() => Stop();
    }
}
