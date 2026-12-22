using System;
using System.Collections.Generic;
using Nova.Core.Logging;
using UnityEngine;

namespace Nova.Framework.Services
{
    /// <summary>独立控制音量和静音状态的音频通道。</summary>
    public enum AudioChannel
    {
        /// <summary>背景音乐（单例，切换即替换）。</summary>
        Bgm = 0,

        /// <summary>音效（可并发，带池）。</summary>
        Sfx = 1,

        /// <summary>语音（单例，打断上一条）。</summary>
        Voice = 2,

        /// <summary>UI 点击音（高频，独立音量）。</summary>
        Ui = 3,
    }

    /// <summary>
    /// 音频服务。
    ///
    /// 播放策略
    /// - 背景音乐、音效、语音与 UI 点击音分别设置音量。
    /// - 各通道可独立静音。
    /// - 背景音乐和语音分别使用单个音源，音效支持并发。
    ///
    /// 服务在运行时创建 AudioSource，不依赖 Prefab。
    /// 调用方负责加载 AudioClip 并在播放期间保持资源有效。
    /// </summary>
    public interface IAudioService
    {
        void PlayBgm(AudioClip clip, bool loop = true);
        void StopBgm();

        void PlaySfx(AudioClip clip, float volumeScale = 1f);
        void PlayUi(AudioClip clip);

        void PlayVoice(AudioClip clip);
        void StopVoice();

        void SetVolume(AudioChannel channel, float volume);
        float GetVolume(AudioChannel channel);

        void SetMute(AudioChannel channel, bool mute);
        bool IsMute(AudioChannel channel);

        /// <summary>全部停止（切场景用）。</summary>
        void StopAll();
    }

    public sealed class AudioService : IAudioService, IDisposable
    {
        private readonly Transform _root;
        private readonly Dictionary<AudioChannel, AudioSource> _sources = new Dictionary<AudioChannel, AudioSource>();
        private readonly Dictionary<AudioChannel, float> _volumes = new Dictionary<AudioChannel, float>();
        private readonly Dictionary<AudioChannel, bool> _mutes = new Dictionary<AudioChannel, bool>();

        private readonly List<AudioSource> _sfxPool = new List<AudioSource>();
        private int _sfxCursor;

        /// <summary>音效并发上限。</summary>
        public int SfxPoolSize { get; set; } = 6;

        private bool _disposed;

        public AudioService(Transform parent = null)
        {
            var go = new GameObject("[AudioService]");
            if (parent != null) go.transform.SetParent(parent, false);

            _root = go.transform;

            _volumes[AudioChannel.Bgm] = 0.6f;
            _volumes[AudioChannel.Sfx] = 0.9f;
            _volumes[AudioChannel.Voice] = 1f;
            _volumes[AudioChannel.Ui] = 0.8f;

            _sources[AudioChannel.Bgm] = CreateSource("Bgm", loop: true);
            _sources[AudioChannel.Voice] = CreateSource("Voice", loop: false);
            _sources[AudioChannel.Ui] = CreateSource("Ui", loop: false);
        }

        private AudioSource CreateSource(string name, bool loop)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_root, false);

            var source = go.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = loop;
            source.volume = 0.6f;

            return source;
        }

        // ── 播放 ─────────────────────────────────────────────

        [GameApi("播放背景音乐；同一时间只有一条 BGM，再次调用会替换",
            Stability = ApiStability.Stable)]
        public void PlayBgm(AudioClip clip, bool loop = true)
        {
            if (_disposed || clip == null) return;

            var source = _sources[AudioChannel.Bgm];

            if (source.clip == clip && source.isPlaying) return;

            source.clip = clip;
            source.loop = loop;
            source.volume = Effective(AudioChannel.Bgm);
            source.Play();

            NovaLog.Info(LogChannel.Business, "audio.bgm",
                new[] { new LogField("clip", clip.name), new LogField("loop", loop) });
        }

        public void StopBgm()
        {
            var source = _sources[AudioChannel.Bgm];
            if (source == null) return;

            source.Stop();
            source.clip = null;
        }

        [GameApi("播放一次性音效；从固定大小的池里取播放器，池满时复用最早的",
            Stability = ApiStability.Stable)]
        public void PlaySfx(AudioClip clip, float volumeScale = 1f)
        {
            if (_disposed || clip == null) return;

            var source = RentSfx();
            source.clip = clip;
            source.volume = Effective(AudioChannel.Sfx) * Mathf.Clamp01(volumeScale);
            source.Play();
        }

        public void PlayUi(AudioClip clip)
        {
            if (_disposed || clip == null) return;

            var source = _sources[AudioChannel.Ui];
            source.volume = Effective(AudioChannel.Ui);
            source.PlayOneShot(clip, source.volume);
        }

        public void PlayVoice(AudioClip clip)
        {
            if (_disposed || clip == null) return;

            var source = _sources[AudioChannel.Voice];
            source.Stop();
            source.clip = clip;
            source.volume = Effective(AudioChannel.Voice);
            source.Play();
        }

        public void StopVoice()
        {
            var source = _sources[AudioChannel.Voice];
            if (source == null) return;

            source.Stop();
            source.clip = null;
        }

        private AudioSource RentSfx()
        {
            for (var i = 0; i < _sfxPool.Count; i++)
            {
                var candidate = _sfxPool[(_sfxCursor + i) % _sfxPool.Count];

                if (candidate != null && !candidate.isPlaying)
                {
                    _sfxCursor = (_sfxCursor + i + 1) % _sfxPool.Count;
                    return candidate;
                }
            }

            if (_sfxPool.Count < SfxPoolSize)
            {
                var created = CreateSource($"Sfx{_sfxPool.Count}", loop: false);
                _sfxPool.Add(created);
                return created;
            }

            // 池满：抢占最早的那一条
            var victim = _sfxPool[_sfxCursor];
            _sfxCursor = (_sfxCursor + 1) % _sfxPool.Count;
            return victim;
        }

        // ── 音量与静音 ───────────────────────────────────────

        [GameApi("设置通道音量（0..1）；会被静音开关覆盖",
            Stability = ApiStability.Stable)]
        public void SetVolume(AudioChannel channel, float volume)
        {
            _volumes[channel] = Mathf.Clamp01(volume);
            Apply(channel);
        }

        public float GetVolume(AudioChannel channel) => _volumes.TryGetValue(channel, out var v) ? v : 0f;

        public void SetMute(AudioChannel channel, bool mute)
        {
            _mutes[channel] = mute;
            Apply(channel);
        }

        public bool IsMute(AudioChannel channel) => _mutes.TryGetValue(channel, out var m) && m;

        private float Effective(AudioChannel channel)
        {
            if (IsMute(channel)) return 0f;
            return GetVolume(channel);
        }

        private void Apply(AudioChannel channel)
        {
            if (_sources.TryGetValue(channel, out var source) && source != null)
                source.volume = Effective(channel);

            if (channel == AudioChannel.Sfx)
                foreach (var sfx in _sfxPool)
                    if (sfx != null) sfx.volume = Effective(channel);
        }

        public void StopAll()
        {
            foreach (var source in _sources.Values)
            {
                if (source == null) continue;
                source.Stop();
                source.clip = null;
            }

            foreach (var sfx in _sfxPool)
            {
                if (sfx == null) continue;
                sfx.Stop();
                sfx.clip = null;
            }

            NovaLog.Info(LogChannel.Business, "audio.stop_all");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            StopAll();

            if (_root != null) UnityEngine.Object.Destroy(_root.gameObject);

            _sources.Clear();
            _sfxPool.Clear();
        }
    }
}