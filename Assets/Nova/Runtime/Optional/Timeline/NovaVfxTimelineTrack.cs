#if NOVA_TIMELINE_1_7_OR_NEWER
using System;
using Nova.Framework.Rendering;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace Nova.Framework.Rendering.Timeline
{
    /// <summary>Timeline clip data that starts one NovaVfxSequence cue while the clip is active.</summary>
    [Serializable]
    public sealed class NovaVfxTimelineClip : PlayableAsset, ITimelineClipAsset
    {
        [SerializeField] private string _assetKey;
        [SerializeField] private Transform _anchor;
        [SerializeField] private Vector3 _localPosition;
        [SerializeField] private Vector3 _localEulerAngles;
        [SerializeField] private float _duration = 1f;
        [SerializeField] private VfxPlayOptions _options = VfxPlayOptions.Default;

        public string AssetKey { get => _assetKey; set => _assetKey = value; }
        public Transform Anchor { get => _anchor; set => _anchor = value; }
        public Vector3 LocalPosition { get => _localPosition; set => _localPosition = value; }
        public Vector3 LocalEulerAngles { get => _localEulerAngles; set => _localEulerAngles = value; }
        public float PlaybackDuration { get => _duration; set => _duration = Mathf.Max(0f, value); }
        public VfxPlayOptions Options { get => _options; set => _options = value; }

        public ClipCaps clipCaps => ClipCaps.None;
        public override double duration => _duration > 0f ? _duration : 1d;

        internal VfxSequenceCue ToCue()
        {
            return new VfxSequenceCue
            {
                AssetKey = _assetKey,
                Anchor = _anchor,
                LocalPosition = _localPosition,
                LocalEulerAngles = _localEulerAngles,
                Duration = _duration,
                Options = _options,
            };
        }

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            var playable = ScriptPlayable<NovaVfxTimelineClipBehaviour>.Create(graph);
            playable.GetBehaviour().Asset = this;
            return playable;
        }
    }

    /// <summary>Track bound to the NovaVfxSequence that owns Timeline-triggered playback.</summary>
    [TrackColor(0.15f, 0.65f, 0.95f)]
    [TrackClipType(typeof(NovaVfxTimelineClip))]
    [TrackBindingType(typeof(NovaVfxSequence))]
    public sealed class NovaVfxTimelineTrack : TrackAsset
    {
        public override Playable CreateTrackMixer(PlayableGraph graph, GameObject go, int inputCount)
        {
            return ScriptPlayable<NovaVfxTimelineMixerBehaviour>.Create(graph, inputCount);
        }
    }

    internal sealed class NovaVfxTimelineClipBehaviour : PlayableBehaviour
    {
        internal bool Started { get; private set; }
        internal NovaVfxSequence Sequence { get; private set; }
        internal NovaVfxTimelineClip Clip { get; private set; }
        internal NovaVfxTimelineClip Asset { get; set; }

        internal void Enter(NovaVfxSequence sequence, NovaVfxTimelineClip clip)
        {
            if (Started && ReferenceEquals(Sequence, sequence) && ReferenceEquals(Clip, clip)) return;
            Exit();
            Sequence = sequence;
            Clip = clip;
            Started = sequence && clip && Application.isPlaying;
            if (Started) sequence.PlayCue(clip.ToCue());
        }

        internal void Exit()
        {
            if (Started && Sequence) Sequence.Stop();
            Started = false;
            Sequence = null;
            Clip = null;
        }

        public override void OnGraphStop(Playable playable) => Exit();
        public override void OnBehaviourPause(Playable playable, FrameData info)
        {
            if (info.effectivePlayState != PlayState.Playing) Exit();
        }
    }

    internal sealed class NovaVfxTimelineMixerBehaviour : PlayableBehaviour
    {
        private NovaVfxTimelineClipBehaviour _active;
        private NovaVfxSequence _sequence;
        private int _activeInput = -1;

        public override void ProcessFrame(Playable playable, FrameData info, object playerData)
        {
            var sequence = playerData as NovaVfxSequence;
            if (!Application.isPlaying || !sequence)
            {
                StopActive();
                return;
            }

            var selected = -1;
            var selectedWeight = 0f;
            for (var index = 0; index < playable.GetInputCount(); index++)
            {
                var input = playable.GetInput(index);
                if (!input.IsValid() || input.GetPlayState() != PlayState.Playing) continue;
                var weight = playable.GetInputWeight(index);
                if (weight > selectedWeight)
                {
                    selected = index;
                    selectedWeight = weight;
                }
            }

            if (selected < 0)
            {
                StopActive();
                return;
            }

            var selectedPlayable = playable.GetInput(selected);
            var behaviour = ((ScriptPlayable<NovaVfxTimelineClipBehaviour>)selectedPlayable).GetBehaviour();
            var asset = behaviour?.Asset;
            if (behaviour == null || !asset)
            {
                StopActive();
                return;
            }

            if (info.seekOccurred || info.timeLooped || selected != _activeInput ||
                !ReferenceEquals(_sequence, sequence) || !behaviour.Started)
            {
                StopActive();
                _activeInput = selected;
                _sequence = sequence;
                _active = behaviour;
                behaviour.Enter(sequence, asset);
            }
        }

        public override void OnGraphStop(Playable playable) => StopActive();

        private void StopActive()
        {
            _active?.Exit();
            _active = null;
            _sequence = null;
            _activeInput = -1;
        }
    }
}
#endif
