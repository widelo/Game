// The stall gun on Main: 6 rounds, a shot is loud (NoiseBus), a hit staggers a stalker, and an empty gun clicks.
// Namespace deliberately does not start with "Game." (see LevelPlayModeTests for why).
using System.Collections;
using CS462.StalkerAI;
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
        public IEnumerator Main_Gun_FiresLoud_StaggersStalker_AndRunsDry()
        {
            LogAssert.ignoreFailingMessages = false;
            SceneManager.LoadScene("Main", LoadSceneMode.Single);
            yield return null;

            AStarDirector director = null;
            Gun gun = null;
            float deadline = Time.realtimeSinceStartup + BuildTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                director = Object.FindAnyObjectByType<AStarDirector>();
                gun = Object.FindAnyObjectByType<Gun>();
                if (gun != null && director != null && director.Bosses.Count > 0) break;
                yield return null;
            }
            Assert.IsNotNull(gun, "no Gun was installed on the player");
            Assert.AreEqual(Gun.AmmoPerFloor, gun.Ammo, "a new floor starts with a full cylinder");
            Assert.IsNotNull(gun.Held, "the held gun model was not built");
            Assert.AreEqual(0, gun.Held.gameObject.layer, "held gun must be on Default, not the hidden PlayerBody layer");
            gun.cooldown = 0f; // the test fires several rounds in one frame

            // 1. Any shot is loud.
            NoiseSignal? heard = null;
            System.Action<NoiseSignal> listen = s => heard = s;
            NoiseBus.Heard += listen;
            try { Assert.IsTrue(gun.Fire(), "first shot did not fire"); }
            finally { NoiseBus.Heard -= listen; }
            Assert.AreEqual(Gun.AmmoPerFloor - 1, gun.Ammo);
            Assert.IsTrue(heard.HasValue, "the shot raised no NoiseBus signal");
            Assert.GreaterOrEqual(heard.Value.Radius, Gun.NoiseRadius - 0.01f);

            // 2. A stalker 5 m in front of the camera, in a direction with no wall in the way, gets staggered.
            Assert.Greater(director.Bosses.Count, 0, $"no stalker spawned (status: {director.Status})");
            StalkerBoss boss = director.Bosses[0];
            var fpc = Object.FindAnyObjectByType<FirstPersonController>();
            Transform cam = fpc.cameraPivot;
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

            Vector3 feet = fpc.transform.position + dir * 5f;
            boss.transform.position = feet;
            Physics.SyncTransforms();
            Collider bossCol = boss.GetComponentInChildren<Collider>();
            Assert.IsNotNull(bossCol, "stalker has no collider to shoot");
            cam.rotation = Quaternion.LookRotation(bossCol.bounds.center - cam.position);

            int staggered = 0;
            UnityEngine.Events.UnityAction onStag = () => staggered++;
            boss.onStaggered.AddListener(onStag);
            try { Assert.IsTrue(gun.Fire(), "second shot did not fire"); }
            finally { boss.onStaggered.RemoveListener(onStag); }
            Assert.AreEqual(1, staggered, $"stalker not staggered (hit: {(gun.LastHit != null ? gun.LastHit.name : "nothing")})");
            Assert.AreEqual("STAGGERED", boss.LastAttack);
            Assert.AreSame(boss, gun.LastStaggered);
            Assert.Less(gun.RecoilSlow, 1f, "the frail player should be slowed right after a shot");

            // 3. Run it dry: 4 rounds left, then the 7th trigger pull clicks.
            for (int i = 0; i < 4; i++) Assert.IsTrue(gun.Fire(), $"round {i + 3} did not fire");
            Assert.AreEqual(0, gun.Ammo);
            int dry = gun.DryFireCount;
            Assert.IsFalse(gun.Fire(), "an empty gun fired");
            Assert.AreEqual(dry + 1, gun.DryFireCount, "empty trigger pull should dry-fire");
            Assert.AreEqual(0, gun.Ammo);

            // 4. A new floor refills it.
            gun.Refill();
            Assert.AreEqual(Gun.AmmoPerFloor, gun.Ammo);
            yield return null;
        }
    }
}
