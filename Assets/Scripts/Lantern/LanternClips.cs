// The lantern's own synthesized sounds (kept out of Game.Audio). Deterministic: fixed-seed noise, cached.
using UnityEngine;

namespace Game.Lantern
{
    public static class LanternClips
    {
        public const int SampleRate = 44100;
        static AudioClip _glug;

        /// <summary>~0.55 s "glug": three liquid bubbles (resonant upward chirps) over a low slosh.</summary>
        public static AudioClip Glug()
        {
            if (_glug != null) return _glug;
            int n = Mathf.RoundToInt(0.55f * SampleRate);
            var d = new float[n];
            uint state = 0x9E3779B9u;
            float lp = 0f;

            // Slosh: low-passed noise with a soft swell.
            for (int i = 0; i < n; i++)
            {
                state ^= state << 13; state ^= state >> 17; state ^= state << 5;
                float white = (state / (float)uint.MaxValue) * 2f - 1f;
                lp += (white - lp) * 0.04f;
                float t = i / (float)SampleRate;
                float env = Mathf.Sin(Mathf.PI * Mathf.Clamp01(t / 0.5f));
                d[i] += lp * env * 1.6f;
            }

            // Bubbles: a bubble's pitch rises as it detaches; sine chirp with a fast decay.
            float[] start = { 0.03f, 0.17f, 0.31f };
            float[] f0 = { 170f, 210f, 150f };
            for (int k = 0; k < start.Length; k++)
            {
                int s0 = Mathf.RoundToInt(start[k] * SampleRate);
                float phase = 0f;
                for (int i = s0; i < n; i++)
                {
                    float t = (i - s0) / (float)SampleRate;
                    if (t > 0.16f) break;
                    float hz = f0[k] * (1f + 2.2f * t / 0.16f);
                    phase += 2f * Mathf.PI * hz / SampleRate;
                    float env = Mathf.Min(1f, t / 0.005f) * Mathf.Exp(-t / 0.045f);
                    d[i] += Mathf.Sin(phase) * env;
                }
            }

            float peak = 1e-6f;
            for (int i = 0; i < n; i++) peak = Mathf.Max(peak, Mathf.Abs(d[i]));
            for (int i = 0; i < n; i++) d[i] *= 0.7f / peak;

            _glug = AudioClip.Create("LanternGlug", n, 1, SampleRate, false);
            _glug.SetData(d, 0);
            _glug.hideFlags = HideFlags.DontSave;
            return _glug;
        }
    }
}
