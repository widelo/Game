// GDD "health bar top-left": the player's health as a bar, plus a red damage vignette and a green heal tint.
//
// Bar: Rect (12, 12, 220, 16), top-left. Dark background, red fill = Health / maxHealth, white "HEALTH 60 / 100".
// While the StalkerTarget is Protected (spawn/respawn grace, and the 1 s after a hit) a white border pulses. With
// no StalkerTarget on the player the bar is grey and reads "HEALTH --". Nothing else on the HUD moves: the keys
// block is top-centre ((W - 300) / 2, 8, 300, 46), lives at y 56 centre, oil bar right of centre, ammo bottom-left.
// The dev overlay (LevelDebugController, F1) also draws at (8, 8, 320, 306); this bar draws over it.
//
// Damage flash: a full-screen red vignette, alpha 0.45 fading to 0 over 0.5 s, on StalkerTarget.onHit and on any
// health decrease (HealthChanged, plus a per-frame poll so a decrease from any source shows). Heal: a green
// full-screen tint, alpha 0.25 fading over 0.4 s, on onHealed. Unscaled time throughout.
//
// Lives on the player root. AStarDirector adds/removes the player's StalkerTarget at runtime, so this never caches
// it: player.GetComponent<StalkerTarget>() is read every frame and the event hooks follow it.
//
// Bootstrap: Install(player) adds it; a RuntimeInitializeOnLoadMethod installs it on the scene's
// FirstPersonController at play time and on every scene load (set AutoInstall = false to opt out).
using CS462.StalkerAI;
using Game.Player;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Health
{
    [DisallowMultipleComponent]
    [AddComponentMenu("Game/Health HUD")]
    public sealed class HealthHud : MonoBehaviour
    {
        /// <summary>When true (default), a HealthHud is added to the scene's player at play time.</summary>
        public static bool AutoInstall = true;

        public static readonly Rect BarRect = new Rect(12f, 12f, 220f, 16f);
        public const float DamageFlashAlpha = 0.45f;
        public const float DamageFlashSeconds = 0.5f;
        public const float HealTintAlpha = 0.25f;
        public const float HealTintSeconds = 0.4f;
        public const int GuiDepth = -50; // over the ordinary HUDs (0) and the dev overlay, under chat (-100)

        static readonly Color Background = new Color(0f, 0f, 0f, 0.65f);
        static readonly Color Fill = new Color(0.85f, 0.08f, 0.06f, 0.95f);
        static readonly Color NoTarget = new Color(0.45f, 0.45f, 0.45f, 0.8f);
        static readonly Color DamageRed = new Color(0.9f, 0f, 0f, 1f);
        static readonly Color HealGreen = new Color(0.2f, 1f, 0.3f, 1f);

        [Tooltip("Player root whose StalkerTarget is shown. This object when empty.")]
        public GameObject player;

        /// <summary>The StalkerTarget shown this frame (null when the player has none).</summary>
        public StalkerTarget Target => _target;
        /// <summary>Health / maxHealth of the shown target (0 without one).</summary>
        public float Fraction => _target != null ? Mathf.Clamp01(_target.Health / Mathf.Max(1f, _target.maxHealth)) : 0f;
        /// <summary>Current alpha of the red damage vignette.</summary>
        public float DamageAlpha => Fade(_damageAt, DamageFlashAlpha, DamageFlashSeconds);
        /// <summary>Current alpha of the green heal tint.</summary>
        public float HealAlpha => Fade(_healAt, HealTintAlpha, HealTintSeconds);
        /// <summary>The bar's text, e.g. "HEALTH 60 / 100".</summary>
        public string Label => _target != null
            ? $"HEALTH {Mathf.CeilToInt(_target.Health)} / {Mathf.RoundToInt(_target.maxHealth)}"
            : "HEALTH --";

        StalkerTarget _target;
        float _lastHealth = float.NaN;
        float _damageAt = float.NegativeInfinity, _healAt = float.NegativeInfinity;
        GUIStyle _text;
        static Texture2D s_vignette;

        // ------------------------------------------------------------------ install

        /// <summary>Returns the HealthHud on <paramref name="player"/>, adding it if absent.</summary>
        public static HealthHud Install(GameObject player)
        {
            if (player == null) return null;
            var existing = player.GetComponent<HealthHud>();
            if (existing != null) return existing;
            var hud = player.AddComponent<HealthHud>();
            hud.player = player;
            return hud;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            // -= first: with domain reload disabled this method runs every play session.
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            if (AutoInstall) InstallOnScenePlayer();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (AutoInstall && Application.isPlaying) InstallOnScenePlayer();
        }

        static void InstallOnScenePlayer()
        {
            var fpc = FindAnyObjectByType<FirstPersonController>();
            if (fpc != null) Install(fpc.gameObject);
        }

        // ------------------------------------------------------------------ tracking

        void Awake() { useGUILayout = false; }

        void OnDisable() { Watch(null); }

        void Update()
        {
            GameObject root = player != null ? player : gameObject;
            Watch(root.GetComponent<StalkerTarget>());
            if (_target == null) { _lastHealth = float.NaN; return; }
            // Poll as well as listen: a decrease from any source (or one missed while rewiring) still flashes.
            float h = _target.Health;
            if (!float.IsNaN(_lastHealth) && h < _lastHealth - 1e-4f) FlashDamage();
            _lastHealth = h;
        }

        void Watch(StalkerTarget next)
        {
            if (ReferenceEquals(next, _target)) return;
            // A destroyed target's events are still plain managed objects, so unhooking is safe.
            if (!ReferenceEquals(_target, null))
            {
                _target.onHit.RemoveListener(FlashDamage);
                _target.onHealed.RemoveListener(FlashHeal);
                _target.HealthChanged -= OnHealthChanged;
            }
            _target = next;
            _lastHealth = _target != null ? _target.Health : float.NaN;
            if (_target != null)
            {
                _target.onHit.AddListener(FlashDamage);
                _target.onHealed.AddListener(FlashHeal);
                _target.HealthChanged += OnHealthChanged;
            }
        }

        void OnHealthChanged(float before, float after)
        {
            if (after < before) FlashDamage();
            _lastHealth = after;
        }

        /// <summary>Restarts the red damage vignette.</summary>
        public void FlashDamage() { _damageAt = Time.unscaledTime; }

        /// <summary>Restarts the green heal tint.</summary>
        public void FlashHeal() { _healAt = Time.unscaledTime; }

        static float Fade(float startedAt, float alpha, float seconds)
        {
            float t = Time.unscaledTime - startedAt;
            if (t < 0f || t >= seconds) return 0f;
            return alpha * (1f - t / seconds);
        }

        // ------------------------------------------------------------------ drawing

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            GUI.depth = GuiDepth; // set on every call: the depth sort uses the value from earlier frames
            if (_text == null)
                _text = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 11,
                    normal = { textColor = Color.white },
                };
            Color prev = GUI.color;
            var screen = new Rect(0f, 0f, Screen.width, Screen.height);

            float heal = HealAlpha;
            if (heal > 0f)
            {
                GUI.color = new Color(HealGreen.r, HealGreen.g, HealGreen.b, heal);
                GUI.DrawTexture(screen, Texture2D.whiteTexture);
            }
            float dmg = DamageAlpha;
            if (dmg > 0f)
            {
                GUI.color = new Color(DamageRed.r, DamageRed.g, DamageRed.b, dmg);
                GUI.DrawTexture(screen, Vignette(), ScaleMode.StretchToFill);
            }

            Rect bar = BarRect;
            GUI.color = Background;
            GUI.DrawTexture(bar, Texture2D.whiteTexture);
            var inner = new Rect(bar.x + 2f, bar.y + 2f, bar.width - 4f, bar.height - 4f);
            if (_target == null)
            {
                GUI.color = NoTarget;
                GUI.DrawTexture(inner, Texture2D.whiteTexture);
            }
            else
            {
                GUI.color = Fill;
                GUI.DrawTexture(new Rect(inner.x, inner.y, inner.width * Fraction, inner.height), Texture2D.whiteTexture);
                if (_target.Protected)
                {
                    float pulse = 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * Mathf.PI * 2f * 2f));
                    GUI.color = new Color(1f, 1f, 1f, pulse);
                    DrawBorder(bar, 2f);
                }
            }
            GUI.color = prev;
            GUI.Label(bar, Label, _text);
        }

        static void DrawBorder(Rect r, float px)
        {
            Texture2D w = Texture2D.whiteTexture;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, px), w);
            GUI.DrawTexture(new Rect(r.x, r.yMax - px, r.width, px), w);
            GUI.DrawTexture(new Rect(r.x, r.y + px, px, r.height - 2f * px), w);
            GUI.DrawTexture(new Rect(r.xMax - px, r.y + px, px, r.height - 2f * px), w);
        }

        /// <summary>White with alpha rising from 0 in the centre to 1 at the edges; tinted by GUI.color.</summary>
        static Texture2D Vignette()
        {
            if (s_vignette != null) return s_vignette;
            const int size = 128;
            s_vignette = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "HealthHud Vignette", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
            };
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                float d = Mathf.Clamp01((Mathf.Sqrt(u * u + v * v) - 0.35f) / 0.95f);
                px[y * size + x] = new Color32(255, 255, 255, (byte)(255f * Mathf.SmoothStep(0f, 1f, d)));
            }
            s_vignette.SetPixels32(px);
            s_vignette.Apply(false, true);
            return s_vignette;
        }
    }
}
