// Procedural audio smoke test: the director installs itself into Main, the drone loop is playing, the scene
// keeps exactly one AudioListener, and synthesizing every clip logs no errors. Nothing here is audible-checked.
using System.Collections;
using Game.Audio;
using LevelGen.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace LevelGen.Tests.PlayMode
{
    public sealed class AudioTests
    {
        const float BuildTimeoutSeconds = 60f;

        [UnityTest]
        public IEnumerator Main_InstallsAudio_DronePlaying_SingleListener_ClipsSynthesizeCleanly()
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
            yield return null;
            yield return null; // AudioDirector.Start

            var director = Object.FindAnyObjectByType<AudioDirector>();
            Assert.IsNotNull(director, "no AudioDirector after loading Main (auto-install did not run)");
            Assert.AreSame(director, AudioDirector.Install(), "Install() must return the existing director");
            Assert.AreEqual(1, Object.FindObjectsByType<AudioDirector>(FindObjectsInactive.Include).Length);

            Assert.IsNotNull(director.Drone, "drone component missing");
            AudioSource drone = director.Drone.Source;
            Assert.IsNotNull(drone.clip, "drone has no clip");
            Assert.GreaterOrEqual(drone.clip.length, 7.9f, "drone loop too short");
            Assert.IsTrue(drone.loop, "drone is not looping");
            Assert.IsTrue(drone.isPlaying, "drone is not playing");

            // Recorded assets are optional: assert the wiring only for the folders that actually hold clips.
            AudioClip[] ambience = Resources.LoadAll<AudioClip>(AmbientDrone.AmbiencePath);
            if (ambience.Length > 0)
            {
                Assert.AreSame(director.Drone.AmbienceClip, drone.clip, "ambience clip present but not on the main bed");
                Assert.IsNotNull(director.Drone.DroneSource, "synthesized drone should layer under the ambience");
                Assert.IsTrue(director.Drone.DroneSource.isPlaying, "under-drone is not playing");
            }
            else Assert.IsNull(director.Drone.DroneSource, "no ambience clip, so no under-drone");

            Assert.IsNotNull(director.Music, "MusicBed missing");
            Assert.IsTrue(director.Music.Clip == null || director.Music.Source.isPlaying,
                          "music clip present but not playing");
            Assert.AreEqual(Resources.LoadAll<AudioClip>(MusicBed.MusicPath).Length > 0, director.Music.Clip != null);

            int listeners = 0;
            foreach (var l in Object.FindObjectsByType<AudioListener>(FindObjectsInactive.Include))
                if (l.enabled && l.gameObject.activeInHierarchy) listeners++;
            Assert.AreEqual(1, listeners, "expected exactly one enabled AudioListener");

            ProceduralClips.WarmAll();
            AudioClip chime = ProceduralClips.KeyChime();
            Assert.IsNotNull(chime);
            Assert.Greater(chime.samples, 0);
            Assert.IsNotNull(ProceduralClips.Footstep(true));
            Assert.IsNotNull(ProceduralClips.Creak());
            AudioClip monsterStep = ProceduralClips.MonsterStep();
            Assert.IsNotNull(monsterStep);
            Assert.Greater(monsterStep.samples, 0, "MonsterStep has no samples");
            Assert.Less(ProceduralClips.TotalGenerationMs, 2000.0, "clip synthesis is far slower than budgeted");
        }
    }
}
