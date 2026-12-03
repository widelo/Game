// One switch for the developer keys and debug HUDs (R / N / P rebuild, L flat light, F1 HUD, F2 pace, Tab map,
// the A* status box). On in the editor, in development builds and in any build compiled with the GAME_DEV_TOOLS
// scripting define (the demo hand-off build adds it); off in the release build (CS462 > Build Windows64 Release),
// so a player cannot skip floors or see the debug overlays.
namespace Game.Player
{
    public static class DevTools
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || GAME_DEV_TOOLS
        public static readonly bool Enabled = true;
#else
        public static readonly bool Enabled = false;
#endif
    }
}
