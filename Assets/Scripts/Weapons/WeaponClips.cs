// The stall gun's two sounds, synthesized at runtime like Game.Audio.ProceduralClips (deterministic xorshift,
// generated once and cached). Kept in this lane so the weapon owns its audio.
using UnityEngine;

namespace Game.Weapons
{
    public static class WeaponClips
    {
        const int SampleRate = 44100;
        static AudioClip _shot, _click;

        /// <summary>A sharp crack over a low thump with a short room tail, 0.45 s, mono.</summary>
        public static AudioClip Gunshot() => _shot != null ? _shot : (_shot = SynthGunshot());

        /// <summary>A dry hammer click for an empty chamber, 0.06 s, mono.</summary>
        public static AudioClip DryClick() => _click != null ? _click : (_click = SynthClick());

        static AudioClip SynthGunshot()
        {
            int n = (int)(SampleRate * 0.45f);
            var d = new float[n];
            uint s = 0x9E3779B9u;
            float lp = 0f, tail = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)SampleRate;
                float noise = Noise(ref s);
                float crack = noise * Mathf.Exp(-t * 90f);                              // bright transient
                lp += (noise - lp) * 0.08f;                                              // darker body
                float body = lp * 3.2f * Mathf.Exp(-t * 14f);
                float thumpHz = Mathf.Lerp(95f, 45f, Mathf.Clamp01(t / 0.12f));
                float thump = Mathf.Sin(2f * Mathf.PI * thumpHz * t) * Mathf.Exp(-t * 22f);
                tail += (noise - tail) * 0.03f;                                          // hallway reverb wash
                float wash = tail * 2.5f * Mathf.Exp(-t * 7f) * Mathf.Clamp01(t / 0.02f);
                d[i] = Mathf.Clamp(crack * 0.9f + body * 0.6f + thump * 0.8f + wash * 0.5f, -1f, 1f);
            }
            return Make("proc_Gunshot", d);
        }

        static AudioClip SynthClick()
        {
            int n = (int)(SampleRate * 0.06f);
            var d = new float[n];
            uint s = 0x1234567u;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)SampleRate;
                float tick = Noise(ref s) * Mathf.Exp(-t * 400f);
                float ring = Mathf.Sin(2f * Mathf.PI * 2600f * t) * Mathf.Exp(-t * 120f) * 0.35f;
                float second = t > 0.025f ? Noise(ref s) * Mathf.Exp(-(t - 0.025f) * 500f) * 0.5f : 0f;
                d[i] = Mathf.Clamp((tick + ring + second) * 0.7f, -1f, 1f);
            }
            return Make("proc_DryClick", d);
        }

        static float Noise(ref uint s)
        {
            s ^= s << 13; s ^= s >> 17; s ^= s << 5;
            return (s / (float)uint.MaxValue) * 2f - 1f;
        }

        static AudioClip Make(string name, float[] data)
        {
            var clip = AudioClip.Create(name, data.Length, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
