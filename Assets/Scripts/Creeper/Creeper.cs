// GDD "creeper": a slow, silent walker that detonates next to the player.
//
//   Wander   : walks to random room centres (never the spawn or exit room), pausing 4-9 s at each.
//   Approach : the player is within SightRange (16 m) with a clear line of sight, or within SenseRange (7 m) through
//              walls. Walks straight at the player at 1.6 m/s. Makes NO sound and emits no noise. Loses interest
//              LoseInterestSeconds (3 s) after the player was last sensed and goes back to Wander.
//   Warn     : the player is within WarnRange (2.5 m). Plays the 1.2 s rising hiss (2D, volume 0.9), emits NoiseBus
//              noise (20 m) so stalkers come running, and LUNGES after the player at LungeSpeed (4.2 m/s x
//              MovementPace.Scale). Cannot be cancelled. Never entered while the player's StalkerTarget is Protected
//              (spawn/respawn/hit window): it keeps closing in until that lapses.
//   Detonate : end of the warning. Deals Damage (40) through StalkerTarget.TakeDamage if the player ROOT is within
//              BlastRadius (4.5 m, horizontal). Escape math (walk 5, sprint 8 m/s): walking away ends the hiss at
//              about 2.5 + (5 - 4.2) x 1.2 = 3.5 m (hit); sprinting away at 2.5 + (8 - 4.2) x 1.2 = 7.1 m (escaped).
//              Before the lunge (creeper parked, 3.5 m radius) ANY walking player escaped: 2.5 + 5 x 1.2 = 8.5 m,
//              which is why real playtests never took damage while the stand-still test passed.
//              Always: a point-light flash (intensity 8, range 10, 0.15 s), the boom, a quick scale pop, then the
//              creeper destroys itself. Every detonation logs one "[Creeper] detonate" line for playtest diagnosis.
//
// A lethal blast is just TakeDamage: AStarDirector's Defeated handler does the respawn and onPlayerKilled.
// Distances are horizontal (single-storey floors). The body's green emission pulses faster as detonation nears.
using System;
using CS462.StalkerAI;
using Game.Player;
using LevelGen.Core;
using LevelGen.Unity;
using UnityEngine;
using UnityEngine.AI;
using Random = UnityEngine.Random;

namespace Game.Creeper
{
    public enum CreeperState { Wander, Approach, Warn, Detonate, Dead }

    [DisallowMultipleComponent]
    public sealed class Creeper : MonoBehaviour
    {
        public const float AgentRadius = 0.4f;
        public const float Speed = 1.6f;
        public const float SightRange = 16f;
        public const float SenseRange = 7f;
        public const float WarnRange = 2.5f;
        public const float WarnSeconds = 1.2f;
        public const float BlastRadius = 4.5f;
        /// <summary>Agent speed during the hiss (scaled by MovementPace.Scale): under walk speed, well under sprint.</summary>
        public const float LungeSpeed = 4.2f;
        const float LungeAcceleration = 40f;
        public const float Damage = 40f;
        public const float WarnNoiseRadius = 20f;
        public const float HissVolume = 0.9f;
        public const float FlashIntensity = 8f;
        public const float FlashRange = 10f;
        public const float FlashSeconds = 0.15f;
        public const float PopSeconds = 0.15f;
        public const float PopScale = 1.35f;
        public const float LoseInterestSeconds = 3f;
        const float EyeHeight = 1.5f;
        const float PlayerAimHeight = 0.5f;   // above the player root (the CharacterController centre)
        const float SightCheckInterval = 0.15f;
        const float RepathInterval = 0.25f;
        const float ArriveDistance = 0.6f;
        const float SampleRadius = 4f;
        static readonly Vector2 WanderPause = new Vector2(4f, 9f);
        static readonly Color GlowBase = new Color(0.02f, 0.11f, 0.03f);
        static readonly Color FlashColour = new Color(1f, 0.95f, 0.75f);
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        public CreeperState State { get; private set; } = CreeperState.Wander;
        public int HomeRoom { get; private set; } = -1;
        /// <summary>Seconds into the warning hiss (0 outside Warn).</summary>
        public float WarnElapsed { get; private set; }
        /// <summary>True once the blast has landed damage on the player.</summary>
        public bool HitPlayer { get; private set; }
        /// <summary>Snapshot taken at the blast, BEFORE damage (a landed hit arms StalkerTarget's hit invulnerability).</summary>
        public bool PlayerProtectedAtBlast { get; private set; }
        /// <summary>Horizontal player distance at the blast (+infinity without a player).</summary>
        public float PlayerDistanceAtBlast { get; private set; } = float.PositiveInfinity;
        /// <summary>Fired once, the frame the creeper detonates (before its pop and destruction).</summary>
        public event Action<Creeper> Detonated;

