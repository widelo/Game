// The player's hands (GDD: hotbar-lite). LEFT hand: the lantern, always (Game.Lantern.HeldLantern). RIGHT hand: one
// IEquippable or nothing. Lives on the player root next to the FirstPersonController.
//
//  * Pickup: every frame the nearest Armed EquippablePickup within pickupRadius (1.2 m horizontal, |dy| <= 2.5 m,
//    the KeyPickup rule) is equipped. A like-for-like pickup is never swapped: the held item Absorbs it instead
//    (a revolver takes the other revolver's rounds; a medkit over a medkit does nothing).
//  * After any pickup, other items still in reach wait until the player steps out of reach and back.
//  * Picking up a different item drops the held one 0.8 m ahead of the player on the floor (wall-clamped, floor
//    found by raycast, NavMesh fallback). Dropped items go under a scene-root "DroppedItems" object that is
//    cleared when the next floor is built.
//  * Right mouse: Use() the held item. Q: Drop(). Both only while the cursor is locked, the run is not over and
//    inputGate (set by Game.Weapons.Gun for the overhead debug view) allows it.
//  * Each new run (RunDirector.RunNumber changes) starts with empty hands.
//
// Installed by ItemSpawner.Start and Gun.Install, whichever runs first; Install is idempotent.
using System;
using Game.Player;
using LevelGen.Unity;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

namespace Game.Items
{
    [DisallowMultipleComponent]
    public sealed class Hands : MonoBehaviour
    {
        public static readonly Vector3 RightHandLocal = new Vector3(0.28f, -0.22f, 0.5f);
        public const float DefaultPickupRadius = 1.2f;
        public const float PickupMaxDy = 2.5f;
        public const float DropDistance = 0.8f;
        public const KeyCode DropKey = KeyCode.Q;
        public const string DroppedRootName = "DroppedItems";

        [Min(0.1f)] public float pickupRadius = DefaultPickupRadius;
        /// <summary>Extra veto on Use/Drop input (the gun blocks while the overhead debug view is open).</summary>
        public Func<bool> inputGate;

        public IEquippable Held { get; private set; }
        /// <summary>Right-hand anchor: child of the camera pivot at RightHandLocal.</summary>
        public Transform RightHand { get; private set; }
        public Transform CameraPivot { get; private set; }
        public float LastUseTime { get; private set; } = float.NegativeInfinity;
        public event Action<IEquippable> Equipped;
        public event Action<IEquippable> Dropped;

        LevelBuilder _builder;
        GameObject _droppedRoot;
        int _runNumber = -1;
        bool _built, _lanternChecked;

        // ------------------------------------------------------------------ install

        /// <summary>Adds (or returns) the Hands on <paramref name="player"/>; builds the anchor at play time only.</summary>
        public static Hands Install(GameObject player)
        {
            if (player == null) return null;
            var h = player.GetComponent<Hands>();
            if (h == null) h = player.AddComponent<Hands>();
            if (Application.isPlaying) h.Build();
            return h;
        }

        void Start() => Build();

        void Build()
        {
            if (_built || !Application.isPlaying) return;
            _built = true;
            var fpc = GetComponent<FirstPersonController>();
            if (fpc == null) fpc = GetComponentInParent<FirstPersonController>();
            Transform pivot = fpc != null ? fpc.cameraPivot : null;
            if (pivot == null) { var c = GetComponentInChildren<Camera>(); if (c != null) pivot = c.transform; }
            if (pivot == null) pivot = transform;
            CameraPivot = pivot;

            Transform existing = pivot.Find("RightHand");
            if (existing == null)
            {
                existing = new GameObject("RightHand") { layer = 0 }.transform;
                existing.SetParent(pivot, false);
            }
            existing.localPosition = RightHandLocal;
            existing.localRotation = Quaternion.identity;
            RightHand = existing;
            HookBuilder();
        }

        void HookBuilder()
        {
            if (_builder != null) return;
            var run = Game.Run.RunDirector.Instance;
            _builder = run != null && run.Builder != null ? run.Builder : FindAnyObjectByType<LevelBuilder>();
            if (_builder != null) _builder.OnLevelBuilt += OnLevelBuilt;
            if (run != null && _runNumber < 0) _runNumber = run.RunNumber;
        }

        void OnDestroy()
        {
            if (_builder != null) _builder.OnLevelBuilt -= OnLevelBuilt;
            if (_droppedRoot != null) Destroy(_droppedRoot);
        }

