// Play-mode tests of the per-floor items: medkit and trip wire counts follow the floor-1 difficulty row, one
// revolver is placed, a medkit is picked up into the right hand and heals 50 on Hands.Use() (and stays in the hand
// at full health), and walking through a trip wire fires it and raises NoiseBus.Heard.
// The player is moved by TELEPORTING (no input from a test); the enemies are switched off first so a catch cannot
// move the player mid-test.
//
// Namespace deliberately does not start with "Game." (see LevelPlayModeTests for why).
using System.Collections;
using System.Linq;
using CS462.StalkerAI;
using Game.Items;
using LevelGen.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace LevelGen.Tests.PlayMode
{
    public sealed class ItemTests
    {
        const float BuildTimeoutSeconds = 30f;

        [UnityTest]
        public IEnumerator Medkits_Heal_And_TripWires_MakeNoise()
        {
            SceneManager.LoadScene("Main", LoadSceneMode.Single);
            yield return null;

            LevelBuilder builder = null;
            float deadline = Time.realtimeSinceStartup + BuildTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                builder = Object.FindAnyObjectByType<LevelBuilder>();
                if (builder != null && builder.CurrentLayout != null) break;
                yield return null;
            }
            Assert.IsNotNull(builder, "no LevelBuilder in Main.unity");
            Assert.IsNotNull(builder.CurrentLayout, "LevelBuilder produced no layout");

            ItemSpawner spawner = ItemSpawner.Install();
            Assert.IsNotNull(spawner, "ItemSpawner did not install");
            // Let any start-of-run rebuild settle, then read what is in the scene.
            yield return new WaitForSeconds(0.5f);

            foreach (string name in new[] { "Enemies", "AStarEnemies" })
            {
                var enemies = GameObject.Find(name);
                if (enemies != null) enemies.SetActive(false);
            }

            Assert.AreEqual(1, builder.DifficultyFloor, "test expects floor 1");
            Assert.IsTrue(builder.Profile.TryDifficultyFor(1, out FloorDifficulty row), "profile has no difficulty curve");
            var medkits = Object.FindObjectsByType<MedkitPickup>(FindObjectsSortMode.None).Where(m => !m.Consumed).ToArray();
            var wires = Object.FindObjectsByType<TripWire>(FindObjectsSortMode.None).Where(w => !w.IsTripped).ToArray();
            Assert.AreEqual(row.medkits, medkits.Length, "medkits on floor 1");
            Assert.AreEqual(row.tripwires, wires.Length, "trip wires on floor 1");
            Assert.AreEqual(spawner.revolvers, spawner.Revolvers.Count, "revolvers on floor 1");

            var fpc = Object.FindAnyObjectByType<Game.Player.FirstPersonController>();
            Assert.IsNotNull(fpc, "no FirstPersonController");
            fpc.SetLocked(false);
            Transform player = fpc.transform;
            // Disabling AStarEnemies runs AStarDirector.OnDisable, which Destroy()s the StalkerTarget it added to the
            // player (deferred to the end of the frame). Let that happen, then give the player a target of its own.
            yield return null;
            var target = player.GetComponent<StalkerTarget>();
            if (target == null) target = player.gameObject.AddComponent<StalkerTarget>();
            yield return null;
            Assert.IsTrue(target != null, "no StalkerTarget on the player root");
            Hands hands = player.GetComponent<Hands>();
            Assert.IsNotNull(hands, "no Hands on the player");
            Assert.IsNull(hands.Held, "the right hand should start empty");

            // ---- medkit: picked up into the hand, Use() heals 50 ----
            if (medkits.Length > 0)
            {
                float until = Time.time + 5f;
                while (target.Protected && Time.time < until) yield return null;
                Assert.IsTrue(target.TakeDamage(60f), "TakeDamage(60) was refused");
                float before = target.Health;
                MedkitPickup kit = medkits[0];
                Vector3 k = kit.transform.position;
                Teleport(player, k + Vector3.up * 0.1f);
                for (int i = 0; i < 10 && !ReferenceEquals(hands.Held, kit); i++) yield return null;
                Assert.AreSame(kit, hands.Held, "standing on a medkit did not put it in the right hand");
                Assert.AreEqual(before, target.Health, 0.01f, "the medkit healed on contact (it should wait for Use)");
                Assert.IsTrue(hands.Use(), "Use() on the medkit did nothing");
                Assert.AreEqual(Mathf.Min(target.maxHealth, before + 50f), target.Health, 0.01f, "health after the medkit");
                Assert.IsTrue(kit == null || kit.Consumed, "medkit was not consumed");
                Assert.IsNull(hands.Held, "the hand should be empty after the medkit is used");

                // At full health a medkit stays in the hand.
                if (medkits.Length > 1)
                {
                    target.ResetHealth(0f);
                    MedkitPickup spare = medkits[1];
                    Vector3 s = spare.transform.position;
                    Teleport(player, s + Vector3.up * 0.1f);
                    for (int i = 0; i < 10 && !ReferenceEquals(hands.Held, spare); i++) yield return null;
                    Assert.AreSame(spare, hands.Held, "standing on the second medkit did not equip it");
                    Assert.IsFalse(hands.Use(), "a medkit was used at full health");
                    Assert.IsTrue(spare != null && !spare.Consumed && ReferenceEquals(hands.Held, spare),
                                  "a medkit at full health should stay in the hand");
                }
            }

            // ---- trip wire ----
            if (wires.Length > 0)
            {
                TripWire wire = wires[0];
                bool heard = false;
                System.Action<NoiseSignal> onHeard = sig => { if (sig.Source == wire.transform) heard = true; };
                NoiseBus.Heard += onHeard;
                try
                {
                    Vector3 run = wire.RunDirection;
                    Vector3 start = wire.transform.position - run * 1f;
                    // Settle on the near side first (far teleports are ignored by the crossing test), then walk across.
                    Teleport(player, start + Vector3.up * 0.05f);
                    yield return null;
                    yield return null;
                    Assert.IsFalse(wire.IsTripped, "wire fired before the player crossed it");
                    for (int i = 0; i <= 8; i++)
                    {
                        Teleport(player, start + run * (2f * i / 8f) + Vector3.up * 0.05f);
                        yield return null;
                    }
                    yield return null;
                    Assert.IsTrue(wire.IsTripped, "walking through the trip wire did not fire it");
                    Assert.IsTrue(heard, "the trip wire raised no NoiseBus.Heard");
                }
                finally { NoiseBus.Heard -= onHeard; }
            }
        }

        static void Teleport(Transform player, Vector3 pos)
        {
            var cc = player.GetComponent<CharacterController>();
            bool was = cc != null && cc.enabled;
            if (cc != null) cc.enabled = false;
            player.position = pos;
            if (cc != null) cc.enabled = was;
        }
    }
}
