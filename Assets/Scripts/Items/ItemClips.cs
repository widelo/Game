// The item sounds, synthesized at runtime with AudioClip.Create in the same style as Game.Audio.ProceduralClips
// (deterministic fixed-seed xorshift noise, mono 44.1 kHz, cached by name). Kept here so Game.Audio stays untouched.
//  * MedkitZip:  a zipper (a click train speeding up) and a final latch click.
//  * WireSnap:   a crack, then a metallic twang (inharmonic partials of a struck wire) with a small pitch sag.
//  * AlertSting: a 2D dissonant stab (minor second over a tritone) on a low thud, for "you made noise".
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Items
{
    public static class ItemClips
    {
        public const int SampleRate = 44100;
        static readonly Dictionary<string, AudioClip> Cache = new Dictionary<string, AudioClip>();

        public static AudioClip MedkitZip() => Get("Item_MedkitZip", SynthZip);
        public static AudioClip WireSnap() => Get("Item_WireSnap", SynthSnap);
        public static AudioClip AlertSting() => Get("Item_AlertSting", SynthAlert);

        static AudioClip Get(string name, Func<string, AudioClip> make)
        {
            // Unity-null check: a clip from an earlier play session may have been destroyed.
            if (Cache.TryGetValue(name, out AudioClip c) && c != null) return c;
            c = make(name);
            Cache[name] = c;
            return c;
        }

        static AudioClip Build(string name, float[] data)
        {
            Normalise(data, 0.9f);
            var clip = AudioClip.Create(name, data.Length, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        static void Normalise(float[] d, float peak)
        {
            float m = 0f;
            for (int i = 0; i < d.Length; i++) m = Mathf.Max(m, Mathf.Abs(d[i]));
            if (m < 1e-6f) return;
            float k = peak / m;
            for (int i = 0; i < d.Length; i++) d[i] *= k;
        }

        struct Rng
        {
            uint _s;
            public Rng(uint seed) { _s = seed == 0 ? 0x9E3779B9u : seed; }
            public float Next() // -1..1
            {
                _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5;
                return (_s / (float)uint.MaxValue) * 2f - 1f;
            }
        }

        static AudioClip SynthZip(string name)
        {
            const float len = 0.42f;
            var d = new float[(int)(len * SampleRate)];
            var rng = new Rng(7101);
            // Click train: rate rises 45 -> 160 clicks/s over 0.3 s; each click a 2.5 ms decaying, high-passed burst.
            float t = 0f, lp = 0f;
            while (t < 0.3f)
            {
                float rate = Mathf.Lerp(45f, 160f, t / 0.3f);
                int start = (int)(t * SampleRate);
                float amp = 0.35f + 0.25f * Mathf.Sin(t * 40f);
                for (int i = 0; i < (int)(0.0025f * SampleRate) && start + i < d.Length; i++)
                {
                    float n = rng.Next();
                    lp += 0.25f * (n - lp);
                    d[start + i] += (n - lp) * amp * Mathf.Exp(-i / (0.0007f * SampleRate));
                }
                t += 1f / rate;
            }
            // Latch click at 0.33 s: a sharp noise tick plus a 2.4 kHz ping.
            int s0 = (int)(0.33f * SampleRate);
            for (int i = 0; s0 + i < d.Length; i++)
            {
                float u = i / (float)SampleRate;
                d[s0 + i] += rng.Next() * Mathf.Exp(-u / 0.002f) + 0.6f * Mathf.Sin(2f * Mathf.PI * 2400f * u) * Mathf.Exp(-u / 0.018f);
            }
            return Build(name, d);
        }

        static AudioClip SynthSnap(string name)
        {
            const float len = 1.4f;
            var d = new float[(int)(len * SampleRate)];
            var rng = new Rng(7202);
            float[] ratio = { 1f, 2.76f, 5.40f, 8.93f, 13.3f };
            float[] gain = { 1f, 0.6f, 0.4f, 0.25f, 0.15f };
            float[] decay = { 0.55f, 0.35f, 0.2f, 0.12f, 0.07f };
            const float f0 = 196f;
            var phase = new double[ratio.Length];
            for (int i = 0; i < d.Length; i++)
            {
                float u = i / (float)SampleRate;
                float sag = 1f - 0.04f * (1f - Mathf.Exp(-u / 0.25f));       // the wire goes slack
                float vib = 1f + 0.006f * Mathf.Sin(2f * Mathf.PI * 6.5f * u);
                float s = 0f;
                for (int p = 0; p < ratio.Length; p++)
                {
                    phase[p] += 2.0 * Math.PI * f0 * ratio[p] * sag * vib / SampleRate;
                    s += gain[p] * (float)Math.Sin(phase[p]) * Mathf.Exp(-u / decay[p]);
                }
                float crack = rng.Next() * Mathf.Exp(-u / 0.004f) * 1.2f;
                float attack = Mathf.Clamp01(u / 0.002f);
                d[i] = s * attack * 0.7f + crack;
            }
            return Build(name, d);
        }

        static AudioClip SynthAlert(string name)
        {
            const float len = 1.3f;
            var d = new float[(int)(len * SampleRate)];
            var rng = new Rng(7303);
            float[] freqs = { 311.1f, 329.6f, 440f };   // Eb4, E4 (minor 2nd), A4 (tritone over Eb)
            for (int i = 0; i < d.Length; i++)
            {
                float u = i / (float)SampleRate;
                float env = Mathf.Clamp01(u / 0.012f) * Mathf.Exp(-u / 0.45f);
                float s = 0f;
                foreach (float f in freqs)
                {
                    // A few odd/even harmonics: a brassy saw-ish stab.
                    for (int h = 1; h <= 5; h++) s += Mathf.Sin(2f * Mathf.PI * f * h * u * (1f + 0.002f * h)) / (h * 1.3f);
                }
                float thud = Mathf.Sin(2f * Mathf.PI * 55f * u) * Mathf.Exp(-u / 0.25f) * 1.6f;
                float hiss = rng.Next() * Mathf.Exp(-u / 0.05f) * 0.3f;
                d[i] = s * env * 0.25f + thud + hiss;
            }
            return Build(name, d);
        }
    }
}
