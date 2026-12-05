// The GDD's core mechanic: the player's lantern. Oil (seconds of flame) burns at 1 s/s while lit; as it runs
// low the held light shrinks and every stalker gets faster; oil cans in the level top it up.
//
// Lives on the player root. Install(player) adds it and it builds its own HeldLantern (child of the camera
// pivot, default layer so the first-person camera sees it) and LanternHud. A RuntimeInitializeOnLoadMethod
// self-installs it on the scene's FirstPersonController at play time (set AutoInstall = false to opt out).
//
// Per floor (LevelBuilder.OnLevelBuilt): MaxOil = the difficulty row's lanternOilSeconds (180 when the curve is
// empty or the field is unset), Oil refilled to MaxOil, and the row's oilCans OilCanPickups placed in random
// non-spawn rooms (key rooms only when nothing else is left).
//
// SPEED SCALING: StalkerBoss.ExternalSpeedScale = Lerp(1.0, 1.35, 1 - Fraction) is written every frame here and
// put back to 1 in OnDisable. StalkerBoss multiplies its per-state speed by it (static: every stalker at once).
//
// Debug: O toggles lit/unlit (dev builds only, gated by Game.Player.DevTools like the other dev keys). Unlit stops
// the burn and drops the light to the empty state.
using System;
using System.Collections.Generic;
using CS462.StalkerAI;
using Game.Player;
using LevelGen.Core;
using LevelGen.Unity;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Lantern
{
    [DisallowMultipleComponent]
    [AddComponentMenu("Game/Lantern System")]
    public sealed class LanternSystem : MonoBehaviour
    {
        /// <summary>When true (default), a LanternSystem is added to the scene's player at play time.</summary>
        public static bool AutoInstall = true;

        public const float DefaultMaxOil = 180f;
        public const int DefaultOilCans = 2;
        public const float BurnRate = 1f;          // oil seconds per real second while lit
        public const float FullOilSpeedScale = 1.0f;
        public const float EmptyOilSpeedScale = 1.35f;

        [Tooltip("Level whose OnLevelBuilt refills the lantern. Found automatically if empty.")]
        public LevelBuilder builder;

        [Tooltip("Oil seconds one can adds (clamped to MaxOil).")]
        public float oilPerCan = 60f;
        [Tooltip("Horizontal distance (m) at which the player picks an oil can up.")]
        public float canPickupRadius = 1.2f;

        [SerializeField] float oil = DefaultMaxOil;
        [SerializeField] float maxOil = DefaultMaxOil;
        [SerializeField] bool lit = true;

        /// <summary>Optional model override for the held lantern and the cans. Null = lantern.obj (editor) or primitives.</summary>
        public static GameObject ModelOverride;

        /// <summary>Serialized model reference so player builds get the real lantern (statics do not survive a build).</summary>
        [SerializeField] public GameObject modelPrefab;
        public const string ModelAssetPath = "Assets/Models/lantern.obj";

        // ------------------------------------------------------------------ public state

        /// <summary>Remaining oil in seconds of burn. Setting it clamps to [0, MaxOil] and raises the events.</summary>
        public float Oil
        {
            get => oil;
            set => SetOil(value);
        }
        public float MaxOil => maxOil;
        /// <summary>Oil / MaxOil, 0..1.</summary>
        public float Fraction => maxOil > 0f ? Mathf.Clamp01(oil / maxOil) : 0f;
        public bool IsLit => lit;
        public bool IsEmpty => oil <= 0f;
        /// <summary>The stalker speed multiplier this lantern currently imposes.</summary>
        public float SpeedScale => Mathf.Lerp(FullOilSpeedScale, EmptyOilSpeedScale, 1f - Fraction);

        public HeldLantern Held { get; private set; }
        public LanternHud Hud { get; private set; }
        public IReadOnlyList<OilCanPickup> OilCans => _cans;

        /// <summary>(oil, maxOil) whenever oil changes.</summary>
        public event Action<float, float> OnOilChanged;
        /// <summary>Raised once when oil reaches 0.</summary>
        public event Action OnOilEmpty;
        /// <summary>Oil seconds added: a can, or the full refill at a new floor.</summary>
        public event Action<float> OnRefilled;

        // ------------------------------------------------------------------ internals

        readonly List<OilCanPickup> _cans = new List<OilCanPickup>();
        GameObject _canRoot;
        bool _subscribed;
        LevelLayout _servedLayout;
        AudioSource _sfx;

        void Awake()
        {
            var fpc = GetComponent<FirstPersonController>();
            Transform pivot = fpc != null ? fpc.cameraPivot : null;
            if (pivot == null)
            {
                var cam = GetComponentInChildren<Camera>();
                pivot = cam != null ? cam.transform : transform;
            }
            Held = HeldLantern.Create(pivot, this);
            Hud = GetComponent<LanternHud>();
            if (Hud == null) Hud = gameObject.AddComponent<LanternHud>();
            Hud.lantern = this;

            _sfx = gameObject.AddComponent<AudioSource>();
            _sfx.playOnAwake = false;
            _sfx.spatialBlend = 0f;
            _sfx.volume = 0.8f;
        }

        void OnEnable() { Subscribe(); }

        void Start()
        {
            Subscribe();
            // The builder may have built before we subscribed (script order / late install); catch up.
            if (builder != null && builder.CurrentLayout != null && _servedLayout != builder.CurrentLayout)
                HandleLevelBuilt(builder.CurrentLayout);
        }

        void OnDisable()
        {
            if (_subscribed && builder != null) builder.OnLevelBuilt -= HandleLevelBuilt;
            _subscribed = false;
            StalkerBoss.ExternalSpeedScale = 1f;
        }

        void OnDestroy()
        {
            ClearOilCans();
            if (Held != null) DestroySafe(Held.gameObject);
        }

        void Subscribe()
        {
            if (_subscribed) return;
            if (builder == null) builder = FindAnyObjectByType<LevelBuilder>();
            if (builder == null) return;
            builder.OnLevelBuilt += HandleLevelBuilt;
            _subscribed = true;
        }

        void Update()
        {
            if (DevTools.Enabled && Input.GetKeyDown(KeyCode.O)) SetLit(!lit);
            if (lit && oil > 0f) SetOil(oil - BurnRate * Time.deltaTime);
            StalkerBoss.ExternalSpeedScale = SpeedScale;
        }

        // ------------------------------------------------------------------ public API

        public void SetLit(bool on) { lit = on; }

        /// <summary>Adds <paramref name="seconds"/> of oil (clamped to MaxOil), plays the glug, raises OnRefilled.</summary>
        public void AddOil(float seconds)
        {
            if (seconds <= 0f) return;
            float before = oil;
            SetOil(oil + seconds);
            if (_sfx != null) _sfx.PlayOneShot(LanternClips.Glug());
            OnRefilled?.Invoke(oil - before);
        }

        /// <summary>New capacity and a full tank.</summary>
        public void Refill(float newMax)
        {
            maxOil = newMax > 0f ? newMax : DefaultMaxOil;
            float before = oil;
            SetOil(maxOil);
            OnRefilled?.Invoke(maxOil - before);
        }

        void SetOil(float value)
        {
            float v = Mathf.Clamp(value, 0f, maxOil);
            if (Mathf.Approximately(v, oil) && !(v <= 0f && oil > 0f)) { oil = v; return; }
            bool wasEmpty = oil <= 0f;
            oil = v;
            OnOilChanged?.Invoke(oil, maxOil);
            if (!wasEmpty && oil <= 0f) OnOilEmpty?.Invoke();
        }

        // ------------------------------------------------------------------ per floor

        void HandleLevelBuilt(LevelLayout layout)
        {
            _servedLayout = layout;
            float max = DefaultMaxOil;
            if (builder != null && builder.Profile != null
                && builder.Profile.TryDifficultyFor(builder.DifficultyFloor, out FloorDifficulty row))
            {
                if (row.lanternOilSeconds > 0f) max = row.lanternOilSeconds;
            }
            Refill(max);
            SpawnOilCans(layout);
        }

        /// <summary>Oil cans the current floor row asks for (DefaultOilCans when the curve is empty).</summary>
        public int OilCansForCurrentFloor()
        {
            if (builder == null) builder = FindAnyObjectByType<LevelBuilder>();
            if (builder != null && builder.Profile != null
                && builder.Profile.TryDifficultyFor(builder.DifficultyFloor, out FloorDifficulty row))
                return Mathf.Max(0, row.oilCans);
            return DefaultOilCans;
        }

        /// <summary>
        /// Clears the previous cans and places the floor row's oilCans for <paramref name="layout"/>, synchronously.
        /// Works in edit mode too (no coroutines, no play-mode gate); the play-mode OnLevelBuilt path calls this.
        /// </summary>
        public void SpawnOilCans(LevelLayout layout) => SpawnCans(layout, OilCansForCurrentFloor());

        /// <summary>Destroys every placed can (DestroyImmediate outside play mode).</summary>
        public void ClearOilCans()
        {
            _cans.Clear();
            if (_canRoot != null) DestroySafe(_canRoot);
            _canRoot = null;
        }

        void SpawnCans(LevelLayout layout, int count)
        {
            ClearOilCans();
            if (builder == null) builder = FindAnyObjectByType<LevelBuilder>();
            if (layout == null || builder == null || count <= 0) return;

            // Normal rooms first (shuffled), then the exit room, then key rooms; never the spawn room.
            var rng = new System.Random(layout.Seed * 31 + 7);
            var normal = new List<Room>();
            var fallback = new List<Room>();
            var keyRooms = new List<Room>();
            foreach (Room r in layout.Rooms)
            {
                if (r == null || r.Role == RoomRole.Spawn) continue;
                if (r.Role == RoomRole.Normal) normal.Add(r);
                else if (r.Role == RoomRole.Key) keyRooms.Add(r);
                else fallback.Add(r);
            }
            Shuffle(normal, rng);
            Shuffle(keyRooms, rng);
            var order = new List<Room>(normal);
            order.AddRange(fallback);
            order.AddRange(keyRooms);
            if (order.Count == 0) return;

            // Under a scene-root object, not under the level (the NavMesh bake collects that) or the player.
            _canRoot = new GameObject("OilCans");
            if (gameObject.scene.IsValid() && _canRoot.scene != gameObject.scene)
                SceneManager.MoveGameObjectToScene(_canRoot, gameObject.scene);

            for (int i = 0; i < count; i++)
            {
                Room room = order[i % order.Count];
                // Off the exact centre (a key stand or another pickup may sit there); a second lap round the
                // rooms goes to the opposite side.
                float ang = (float)(rng.NextDouble() * Mathf.PI * 2.0) + (i / order.Count) * Mathf.PI;
                Vector3 c = builder.RoomWorldCenter(room.Id) + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * 1.25f;
                _cans.Add(OilCanPickup.Create(_canRoot.transform, c, this, $"OilCan_{i}_room{room.Id}"));
            }
        }

        static void Shuffle<T>(List<T> list, System.Random rng)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }

        internal void NotifyCanCollected(OilCanPickup can)
        {
            _cans.Remove(can);
            AddOil(oilPerCan);
        }

        // ------------------------------------------------------------------ model

        /// <summary>A fresh lantern model instance: ModelOverride, else lantern.obj (editor), else null.</summary>
        internal static GameObject InstantiateModel(Transform parent, LanternSystem owner = null)
        {
            var live = owner != null && owner.modelPrefab != null
                ? owner
                : UnityEngine.Object.FindAnyObjectByType<LanternSystem>(FindObjectsInactive.Include);
            GameObject src = live != null && live.modelPrefab != null ? live.modelPrefab : ModelOverride;
#if UNITY_EDITOR
            if (src == null) src = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(ModelAssetPath);
#endif
            if (src == null) return null;
            GameObject m = Instantiate(src, parent);
            m.name = "LanternModel";
            m.transform.localPosition = Vector3.zero;
            m.transform.localRotation = Quaternion.identity;
            foreach (var c in m.GetComponentsInChildren<Collider>(true)) DestroySafe(c);
            return m;
        }

        /// <summary>Destroy in play mode, DestroyImmediate in edit mode (where Destroy is an error).</summary>
        internal static void DestroySafe(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o);
            else DestroyImmediate(o);
        }

        // ------------------------------------------------------------------ install

        /// <summary>Returns the LanternSystem on <paramref name="player"/>, adding it if absent.</summary>
        public static LanternSystem Install(GameObject player)
        {
            if (player == null) return null;
            var existing = player.GetComponent<LanternSystem>();
            return existing != null ? existing : player.AddComponent<LanternSystem>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { StalkerBoss.ExternalSpeedScale = 1f; } // domain reload is off

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            // -= first: with domain reload disabled this method runs every play session.
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            if (AutoInstall) InstallOnScenePlayer();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (AutoInstall && Application.isPlaying) InstallOnScenePlayer();
        }

        static void InstallOnScenePlayer()
        {
            var fpc = FindAnyObjectByType<FirstPersonController>();
            if (fpc != null) Install(fpc.gameObject);
        }
    }
}
