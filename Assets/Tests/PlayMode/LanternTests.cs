// Play-mode proof of the lantern loop: Main gets a LanternSystem on the player, full of the floor row's oil;
// oil burns; low oil speeds the stalkers up and shrinks the held light; the lantern sits in the LEFT hand; an oil
// can is picked up into the right hand and Hands.Use() pours it in.
//
// Namespace deliberately does not start with "Game." (see LevelPlayModeTests: Game.Debug shadows Debug).
using System.Collections;
using CS462.StalkerAI;
using Game.Items;
using Game.Lantern;
using Game.Player;
using LevelGen.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace LevelGen.Tests.PlayMode
{
    public sealed class LanternTests
    {
        const float BuildTimeoutSeconds = 30f;

        [UnityTest]
        public IEnumerator Lantern_Burns_ScalesStalkers_AndRefillsFromCan()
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
            Assert.IsNotNull(builder?.CurrentLayout, "level did not build");
            yield return null;
            yield return null;

            // Keep stalkers from catching the player (a caught player rebuilds the floor and refills the oil).
            foreach (var boss in Object.FindObjectsByType<StalkerBoss>()) boss.enabled = false;

            var lantern = Object.FindAnyObjectByType<LanternSystem>();
            Assert.IsNotNull(lantern, "no LanternSystem installed on the player");
            Assert.IsNotNull(lantern.GetComponent<FirstPersonController>(), "LanternSystem is not on the player");

            float expected = LanternSystem.DefaultMaxOil;
            if (builder.Profile.TryDifficultyFor(builder.DifficultyFloor, out FloorDifficulty row) && row.lanternOilSeconds > 0f)
                expected = row.lanternOilSeconds;
            Assert.AreEqual(expected, lantern.MaxOil, 0.001f, "MaxOil is not the floor row's lanternOilSeconds");
            Assert.That(lantern.Oil, Is.InRange(expected - 5f, expected), "Oil did not start full at the row value");

            // Burn.
            float before = lantern.Oil;
            yield return new WaitForSeconds(2f);
            Assert.Less(lantern.Oil, before - 1f, "oil did not burn over 2 s");

            // Held lantern visible to the first-person camera.
            Assert.IsNotNull(lantern.Held, "no HeldLantern");
            Assert.AreEqual(0, lantern.Held.gameObject.layer, "held lantern must be on the Default layer");
            var cam = lantern.GetComponentInChildren<Camera>();
            if (cam != null) Assert.AreNotEqual(0, cam.cullingMask & 1, "first-person camera culls the Default layer");
            Transform pivot = lantern.GetComponent<FirstPersonController>().cameraPivot;
            Assert.Less(pivot.InverseTransformPoint(lantern.Held.transform.position).x, 0f, "the lantern belongs in the LEFT hand");

            // Low oil: faster stalkers, smaller light.
            lantern.Oil = lantern.MaxOil * 0.1f;
            yield return null;
            Assert.Greater(StalkerBoss.ExternalSpeedScale, 1.3f, "low oil did not speed the stalkers up");
            Assert.Less(lantern.Held.PointLight.range, 5f, "low oil did not shrink the held light");

            // Oil can.
            OilCanPickup can = lantern.OilCans.Count > 0 ? lantern.OilCans[0] : null;
            if (can == null) // this floor row places none: drop one beside the player to test the pickup itself
                can = OilCanPickup.Create(null, lantern.transform.position + new Vector3(4f, 0f, 0f), lantern);
            OilCanItem item = can.GetComponent<OilCanItem>();
            Assert.IsNotNull(item, "oil can is not a right-hand item");
            Hands hands = lantern.GetComponent<Hands>();
            Assert.IsNotNull(hands, "no Hands on the player");
            float low = lantern.Oil;
            Vector3 at = can.transform.position;
            Teleport(lantern.transform, new Vector3(at.x, at.y + 0.05f, at.z));
            for (int i = 0; i < 10 && !ReferenceEquals(hands.Held, item); i++) yield return null;
            Assert.AreSame(item, hands.Held, "standing on an oil can did not put it in the right hand");
            Assert.LessOrEqual(lantern.Oil, low + 0.01f, "the oil can refilled on contact (it should wait for Use)");
            Assert.IsFalse(can.Collected);
            low = lantern.Oil;
            Assert.IsTrue(hands.Use(), "Use() on the oil can did nothing");
            Assert.Greater(lantern.Oil, low + 30f, "using the oil can did not refill the lantern");
            Assert.IsTrue(can == null || can.Collected, "oil can was not collected");
            Assert.IsNull(hands.Held, "the hand should be empty after the can is poured");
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