        void OnLevelBuilt(LevelGen.Core.LevelLayout layout)
        {
            // Items dropped on the last floor stay there.
            if (_droppedRoot != null) Destroy(_droppedRoot);
            _droppedRoot = null;
            var run = Game.Run.RunDirector.Instance;
            if (run == null) return;
            if (_runNumber >= 0 && run.RunNumber != _runNumber) Clear(); // new run: unarmed
            _runNumber = run.RunNumber;
        }

        // ------------------------------------------------------------------ per frame

        void Update()
        {
            Build();
            if (_builder == null) HookBuilder();
            if (!_lanternChecked) MirrorLanternToLeft();
            if (Held != null && Held.WorldObject == null) Held = null; // destroyed under us

            if (InputAllowed())
            {
                if (Input.GetMouseButtonDown(1)) Use();
                else if (Input.GetKeyDown(DropKey)) Drop();
            }
            ScanPickups();
        }

        bool InputAllowed()
        {
            if (Cursor.lockState != CursorLockMode.Locked) return false;
            var run = Game.Run.RunDirector.Instance;
            if (run != null && run.IsRunOver) return false;
            return inputGate == null || inputGate();
        }

        /// <summary>Equips the nearest armed pickup in reach (or lets the held item absorb a like one).</summary>
        public void ScanPickups()
        {
            Vector3 me = transform.position;
            float r2 = pickupRadius * pickupRadius;
            EquippablePickup best = null;
            float bestD = float.MaxValue;
            var live = EquippablePickup.Live;
            for (int i = live.Count - 1; i >= 0; i--)
            {
                var p = live[i];
                if (p == null || p.IsHeld || !p.isActiveAndEnabled) continue;
                Vector3 d = p.transform.position - me;
                float dy = Mathf.Abs(d.y);
                d.y = 0f;
                float sq = d.sqrMagnitude;
                bool inReach = sq <= r2 && dy <= PickupMaxDy;
                if (!p.Armed)
                {
                    if (!inReach) p.Armed = true;
                    continue;
                }
                if (inReach && sq < bestD) { best = p; bestD = sq; }
            }
            if (best != null) TryPickUp(best);
        }

        /// <summary>Picks <paramref name="p"/> up (swapping out the held item) unless it is like the held one.</summary>
        public bool TryPickUp(EquippablePickup p)
        {
            if (p == null || p.IsHeld) return false;
            if (Held is EquippablePickup held && held.SameKindAs(p))
            {
                held.Absorb(p);
                return false;
            }
            Equip(p);
            return ReferenceEquals(Held, p);
        }

        // ------------------------------------------------------------------ hands API

        /// <summary>Puts <paramref name="item"/> in the right hand; whatever was there is dropped at your feet.</summary>
        public void Equip(IEquippable item)
        {
            Build();
            if (item == null || ReferenceEquals(item, Held)) return;
            if (item is EquippablePickup ep && ep.Holder != null && ep.Holder != this) return;
            if (Held != null) Drop();
            Held = item;
            item.OnEquip(this);
            DisarmInReach(); // a second item lying next to this one waits until you step away and back
            Equipped?.Invoke(item);
        }

        void DisarmInReach()
        {
            Vector3 me = transform.position;
            float r2 = pickupRadius * pickupRadius;
            foreach (var p in EquippablePickup.Live)
            {
                if (p == null || p.IsHeld) continue;
                Vector3 d = p.transform.position - me;
                float dy = Mathf.Abs(d.y);
                d.y = 0f;
                if (d.sqrMagnitude <= r2 && dy <= PickupMaxDy) p.Armed = false;
            }
        }

        /// <summary>Drops the held item 0.8 m ahead on the floor, as a pickup again. No-op when empty.</summary>
        public void Drop()
        {
            IEquippable it = Held;
            if (it == null) return;
            Held = null;
            it.OnUnequip(this);
            GameObject go = it.WorldObject;
            if (go != null)
            {
                go.transform.SetParent(DroppedRoot(), true);
                Vector3 fwd = Forward();
                go.transform.SetPositionAndRotation(DropPoint(), Quaternion.LookRotation(fwd, Vector3.up));
            }
            Dropped?.Invoke(it);
        }

        /// <summary>Uses the held item (right mouse). False when empty or nothing happened.</summary>
        public bool Use()
        {
            if (Held == null) return false;
            LastUseTime = Time.time;
            return Held.Use(this);
        }