        NavMeshAgent _agent;
        AudioSource _voice;
        Material _material;
        LevelLayout _layout;
        LevelBuilder _builder;
        Transform _player;
        StalkerTarget _target;
        float _pauseUntil, _lastSensed = -100f, _nextSightCheck, _nextRepath, _popStart, _pulsePhase;
        bool _sightCached, _hasWanderGoal;

        /// <summary>Called by the spawner right after AddComponent. <paramref name="material"/> becomes owned by the creeper.</summary>
        public void Initialise(LevelLayout layout, LevelBuilder builder, Transform player, int homeRoom, Material material)
        {
            _layout = layout;
            _builder = builder;
            _player = PlayerRoot(player);
            HomeRoom = homeRoom;
            _material = material;
            _agent = GetComponent<NavMeshAgent>();
            _voice = gameObject.AddComponent<AudioSource>();
            _voice.playOnAwake = false;
            _voice.loop = false;
            _voice.spatialBlend = 0f; // 2D: the warning must be unmistakable
            _voice.volume = HissVolume;
            _pauseUntil = Time.time + Random.Range(1f, 4f);
        }

        void OnDestroy()
        {
            CreeperSpawner.SafeDestroy(_material);
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (State == CreeperState.Detonate || State == CreeperState.Dead) { TickPop(); return; }
            if (_player == null) FindPlayer();
            float dist = PlayerDistance();

            switch (State)
            {
                case CreeperState.Wander:
                    if (Senses(dist)) { EnterApproach(); goto case CreeperState.Approach; }
                    TickWander();
                    break;
                case CreeperState.Approach:
                    // A protected (just spawned / just hit) player is never blown up: keep closing in until it lapses.
                    if (dist <= WarnRange && PlayerAlive() && !PlayerProtected()) { EnterWarn(); break; }
                    if (Senses(dist)) _lastSensed = Time.time;
                    else if (Time.time - _lastSensed > LoseInterestSeconds) { EnterWander(); break; }
                    if (Time.time >= _nextRepath && _agent != null && _agent.isOnNavMesh && _player != null)
                    {
                        _nextRepath = Time.time + RepathInterval;
                        _agent.SetDestination(_player.position);
                    }
                    break;
                case CreeperState.Warn:
                    WarnElapsed += dt;
                    if (WarnElapsed >= WarnSeconds) { Detonate(); break; }
                    if (Time.time >= _nextRepath && _agent != null && _agent.isOnNavMesh && _player != null)
                    {
                        _nextRepath = Time.time + RepathInterval * 0.5f;
                        _agent.SetDestination(_player.position);
                    }
                    break;
            }
            TickGlow(dist, dt);
        }

        // ---------------------------------------------------------------- states

        void EnterApproach()
        {
            State = CreeperState.Approach;
            _lastSensed = Time.time;
            _nextRepath = 0f;
            _hasWanderGoal = false;
            if (_agent != null && _agent.isOnNavMesh) _agent.isStopped = false;
        }

        void EnterWander()
        {
            State = CreeperState.Wander;
            _hasWanderGoal = false;
            _pauseUntil = Time.time + Random.Range(1f, 3f);
            if (_agent != null && _agent.isOnNavMesh) _agent.ResetPath();
        }

        void EnterWarn()
        {
            State = CreeperState.Warn;
            WarnElapsed = 0f;
            if (_agent != null && _agent.isOnNavMesh)
            {
                // Lunge, do not park: a parked creeper is escaped by simply walking (see the header).
                _agent.speed = LungeSpeed * MovementPace.Scale;
                _agent.acceleration = LungeAcceleration;
                _agent.isStopped = false;
                if (_player != null) _agent.SetDestination(_player.position);
            }
            _nextRepath = Time.time + RepathInterval * 0.5f;
            if (_voice != null) { _voice.clip = CreeperAudio.Hiss(); _voice.Play(); }
            NoiseBus.Emit(transform.position, WarnNoiseRadius, transform);
        }

