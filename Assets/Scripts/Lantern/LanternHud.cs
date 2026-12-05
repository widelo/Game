// Thin oil bar under the top-centre HUD stack (ObjectiveHud box y 8-54, RunDirector "LIVES" line y 56-78), offset
// right of centre: "OIL 2:14" and a bar that goes warm -> red below 25 %. Legacy OnGUI like the other HUDs.
using UnityEngine;

namespace Game.Lantern
{
    [DisallowMultipleComponent]
    public sealed class LanternHud : MonoBehaviour
    {
        public LanternSystem lantern;
        public const float Top = 82f, Width = 160f, Height = 16f, LowFraction = 0.25f;

        static readonly Color Warm = new Color(1f, 0.72f, 0.3f);
        static readonly Color Low = new Color(0.95f, 0.15f, 0.1f);

        GUIStyle _text;

        /// <summary>"OIL m:ss" for <paramref name="seconds"/> (rounded up so 0:00 means empty).</summary>
        public static string Format(float seconds)
        {
            int s = Mathf.Max(0, Mathf.CeilToInt(seconds));
            return $"OIL {s / 60}:{s % 60:00}";
        }

        void OnGUI()
        {
            if (lantern == null) lantern = GetComponent<LanternSystem>();
            if (lantern == null) return;
            if (_text == null)
                _text = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 11 };

            float f = lantern.Fraction;
            float x = Screen.width * 0.5f + 12f;
            var back = new Rect(x, Top, Width, Height);
            Color prev = GUI.color;

            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTexture(back, Texture2D.whiteTexture);
            Color fill = f < LowFraction ? Color.Lerp(Low, Warm, f / LowFraction * 0.35f) : Warm;
            if (f < LowFraction && Mathf.Repeat(Time.unscaledTime, 0.8f) < 0.25f) fill *= 0.7f; // low-oil pulse
            if (!lantern.IsLit) fill = new Color(0.4f, 0.4f, 0.4f);
            fill.a = 0.9f;
            GUI.color = fill;
            GUI.DrawTexture(new Rect(x + 2f, Top + 2f, (Width - 4f) * f, Height - 4f), Texture2D.whiteTexture);
            GUI.color = prev;

            _text.normal.textColor = Color.white;
            GUI.Label(back, lantern.IsLit ? Format(lantern.Oil) : Format(lantern.Oil) + " (OUT)", _text);
        }
    }
}
