// Run rules: three stalker kills end the run and freeze the game, a new run starts on floor 1 with full lives and
// a fresh seed, and the per-floor difficulty curve reaches the stalker director and the level builder.
//
// Kills are dealt through the player's real StalkerTarget (the call StalkerBoss makes), with every boss disabled
// so no real strike lands mid-test.
//
// Namespace deliberately does not start with "Game." (see LevelPlayModeTests: Game.Debug shadows Debug).
using System;
using System.Collections;
using CS462.StalkerAI;
using Game.Objectives;
using Game.Run;
using LevelGen.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LevelGen.Tests.PlayMode
{
    public sealed class RunDirectorTests
    {
        const float BuildTimeoutSeconds = 30f;
        const float HookTimeoutSeconds = 10f;
        /// <summary>FirstPersonController.sprintSpeed as shipped.</summary>
        const float PlayerSprintSpeed = 8f;

        [TearDown]
        public void TearDown() { Time.timeScale = 1f; }

        // ------------------------------------------------------------------ curve (no scene)

        [Test]
        public void DifficultyCurve_UsesTheRowAtOrBelowTheFloor()
        {
            FloorDifficulty[] curve = FloorDifficulty.DefaultCurve();
            Assert.IsTrue(FloorDifficulty.TryFor(curve, 1, out FloorDifficulty f1));
            Assert.AreEqual(1, f1.stalkers, "floor 1 starts with a single stalker (tuned down for the demo)");
            Assert.AreEqual(1f, f1.stalkerSpeed, 1e-4f, "floor 1 should keep today's stalker speed");
            Assert.AreEqual(0f, f1.extraDarkRoomChance, 1e-4f, "floor 1 should keep today's darkness");

            FloorDifficulty.TryFor(curve, 3, out FloorDifficulty f3);
            Assert.AreEqual(2, f3.fromFloor, "floor 3 should use the row that starts on floor 2");
            FloorDifficulty.TryFor(curve, 4, out FloorDifficulty f4);
            Assert.AreEqual(4, f4.fromFloor, "floor 4 has its own row");
            FloorDifficulty.TryFor(curve, 99, out FloorDifficulty f99);
            Assert.AreEqual(7, f99.fromFloor, "the last row should hold for every later floor");

            // Order in the array does not matter; a floor below every row uses the earliest row.
            var shuffled = new[] { new FloorDifficulty(4, 4, 1.05f, 0.2f), new FloorDifficulty(2, 2, 0.9f, 0.1f) };
            FloorDifficulty.TryFor(shuffled, 3, out FloorDifficulty s3);
            Assert.AreEqual(2, s3.fromFloor);
            FloorDifficulty.TryFor(shuffled, 1, out FloorDifficulty s1);
            Assert.AreEqual(2, s1.fromFloor);

            Assert.IsFalse(FloorDifficulty.TryFor(null, 3, out _), "a null curve applies nothing");
            Assert.IsFalse(FloorDifficulty.TryFor(Array.Empty<FloorDifficulty>(), 3, out _), "an empty curve applies nothing");
        }

        [Test]
        public void DifficultyCurve_NeverLetsAChaseOutrunASprint()
        {
            float chase = new StalkerSettings().chaseSpeed;
            foreach (FloorDifficulty row in FloorDifficulty.DefaultCurve())
                Assert.Less(chase * row.stalkerSpeed, PlayerSprintSpeed,
                            $"from floor {row.fromFloor} a chasing stalker ({chase * row.stalkerSpeed:F2} m/s) " +
                            $"would catch a sprinting player ({PlayerSprintSpeed} m/s)");
        }

        [Test]
        public void Profile_AddsTheFloorsExtraDarkRoomChance()
        {
            LevelGenProfile p = LevelGenProfile.CreateTransientDefault();
            try
            {
                p.TryDifficultyFor(3, out FloorDifficulty row);
                Assert.AreEqual(p.darkRoomChance, p.ToSettings(1).DarkRoomChance, 1e-4, "floor 1 adds nothing");
                Assert.AreEqual(Mathf.Clamp01(p.darkRoomChance + row.extraDarkRoomChance), p.ToSettings(3).DarkRoomChance, 1e-4);
            }
            finally { Object.DestroyImmediate(p); }
        }

        // ------------------------------------------------------------------ scene

        IEnumerator LoadMain(Action<RunDirector, StalkerTarget> done)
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

            RunDirector run = null;
            deadline = Time.realtimeSinceStartup + HookTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                run = RunDirector.Instance;
                if (run != null && run.Director != null && run.Director.Target != null && run.Director.Bosses.Count > 0) break;
                yield return null;
            }
            Assert.IsNotNull(run, "no RunDirector bootstrapped in Main");
            Assert.IsNotNull(run.Director.Target, "the player has no StalkerTarget (AStarDirector.addSampleHealth off?)");
            yield return null; // one Update so the run director hooks the target's onPlayerKilled

            foreach (var boss in Object.FindObjectsByType<StalkerBoss>()) boss.enabled = false;
            done(run, run.Director.Target);
        }

        static void Kill(StalkerTarget target)
        {
            target.ResetHealth(0f); // drop the respawn protection the last kill granted
            Assert.IsTrue(target.TakeDamage(target.maxHealth * 10f), "the lethal TakeDamage was refused");
        }

        [UnityTest]
        public IEnumerator ThreeKills_EndTheRun_NewRunStartsOnFloorOne()
        {
            RunDirector run = null;
            StalkerTarget target = null;
            yield return LoadMain((r, t) => { run = r; target = t; });
            Assert.AreEqual(RunDirector.StartingLives, run.Lives);
            int firstSeed = run.RunStartSeed;
            Assert.AreEqual(run.Builder.CurrentLayout.Seed, firstSeed, "the run's first seed should be floor 1's seed");

            Kill(target);
            Assert.AreEqual(RunDirector.StartingLives - 1, run.Lives, "a kill should cost one life");
            Assert.IsFalse(run.IsRunOver);
            Assert.AreEqual(1f, Time.timeScale, "the game should go on after a kill with lives left");
            yield return null;

            Kill(target);
            Kill(target);
            Assert.AreEqual(0, run.Lives);
            Assert.IsTrue(run.IsRunOver, "the third kill should end the run");
            Assert.AreEqual(0f, Time.timeScale, "the run-over screen should freeze the game");
            Assert.AreEqual(1, run.FloorReached);

            run.StartNewRun();
            float deadline = Time.realtimeSinceStartup + BuildTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && run.Builder.CurrentLayout.Seed == firstSeed) yield return null;

            ObjectiveTracker tracker = run.Tracker;
            Assert.IsFalse(run.IsRunOver);
            Assert.AreEqual(1f, Time.timeScale, "a new run should unfreeze the game");
            Assert.AreEqual(RunDirector.StartingLives, run.Lives, "a new run should refill lives");
            Assert.AreEqual(2, run.RunNumber);
            Assert.AreEqual(1, tracker.Floor, "a new run should start on floor 1");
            Assert.AreEqual(0, tracker.KeysCollected, "a new run should start with no keys");
            Assert.AreEqual(unchecked(firstSeed + RunDirector.RunSeedStride), run.Builder.CurrentLayout.Seed,
                            "a new run should build a seed no earlier floor used");
            Assert.AreEqual(1, run.Builder.DifficultyFloor);
        }

        [UnityTest]
        public IEnumerator LaterFloor_GetsMoreAndFasterStalkers()
        {
            RunDirector run = null;
            yield return LoadMain((r, t) => run = r);
            AStarDirector director = run.Director;
            Assert.IsTrue(run.Builder.Profile.TryDifficultyFor(3, out FloorDifficulty row), "the profile has no difficulty curve");

            run.ApplyDifficulty(3);
            Assert.AreEqual(3, run.Builder.DifficultyFloor);
            Assert.AreEqual(row.stalkers, director.enemyCount);
            Assert.AreEqual(row.stalkerSpeed, director.SpeedScale, 1e-4f);
            foreach (StalkerBoss boss in director.Bosses)
                Assert.AreEqual(row.stalkerSpeed, boss.SpeedScale, 1e-4f, "live stalkers should speed up at once");

            // Rebuild the same layout: the stalkers it spawns carry the new speed, and there are at least as many.
            int before = director.Bosses.Count;
            run.Builder.Build(run.Builder.CurrentLayout.Seed);
            float deadline = Time.realtimeSinceStartup + BuildTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && director.Bosses.Count == 0) yield return null;
            yield return null;
            Assert.GreaterOrEqual(director.Bosses.Count, before);
            Assert.LessOrEqual(director.Bosses.Count, row.stalkers);
            foreach (StalkerBoss boss in director.Bosses) Assert.AreEqual(row.stalkerSpeed, boss.SpeedScale, 1e-4f);
        }
    }
}