        void Detonate()
        {
            State = CreeperState.Detonate;
            if (_player == null) FindPlayer();
            // Resolved now, not trusted from earlier: AStarDirector destroys/re-adds its own StalkerTarget on disable.
            _target = null;
            StalkerTarget target = Target(addIfMissing: true);
            PlayerDistanceAtBlast = PlayerDistance();
            PlayerProtectedAtBlast = target != null && target.Protected;
            float healthBefore = target != null ? target.Health : float.NaN;
            bool inRadius = _player != null && PlayerDistanceAtBlast <= BlastRadius;
            if (inRadius && target != null) HitPlayer = target.TakeDamage(Damage);
            string why = HitPlayer ? "hit"
                       : _player == null ? "no player"
                       : !inRadius ? "out of radius"
                       : target == null ? "no StalkerTarget"
                       : PlayerProtectedAtBlast ? "protected (spawn grace or 1 s post-hit invulnerability)"
                       : !target.Alive ? "player already dead" : "TakeDamage refused";
            UnityEngine.Debug.Log($"[Creeper] detonate {name}: dist={PlayerDistanceAtBlast:F2}/{BlastRadius} protected={PlayerProtectedAtBlast} " +
                                  $"target={(target != null ? "found" : "none")} damage={(HitPlayer ? Damage : 0f)} " +
                                  $"health {healthBefore:F0}->{(target != null ? target.Health : float.NaN):F0} ({why})", this);
            SpawnBlast();
            if (_agent != null) _agent.enabled = false;
            foreach (var c in GetComponents<Collider>()) c.enabled = false;
            if (_voice != null) _voice.Stop();
            _popStart = Time.time;
            SetGlow(GlowBase * 25f);
            Detonated?.Invoke(this);
        }

        void TickPop()
        {
            if (State == CreeperState.Dead) return;
            float u = Mathf.Clamp01((Time.time - _popStart) / PopSeconds);
            transform.localScale = Vector3.one * Mathf.Lerp(1f, PopScale, Mathf.Sin(u * Mathf.PI * 0.5f));
            if (u < 1f) return;
            State = CreeperState.Dead;
            Destroy(gameObject);
        }

        void TickWander()
        {
            if (_agent == null || !_agent.isOnNavMesh || Time.time < _pauseUntil) return;
            if (!_hasWanderGoal)
            {
                if (TryPickWanderGoal(out Vector3 goal)) { _agent.isStopped = false; _agent.SetDestination(goal); _hasWanderGoal = true; }
                else _pauseUntil = Time.time + WanderPause.x;
                return;
            }
            if (!_agent.pathPending && (_agent.remainingDistance <= ArriveDistance || !_agent.hasPath))
            {
                _hasWanderGoal = false;
                _pauseUntil = Time.time + Random.Range(WanderPause.x, WanderPause.y);
            }
        }

        bool TryPickWanderGoal(out Vector3 goal)
        {
            goal = transform.position;
            if (_layout == null || _builder == null || _layout.Rooms.Count == 0) return false;
            int spawnId = _layout.SpawnRoom != null ? _layout.SpawnRoom.Id : -1;
            int exitId = _layout.ExitRoom != null ? _layout.ExitRoom.Id : -1;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                int id = Random.Range(0, _layout.Rooms.Count);
                if (id == spawnId || id == exitId) continue;
                if (NavMesh.SamplePosition(_builder.RoomWorldCenter(id), out NavMeshHit hit, SampleRadius, NavMesh.AllAreas))
                {
                    goal = hit.position;
                    return true;
                }
            }
            return false;
        }

        // ---------------------------------------------------------------- senses

        bool Senses(float dist)
        {
            if (_player == null || !PlayerAlive()) return false;
            if (dist <= SenseRange) return true;
            if (dist > SightRange) return false;
            if (Time.time >= _nextSightCheck)
            {
                _nextSightCheck = Time.time + SightCheckInterval;
                _sightCached = HasLineOfSight();
            }
            return _sightCached;
        }

