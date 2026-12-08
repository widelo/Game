// Mood for the creeper, read-only: Wander -> Prowl, Approach -> Alert, Warn/Detonate -> Lunge (twitch and lean in).
using Game.Enemy;

namespace Game.Creeper
{
    public sealed class CreeperMoodProvider : MonsterMoodProvider
    {
        Creeper _creeper;

        protected override void Awake()
        {
            base.Awake();
            _creeper = GetComponent<Creeper>();
        }

        protected override Mood Evaluate()
        {
            if (_creeper == null) return Mood.Idle;
            switch (_creeper.State)
            {
                case CreeperState.Wander: return Mood.Prowl;
                case CreeperState.Approach: return Mood.Alert;
                case CreeperState.Warn:
                case CreeperState.Detonate: return Mood.Lunge;
                default: return Mood.Idle;
            }
        }
    }
}
