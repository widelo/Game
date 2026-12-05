// One medkit on the floor. Collection is a horizontal DISTANCE check in Update (same reason as KeyPickup: a
// CharacterController only raises trigger events while it moves, so a teleported or standing player would never
// collect). At full health nothing is healed and the kit stays. On use: StalkerTarget.Heal, the zip/click sound,
// a scale pop, then the kit is destroyed.
using System.Collections;
using CS462.StalkerAI;
using UnityEngine;

namespace Game.Items
{
    public sealed class MedkitPickup : MonoBehaviour
    {
        public const float BobAmplitude = 0.03f;
        public const float BobHz = 0.25f;
        const float PopSeconds = 0.25f;
        const float SpinDegreesPerSecond = 20f;

        public int RoomId { get; private set; } = -1;
        public bool Consumed { get; private set; }
        public float HealAmount => _heal;

        ItemSpawner _spawner;
        float _radius, _heal, _phase;
        Transform _visual;
        Vector3 _visualRest;
        StalkerTarget _target;

        public void Initialise(ItemSpawner spawner, int roomId, float radius, float heal, Transform visual)
        {
            _spawner = spawner;
            RoomId = roomId;
            _radius = radius;
            _heal = heal;
            _visual = visual;
            _visualRest = visual != null ? visual.localPosition : Vector3.zero;
            _phase = (roomId * 1.37f) % (Mathf.PI * 2f);
            var col = GetComponent<SphereCollider>();
            if (col == null) col = gameObject.AddComponent<SphereCollider>();
            col.isTrigger = true;
            col.radius = radius;
            gameObject.layer = 2; // Ignore Raycast: keep it out of stalker sight lines
        }

        void Update()
        {
            if (Consumed) return;
            if (_visual != null)
            {
                // Lifted by one amplitude so the bob never sinks the kit into the floor.
                float bob = BobAmplitude * (1f + Mathf.Sin(2f * Mathf.PI * BobHz * Time.time + _phase));
                _visual.localPosition = _visualRest + Vector3.up * bob;
                _visual.Rotate(0f, SpinDegreesPerSecond * Time.deltaTime, 0f, Space.World);
            }
            if (_spawner == null) return;
            Transform p = _spawner.ResolvePlayer();
            if (p == null) return;
            Vector3 d = p.position - transform.position;
            float dy = Mathf.Abs(d.y);
            d.y = 0f;
            if (d.sqrMagnitude <= _radius * _radius && dy <= 2.5f) TryUse(p);
        }

        /// <summary>Heals the player's StalkerTarget. Returns false (and keeps the kit) when nothing was healed.</summary>
        public bool TryUse(Transform player)
        {
            if (Consumed || player == null) return false;
            if (_target == null || _target.transform != player && !_target.transform.IsChildOf(player))
            {
                _target = player.GetComponent<StalkerTarget>();
                if (_target == null) _target = player.GetComponentInParent<StalkerTarget>();
                if (_target == null) _target = player.GetComponentInChildren<StalkerTarget>();
            }
            if (_target == null || !_target.Alive) return false;
            float healed = _target.Heal(_heal);
            if (healed <= 0f) return false;
            Consumed = true;
            if (_spawner != null) _spawner.NotifyHealed(this, healed);
            if (Application.isPlaying && isActiveAndEnabled) StartCoroutine(PopAndDie());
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
