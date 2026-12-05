// Full-screen jumpscare when a stalker's strike lands on the player: the monster's face punches in over
// everything with a violent shake and a synthesized scream, holds, then fades out (1.1 s in all).
//
// Hooked to StalkerTarget.onHit, which fires on every landed hit, the lethal one included (it fires before
// AStarDirector respawns the player). AStarDirector adds that StalkerTarget to the player at runtime, after this
// component exists and again after every scene reload, so it is looked up every 0.5 s and dropped as soon as it
// is destroyed. Nothing in the stalker code knows about this file.
//
// Bootstrap: one DontDestroyOnLoad "Jumpscare" object is created when play starts, and again on a scene load if
// something destroyed it. Set AutoInstall = false before the scene loads to opt out, or call Install() yourself.
//
// Art: Resources/Jumpscare/jumpscare, i.e. Assets/Art/Resources/Jumpscare/jumpscare.png, rendered from the
// stalker model by CS462 > Render Jumpscare PNG. Overwrite that PNG to swap the art. Without it the scare is a
// dark red flash (and one warning).
//
// Drawn in OnGUI at GUI.depth -1000 so it sits over every other OnGUI HUD in the project. Unscaled time
// throughout; a hit while paused (timeScale 0) is ignored.
using CS462.StalkerAI;
using Game.Audio;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Jumpscare
{
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    public sealed class JumpscareOverlay : MonoBehaviour
    {
        public const string ObjectName = "Jumpscare";
        public const string ImageResource = "Jumpscare/jumpscare";
        /// <summary>Seconds from the hit until the overlay is gone.</summary>
        public const float Duration = 1.1f;

        const int FlashFrames = 2;
        const float PunchSeconds = 0.15f, PunchScale = 1.18f;
        const float ShakeSeconds = 0.35f, ShakeAmount = 0.03f, ShakeResidual = 0.1f;
        const float FadeSeconds = 0.35f;
        // Oversize the image by the full shake travel so a shaken edge never uncovers the game.
        const float Overscan = 1f + 2f * ShakeAmount;
        const float ScanInterval = 0.5f;
        const int GuiDepth = -1000;
        static readonly Color FlashWhite = new Color(1f, 0.93f, 0.9f, 0.85f);
        static readonly Color FlashRed = new Color(0.95f, 0.05f, 0.03f, 0.6f);
        static readonly Color MissingArtRed = new Color(0.45f, 0.01f, 0.01f, 0.92f);

        /// <summary>When true (default), the overlay is created automatically at play time.</summary>
        public static bool AutoInstall = true;
        public static JumpscareOverlay Instance { get; private set; }

        public bool IsShowing => _active && Time.unscaledTime - LastTriggeredAt < Duration;
        /// <summary>Time.unscaledTime of the latest trigger (negative infinity before the first).</summary>
        public float LastTriggeredAt { get; private set; } = float.NegativeInfinity;
        public Texture2D Image { get; private set; }
        public AudioClip Scream { get; private set; }
        public AudioSource ScreamSource { get; private set; }
        /// <summary>The StalkerTarget whose onHit currently triggers the scare; null while it is being looked for.</summary>
        public StalkerTarget Target => _target;

        StalkerTarget _target;
        AStarDirector _director;
        bool _active;
        int _triggerFrame, _shakeFrame = -1;
        float _nextScan;
        Vector2 _shake;
        // Own generator: the shake must not shift UnityEngine.Random's sequence for anything seeded elsewhere.
        readonly System.Random _shakeRandom = new System.Random(462);

        // ------------------------------------------------------------------ install

        /// <summary>Returns the overlay, creating the DontDestroyOnLoad "Jumpscare" object if there is none.</summary>
        public static JumpscareOverlay Install()
        {
            if (Instance != null) return Instance;
            var existing = FindAnyObjectByType<JumpscareOverlay>();
            if (existing != null) return existing;
            var go = new GameObject(ObjectName);
            return go.AddComponent<JumpscareOverlay>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            // -= first: with domain reload disabled this method runs every play session.
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            if (AutoInstall) Install();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (AutoInstall && Application.isPlaying) Install();
        }

        // ------------------------------------------------------------------ lifecycle

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
            ObjectiveSounds.StalkerHitStingReplaced = true; // the scream replaces the Caught sting on stalker hits
            if (transform.parent == null) DontDestroyOnLoad(gameObject);
            useGUILayout = false; // DrawTexture only: skip the Layout pass every frame

            ScreamSource = gameObject.AddComponent<AudioSource>();
            AudioDirector.Configure2D(ScreamSource);
            ScreamSource.priority = 0;
            ScreamSource.loop = false;
            Scream = JumpscareSound.Scream();
            ScreamSource.clip = Scream;

            Image = Resources.Load<Texture2D>(ImageResource);
            if (Image == null)
                UnityEngine.Debug.LogWarning($"[Jumpscare] no art at Resources/{ImageResource} " +
                                             "(Assets/Art/Resources/Jumpscare/jumpscare.png); a red flash is shown instead. " +
                                             "Render it with CS462 > Render Jumpscare PNG.");
        }

        void OnDestroy()
        {
            foreach (var boss in _hookedBosses) if (boss != null) boss.onAttackHit.RemoveListener(Trigger);
            _hookedBosses.Clear();
            Watch(null);
            if (Instance == this) { Instance = null; ObjectiveSounds.StalkerHitStingReplaced = false; }
        }

        void Update()
        {
            if (_active && Time.unscaledTime - LastTriggeredAt >= Duration) _active = false;
            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + ScanInterval;
            // The scare is the STALKER's face, so it fires on stalker strikes only (StalkerBoss.onAttackHit),
            // not on every hit the player takes: a creeper blast or a trap shows the health vignette instead.
            // Target is still tracked (HUD/tests read it) but its generic onHit is no longer a trigger.
            Watch(FindTarget());
            WatchBosses();
        }

        readonly System.Collections.Generic.HashSet<StalkerBoss> _hookedBosses = new System.Collections.Generic.HashSet<StalkerBoss>();

        void WatchBosses()
        {
            _hookedBosses.RemoveWhere(b => b == null);
            foreach (var boss in FindObjectsByType<StalkerBoss>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (_hookedBosses.Contains(boss)) continue;
                boss.onAttackHit.AddListener(Trigger);
                _hookedBosses.Add(boss);
            }
        }

        /// <summary>The director's player target when there is one, else whichever StalkerTarget exists.</summary>
        StalkerTarget FindTarget()
        {
            if (_director == null) _director = FindAnyObjectByType<AStarDirector>();
            if (_director != null && _director.Target != null) return _director.Target;
            if (_target != null) return _target;
            return FindAnyObjectByType<StalkerTarget>();
        }

        void Watch(StalkerTarget next)
        {
            if (ReferenceEquals(next, _target)) return;
            // A destroyed target's UnityEvent is still a plain managed object, so unhooking it is safe.
            _target = next; // tracked only; stalker strikes trigger the scare via StalkerBoss.onAttackHit
        }

        // ------------------------------------------------------------------ trigger

        /// <summary>Starts the scare (or restarts it from the top when one is already showing).</summary>
        public void Trigger()
        {
            if (Time.timeScale <= 0f) return; // paused: no scare behind a pause screen
            _active = true;
            LastTriggeredAt = Time.unscaledTime;
            _triggerFrame = Time.frameCount;
            _shakeFrame = -1;
            if (ScreamSource == null || Scream == null) return;
            float bus = AudioDirector.Instance != null ? AudioDirector.Instance.BusVolume(AudioBus.Sfx) : 1f;
            ScreamSource.Stop();
            ScreamSource.clip = Scream;
            ScreamSource.volume = Mathf.Clamp01(bus);
            ScreamSource.Play();
        }

        // ------------------------------------------------------------------ drawing

        void OnGUI()
        {
            // Set on every call, showing or not: the depth sort uses the value from earlier frames.
            GUI.depth = GuiDepth;
            if (!IsShowing || Event.current.type != EventType.Repaint) return;

            float t = Time.unscaledTime - LastTriggeredAt;
            float w = Screen.width, h = Screen.height;
            float alpha = Mathf.Clamp01((Duration - t) / FadeSeconds);
            var screen = new Rect(0f, 0f, w, h);
            Vector2 shake = Shake(t, w, h);
            Color previous = GUI.color;

            GUI.color = new Color(0f, 0f, 0f, alpha);
            GUI.DrawTexture(screen, Texture2D.whiteTexture);
            if (Image != null)
            {
                // Scale to cover (aspect kept, overflow cropped), punched in and snapping back to 1x.
                float punch = t < PunchSeconds ? Mathf.Lerp(PunchScale, 1f, EaseOut(t / PunchSeconds)) : 1f;
                float cover = Mathf.Max(w / Image.width, h / Image.height) * punch * Overscan;
                float iw = Image.width * cover, ih = Image.height * cover;
                var rect = new Rect((w - iw) * 0.5f + shake.x, (h - ih) * 0.5f + shake.y, iw, ih);
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.DrawTexture(rect, Image, ScaleMode.StretchToFill, true);
            }
            else
            {
                GUI.color = new Color(MissingArtRed.r, MissingArtRed.g, MissingArtRed.b, MissingArtRed.a * alpha);
                GUI.DrawTexture(screen, Texture2D.whiteTexture);
            }

            int frame = Time.frameCount - _triggerFrame;
            if (frame < FlashFrames)
            {
                GUI.color = frame == 0 ? FlashWhite : FlashRed;
                GUI.DrawTexture(screen, Texture2D.whiteTexture);
            }
            GUI.color = previous;
        }

        /// <summary>One random offset per frame, up to ShakeAmount of the screen, decaying to a faint tremble.</summary>
        Vector2 Shake(float t, float w, float h)
        {
            if (_shakeFrame == Time.frameCount) return _shake;
            _shakeFrame = Time.frameCount;
            float k = Mathf.Clamp01(1f - t / ShakeSeconds);
            k = Mathf.Max(k * k, ShakeResidual);
            _shake = new Vector2(Signed() * ShakeAmount * w * k, Signed() * ShakeAmount * h * k);
            return _shake;
        }

        float Signed() => (float)(_shakeRandom.NextDouble() * 2.0 - 1.0);

        static float EaseOut(float u)
        {
            u = 1f - Mathf.Clamp01(u);
            return 1f - u * u * u;
        }
    }
}
