// Puts a Gun on the player without any scene or prefab edit (same pattern as Game.Enemy.MonsterAnimatorInstaller).
// One installer per single-mode loaded scene at play time; every 0.5 s it looks for a FirstPersonController
// without a Gun and installs one. Opt out with Gun.AutoInstall = false before the scene loads.
using Game.Player;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Weapons
{
    [DisallowMultipleComponent]
    public sealed class WeaponInstaller : MonoBehaviour
    {
        public const string ObjectName = "Weapons";
        [Min(0.05f)] public float scanInterval = 0.5f;
        float _nextScan;

        void Update()
        {
            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + scanInterval;
            Scan();
        }

        /// <summary>Installs a Gun on every player that lacks one. Returns how many were installed.</summary>
        public int Scan()
        {
            if (!Gun.AutoInstall) return 0;
            int added = 0;
            foreach (var fpc in FindObjectsByType<FirstPersonController>())
                if (fpc.GetComponent<Gun>() == null) { Gun.Install(fpc.gameObject); added++; }
            return added;
        }

        public static WeaponInstaller Install(Scene scene)
        {
            foreach (var existing in FindObjectsByType<WeaponInstaller>())
                if (existing.gameObject.scene == scene) return existing;
            var go = new GameObject(ObjectName);
            if (scene.IsValid() && scene.isLoaded && go.scene != scene) SceneManager.MoveGameObjectToScene(go, scene);
            var installer = go.AddComponent<WeaponInstaller>();
            installer.Scan(); // install right away so the gun exists on the first frame
            return installer;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded; // domain reload is off: runs every play session
            SceneManager.sceneLoaded += OnSceneLoaded;
            if (Gun.AutoInstall) Install(SceneManager.GetActiveScene());
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (Gun.AutoInstall && mode == LoadSceneMode.Single && Application.isPlaying) Install(scene);
        }
    }
}
