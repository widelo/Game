// The revolver on Main as a right-hand item: the player starts unarmed; walking onto the floor revolver equips it;
// Hands.Use() fires it (6 rounds on the pickup, loud, staggers a stalker, then clicks dry); walking onto a medkit
// swaps (the gun is dropped at the player's feet as a pickup with its rounds), and Use() on the medkit heals and
// empties the hand.
// Namespace deliberately does not start with "Game." (see LevelPlayModeTests for why).
using System.Collections;
using System.Linq;
using CS462.StalkerAI;
using Game.Items;
using Game.Player;
using Game.Weapons;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LevelGen.Tests.PlayMode
{
    public sealed class WeaponTests
    {
        const float BuildTimeoutSeconds = 30f;

        [UnityTest]
        public IEnumerator Main_Revolver_PickUp_Fire_Stagger_RunDry_SwapForMedkit()
        {
            LogAssert.ignoreFailingMessages = false;
            SceneManager.LoadScene("Main", LoadSceneMode.Single);
            yield return null;

            AStarDirector director = null;
            Gun gun = null;
            Hands hands = null;
            RevolverPickup revolver = null;
            float deadline = Time.realtimeSinceStartup + BuildTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                director = Object.FindAnyObjectByType<AStarDirector>();
                gun = Object.FindAnyObjectByType<Gun>();
                hands = Object.FindAnyObjectByType<Hands>();
                revolver = Object.FindObjectsByType<RevolverPickup>(FindObjectsSortMode.None).FirstOrDefault(r => !r.IsHeld);
                if (gun != null && hands != null && revolver != null && director != null && director.Bosses.Count > 0) break;
                yield return null;
            }
            Assert.IsNotNull(gun, "no Gun was installed on the player");
            Assert.IsNotNull(hands, "no Hands were installed on the player");
            Assert.AreSame(gun.gameObject, hands.gameObject, "Gun and Hands must share the player root");
            Assert.IsNotNull(revolver, "no revolver pickup on floor 1");
            var fpc = Object.FindAnyObjectByType<FirstPersonController>();
            Transform player = fpc.transform;
            Transform cam = fpc.cameraPivot;

            // 0. Unarmed start.
            Assert.IsNull(hands.Held, "the player should start with an empty right hand");
            Assert.IsFalse(gun.Armed);
            Assert.AreEqual(0, gun.Ammo);
            Assert.IsFalse(gun.Fire(), "an unarmed player fired");
            Assert.IsFalse(hands.Use(), "Use() with an empty hand did something");
            Assert.AreEqual("RIGHT HAND: empty", AmmoHud.Line(hands.Held));
            Assert.IsNotNull(gun.Held, "the held gun model was not built");
            Assert.IsFalse(gun.Held.gameObject.activeSelf, "held gun shows while unarmed");
            Assert.AreEqual(Gun.AmmoPerFloor, revolver.Ammo, "a fresh revolver holds a full cylinder");

            // 1. Walk onto the revolver: it equips.
            Vector3 spawn = player.position;
            Teleport(player, revolver.transform.position + Vector3.up * 0.05f);
            for (int i = 0; i < 10 && !ReferenceEquals(hands.Held, revolver); i++) yield return null;
            Assert.AreSame(revolver, hands.Held, "standing on the revolver did not equip it");
            Assert.IsTrue(gun.Armed);
            Assert.AreSame(revolver, gun.Drawn);
            Assert.IsTrue(gun.Held.gameObject.activeSelf, "held gun hidden while armed");
            Assert.AreEqual(0, gun.Held.gameObject.layer, "held gun must be on Default, not the hidden PlayerBody layer");
            StringAssert.StartsWith("RIGHT HAND: Revolver 6/6", AmmoHud.Line(hands.Held));
            Teleport(player, spawn);
            yield return null;
            gun.cooldown = 0f; // the test fires several rounds in one frame

            // 2. Any shot is loud; the round comes off the pickup.
            NoiseSignal? heard = null;
            System.Action<NoiseSignal> listen = s => heard = s;
            NoiseBus.Heard += listen;
            try { Assert.IsTrue(hands.Use(), "first shot did not fire"); }
            finally { NoiseBus.Heard -= listen; }
            Assert.AreEqual(Gun.AmmoPerFloor - 1, gun.Ammo);
            Assert.AreEqual(Gun.AmmoPerFloor - 1, revolver.Ammo, "ammo must live on the pickup");
            Assert.IsTrue(heard.HasValue, "the shot raised no NoiseBus signal");
            Assert.GreaterOrEqual(heard.Value.Radius, Gun.NoiseRadius - 0.01f);

            // 3. A stalker 5 m in front of the camera, in a direction with no wall in the way, gets staggered.
            Assert.Greater(director.Bosses.Count, 0, $"no stalker spawned (status: {director.Status})");
            StalkerBoss boss = director.Bosses[0];
            Vector3 eye = cam.position;
            Vector3 dir = Vector3.zero;
            for (int i = 0; i < 24 && dir == Vector3.zero; i++)
            {
                Vector3 d = Quaternion.Euler(0f, i * 15f, 0f) * Vector3.forward;
                bool blocked = false;
                foreach (var h in Physics.RaycastAll(eye, d, 6.5f, ~0, QueryTriggerInteraction.Ignore))
                    if (!h.collider.transform.IsChildOf(fpc.transform)) { blocked = true; break; }
                if (!blocked) dir = d;
            }
            Assert.AreNotEqual(Vector3.zero, dir, "no clear 6.5 m line of sight from the spawn in any direction");

            boss.transform.position = fpc.transform.position + dir * 5f;
            Physics.SyncTransforms();
            Collider bossCol = boss.GetComponentInChildren<Collider>();
            Assert.IsNotNull(bossCol, "stalker has no collider to shoot");
            cam.rotation = Quaternion.LookRotation(bossCol.bounds.center - cam.position);

            int staggered = 0;
            UnityEngine.Events.UnityAction onStag = () => staggered++;
            boss.onStaggered.AddListener(onStag);
            try { Assert.IsTrue(hands.Use(), "second shot did not fire"); }
            finally { boss.onStaggered.RemoveListener(onStag); }
            Assert.AreEqual(1, staggered, $"stalker not staggered (hit: {(gun.LastHit != null ? gun.LastHit.name : "nothing")})");
            Assert.AreEqual("STAGGERED", boss.LastAttack);
            Assert.AreSame(boss, gun.LastStaggered);
            Assert.Less(gun.RecoilSlow, 1f, "the frail player should be slowed right after a shot");

            // 4. Run it dry: 4 rounds left, then the 7th trigger pull clicks.
            for (int i = 0; i < 4; i++) Assert.IsTrue(hands.Use(), $"round {i + 3} did not fire");
            Assert.AreEqual(0, gun.Ammo);
            int dry = gun.DryFireCount;
            Assert.IsFalse(hands.Use(), "an empty gun fired");
            Assert.AreEqual(dry + 1, gun.DryFireCount, "empty trigger pull should dry-fire");
            Assert.AreEqual(0, revolver.Ammo);

            // Keep the stalkers off the player for the rest.
            foreach (var b in Object.FindObjectsByType<StalkerBoss>(FindObjectsSortMode.None)) b.enabled = false;

            // 5. Walk onto a medkit: swap. The gun lands at the player's feet as a pickup, rounds intact.
            var target = player.GetComponent<StalkerTarget>();
            if (target == null) target = player.gameObject.AddComponent<StalkerTarget>();
            float until = Time.time + 5f;
            while (target.Protected && Time.time < until) yield return null;
            Assert.IsTrue(target.TakeDamage(60f), "TakeDamage(60) was refused");
            float hurt = target.Health;

            MedkitPickup kit = Object.FindObjectsByType<MedkitPickup>(FindObjectsSortMode.None).FirstOrDefault(m => !m.Consumed && !m.IsHeld);
            if (kit == null) // this floor row places none: put one in a clear spot 3 m from the spawn
            {
                var go = new GameObject("TestMedkit");
                go.transform.position = spawn + dir * 3f;
                kit = go.AddComponent<MedkitPickup>();
                kit.Initialise(null, -1, 1.2f, 50f, null);
            }
            Teleport(player, kit.transform.position + Vector3.up * 0.05f);
            for (int i = 0; i < 10 && !ReferenceEquals(hands.Held, kit); i++) yield return null;
            Assert.AreSame(kit, hands.Held, "standing on a medkit did not swap it in");
            Assert.IsTrue(revolver != null, "the swapped-out revolver was destroyed");
            Assert.IsFalse(revolver.IsHeld, "the revolver is still held");
            Assert.IsFalse(gun.Armed);
            Assert.IsFalse(gun.Held.gameObject.activeSelf, "held gun still shows after the swap");
            Vector3 off = revolver.transform.position - player.position;
            off.y = 0f;
            Assert.LessOrEqual(off.magnitude, Hands.DropDistance + 0.05f, "the revolver was not dropped at the player's feet");
            Assert.AreEqual(0, revolver.Ammo, "a dropped gun must keep its own rounds");
            Assert.AreEqual(Hands.DroppedRootName, revolver.transform.parent != null ? revolver.transform.parent.name : null);
            yield return null;
            yield return null;
            Assert.AreSame(kit, hands.Held, "the dropped revolver was grabbed straight back");
            StringAssert.StartsWith("RIGHT HAND: Medkit", AmmoHud.Line(hands.Held));
            Assert.AreEqual(hurt, target.Health, 0.01f, "picking up a medkit must not heal by itself");

            // 6. Use the medkit: +50, the hand is empty.
            Assert.IsTrue(hands.Use(), "using the medkit did nothing");
            Assert.AreEqual(Mathf.Min(target.maxHealth, hurt + 50f), target.Health, 0.01f, "health after the medkit");
            Assert.IsNull(hands.Held, "the hand should be empty after the medkit is used");
            Assert.IsTrue(kit == null || kit.Consumed);
            Assert.AreEqual("RIGHT HAND: empty", AmmoHud.Line(hands.Held));
            yield return null;
        }

        static void Teleport(Transform player, Vector3 pos)
        {
            var cc = player.GetComponent<CharacterController>();
            bool was = cc != null && cc.enabled;
            if (cc != null) cc.enabled = false;
            player.position = pos;
            if (cc != null) cc.enabled = was;
            Physics.SyncTransforms();
        }
    }
}
