// Play-mode proof that a landed stalker hit shows the jumpscare and plays its scream, that the overlay clears
// itself after about a second, and that the lethal hit (which respawns the player) shows it too. The hit is
// dealt through the player's real StalkerTarget, the same call StalkerBoss makes; every boss is disabled first
// so no real strike lands mid-test.
//
// Namespace deliberately does not start with "Game." (see LevelPlayModeTests: Game.Debug shadows Debug).
using System;
using System.Collections;
using CS462.StalkerAI;
using Game.Jumpscare;
using LevelGen.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LevelGen.Tests.PlayMode
{
    public sealed class JumpscareTests
    {
        const float BuildTimeoutSeconds = 30f;
        const float HookTimeoutSeconds = 5f;
        const float ClearedAfterSeconds = 1.6f;
        const string MissingArt = "no jumpscare art at Resources/Jumpscare/jumpscare (Assets/Art/Resources/Jumpscare/jumpscare.png); " +
                                  "run CS462 > Render Jumpscare PNG (-executeMethod Game.Editor.JumpscareArt.Render) first";

        /// <summary>Loads Main, waits for the level, the overlay and its hook onto the player's target, and silences every boss.</summary>
        IEnumerator LoadMainAndHook(Action<AStarDirector, StalkerTarget> done)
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

            AStarDirector director = null;
            StalkerTarget target = null;
            deadline = Time.realtimeSinceStartup + HookTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                director = Object.FindAnyObjectByType<AStarDirector>();
                target = director != null && director.Target != null ? director.Target : Object.FindAnyObjectByType<StalkerTarget>();
                JumpscareOverlay overlay = JumpscareOverlay.Instance;
                if (overlay != null && target != null && overlay.Target == target) break;
                yield return null;
            }
            Assert.IsNotNull(JumpscareOverlay.Instance, "no JumpscareOverlay bootstrapped");
            Assert.IsNotNull(target, "the player has no StalkerTarget (AStarDirector.addSampleHealth off?)");
            Assert.AreSame(target, JumpscareOverlay.Instance.Target, "the overlay never hooked the player's StalkerTarget");

            foreach (var boss in Object.FindObjectsByType<StalkerBoss>()) boss.enabled = false;

            // A hit from an earlier test or the load itself must have finished, so the next trigger is observable.
            deadline = Time.realtimeSinceStartup + ClearedAfterSeconds;
            while (JumpscareOverlay.Instance.IsShowing && Time.realtimeSinceStartup < deadline) yield return null;
            done(director, target);
        }

        [UnityTest]
        public IEnumerator StalkerHit_ShowsJumpscare_PlaysScream_ThenClears()
        {
            StalkerTarget target = null;
            yield return LoadMainAndHook((d, t) => target = t);
            JumpscareOverlay overlay = JumpscareOverlay.Instance;
            Assert.IsFalse(overlay.IsShowing, "a jumpscare was still showing before the test hit");

            // The director grants spawn protection when the stalkers spawn; drop it so the hit lands.
            target.ResetHealth(0f);
            float hitAt = Time.unscaledTime;
            Assert.IsTrue(target.TakeDamage(1f), "TakeDamage(1) was refused (target protected or dead)");
            FireStalkerStrike(); // the scare keys off the stalker's strike event, not the generic hit
            Assert.IsTrue(target.Alive, "a 1 point hit should not be lethal");

            for (int frame = 0; frame < 2 && !(overlay.IsShowing && overlay.ScreamSource.isPlaying); frame++) yield return null;
            Assert.IsTrue(overlay.IsShowing, "the jumpscare did not show within 2 frames of the hit");
            Assert.GreaterOrEqual(overlay.LastTriggeredAt, hitAt, "LastTriggeredAt was not updated by the hit");
            Assert.IsNotNull(overlay.Scream, "no scream clip was synthesized");
            Assert.IsNotNull(overlay.ScreamSource, "no scream AudioSource");
            Assert.AreSame(overlay.Scream, overlay.ScreamSource.clip, "the scream source holds the wrong clip");
            Assert.IsTrue(overlay.ScreamSource.isPlaying, "the scream AudioSource is not playing");
            Assert.LessOrEqual(overlay.ScreamSource.volume, 1f, "scream volume above full scale");
            Assert.IsNotNull(overlay.Image, MissingArt);

            yield return new WaitForSecondsRealtime(ClearedAfterSeconds);
            Assert.IsFalse(overlay.IsShowing, $"the jumpscare was still showing {ClearedAfterSeconds} s after the hit");
        }

        [UnityTest]
        public IEnumerator LethalHit_StillShowsJumpscare_AndPlayerRespawns()
        {
            AStarDirector director = null;
            StalkerTarget target = null;
            yield return LoadMainAndHook((d, t) => { director = d; target = t; });
            Assert.IsNotNull(director, "Main.unity has no AStarDirector");
            Assert.IsTrue(director.respawnOnDefeat, "Main's AStarDirector has respawnOnDefeat off; the respawn half cannot be checked");
            JumpscareOverlay overlay = JumpscareOverlay.Instance;

            target.ResetHealth(0f);
            float hitAt = Time.unscaledTime;
            Assert.IsTrue(target.TakeDamage(target.maxHealth * 10f), "the lethal TakeDamage was refused (target protected or dead)");
            FireStalkerStrike();

            // onHit fires before AStarDirector.OnDefeated respawns the player and refills health, all inside TakeDamage.
            Assert.IsTrue(overlay.IsShowing, "the lethal hit did not show the jumpscare");
            Assert.GreaterOrEqual(overlay.LastTriggeredAt, hitAt, "LastTriggeredAt was not updated by the lethal hit");
            Assert.IsTrue(target.Alive, "the player was not respawned after the lethal hit");
            Assert.AreEqual(target.maxHealth, target.Health, 0.001f, "health was not refilled by the respawn");

            yield return null;
            Assert.IsTrue(overlay.IsShowing, "the jumpscare vanished one frame after the lethal hit");
            Assert.IsTrue(overlay.ScreamSource.isPlaying, "the scream AudioSource is not playing after the lethal hit");
            Assert.AreSame(target, overlay.Target, "the respawn unhooked the overlay from the player's target");

            yield return new WaitForSecondsRealtime(ClearedAfterSeconds);
            Assert.IsFalse(overlay.IsShowing, $"the jumpscare was still showing {ClearedAfterSeconds} s after the lethal hit");
        }
        /// <summary>Simulates the stalker landing its strike: the event JumpscareOverlay listens to.</summary>
        static void FireStalkerStrike()
        {
            var bosses = Object.FindObjectsByType<StalkerBoss>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            if (bosses.Length == 0) Assert.Inconclusive("no StalkerBoss in the scene to strike with");
            bosses[0].onAttackHit.Invoke();
        }

    }
}
