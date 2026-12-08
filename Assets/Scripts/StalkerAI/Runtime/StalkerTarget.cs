using System;
using UnityEngine;
using UnityEngine.Events;

namespace CS462.StalkerAI
{
    /// <summary>Optional sample health adapter; the supplied project had no health/damage contract.</summary>
    [DisallowMultipleComponent]
    public sealed class StalkerTarget : MonoBehaviour
    {
        [Min(1f)] public float maxHealth = 100f;
        [Min(0f)] public float hitInvulnerability = 1f;
        public UnityEvent onHit = new UnityEvent();
        public UnityEvent onDefeated = new UnityEvent();
        [Tooltip("Fired by AStarDirector after a lethal hit has been handled (player respawned at the level spawn " +
                 "with full health when respawnOnDefeat is on). Hook HUD flashes / death stings here.")]
        public UnityEvent onPlayerKilled = new UnityEvent();
        public event Action<StalkerTarget> Defeated;
        /// <summary>(before, after) on every health change: TakeDamage, Heal and ResetHealth (spawn/respawn). For HUD and audio.</summary>
        public event Action<float, float> HealthChanged;
        public float Health { get; private set; }
        public bool Alive => Health > 0f;
        /// <summary>True during the post-spawn grace window in which TakeDamage is ignored.</summary>
        public bool Protected => Time.time < protectedUntil;
        float protectedUntil;

        void Awake() { ResetHealth(0f); }

        public void ResetHealth(float protectionSeconds)
        {
            float before = Health;
            Health = Mathf.Max(1f, maxHealth); protectedUntil = Time.time + Mathf.Max(0f, protectionSeconds);
            HealthChanged?.Invoke(before, Health);
        }

        /// <summary>Restores health up to maxHealth; returns the amount actually healed. Used by medkits.</summary>
        public float Heal(float amount)
        {
            float before = Health;
            Health = Mathf.Min(maxHealth, Health + Mathf.Max(0f, amount));
            float healed = Health - before;
            if (healed > 0f) { HealthChanged?.Invoke(before, Health); onHealed.Invoke(); }
            return healed;
        }
        public UnityEngine.Events.UnityEvent onHealed = new UnityEngine.Events.UnityEvent();

        public bool TakeDamage(float damage)
        {
            if (!Alive || Protected || damage <= 0f || float.IsNaN(damage)) return false;
            float before = Health;
            Health = Mathf.Max(0f, Health - damage);
            protectedUntil = Time.time + Mathf.Max(0f, hitInvulnerability);
            HealthChanged?.Invoke(before, Health);
            onHit.Invoke();
            if (!Alive) { onDefeated.Invoke(); Defeated?.Invoke(this); }
            return true;
        }
    }
}
