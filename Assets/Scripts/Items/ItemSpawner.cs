// Per-floor items: medkits (heal), revolvers (stall) and trip wires (loud noise). On every LevelBuilder.OnLevelBuilt this destroys
// the previous floor's items and places the counts from the profile's difficulty row for builder.DifficultyFloor
// (FloorDifficulty.medkits / .tripwires; Game.Run.RunDirector sets the floor before each build).
//
// PLACEMENT
//  * Medkits: distinct rooms that are neither the spawn nor the exit room. Rooms are ranked by distance from the
//    spawn and the pick is random among the farther ones (the farthest max(2 x count, 60 %) of the candidates),
//    seeded from the layout seed so a floor always gets the same rooms. Each stands MedkitOffset (0.5 m) off the
//    room centre, diagonally, so it never overlaps a key stand (room centre) or an oil can; grounded on the floor.
//  * Revolvers: `revolvers` per floor (serialized, default 1; not on the difficulty row), each a fresh 6-round
//    RevolverPickup in a non-spawn room at least RevolverMinHops corridors (BFS) from the spawn, preferring rooms
//    without a medkit; RevolverOffset off the room centre on the other diagonal from the medkit.
//  * Medkits and revolvers are right-hand items (EquippablePickup): Hands, on the player, picks them up and the
//    right mouse uses them. Install / Start also put Hands on the player.
//  * Trip wires: distinct corridors that do not touch the spawn room (the spawn has one door, so this keeps the
//    first corridor clear) and are at least MinCorridorLength long. The wire spans the corridor at its midpoint,
//    perpendicular to the run, Width wide.
//
// Items live under this object, NOT under the level root, so the NavMesh bake never sees them (same reason as
// ObjectiveTracker). Self-installs after every single-mode scene load when the scene has a LevelBuilder; set
// AutoInstall = false before the load to opt out.
using System.Collections.Generic;
using CS462.StalkerAI;
using LevelGen.Core;
using LevelGen.Unity;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Items
{
    [AddComponentMenu("Game/Item Spawner")]
    public sealed class ItemSpawner : MonoBehaviour
    {
        public const string ObjectName = "Items";
        public const string MedkitModelPath = "Assets/Models/Medkit.obj";
        public const string WireModelPath = "Assets/Models/WiretrapandWire.obj";
        public const string RevolverModelPath = "Assets/Models/SciFiGunLight.FBX";
        public const int DefaultRevolvers = 1;
        public const int RevolverMinHops = 2;
        public const float RevolverOffset = 0.6f;
        public const float MedkitSize = 0.35f;
        public const float MedkitOffset = 0.5f;
        public const float MinCorridorLength = 4f;
        public const int FallbackMedkits = 2, FallbackTripwires = 2;

        public static bool AutoInstall = true;

        [Tooltip("Found automatically if empty.")]
        public LevelBuilder builder;
        [Tooltip("Player root (CharacterController + StalkerTarget). Found automatically if empty.")]
        public Transform player;
        [Tooltip("Medkit model (Assets/Models/Medkit.obj). Empty = a primitive red box.")]
        public GameObject medkitModel;
        [Tooltip("Trip wire model (Assets/Models/WiretrapandWire.obj). Empty = a primitive wire.")]
        public GameObject wireModel;
        [Tooltip("Revolver model (Assets/Models/SciFiGunLight.FBX). Empty = a primitive gun.")]
        public GameObject revolverModel;
        [Tooltip("Revolver pickups per floor (each a fresh 6-round gun).")]
        [Min(0)] public int revolvers = DefaultRevolvers;
        public float healAmount = 50f;
        public float pickupRadius = 1.2f;
        public float tripNoiseRadius = 28f;

        public IReadOnlyList<MedkitPickup> Medkits => _medkits;
        public IReadOnlyList<TripWire> TripWires => _wires;
        public IReadOnlyList<RevolverPickup> Revolvers => _revolvers;
        public int MedkitsRequested { get; private set; }
        public int TripwiresRequested { get; private set; }
        /// <summary>Time.time of the last heal / trip (HUD flashes); -infinity if never.</summary>
        public float LastHealTime { get; private set; } = float.NegativeInfinity;
        public float LastHealAmount { get; private set; }
        public float LastTripTime { get; private set; } = float.NegativeInfinity;

        readonly List<MedkitPickup> _medkits = new List<MedkitPickup>();
        readonly List<TripWire> _wires = new List<TripWire>();
        readonly List<RevolverPickup> _revolvers = new List<RevolverPickup>();
        GameObject _root;
        bool _subscribed;
        AudioSource _ui;
        Material _medkitMat, _crossMat, _wireMat, _postMat;

        // ------------------------------------------------------------------ install

        /// <summary>Returns the scene's spawner, creating it when the scene has a LevelBuilder; null otherwise.</summary>
        public static ItemSpawner Install()
        {
            var existing = FindAnyObjectByType<ItemSpawner>();
            if (existing != null) return existing;
            var b = FindAnyObjectByType<LevelBuilder>();
            if (b == null) return null;
            var go = new GameObject(ObjectName);
            var s = go.AddComponent<ItemSpawner>();
            s.builder = b;
#if UNITY_EDITOR
            if (s.medkitModel == null) s.medkitModel = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(MedkitModelPath);
            if (s.wireModel == null) s.wireModel = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(WireModelPath);
            if (s.revolverModel == null) s.revolverModel = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(RevolverModelPath);
#endif
            s.Subscribe();
            s.InstallHands();
            return s;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            // -= first: with domain reload disabled this method runs every play session.
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            if (AutoInstall) Install();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (AutoInstall && mode == LoadSceneMode.Single && Application.isPlaying) Install();
        }

        // ------------------------------------------------------------------ lifecycle

        void OnEnable() { Subscribe(); }

        void Start()
        {
            Subscribe();
            if (GetComponent<ItemHud>() == null) gameObject.AddComponent<ItemHud>().spawner = this;
            InstallHands();
            if (builder != null && builder.CurrentLayout != null && _root == null) Spawn(builder.CurrentLayout);
        }

        void OnDisable()
        {
            if (_subscribed && builder != null) builder.OnLevelBuilt -= HandleLevelBuilt;
            _subscribed = false;
        }

        void OnDestroy()
        {
            Clear();
            foreach (var m in new[] { _medkitMat, _crossMat, _wireMat, _postMat }) if (m != null) Destroy(m);
        }

        void Subscribe()
        {
            if (_subscribed) return;
            if (builder == null) builder = FindAnyObjectByType<LevelBuilder>();
            if (builder == null) return;
            builder.OnLevelBuilt += HandleLevelBuilt;
            _subscribed = true;
        }

        void HandleLevelBuilt(LevelLayout layout) { Spawn(layout); }

        /// <summary>Puts Hands on the player at play time (idempotent; Gun.Install does the same).</summary>
        void InstallHands()
        {
            if (!Application.isPlaying) return;
            Transform p = ResolvePlayer();
            if (p != null) Hands.Install(p.gameObject);
        }

        public Transform ResolvePlayer()
        {
            if (player != null) return player;
            var fpc = FindAnyObjectByType<Game.Player.FirstPersonController>();
            if (fpc != null) player = fpc.transform;
            else
            {
                var t = FindAnyObjectByType<StalkerTarget>();
                if (t != null) player = t.transform;
            }
            return player;
        }

        // ------------------------------------------------------------------ spawning

        /// <summary>Destroy the previous items and place this floor's medkits and trip wires.</summary>
        public void Spawn(LevelLayout layout)
        {
            Clear();
            if (builder == null || layout == null) return;
            ResolvePlayer();
            EnsureMaterials();

            int medkits = FallbackMedkits, tripwires = FallbackTripwires;
            LevelGenProfile profile = builder.Profile;
            if (profile != null && profile.TryDifficultyFor(builder.DifficultyFloor, out FloorDifficulty row))
            {
                medkits = row.medkits;
                tripwires = row.tripwires;
            }
            MedkitsRequested = Mathf.Max(0, medkits);
            TripwiresRequested = Mathf.Max(0, tripwires);

            _root = new GameObject("FloorItems");
            _root.transform.SetParent(transform, false);
            var rng = new System.Random(unchecked(layout.Seed * 31 + 4621));

            var medkitRooms = PickMedkitRooms(layout, MedkitsRequested, rng);
            foreach (int roomId in medkitRooms)
                SpawnMedkit(roomId);
            foreach (Corridor c in PickCorridors(layout, TripwiresRequested, rng))
                SpawnTripWire(c);

            // Own stream, so medkit / wire placement is unchanged by the revolvers.
            RevolversRequested = Mathf.Max(0, revolvers);
            var gunRng = new System.Random(unchecked(layout.Seed * 31 + 9001));
            foreach (int roomId in PickRevolverRooms(layout, RevolversRequested, gunRng, medkitRooms))
                SpawnRevolver(roomId);
        }

        public int RevolversRequested { get; private set; }

        /// <summary>Hop count from the spawn room through the corridor graph; -1 for unreachable rooms.</summary>
        public static Dictionary<int, int> HopsFromSpawn(LevelLayout layout)
        {
            var hops = new Dictionary<int, int>();
            Room spawn = layout?.SpawnRoom;
            if (spawn == null) return hops;
            var adj = new Dictionary<int, List<int>>();
            foreach (Corridor c in layout.Corridors)
            {
                if (!adj.TryGetValue(c.RoomA, out var a)) adj[c.RoomA] = a = new List<int>();
                if (!adj.TryGetValue(c.RoomB, out var b)) adj[c.RoomB] = b = new List<int>();
                a.Add(c.RoomB);
                b.Add(c.RoomA);
            }
            var queue = new Queue<int>();
            hops[spawn.Id] = 0;
            queue.Enqueue(spawn.Id);
            while (queue.Count > 0)
            {
                int id = queue.Dequeue();
                if (!adj.TryGetValue(id, out var next)) continue;
                foreach (int n in next)
                    if (!hops.ContainsKey(n)) { hops[n] = hops[id] + 1; queue.Enqueue(n); }
            }
            return hops;
        }

        /// <summary>
        /// Distinct non-spawn rooms at least RevolverMinHops from the spawn, rooms without a medkit first, then
        /// any farther room (a tiny layout tops up from the deepest rooms it has).
        /// </summary>
        public static List<int> PickRevolverRooms(LevelLayout layout, int count, System.Random rng, ICollection<int> avoid = null)
        {
            var picked = new List<int>();
            if (count <= 0 || layout == null) return picked;
            var hops = HopsFromSpawn(layout);
            var far = new List<Room>();
            var farTaken = new List<Room>();
            var near = new List<Room>();
            foreach (Room r in layout.Rooms)
            {
                if (r == null || r.Role == RoomRole.Spawn) continue;
                int h = hops.TryGetValue(r.Id, out int v) ? v : -1;
                if (h >= RevolverMinHops) (avoid != null && avoid.Contains(r.Id) ? farTaken : far).Add(r);
                else if (h >= 1) near.Add(r);
            }
            Shuffle(far, rng);
            Shuffle(farTaken, rng);
            near.Sort((a, b) => hops[b.Id].CompareTo(hops[a.Id])); // deepest first
            foreach (var list in new[] { far, farTaken, near })
                for (int i = 0; i < list.Count && picked.Count < count; i++) picked.Add(list[i].Id);
            return picked;
        }

        void SpawnRevolver(int roomId)
        {
            Vector3 c = builder.RoomWorldCenter(roomId);
            Vector3 offset = new Vector3(1f, 0f, 1f).normalized * RevolverOffset; // other diagonal from the medkit
            var gun = RevolverPickup.Create(_root.transform, new Vector3(c.x, 0f, c.z) + offset, revolverModel, roomId,
                                            $"Revolver_room{roomId}");
            _revolvers.Add(gun);
        }

        /// <summary>Distinct non-spawn, non-exit room ids, biased far from the spawn.</summary>
        public static List<int> PickMedkitRooms(LevelLayout layout, int count, System.Random rng)
        {
            var picked = new List<int>();
            if (count <= 0 || layout == null) return picked;
            Room spawn = layout.SpawnRoom;
            var cands = layout.Rooms.FindAll(r => r.Role != RoomRole.Spawn && r.Role != RoomRole.Exit);
            if (cands.Count == 0) return picked;
            if (spawn != null)
                cands.Sort((a, b) => Dist(b.Center, spawn.Center).CompareTo(Dist(a.Center, spawn.Center))); // far first
            int pool = Mathf.Min(cands.Count, Mathf.Max(count * 2, Mathf.CeilToInt(cands.Count * 0.6f)));
            var poolList = cands.GetRange(0, pool);
            Shuffle(poolList, rng);
            for (int i = 0; i < poolList.Count && picked.Count < count; i++) picked.Add(poolList[i].Id);
            // Not enough far rooms (tiny layout): top up from the rest.
            for (int i = pool; i < cands.Count && picked.Count < count; i++) picked.Add(cands[i].Id);
            return picked;
        }

        /// <summary>Distinct corridors not touching the spawn room and at least MinCorridorLength long.</summary>
        public static List<Corridor> PickCorridors(LevelLayout layout, int count, System.Random rng)
        {
            var picked = new List<Corridor>();
            if (count <= 0 || layout == null) return picked;
            Room spawn = layout.SpawnRoom;
            int spawnId = spawn != null ? spawn.Id : -1;
            var cands = layout.Corridors.FindAll(c => c.RoomA != spawnId && c.RoomB != spawnId
                                                    && c.Path != null && c.Path.Count >= 2
                                                    && (c.Path[c.Path.Count - 1] - c.Path[0]).Length >= MinCorridorLength);
            Shuffle(cands, rng);
            for (int i = 0; i < cands.Count && picked.Count < count; i++) picked.Add(cands[i]);
            return picked;
        }

        static double Dist(Vec2 a, Vec2 b) => (a - b).Length;

        static void Shuffle<T>(List<T> list, System.Random rng)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                T t = list[i]; list[i] = list[j]; list[j] = t;
            }
        }

        void SpawnMedkit(int roomId)
        {
            Vector3 c = builder.RoomWorldCenter(roomId);
            Vector3 offset = new Vector3(-1f, 0f, -1f).normalized * MedkitOffset; // diagonal: clear of key stands / oil cans
            var go = new GameObject($"Medkit_room{roomId}");
            go.transform.SetParent(_root.transform, false);
            go.transform.position = new Vector3(c.x, 0f, c.z) + offset;

            // "Visual" is the bob pivot at floor level; the model is grounded under it.
            var visual = new GameObject("Visual").transform;
            visual.SetParent(go.transform, false);
            if (medkitModel != null)
            {
                GameObject m = Instantiate(medkitModel, visual);
                m.name = medkitModel.name;
                m.transform.localPosition = Vector3.zero;
                m.transform.localRotation = Quaternion.identity;
                // Longest side to MedkitSize, uniform, bottom on the floor, centred on the point.
                ModelFit.FitToBox(m, new Vector3(MedkitSize, MedkitSize, MedkitSize), true, true, true);
                DisableColliders(m);
                if (!HasTexturedMaterial(m)) PaintMedkit(m);
            }
            else
            {
                GenPrimitives.BoxPart(visual, "Case", _medkitMat, new Vector3(0f, 0.1f, 0f), new Vector3(0.12f, 0.2f, MedkitSize));
                GenPrimitives.BoxPart(visual, "CrossV", _crossMat, new Vector3(0.061f, 0.1f, 0f), new Vector3(0.005f, 0.12f, 0.04f));
                GenPrimitives.BoxPart(visual, "CrossH", _crossMat, new Vector3(0.061f, 0.1f, 0f), new Vector3(0.005f, 0.04f, 0.12f));
            }

            var light = new GameObject("MedkitGlow").AddComponent<Light>();
            light.transform.SetParent(go.transform, false);
            light.transform.localPosition = new Vector3(0f, 0.4f, 0f);
            light.type = UnityEngine.LightType.Point;
            light.range = 2f;
            light.intensity = 0.8f;
            light.color = new Color(1f, 0.35f, 0.3f);
            light.shadows = LightShadows.None;

            var pickup = go.AddComponent<MedkitPickup>();
            pickup.Initialise(this, roomId, pickupRadius, healAmount, visual);
            _medkits.Add(pickup);
        }

        void SpawnTripWire(Corridor c)
        {
            Vector3 a = LevelBuilder.ToWorld(c.Path[0]);
            Vector3 b = LevelBuilder.ToWorld(c.Path[c.Path.Count - 1]);
            Vector3 run = b - a;
            run.y = 0f;
            if (run.sqrMagnitude < 1e-4f) run = OutOf(c.DirectionFromA);
            run.Normalize();
            float width = c.Width > 0.1 ? (float)c.Width : 3.2f;

            var go = new GameObject($"TripWire_corridor{c.Id}");
            go.transform.SetParent(_root.transform, false);
            go.transform.position = (a + b) * 0.5f;
            // Local +Z runs along the corridor, local X spans it wall to wall.
            go.transform.rotation = Quaternion.LookRotation(run, Vector3.up);

            var wire = go.AddComponent<TripWire>();
            wire.Build(this, c.Id, width, wireModel, _wireMat, _postMat);
            _wires.Add(wire);
        }

        static Vector3 OutOf(Cardinal side)
        {
            switch (side)
            {
                case Cardinal.North: return Vector3.forward;
                case Cardinal.East: return Vector3.right;
                case Cardinal.South: return Vector3.back;
                default: return Vector3.left;
            }
        }

        // ------------------------------------------------------------------ callbacks

        internal void NotifyHealed(MedkitPickup kit, float amount)
        {
            LastHealTime = Time.time;
            LastHealAmount = amount;
            PlayUi(ItemClips.MedkitZip(), 0.9f);
        }

        internal void NotifyTripped(TripWire wire)
        {
            LastTripTime = Time.time;
            NoiseBus.Emit(wire.transform.position, tripNoiseRadius, wire.transform);
            PlayUi(ItemClips.AlertSting(), 0.5f);
        }

        void PlayUi(AudioClip clip, float volume)
        {
            if (clip == null || !Application.isPlaying) return;
            if (_ui == null)
            {
                _ui = gameObject.AddComponent<AudioSource>();
                _ui.playOnAwake = false;
                _ui.spatialBlend = 0f;
            }
            _ui.PlayOneShot(clip, volume);
        }

        // ------------------------------------------------------------------ cleanup / materials

        void Clear()
        {
            _medkits.Clear();
            _wires.Clear();
            _revolvers.Clear();
            if (_root == null) return;
            if (Application.isPlaying) Destroy(_root); else DestroyImmediate(_root);
            _root = null;
        }

        void EnsureMaterials()
        {
            if (_medkitMat == null) _medkitMat = LevelMaterials.Make("ItemMedkit", new Color(0.8f, 0.1f, 0.1f), 0.35f);
            if (_crossMat == null) _crossMat = LevelMaterials.Make("ItemMedkitCross", new Color(0.92f, 0.92f, 0.9f), 0.3f);
            if (_postMat == null) _postMat = LevelMaterials.Make("ItemWirePost", new Color(0.16f, 0.16f, 0.17f), 0.3f);
            if (_wireMat == null)
            {
                _wireMat = LevelMaterials.Make("ItemWire", new Color(0.22f, 0.22f, 0.24f), 0.7f);
                if (_wireMat.HasProperty("_Metallic")) _wireMat.SetFloat("_Metallic", 0.85f);
            }
        }

        /// <summary>
        /// OBJ files here ship without their .mtl, so Unity imports flat white materials named after the usemtl
        /// lines; a name check cannot tell those from authored ones. Treat a model as bringing its own look only
        /// when some material has a texture.
        /// </summary>
        public static bool HasTexturedMaterial(GameObject model)
        {
            foreach (var r in model.GetComponentsInChildren<Renderer>(true))
                foreach (var m in r.sharedMaterials)
                    if (m != null && m.HasProperty("_BaseMap") && m.GetTexture("_BaseMap") != null) return true;
                    else if (m != null && m.HasProperty("_MainTex") && m.GetTexture("_MainTex") != null) return true;
            return false;
        }

        /// <summary>
        /// Red body (the "Fabric - Canvas" slot), white crosses (every other slot). When no slot is named like the
        /// canvas body (an importer that renamed them), the whole model goes red.
        /// </summary>
        void PaintMedkit(GameObject m)
        {
            var renderers = m.GetComponentsInChildren<Renderer>(true);
            bool anyBody = false;
            foreach (var r in renderers)
                foreach (var mat in r.sharedMaterials)
                    if (mat != null && IsBodyName(mat.name)) anyBody = true;
            foreach (var r in renderers)
            {
                var src = r.sharedMaterials;
                var mats = new Material[Mathf.Max(1, src.Length)];
                for (int k = 0; k < mats.Length; k++)
                {
                    bool body = !anyBody || (k < src.Length && src[k] != null && IsBodyName(src[k].name));
                    mats[k] = body ? _medkitMat : _crossMat;
                }
                r.sharedMaterials = mats;
            }
        }

        static bool IsBodyName(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("fabric") || n.Contains("canvas");
        }

        internal static void DisableColliders(GameObject m)
        {
            foreach (var col in m.GetComponentsInChildren<Collider>(true)) col.enabled = false;
        }
    }
}
