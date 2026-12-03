// The building's room tone and its creaks.
//
// Bed: when Resources/Ambience holds a clip (Assets/Audio/Resources/Ambience/), it loops 2D at ambienceVolume
// (0.4) on Source, with the synthesized low drone layered underneath on DroneSource at droneUnderVolume (0.15)
// to keep the low end. With no clip the synthesized drone alone plays on Source at droneVolume (0.35), as before.
//
// Creaks every 8-25 s, 6-15 m from the player, 1.5 m up, 3D. When Resources/Creaks holds clips, a 1.5-3 s slice
// of a random clip plays from a random onset (ClipSlicer) on a dedicated 3D source, pitch +/- 5%. Otherwise the
// synthesized ProceduralClips.Creak plays through the director's one-shot pool, pitch 0.85-1.1.
using UnityEngine;

namespace Game.Audio
{
    [AddComponentMenu("")]
    public sealed class AmbientDrone : MonoBehaviour
    {
        public const string AmbiencePath = "Ambience";
        public const string CreaksPath = "Creaks";

        public float droneVolume = 0.35f;
        public float ambienceVolume = 0.4f;
        public float droneUnderVolume = 0.15f;
        public float creakVolume = 0.6f;
        public Vector2 creakInterval = new Vector2(8f, 25f);
        public Vector2 creakDistance = new Vector2(6f, 15f);
        public Vector2 creakSliceSeconds = new Vector2(1.5f, 3f);
        public float creakPitchJitter = 0.05f;

        /// <summary>The main bed: the recorded ambience when present, else the synthesized drone.</summary>
        public AudioSource Source { get; private set; }
        /// <summary>The synthesized drone under the recorded ambience; null when there is no ambience clip.</summary>
        public AudioSource DroneSource { get; private set; }
        /// <summary>The recorded ambience clip, or null when Resources/Ambience is empty.</summary>
        public AudioClip AmbienceClip { get; private set; }
        /// <summary>True when creaks come from Resources/Creaks rather than the synthesizer.</summary>
        public bool UsingRecordedCreaks => _creaks.Length > 0;

        AudioDirector _director;
        AudioClip[] _creaks = new AudioClip[0];
        SliceVoice _creakVoice;
        float _nextCreak;

        void Awake()
        {
            _director = GetComponent<AudioDirector>();
            Source = MakeLoop("AmbientDrone");

            AudioClip[] beds = ClipSlicer.LoadBank(AmbiencePath);
            AmbienceClip = beds.Length > 0 ? beds[0] : null;
            if (AmbienceClip != null) DroneSource = MakeLoop("AmbientDroneUnder");

            _creaks = ClipSlicer.LoadBank(CreaksPath);
            if (_creaks.Length > 0)
            {
                var go = new GameObject("Creak3D");
                go.transform.SetParent(transform, false);
                var s = go.AddComponent<AudioSource>();
                AudioDirector.Configure3D(s);
                _creakVoice = new SliceVoice(s);
            }
        }

        AudioSource MakeLoop(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var s = go.AddComponent<AudioSource>();
            AudioDirector.Configure2D(s);
            s.loop = true;
            s.priority = 0; // never stolen by voice limiting
            return s;
        }

        void Start()
        {
            if (AmbienceClip != null)
            {
                Source.clip = AmbienceClip;
                DroneSource.clip = ProceduralClips.DroneLoop();
                DroneSource.Play();
            }
            else Source.clip = ProceduralClips.DroneLoop();
            ApplyVolumes();
            Source.Play();
            ScheduleCreak();
        }

        void ApplyVolumes()
        {
            float bus = Bus();
            if (AmbienceClip != null)
            {
                Source.volume = ambienceVolume * bus;
                DroneSource.volume = droneUnderVolume * bus;
            }
            else Source.volume = droneVolume * bus;
        }

        void Update()
        {
            ApplyVolumes();
            _creakVoice?.Tick();
            if (Time.time < _nextCreak) return;
            ScheduleCreak();
            if (_director == null || _director.Player == null) return;
            Vector2 dir = Random.insideUnitCircle.normalized;
            if (dir == Vector2.zero) dir = Vector2.right;
            float dist = Random.Range(creakDistance.x, creakDistance.y);
            Vector3 pos = _director.Player.transform.position + new Vector3(dir.x, 0f, dir.y) * dist + Vector3.up * 1.5f;

            if (_creakVoice != null)
            {
                AudioClip clip = _creaks[Random.Range(0, _creaks.Length)];
                if (clip == null) return;
                float length = Random.Range(creakSliceSeconds.x, creakSliceSeconds.y);
                _creakVoice.Source.transform.position = pos;
                _creakVoice.Play(clip, ClipSlicer.PickStart(clip, length), length, creakVolume * Bus(),
                                 1f + Random.Range(-creakPitchJitter, creakPitchJitter));
            }
            else _director.Play3D(ProceduralClips.Creak(), pos, creakVolume, AudioBus.Ambient, Random.Range(0.85f, 1.1f));
        }

        void ScheduleCreak() => _nextCreak = Time.time + Random.Range(creakInterval.x, creakInterval.y);

        float Bus() => _director != null ? _director.BusVolume(AudioBus.Ambient) : 1f;
    }
}
