// Plays short slices out of a long recorded clip (a 30 s take of creaks, a run of monster footfalls) so one
// file yields many different-sounding events.
//
// ClipSlicer.LoadBank loads every clip in a Resources folder. PickStart chooses where a slice begins: when the
// clip's samples can be read (Decompress On Load, the default import) it picks one of the clip's onsets, found
// once per clip by a short-window energy rise, so a slice starts on a hit instead of in a gap; otherwise (a
// compressed or streaming import) it picks a uniformly random offset.
//
// SliceVoice wraps one AudioSource: Play seeks with AudioSource.time, and Tick fades the slice out over its last
// 60 ms and stops it, so slices never end on a click.
using System.Collections.Generic;
using UnityEngine;

namespace Game.Audio
{
    public static class ClipSlicer
    {
        const float Window = 0.01f;          // energy window, seconds
        const float MinGap = 0.15f;          // onsets closer than this are one event
        const float Lead = 0.01f;            // start this long before the onset so the attack is not clipped
        static readonly Dictionary<AudioClip, float[]> Onsets = new Dictionary<AudioClip, float[]>();

        /// <summary>Every AudioClip under Resources/<paramref name="path"/>; empty (never null) when there are none.</summary>
        public static AudioClip[] LoadBank(string path)
        {
            AudioClip[] clips = Resources.LoadAll<AudioClip>(path);
            return clips ?? new AudioClip[0];
        }

        /// <summary>A start time (s) for a slice of <paramref name="length"/> seconds that fits inside the clip.</summary>
        public static float PickStart(AudioClip clip, float length)
        {
            if (clip == null) return 0f;
            float latest = Mathf.Max(0f, clip.length - length);
            float[] onsets = OnsetsOf(clip);
            if (onsets != null && onsets.Length > 0)
            {
                // A few tries for an onset whose slice fits; the last onsets of a clip often do not.
                for (int tries = 0; tries < 6; tries++)
                {
                    float t = onsets[Random.Range(0, onsets.Length)];
                    if (t <= latest) return t;
                }
            }
            return Random.Range(0f, latest);
        }

        /// <summary>Onset times for the clip, or null when its samples cannot be read yet (or ever).</summary>
        static float[] OnsetsOf(AudioClip clip)
        {
            if (Onsets.TryGetValue(clip, out float[] cached)) return cached;
            if (clip.loadType != AudioClipLoadType.DecompressOnLoad) { Onsets[clip] = null; return null; }
            if (clip.loadState != AudioDataLoadState.Loaded)
            {
                if (clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
                return null; // try again next time; do not cache
            }

            float[] result = null;
            int channels = Mathf.Max(1, clip.channels);
            int frames = clip.samples;
            var data = new float[frames * channels];
            if (frames > 0 && clip.GetData(data, 0)) result = Detect(data, channels, clip.frequency);
            Onsets[clip] = result;
            return result;
        }

        static float[] Detect(float[] data, int channels, int rate)
        {
            int win = Mathf.Max(1, Mathf.RoundToInt(Window * rate));
            int frames = data.Length / channels;
            int count = frames / win;
            if (count < 3) return null;
            var energy = new float[count];
            float peak = 0f;
            for (int w = 0; w < count; w++)
            {
                double sum = 0;
                int from = w * win * channels, to = from + win * channels;
                for (int i = from; i < to; i++) sum += data[i] * data[i];
                energy[w] = (float)System.Math.Sqrt(sum / (win * channels));
                if (energy[w] > peak) peak = energy[w];
            }
            if (peak < 1e-4f) return null;

            // An onset: the window is loud (above 15% of the clip's peak RMS) and at least 2x the one before it.
            var list = new List<float>();
            float floor = 0.15f * peak, last = -MinGap;
            for (int w = 1; w < count; w++)
            {
                float t = w * Window;
                if (energy[w] >= floor && energy[w] >= 2f * energy[w - 1] + 1e-5f && t - last >= MinGap)
                {
                    list.Add(Mathf.Max(0f, t - Lead));
                    last = t;
                }
            }
            return list.Count > 0 ? list.ToArray() : null;
        }
    }

    /// <summary>One AudioSource that plays a slice of a clip and fades it out at the slice end.</summary>
    public sealed class SliceVoice
    {
        const float FadeSeconds = 0.06f;

        public AudioSource Source { get; }
        float _endAt, _volume;
        bool _active;

        public SliceVoice(AudioSource source) { Source = source; }

        public bool Busy => _active && Source.isPlaying;

        /// <summary>Plays <paramref name="length"/> seconds (of clip time) from <paramref name="start"/>.</summary>
        public void Play(AudioClip clip, float start, float length, float volume, float pitch)
        {
            if (clip == null) return;
            Source.Stop();
            Source.clip = clip;
            Source.pitch = pitch;
            Source.volume = volume;
            Source.time = Mathf.Clamp(start, 0f, Mathf.Max(0f, clip.length - 0.01f));
            Source.Play();
            _volume = volume;
            _endAt = Time.time + length / Mathf.Max(0.01f, Mathf.Abs(pitch));
            _active = true;
        }

        /// <summary>Call every frame: fades the last 60 ms and stops at the slice end.</summary>
        public void Tick()
        {
            if (!_active) return;
            float left = _endAt - Time.time;
            if (left <= 0f || !Source.isPlaying) { Source.Stop(); _active = false; return; }
            Source.volume = _volume * Mathf.Clamp01(left / FadeSeconds);
        }
    }
}
