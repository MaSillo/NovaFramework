#if NOVA_TIMELINE_1_7_OR_NEWER
using System;
using System.Collections;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Framework.Assets;
using Nova.Framework.Rendering;
using Nova.Framework.Rendering.Timeline;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.TestTools;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class VfxTimelinePlayModeTests
    {
        private GameObject _prefab;
        private GameObject _owner;
        private TimelineAsset _timeline;
        private AssetService _assets;
        private VfxService _vfx;

        private static string DescribePlayable(Playable playable, int depth)
        {
            if (!playable.IsValid()) return "invalid";
            var value = $"{playable.GetPlayableType().Name}[{playable.GetPlayState()},w={playable.GetOutputCount()}x{playable.GetInputCount()}]";
            if (depth <= 0) return value;
            for (var index = 0; index < playable.GetInputCount(); index++)
                value += $"({playable.GetInputWeight(index)}:{DescribePlayable(playable.GetInput(index), depth - 1)})";
            return value;
        }

        private sealed class Provider : IRevisionedAssetProvider
        {
            private readonly GameObject _prefab;
            internal int Loads;
            internal int Releases;

            internal Provider(GameObject prefab) => _prefab = prefab;
            public string GetRevision(string key) => "timeline-playmode-v1";

            public UniTask<AssetProviderLease> LoadLeaseAsync(string key, Type assetType, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if (assetType != typeof(GameObject))
                    throw new InvalidOperationException($"Unexpected VFX asset type '{assetType}'.");
                Loads++;
                return UniTask.FromResult(new AssetProviderLease(_prefab, GetRevision(key), () => Releases++));
            }

            public UniTask<Object> LoadAsync(string key, Type assetType, CancellationToken ct)
                => throw new NotSupportedException("The revisioned lease path is expected in this test.");

            public void Unload(string key) { }
        }

        [UnityTest]
        public IEnumerator TimelineClipStartsVfxAndReleasesItWhenTheClipEnds()
        {
            _prefab = new GameObject("Timeline Test VFX Prefab");
            _prefab.SetActive(false);
            var particle = _prefab.AddComponent<ParticleSystem>();
            var main = particle.main;
            main.playOnAwake = false;

            var provider = new Provider(_prefab);
            _assets = new AssetService(provider, policy: AssetCachePolicy.Immediate());
            _vfx = new VfxService(_assets);
            _owner = new GameObject("Timeline Test Owner");
            var sequence = _owner.AddComponent<NovaVfxSequence>();
            sequence.Initialize(_vfx);

            _timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            _timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
            _timeline.fixedDuration = 1d;
            var track = _timeline.CreateTrack<NovaVfxTimelineTrack>(null, "VFX");
            var clip = track.CreateClip<NovaVfxTimelineClip>();
            var clipAsset = (NovaVfxTimelineClip)clip.asset;
            clipAsset.AssetKey = "FX/Timeline/Test.prefab";
            clipAsset.PlaybackDuration = 10f;
            clip.duration = 0.5d;

            var director = _owner.AddComponent<PlayableDirector>();
            director.playableAsset = _timeline;
            director.timeUpdateMode = DirectorUpdateMode.Manual;
            director.RebuildGraph();
            director.SetGenericBinding(track, sequence);

            var stepStarted = 0;
            sequence.StepStarted += _ => stepStarted++;

            director.Play();
            director.time = 0.1d;
            director.Evaluate();
            yield return null;

            var graph = director.playableGraph;
            var rootState = graph.IsValid() && graph.GetRootPlayableCount() > 0
                ? graph.GetRootPlayable(0).GetPlayState().ToString()
                : "no-root";
            var timelineClipInfo = $"timelineClips={track.GetClips().Count()}, " +
                $"clipStart={clip.start}, clipDuration={clip.duration}, timelineDuration={_timeline.duration}";
            var trackPlayable = graph.IsValid() && graph.GetOutputCount() > 0
                ? graph.GetOutput(0).GetSourcePlayable()
                : Playable.Null;
            var trackInfo = trackPlayable.IsValid()
                ? $"playableTree={DescribePlayable(trackPlayable, 3)}, " +
                  $"outputUserData={graph.GetOutput(0).GetUserData()?.GetType().FullName ?? "null"}"
                : "no-track-playable";
            Assert.AreEqual(1, provider.Loads,
                $"Entering the clip should request its VFX asset once. graphValid={graph.IsValid()}, " +
                $"outputs={(graph.IsValid() ? graph.GetOutputCount() : -1)}, roots={(graph.IsValid() ? graph.GetRootPlayableCount() : -1)}, " +
                $"state={rootState}, time={director.time}, bindingMatches={ReferenceEquals(director.GetGenericBinding(track), sequence)}, " +
                $"playing={Application.isPlaying}, {timelineClipInfo}, {trackInfo}");
            Assert.AreEqual(1, stepStarted, "Entering the clip should start one VFX cue.");
            Assert.AreEqual(1, _vfx.ActiveCount, "The cue should stay alive while the Timeline clip is active.");
            Assert.IsTrue(sequence.IsPlaying);

            director.time = 0.75d;
            director.Evaluate();
            yield return null;

            Assert.AreEqual(0, _vfx.ActiveCount, "Leaving the clip should return its VFX handle.");
            Assert.IsFalse(sequence.IsPlaying, "Leaving the clip should cancel the sequence cue.");
            Assert.AreEqual(1, provider.Loads, "Timeline playback should not reload the same active cue.");

            _vfx.Trim();
            Assert.AreEqual(provider.Loads, provider.Releases,
                "Leaving the clip should release its VFX asset lease.");
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_owner)
            {
                var director = _owner.GetComponent<PlayableDirector>();
                if (director) director.Stop();
                var sequence = _owner.GetComponent<NovaVfxSequence>();
                if (sequence) sequence.Stop();
                Object.Destroy(_owner);
            }
            _vfx?.Dispose();
            _assets?.Dispose();
            if (_timeline) Object.Destroy(_timeline);
            if (_prefab) Object.Destroy(_prefab);
            yield return null;
            _owner = null;
            _timeline = null;
            _prefab = null;
            _vfx = null;
            _assets = null;
        }
    }
}
#endif

