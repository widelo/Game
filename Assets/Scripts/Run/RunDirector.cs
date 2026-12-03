// One run of the game: lives, the per-floor difficulty curve, and the run-over screen.
//
// Lives: a run starts on floor 1 with StartingLives (3). Each stalker kill (StalkerTarget.onPlayerKilled, which
// AStarDirector fires after it has put the player back at the spawn with full health) costs one life. With lives
// left the floor goes on, keys kept. At 0 the game freezes (Time.timeScale 0) and, once the jumpscare is over, a
// RUN OVER screen shows the floor reached and the best floor so far (PlayerPrefs). Enter starts a new run: floor 1,
// full lives, a fresh seed. Q quits the standalone player.
//
// Floor messages: shortly after every floor is built, a ChatPrompt types out that floor's line from FloorMessages
// (floor 1's is IntroMessage) from IntroSender. Each escape queues the new floor's line for the next build; a new
// run queues floor 1's line again.
//
// Difficulty: before every floor is built, that floor's row of the profile's difficulty curve
// (LevelGenProfile.difficulty) goes into AStarDirector.enemyCount and SpeedScale and into
// LevelBuilder.DifficultyFloor, which adds the row's extra dark-room chance to the generator settings.
//
// Bootstrap: created when play starts and on every scene load, but only in a scene that has a LevelBuilder, an
// ObjectiveTracker and an AStarDirector (Main.unity). It lives in that scene, so a reload starts a fresh run. Set
// AutoInstall = false before the scene loads to opt out, or call Install() yourself.
//
// Drawn in OnGUI (like every HUD in the project) at GUI.depth -500: over the HUDs, under the jumpscare (-1000).
using CS462.StalkerAI;
using Game.Objectives;
using LevelGen.Unity;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Run
{
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    public sealed class RunDirector : MonoBehaviour
    {
        public const string ObjectName = "Run";
        public const int StartingLives = 3;
        public const string BestFloorKey = "CS462.Run.BestFloor";
        /// <summary>Added to the last run's first seed for the next run, so a new run never replays old floors.</summary>
        public const int RunSeedStride = 1009;
        /// <summary>Unscaled seconds from the last death to the RUN OVER screen: the jumpscare's length.</summary>
        public const float RunOverDelay = 1.1f;
        /// <summary>Unscaled seconds the RUN OVER screen ignores Enter, so a key mashed in panic does not skip it.</summary>
        public const float RestartLockout = 0.75f;
        /// <summary>The name on every floor's chat message.</summary>
        public const string IntroSender = "Unknown";
        /// <summary>Floor 1's message; FloorMessages.For(1) returns exactly this.</summary>
        public const string IntroMessage = "Go and grab the keys and get to the next floor... it's perfectly safe.";
        /// <summary>Seconds after a floor is built before its message pops up.</summary>
        public const float IntroDelay = 1.2f;
        const float LifeLostFlashSeconds = 2.2f;
        const int GuiDepth = -500;

        /// <summary>When true (default), the run director is created automatically at play time.</summary>
        public static bool AutoInstall = true;
        public static RunDirector Instance { get; private set; }

        public int Lives { get; private set; } = StartingLives;
        public bool IsRunOver { get; private set; }
        /// <summary>1 for the first run since the scene loaded, +1 on every new run.</summary>
        public int RunNumber { get; private set; } = 1;
        /// <summary>Floor the last run ended on (valid while IsRunOver).</summary>
        public int FloorReached { get; private set; } = 1;
        public int BestFloor { get; private set; }
        /// <summary>Seed of floor 1 of the current run; 0 until the first floor is built.</summary>
        public int RunStartSeed { get; private set; }

        public LevelBuilder Builder => _builder;
        /// <summary>The per-floor chat message box (added at bind time).</summary>
        public ChatPrompt Chat { get; private set; }
        public ObjectiveTracker Tracker => _tracker;
        public AStarDirector Director => _director;

        LevelBuilder _builder;
        ObjectiveTracker _tracker;
        AStarDirector _director;
        StalkerTarget _target;
        bool _hasRunStartSeed, _bestThisRun;
        int _pendingMessageFloor; // floor whose message the next build shows; 0 = none
        float _diedAt = float.NegativeInfinity;
        float _previousTimeScale = 1f;
        GUIStyle _title, _body, _lives, _flash;

        // ------------------------------------------------------------------ install

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; } // domain reload is off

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

        /// <summary>
        /// Returns the run director, creating it when the loaded scene has a LevelBuilder, an ObjectiveTracker and an
        /// AStarDirector; null otherwise.
        /// </summary>
        public static RunDirector Install()
        {
            if (Instance != null) return Instance;
            var builder = FindAnyObjectByType<LevelBuilder>();
            var tracker = FindAnyObjectByType<ObjectiveTracker>();
            var director = FindAnyObjectByType<AStarDirector>();
            if (builder == null || tracker == null || director == null) return null;
            var run = new GameObject(ObjectName).AddComponent<RunDirector>();
            run.Bind(builder, tracker, director);
            return run;
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
            BestFloor = PlayerPrefs.GetInt(BestFloorKey, 0);
        }

        void Bind(LevelBuilder builder, ObjectiveTracker tracker, AStarDirector director)
        {
            Chat = gameObject.AddComponent<ChatPrompt>();
            _pendingMessageFloor = 1;
            _builder = builder;
            _tracker = tracker;
            _director = director;
            _builder.OnLevelBuilt += HandleLevelBuilt;
            _tracker.OnEscaped += HandleEscaped;
            // The builder builds floor 1 in its Start, which runs after this: floor 1's row applies to that build.
            ApplyDifficulty(_tracker.Floor);
            if (_builder.CurrentLayout != null) HandleLevelBuilt(_builder.CurrentLayout);
        }

        void OnDestroy()
        {
            if (_builder != null) _builder.OnLevelBuilt -= HandleLevelBuilt;
            if (_tracker != null) _tracker.OnEscaped -= HandleEscaped;
            Watch(null);
            if (IsRunOver) Time.timeScale = _previousTimeScale; // never leave the next scene frozen
            if (Instance == this) Instance = null;
        }

        // ------------------------------------------------------------------ run flow

        void Update()
        {
            // AStarDirector adds the player's StalkerTarget at runtime, after this exists; follow it.
            if (_director != null && !ReferenceEquals(_director.Target, _target)) Watch(_director.Target);
            if (!IsRunOver) return;

            if (Time.unscaledTime - _diedAt >= RunOverDelay + RestartLockout
                && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
                StartNewRun();
            else if (Input.GetKeyDown(KeyCode.Q) && !Application.isEditor)
                Application.Quit();
        }

        void Watch(StalkerTarget next)
        {
            // A destroyed target's UnityEvent is still a plain managed object, so unhooking it is safe.
            if (!ReferenceEquals(_target, null)) _target.onPlayerKilled.RemoveListener(LoseLife);
            _target = next;
            if (_target != null) _target.onPlayerKilled.AddListener(LoseLife);
        }

        void HandleLevelBuilt(LevelGen.Core.LevelLayout layout)
        {
            if (layout != null && _pendingMessageFloor > 0 && Chat != null)
            {
                int floor = _pendingMessageFloor;
                _pendingMessageFloor = 0;
                Chat.Show(IntroSender, FloorMessages.For(floor), IntroDelay);
            }
            if (layout == null || _hasRunStartSeed) return;
            RunStartSeed = layout.Seed;
            _hasRunStartSeed = true;
        }

        void HandleEscaped(int newFloor)
        {
            ApplyDifficulty(newFloor);
            RecordBest(newFloor);
            _pendingMessageFloor = newFloor; // the tracker builds the new floor a moment later
        }

        /// <summary>One life gone; at 0 the run is over. Called on every stalker kill.</summary>
        public void LoseLife()
        {
            if (IsRunOver) return;
            Lives = Mathf.Max(0, Lives - 1);
            _diedAt = Time.unscaledTime;
            if (Lives > 0) return;

            IsRunOver = true;
            FloorReached = _tracker != null ? _tracker.Floor : 1;
            RecordBest(FloorReached);
            _previousTimeScale = Time.timeScale > 0f ? Time.timeScale : 1f;
            Time.timeScale = 0f;
        }

        /// <summary>Floor 1, full lives, a seed no earlier run used, and the game unfrozen.</summary>
        public void StartNewRun()
        {
            if (IsRunOver) Time.timeScale = _previousTimeScale;
            IsRunOver = false;
            Lives = StartingLives;
            RunNumber++;
            _bestThisRun = false;
            _diedAt = float.NegativeInfinity;

            int seed = unchecked(RunStartSeed + RunSeedStride);
            RunStartSeed = seed;
            _hasRunStartSeed = true;
            if (_tracker != null) _tracker.ResetFloorCounter();
            ApplyDifficulty(1);
            _pendingMessageFloor = 1; // the new run's floor 1 gets the intro message again
            // OnLevelBuilt respawns keys and gate (ObjectiveTracker), the stalkers with full player health
            // (AStarDirector) and puts the player at the new spawn (LevelDebugController).
            if (_builder != null) _builder.Build(seed);
        }

        /// <summary>Pushes the difficulty row for <paramref name="floor"/> into the director and the builder.</summary>
        public void ApplyDifficulty(int floor)
        {
            if (_builder == null) return;
            _builder.DifficultyFloor = floor;
            if (_builder.Profile == null || !_builder.Profile.TryDifficultyFor(floor, out FloorDifficulty row)) return;
            if (_director == null) return;
            _director.enemyCount = Mathf.Clamp(row.stalkers, 1, 4);
            _director.SpeedScale = row.stalkerSpeed;
        }

        void RecordBest(int floor)
        {
            if (floor <= BestFloor) return;
            BestFloor = floor;
            _bestThisRun = true;
            PlayerPrefs.SetInt(BestFloorKey, BestFloor);
            PlayerPrefs.Save();
        }

        // ------------------------------------------------------------------ drawing

        void OnGUI()
        {
            GUI.depth = GuiDepth; // set on every call: the depth sort uses the value from earlier frames
            if (Event.current.type != EventType.Repaint) return;
            EnsureStyles();
            float since = Time.unscaledTime - _diedAt;

            if (IsRunOver)
            {
                if (since >= RunOverDelay) DrawRunOver(since - RunOverDelay);
                return;
            }

            // Under the objective HUD's box (top centre, y 8-54).
            _lives.normal.textColor = Lives <= 1 ? new Color(1f, 0.3f, 0.25f) : new Color(0.9f, 0.9f, 0.9f);
            GUI.Label(new Rect((Screen.width - 300f) * 0.5f, 56f, 300f, 22f), $"LIVES {Lives}/{StartingLives}", _lives);

            if (since >= RunOverDelay && since < RunOverDelay + LifeLostFlashSeconds)
            {
                float a = Mathf.Clamp01((RunOverDelay + LifeLostFlashSeconds - since) / 0.5f);
                _flash.normal.textColor = new Color(1f, 0.25f, 0.2f, a);
                string left = Lives == 1 ? "LAST LIFE" : $"{Lives} LIVES LEFT";
                GUI.Label(new Rect(0f, Screen.height * 0.3f, Screen.width, 60f), left, _flash);
            }
        }

        void DrawRunOver(float t)
        {
            float a = Mathf.Clamp01(t / 0.4f);
            Color previous = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.88f * a);
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, a);

            float y = Screen.height * 0.32f;
            GUI.Label(new Rect(0f, y, Screen.width, 80f), "RUN OVER", _title);
            string best = _bestThisRun ? "NEW BEST" : $"BEST  FLOOR {BestFloor}";
            GUI.Label(new Rect(0f, y + 90f, Screen.width, 30f), $"REACHED FLOOR {FloorReached}     {best}", _body);
            if (t >= RestartLockout)
            {
                string quit = Application.isEditor ? "" : "      Q  QUIT";
                GUI.Label(new Rect(0f, y + 140f, Screen.width, 30f), $"ENTER  NEW RUN{quit}", _body);
            }
            GUI.color = previous;
        }

        void EnsureStyles()
        {
            if (_title != null) return;
            _title = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 64 };
            _title.normal.textColor = new Color(0.85f, 0.08f, 0.06f);
            _body = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 20 };
            _body.normal.textColor = new Color(0.9f, 0.9f, 0.9f);
            _lives = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 13 };
            _flash = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 40 };
        }
    }
}
