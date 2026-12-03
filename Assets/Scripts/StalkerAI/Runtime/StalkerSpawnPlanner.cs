using System;
using System.Collections.Generic;
using LevelGen.Core;

namespace CS462.StalkerAI
{
    /// <summary>
    /// Chooses the rooms the stalkers start in.
    ///
    /// Farthest-first on its own puts every stalker on the deepest branch (the exit room and its neighbours,
    /// which are usually the key rooms), so three stalkers start out as one pack. This keeps the first pick
    /// (the deepest room) and then repeatedly takes the candidate whose nearest already-chosen room is the most
    /// corridors away. Rooms at least <see cref="MinCorridorsFromSpawn"/> corridors from the spawn are used
    /// before closer ones, so nobody starts next door to the player unless the floor is too small.
    /// </summary>
    public static class StalkerSpawnPlanner
    {
        public const int MinCorridorsFromSpawn = 2;

        /// <param name="layout">The generated floor.</param>
        /// <param name="candidateRooms">Room ids that are valid starts (reachable, not the spawn), farthest-first.</param>
        /// <param name="count">Stalkers wanted.</param>
        /// <returns>Indices into <paramref name="candidateRooms"/>, in spawn order, at most min(count, candidates).</returns>
        public static List<int> Pick(LevelLayout layout, IReadOnlyList<int> candidateRooms, int count)
        {
            var picks = new List<int>();
            if (layout == null || candidateRooms == null || count <= 0) return picks;
            int n = candidateRooms.Count;
            count = Math.Min(count, n);

            int spawnId = layout.SpawnRoom != null ? layout.SpawnRoom.Id : 0;
            int[] fromSpawn = layout.BfsDistances(spawnId);
            var fromChosen = new List<int[]>();
            var used = new bool[n];

            while (picks.Count < count)
            {
                bool farLeft = false;
                for (int i = 0; i < n; i++)
                    if (!used[i] && Corridors(fromSpawn, candidateRooms[i]) >= MinCorridorsFromSpawn) { farLeft = true; break; }

                int best = -1, bestGap = int.MinValue;
                for (int i = 0; i < n; i++)
                {
                    if (used[i]) continue;
                    int room = candidateRooms[i];
                    if (farLeft && Corridors(fromSpawn, room) < MinCorridorsFromSpawn) continue;
                    int gap = int.MaxValue;
                    foreach (int[] d in fromChosen) gap = Math.Min(gap, Corridors(d, room));
                    // Strictly greater: ties keep the earlier candidate, which is the one deeper in the level.
                    if (gap > bestGap) { best = i; bestGap = gap; }
                }
                if (best < 0) break;
                used[best] = true;
                picks.Add(best);
                fromChosen.Add(layout.BfsDistances(candidateRooms[best]));
            }
            return picks;
        }

        /// <summary>BFS corridor count; unreachable (-1) or out-of-range rooms count as infinitely far.</summary>
        static int Corridors(int[] distances, int room)
        {
            if (room < 0 || room >= distances.Length) return int.MaxValue;
            int d = distances[room];
            return d < 0 ? int.MaxValue : d;
        }
    }
}
