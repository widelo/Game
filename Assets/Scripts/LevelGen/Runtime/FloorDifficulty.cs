// One row of the run's difficulty curve (LevelGenProfile.difficulty). A row applies from its fromFloor until the
// next row's fromFloor, and the last row holds for every floor after it. Floor 1 is the first floor of a run.
//
// Read by LevelBuilder (extra dark-room chance, folded into the generator settings) and by Game.Run.RunDirector
// (stalker count and speed, pushed into AStarDirector before each floor is built). An empty curve changes nothing:
// the profile's own darkRoomChance and the director's own enemyCount apply on every floor.
using System;
using UnityEngine;

namespace LevelGen.Unity
{
    [Serializable]
    public struct FloorDifficulty
    {
        [Min(1)] public int fromFloor;
        [Tooltip("Stalkers on the floor (AStarDirector.enemyCount, 1-4).")]
        [Range(1, 4)] public int stalkers;
        [Tooltip("Multiplier on every stalker speed. Keep chase (7.4 m/s at 1.0) under sprint (8.0 m/s): above " +
                 "about 1.07 a sprinting player can no longer pull away.")]
        [Range(0.5f, 1.5f)] public float stalkerSpeed;
        [Tooltip("Added to the profile's darkRoomChance on this floor (the sum is clamped to 0-1).")]
        [Range(0f, 1f)] public float extraDarkRoomChance;

        /// <summary>Creepers per floor: silent walkers that detonate next to the player (GDD "creeper").</summary>
        [Range(0, 6)] public int creepers;
        /// <summary>Medkits placed in random non-spawn rooms.</summary>
        [Range(0, 6)] public int medkits;
        /// <summary>Trip wires strung across random corridors; a tripped wire is a loud noise.</summary>
        [Range(0, 8)] public int tripwires;
        /// <summary>Lantern oil granted at the start of the floor, in seconds of burn at full flame.</summary>
        [Range(30f, 600f)] public float lanternOilSeconds;
        /// <summary>Oil cans placed in random rooms.</summary>
        [Range(0, 6)] public int oilCans;

        public FloorDifficulty(int fromFloor, int stalkers, float stalkerSpeed, float extraDarkRoomChance,
                               int creepers = 1, int medkits = 2, int tripwires = 2, float lanternOilSeconds = 180f, int oilCans = 2)
        {
            this.fromFloor = fromFloor;
            this.stalkers = stalkers;
            this.stalkerSpeed = stalkerSpeed;
            this.extraDarkRoomChance = extraDarkRoomChance;
            this.creepers = creepers;
            this.medkits = medkits;
            this.tripwires = tripwires;
            this.lanternOilSeconds = lanternOilSeconds;
            this.oilCans = oilCans;
        }

        /// <summary>Floor 1 as tuned today, then more stalkers, slightly faster, in darker floors.</summary>
        public static FloorDifficulty[] DefaultCurve() => new[]
        {
            new FloorDifficulty(1, 1, 1.00f, 0.00f, creepers: 1, medkits: 2, tripwires: 2, lanternOilSeconds: 200f, oilCans: 2),
            new FloorDifficulty(2, 2, 1.02f, 0.08f, creepers: 1, medkits: 2, tripwires: 2, lanternOilSeconds: 180f, oilCans: 2),
            new FloorDifficulty(4, 3, 1.04f, 0.15f, creepers: 2, medkits: 2, tripwires: 3, lanternOilSeconds: 160f, oilCans: 2),
            new FloorDifficulty(7, 3, 1.06f, 0.25f, creepers: 3, medkits: 1, tripwires: 4, lanternOilSeconds: 140f, oilCans: 1),
        };

        /// <summary>
        /// The row for <paramref name="floor"/>: the one with the highest fromFloor at or below it. Floors below the
        /// first row use the first row. False (and a neutral row) when the curve is null or empty.
        /// </summary>
        public static bool TryFor(FloorDifficulty[] curve, int floor, out FloorDifficulty row)
        {
            row = new FloorDifficulty(1, 3, 1f, 0f);
            if (curve == null || curve.Length == 0) return false;
            int best = -1;
            for (int i = 0; i < curve.Length; i++)
            {
                if (curve[i].fromFloor > floor) continue;
                if (best < 0 || curve[i].fromFloor >= curve[best].fromFloor) best = i;
            }
            if (best < 0)
            {
                // Every row starts above this floor: use the earliest one.
                best = 0;
                for (int i = 1; i < curve.Length; i++) if (curve[i].fromFloor < curve[best].fromFloor) best = i;
            }
            row = curve[best];
            return true;
        }
    }
}
