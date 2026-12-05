// The stall weapon's MECHANISM (GDD: weapons never kill, they stall). Lives on the player root, but the player
// starts every run UNARMED: the revolver itself is a floor item (Game.Items.RevolverPickup, placed by ItemSpawner)
// that Hands puts in the right hand. This component is that pickup's IFirearm:
//
//  * Drawn: while a RevolverPickup is in the right hand the HeldGun shows there; otherwise it is hidden.
//  * RIGHT mouse is read by Hands (cursor locked, run not over, overhead debug view off via Hands.inputGate) and
//    lands in Fire(RevolverPickup); 0.6 s cooldown.
//  * Rounds live on the pickup (6 when spawned). A held gun keeps its rounds across floors; a dropped gun keeps
//    them on the floor; each new floor places a fresh 6-round revolver. Nothing refills on OnLevelBuilt any more.
//  * Hitscan from the camera, 40 m. A hit on anything under a StalkerBoss staggers it for 3 s and leaves a
//    dark splash; a hit on the placeholder EnemyAgent stops its NavMeshAgent for the same time.
//  * Every shot: muzzle flash (point light 6/6 m for 60 ms + an unlit quad), a 2D synthesized gunshot at 0.9,
//    recoil on the held model, and NoiseBus.Emit(player, 40 m) so every stalker in range comes to look.
//  * Empty: a dry click and an "EMPTY" flash on the AmmoHud. Unarmed: Fire() does nothing.
//  * The player is frail: RecoilSlow is a movement multiplier (< 1 for 0.2 s after each shot) that the
//    controller can read. Nothing reads it yet; MovementPace is deliberately left alone (it is shared).
//
// Bootstrap: like MonsterAnimatorInstaller, a WeaponInstaller is created in each single-mode loaded scene at
// play time and installs onto the FirstPersonController it finds. Set AutoInstall = false to opt out.
// Install also installs Game.Items.Hands at play time (idempotent; ItemSpawner does the same).
using System.Collections;
using CS462.StalkerAI;
using Game.Enemy;
using Game.Items;
using Game.Player;
using UnityEngine;

namespace Game.Weapons
{
    [DisallowMultipleComponent]
    public sealed class Gun : MonoBehaviour, IFirearm
    {
        public const string DisplayName = RevolverPickup.Name;
        /// <summary>Rounds in a freshly spawned revolver.</summary>
        public const int AmmoPerFloor = RevolverPickup.Capacity;
        public const float Range = 40f;
        public const float NoiseRadius = 40f;
        public const float StaggerSeconds = 3.0f;

        /// <summary>When true (default), WeaponInstaller puts a Gun on the player in each loaded scene.</summary>
        public static bool AutoInstall = true;

        [Min(0f)] public float cooldown = 0.6f;
        [Range(0f, 1f)] public float shotVolume = 0.9f;
        [Tooltip("Movement multiplier during the post-shot slow.")]
        [Range(0.1f, 1f)] public float recoilSlowFactor = 0.6f;
        public float recoilSlowSeconds = 0.2f;
        public float flashSeconds = 0.06f;
        public GameObject modelPrefab;

        FirstPersonController _fpc;
        Transform _cam;
        HeldGun _held;
        AudioSource _audio;
        Light _flashLight;
        GameObject _flashQuad;
        Hands _hands;
        RevolverPickup _drawn;
        Game.Debug.OverheadDebugView _overhead;
        float _nextFireTime, _slowUntil, _flashUntil;
        bool _built;

