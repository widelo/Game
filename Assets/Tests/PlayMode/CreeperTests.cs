// The GDD creeper: the floor's difficulty row decides how many spawn, they stand on the NavMesh away from the spawn
// and exit rooms, and one that reaches the player hisses, detonates within the warning time and deals its damage
// through the player's StalkerTarget (a lethal blast goes through AStarDirector's normal respawn).
//
// Every stalker boss is disabled so no real strike lands mid-test.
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

        [UnityTest]
        public IEnumerator Creepers_SpawnPerFloorRow_AndDetonateNextToThePlayer()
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
            if (expected == 0) yield break;

            var fpc = Object.FindAnyObjectByType<FirstPersonController>();
            Assert.IsNotNull(fpc, "no player");
            StalkerTarget target = fpc.GetComponent<StalkerTarget>();
            Assert.IsNotNull(target, "the player has no StalkerTarget");
            deadline = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < deadline && target.Protected) yield return null;
            Assert.IsFalse(target.Protected, "player still under spawn protection");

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
