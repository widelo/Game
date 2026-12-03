// The jumpscare stinger: a 1.2 s synthesized scream built with AudioClip.Create, like Game.Audio.ProceduralClips
// (kept separate so the two can change independently). Deterministic: one fixed-seed xorshift drives every
// random part, so the clip is identical on every run. Built on first request, then cached.
//
// Layers, all starting at t = 0:
//   screech  three detuned voices (two band-limited saws and one FM) sweeping 700 Hz -> 2.2 kHz in 0.2 s, with
//            fast vibrato and a gliding random pitch jitter so it sounds torn rather than synthetic
//   rasp     band-passed noise riding the screech pitch (the throat)
//   burst    bright high-passed noise over the first ~50 ms (the hit)
//   boom     a 45 Hz sine impact with a short pitch drop, ~0.3 s decay
// The mix is tanh soft-saturated (louder for the same peak) and normalized to a 0.98 peak: loud on purpose,
// never past full scale.
using System;
using UnityEngine;

namespace Game.Jumpscare
{
    public static class JumpscareSound
    {
        public const int SampleRate = 44100;
        public const float Seconds = 1.2f;
        public const float Peak = 0.98f;
        const int Seed = 666;
        const float AttackSeconds = 0.004f, ReleaseSeconds = 0.35f;

        static AudioClip _scream;

        /// <summary>The scream clip (mono, 44.1 kHz). Synthesized on the first call, then cached.</summary>
        public static AudioClip Scream()
        {
            if (_scream != null) return _scream;
            float[] data = Synthesize();
            _scream = AudioClip.Create("proc_JumpscareScream", data.Length, 1, SampleRate, false);
            _scream.SetData(data, 0);
            _scream.hideFlags = HideFlags.DontSave;
            return _scream;
        }

        /// <summary>The raw mono samples. A pure function of the fixed seed.</summary>
        public static float[] Synthesize()
        {
            int n = Mathf.RoundToInt(Seconds * SampleRate);
            var d = new float[n];
            var rng = new Rng(Seed);
            var throat = new Biquad();

            // Two saws a few cents apart beat against each other; the FM voice adds the metallic edge.
            float[] detune = { 1f, 1.0093f, 0.9897f };
            float[] gain = { 0.42f, 0.36f, 0.34f };
            double[] phase = { 0.0, 0.31, 0.67 };
            double modPhase = 0.0, boomPhase = 0.0;
            float jitter = 0f, jitterTarget = 0f;
            int jitterHold = 0;
            float hp = 0f, prevWhite = 0f;

            for (int i = 0; i < n; i++)
            {
                float t = i / (float)SampleRate;

                // Pitch: ease-out sweep to the top in 0.2 s, then a slow sag over the tail.
                float u = Mathf.Clamp01(t / 0.2f);
                u = 1f - (1f - u) * (1f - u);
                float hz = 700f * Mathf.Pow(2200f / 700f, u);
                hz *= 1f - 0.14f * Mathf.Clamp01((t - 0.55f) / 0.65f);
                if (--jitterHold <= 0)
                {
                    jitterTarget = rng.NextSigned() * 0.035f;
                    jitterHold = 300 + (int)(rng.Next01() * 200f);
                }
                jitter += (jitterTarget - jitter) * 0.004f;
                float vibrato = 0.045f * Mathf.Sin(2f * Mathf.PI * 17f * t)
                              + 0.02f * Mathf.Sin(2f * Mathf.PI * 6.3f * t + 1.1f);
                float f0 = hz * (1f + vibrato + jitter);

                float screech = 0f;
                for (int v = 0; v < 2; v++)
                {
                    double inc = f0 * detune[v] / SampleRate;
                    phase[v] += inc;
                    if (phase[v] >= 1.0) phase[v] -= 1.0;
                    float p = (float)phase[v];
                    screech += gain[v] * (2f * p - 1f - PolyBlep(p, (float)inc));
                }
                phase[2] += f0 * detune[2] / SampleRate;
                if (phase[2] >= 1.0) phase[2] -= 1.0;
                modPhase += f0 * 1.41 / SampleRate;
                if (modPhase >= 1.0) modPhase -= 1.0;
                float index = 2.6f - 1.3f * (t / Seconds);
                screech += gain[2] * Mathf.Sin(2f * Mathf.PI * (float)phase[2]
                                               + index * Mathf.Sin(2f * Mathf.PI * (float)modPhase));

                float white = rng.NextSigned();
                if ((i & 31) == 0) throat.SetBandPass(f0 * 1.6f, 3f);
                float rasp = throat.Process(white);

                hp = 0.86f * (hp + white - prevWhite);
                prevWhite = white;
                float burst = hp * Mathf.Exp(-t / 0.045f);

                float boomHz = 45f + 25f * Mathf.Exp(-t / 0.03f);
                boomPhase += boomHz / SampleRate;
                float boom = Mathf.Sin(2f * Mathf.PI * (float)boomPhase) * Mathf.Exp(-t / 0.3f);

                float flutter = 0.82f + 0.18f * Mathf.Sin(2f * Mathf.PI * 29f * t);
                float mix = (screech * 0.7f + rasp * 0.8f) * flutter + burst * 0.9f + boom * 0.9f;
                d[i] = (float)Math.Tanh(1.7f * mix) * Envelope(t);
            }

            Normalize(d, Peak);
            return d;
        }

        /// <summary>Linear attack under 5 ms (the scare must hit at once), smoothstep release over the tail.</summary>
        static float Envelope(float t)
        {
            float attack = Mathf.Clamp01(t / AttackSeconds);
            float r = Mathf.Clamp01((Seconds - t) / ReleaseSeconds);
            return attack * r * r * (3f - 2f * r);
        }

        /// <summary>Band-limits the saw's reset so the top of the sweep does not alias into noise.</summary>
        static float PolyBlep(float t, float dt)
        {
            if (t < dt) { t /= dt; return t + t - t * t - 1f; }
            if (t > 1f - dt) { t = (t - 1f) / dt; return t * t + t + t + 1f; }
            return 0f;
        }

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
            public uint NextU() { _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5; return _s; }
            public float Next01() => (NextU() >> 8) * (1f / 16777216f);
            public float NextSigned() => Next01() * 2f - 1f;
        }

        /// <summary>RBJ band-pass biquad (constant 0 dB peak gain).</summary>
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
