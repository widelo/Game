// Spawns the floor's creepers after every level build (OnLevelBuilt fires on each rebuild, NavMesh already baked).
//
// Count: the profile's difficulty row for builder.DifficultyFloor (RunDirector.ApplyDifficulty writes that before
// each build; it stays 1 without a run director), field `creepers`. Placement: distinct rooms at BFS distance >= 2
// from the spawn room, never the spawn or exit room, with a complete NavMesh path to the player spawn, preferring
// rooms with no stalker in them. Spawning waits one frame so the stalker director has placed its bosses.
// Detonated creepers are not replaced until the next build. Like EnemySpawner, creepers are parented under this
// object (not LevelRoot) so they never feed the next NavMesh bake, and are destroyed before each respawn.
//
// Bootstrap: Install() creates the "Creepers" object if absent; a RuntimeInitializeOnLoadMethod does it in every
// loaded scene that has a LevelBuilder, unless AutoInstall is false.
using System.Collections;
using System.Collections.Generic;
using CS462.StalkerAI;
using Game.Enemy;
using Game.Player;
using LevelGen.Core;
using LevelGen.Unity;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.Creeper
{
    [DisallowMultipleComponent]
    public sealed class CreeperSpawner : MonoBehaviour
    {
        public const string ObjectName = "Creepers";
        public const string ModelAssetPath = "Assets/Models/Creeper.obj";
        public const float ModelHeight = 1.9f;
        public const int MinBfsDistance = 2;
        /// <summary>When true (default), a spawner is created at play time in each loaded scene with a LevelBuilder.</summary>
        public static bool AutoInstall = true;
        public static CreeperSpawner Instance { get; private set; }

        [Tooltip("Level whose OnLevelBuilt drives spawning. Found automatically if empty.")]
        public LevelBuilder builder;
        [Tooltip("Player root. Found via FirstPersonController if empty.")]
        public Transform player;
        [Tooltip("Visual model. Null = Assets/Models/Creeper.obj in the editor, a capsule in a player build.")]
        public GameObject modelPrefab;
        [Tooltip("Creepers per floor when the profile has no difficulty curve.")]
        [Min(0)] public int fallbackCount = 1;
        public Color bodyColour = new Color(0.13f, 0.16f, 0.13f);

        const float SampleRadius = 4f;
        readonly List<Creeper> _creepers = new List<Creeper>();
        bool _subscribed;
        static Mesh s_capsuleMesh;

        /// <summary>Live creepers of the current floor (detonated ones drop out).</summary>
        public IReadOnlyList<Creeper> Creepers { get { _creepers.RemoveAll(c => c == null); return _creepers; } }
        /// <summary>How many creepers the last build asked for (before clamping to the eligible rooms).</summary>
        public int RequestedCount { get; private set; }

        // ---------------------------------------------------------------- install

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; } // domain reload is off

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            // -= first: with domain reload disabled this method runs every play session.
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            if (AutoInstall && FindAnyObjectByType<LevelBuilder>() != null) Install();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (AutoInstall && Application.isPlaying && FindAnyObjectByType<LevelBuilder>() != null) Install();
        }

        /// <summary>Returns the scene's creeper spawner, creating the "Creepers" object if absent.</summary>
        public static CreeperSpawner Install()
        {
            if (Instance != null) return Instance;
            var existing = FindAnyObjectByType<CreeperSpawner>();
            if (existing != null) return existing;
            return new GameObject(ObjectName).AddComponent<CreeperSpawner>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        void Start()
        {
            if (builder == null) builder = FindAnyObjectByType<LevelBuilder>();
            if (builder == null) { UnityEngine.Debug.LogWarning("[CreeperSpawner] no LevelBuilder; nothing to do."); return; }
            builder.OnLevelBuilt += HandleLevelBuilt;
            _subscribed = true;
            if (builder.CurrentLayout != null) HandleLevelBuilt(builder.CurrentLayout);
        }

        void OnDestroy()
        {
            if (_subscribed && builder != null) builder.OnLevelBuilt -= HandleLevelBuilt;
            if (Instance == this) Instance = null;
        }

        void HandleLevelBuilt(LevelLayout layout)
        {
            if (!Application.isPlaying) { Spawn(layout); return; } // no coroutines outside play mode
            Clear();
            StopAllCoroutines();
            StartCoroutine(SpawnNextFrame(layout)); // play mode only: let the stalker director place its bosses first
        }

        /// <summary>Destroy that also works from edit-mode tooling (the headless verifier).</summary>
        internal static void SafeDestroy(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        IEnumerator SpawnNextFrame(LevelLayout layout)
        {
            yield return null; // let the stalker director (also on OnLevelBuilt) place its bosses first
            if (builder != null && builder.CurrentLayout == layout) Spawn(layout);
        }

        // ---------------------------------------------------------------- spawning

        /// <summary>The creeper count for the builder's current floor.</summary>
        public int CountForFloor()
        {
            int floor = builder != null ? builder.DifficultyFloor : 1;
            LevelGenProfile profile = builder != null ? builder.Profile : null;
            if (profile != null && profile.TryDifficultyFor(floor, out FloorDifficulty row)) return Mathf.Max(0, row.creepers);
            return fallbackCount;
        }

        /// <summary>Synchronous: destroys the previous creepers and spawns this floor's. Works in edit mode (the headless
        /// verifier calls it right after a build; the NavMesh is baked before OnLevelBuilt fires).</summary>
        public void Spawn(LevelLayout layout)
        {
            Clear();
            if (builder == null) builder = FindAnyObjectByType<LevelBuilder>();
            if (player == null)
            {
                var fpc = FindAnyObjectByType<FirstPersonController>();
                if (fpc != null) player = fpc.transform;
            }
            RequestedCount = CountForFloor();
            if (layout == null || builder == null || RequestedCount <= 0) return;

            List<int> rooms = PickRooms(layout, RequestedCount);
            if (rooms.Count < RequestedCount)
                UnityEngine.Debug.Log($"[CreeperSpawner] floor wants {RequestedCount} creepers, only {rooms.Count} eligible rooms");
            for (int i = 0; i < rooms.Count; i++) _creepers.Add(CreateCreeper(i, layout, rooms[i]));
        }

        public void Clear()
        {
            foreach (var c in _creepers) if (c != null) SafeDestroy(c.gameObject);
            _creepers.Clear();
            // Leftover blasts (flash + boom) from the previous floor.
            for (int i = transform.childCount - 1; i >= 0; i--) SafeDestroy(transform.GetChild(i).gameObject);
        }

        /// <summary>
        /// Eligible rooms (BFS >= 2 from spawn, not spawn/exit, walkable to the spawn), shuffled; rooms without a
        /// stalker first. Returns at most <paramref name="count"/> distinct ids.
        /// </summary>
        public List<int> PickRooms(LevelLayout layout, int count)
        {
            int spawnId = layout.SpawnRoom != null ? layout.SpawnRoom.Id : 0;
            int exitId = layout.ExitRoom != null ? layout.ExitRoom.Id : -1;
            int[] d = layout.BfsDistances(spawnId);
            var stalkerRooms = StalkerRooms(layout);
            var clear = new List<int>();
            var occupied = new List<int>();
            for (int id = 0; id < d.Length; id++)
            {
                if (id == spawnId || id == exitId || d[id] < MinBfsDistance) continue;
                if (!RoomIsReachable(layout, id)) continue;
                (stalkerRooms.Contains(id) ? occupied : clear).Add(id);
            }
            Shuffle(clear);
            Shuffle(occupied);
            clear.AddRange(occupied);
            if (clear.Count > count) clear.RemoveRange(count, clear.Count - count);
            return clear;
        }

        HashSet<int> StalkerRooms(LevelLayout layout)
        {
            var set = new HashSet<int>();
            foreach (StalkerBoss boss in FindObjectsByType<StalkerBoss>())
            {
                int id = RoomAt(layout, boss.transform.position);
                if (id >= 0) set.Add(id);
            }
            return set;
        }

        int RoomAt(LevelLayout layout, Vector3 p)
        {
            for (int i = 0; i < layout.Rooms.Count; i++)
            {
                Room r = layout.Rooms[i];
                Vector3 c = builder.RoomWorldCenter(r.Id);
                if (Mathf.Abs(p.x - c.x) <= (float)r.HalfX && Mathf.Abs(p.z - c.z) <= (float)r.HalfZ) return r.Id;
            }
            return -1;
        }

        bool RoomIsReachable(LevelLayout layout, int roomId)
        {
            Room room = layout.Rooms[roomId];
            if (room.Template != null && !room.Template.GenerateWalls) return false; // author-owned walls: may be sealed
            if (!NavMesh.SamplePosition(builder.RoomWorldCenter(roomId), out NavMeshHit a, SampleRadius, NavMesh.AllAreas)) return false;
            if (!NavMesh.SamplePosition(builder.PlayerSpawnPoint, out NavMeshHit b, SampleRadius, NavMesh.AllAreas)) return false;
            var path = new NavMeshPath();
            return NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete;
        }

        static void Shuffle(List<int> ids)
        {
            for (int i = ids.Count - 1; i > 0; i--)
            {
                int j = Random.Range(0, i + 1);
                (ids[i], ids[j]) = (ids[j], ids[i]);
            }
        }

        Creeper CreateCreeper(int index, LevelLayout layout, int roomId)
        {
            Vector3 pos = builder.RoomWorldCenter(roomId);
            if (NavMesh.SamplePosition(pos, out NavMeshHit hit, SampleRadius, NavMesh.AllAreas)) pos = hit.position;

            var go = new GameObject("Creeper_" + index);
            go.transform.SetParent(transform, false);
            go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, Random.Range(0f, 360f), 0f));

            GameObject prefab = ResolveModel();
            GameObject model = prefab != null ? Instantiate(prefab, go.transform, false) : BuildCapsule(go.transform);
            model.name = MonsterAnimator.ModelChildName;
            ModelFit.FitToHeight(model, ModelHeight);
            foreach (var c in model.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            Material material = CreateMaterial();
            foreach (var r in model.GetComponentsInChildren<Renderer>(true))
            {
                var mats = new Material[Mathf.Max(1, r.sharedMaterials.Length)];
                for (int i = 0; i < mats.Length; i++) mats[i] = material;
                r.sharedMaterials = mats;
            }

            var capsule = go.AddComponent<CapsuleCollider>();
            capsule.radius = Creeper.AgentRadius;
            capsule.height = ModelHeight;
            capsule.center = new Vector3(0f, ModelHeight * 0.5f, 0f);

            var agent = go.AddComponent<NavMeshAgent>();
            agent.agentTypeID = builder.Profile != null ? builder.Profile.agentTypeId : 0;
            agent.radius = Creeper.AgentRadius;
            agent.height = ModelHeight;
            agent.baseOffset = 0f;
            agent.speed = Creeper.Speed;
            agent.acceleration = 6f;
            agent.angularSpeed = 180f;
            agent.stoppingDistance = 0f;
            agent.autoBraking = true;
            agent.Warp(pos);

            var creeper = go.AddComponent<Creeper>();
            creeper.Initialise(layout, builder, player, roomId, material);

            var animator = MonsterAnimatorInstaller.Attach<CreeperMoodProvider>(go);
            animator.OverrideMaterial = false; // keep the creeper's green glow; Creeper pulses it
            animator.BlobEnabled = false;      // Creeper.obj is imported without Read/Write; rigid twitch and lean only
            return creeper;
        }

        GameObject ResolveModel()
        {
            if (modelPrefab != null) return modelPrefab;
#if UNITY_EDITOR
            modelPrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(ModelAssetPath);
#endif
            return modelPrefab;
        }

        Material CreateMaterial()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            var m = new Material(shader) { name = "CreeperSkin (runtime)" };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", bodyColour);
            if (m.HasProperty("_Color")) m.SetColor("_Color", bodyColour);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.35f);
            if (m.HasProperty("_EmissionColor"))
            {
                m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
                m.SetColor("_EmissionColor", new Color(0.02f, 0.11f, 0.03f));
            }
            return m;
        }

        static GameObject BuildCapsule(Transform parent)
        {
            if (s_capsuleMesh == null)
            {
                var tmp = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                s_capsuleMesh = tmp.GetComponent<MeshFilter>().sharedMesh;
                DestroyImmediate(tmp);
            }
            var go = new GameObject("Capsule");
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = s_capsuleMesh;
            go.AddComponent<MeshRenderer>();
            return go;
        }
    }
}