        /// <summary>For consumables: <paramref name="item"/> leaves the hand without a drop (it destroys itself).</summary>
        public void Release(IEquippable item)
        {
            if (item == null || !ReferenceEquals(item, Held)) return;
            Held = null;
            if (item is EquippablePickup ep) ep.ReleasedFromHand();
        }

        /// <summary>Empties the hand and destroys what was in it (start of a new run).</summary>
        public void Clear()
        {
            IEquippable it = Held;
            if (it == null) return;
            Held = null;
            it.OnUnequip(this); // the revolver holsters the HeldGun here
            if (it.WorldObject != null) Destroy(it.WorldObject);
        }

        /// <summary>The firing mechanism on this player (Game.Weapons.Gun), or null.</summary>
        public IFirearm Firearm => GetComponent<IFirearm>();

        /// <summary>The player's health (StalkerTarget) for medkits; AStarDirector may add it late.</summary>
        public CS462.StalkerAI.StalkerTarget Target
        {
            get
            {
                var t = GetComponent<CS462.StalkerAI.StalkerTarget>();
                if (t == null) t = GetComponentInParent<CS462.StalkerAI.StalkerTarget>();
                if (t == null) t = GetComponentInChildren<CS462.StalkerAI.StalkerTarget>();
                return t;
            }
        }

        // ------------------------------------------------------------------ drop placement

        Vector3 Forward()
        {
            Vector3 f = CameraPivot != null ? CameraPivot.forward : transform.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 1e-4f) f = transform.forward;
            f.y = 0f;
            return f.sqrMagnitude < 1e-4f ? Vector3.forward : f.normalized;
        }

        /// <summary>DropDistance ahead (pulled back from a wall), on the floor below.</summary>
        public Vector3 DropPoint()
        {
            Vector3 feet = transform.position;
            Vector3 fwd = Forward();
            float dist = DropDistance;
            if (RaycastWorld(feet + Vector3.up * 0.5f, fwd, DropDistance + 0.3f, out RaycastHit wall))
                dist = Mathf.Max(0f, wall.distance - 0.3f);
            Vector3 p = feet + fwd * dist;
            if (RaycastWorld(p + Vector3.up * 1.0f, Vector3.down, 3f, out RaycastHit floor))
                p.y = floor.point.y;
            else if (NavMesh.SamplePosition(p, out NavMeshHit nh, 1.5f, NavMesh.AllAreas))
                p = nh.position;
            return p;
        }

        bool RaycastWorld(Vector3 from, Vector3 dir, float range, out RaycastHit best)
        {
            best = default;
            float bestD = float.MaxValue;
            foreach (var h in Physics.RaycastAll(from, dir, range, ~0, QueryTriggerInteraction.Ignore))
            {
                if (h.collider.transform.IsChildOf(transform)) continue;
                if (h.distance < bestD) { bestD = h.distance; best = h; }
            }
            return bestD < float.MaxValue;
        }

        Transform DroppedRoot()
        {
            if (_droppedRoot == null)
            {
                _droppedRoot = new GameObject(DroppedRootName);
                if (gameObject.scene.IsValid() && _droppedRoot.scene != gameObject.scene)
                    SceneManager.MoveGameObjectToScene(_droppedRoot, gameObject.scene);
            }
            return _droppedRoot.transform;
        }

        // ------------------------------------------------------------------ left hand

        /// <summary>
        /// The lantern belongs in the LEFT hand. HeldLantern.RestPosition has x = +0.32 (right side, under the
        /// right-hand anchor), and that file is outside this module, so the held lantern is re-parented under a
        /// "LeftHand" offset that mirrors it to x = -0.32. HeldLantern writes its localPosition every frame from
        /// RestPosition; a pure-translation parent keeps its sway maths intact. No-op once RestPosition.x <= 0.
        /// </summary>
        void MirrorLanternToLeft()
        {
            var lantern = GetComponent<Game.Lantern.LanternSystem>();
            if (lantern == null || lantern.Held == null || CameraPivot == null) return;
            _lanternChecked = true;
            Transform t = lantern.Held.transform;
            float x = Game.Lantern.HeldLantern.RestPosition.x;
            if (x <= 0f || t.parent != CameraPivot) return;
            Transform left = CameraPivot.Find("LeftHand");
            if (left == null)
            {
                left = new GameObject("LeftHand") { layer = 0 }.transform;
                left.SetParent(CameraPivot, false);
            }
            left.localPosition = new Vector3(-2f * x, 0f, 0f);
            left.localRotation = Quaternion.identity;
            t.SetParent(left, false);
        }
    }
}
