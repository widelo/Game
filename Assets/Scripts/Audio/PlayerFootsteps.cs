// Footsteps on the player: a step every stride (1.6 m walking, 2.0 m sprinting, 0.9 m crouched) while
// grounded and moving faster than 0.5 m/s, plus a slightly louder one on landing.
//
// Clips are recorded steps loaded from Resources/Footsteps/Hard and Resources/Footsteps/Soft. An empty bank falls
// back to the synthesized ProceduralClips.Footstep variants. Soft floors (material name says carpet/rug/fabric)
// borrow the hard bank, quieter and a little lower, when there is no soft bank. The same clip never plays twice
// in a row. Kept quiet on purpose so the steps sit under the ambience instead of ticking over it: volume eases
// from 0.10 at a slow walk (about 0.18 at a normal walk) up to 0.35 sprinting, half that crouched, landings x1.3.
// Pitch jitters +/- 4%.
using System.Collections.Generic;
using Game.Player;
using UnityEngine;

namespace Game.Audio
{
    [AddComponentMenu("")]
    [RequireComponent(typeof(FirstPersonController))]
    public sealed class PlayerFootsteps : MonoBehaviour
    {
        public const string HardBankPath = "Footsteps/Hard";
        public const string SoftBankPath = "Footsteps/Soft";

        public float walkStride = 1.6f;
        public float sprintStride = 2.0f;
        public float crouchStride = 0.9f;
        public float minSpeed = 0.5f;
        public float pitchJitter = 0.04f;
        public float slowVolume = 0.10f;
        public float sprintVolume = 0.35f;
        public float crouchScale = 0.5f;
        public float landingScale = 1.3f;

        // Hard bank standing in for a missing soft bank: quieter and a touch lower reads as a duller floor.
        const float BorrowedSoftVolume = 0.6f;
        const float BorrowedSoftPitch = 0.92f;

        FirstPersonController _fpc;
        AudioSource _source;
        AudioClip[] _hard, _soft;
        bool _softBorrowsHard;
        AudioClip _last;
        float _stride;
        bool _wasGrounded = true;
        float _airVy;

        /// <summary>True when the hard bank came from Resources rather than the synthesized fallback.</summary>
        public bool UsingRecordedClips { get; private set; }

        void Awake()
        {
            _fpc = GetComponent<FirstPersonController>();
            var go = new GameObject("Footsteps");
            go.transform.SetParent(transform, false);
            _source = go.AddComponent<AudioSource>();
            AudioDirector.Configure2D(_source);

            AudioClip[] hard = Resources.LoadAll<AudioClip>(HardBankPath);
            AudioClip[] soft = Resources.LoadAll<AudioClip>(SoftBankPath);
            UsingRecordedClips = hard.Length > 0;
            _hard = UsingRecordedClips ? hard : SynthBank(true);
            _softBorrowsHard = soft.Length == 0 && UsingRecordedClips;
            _soft = soft.Length > 0 ? soft : _softBorrowsHard ? _hard : SynthBank(false);
        }

        void Update()
        {
            Vector3 v = _fpc.Velocity;
            float speed = new Vector2(v.x, v.z).magnitude;
            bool grounded = _fpc.IsGrounded;

            // Landing: judged on the last airborne fall speed. On the touchdown frame the controller has already
            // clamped its vertical velocity to about -2 m/s, so v.y there never shows the fall.
            if (grounded && !_wasGrounded && _airVy < -3f) Step(Mathf.Max(speed, 6f), true);
            _airVy = grounded ? 0f : v.y;
            _wasGrounded = grounded;

            if (!grounded || _fpc.IsSliding || speed < minSpeed) { _stride = Mathf.Min(_stride, 0.5f); return; }
            _stride += speed * Time.deltaTime;
            float length = _fpc.IsCrouching ? crouchStride : _fpc.IsSprinting ? sprintStride : walkStride;
            if (_stride < length) return;
            _stride -= length;
            Step(speed, false);
        }

        void Step(float speed, bool landing)
        {
            bool soft = SoftFloor();
            AudioClip clip = Pick(soft ? _soft : _hard, !soft);
            if (clip == null) return;

            AudioDirector d = AudioDirector.Instance;
            float bus = d != null ? d.BusVolume(AudioBus.Sfx) : 1f;
            // Eased so a normal walk stays near the quiet end and only a sprint reaches the top.
            float t = Mathf.InverseLerp(1f, 8f, speed);
            float vol = Mathf.Lerp(slowVolume, sprintVolume, t * t);
            if (_fpc.IsCrouching) vol *= crouchScale;
            if (landing) vol *= landingScale;
            float pitch = 1f + Random.Range(-pitchJitter, pitchJitter);
            if (soft && _softBorrowsHard) { vol *= BorrowedSoftVolume; pitch *= BorrowedSoftPitch; }

            _source.pitch = pitch;
            _source.PlayOneShot(clip, vol * bus);
            _last = clip;
        }

        /// <summary>A random clip from the bank that is not the one just played.</summary>
        AudioClip Pick(AudioClip[] bank, bool hard)
        {
            if (bank == null || bank.Length == 0) return ProceduralClips.Footstep(hard);
            if (bank.Length == 1) return bank[0];
            int i = Random.Range(0, bank.Length);
            if (bank[i] == _last) i = (i + 1 + Random.Range(0, bank.Length - 1)) % bank.Length;
            return bank[i] != null ? bank[i] : ProceduralClips.Footstep(hard);
        }

        /// <summary>Every synthesized variant for the surface, so the no-repeat pick works on the fallback too.</summary>
        static AudioClip[] SynthBank(bool hard)
        {
            var bank = new List<AudioClip>(ProceduralClips.FootstepVariants);
            // Footstep() hands back a random cached variant; keep drawing until each one has turned up.
            for (int i = 0; i < 64 && bank.Count < ProceduralClips.FootstepVariants; i++)
            {
                AudioClip c = ProceduralClips.Footstep(hard);
                if (c != null && !bank.Contains(c)) bank.Add(c);
            }
            return bank.ToArray();
        }

        bool SoftFloor()
        {
            if (!Physics.Raycast(transform.position + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 3f,
                                 ~0, QueryTriggerInteraction.Ignore)) return false;
            var r = hit.collider.GetComponent<Renderer>();
            if (r == null || r.sharedMaterial == null) return false;
            string n = r.sharedMaterial.name.ToLowerInvariant();
            return n.Contains("carpet") || n.Contains("rug") || n.Contains("fabric");
        }
    }
}
