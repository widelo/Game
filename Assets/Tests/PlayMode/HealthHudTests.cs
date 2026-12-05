// Game.Health.HealthHud: the top-left bar follows the player's StalkerTarget (even when it is destroyed and re-added,
// as AStarDirector does), the red vignette fires on damage and fades in 0.5 s, the green tint fires on heals, and
// StalkerTarget.HealthChanged reports (before, after) for damage, heals and resets.
// Runs in the empty test scene: a bare GameObject stands in for the player.
// Namespace deliberately does not start with "Game." (see LevelPlayModeTests: Game.Debug shadows Debug).
using System.Collections;
using System.Collections.Generic;
using CS462.StalkerAI;
using Game.Health;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LevelGen.Tests.PlayMode
{
    public sealed class HealthHudTests
    {
        GameObject _player;

        [TearDown]
        public void TearDown()
        {
            if (_player != null) Object.Destroy(_player);
        }

        HealthHud Make(out StalkerTarget target)
        {
            _player = new GameObject("HealthHudTestPlayer");
            target = _player.AddComponent<StalkerTarget>();
            return HealthHud.Install(_player);
        }

        static IEnumerator WaitRealtime(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        [UnityTest]
        public IEnumerator Install_IsIdempotent_AndTheBarSitsTopLeft()
        {
            HealthHud hud = Make(out StalkerTarget target);
            Assert.AreSame(hud, HealthHud.Install(_player));
            Assert.AreEqual(new Rect(12f, 12f, 220f, 16f), HealthHud.BarRect);
            yield return null;
            Assert.AreSame(target, hud.Target);
            Assert.AreEqual(1f, hud.Fraction, 1e-4f);
            Assert.AreEqual("HEALTH 100 / 100", hud.Label);
        }

        [UnityTest]
        public IEnumerator Damage_FillsAndFlashesRed_ThenTheFlashFades()
        {
            HealthHud hud = Make(out StalkerTarget target);
            yield return null;
            Assert.AreEqual(0f, hud.DamageAlpha);
            Assert.IsTrue(target.TakeDamage(40f));
            yield return null;
            Assert.AreEqual(0.6f, hud.Fraction, 1e-4f);
            Assert.AreEqual("HEALTH 60 / 100", hud.Label);
            Assert.Greater(hud.DamageAlpha, 0.2f, "no red vignette after a hit");
            Assert.LessOrEqual(hud.DamageAlpha, HealthHud.DamageFlashAlpha + 1e-4f);
            yield return WaitRealtime(HealthHud.DamageFlashSeconds + 0.1f);
            Assert.AreEqual(0f, hud.DamageAlpha, "the vignette should be gone after 0.5 s");
        }

        [UnityTest]
        public IEnumerator Heal_TintsGreen()
        {
            HealthHud hud = Make(out StalkerTarget target);
            yield return null;
            Assert.IsTrue(target.TakeDamage(30f));
            yield return null;
            Assert.Greater(target.Heal(10f), 0f);
            yield return null;
            Assert.Greater(hud.HealAlpha, 0f, "no heal tint");
            Assert.AreEqual(0.8f, hud.Fraction, 1e-4f);
        }

        [UnityTest]
        public IEnumerator FollowsAReAddedTarget_AndGoesGreyWithout()
        {
            HealthHud hud = Make(out StalkerTarget target);
            yield return null;
            Object.Destroy(target);
            yield return null;
            yield return null;
            Assert.IsTrue(hud.Target == null, "the HUD kept a destroyed target");
            Assert.AreEqual("HEALTH --", hud.Label);
            Assert.AreEqual(0f, hud.Fraction);

            StalkerTarget fresh = _player.AddComponent<StalkerTarget>();
            yield return null;
            Assert.AreSame(fresh, hud.Target);
            Assert.IsTrue(fresh.TakeDamage(25f));
            yield return null;
            Assert.Greater(hud.DamageAlpha, 0f, "a hit on the re-added target did not flash");
            Assert.AreEqual(0.75f, hud.Fraction, 1e-4f);
        }

        [UnityTest]
        public IEnumerator HealthChanged_ReportsDamageHealAndReset()
        {
            Make(out StalkerTarget target);
            var seen = new List<(float before, float after)>();
            target.HealthChanged += (b, a) => seen.Add((b, a));
            target.TakeDamage(40f);
            target.Heal(15f);
            target.ResetHealth(0f);
            yield return null;
            Assert.AreEqual(3, seen.Count);
            Assert.AreEqual((100f, 60f), seen[0]);
            Assert.AreEqual((60f, 75f), seen[1]);
            Assert.AreEqual((75f, 100f), seen[2]);
        }
    }
}
