// The look-and-feel layer: keys float and sparkle and hum louder as the player closes in, the intro chat message
// types itself out, every floor gets a message of its own that the pixel font covers and the box fits, and the
// stalkers' meshes undulate instead of swaying rigidly.
//
// Namespace deliberately does not start with "Game." (see LevelPlayModeTests: Game.Debug shadows Debug).
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using CS462.StalkerAI;
using Game.Audio;
using Game.Enemy;
using Game.Objectives;
using Game.Run;
using LevelGen.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace LevelGen.Tests.PlayMode
{
    public sealed class GameFeelTests
    {
        const float BuildTimeoutSeconds = 30f;

        // ------------------------------------------------------------------ no scene

        [Test]
        public void PixelFont_DrawsEveryLetterOfTheIntro()
        {
            foreach (char c in RunDirector.IntroMessage + RunDirector.IntroSender + ":_")
                Assert.IsTrue(PixelFont.Has(c), $"the pixel font has no glyph for '{c}'");
            foreach (char c in PixelFont.Supported)
            {
                string[] rows = PixelFont.Rows(c);
                Assert.AreEqual(PixelFont.GlyphHeight, rows.Length, $"'{c}' rows");
                foreach (string row in rows) Assert.AreEqual(PixelFont.GlyphWidth, row.Length, $"'{c}' row width");
            }
            Assert.IsNotNull(PixelFont.Atlas);
            Assert.AreEqual(FilterMode.Point, PixelFont.Atlas.filterMode, "a blurred atlas would not look pixelated");
        }

        [Test]
        public void PixelFont_WrapKeepsLinesInsideTheBox()
        {
            List<string> lines = PixelFont.Wrap(RunDirector.IntroMessage.ToUpperInvariant(), ChatPrompt.Columns);
            Assert.Greater(lines.Count, 1);
            foreach (string line in lines) Assert.LessOrEqual(line.Length, ChatPrompt.Columns, line);
            Assert.AreEqual(RunDirector.IntroMessage.ToUpperInvariant(), string.Join(" ", lines), "wrapping lost or changed text");
            Assert.That(PixelFont.Wrap(new string('X', 70), 30).Select(l => l.Length), Is.EqualTo(new[] { 30, 30, 10 }));
        }

        [Test]
        public void FloorMessages_UseOnlyPixelFontGlyphs_AndFitTheBox()
        {
            int count = 0;
            foreach (string template in FloorMessages.Templates)
            {
                count++;
                string text = template.Replace(FloorMessages.FloorToken, "123");
                foreach (char c in text)
                    Assert.IsTrue(PixelFont.Has(c), $"the pixel font has no glyph for '{c}' in: {text}");
                int lines = PixelFont.Wrap(text.ToUpperInvariant(), ChatPrompt.Columns).Count;
                Assert.LessOrEqual(lines, 4, $"wraps to {lines} lines, more than the box shows: {text}");
            }
            Assert.Greater(count, FloorMessages.AuthoredCount, "there should be late-floor lines after the authored ones");
        }

        [Test]
        public void FloorMessages_CoverEveryFloor()
        {
            Assert.AreEqual(RunDirector.IntroMessage, FloorMessages.For(1), "floor 1 must keep the intro line");
            Assert.AreEqual(FloorMessages.For(1), FloorMessages.For(0), "floors below 1 should count as floor 1");
            for (int n = 1; n <= 60; n++)
            {
                string text = FloorMessages.For(n);
                Assert.IsFalse(string.IsNullOrEmpty(text), $"floor {n} has no message");
                Assert.IsFalse(text.Contains("{"), $"floor {n} kept an unreplaced token: {text}");
                Assert.AreEqual(text, FloorMessages.For(n), $"floor {n}'s message is not the same every time");
                Assert.AreNotEqual(text, FloorMessages.For(n + 1), $"floors {n} and {n + 1} get the same message");
            }
        }

        [Test]
        public void KeyShimmer_LoopsWithoutASeam()
        {
            AudioClip clip = ProceduralClips.KeyShimmerLoop();
            Assert.AreEqual(2, clip.channels);
            var d = new float[clip.samples * 2];
            clip.GetData(d, 0);
            float peak = d.Max(x => Mathf.Abs(x));
            Assert.Greater(peak, 0.1f, "the shimmer is silent");
            // The jump from the last frame back to the first must look like an ordinary step inside the clip: no
            // bigger than the 99th-percentile sample-to-sample step (a seam would be a click far above that).
            var steps = new List<float>(d.Length / 2);
            for (int i = 2; i < d.Length; i += 2) steps.Add(Mathf.Abs(d[i] - d[i - 2]));
            steps.Sort();
            float p99 = steps[(int)(steps.Count * 0.99f)];
            float seam = Mathf.Max(Mathf.Abs(d[0] - d[d.Length - 2]), Mathf.Abs(d[1] - d[d.Length - 1]));
            Assert.LessOrEqual(seam, p99, $"loop seam step {seam:F4} vs 99th-percentile in-clip step {p99:F4}");
        }

        // ------------------------------------------------------------------ scene

        static IEnumerator LoadMain()
        {
            LogAssert.ignoreFailingMessages = false;
            SceneManager.LoadScene("Main", LoadSceneMode.Single);
            yield return null;
            float deadline = Time.realtimeSinceStartup + BuildTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                var builder = Object.FindAnyObjectByType<LevelBuilder>();
                var tracker = Object.FindAnyObjectByType<ObjectiveTracker>();
                if (builder != null && builder.CurrentLayout != null && tracker != null && tracker.Keys.Count > 0) break;
                yield return null;
            }
            Assert.Greater(Object.FindAnyObjectByType<ObjectiveTracker>()?.Keys.Count ?? 0, 0, "no keys spawned");
        }

        static void StopEnemies()
        {
            foreach (var boss in Object.FindObjectsByType<StalkerBoss>()) boss.enabled = false;
            foreach (string name in new[] { "Enemies", "AStarEnemies" })
            {
                var enemies = GameObject.Find(name);
                if (enemies != null) enemies.SetActive(false);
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

        [UnityTest]
        public IEnumerator Keys_FloatAndSparkle_WithoutMovingTheirPickupPoint()
        {
            yield return LoadMain();
            KeyPickup key = Object.FindAnyObjectByType<ObjectiveTracker>().Keys[0];
            Vector3 root = key.transform.position;
            Transform sparkles = key.transform.Find("Sparkles");
            Assert.IsNotNull(sparkles, "the key has no sparkles");
            Assert.Greater(sparkles.childCount, 3);

            float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
            float end = Time.time + 1f / KeyPickup.BobHz + 0.2f; // one full float cycle
            while (Time.time < end)
            {
                yield return null;
                lo = Mathf.Min(lo, key.Visual.localPosition.y);
                hi = Mathf.Max(hi, key.Visual.localPosition.y);
            }
            Assert.Greater(hi - lo, 1.6f * KeyPickup.BobAmplitude, "the key does not float up and down");
            Assert.LessOrEqual(hi - lo, 2f * KeyPickup.BobAmplitude + 1e-3f, "the key floats further than it should");
            Assert.AreEqual(root, key.transform.position, "floating must not move the pickup point");
        }

        [UnityTest]
        public IEnumerator KeyHum_SwellsAsThePlayerClosesIn_AndStopsOnPickup()
        {
            yield return LoadMain();
            StopEnemies();
            var hum = AudioDirector.Instance != null ? AudioDirector.Instance.KeyShimmer : null;
            Assert.IsNotNull(hum, "no KeyShimmerAudio on the audio director");

            Assert.AreEqual(0f, hum.VolumeAt(hum.range + 1f), 1e-5f, "audible beyond range");
            Assert.AreEqual(hum.maxVolume, hum.VolumeAt(0.5f), 1e-5f, "not full volume up close");
            float mid = hum.VolumeAt((hum.range + hum.fullVolumeDistance) * 0.5f);
            Assert.That(mid, Is.GreaterThan(0f).And.LessThan(hum.maxVolume * 0.5f), "the fade should ease in");

            var fpc = Object.FindAnyObjectByType<Game.Player.FirstPersonController>();
            fpc.SetLocked(false);
            ObjectiveTracker tracker = Object.FindAnyObjectByType<ObjectiveTracker>();
            KeyPickup key = tracker.Keys[0];
            Vector3 k = key.transform.position;
            // Just outside the pickup radius, at floor level.
            Teleport(fpc.transform, new Vector3(k.x + tracker.keyPickupRadius + 0.4f, 0.05f, k.z));
            yield return new WaitForSeconds(0.6f);
            Assert.AreEqual(tracker.Keys.Count, hum.VoiceCount, "every key should have its own hum");
            Assert.Greater(hum.LoudestVolume, hum.maxVolume * 0.5f, "standing beside a key, its hum should be loud");

            key.Collect();
            yield return new WaitForSeconds(hum.fadeOutSeconds + 0.4f);
            Assert.AreEqual(tracker.Keys.Count(x => x != null && !x.Collected), hum.VoiceCount,
                            "a collected key's hum should fade out and be removed");
        }

        [UnityTest]
        public IEnumerator IntroMessage_TypesOutOnFloorOne()
        {
            yield return LoadMain();
            StopEnemies();
            RunDirector run = RunDirector.Instance;
            Assert.IsNotNull(run, "no RunDirector");
            ChatPrompt chat = run.Chat;
            Assert.IsNotNull(chat, "no chat prompt");
            Assert.IsTrue(chat.IsShowing, "the intro message was not queued on floor 1");
            Assert.AreEqual(RunDirector.IntroMessage, chat.Text);

            float deadline = Time.time + RunDirector.IntroDelay + 8f;
            int halfway = -1;
            while (Time.time < deadline && !chat.FullyTyped)
            {
                if (halfway < 0 && chat.Revealed > 0 && chat.Revealed < chat.Total) halfway = chat.Revealed;
                yield return null;
            }
            Assert.Greater(halfway, 0, "the message should type out letter by letter, not appear at once");
            Assert.IsTrue(chat.FullyTyped, $"typed {chat.Revealed}/{chat.Total} letters in time");

            yield return new WaitForSeconds(chat.holdSeconds + chat.fadeSeconds + 0.3f);
            Assert.IsFalse(chat.IsShowing, "the message should go away after its hold");
        }

        [UnityTest]
        public IEnumerator Escaping_ShowsTheNextFloorsMessage()
        {
            yield return LoadMain();
            StopEnemies();
            RunDirector run = RunDirector.Instance;
            Assert.IsNotNull(run, "no RunDirector");
            Assert.IsNotNull(run.Chat, "no chat prompt");
            LevelBuilder builder = Object.FindAnyObjectByType<LevelBuilder>();
            ObjectiveTracker tracker = Object.FindAnyObjectByType<ObjectiveTracker>();
            Assert.IsNotNull(tracker.Gate, "ObjectiveTracker spawned no ExitGate");
            Assert.AreEqual(1, tracker.Floor, "the scene should start on floor 1");

            var fpc = Object.FindAnyObjectByType<Game.Player.FirstPersonController>();
            Assert.IsNotNull(fpc, "no FirstPersonController");
            fpc.SetLocked(false);

            foreach (KeyPickup key in tracker.Keys.ToArray()) key.Collect();
            yield return null;
            Assert.IsTrue(tracker.AllKeysCollected, "collecting every key did not count them all");
            Assert.IsTrue(tracker.Gate.Unlocked, "gate did not unlock with every key collected");

            // Into the escape volume, then the same waits as ObjectivesPlayModeTests: the tracker builds the next
            // floor 1.5 s after the escape, and the run director queues that floor's message on the build.
            int oldSeed = builder.CurrentLayout.Seed;
            Vector3 trigger = tracker.Gate.TriggerCentre;
            Teleport(fpc.transform, new Vector3(trigger.x, 1.1f, trigger.z));
            yield return new WaitForSeconds(0.3f);
            Assert.IsTrue(tracker.Escaped, $"not Escaped after teleporting into the escape volume at {trigger}");
            Assert.AreEqual(2, tracker.Floor, "Floor did not increment");

            yield return new WaitForSeconds(2.5f);
            yield return null;
            Assert.AreEqual(oldSeed + 1, builder.CurrentLayout.Seed, "the next floor was not built");
            Assert.AreEqual(FloorMessages.For(2), run.Chat.Text, "floor 2 did not get its own message");
            Assert.AreNotEqual(RunDirector.IntroMessage, run.Chat.Text, "floor 2 repeated the intro message");
        }

        [UnityTest]
        public IEnumerator Stalker_UndulatesLikeABlob()
        {
            yield return LoadMain();
            MonsterAnimator animator = null;
            float deadline = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < deadline && animator == null)
            {
                foreach (var a in Object.FindObjectsByType<MonsterAnimator>())
                    if (a.Model != null && a.IsBlob) { animator = a; break; }
                yield return null;
            }
            Assert.IsNotNull(animator, "no stalker got a blob body (is the model's Read/Write import setting on?)");

            // Hold every body still and bring the player close, so only the blob can change the mesh.
            foreach (var boss in Object.FindObjectsByType<StalkerBoss>()) boss.enabled = false;
            var fpc = Object.FindAnyObjectByType<Game.Player.FirstPersonController>();
            Vector3 at = animator.transform.position;
            Teleport(fpc.transform, at + new Vector3(6f, 0.05f, 0f));

            MeshFilter filter = animator.Model.GetComponentsInChildren<MeshFilter>().First();
            StringAssert.Contains("(blob)", filter.sharedMesh.name, "the stalker still draws its shared, rigid mesh");
            yield return null;
            Vector3[] before = filter.sharedMesh.vertices;
            yield return new WaitForSeconds(0.3f);
            Vector3[] after = filter.sharedMesh.vertices;
            float moved = 0f;
            for (int i = 0; i < before.Length; i++) moved = Mathf.Max(moved, (after[i] - before[i]).magnitude);
            float size = filter.sharedMesh.bounds.size.magnitude;
            Assert.Greater(moved, size * 0.005f, $"the mesh barely moved ({moved:F4} of a {size:F2} mesh)");
            Assert.Greater(animator.BlobDisplacement, 0f);
            Assert.Less(animator.BlobDisplacement, size * 0.5f, "the blob is tearing itself apart");

            // The player must be able to run around a stalker: let every stalker move for a while and check that, seen
            // from above, none ever reaches past its rest outline (plus the 4 % slack), and none stretches into a
            // 3 m ceiling.
            foreach (var boss in Object.FindObjectsByType<StalkerBoss>()) boss.enabled = true;
            float worstGrowth = 0f, tallest = 0f;
            float end = Time.time + 3f;
            while (Time.time < end)
            {
                yield return null;
                foreach (var a in Object.FindObjectsByType<MonsterAnimator>())
                {
                    if (!a.IsBlob || a.Model == null) continue;
                    worstGrowth = Mathf.Max(worstGrowth, a.BlobOutlineGrowth);
                    foreach (Renderer r in a.Model.GetComponentsInChildren<Renderer>())
                        tallest = Mathf.Max(tallest, r.bounds.max.y - a.transform.position.y);
                }
            }
            Assert.Greater(worstGrowth, 0f, "no blob reported its outline");
            Assert.LessOrEqual(worstGrowth, 1.0401f, $"a blob grew to {worstGrowth:F3}x its rest outline");
            Assert.Less(tallest, 3f, $"a blob stretched to {tallest:F2} m, into a 3 m ceiling");
        }
    }
}
