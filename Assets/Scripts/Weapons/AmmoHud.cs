// The right-hand line, bottom left (GDD: "equipped weapons and ammo count bottom left"), one line:
//   "RIGHT HAND: Revolver 5/6   [RMB] fire  [Q] drop"
//   "RIGHT HAND: Medkit   [RMB] use  [Q] drop"
//   "RIGHT HAND: empty"
// plus a red "EMPTY" for 0.8 s after a dry fire. Hidden while the overhead debug view is up. Legacy OnGUI to match
// the other HUDs. Added by Gun; reads Game.Items.Hands.
using Game.Items;
using UnityEngine;

namespace Game.Weapons
{
    [DisallowMultipleComponent]
    public sealed class AmmoHud : MonoBehaviour
    {
        public const float EmptyFlashSeconds = 0.8f;
        public const string Prefix = "RIGHT HAND: ";
        Gun _gun;
        Hands _hands;
        Game.Debug.OverheadDebugView _overhead;
        GUIStyle _style, _empty;

        /// <summary>The line as drawn (public for tests).</summary>
        public static string Line(IEquippable held)
        {
            if (held == null || held.WorldObject == null) return Prefix + "empty";
            if (held is EquippablePickup p) return $"{Prefix}{p.HandStatus}   [RMB] {p.UseVerb}  [Q] drop";
            return $"{Prefix}{held.DisplayName}   [RMB] use  [Q] drop";
        }

        void OnGUI()
        {
            if (_gun == null) _gun = GetComponent<Gun>();
            if (_hands == null) _hands = GetComponent<Hands>();
            if (_overhead == null) _overhead = FindAnyObjectByType<Game.Debug.OverheadDebugView>();
            if (_overhead != null && _overhead.IsActive) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
                _style.normal.textColor = new Color(0.85f, 0.85f, 0.8f);
                _empty = new GUIStyle(_style);
                _empty.normal.textColor = new Color(0.9f, 0.15f, 0.12f);
            }
            string text = Line(_hands != null ? _hands.Held : null);
            float w = _style.CalcSize(new GUIContent(text)).x + 18f;
            var box = new Rect(12f, Screen.height - 38f, w, 26f);
            GUI.Box(box, GUIContent.none);
            GUI.Label(new Rect(box.x + 8f, box.y, box.width - 8f, box.height), text, _style);
            if (_gun != null && _gun.Armed && Time.time - _gun.LastDryFireTime < EmptyFlashSeconds
                && Mathf.Repeat(Time.time * 8f, 1f) < 0.6f)
                GUI.Label(new Rect(box.xMax + 8f, box.y, 80f, box.height), "EMPTY", _empty);
        }
    }
}
