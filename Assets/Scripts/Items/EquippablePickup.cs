// Base for every floor item the right hand can hold (revolver, medkit, oil can). The pickup does not look for the
// player itself: Hands scans EquippablePickup.Live every frame with the key rule (horizontal distance <= 1.2 m,
// |dy| <= 2.5 m) and calls Equip. While held the object is parented to Hands.RightHand at HandPosition /
// HandRotation / HandScale, its lights and colliders are off and its renderers cast no shadows; dropping restores
// all of that. A freshly dropped pickup is not Armed: it cannot be picked up again until the player has stepped
// out of reach, so a swap never ping-pongs and Q does not re-grab the item at your feet.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Items
{
    public abstract class EquippablePickup : MonoBehaviour, IEquippable
    {
        static readonly List<EquippablePickup> s_live = new List<EquippablePickup>();

        /// <summary>Every enabled pickup, held or not (Hands filters).</summary>
        public static IReadOnlyList<EquippablePickup> Live => s_live;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_live.Clear(); // domain reload is off

        public abstract string DisplayName { get; }
        public GameObject WorldObject => this != null ? gameObject : null;

        /// <summary>The hands holding this, or null while it lies on the floor.</summary>
        public Hands Holder { get; private set; }
        public bool IsHeld => Holder != null;
        /// <summary>False from a drop until the player has been out of reach once.</summary>
        public bool Armed { get; internal set; } = true;

        /// <summary>HUD text after "RIGHT HAND: " (e.g. "Revolver 5/6").</summary>
        public virtual string HandStatus => DisplayName;
        /// <summary>HUD verb for the right mouse button.</summary>
        public virtual string UseVerb => "use";

        /// <summary>Pose under Hands.RightHand while held.</summary>
        protected virtual Vector3 HandPosition => Vector3.zero;
        protected virtual Quaternion HandRotation => Quaternion.identity;
        protected virtual float HandScale => 1f;

        /// <summary>Like for like is never swapped: Hands calls Absorb instead. Default: same concrete type.</summary>
        public virtual bool SameKindAs(EquippablePickup other) => other != null && other.GetType() == GetType();

        /// <summary>Takes what is worth taking from a like floor item (the revolver takes rounds). True if anything moved.</summary>
        public virtual bool Absorb(EquippablePickup other) => false;

        public abstract bool Use(Hands h);

        Vector3 _floorScale = Vector3.one;
        readonly List<(Behaviour b, bool was)> _lights = new List<(Behaviour, bool)>();
        readonly List<(Collider c, bool was)> _colliders = new List<(Collider, bool)>();
        readonly List<(Renderer r, ShadowCastingMode was)> _shadows = new List<(Renderer, ShadowCastingMode)>();

        protected virtual void OnEnable() { if (!s_live.Contains(this)) s_live.Add(this); }
        protected virtual void OnDisable() { s_live.Remove(this); }

        public virtual void OnEquip(Hands h)
        {
            Holder = h;
            Armed = true;
            _floorScale = transform.localScale;
            Transform hand = h != null && h.RightHand != null ? h.RightHand : h != null ? h.transform : null;
            transform.SetParent(hand, false);
            transform.localPosition = HandPosition;
            transform.localRotation = HandRotation;
            transform.localScale = Vector3.one * HandScale;
            SetFloorPresence(false);
        }

        public virtual void OnUnequip(Hands h)
        {
            Holder = null;
            transform.SetParent(null, true);
            transform.localScale = _floorScale;
            transform.rotation = Quaternion.identity;
            SetFloorPresence(true);
            Armed = false;
        }

        /// <summary>Called by Hands when a held item is used up: it leaves the hand without being dropped.</summary>
        internal void ReleasedFromHand() => Holder = null;

        /// <summary>Lights, colliders and shadow casting: on while on the floor, off in the hand.</summary>
        protected virtual void SetFloorPresence(bool onFloor)
        {
            if (!onFloor)
            {
                _lights.Clear(); _colliders.Clear(); _shadows.Clear();
                foreach (var l in GetComponentsInChildren<Light>(true)) { _lights.Add((l, l.enabled)); l.enabled = false; }
                foreach (var c in GetComponentsInChildren<Collider>(true)) { _colliders.Add((c, c.enabled)); c.enabled = false; }
                foreach (var r in GetComponentsInChildren<Renderer>(true)) { _shadows.Add((r, r.shadowCastingMode)); r.shadowCastingMode = ShadowCastingMode.Off; }
                return;
            }
            foreach (var (b, was) in _lights) if (b != null) b.enabled = was;
            foreach (var (c, was) in _colliders) if (c != null) c.enabled = was;
            foreach (var (r, was) in _shadows) if (r != null) r.shadowCastingMode = was;
            _lights.Clear(); _colliders.Clear(); _shadows.Clear();
        }
    }
}
