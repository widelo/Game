// The creeper's two sounds, synthesized at runtime the same way Game.Audio.ProceduralClips does it (fixed-seed
// xorshift noise, a band-pass biquad, AudioClip.Create), kept here so Game.Audio is untouched. The creeper is
// otherwise silent: no footsteps, no breathing.
//   Hiss: 1.2 s of band-passed noise whose centre sweeps 1.2 -> 6 kHz while it swells, ending in a hard edge.
//   Boom: 1.8 s: a 70 -> 28 Hz sine thump, a low-passed noise body and a short bright crack at the front.
using System;
using UnityEngine;

namespace Game.Creeper
{
    public static class CreeperAudio
    {
        public const int SampleRate = 44100;
        public const float HissSeconds = 1.2f;
        public const float BoomSeconds = 1.8f;

        static AudioClip s_hiss, s_boom;

        /// <summary>Rising warning hiss, exactly <see cref="HissSeconds"/> long, mono.</summary>
        public static AudioClip Hiss() => s_hiss != null ? s_hiss : (s_hiss = SynthHiss());

        /// <summary>Detonation boom, mono.</summary>
        public static AudioClip Boom() => s_boom != null ? s_boom : (s_boom = SynthBoom());

        static AudioClip SynthHiss()
        {
            var rng = new Rng(4620);
            int n = Samples(HissSeconds);
            var d = new float[n];
            var bp = new Biquad();
            var bp2 = new Biquad();
            for (int i = 0; i < n; i++)
            {
                float u = i / (float)n, t = i / (float)SampleRate;
                float hz = 1200f * Mathf.Pow(5f, u); // 1.2 kHz -> 6 kHz
                if ((i & 31) == 0) { bp.SetBandPass(hz, 1.4f); bp2.SetBandPass(hz * 0.5f, 2.5f); }
                float w = rng.NextSigned();
                float flutter = 1f + 0.25f * Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(7f, 19f, u) * t);
                float swell = Mathf.Lerp(0.25f, 1f, u * u) * flutter;
                float attack = Mathf.Clamp01(u / 0.06f);
                float tail = u > 0.97f ? (1f - u) / 0.03f : 1f;
                d[i] = (float)Math.Tanh(2.2f * (bp.Process(w) + 0.5f * bp2.Process(w))) * swell * attack * tail;
            }
            Normalize(d, 0.95f);
            return Make("CreeperHiss", d);
        }

        static AudioClip SynthBoom()
        {
            var rng = new Rng(4621);
            int n = Samples(BoomSeconds);
            var d = new float[n];
            double phase = 0;
            float lp1 = 0f, lp2 = 0f, a = OnePoleCoeff(180f);
            var crackBp = new Biquad();
            crackBp.SetBandPass(2500f, 0.8f);
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)SampleRate;
                float hz = Mathf.Lerp(28f, 70f, Mathf.Exp(-t / 0.18f));
                phase += hz / SampleRate;
                float thump = Mathf.Sin(2f * Mathf.PI * (float)(phase - Math.Floor(phase))) * Mathf.Exp(-t / 0.45f);
                float w = rng.NextSigned();
                lp1 += a * (w - lp1);
                lp2 += a * (lp1 - lp2);
                float body = lp2 * 9f * Mathf.Exp(-t / 0.6f);
                float crack = crackBp.Process(w) * Mathf.Exp(-t / 0.03f) * 1.5f;
                float attack = Mathf.Clamp01(t / 0.002f);
                float tail = i >= n - 2000 ? (n - 1 - i) / 2000f : 1f;
                d[i] = (float)Math.Tanh(1.8f * (thump + body + crack)) * attack * tail;
            }
            Normalize(d, 0.95f);
            return Make("CreeperBoom", d);
        }

        // ---------------------------------------------------------------- helpers (as in ProceduralClips)

        static int Samples(float seconds) => Mathf.Max(1, Mathf.RoundToInt(seconds * SampleRate));

        static AudioClip Make(string name, float[] data)
        {
            var clip = AudioClip.Create("proc_" + name, data.Length, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        static float OnePoleCoeff(float cutoffHz) => 1f - Mathf.Exp(-2f * Mathf.PI * cutoffHz / SampleRate);

        static void Normalize(float[] d, float peak)
        {
            float max = 0f;
            for (int i = 0; i < d.Length; i++) { float v = Math.Abs(d[i]); if (v > max) max = v; }
            if (max < 1e-6f) return;
            float g = peak / max;
            for (int i = 0; i < d.Length; i++) d[i] *= g;
        }

        struct Rng
        {
            uint _s;
            public Rng(int seed) { _s = (uint)seed * 2654435761u + 1u; if (_s == 0) _s = 1; }
            uint NextU() { _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5; return _s; }
            public float NextSigned() => (NextU() >> 8) * (2f / 16777216f) - 1f;
        }

        sealed class Biquad
        {
            float _b0, _b2, _a1, _a2, _x1, _x2, _y1, _y2;
            public void SetBandPass(float hz, float q)
            {
                float w = 2f * Mathf.PI * Mathf.Clamp(hz, 20f, SampleRate * 0.45f) / SampleRate;
                float alpha = Mathf.Sin(w) / (2f * q);
                float a0 = 1f + alpha;
                _b0 = alpha / a0; _b2 = -alpha / a0;
                _a1 = -2f * Mathf.Cos(w) / a0; _a2 = (1f - alpha) / a0;
            }
            public float Process(float x)
            {
                float y = _b0 * x + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
                _x2 = _x1; _x1 = x; _y2 = _y1; _y1 = y;
                return y;
            }
        }
    }
}
