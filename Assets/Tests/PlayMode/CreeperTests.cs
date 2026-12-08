// The GDD creeper: the floor's difficulty row decides how many spawn, they stand on the NavMesh away from the spawn
// and exit rooms, and one that reaches the player hisses, detonates within the warning time and deals its damage
// through the player's StalkerTarget (a lethal blast goes through AStarDirector's normal respawn).
//
// Every stalker boss is disabled so no real strike lands mid-test.
//
// Two flows: the original one teleports the player 2 m from a creeper and stands still; the real-play one puts the
// player 6 m away with a clear line, lets the creeper WALK up, and once it hisses walks the player away at walk
// speed (what a real player does on hearing the hiss). Before the lunge fix the second flow never took damage.
// Namespace deliberately does not start with "Game." (see LevelPlayModeTests: Game.Debug shadows Debug).
using System.Collections;
using CS462.StalkerAI;
using Game.Creeper;
using Game.Player;
using Game.Run;
using LevelGen.Core;
using LevelGen.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LevelGen.Tests.PlayMode
{
    public sealed class CreeperTests
    {
        const float BuildTimeoutSeconds = 30f;
        const float SpawnTimeoutSeconds = 10f;
        const float DetonateTimeoutSeconds = 3f;
        const float TeleportDistance = 2f;
        const float ArmedTimeoutSeconds = 10f;
        const float WalkUpDistance = 6f;
        const float WalkUpTimeoutSeconds = 15f;

        sealed class Setup
        {
            public LevelBuilder Builder;
            public CreeperSpawner Spawner;
            public FirstPersonController Player;
            public StalkerTarget Target;
            public int Expected;
        }

        /// <summary>Loads Main, waits for the run, the stalkers and the creepers, disables the stalkers and checks
        /// the spawn rules. Leaves the player unprotected.</summary>
        static IEnumerator LoadAndSettle(Setup setup)
        {
            LogAssert.ignoreFailingMessages = false;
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
            Assert.IsNotNull(builder?.CurrentLayout, "level did not build");

            // RunDirector.Bind rebuilds the level (fresh creepers, fresh spawn protection): wait for it to settle.
            RunDirector run = null;
            deadline = Time.realtimeSinceStartup + SpawnTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                run = RunDirector.Instance;
                if (run != null && run.Director != null && run.Director.Target != null && run.Director.Bosses.Count > 0) break;
                yield return null;
            }
            Assert.IsNotNull(run, "no RunDirector bootstrapped in Main");
            builder = run.Builder;

            int expected = 1;
            if (builder.Profile != null && builder.Profile.TryDifficultyFor(1, out FloorDifficulty row)) expected = row.creepers;

            CreeperSpawner spawner = null;
            deadline = Time.realtimeSinceStartup + SpawnTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                spawner = CreeperSpawner.Instance;
                if (spawner != null && spawner.Creepers.Count >= expected) break;
                yield return null;
            }
            yield return null;
            Assert.IsNotNull(spawner, "no CreeperSpawner bootstrapped in Main");
            foreach (var boss in Object.FindObjectsByType<StalkerBoss>()) boss.enabled = false;

            LevelLayout layout = builder.CurrentLayout;
            Assert.AreEqual(1, builder.DifficultyFloor, "a fresh run should be on floor 1");
            Assert.AreEqual(expected, spawner.Creepers.Count, "creeper count should match the floor-1 difficulty row");

            int spawnId = layout.SpawnRoom != null ? layout.SpawnRoom.Id : 0;
            int exitId = layout.ExitRoom != null ? layout.ExitRoom.Id : -1;
            int[] bfs = layout.BfsDistances(spawnId);
            foreach (Creeper c in spawner.Creepers)
            {
                Assert.IsTrue(c.GetComponent<NavMeshAgent>().isOnNavMesh, $"{c.name} is not on the NavMesh");
                Assert.AreNotEqual(spawnId, c.HomeRoom, $"{c.name} spawned in the spawn room");
                Assert.AreNotEqual(exitId, c.HomeRoom, $"{c.name} spawned in the exit room");
                Assert.GreaterOrEqual(bfs[c.HomeRoom], CreeperSpawner.MinBfsDistance, $"{c.name} is too close to the spawn");
                Room room = layout.Rooms[c.HomeRoom];
                Vector3 centre = builder.RoomWorldCenter(room.Id);
                Vector3 p = c.transform.position;
                Assert.LessOrEqual(Mathf.Abs(p.x - centre.x), (float)room.HalfX + 0.5f, $"{c.name} is outside its room");
                Assert.LessOrEqual(Mathf.Abs(p.z - centre.z), (float)room.HalfZ + 0.5f, $"{c.name} is outside its room");
            }
            setup.Builder = builder;
            setup.Spawner = spawner;
            setup.Expected = expected;
            if (expected == 0) yield break;

            var fpc = Object.FindAnyObjectByType<FirstPersonController>();
            Assert.IsNotNull(fpc, "no player");
            StalkerTarget target = fpc.GetComponent<StalkerTarget>();
            Assert.IsNotNull(target, "the player has no StalkerTarget");
            deadline = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < deadline && target.Protected) yield return null;
            Assert.IsFalse(target.Protected, "player still under spawn protection");
            setup.Player = fpc;
            setup.Target = target;
        }

        [UnityTest]
        public IEnumerator Creepers_SpawnPerFloorRow_AndDetonateNextToThePlayer()
        {
            var setup = new Setup();
            yield return LoadAndSettle(setup);
            if (setup.Expected == 0) yield break;
            LevelBuilder builder = setup.Builder;
            CreeperSpawner spawner = setup.Spawner;
            FirstPersonController fpc = setup.Player;
            StalkerTarget target = setup.Target;

            Creeper creeper = spawner.Creepers[0];
            Assert.IsTrue(TryPointNear(creeper.transform.position, TeleportDistance, out Vector3 stand),
                          "no open NavMesh point 2 m from the creeper");
            float before = target.Health;
            bool detonated = false, protectedAtBlast = false, hitPlayer = false;
            float blastDistance = -1f;
            creeper.Detonated += c =>
            {
                detonated = true;
                protectedAtBlast = c.PlayerProtectedAtBlast; // taken before the damage (a hit arms hit invulnerability)
                blastDistance = c.PlayerDistanceAtBlast;
                hitPlayer = c.HitPlayer;
            };
            int seedAtTeleport = builder.CurrentLayout.Seed;
            Teleport(fpc.transform, stand);

            // Poll until the creeper has warned and gone (10 s budget). Timeline every 0.5 s for the failure message;
            // log the moment protection is re-armed so the next run shows who did it.
            var timeline = new System.Text.StringBuilder();
            float start = Time.time, nextSample = 0f, warnAt = -1f;
            bool wasProtected = target.Protected, sawWarn = false;
            while (creeper != null && Time.time - start < ArmedTimeoutSeconds)
            {
                float t = Time.time - start;
                CreeperState state = creeper.State;
                if (target.Protected && !wasProtected)
                    UnityEngine.Debug.Log($"[CreeperTests] protection re-armed at +{t:F2}s: health {target.Health}, creeper {state}, " +
                                          $"seed {builder.CurrentLayout.Seed} (was {seedAtTeleport}), floor {builder.DifficultyFloor}, " +
                                          $"player at {fpc.transform.position}");
                wasProtected = target.Protected;
                if (!sawWarn && (state == CreeperState.Warn || state == CreeperState.Detonate)) { sawWarn = true; warnAt = t; }
                if (t >= nextSample)
                {
                    nextSample += 0.5f;
                    timeline.Append($"\n  +{t:F1}s protected={target.Protected} state={state} health={target.Health} " +
                                    $"dist={Flat(fpc.transform.position - creeper.transform.position):F2}");
                }
                yield return null;
            }
            string log = timeline.ToString();
            Assert.IsTrue(sawWarn, "the creeper never entered Warn" + log);
            Assert.IsTrue(detonated, "the creeper never detonated" + log);
            Assert.IsTrue(creeper == null, "the creeper was not destroyed" + log);
            Assert.LessOrEqual(Time.time - start - warnAt, DetonateTimeoutSeconds, "warn-to-destroy took too long" + log);
            Assert.IsFalse(protectedAtBlast, "the player was protected at the blast (Warn should wait for it)" + log);
            Assert.LessOrEqual(blastDistance, Creeper.BlastRadius, "the player was outside the blast radius at detonation" + log);
            Assert.IsTrue(hitPlayer, "TakeDamage refused the blast" + log);

            if (before > Creeper.Damage)
                Assert.AreEqual(before - Creeper.Damage, target.Health, 1e-3f, "the blast should deal 40 damage");
            else
                Assert.AreEqual(target.maxHealth, target.Health, 1e-3f, "a lethal blast should respawn the player at full health");
        }

        [UnityTest]
        public IEnumerator Creeper_WalksUpToThePlayer_AndTheBlastLandsOnAPlayerWalkingAway()
        {
            var setup = new Setup();
            yield return LoadAndSettle(setup);
            if (setup.Expected == 0) yield break;
            FirstPersonController fpc = setup.Player;
            StalkerTarget target = setup.Target;
            Creeper creeper = setup.Spawner.Creepers[0];

            Assert.IsTrue(TryWalkUpPoint(creeper.transform.position, out Vector3 stand, out Vector3 away),
                          "no open NavMesh point ~6 m from the creeper with a clear straight line");
            float before = target.Health;
            bool detonated = false, hitPlayer = false, protectedAtBlast = false;
            float blastDistance = -1f;
            creeper.Detonated += c =>
            {
                detonated = true;
                hitPlayer = c.HitPlayer;
                protectedAtBlast = c.PlayerProtectedAtBlast;
                blastDistance = c.PlayerDistanceAtBlast;
            };
            Teleport(fpc.transform, stand);
            var cc = fpc.GetComponent<CharacterController>();
            float walk = fpc.walkSpeed * MovementPace.Scale;

            var timeline = new System.Text.StringBuilder();
            float start = Time.time, nextSample = 0f;
            bool sawApproach = false;
            while (creeper != null && Time.time - start < WalkUpTimeoutSeconds)
            {
                float t = Time.time - start;
                CreeperState state = creeper.State;
                if (state == CreeperState.Approach) sawApproach = true;
                // A real player hears the 2D hiss and walks off (not a sprint): the blast must still land.
                if (state == CreeperState.Warn && cc != null && cc.enabled)
                    cc.Move((away * walk + Vector3.down * 2f) * Time.deltaTime);
                if (t >= nextSample)
                {
                    nextSample += 0.5f;
                    timeline.Append($"\n  +{t:F1}s protected={target.Protected} state={state} health={target.Health} " +
                                    $"dist={Flat(fpc.transform.position - creeper.transform.position):F2}");
                }
                yield return null;
            }
            string log = timeline.ToString();
            Assert.IsTrue(sawApproach, "the creeper never noticed the player 6 m away" + log);
            Assert.IsTrue(detonated, "the creeper never detonated within 15 s" + log);
            Assert.IsFalse(protectedAtBlast, "the player was protected at the blast" + log);
            Assert.LessOrEqual(blastDistance, Creeper.BlastRadius, $"a walking player outran the blast ({blastDistance:F2} m)" + log);
            Assert.IsTrue(hitPlayer, "TakeDamage refused the blast" + log);
            if (before > Creeper.Damage)
                Assert.AreEqual(before - Creeper.Damage, target.Health, 1e-3f, "the blast should deal 40 damage" + log);
            else
                Assert.AreEqual(target.maxHealth, target.Health, 1e-3f, "a lethal blast should respawn the player at full health");
        }

        /// <summary>A NavMesh point ~6 m from <paramref name="from"/> with a clear straight NavMesh line to it, preferring
        /// one with 4 m of open floor further away (so the walk-off is real). <paramref name="away"/>: flat unit vector.</summary>
        static bool TryWalkUpPoint(Vector3 from, out Vector3 point, out Vector3 away)
        {
            Vector3 fallback = from, fallbackAway = Vector3.forward;
            bool haveFallback = false;
            foreach (float distance in new[] { WalkUpDistance, 5.5f, 5f })
            for (int i = 0; i < 24; i++)
            {
                float a = i * Mathf.PI * 2f / 24f;
                var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                if (!NavMesh.SamplePosition(from + dir * distance, out NavMeshHit hit, 0.4f, NavMesh.AllAreas)) continue;
                if (NavMesh.Raycast(from, hit.position, out _, NavMesh.AllAreas)) continue; // blocked
                Vector3 flat = hit.position - from; flat.y = 0f;
                if (flat.magnitude < Creeper.SenseRange - 2.5f || flat.magnitude > Creeper.SenseRange - 0.5f) continue;
                Vector3 dirAway = flat.normalized;
                if (!NavMesh.Raycast(hit.position, hit.position + dirAway * 4f, out _, NavMesh.AllAreas))
                {
                    point = hit.position; away = dirAway;
                    return true;
                }
                if (!haveFallback) { fallback = hit.position; fallbackAway = dirAway; haveFallback = true; }
            }
            point = fallback; away = fallbackAway;
            return haveFallback;
        }

        static bool TryPointNear(Vector3 from, float distance, out Vector3 point)
        {
            for (int i = 0; i < 16; i++)
            {
                float a = i * Mathf.PI * 2f / 16f;
                Vector3 candidate = from + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * distance;
                if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 0.4f, NavMesh.AllAreas)) continue;
                if (NavMesh.Raycast(from, hit.position, out _, NavMesh.AllAreas)) continue; // blocked
                Vector3 flat = hit.position - from; flat.y = 0f;
                if (flat.magnitude > Creeper.WarnRange - 0.1f) continue;
                point = hit.position;
                return true;
            }
            point = from;
            return false;
        }

        static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        static void Teleport(Transform player, Vector3 floorPoint)
        {
            var cc = player.GetComponent<CharacterController>();
            bool was = cc != null && cc.enabled;
            if (cc != null) cc.enabled = false;
            player.position = floorPoint + Vector3.up * 1.1f;
            if (cc != null) cc.enabled = was;
            Physics.SyncTransforms();
        }
    }
}
