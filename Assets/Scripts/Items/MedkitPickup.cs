// One medkit. It no longer heals on contact: Hands picks it up into the right hand (same 1.2 m distance rule as
// KeyPickup, checked by Hands, not physics), and Use() (right mouse) heals the player's StalkerTarget by HealAmount
// (50). Below max health it heals, plays the zip, pops and is gone (the hand is empty again); at full health
// nothing happens and the kit stays in the hand. Walking onto a medkit while holding something else swaps them.
using System.Collections;
using CS462.StalkerAI;
using UnityEngine;

namespace Game.Items
{
    public sealed class MedkitPickup : EquippablePickup
    {
        public const string Name = "Medkit";
        public const float BobAmplitude = 0.03f;
        public const float BobHz = 0.25f;
        const float PopSeconds = 0.25f;
        const float SpinDegreesPerSecond = 20f;

        public int RoomId { get; private set; } = -1;
        public bool Consumed { get; private set; }
        public float HealAmount => _heal;

        public override string DisplayName => Name;
        protected override Vector3 HandPosition => new Vector3(0f, -0.08f, 0f);
        protected override Quaternion HandRotation => Quaternion.Euler(0f, 90f, 0f);
        protected override float HandScale => 0.7f;

        ItemSpawner _spawner;
        float _heal = 50f, _phase;
        Transform _visual;
        Vector3 _visualRest;
        Quaternion _visualRestRot = Quaternion.identity;

        public void Initialise(ItemSpawner spawner, int roomId, float radius, float heal, Transform visual)
        {
            _spawner = spawner;
            RoomId = roomId;
            _heal = heal;
            _visual = visual;
            _visualRest = visual != null ? visual.localPosition : Vector3.zero;
            _visualRestRot = visual != null ? visual.localRotation : Quaternion.identity;
            _phase = (roomId * 1.37f) % (Mathf.PI * 2f);
            var col = GetComponent<SphereCollider>();
            if (col == null) col = gameObject.AddComponent<SphereCollider>();
            col.isTrigger = true;
            col.radius = radius;
            gameObject.layer = 2; // Ignore Raycast: keep it out of stalker sight lines
        }

        void Update()
        {
            if (Consumed || IsHeld || _visual == null) return;
            // Lifted by one amplitude so the bob never sinks the kit into the floor.
            float bob = BobAmplitude * (1f + Mathf.Sin(2f * Mathf.PI * BobHz * Time.time + _phase));
            _visual.localPosition = _visualRest + Vector3.up * bob;
            _visual.Rotate(0f, SpinDegreesPerSecond * Time.deltaTime, 0f, Space.World);
        }

        public override void OnEquip(Hands h)
        {
            if (_visual != null) { _visual.localPosition = _visualRest; _visual.localRotation = _visualRestRot; }
            base.OnEquip(h);
        }

        /// <summary>Right mouse: heal 50 if hurt, then the kit is used up and the hand is empty.</summary>
        public override bool Use(Hands h)
        {
            if (h == null || !TryUse(h.Target)) return false;
            return true;
        }

        /// <summary>Heals <paramref name="player"/>'s StalkerTarget (direct use, no hands). False when nothing was healed.</summary>
        public bool TryUse(Transform player)
        {
            if (player == null) return false;
            var t = player.GetComponent<StalkerTarget>();
            if (t == null) t = player.GetComponentInParent<StalkerTarget>();
            if (t == null) t = player.GetComponentInChildren<StalkerTarget>();
            return TryUse(t);
        }

        bool TryUse(StalkerTarget target)
        {
            if (Consumed || target == null || !target.Alive) return false;
            float healed = target.Heal(_heal);
            if (healed <= 0f) return false;
            Consumed = true;
            if (Holder != null) Holder.Release(this);
            if (_spawner != null) _spawner.NotifyHealed(this, healed);
            if (Application.isPlaying && isActiveAndEnabled)
            {
                StartCoroutine(PopAndDie());
                enabled = false; // off the Live list so Hands cannot grab it mid-pop; the coroutine keeps running
            }
            else if (Application.isPlaying) Destroy(gameObject);
            else DestroyImmediate(gameObject);
            return true;
        }

        IEnumerator PopAndDie()
        {
            Transform t = _visual != null ? _visual : transform;
            Vector3 start = t.localScale;
            float t0 = Time.time;
            while (Time.time - t0 < PopSeconds)
            {
                float k = (Time.time - t0) / PopSeconds;
                float s = k < 0.4f ? Mathf.Lerp(1f, 1.5f, k / 0.4f) : Mathf.Lerp(1.5f, 0f, (k - 0.4f) / 0.6f);
                t.localScale = start * s;
                yield return null;
            }
            Destroy(gameObject);
        }
    }
}
