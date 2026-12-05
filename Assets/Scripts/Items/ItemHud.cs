// Small OnGUI flashes for the items, centred under the ObjectiveHud box (which spans y 8-54) with a line's gap
// left for the lantern-oil readout: "+50" in green for 1 s after a medkit, "TRIP WIRE" in red for 1.5 s after a
// wire snaps. Legacy OnGUI like every HUD in the project.
using UnityEngine;

namespace Game.Items
{
    [AddComponentMenu("Game/Item HUD")]
    public sealed class ItemHud : MonoBehaviour
    {
        public const float Top = 86f;
        public const float LineHeight = 30f;

        public ItemSpawner spawner;
        public float healFlashSeconds = 1f;
        public float tripFlashSeconds = 1.5f;

        GUIStyle _style;

        void OnGUI()
        {
            if (spawner == null) spawner = GetComponent<ItemSpawner>();
            if (spawner == null) return;
            float now = Time.time;
            bool heal = now - spawner.LastHealTime < healFlashSeconds;
            bool trip = now - spawner.LastTripTime < tripFlashSeconds;
            if (!heal && !trip) return;

            if (_style == null)
                _style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 22 };

            const float w = 300f;
            float y = Top;
            if (heal)
            {
                float a = 1f - (now - spawner.LastHealTime) / healFlashSeconds;
                _style.normal.textColor = new Color(0.4f, 1f, 0.5f, Mathf.Clamp01(a * 2f));
                GUI.Label(new Rect((Screen.width - w) * 0.5f, y, w, LineHeight), "+" + Mathf.RoundToInt(spawner.LastHealAmount), _style);
                y += LineHeight;
            }
            if (trip)
            {
                // Hard blink at 6 Hz so it reads as an alarm.
                float blink = Mathf.Repeat((now - spawner.LastTripTime) * 6f, 1f) < 0.6f ? 1f : 0.35f;
                _style.normal.textColor = new Color(1f, 0.15f, 0.12f, blink);
                GUI.Label(new Rect((Screen.width - w) * 0.5f, y, w, LineHeight), "TRIP WIRE", _style);
            }
        }
    }
}
