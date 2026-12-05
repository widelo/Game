// Tiny bottom-left ammo readout (GDD: "equipped weapons and ammo count bottom left"): "REVOLVER  6 / 6",
// plus a red "EMPTY" for 0.8 s after a dry fire. Legacy OnGUI to match the other HUDs.
using UnityEngine;

namespace Game.Weapons
{
    [DisallowMultipleComponent]
    public sealed class AmmoHud : MonoBehaviour
    {
        public const float EmptyFlashSeconds = 0.8f;
        Gun _gun;
        GUIStyle _style, _empty;

        void OnGUI()
        {
            if (_gun == null) _gun = GetComponent<Gun>();
            if (_gun == null || (_gun.Held != null && !_gun.Held.IsShown)) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
                _style.normal.textColor = new Color(0.85f, 0.85f, 0.8f);
                _empty = new GUIStyle(_style);
                _empty.normal.textColor = new Color(0.9f, 0.15f, 0.12f);
            }
            var box = new Rect(12f, Screen.height - 38f, 168f, 26f);
            GUI.Box(box, GUIContent.none);
            var inner = new Rect(box.x + 8f, box.y, box.width - 8f, box.height);
            GUI.Label(inner, $"{Gun.DisplayName}  {_gun.Ammo} / {_gun.MaxAmmo}", _style);
            if (Time.time - _gun.LastDryFireTime < EmptyFlashSeconds && Mathf.Repeat(Time.time * 8f, 1f) < 0.6f)
                GUI.Label(new Rect(box.xMax + 8f, box.y, 80f, box.height), "EMPTY", _empty);
        }
    }
}
