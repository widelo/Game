// Heavy footfalls on every enemy root, added by EnemyVoices when the director discovers the enemy (so each of
// the three stalkers has its own sources).
//
// Speed is the root's horizontal displacement per frame, which works for the NavMesh motor, the A* motor and the
// placeholder agent alike; jumps above 15 m/s (a Warp or respawn) are ignored. A step lands every stride metres
// travelled (1.4 m walking, 1.8 m chasing) while moving faster than 0.3 m/s.
//
// Clips: a 0.25-0.45 s slice of a clip from Resources/MonsterSteps (Assets/Audio/Resources/MonsterSteps/),
// starting at a random onset (ClipSlicer), pitch 0.9-1.1. Two sources alternate so a fast stride does not cut
// the previous step short. With no clips, the synthesized ProceduralClips.MonsterStep plays instead.
// 3D, volume 0.8 times the Enemy bus, logarithmic rolloff from 3 m to 35 m.
using CS462.StalkerAI;
using Game.Enemy;
using UnityEngine;

namespace Game.Audio
{
    [AddComponentMenu("")]
    public sealed class StalkerFootsteps : MonoBehaviour
    {
        public const string BankPath = "MonsterSteps";

        public float walkStride = 1.4f;
        public float chaseStride = 1.8f;
        public float minSpeed = 0.3f;
        public float volume = 0.8f;
        public Vector2 sliceSeconds = new Vector2(0.25f, 0.45f);
        public Vector2 pitchRange = new Vector2(0.9f, 1.1f);
        public float minDistance = 3f;
        public float maxDistance = 35f;

        const float TeleportSpeed = 15f;

        static AudioClip[] _bank;

        /// <summary>Horizontal speed (m/s) measured last frame.</summary>
        public float Speed { get; private set; }
        public int StepsTaken { get; private set; }
        public bool UsingRecordedClips => Bank().Length > 0;

        readonly SliceVoice[] _voices = new SliceVoice[2];
        StalkerBoss _boss;
        EnemyAgent _agent;
        Vector3 _lastPos;
        float _stride;
        int _next;

        static AudioClip[] Bank()
        {
            if (_bank == null) _bank = ClipSlicer.LoadBank(BankPath);
            return _bank;
        }

        void Awake()
        {
            _boss = GetComponent<StalkerBoss>();
            _agent = GetComponent<EnemyAgent>();
            for (int i = 0; i < _voices.Length; i++)
            {
                var go = new GameObject("Steps" + i);
                go.transform.SetParent(transform, false);
                go.transform.localPosition = Vector3.up * 0.2f;
                var s = go.AddComponent<AudioSource>();
                AudioDirector.Configure3D(s);
                s.minDistance = minDistance;
                s.maxDistance = maxDistance;
                _voices[i] = new SliceVoice(s);
            }
            _lastPos = transform.position;
        }

        void OnEnable() { _lastPos = transform.position; }

        void Update()
        {
            foreach (var v in _voices) v.Tick();

            float dt = Time.deltaTime;
            Vector3 d = transform.position - _lastPos;
            _lastPos = transform.position;
            d.y = 0f;
            if (dt <= 0f) return;
            Speed = d.magnitude / dt;
            if (Speed > TeleportSpeed) { Speed = 0f; return; }
            if (Speed < minSpeed) { _stride = Mathf.Min(_stride, 0.5f); return; }

            _stride += Speed * dt;
            float length = Chasing() ? chaseStride : walkStride;
            if (_stride < length) return;
            _stride -= length;
            Step();
        }

        bool Chasing()
        {
            if (_boss != null) return EnemyVoice.Map(_boss.State) == EnemyVoice.Mood.Chase;
            if (_agent != null) return EnemyVoice.Map(_agent.StateName) == EnemyVoice.Mood.Chase;
            return false;
        }

        void Step()
        {
            AudioDirector dir = AudioDirector.Instance;
            float vol = volume * (dir != null ? dir.BusVolume(AudioBus.Enemy) : 1f);
            float pitch = Random.Range(pitchRange.x, pitchRange.y);
            SliceVoice voice = _voices[_next];
            _next = (_next + 1) % _voices.Length;
            StepsTaken++;

            AudioClip[] bank = Bank();
            AudioClip clip = bank.Length > 0 ? bank[Random.Range(0, bank.Length)] : null;
            if (clip != null)
            {
                float len = Random.Range(sliceSeconds.x, sliceSeconds.y);
                voice.Play(clip, ClipSlicer.PickStart(clip, len), len, vol, pitch);
            }
            else
            {
                voice.Source.Stop();
                voice.Source.pitch = pitch;
                voice.Source.PlayOneShot(ProceduralClips.MonsterStep(), vol);
            }
        }
    }
}