        /// <summary>Rounds in the revolver in the right hand; 0 when unarmed.</summary>
        public int Ammo => _drawn != null ? _drawn.Ammo : 0;
        public int MaxAmmo => AmmoPerFloor;
        /// <summary>True while a revolver is in the right hand.</summary>
        public bool Armed => _drawn != null;
        /// <summary>The revolver in the right hand, or null.</summary>
        public RevolverPickup Drawn => _drawn;
        public Hands Hands => _hands;
        /// <summary>Time.time of the last dry fire (empty click), for the HUD flash.</summary>
        public float LastDryFireTime { get; private set; } = float.NegativeInfinity;
        public int DryFireCount { get; private set; }
        public int ShotsFired { get; private set; }
        /// <summary>The collider the last shot hit (null on a miss), and the boss it staggered (if any).</summary>
        public Collider LastHit { get; private set; }
        public StalkerBoss LastStaggered { get; private set; }
        /// <summary>The first-person gun model (built once; active only while armed).</summary>
        public HeldGun Held => _held;

        /// <summary>Movement multiplier for the frail player: recoilSlowFactor for 0.2 s after a shot, else 1.</summary>
        public float RecoilSlow => Time.time < _slowUntil ? recoilSlowFactor : 1f;

        /// <summary>Adds (or returns) the Gun on <paramref name="player"/>. In edit mode only the component is
        /// added; the held model, light and HUD are built at Start, so nothing generated is saved into a scene.</summary>
        public static Gun Install(GameObject player)
        {
            if (player == null) return null;
            var gun = player.GetComponent<Gun>();
            if (gun == null) gun = player.AddComponent<Gun>();
            if (Application.isPlaying) { Hands.Install(player); gun.Build(); }
            return gun;
        }

        void Start() => Build();

        void Build()
        {
            if (_built) return;
            _built = true;
            _fpc = GetComponent<FirstPersonController>();
            if (_fpc == null) _fpc = GetComponentInParent<FirstPersonController>();
            _cam = _fpc != null && _fpc.cameraPivot != null ? _fpc.cameraPivot : null;
            if (_cam == null) { var c = GetComponentInChildren<Camera>(); if (c != null) _cam = c.transform; }
            if (_cam == null && Camera.main != null) _cam = Camera.main.transform;

            _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;
            _audio.volume = shotVolume;

            if (_cam != null)
            {
                _held = HeldGun.Create(_cam, _fpc, modelPrefab);
                BuildFlash();
            }
            if (GetComponent<AmmoHud>() == null) gameObject.AddComponent<AmmoHud>();

            _hands = Hands.Install(gameObject);
            _hands.inputGate = () =>
            {
                if (_overhead == null) _overhead = FindAnyObjectByType<Game.Debug.OverheadDebugView>();
                return _overhead == null || !_overhead.IsActive;
            };
            SetDrawn(_hands.Held as RevolverPickup); // a revolver picked up before this built
        }

        void BuildFlash()
        {
            var lightGo = new GameObject("MuzzleLight");
            lightGo.transform.SetParent(_held.transform, false);
            lightGo.transform.localPosition = _held.MuzzleLocal + new Vector3(0f, 0f, 0.05f);
            _flashLight = lightGo.AddComponent<Light>();
            _flashLight.type = LightType.Point;
            _flashLight.intensity = 6f;
            _flashLight.range = 6f;
            _flashLight.color = new Color(1f, 0.82f, 0.55f);
            _flashLight.shadows = LightShadows.None;
            _flashLight.enabled = false;

            _flashQuad = Effects.UnlitQuad("MuzzleFlash", new Color(1f, 0.85f, 0.5f));
            _flashQuad.transform.SetParent(_held.transform, false);
            _flashQuad.transform.localPosition = _held.MuzzleLocal + new Vector3(0f, 0f, 0.02f);
            _flashQuad.transform.localScale = Vector3.one * 0.14f;
            _flashQuad.SetActive(false);
        }

        /// <summary>Refills the drawn revolver to a full cylinder (dev / tests; floors no longer refill).</summary>
        public void Refill() { if (_drawn != null) _drawn.Ammo = AmmoPerFloor; }

