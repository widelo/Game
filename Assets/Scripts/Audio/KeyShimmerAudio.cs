// Every uncollected key hums: a looping shimmer (ProceduralClips.KeyShimmerLoop) that is silent beyond `range`,
// fades in as the player closes on the key and reaches full volume within `fullVolumeDistance`. Each key has its
// own fully 3D source, so the hum pans toward the key and can be followed by ear; the distance fade is done here
// (the source's own rolloff is flat) so it can be tuned and tested. A collected or destroyed key's hum fades out
// over `fadeOutSeconds`, and a new floor's keys get fresh sources. Silent while the game is frozen (run over).
using System.Collections.Generic;
using Game.Objectives;
using UnityEngine;

namespace Game.Audio
{
    [AddComponentMenu("")]
    public sealed class KeyShimmerAudio : MonoBehaviour
    {
        public float range = 13f;
        public float fullVolumeDistance = 1.5f;
        [Range(0f, 1f)] public float maxVolume = 0.5f;
        public float fadeOutSeconds = 0.35f;
        /// <summary>Head height above the player's feet that distance is measured from.</summary>
        public float earHeight = 1.0f;

        /// <summary>Loudest key hum this frame, before the bus volume (0 when nothing is audible).</summary>
        public float LoudestVolume { get; private set; }
        public int VoiceCount => _voices.Count;

        sealed class Voice
        {
            public KeyPickup Key;
            public AudioSource Source;
            public float Volume;
        }

        readonly List<Voice> _voices = new List<Voice>();
        AudioDirector _director;
        ObjectiveTracker _tracker;
        float _nextTrackerLookup;
        AnimationCurve _flat;
        int _made;

        void Awake()
        {
            _director = GetComponent<AudioDirector>();
            _flat = AnimationCurve.Constant(0f, 1f, 1f);
        }

        /// <summary>Volume (0..maxVolume) for a key <paramref name="distance"/> metres from the player's ear.</summary>
        public float VolumeAt(float distance)
        {
            float t = Mathf.InverseLerp(range, fullVolumeDistance, distance);
            return maxVolume * t * t; // ease in: faint at the edge, swelling as you close
        }

        void Update()
        {
            if (_tracker == null && Time.unscaledTime >= _nextTrackerLookup)
            {
                _nextTrackerLookup = Time.unscaledTime + 1f;
                _tracker = FindAnyObjectByType<ObjectiveTracker>();
            }
            if (_tracker != null)
                foreach (KeyPickup key in _tracker.Keys)
                    if (key != null && !key.Collected && !HasVoice(key)) AddVoice(key);

            bool frozen = Time.timeScale <= 0f;
            float dt = frozen ? Time.unscaledDeltaTime : Time.deltaTime;
            Transform player = _director != null && _director.Player != null ? _director.Player.transform : null;
            Vector3 ear = player != null ? player.position + Vector3.up * earHeight : Vector3.zero;
            float bus = _director != null ? _director.BusVolume(AudioBus.Sfx) : 1f;
            float fade = maxVolume / Mathf.Max(0.01f, fadeOutSeconds);

            LoudestVolume = 0f;
            for (int i = _voices.Count - 1; i >= 0; i--)
            {
                Voice v = _voices[i];
                bool alive = v.Key != null && !v.Key.Collected;
                float target = alive && player != null && !frozen
                    ? VolumeAt(Vector3.Distance(ear, v.Source.transform.position)) : 0f;
                // Follow distance closely while the key is there; fade at a fixed rate once it is gone.
                v.Volume = alive && !frozen ? Mathf.Lerp(v.Volume, target, 1f - Mathf.Exp(-10f * dt))
                                            : Mathf.MoveTowards(v.Volume, 0f, fade * dt);
                if (!alive && v.Volume <= 0f)
                {
                    if (v.Source != null) Destroy(v.Source.gameObject);
                    _voices.RemoveAt(i);
                    continue;
                }
                if (v.Source == null) { _voices.RemoveAt(i); continue; }
                v.Source.volume = v.Volume * bus;
                if (v.Volume > LoudestVolume) LoudestVolume = v.Volume;
            }
        }

        bool HasVoice(KeyPickup key)
        {
            for (int i = 0; i < _voices.Count; i++) if (_voices[i].Key == key) return true;
            return false;
        }

        void AddVoice(KeyPickup key)
        {
            // The source lives under this object, not the key, so it can fade out after the key destroys itself.
            var go = new GameObject("KeyShimmer_" + key.name);
            go.transform.SetParent(transform, false);
            go.transform.position = key.transform.position;
            var s = go.AddComponent<AudioSource>();
            AudioDirector.Configure3D(s);
            s.rolloffMode = AudioRolloffMode.Custom;
            s.SetCustomCurve(AudioSourceCurveType.CustomRolloff, _flat);
            s.maxDistance = range * 2f;
            s.spread = 60f;
            s.clip = ProceduralClips.KeyShimmerLoop();
            s.loop = true;
            s.volume = 0f;
            // Start each key at a different point in the loop so two keys never sparkle in unison.
            s.timeSamples = (int)((_made++ * 0.37f % 1f) * s.clip.samples);
            s.Play();
            _voices.Add(new Voice { Key = key, Source = s });
        }
    }
}