        bool HasLineOfSight()
        {
            Vector3 eye = transform.position + Vector3.up * EyeHeight;
            Vector3 aim = _player.position + Vector3.up * PlayerAimHeight;
            if (!Physics.Linecast(eye, aim, out RaycastHit hit, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return true;
            return hit.transform == _player || hit.transform.IsChildOf(_player);
        }

        float PlayerDistance()
        {
            if (_player == null) return float.PositiveInfinity;
            Vector3 d = _player.position - transform.position; d.y = 0f;
            return d.magnitude;
        }

        bool PlayerAlive()
        {
            StalkerTarget t = Target();
            return t == null || t.Alive;
        }

        bool PlayerProtected()
        {
            StalkerTarget t = Target();
            return t != null && t.Protected;
        }

        /// <summary>The player's StalkerTarget (Unity-null aware, so a destroyed one is looked up again). With
        /// <paramref name="addIfMissing"/>, a player without one gets one so the blast always lands.</summary>
        StalkerTarget Target(bool addIfMissing = false)
        {
            if (_target == null && _player != null)
            {
                _target = _player.GetComponent<StalkerTarget>();
                if (_target == null) _target = _player.GetComponentInParent<StalkerTarget>();
                if (_target == null) _target = _player.GetComponentInChildren<StalkerTarget>();
                if (_target == null) _target = FindAnyObjectByType<StalkerTarget>();
                if (_target == null && addIfMissing)
                {
                    UnityEngine.Debug.LogWarning("[Creeper] player had no StalkerTarget; added one so the blast lands.", this);
                    _target = _player.gameObject.AddComponent<StalkerTarget>();
                }
            }
            return _target;
        }

        void FindPlayer()
        {
            var fpc = FindAnyObjectByType<FirstPersonController>();
            if (fpc != null) _player = fpc.transform;
        }

        /// <summary>The FirstPersonController root (CharacterController centre) for whatever transform was handed in,
        /// so a camera pivot or child never skews the distance.</summary>
        static Transform PlayerRoot(Transform t)
        {
            if (t == null) return null;
            var fpc = t.GetComponentInParent<FirstPersonController>();
            return fpc != null ? fpc.transform : t;
        }

        // ---------------------------------------------------------------- visuals

        void TickGlow(float dist, float dt)
        {
            float hz, gain;
            switch (State)
            {
                case CreeperState.Approach:
                    float near = Mathf.InverseLerp(SightRange, WarnRange, dist);
                    hz = Mathf.Lerp(0.6f, 3f, near); gain = Mathf.Lerp(1.3f, 3f, near);
                    break;
                case CreeperState.Warn:
                    float w = Mathf.Clamp01(WarnElapsed / WarnSeconds);
                    hz = Mathf.Lerp(4f, 14f, w); gain = Mathf.Lerp(4f, 10f, w);
                    break;
                default:
                    hz = 0.35f; gain = 1f;
                    break;
            }
            _pulsePhase += dt * hz * Mathf.PI * 2f;
            if (_pulsePhase > Mathf.PI * 2f) _pulsePhase -= Mathf.PI * 2f;
            float pulse = Mathf.Lerp(0.35f, 1f, 0.5f + 0.5f * Mathf.Sin(_pulsePhase));
            SetGlow(GlowBase * (gain * pulse));
        }

        void SetGlow(Color c)
        {
            if (_material != null && _material.HasProperty(EmissionId)) _material.SetColor(EmissionId, c);
        }

        void SpawnBlast()
        {
            var go = new GameObject("CreeperBlast");
            go.transform.SetParent(transform.parent, false);
            go.transform.position = transform.position + Vector3.up * 1f;
            var light = go.AddComponent<Light>();
            light.type = UnityEngine.LightType.Point;
            light.intensity = FlashIntensity;
            light.range = FlashRange;
            light.color = FlashColour;
            light.shadows = LightShadows.None;
            var src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.spatialBlend = 0.5f;
            src.minDistance = 4f;
            src.maxDistance = 40f;
            src.volume = 1f;
            src.clip = CreeperAudio.Boom();
            src.Play();
            go.AddComponent<CreeperBlast>().Begin(FlashSeconds, CreeperAudio.BoomSeconds + 0.1f);
        }
    }

    /// <summary>The detonation's leftover: turns its flash light off after a moment, then removes itself.</summary>
    [AddComponentMenu("")]
    public sealed class CreeperBlast : MonoBehaviour
    {
        float _lightOffAt;
        Light _light;

        public void Begin(float flashSeconds, float lifeSeconds)
        {
            _light = GetComponent<Light>();
            _lightOffAt = Time.time + flashSeconds;
            Destroy(gameObject, lifeSeconds);
        }

        void Update()
        {
            if (_light != null && _light.enabled && Time.time >= _lightOffAt) _light.enabled = false;
        }
    }
}
