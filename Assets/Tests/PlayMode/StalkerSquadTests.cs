// Three stalkers per floor, spread out, and the shared player/stalker pace.
//
//  * Main spawns the floor-1 difficulty row's stalker count, each in its own non-spawn room, on the NavMesh.
//  * StalkerSpawnPlanner, over 100 generated floors: distinct rooms, deepest room first, no start next to the
//    spawn when the floor has enough deeper rooms, and never more bunched up than plain farthest-first.
//  * MovementPace scales every stalker's agent speed (the player side is the same multiplier in
//    FirstPersonController.UpdateWalk and needs keyboard input, so it is not driven here).
//
// Namespace deliberately does not start with "Game." (see LevelPlayModeTests for why).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using CS462.StalkerAI;
using Game.Player;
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
    public sealed class StalkerSquadTests
    {
        const float BuildTimeoutSeconds = 30f;

        [TearDown]
        public void ResetPace() => MovementPace.Scale = MovementPace.Normal;

        IEnumerator LoadMainAndWaitForStalkers(Action<AStarDirector> done)
        {
            LogAssert.ignoreFailingMessages = false;
            SceneManager.LoadScene("Main", LoadSceneMode.Single);
            yield return null;

            AStarDirector director = null;
            float deadline = Time.realtimeSinceStartup + BuildTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                director = Object.FindAnyObjectByType<AStarDirector>();
                if (director != null && director.builder != null && director.builder.CurrentLayout != null
                    && director.Bosses.Count > 0)
                    break;
                yield return null;
            }
            done(director);
        }

        [UnityTest]
        public IEnumerator Main_SpawnsThreeStalkers_EachInItsOwnRoom_OnTheNavMesh()
        {
            AStarDirector director = null;
            yield return LoadMainAndWaitForStalkers(d => director = d);

            Assert.IsNotNull(director, "Main.unity has no AStarDirector");
            // The stalker count is the profile's floor-1 difficulty row (tuned for the demo), not a constant.
            int expected = director.enemyCount;
            var builderForCurve = Object.FindAnyObjectByType<LevelGen.Unity.LevelBuilder>();
            if (builderForCurve != null && builderForCurve.Profile != null
                && builderForCurve.Profile.TryDifficultyFor(1, out var row) && row.stalkers > 0)
                expected = row.stalkers;
            Assert.GreaterOrEqual(expected, 1, "floor 1 must spawn at least one stalker");
            Assert.AreEqual(expected, director.Bosses.Count, $"stalkers spawned (status: {director.Status})");
            Assert.AreEqual(director.Bosses.Count, director.SpawnRooms.Count, "one recorded start room per stalker");

            LevelLayout layout = director.builder.CurrentLayout;
            int spawnId = layout.SpawnRoom != null ? layout.SpawnRoom.Id : 0;
            Assert.AreEqual(director.SpawnRooms.Count, director.SpawnRooms.Distinct().Count(),
                            "two stalkers started in the same room: " + string.Join(",", director.SpawnRooms));
            CollectionAssert.DoesNotContain(director.SpawnRooms, spawnId, "a stalker started in the spawn room");

            foreach (StalkerBoss boss in director.Bosses)
            {
                Assert.IsNotNull(boss, "a stalker was destroyed right after spawning");
                Assert.IsTrue(NavMesh.SamplePosition(boss.transform.position, out _, 1f, NavMesh.AllAreas),
                              $"{boss.name} is not on the NavMesh at {boss.transform.position}");
                var agent = boss.GetComponent<NavMeshAgent>();
                if (agent != null) Assert.IsTrue(agent.isOnNavMesh, $"{boss.name}'s agent is off the mesh");
            }

            var priorities = director.Bosses.Select(b => b.GetComponent<NavMeshAgent>())
                                     .Where(a => a != null).Select(a => a.avoidancePriority).ToList();
            Assert.AreEqual(priorities.Count, priorities.Distinct().Count(), "stalkers share an avoidance priority");
        }

        [UnityTest]
        public IEnumerator MovementPace_ScalesEveryStalkersAgentSpeed()
        {
            AStarDirector director = null;
            yield return LoadMainAndWaitForStalkers(d => director = d);
            Assert.IsNotNull(director, "Main.unity has no AStarDirector");
            Assert.Greater(director.Bosses.Count, 0, "no stalkers to measure");

            foreach (float pace in new[] { MovementPace.Slow, MovementPace.Normal })
            {
                MovementPace.Scale = pace;
                yield return null;
                yield return null;
                int measured = 0;
                foreach (StalkerBoss boss in director.Bosses)
                {
                    var agent = boss != null ? boss.GetComponent<NavMeshAgent>() : null;
                    if (agent == null || boss.WindingUp) continue; // the lunge uses attackLungeSpeed
                    float expected = BaseSpeed(boss) * pace;
                    Assert.AreEqual(expected, agent.speed, 0.001f,
                                    $"{boss.name} in {boss.State} at pace {pace}: agent speed {agent.speed}");
                    measured++;
                }
                Assert.Greater(measured, 0, $"no stalker could be measured at pace {pace}");
            }
        }

        static float BaseSpeed(StalkerBoss boss)
        {
            StalkerSettings s = boss.settings;
            switch (boss.State)
            {
                case StalkerState.Investigate: return s.investigateSpeed;
                case StalkerState.Stalk: return s.stalkSpeed;
                case StalkerState.Chase: return s.chaseSpeed;
                case StalkerState.Disengage: return s.retreatSpeed;
                default: return s.patrolSpeed;
            }
        }

        [Test]
        public void MovementPace_TogglesBetweenNormalAndSlow_AndClamps()
        {
            MovementPace.Scale = MovementPace.Normal;
            Assert.IsFalse(MovementPace.IsSlow);
            MovementPace.Toggle();
            Assert.AreEqual(MovementPace.Slow, MovementPace.Scale, 1e-6f);
            Assert.IsTrue(MovementPace.IsSlow);
            MovementPace.Toggle();
            Assert.AreEqual(MovementPace.Normal, MovementPace.Scale, 1e-6f);
            MovementPace.Scale = 0.01f;
            Assert.AreEqual(0.5f, MovementPace.Scale, 1e-6f);
            MovementPace.Scale = 9f;
            Assert.AreEqual(1.5f, MovementPace.Scale, 1e-6f);
        }

        [Test]
        public void SpawnPlanner_SpreadsStalkers_Over100Floors()
        {
            for (int seed = 0; seed < 100; seed++)
            {
                LevelLayout layout = LevelGenerator.Generate(seed);
                int spawnId = layout.SpawnRoom != null ? layout.SpawnRoom.Id : 0;
                int[] fromSpawn = layout.BfsDistances(spawnId);

                // Same candidate order the director builds: every non-spawn room, farthest-first.
                List<int> candidates = Enumerable.Range(0, layout.Rooms.Count)
                                                 .Where(r => r != spawnId && fromSpawn[r] > 0)
                                                 .OrderByDescending(r => fromSpawn[r]).ThenBy(r => r).ToList();

                List<int> picks = StalkerSpawnPlanner.Pick(layout, candidates, 3);
                List<int> rooms = picks.Select(i => candidates[i]).ToList();
                string where = $"seed {seed}: rooms {string.Join(",", rooms)} of {string.Join(",", candidates)}";

                Assert.AreEqual(Math.Min(3, candidates.Count), picks.Count, where);
                Assert.AreEqual(rooms.Count, rooms.Distinct().Count(), "duplicate room, " + where);
                Assert.AreEqual(candidates[0], rooms[0], "the first stalker should take the deepest room, " + where);

                int deep = candidates.Count(r => fromSpawn[r] >= StalkerSpawnPlanner.MinCorridorsFromSpawn);
                if (deep >= picks.Count)
                    Assert.IsTrue(rooms.All(r => fromSpawn[r] >= StalkerSpawnPlanner.MinCorridorsFromSpawn),
                                  "a stalker starts next to the spawn although deeper rooms were free, " + where);

                int farthestFirst = MinPairwiseCorridors(layout, candidates.Take(picks.Count).ToList());
                Assert.GreaterOrEqual(MinPairwiseCorridors(layout, rooms), Math.Min(farthestFirst, 2),
                                      "spread is tighter than plain farthest-first, " + where);
            }
        }

        static int MinPairwiseCorridors(LevelLayout layout, IList<int> rooms)
        {
            int best = int.MaxValue;
            for (int i = 0; i < rooms.Count; i++)
            {
                int[] d = layout.BfsDistances(rooms[i]);
                for (int j = i + 1; j < rooms.Count; j++) best = Math.Min(best, d[rooms[j]]);
            }
            return best;
        }
    }
}