        /// <summary>IFirearm: the revolver now in the right hand (null = holstered). Shows / hides the HeldGun.</summary>
        public void SetDrawn(RevolverPickup revolver)
        {
            _drawn = revolver;
            if (_held != null) _held.gameObject.SetActive(revolver != null);
            if (revolver == null && _flashLight != null) { _flashLight.enabled = false; _flashQuad.SetActive(false); }
        }

        void Update()
        {
            if (_drawn == null && _held != null && _held.gameObject.activeSelf) _held.gameObject.SetActive(false);
            if (_drawn != null && _drawn.Holder == null) SetDrawn(null); // consumed / destroyed under us

            if (_flashLight != null && _flashLight.enabled && Time.time >= _flashUntil)
            {
                _flashLight.enabled = false;
                _flashQuad.SetActive(false);
            }
        }

        /// <summary>
        /// Pulls the trigger of the revolver in the right hand. Returns true when a round was fired; false when
        /// unarmed, cooling down or empty (an empty chamber clicks and flashes EMPTY). Public so tests and other
        /// systems can fire without input; the right mouse goes through Hands.Use().
        /// </summary>
        public bool Fire()
        {
            Build();
            return _drawn != null && Fire(_drawn);
        }

        /// <summary>IFirearm: fires with <paramref name="revolver"/>'s rounds.</summary>
        public bool Fire(RevolverPickup revolver)
        {
            Build();
            if (revolver == null) return false;
            if (Time.time < _nextFireTime) return false;
            _nextFireTime = Time.time + cooldown;

            if (revolver.Ammo <= 0)
            {
                DryFireCount++;
                LastDryFireTime = Time.time;
                if (_audio != null) _audio.PlayOneShot(WeaponClips.DryClick(), 0.8f);
                return false;
            }

            revolver.Ammo--;
            ShotsFired++;
            _slowUntil = Time.time + recoilSlowSeconds;
            if (_audio != null) _audio.PlayOneShot(WeaponClips.Gunshot(), shotVolume);
            if (_held != null) _held.Kick();
            if (_flashLight != null)
            {
                _flashLight.enabled = true;
                _flashQuad.SetActive(true);
                _flashQuad.transform.localRotation = Quaternion.Euler(0f, 0f, Random.Range(0f, 360f));
                _flashUntil = Time.time + flashSeconds;
            }

            NoiseBus.Emit(transform.position, NoiseRadius, transform);
            Hitscan();
            return true;
        }

        void Hitscan()
        {
            LastHit = null;
            LastStaggered = null;
            Transform from = _cam != null ? _cam : transform;
            var hits = Physics.RaycastAll(from.position, from.forward, Range, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (var h in hits)
            {
                if (h.collider.transform.IsChildOf(transform)) continue; // our own capsule / body / gun
                LastHit = h.collider;
                var boss = h.collider.GetComponentInParent<StalkerBoss>();
                if (boss != null)
                {
                    boss.Stagger(StaggerSeconds);
                    LastStaggered = boss;
                    Effects.Splash(h.point, h.normal, from);
                    return;
                }
                var agent = h.collider.GetComponentInParent<EnemyAgent>();
                if (agent != null)
                {
                    StartCoroutine(StallAgent(agent));
                    Effects.Splash(h.point, h.normal, from);
                }
                return; // first real surface stops the round
            }
        }

        IEnumerator StallAgent(EnemyAgent enemy)
        {
            var nav = enemy != null ? enemy.Agent : null;
            if (nav == null || !nav.isActiveAndEnabled || !nav.isOnNavMesh) yield break;
            nav.isStopped = true;
            nav.velocity = Vector3.zero;
            float until = Time.time + StaggerSeconds;
            while (Time.time < until && nav != null)
            {
                if (nav.isActiveAndEnabled && nav.isOnNavMesh) nav.isStopped = true; // brain may un-stop it
                yield return null;
            }
            if (nav != null && nav.isActiveAndEnabled && nav.isOnNavMesh) nav.isStopped = false;
        }
    }
}
