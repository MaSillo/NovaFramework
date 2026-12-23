#if NOVA_TIMELINE_1_7_OR_NEWER
using Nova.Framework.Rendering;
using Nova.Framework.Rendering.Timeline;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace Nova.Framework.Tests
{
    public sealed class VfxTimelineEditModeTests
    {
        [Test]
        public void TimelineTrackAndClipCreatePlayableWithoutLoadingInEditorPreview()
        {
            var track = ScriptableObject.CreateInstance<NovaVfxTimelineTrack>();
            var clip = ScriptableObject.CreateInstance<NovaVfxTimelineClip>();
            var graph = PlayableGraph.Create("Nova VFX Timeline Test");
            try
            {
                clip.AssetKey = "Assets/Nova/Examples/Rendering/Vfx/NovaVfxPulse.prefab";
                clip.PlaybackDuration = 1.25f;
                Assert.That(clip.duration, Is.EqualTo(1.25d));
                var playable = clip.CreatePlayable(graph, null);
                Assert.IsTrue(playable.IsValid());
                var mixer = track.CreateTrackMixer(graph, null, 1);
                Assert.IsTrue(mixer.IsValid());
                Assert.IsFalse(Application.isPlaying);
            }
            finally
            {
                if (graph.IsValid()) graph.Destroy();
                Object.DestroyImmediate(track);
                Object.DestroyImmediate(clip);
            }
        }

        [Test]
        public void TimelineAssetUsesNovaSequenceBindingType()
        {
            var attributes = typeof(NovaVfxTimelineTrack).GetCustomAttributes(typeof(TrackBindingTypeAttribute), false);
            Assert.That(attributes, Has.Length.EqualTo(1));
            Assert.AreEqual(typeof(NovaVfxSequence), ((TrackBindingTypeAttribute)attributes[0]).type);
        }
    }
}
#endif
