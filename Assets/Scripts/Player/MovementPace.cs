// One pace multiplier shared by the player and the stalkers.
//
// Playtest question for the final sprint: is a fast player in a dark level enough, or should everyone move a
// little slower? Pace scales the player's walk/sprint/crouch speeds and every stalker speed by the same factor,
// so the chase ratio (how close the monster gets to a sprinting player) stays the same while the whole game
// slows down. F2 (Game.Debug.LevelDebugController) flips between Normal and Slow at runtime.
using UnityEngine;

namespace Game.Player
{
    public static class MovementPace
    {
        public const float Normal = 1f;
        /// <summary>"Slightly slower": sprint 8.0 -> 6.8 m/s, stalker chase 7.4 -> 6.3 m/s.</summary>
        public const float Slow = 0.85f;

        static float scale = Normal;

        /// <summary>Multiplier applied to player and stalker movement speeds. Clamped to [0.5, 1.5].</summary>
        public static float Scale
        {
            get => scale;
            set => scale = Mathf.Clamp(value, 0.5f, 1.5f);
        }

        public static bool IsSlow => scale < Normal - 0.001f;

        /// <summary>Normal -> Slow -> Normal.</summary>
        public static void Toggle() => Scale = IsSlow ? Normal : Slow;

        // Statics survive play sessions when domain reload is off; every session starts at Normal.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetForPlaySession() => scale = Normal;
    }
}
