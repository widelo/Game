using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Linq;
using LevelGen.Core;
using LevelGen.Unity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

namespace Game.Editor
{
    /// <summary>
    /// Headless smoke test for the full build pipeline. Opens Main.unity, builds N seeds in edit mode,
    /// runs LevelValidator on each layout, checks that a NavMesh was baked, that the v2 content (ceilings,
    /// lights, props) actually reached the scene, that nothing got baked onto a ceiling or a tabletop,
    /// and that NavMesh.CalculatePath reaches every room centre and every corridor midpoint from spawn.
    ///
    /// v3 additions:
    ///  - the spawn room is a dead end: DoorCount == settings.SpawnMaxDoors (1 by default);
    ///  - the prefab-room template ("TeammateRoom") is actually placed at least once across the seed sweep,
    ///    and where it is placed the teammate's prefab was instantiated and a generated floor exists under it;
    ///  - the per-seed line reports template usage so a template that silently never gets picked is visible.
    ///
    /// v4 additions:
    ///  - the per-seed body is extracted into VerifySeed, so the 20-seed smoke run and the long stress sweep
    ///    apply byte-for-byte the same checks;
    ///  - BuildLevelsStress() runs LEVELGEN_SEEDS (default 200) seeds and reports aggregates instead of a
    ///    line per seed.
    ///
    /// v5 additions (demo build):
    ///  - generated ceilings carry a MeshCollider (and the NavMesh max-y check proves the ignoreFromBuild
    ///    modifier keeps them out of the bake);
    ///  - when the profile maps the hospital bed prefab, at least one bed instance appears over the sweep, and
    ///    every FITTED prefab prop's renderer bounds stay inside its Core footprint + 0.3 m;
    ///  - when Main.unity has a Game.Enemy.EnemySpawner: Enemies.Count == enemyCount, every enemy within 1 m of
    ///    the NavMesh, and a complete NavMesh path from each enemy to the player spawn. The enemy types are
    ///    resolved by NAME so this file compiles without the Game.Enemy assembly.
    ///
    /// v6 additions (core loop: keys, locked exit, prefab rotation):
    ///  - exactly one Exit room (when the profile asks for one) with ONE door and BfsDistance from spawn
    ///    >= ExitMinDistance when the level has >= 5 rooms; key count == the clamped request, keys never in the
    ///    exit or spawn room;
    ///  - Game.Objectives.ObjectiveTracker.Spawn(layout) is invoked (edit mode has no OnLevelBuilt subscribers):
    ///    an ExitGate within 2 m of builder.ExitDoorwayPoint, a KeyPickup within 1.5 m of every key room centre,
    ///    every key and the gate reachable on the NavMesh from spawn. Types resolved by NAME;
    ///  - every prefab-template room: the prefab instance's yaw == Room.TemplateRotationDeg; for every prefab
    ///    template with a known doorway side (not All), a 1.2 m sphere 1 m inside the doorway (y 1.2) overlaps
    ///    NO prefab collider (floor/ceiling slabs excluded) - proof that rotation turned the authored opening
    ///    onto the corridor; every prefab-template room also gets the instance / footprint / floor checks;
    ///  - every prefab template with a known doorway side is placed at least once over the sweep (counts per
    ///    template are logged);
    ///  - EndRoom and SpawnRoom templates must each be placed on >= 75% of the seeds (15 of 20).
    ///
    /// Run: Unity.exe -batchmode -nographics -quit -projectPath ... -executeMethod Game.Editor.HeadlessVerify.BuildLevels
    ///      Unity.exe -batchmode -nographics -quit -projectPath ... -executeMethod Game.Editor.HeadlessVerify.BuildLevelsStress
    /// Exits with code 1 on any failure. Inspector callers use Run(false) so the editor survives.
    /// </summary>
    public static class HeadlessVerify
    {
        const int SeedCount = 20;

        /// <summary>Default seed count for the stress sweep, overridable with the LEVELGEN_SEEDS env var.</summary>
        const int DefaultStressSeeds = 200;

        /// <summary>Walkable surfaces are all at y=0, so any NavMesh vertex above this is a bake on furniture or a ceiling.</summary>
        const float MaxNavVertexY = 0.5f;

        /// <summary>Template whose placement is required at least once over the sweep (the prefab-room demo).</summary>
        const string PrefabTemplateName = "TeammateRoom";

        const string TeammateTemplateAssetPath = "Assets/LevelGen/Templates/TeammateRoom.asset";

        const string SpawnTemplateName = SceneBootstrap.SpawnTemplateName;
        const string EndTemplateName = SceneBootstrap.EndTemplateName;

        /// <summary>Fraction of seeds on which SpawnRoom / EndRoom must be placed (15 of 20).</summary>
        const float RequiredSpecialRoomShare = 0.75f;

        // Probe just the doorway itself (reach ~1.4 m inside): a furnished prefab may have a sink or a
        // stall wall two metres in, which is fine for the player and must not read as a blocked door.
        const float DoorwayProbeInset = 0.5f;
        const float DoorwayProbeHeight = 1.2f;
        const float DoorwayProbeRadius = 0.9f;
        const float GateMaxDistance = 2.0f;
        const float KeyMaxDistance = 1.5f;

        [MenuItem("CS462/Headless Verify (20 seeds)")]
        public static void BuildLevels() { Run(true); }

        [MenuItem("CS462/Headless Verify - Stress (LEVELGEN_SEEDS, default 200)")]
        public static void BuildLevelsStress() { RunStress(true); }

        /// <summary>Existing signature, preserved: the 20-seed sweep starting at seed 0.</summary>
        public static bool Run(bool exitOnDone) { return Run(exitOnDone, SeedCount, 0); }

        // ------------------------------------------------------------------ per-seed result

        /// <summary>Everything one seed contributes to the log line and to the stress aggregates.</summary>
        struct SeedStats
        {
            public bool LayoutOk;
            public int Rooms, Corridors, Ellipses;
            public int Props, LayoutProps, Lights, LayoutLights;
            public int Renderers, NavVerts, PrefabRooms;
            public float NavMaxY;
            public long BuildMs;
            public int WidenedRooms;
            public int BedInstances, FittedProps, Enemies;
            public int AuthoringWarnings;
            public string TemplateUsage;
            public Dictionary<string, int> TemplateCounts;
            public bool SpawnTemplatePlaced, EndTemplatePlaced;
            public int RotatedPrefabRooms;
            public int Creepers, Medkits, Tripwires, OilCans;   // -1 when the system is absent
        }

        // ------------------------------------------------------------------ the 20-seed smoke run

        /// <summary>
        /// Returns true when every seed passed. <paramref name="exitOnDone"/> false keeps the editor alive.
        /// <paramref name="seedCount"/> seeds are built starting at <paramref name="firstSeed"/>.
        /// </summary>
        public static bool Run(bool exitOnDone, int seedCount, int firstSeed)
        {
            LevelBuilder builder = OpenMainScene();
            if (builder == null) return Fail("no LevelBuilder in Main.unity", exitOnDone);

            // Name of the prefab the TeammateRoom template points at, read from the asset so this verifier
            // never hardcodes "Floor" - renaming the prefab must not quietly disable the check.
            string prefabName = ReadTemplatePrefabName(TeammateTemplateAssetPath);
            PropMap propMap = PropMap.Read(builder);
            s_templatePrefabs = ReadTemplatePrefabs(builder);

            var failures = new List<string>();
            CheckPlayerComponents(failures);
            int prefabRoomCount = 0;   // rooms built from PrefabTemplateName, summed over every seed
            int bedInstances = 0, fittedProps = 0;
            int spawnSeeds = 0, endSeeds = 0, rotatedPrefabRooms = 0;
            var templateTotals = new Dictionary<string, int>();

            for (int i = 0; i < seedCount; i++)
            {
                int seed = firstSeed + i;
                SeedStats s = VerifySeed(builder, seed, prefabName, propMap, failures);
                prefabRoomCount += s.PrefabRooms;
                bedInstances += s.BedInstances;
                fittedProps += s.FittedProps;
                if (s.SpawnTemplatePlaced) spawnSeeds++;
                if (s.EndTemplatePlaced) endSeeds++;
                rotatedPrefabRooms += s.RotatedPrefabRooms;
                AddTotals(templateTotals, s.TemplateCounts);
                if (!s.LayoutOk) continue;

                UnityEngine.Debug.Log($"[HeadlessVerify] seed={seed} rooms={s.Rooms} corridors={s.Corridors} " +
                          $"ellipses={s.Ellipses} " +
                          $"props={s.Props}/{s.LayoutProps} lights={s.Lights}/{s.LayoutLights} " +
                          $"navVerts={s.NavVerts} navMaxY={s.NavMaxY:F2} renderers={s.Renderers} " +
                          $"buildMs={s.BuildMs} " +
                          $"spawnDoors={SpawnDoors(builder)} exit={ExitSummary(builder)} " +
                          $"beds={s.BedInstances} fittedProps={s.FittedProps} enemies={s.Enemies} " +
                          $"creepers={N(s.Creepers)} medkits={N(s.Medkits)} wires={N(s.Tripwires)} oilCans={N(s.OilCans)} " +
                          $"templates={{{s.TemplateUsage}}}");
            }

            // The prefab-room template existing but never being placed is the quiet failure mode of the whole
            // templates feature, so it is an error rather than a warning.
            UnityEngine.Debug.Log($"[HeadlessVerify] rooms built from template \"{PrefabTemplateName}\" across " +
                                  $"{seedCount} seeds: {prefabRoomCount}");
            if (prefabRoomCount < 1)
                failures.Add($"template \"{PrefabTemplateName}\" was never placed in {seedCount} seeds " +
                             "(is it in the profile's templates list, and does its footprint fit a lattice cell?)");
            CheckBedSweep(propMap, bedInstances, fittedProps, seedCount, failures);
            CheckSpecialRoomSweep(seedCount, spawnSeeds, endSeeds, rotatedPrefabRooms, templateTotals, failures);
            CheckPrefabTemplateSweep(seedCount, templateTotals, failures);

            if (failures.Count > 0)
            {
                UnityEngine.Debug.LogError("[HeadlessVerify] FAILED\n" + string.Join("\n", failures));
                if (exitOnDone) EditorApplication.Exit(1);
                return false;
            }
            if (!CheckOverheadView(builder, exitOnDone)) return false;

            UnityEngine.Debug.Log($"[HeadlessVerify] PASSED {seedCount} seeds");
            if (exitOnDone && Application.isBatchMode) EditorApplication.Exit(0);
            return true;
        }

        // ------------------------------------------------------------------ the stress sweep

        /// <summary>
        /// Long sweep for CI: LEVELGEN_SEEDS (default 200) seeds through exactly the same per-seed checks as
        /// <see cref="Run(bool,int,int)"/>, but reporting one summary line per 20 seeds plus totals instead of
        /// a line per seed. Exits 1 on any failure.
        /// </summary>
        public static bool RunStress(bool exitOnDone)
        {
            int seedCount = ReadSeedCountFromEnv();
            UnityEngine.Debug.Log($"[HeadlessVerify] STRESS start seeds={seedCount} (LEVELGEN_SEEDS)");

            LevelBuilder builder = OpenMainScene();
            if (builder == null) return StressFail("no LevelBuilder in Main.unity", exitOnDone);

            string prefabName = ReadTemplatePrefabName(TeammateTemplateAssetPath);
            PropMap propMap = PropMap.Read(builder);
            s_templatePrefabs = ReadTemplatePrefabs(builder);

            var failures = new List<string>();
            CheckPlayerComponents(failures);
            int bedInstances = 0, fittedProps = 0;
            int spawnSeeds = 0, endSeeds = 0, rotatedPrefabRooms = 0;
            var templateTotals = new Dictionary<string, int>();

            long totalBuildMs = 0, maxBuildMs = 0;
            int minProps = int.MaxValue, maxProps = 0;
            int minLights = int.MaxValue, maxLights = 0;
            int prefabRoomCount = 0, authoringWarnings = 0, widenedRooms = 0, okSeeds = 0;

            // Per-chunk accumulators, reset every 20 seeds.
            long chunkBuildMs = 0;
            int chunkSeeds = 0, chunkFailuresAtStart = 0;

            for (int i = 0; i < seedCount; i++)
            {
                if (i % 20 == 0) { chunkBuildMs = 0; chunkSeeds = 0; chunkFailuresAtStart = failures.Count; }

                SeedStats s = VerifySeed(builder, i, prefabName, propMap, failures);
                prefabRoomCount += s.PrefabRooms;
                bedInstances += s.BedInstances;
                fittedProps += s.FittedProps;
                authoringWarnings += s.AuthoringWarnings;
                widenedRooms += s.WidenedRooms;
                if (s.SpawnTemplatePlaced) spawnSeeds++;
                if (s.EndTemplatePlaced) endSeeds++;
                rotatedPrefabRooms += s.RotatedPrefabRooms;
                totalBuildMs += s.BuildMs;
                chunkBuildMs += s.BuildMs;
                chunkSeeds++;
                if (s.BuildMs > maxBuildMs) maxBuildMs = s.BuildMs;

                if (s.LayoutOk)
                {
                    okSeeds++;
                    if (s.LayoutProps < minProps) minProps = s.LayoutProps;
                    if (s.LayoutProps > maxProps) maxProps = s.LayoutProps;
                    if (s.LayoutLights < minLights) minLights = s.LayoutLights;
                    if (s.LayoutLights > maxLights) maxLights = s.LayoutLights;
                    if (s.TemplateCounts != null)
                        foreach (var kv in s.TemplateCounts)
                        {
                            templateTotals.TryGetValue(kv.Key, out int n);
                            templateTotals[kv.Key] = n + kv.Value;
                        }
                }

                bool lastSeed = i == seedCount - 1;
                if ((i + 1) % 20 == 0 || lastSeed)
                    UnityEngine.Debug.Log($"[HeadlessVerify] STRESS seeds {i + 1 - chunkSeeds}-{i}: " +
                        $"avgBuildMs={(chunkSeeds > 0 ? chunkBuildMs / (double)chunkSeeds : 0):F1} " +
                        $"newFailures={failures.Count - chunkFailuresAtStart} " +
                        $"runningFailures={failures.Count}");
            }

            if (minProps == int.MaxValue) minProps = 0;
            if (minLights == int.MaxValue) minLights = 0;

            // NOTE: the NavMesh bake happens inside LevelBuilder.Build(), which this verifier may not modify,
            // so the bake cannot be timed separately from the rest of the build. buildMs is the whole
            // generate + geometry + bake pass; it is the only timing a Stopwatch around Build can give.
            UnityEngine.Debug.Log($"[HeadlessVerify] STRESS totals: seeds={seedCount} okSeeds={okSeeds} " +
                $"avgBuildMs={(seedCount > 0 ? totalBuildMs / (double)seedCount : 0):F1} maxBuildMs={maxBuildMs} " +
                $"(navmesh bake is included in buildMs and is not separable from outside LevelBuilder) " +
                $"props=[{minProps}..{maxProps}] lights=[{minLights}..{maxLights}] " +
                $"prefabRooms={prefabRoomCount} prefabAuthoringWarnings={authoringWarnings} " +
                $"widenedSampleRooms={widenedRooms} " +
                $"templates={{{string.Join(", ", templateTotals.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Select(kv => $"{kv.Key} x{kv.Value}"))}}}");

            if (prefabRoomCount < 1)
                failures.Add($"template \"{PrefabTemplateName}\" was never placed in {seedCount} seeds");
            CheckBedSweep(propMap, bedInstances, fittedProps, seedCount, failures);
            CheckSpecialRoomSweep(seedCount, spawnSeeds, endSeeds, rotatedPrefabRooms, templateTotals, failures);
            CheckPrefabTemplateSweep(seedCount, templateTotals, failures);

            if (failures.Count > 0)
            {
                UnityEngine.Debug.LogError($"[HeadlessVerify] STRESS FAILED {seedCount} seeds, " +
                                           $"{failures.Count} failures\n" + string.Join("\n", failures));
                if (exitOnDone) EditorApplication.Exit(1);
                return false;
            }
            if (!CheckOverheadView(builder, exitOnDone)) return false;

            UnityEngine.Debug.Log($"[HeadlessVerify] STRESS PASSED {seedCount} seeds");
            if (exitOnDone && Application.isBatchMode) EditorApplication.Exit(0);
            return true;
        }

        static int ReadSeedCountFromEnv()
        {
            string raw = System.Environment.GetEnvironmentVariable("LEVELGEN_SEEDS");
            if (!string.IsNullOrEmpty(raw) && int.TryParse(raw.Trim(), out int n) && n > 0) return n;
            if (!string.IsNullOrEmpty(raw))
                UnityEngine.Debug.LogWarning($"[HeadlessVerify] LEVELGEN_SEEDS=\"{raw}\" is not a positive " +
                                             $"integer; using {DefaultStressSeeds}");
            return DefaultStressSeeds;
        }

        static LevelBuilder OpenMainScene()
        {
            EditorSceneManager.OpenScene("Assets/Scenes/Main.unity", OpenSceneMode.Single);
            return Object.FindAnyObjectByType<LevelBuilder>();
        }

        static string SpawnDoors(LevelBuilder builder)
        {
            Room spawn = builder.CurrentLayout != null ? builder.CurrentLayout.SpawnRoom : null;
            return spawn != null ? spawn.DoorCount.ToString() : "-";
        }

        static bool StressFail(string msg, bool exitOnDone)
        {
            UnityEngine.Debug.LogError("[HeadlessVerify] STRESS FAILED: " + msg);
            if (exitOnDone) EditorApplication.Exit(1);
            return false;
        }

        // ------------------------------------------------------------------ one seed, end to end

        /// <summary>
        /// Builds one seed and applies every check. Appends to <paramref name="failures"/>; the returned stats
        /// are what the two callers turn into their log lines. LayoutOk false means the build produced nothing
        /// usable and the rest of the stats are meaningless.
        /// </summary>
        static SeedStats VerifySeed(LevelBuilder builder, int seed, string prefabName, PropMap propMap, List<string> failures)
        {
            var stats = new SeedStats();

            var sw = Stopwatch.StartNew();
            builder.Build(seed);
            sw.Stop();
            stats.BuildMs = sw.ElapsedMilliseconds;

            LevelLayout layout = builder.CurrentLayout;
            if (layout == null) { failures.Add($"seed {seed}: CurrentLayout null"); return stats; }

            foreach (var msg in LevelValidator.Validate(layout)) failures.Add($"seed {seed}: validator: {msg}");

            CountContents(layout, out int layoutLights, out int layoutProps);
            stats.LayoutLights = layoutLights;
            stats.LayoutProps = layoutProps;
            stats.Rooms = layout.Rooms.Count;
            stats.Corridors = layout.Corridors.Count;
            stats.Ellipses = layout.Rooms.Count(r => r.Shape == RoomShape.Ellipse);
            stats.TemplateUsage = TemplateUsage(layout);
            stats.TemplateCounts = layout.Rooms
                .GroupBy(r => string.IsNullOrEmpty(r.TemplateName) ? "(none)" : r.TemplateName)
                .ToDictionary(g => g.Key, g => g.Count());

            // ---- v3: the spawn room is a single-entrance dead end ----
            CheckSpawnDoors(seed, layout, failures);

            // ---- v6: exit room + key roles ----
            CheckExitAndKeyRoles(seed, layout, failures);
            stats.SpawnTemplatePlaced = layout.Rooms.Any(r => r.TemplateName == SpawnTemplateName);
            stats.EndTemplatePlaced = layout.Rooms.Any(r => r.TemplateName == EndTemplateName);

            // ---- v6: prefab rooms are rotated as the layout says, and the spawn/end doorway is open ----
            stats.RotatedPrefabRooms = CheckPrefabRotations(seed, builder, layout, failures);

            // ---- v2 scene content ----
            var renderers = builder.transform.GetComponentsInChildren<MeshRenderer>(true);
            stats.Renderers = renderers.Length;
            if (!renderers.Any(r => r.name.Contains("Ceiling")))
                failures.Add($"seed {seed}: no MeshRenderer with \"Ceiling\" in its name");

            // ---- v5: generated ceilings collide (and are kept out of the bake - see the NavMesh max-y check) ----
            CheckCeilingColliders(seed, renderers, failures);

            // ---- v5: teammates' prop prefabs ----
            CheckPrefabProps(seed, builder, layout, propMap, ref stats, failures);

            int enabledLights = builder.transform.GetComponentsInChildren<Light>(true)
                                       .Count(l => l.enabled && l.gameObject.activeInHierarchy);
            stats.Lights = enabledLights;
            if (enabledLights < layout.Rooms.Count)
                failures.Add($"seed {seed}: {enabledLights} enabled lights < {layout.Rooms.Count} rooms");

            int propObjects = builder.transform.GetComponentsInChildren<Transform>(true)
                                     .Count(t => t.name.StartsWith("Prop_"));
            stats.Props = propObjects;
            if (propObjects != layoutProps)
                failures.Add($"seed {seed}: {propObjects} Prop_* objects != {layoutProps} layout props");

            // ---- v3: prefab rooms reached the scene (every prefab template, not only TeammateRoom) ----
            foreach (var room in layout.Rooms)
            {
                if (string.IsNullOrEmpty(room.TemplateName)) continue;
                if (room.TemplateName == PrefabTemplateName) stats.PrefabRooms++;
                string roomPrefab = room.TemplateName == PrefabTemplateName ? prefabName : null;
                if (roomPrefab == null && !s_templatePrefabs.TryGetValue(room.TemplateName, out roomPrefab)) continue;
                CheckPrefabRoom(seed, builder, room, roomPrefab, failures);
            }

            // ---- NavMesh ----
            var tri = NavMesh.CalculateTriangulation();
            if (tri.vertices.Length == 0) { failures.Add($"seed {seed}: NavMesh has 0 vertices"); return stats; }
            stats.NavVerts = tri.vertices.Length;

            float maxY = tri.vertices.Max(v => v.y);
            stats.NavMaxY = maxY;
            if (maxY > MaxNavVertexY)
                failures.Add($"seed {seed}: NavMesh vertex at y={maxY:F2} > {MaxNavVertexY} (baked on a ceiling or furniture top - " +
                             "ceilings now have MeshColliders, so is their ignoreFromBuild NavMeshModifier missing?)");

            var spawn = builder.PlayerSpawnPoint;
            if (!NavMesh.SamplePosition(spawn, out var spawnHit, 1.0f, NavMesh.AllAreas))
            { failures.Add($"seed {seed}: spawn point not on NavMesh"); return stats; }

            // ---- v5: placeholder enemy ----
            stats.Enemies = CheckEnemies(seed, layout, spawnHit.position, failures);

            // ---- v6: keys + exit gate exist where the layout says, and are reachable ----
            CheckObjectives(seed, builder, layout, spawnHit.position, failures);

            // ---- per-floor threats and items against the profile's floor row ----
            CheckFloorSystems(seed, builder, layout, failures, ref stats);

            var widened = new List<int>();
            var authoredRooms = new List<string>();
            foreach (var room in layout.Rooms)
            {
                var target = builder.RoomWorldCenter(room.Id);
                // Rooms whose walls come from a hand-built prefab own their doorways: the generator cannot
                // cut openings into them, so until the prefab is authored with doors its interior may be
                // sealed. That is an authoring warning, not a generator failure (the room is a dead end by
                // template rule, so it never cuts off the rest of the level).
                if (room.Template != null && !room.Template.GenerateWalls)
                {
                    var scratch = new List<string>();
                    if (!CheckPath(seed, $"room {room.Id} ({room.TemplateName})", spawnHit.position, target, 1.5f, scratch, null))
                        authoredRooms.Add($"room {room.Id} ({room.TemplateName}) interior not reachable - prefab needs a doorway on its corridor side");
                    continue;
                }
                if (CheckPath(seed, $"room {room.Id} ({room.Shape},{room.Role},{room.Type},{room.TemplateName})",
                              spawnHit.position, target, 1.0f, failures, null))
                    continue;
                // Props keep MouthClearance and room-centre clearance, so a centre miss means the
                // sample radius was just too tight (ellipse edge, prop skirt). Retry wider and report it.
                widened.Add(room.Id);
                CheckPath(seed, $"room {room.Id} (wide sample)", spawnHit.position, target, 1.5f, failures, null);
            }
            foreach (var c in layout.Corridors)
            {
                var mid = LevelBuilder.ToWorld((c.Path[0] + c.Path[c.Path.Count - 1]) * 0.5);
                CheckPath(seed, $"corridor {c.Id} midpoint", spawnHit.position, mid, 1.0f, failures, failures);
            }
            stats.WidenedRooms = widened.Count;
            stats.AuthoringWarnings = authoredRooms.Count;
            if (widened.Count > 0)
                UnityEngine.Debug.LogWarning($"[HeadlessVerify] seed={seed} rooms needing a 1.5 m sample: {string.Join(",", widened)}");
            if (authoredRooms.Count > 0)
                UnityEngine.Debug.LogWarning($"[HeadlessVerify] seed={seed} prefab authoring: {string.Join("; ", authoredRooms)}");

            stats.LayoutOk = true;
            return stats;
        }

        /// <summary>
        /// Smoke-test the overhead debug view: hides every ceiling, restores every ceiling. Returns false (and
        /// exits 1 when asked) on a failure, true when it passes or the scene has no OverheadDebugView.
        /// </summary>
        static bool CheckOverheadView(LevelBuilder builder, bool exitOnDone)
        {
            var overhead = Object.FindAnyObjectByType<Game.Debug.OverheadDebugView>();
            if (overhead == null)
            {
                UnityEngine.Debug.LogWarning("[HeadlessVerify] no OverheadDebugView in scene (regenerate Main.unity)");
                return true;
            }

            int ceilings = builder.GetComponentsInChildren<Renderer>().Count(r => r.gameObject.name.StartsWith("Ceiling"));
            overhead.Enter();
            int visibleWhileOverhead = builder.GetComponentsInChildren<Renderer>().Count(r => r.gameObject.name.StartsWith("Ceiling") && r.enabled);
            bool fogOff = !RenderSettings.fog;
            overhead.Exit();
            int visibleAfter = builder.GetComponentsInChildren<Renderer>().Count(r => r.gameObject.name.StartsWith("Ceiling") && r.enabled);
            UnityEngine.Debug.Log($"[HeadlessVerify] overhead: ceilings={ceilings} hiddenOk={visibleWhileOverhead == 0} fogOff={fogOff} restoredOk={visibleAfter == ceilings}");
            if (visibleWhileOverhead != 0 || !fogOff || visibleAfter != ceilings)
            {
                UnityEngine.Debug.LogError("[HeadlessVerify] FAILED overhead view toggle");
                if (exitOnDone) EditorApplication.Exit(1);
                return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ v3 checks

        /// <summary>
        /// The spawn/exit room must be a leaf of the corridor tree when SpawnMaxDoors is 1 - that is the whole
        /// point of the setting, and loop edges are the thing most likely to break it.
        /// </summary>
        static void CheckSpawnDoors(int seed, LevelLayout layout, List<string> failures)
        {
            var spawn = layout.SpawnRoom;
            if (spawn == null) { failures.Add($"seed {seed}: no room with Role == Spawn"); return; }

            int want = layout.Settings != null ? layout.Settings.SpawnMaxDoors : 1;
            if (spawn.DoorCount < 1)
                failures.Add($"seed {seed}: spawn room {spawn.Id} has 0 doors (unreachable)");
            else if (want == 1 && spawn.DoorCount != 1)
                failures.Add($"seed {seed}: spawn room {spawn.Id} DoorCount={spawn.DoorCount}, expected 1 (SpawnMaxDoors=1)");
            else if (spawn.DoorCount > want)
                failures.Add($"seed {seed}: spawn room {spawn.Id} DoorCount={spawn.DoorCount} > SpawnMaxDoors={want}");
        }

        /// <summary>
        /// A prefab-backed room must have (a) the teammate's prefab instantiated under its room object and
        /// (b) a generated floor under it - the two halves of "we generate a floor under your prefab".
        /// </summary>
        static void CheckPrefabRoom(int seed, LevelBuilder builder, Room room, string prefabName, List<string> failures)
        {
            var holder = FindRoomObject(builder, room.Id);
            if (holder == null)
            {
                failures.Add($"seed {seed}: room {room.Id} (template {room.TemplateName}) has no \"Room_{room.Id}*\" object in the scene");
                return;
            }

            if (string.IsNullOrEmpty(prefabName))
            {
                UnityEngine.Debug.LogWarning($"[HeadlessVerify] seed={seed} room {room.Id}: no prefab name resolved for " +
                                             $"template {room.TemplateName} - prefab-instance check skipped");
            }
            else
            {
                // Unity names an instantiated prefab after the prefab itself ("Floor", "Floor (1)"). The generated
                // floor mesh object is "Floor_<id>", which also starts with "Floor", so it is excluded explicitly.
                bool hasInstance = holder.GetComponentsInChildren<Transform>(true)
                    .Any(t => t != holder && t.name.StartsWith(prefabName) && !IsGeneratedFloorObject(t.name, room.Id));
                if (!hasInstance)
                    failures.Add($"seed {seed}: room {room.Id} (template {room.TemplateName}) has no child starting with " +
                                 $"\"{prefabName}\" - the prefab was not instantiated");
            }

            // (c) The prefab's colliders must stay inside the room footprint (+0.5 m slack). A prefab whose
            // geometry is not centred on its root, or whose footprint was measured wrong, leaks into corridors
            // and neighbouring rooms and silently cuts the NavMesh - exactly the failure this guards against.
            if (!string.IsNullOrEmpty(prefabName))
            {
                var instance = holder.GetComponentsInChildren<Transform>(true)
                    .FirstOrDefault(t => t != holder && t.name.StartsWith(prefabName) && !IsGeneratedFloorObject(t.name, room.Id));
                if (instance != null)
                {
                    Physics.SyncTransforms();
                    bool any = false; Bounds b = default;
                    foreach (var col in instance.GetComponentsInChildren<Collider>(true))
                    {
                        if (!any) { b = col.bounds; any = true; } else b.Encapsulate(col.bounds);
                    }
                    if (any)
                    {
                        var c = LevelBuilder.ToWorld(room.Center);
                        float slack = 0.5f;
                        float overX = Mathf.Max(b.max.x - (c.x + (float)room.HalfX), (c.x - (float)room.HalfX) - b.min.x);
                        float overZ = Mathf.Max(b.max.z - (c.z + (float)room.HalfZ), (c.z - (float)room.HalfZ) - b.min.z);
                        float over = Mathf.Max(overX, overZ);
                        if (over > slack)
                            failures.Add($"seed {seed}: room {room.Id} prefab \"{prefabName}\" colliders extend {over:F2} m beyond the " +
                                         $"{room.SizeX:F1}x{room.SizeZ:F1} footprint (bounds z [{b.min.z:F1},{b.max.z:F1}], room z " +
                                         $"[{c.z - (float)room.HalfZ:F1},{c.z + (float)room.HalfZ:F1}]) - check prefabOffset / root centring");
                    }
                }
            }

            // v6: a template whose prefab brings its own floor sets GenerateFloor off; then the prefab must
            // carry colliders instead (the NavMesh bakes on them), which the reachability checks cover.
            if (room.Template != null && !room.Template.GenerateFloor) return;
            bool hasFloor = holder.GetComponentsInChildren<MeshFilter>(true).Any(mf =>
                mf.sharedMesh != null &&
                (mf.sharedMesh.name.StartsWith("RoomFloor") || IsGeneratedFloorObject(mf.gameObject.name, room.Id)));
            if (!hasFloor)
                failures.Add($"seed {seed}: room {room.Id} (template {room.TemplateName}) has no generated floor mesh " +
                             "(expected a mesh named RoomFloor_* or an object named Floor_<id>)");
        }

        static bool IsGeneratedFloorObject(string name, int roomId) => name == $"Floor_{roomId}";

        /// <summary>
        /// Room objects are named "Room_&lt;id&gt;_&lt;role&gt;_&lt;type&gt;_&lt;shape&gt;" under the builder's level root.
        /// Matched by name (not by LevelBuilder.RoomObjects) so this verifier keeps working across both the old
        /// and the new builder; the id boundary check stops Room_1 matching Room_12.
        /// </summary>
        static Transform FindRoomObject(LevelBuilder builder, int roomId)
        {
            string exact = $"Room_{roomId}";
            string prefix = $"Room_{roomId}_";
            foreach (var t in builder.transform.GetComponentsInChildren<Transform>(true))
                if (t.name == exact || t.name.StartsWith(prefix)) return t;
            return null;
        }

        /// <summary>"Procedural x5, TeammateRoom x1" for the per-seed log line.</summary>
        static string TemplateUsage(LevelLayout layout)
        {
            return string.Join(", ", layout.Rooms
                .GroupBy(r => string.IsNullOrEmpty(r.TemplateName) ? "(none)" : r.TemplateName)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
                .Select(g => $"{g.Key} x{g.Count()}"));
        }

        /// <summary>
        /// Name of the GameObject in a RoomTemplateAsset's "prefab" slot. Read through SerializedObject so this
        /// file does not take a compile-time dependency on the RoomTemplateAsset field layout.
        /// </summary>
        static string ReadTemplatePrefabName(string assetPath)
        {
            var asset = AssetDatabase.LoadAssetAtPath<ScriptableObject>(assetPath);
            if (asset == null)
            {
                UnityEngine.Debug.LogWarning($"[HeadlessVerify] no template asset at {assetPath} " +
                                             "(run CS462/Create Default Level Gen Assets)");
                return null;
            }
            var prop = new SerializedObject(asset).FindProperty("prefab");
            var go = prop != null ? prop.objectReferenceValue : null;
            if (go == null)
            {
                UnityEngine.Debug.LogWarning($"[HeadlessVerify] {assetPath} has no prefab assigned");
                return null;
            }
            return go.name;
        }

        // ------------------------------------------------------------------ v6 checks (core loop)

        /// <summary>Template name -> prefab GameObject name, for every template in the profile that has a prefab.</summary>
        static Dictionary<string, string> s_templatePrefabs = new Dictionary<string, string>();

        /// <summary>Template name -> authored door sides, for the same templates as <see cref="s_templatePrefabs"/>.</summary>
        static Dictionary<string, DoorSides> s_templateDoors = new Dictionary<string, DoorSides>();

        /// <summary>A prefab template with a doorway on a known side (not None, not All).</summary>
        static bool HasDetectedDoor(string templateName) =>
            !string.IsNullOrEmpty(templateName) && s_templateDoors.TryGetValue(templateName, out var d) &&
            d != DoorSides.None && d != DoorSides.All;

        static Dictionary<string, string> ReadTemplatePrefabs(LevelBuilder builder)
        {
            var map = new Dictionary<string, string>();
            s_templateDoors = new Dictionary<string, DoorSides>();
            Object profile = new SerializedObject(builder).FindProperty("profile")?.objectReferenceValue;
            if (profile == null) profile = AssetDatabase.LoadAssetAtPath<ScriptableObject>(SceneBootstrap.ProfileAssetPath);
            if (profile == null) return map;
            var list = new SerializedObject(profile).FindProperty("templates");
            if (list == null || !list.isArray) return map;
            for (int i = 0; i < list.arraySize; i++)
            {
                var t = list.GetArrayElementAtIndex(i).objectReferenceValue;
                if (t == null) continue;
                var so = new SerializedObject(t);
                var prefab = so.FindProperty("prefab")?.objectReferenceValue;
                if (prefab == null) continue;
                string name = so.FindProperty("templateName")?.stringValue;
                if (string.IsNullOrEmpty(name)) name = t.name;
                map[name] = prefab.name;
                if (t is RoomTemplateAsset rta) s_templateDoors[name] = rta.AllowedDoors;
            }
            UnityEngine.Debug.Log("[HeadlessVerify] prefab templates: " +
                                  (map.Count == 0 ? "(none)" : string.Join(", ", map.Select(kv => $"{kv.Key}->{kv.Value}"))));
            return map;
        }

        static void AddTotals(Dictionary<string, int> totals, Dictionary<string, int> counts)
        {
            if (counts == null) return;
            foreach (var kv in counts)
            {
                totals.TryGetValue(kv.Key, out int n);
                totals[kv.Key] = n + kv.Value;
            }
        }

        static string ExitSummary(LevelBuilder builder)
        {
            var layout = builder.CurrentLayout;
            Room exit = layout != null ? layout.ExitRoom : null;
            if (exit == null) return "-";
            Room spawn = layout.SpawnRoom;
            int d = spawn != null ? layout.BfsDistances(spawn.Id)[exit.Id] : -1;
            return $"{exit.Id}(doors={exit.DoorCount},hops={d},{exit.TemplateName},rot={exit.TemplateRotationDeg})";
        }

        /// <summary>
        /// Role rules: one Exit room (when the settings ask for one), a single door, far enough from spawn; key
        /// count equals the clamped request; no key role on the spawn or exit room.
        /// </summary>
        static void CheckExitAndKeyRoles(int seed, LevelLayout layout, List<string> failures)
        {
            var settings = layout.Settings;
            bool wantExit = settings == null || settings.ExitRoom;
            var exits = layout.Rooms.Where(r => r.Role == RoomRole.Exit).ToList();
            Room spawn = layout.SpawnRoom;

            if (wantExit && exits.Count != 1)
                failures.Add($"seed {seed}: {exits.Count} Exit rooms, expected exactly 1");
            if (!wantExit && exits.Count != 0)
                failures.Add($"seed {seed}: {exits.Count} Exit rooms although LevelGenSettings.ExitRoom is off");

            if (exits.Count == 1 && spawn != null)
            {
                Room exit = exits[0];
                if (exit.DoorCount != 1)
                    failures.Add($"seed {seed}: exit room {exit.Id} DoorCount={exit.DoorCount}, expected 1");
                int minDist = settings != null ? settings.ExitMinDistance : 2;
                int dist = layout.BfsDistances(spawn.Id)[exit.Id];
                if (layout.Rooms.Count >= 5 && dist < minDist)
                    failures.Add($"seed {seed}: exit room {exit.Id} is {dist} corridors from spawn, expected >= {minDist} " +
                                 $"({layout.Rooms.Count} rooms)");
            }

            int requested = settings != null ? settings.KeyRooms : 3;
            int eligible = Mathf.Max(0, layout.Rooms.Count - 1 - exits.Count);
            int want = Mathf.Clamp(requested, 0, eligible);
            var keys = layout.KeyRooms.ToList();
            if (keys.Count != want)
                failures.Add($"seed {seed}: {keys.Count} key rooms, expected {want} (requested {requested}, " +
                             $"{eligible} eligible rooms)");
            foreach (var k in keys)
            {
                if (spawn != null && k.Id == spawn.Id) failures.Add($"seed {seed}: key in the spawn room {k.Id}");
                if (exits.Any(e => e.Id == k.Id)) failures.Add($"seed {seed}: key in the exit room {k.Id}");
            }
        }

        /// <summary>
        /// For every room built from a prefab template: the prefab instance's yaw must equal the layout's
        /// TemplateRotationDeg. For every template with a known door side additionally: nothing solid from the prefab within
        /// <see cref="DoorwayProbeRadius"/> of a point 1 m inside the doorway at 1.2 m height. Floor and ceiling
        /// slabs (bounds entirely below 0.3 m or above 2.5 m) are excluded - only walls can block a doorway.
        /// Returns the number of prefab rooms with a non-zero rotation.
        /// </summary>
        static int CheckPrefabRotations(int seed, LevelBuilder builder, LevelLayout layout, List<string> failures)
        {
            int rotated = 0;
            Physics.SyncTransforms();
            foreach (var room in layout.Rooms)
            {
                if (string.IsNullOrEmpty(room.TemplateName) ||
                    !s_templatePrefabs.TryGetValue(room.TemplateName, out string prefabName)) continue;

                var holder = FindRoomObject(builder, room.Id);
                if (holder == null) { failures.Add($"seed {seed}: prefab room {room.Id} ({room.TemplateName}) has no room object"); continue; }
                var instance = holder.GetComponentsInChildren<Transform>(true)
                    .FirstOrDefault(t => t != holder && t.parent == holder && t.name.StartsWith(prefabName) &&
                                         !IsGeneratedFloorObject(t.name, room.Id));
                if (instance == null)
                {
                    failures.Add($"seed {seed}: room {room.Id} ({room.TemplateName}) has no \"{prefabName}\" prefab instance");
                    continue;
                }

                int want = ((room.TemplateRotationDeg % 360) + 360) % 360;
                if (want != 0) rotated++;
                float delta = Mathf.Abs(Mathf.DeltaAngle(instance.eulerAngles.y, want));
                if (delta > 0.5f)
                    failures.Add($"seed {seed}: room {room.Id} ({room.TemplateName}) prefab yaw {instance.eulerAngles.y:F1} " +
                                 $"!= TemplateRotationDeg {want}");

                // Doorway probe: every prefab template whose doorway side is known (an All-sides template is a
                // registered room with no detected opening - nothing to probe, it is a sealed dead end).
                if (!HasDetectedDoor(room.TemplateName)) continue;
                if (room.CorridorIds.Count == 0) { failures.Add($"seed {seed}: {room.TemplateName} room {room.Id} has no corridor"); continue; }

                int corridorId = room.CorridorIds[0];
                Vector3 door = builder.RoomDoorwayWorld(room.Id, corridorId);
                Vector3 outward = SideVector(builder.RoomDoorSide(room.Id, corridorId));
                // A corridor is 3.2 m wide and meets the wall at its midpoint. Sample three points across that
                // width; the doorway counts as open if ANY sample is clear, so a pillar or low partition in
                // the middle of a wide authored opening (a bathroom with open stalls) is not a false failure.
                Vector3 tangent = Vector3.Cross(Vector3.up, outward).normalized;
                string blockedReport = null; bool anyClear = false;
                foreach (float t in new[] { 0f, -1.2f, 1.2f })
                {
                    Vector3 probe = door - outward * DoorwayProbeInset + tangent * t + Vector3.up * DoorwayProbeHeight;
                    var blockers = Physics.OverlapSphere(probe, DoorwayProbeRadius, ~0, QueryTriggerInteraction.Ignore)
                        .Where(c => c.transform.IsChildOf(instance))
                        .Where(c => c.bounds.max.y > 0.3f && c.bounds.min.y < 2.5f)
                        .Where(c => Mathf.Max(c.bounds.size.x, c.bounds.size.y, c.bounds.size.z) >= 1.0f)
                        .ToList();
                    if (blockers.Count == 0) { anyClear = true; break; }
                    if (blockedReport == null)
                        blockedReport = string.Join(", ", blockers.Select(c => $"{c.name} [{c.bounds.size.x:F1} x {c.bounds.size.y:F1} x {c.bounds.size.z:F1} m, y {c.bounds.min.y:F2}..{c.bounds.max.y:F2}]"));
                }
                if (!anyClear)
                    failures.Add($"seed {seed}: {room.TemplateName} room {room.Id} (rot {want}, door {builder.RoomDoorSide(room.Id, corridorId)}) " +
                                 $"doorway blocked across its full width by prefab collider(s) {blockedReport} - the " +
                                 "authored opening is not facing the corridor (door side flag or rotation wrong)");
            }
            return rotated;
        }

        static Vector3 SideVector(Cardinal side)
        {
            switch (side)
            {
                case Cardinal.North: return Vector3.forward;
                case Cardinal.East:  return Vector3.right;
                case Cardinal.South: return Vector3.back;
                default:             return Vector3.left;
            }
        }

        static bool s_warnedNoObjectives;

        /// <summary>
        /// Invokes Game.Objectives.ObjectiveTracker.Spawn(layout) by reflection (edit mode: no OnEnable/Start
        /// subscriptions), then checks the spawned ExitGate / KeyPickup objects against the layout and the
        /// NavMesh. Skipped with one warning when the assembly or the scene object is missing.
        /// </summary>
        static void CheckObjectives(int seed, LevelBuilder builder, LevelLayout layout, Vector3 spawnOnNav, List<string> failures)
        {
            System.Type trackerType = FindTypeByName("Game.Objectives.ObjectiveTracker");
            System.Type gateType = FindTypeByName("Game.Objectives.ExitGate");
            System.Type keyType = FindTypeByName("Game.Objectives.KeyPickup");
            var tracker = trackerType != null ? Object.FindAnyObjectByType(trackerType) as Component : null;
            if (tracker == null || gateType == null || keyType == null)
            {
                if (!s_warnedNoObjectives)
                    UnityEngine.Debug.LogWarning("[HeadlessVerify] no Game.Objectives.ObjectiveTracker in Main.unity " +
                                                 "(regenerate the scene) - key / exit gate checks skipped");
                s_warnedNoObjectives = true;
                return;
            }
            var spawn = trackerType.GetMethod("Spawn", BindingFlags.Public | BindingFlags.Instance, null,
                                              new[] { typeof(LevelLayout) }, null);
            if (spawn == null) { failures.Add($"seed {seed}: ObjectiveTracker has no public Spawn(LevelLayout)"); return; }
            spawn.Invoke(tracker, new object[] { layout });

            // ---- exit gate ----
            var gates = ((Component)tracker).GetComponentsInChildren(gateType, true);
            Vector3 exitDoor = builder.ExitDoorwayPoint;
            if (gates.Length != 1)
                failures.Add($"seed {seed}: {gates.Length} ExitGate objects, expected 1");
            else
            {
                Vector3 g = gates[0].transform.position;
                float d = Vector2.Distance(new Vector2(g.x, g.z), new Vector2(exitDoor.x, exitDoor.z));
                if (d > GateMaxDistance)
                    failures.Add($"seed {seed}: ExitGate at {g} is {d:F2} m from ExitDoorwayPoint {exitDoor} (max {GateMaxDistance})");
                CheckPath(seed, "exit gate", spawnOnNav, new Vector3(g.x, 0f, g.z), 1.0f, failures, failures);
            }

            // ---- keys ----
            var keyObjs = ((Component)tracker).GetComponentsInChildren(keyType, true);
            var keyRooms = layout.KeyRooms.ToList();
            if (keyObjs.Length != keyRooms.Count)
                failures.Add($"seed {seed}: {keyObjs.Length} KeyPickup objects for {keyRooms.Count} key rooms");
            foreach (var kr in keyRooms)
            {
                Vector3 c = builder.RoomWorldCenter(kr.Id);
                float best = keyObjs.Length == 0 ? float.MaxValue : keyObjs.Min(k =>
                    Vector2.Distance(new Vector2(k.transform.position.x, k.transform.position.z), new Vector2(c.x, c.z)));
                if (best > KeyMaxDistance)
                    failures.Add($"seed {seed}: no KeyPickup within {KeyMaxDistance} m of key room {kr.Id} centre {c} (nearest {best:F2} m)");
                CheckPath(seed, $"key in room {kr.Id} ({kr.TemplateName})", spawnOnNav, c, 1.5f, failures, failures);
            }

            // Belt and braces on the role check: no pickup physically inside the spawn or exit room footprint.
            foreach (var special in new[] { layout.SpawnRoom, layout.ExitRoom })
            {
                if (special == null) continue;
                Vector3 c = builder.RoomWorldCenter(special.Id);
                foreach (var k in keyObjs)
                {
                    Vector3 p = k.transform.position;
                    if (Mathf.Abs(p.x - c.x) < special.HalfX && Mathf.Abs(p.z - c.z) < special.HalfZ)
                        failures.Add($"seed {seed}: KeyPickup {k.name} lies inside {special.Role} room {special.Id}");
                }
            }
        }

        /// <summary>SpawnRoom and EndRoom must each be placed on >= 75% of the seeds; logs total template usage.</summary>
        static void CheckSpecialRoomSweep(int seedCount, int spawnSeeds, int endSeeds, int rotatedPrefabRooms,
                                          Dictionary<string, int> templateTotals, List<string> failures)
        {
            int need = Mathf.CeilToInt(seedCount * RequiredSpecialRoomShare);
            UnityEngine.Debug.Log($"[HeadlessVerify] TemplateUsage over {seedCount} seeds: " +
                $"{string.Join(", ", templateTotals.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Select(kv => $"{kv.Key} x{kv.Value}"))}; " +
                $"seeds with {SpawnTemplateName}={spawnSeeds}/{seedCount}, {EndTemplateName}={endSeeds}/{seedCount} (need {need}); " +
                $"rotated prefab rooms={rotatedPrefabRooms}");
            if (spawnSeeds < need)
                failures.Add($"template \"{SpawnTemplateName}\" placed on {spawnSeeds}/{seedCount} seeds, need >= {need} " +
                             "(rotation should let a one-door prefab fit any spawn leaf)");
            if (endSeeds < need)
                failures.Add($"template \"{EndTemplateName}\" placed on {endSeeds}/{seedCount} seeds, need >= {need} " +
                             "(rotation should let a one-door prefab fit any exit leaf)");
        }

        /// <summary>
        /// Every prefab template in the profile is counted; each one whose doorway side is known must be placed at
        /// least once over the sweep (an auto-registered room that never appears is the quiet failure mode of
        /// drop-in rooms - usually a footprint too big for a lattice cell). All-sides templates are only reported.
        /// </summary>
        static void CheckPrefabTemplateSweep(int seedCount, Dictionary<string, int> templateTotals, List<string> failures)
        {
            var parts = new List<string>();
            foreach (var kv in s_templatePrefabs.OrderBy(kv => kv.Key))
            {
                templateTotals.TryGetValue(kv.Key, out int n);
                bool required = HasDetectedDoor(kv.Key);
                s_templateDoors.TryGetValue(kv.Key, out var doors);
                parts.Add($"{kv.Key} x{n} (door {doors}{(required ? "" : ", not required")})");
                if (required && n < 1)
                    failures.Add($"prefab template \"{kv.Key}\" (prefab {kv.Value}, door {doors}) was never placed in {seedCount} " +
                                 "seeds - does its footprint fit a lattice cell?");
            }
            UnityEngine.Debug.Log($"[HeadlessVerify] prefab templates over {seedCount} seeds: " +
                                  (parts.Count == 0 ? "(none)" : string.Join(", ", parts)));
        }

        // ------------------------------------------------------------------ v5 checks (demo build)

        /// <summary>Generated ceiling meshes are "Ceiling_&lt;id&gt;"; a prefab room's own "Ceiling" children are not ours.</summary>
        static readonly Regex GeneratedCeiling = new Regex(@"^Ceiling_\d+$");

        /// <summary>Slack allowed between a fitted prefab's renderer bounds and its Core footprint.</summary>
        const float FitSlack = 0.3f;

        static void CheckCeilingColliders(int seed, MeshRenderer[] renderers, List<string> failures)
        {
            var missing = renderers.Where(r => GeneratedCeiling.IsMatch(r.name) && r.GetComponent<MeshCollider>() == null)
                                   .Select(r => r.name).ToList();
            if (missing.Count > 0)
                failures.Add($"seed {seed}: {missing.Count} generated ceiling(s) without a MeshCollider " +
                             $"(first: {missing[0]}) - the player can jump / see through the ceiling");
        }

        /// <summary>The profile's prop prefab mappings, read through SerializedObject (no compile-time dependency on the entry fields).</summary>
        sealed class PropMap
        {
            /// <summary>Prefab name per PropType name, and whether that mapping has a fit mode other than None.</summary>
            public readonly Dictionary<string, string> PrefabByType = new Dictionary<string, string>();
            public readonly HashSet<string> FittedTypes = new HashSet<string>();
            public string BedPrefabName;

            public static PropMap Read(LevelBuilder builder)
            {
                var map = new PropMap();
                Object profile = new SerializedObject(builder).FindProperty("profile")?.objectReferenceValue;
                if (profile == null) profile = AssetDatabase.LoadAssetAtPath<ScriptableObject>(SceneBootstrap.ProfileAssetPath);
                if (profile == null) { UnityEngine.Debug.LogWarning("[HeadlessVerify] no profile - prop prefab checks skipped"); return map; }

                var arr = new SerializedObject(profile).FindProperty("propPrefabs");
                if (arr == null || !arr.isArray) return map;
                for (int i = 0; i < arr.arraySize; i++)
                {
                    var el = arr.GetArrayElementAtIndex(i);
                    var type = el.FindPropertyRelative("type");
                    var prefab = el.FindPropertyRelative("prefab")?.objectReferenceValue;
                    if (type == null || prefab == null || type.enumValueIndex < 0) continue;
                    string typeName = type.enumNames[type.enumValueIndex];
                    map.PrefabByType[typeName] = prefab.name;
                    var fit = el.FindPropertyRelative("fit");
                    if (fit != null && fit.propertyType == SerializedPropertyType.Enum && fit.enumValueIndex >= 0 &&
                        fit.enumNames[fit.enumValueIndex] != "None")
                        map.FittedTypes.Add(typeName);
                    if (typeName == nameof(PropType.HospitalBed)) map.BedPrefabName = prefab.name;
                }
                UnityEngine.Debug.Log($"[HeadlessVerify] prop prefab map: " +
                    (map.PrefabByType.Count == 0 ? "(none)" : string.Join(", ", map.PrefabByType.Select(kv =>
                        $"{kv.Key}->{kv.Value}{(map.FittedTypes.Contains(kv.Key) ? " (fitted)" : "")}"))));
                return map;
            }
        }

        /// <summary>
        /// Counts bed-prefab instances and checks every FITTED prefab prop: its renderer bounds must sit inside the
        /// Core footprint (+<see cref="FitSlack"/>) of the layout prop it was built from. Scene objects are named
        /// "Prop_&lt;Type&gt;_&lt;index&gt;_&lt;prefab&gt;"; each is matched to the nearest Core prop of the same
        /// type by XZ distance (props never overlap, so nearest is unambiguous).
        /// </summary>
        static void CheckPrefabProps(int seed, LevelBuilder builder, LevelLayout layout, PropMap map,
                                     ref SeedStats stats, List<string> failures)
        {
            if (map.PrefabByType.Count == 0) return;
            var coreProps = layout.AllProps().ToList();

            foreach (Transform t in builder.transform.GetComponentsInChildren<Transform>(true))
            {
                string n = t.name;
                // The fitted model child is renamed to the prefab name ("hospital bed"); its "Prop_*_hospital bed"
                // root is NOT counted as well, so one bed counts once.
                // (Parent must be a Prop_ root, so a teammate prefab room's own bed meshes are not counted.)
                if (map.BedPrefabName != null && n.StartsWith(map.BedPrefabName) &&
                    t.parent != null && t.parent.name.StartsWith("Prop_"))
                    stats.BedInstances++;

                if (!n.StartsWith("Prop_")) continue;
                string[] parts = n.Split(new[] { '_' }, 4);   // Prop, Type, index, prefab name (may contain '_')
                if (parts.Length < 4 || !map.FittedTypes.Contains(parts[1])) continue;
                if (!map.PrefabByType.TryGetValue(parts[1], out string prefabName) || parts[3] != prefabName) continue;

                Bounds b = LevelGen.Unity.ModelFit.RendererBounds(t.gameObject);
                if (b.size == Vector3.zero) { failures.Add($"seed {seed}: fitted prop {n} has no renderer bounds"); continue; }
                stats.FittedProps++;

                Prop best = null; float bestD = float.MaxValue;
                foreach (var cp in coreProps)
                {
                    if (cp.Type.ToString() != parts[1]) continue;
                    float dx = (float)cp.Position.X - b.center.x, dz = (float)cp.Position.Z - b.center.z;
                    float d = dx * dx + dz * dz;
                    if (d < bestD) { bestD = d; best = cp; }
                }
                if (best == null) { failures.Add($"seed {seed}: fitted prop {n} has no Core prop of type {parts[1]}"); continue; }

                best.WorldHalfExtents(out double hx, out double hz);
                float cx = (float)best.Position.X, cz = (float)best.Position.Z;
                float overX = Mathf.Max(b.max.x - (cx + (float)hx), (cx - (float)hx) - b.min.x);
                float overZ = Mathf.Max(b.max.z - (cz + (float)hz), (cz - (float)hz) - b.min.z);
                float over = Mathf.Max(overX, overZ);
                if (over > FitSlack)
                    failures.Add($"seed {seed}: fitted prop {n} renderer bounds extend {over:F2} m beyond its " +
                                 $"{best.SizeX:F2}x{best.SizeZ:F2} m Core footprint (slack {FitSlack}) - check the fit mode / centreXZ");
            }
        }

        static void CheckBedSweep(PropMap map, int bedInstances, int fittedProps, int seedCount, List<string> failures)
        {
            UnityEngine.Debug.Log($"[HeadlessVerify] bed prefab instances across {seedCount} seeds: {bedInstances} " +
                                  $"(prefab '{map.BedPrefabName ?? "unmapped"}'), fitted props checked: {fittedProps}");
            if (map.BedPrefabName != null && bedInstances < 1)
                failures.Add($"HospitalBed is mapped to '{map.BedPrefabName}' but no instance appeared in {seedCount} seeds " +
                             "(is the profile's propPrefabs entry reaching LevelBuilder.SpawnProps?)");
        }

        /// <summary>
        /// Enemy checks, all by reflection on Game.Enemy.EnemySpawner (absent type or component = skipped).
        /// The spawner subscribes to OnLevelBuilt in Start(), which never runs in an edit-mode build, so this
        /// calls its public Spawn(LevelLayout) itself - exactly what the play-mode OnLevelBuilt handler does.
        /// The previous seed's enemies are DestroyImmediate'd first: the spawner's own Clear() uses Destroy(),
        /// which is an error outside play mode. Returns the number of enemies seen.
        /// </summary>
        static int CheckEnemies(int seed, LevelLayout layout, Vector3 playerSpawnOnNav, List<string> failures)
        {
            System.Type spawnerType = FindTypeByName("Game.Enemy.EnemySpawner");
            if (spawnerType == null) return 0;
            var spawner = Object.FindAnyObjectByType(spawnerType) as Component;
            if (spawner == null) return 0;

            int want = ReadIntMember(spawner, "enemyCount", 1);
            var spawn = spawnerType.GetMethod("Spawn", BindingFlags.Public | BindingFlags.Instance, null,
                                              new[] { typeof(LevelLayout) }, null);
            if (spawn == null)
            {
                failures.Add($"seed {seed}: EnemySpawner has no public Spawn(LevelLayout) - cannot verify enemies in edit mode");
                return 0;
            }
            if (!Application.isPlaying)
                foreach (var old in ReadEnemies(spawner)) Object.DestroyImmediate(old.gameObject);
            spawn.Invoke(spawner, new object[] { layout });
            List<Component> enemies = ReadEnemies(spawner);

            if (enemies.Count != want)
                failures.Add($"seed {seed}: EnemySpawner.Enemies.Count={enemies.Count} != enemyCount={want}");

            foreach (var e in enemies)
            {
                Vector3 pos = e.transform.position;
                if (!NavMesh.SamplePosition(pos, out var hit, 1.0f, NavMesh.AllAreas))
                {
                    failures.Add($"seed {seed}: enemy {e.name} at {pos} is more than 1 m from the NavMesh");
                    continue;
                }
                var path = new NavMeshPath();
                NavMesh.CalculatePath(hit.position, playerSpawnOnNav, NavMesh.AllAreas, path);
                if (path.status != NavMeshPathStatus.PathComplete)
                    failures.Add($"seed {seed}: enemy {e.name} -> player spawn path status {path.status}");
            }
            return enemies.Count;
        }

        static List<Component> ReadEnemies(Component spawner)
        {
            var result = new List<Component>();
            var prop = spawner.GetType().GetProperty("Enemies", BindingFlags.Public | BindingFlags.Instance);
            object value = prop != null ? prop.GetValue(spawner) : null;
            if (value is IEnumerable list)
                foreach (object o in list)
                    if (o is Component c && c != null) result.Add(c);
            return result;
        }

        static int ReadIntMember(object target, string name, int fallback)
        {
            var t = target.GetType();
            var f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null && f.FieldType == typeof(int)) return (int)f.GetValue(target);
            var p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (p != null && p.PropertyType == typeof(int)) return (int)p.GetValue(target);
            return fallback;
        }

        // ------------------------------------------------------------------ per-floor threats and items

        // Every type is resolved by name: Game.Creeper / Game.Items / Game.Lantern / Game.Weapons may be absent, and a
        // missing type skips its check with one warning per run. Name lists cover the obvious spellings.
        const string CreeperSpawnerTypeName = "Game.Creeper.CreeperSpawner";
        const string ItemSpawnerTypeName = "Game.Items.ItemSpawner";
        static readonly string[] CreeperTypeNames = { "Game.Creeper.Creeper", "Game.Creeper.CreeperAI", "Game.Creeper.CreeperController" };
        static readonly string[] MedkitTypeNames = { "Game.Items.Medkit", "Game.Items.MedkitPickup" };
        static readonly string[] TripwireTypeNames = { "Game.Items.TripWire", "Game.Items.Tripwire" };
        static readonly string[] OilCanTypeNames = { "Game.Lantern.OilCanPickup", "Game.Items.OilCanPickup", "Game.Items.OilCan" };
        const string LanternSystemTypeName = "Game.Lantern.LanternSystem";   // places the oil cans
        /// <summary>A trip wire's collider must cover at least this fraction of its corridor's width.</summary>
        const float WireMinSpanFraction = 0.9f;
        /// <summary>A trip wire must sit within this many metres (XZ) of a corridor midpoint.</summary>
        const float WireMaxMidpointDistance = 0.5f;
        static readonly HashSet<string> s_floorWarnings = new HashSet<string>();

        static void WarnOnce(string key, string msg)
        {
            if (s_floorWarnings.Add(key)) UnityEngine.Debug.LogWarning("[HeadlessVerify] " + msg);
        }

        static System.Type FindFirstType(string[] names)
        {
            foreach (var n in names) { var t = FindTypeByName(n); if (t != null) return t; }
            return null;
        }

        static Component[] LiveObjects(System.Type t) =>
            Object.FindObjectsByType(t, FindObjectsInactive.Exclude, FindObjectsSortMode.None).OfType<Component>().ToArray();

        /// <summary>
        /// Finds the system in the scene, calls its public <paramref name="clearName"/>() then
        /// <paramref name="spawnName"/>(LevelLayout) (edit mode runs no OnLevelBuilt handlers or coroutines), and
        /// returns the objects from its public <paramref name="listName"/> list, or null to fall back to a scene scan.
        /// </summary>
        static bool RunSpawner(int seed, string typeName, string clearName, string spawnName, string listName,
                               LevelLayout layout, List<string> failures, out Component[] listed)
        {
            listed = null;
            var type = FindTypeByName(typeName);
            if (type == null) { WarnOnce(typeName, $"{typeName} not present - its count checks skipped"); return false; }
            var system = Object.FindAnyObjectByType(type) as Component;
            if (system == null)
            {
                WarnOnce(typeName + "#scene", $"no {type.Name} in Main.unity (regenerate the scene) - its count checks skipped");
                return false;
            }
            const BindingFlags Pub = BindingFlags.Public | BindingFlags.Instance;
            var clear = clearName != null ? type.GetMethod(clearName, Pub, null, System.Type.EmptyTypes, null) : null;
            var spawn = type.GetMethod(spawnName, Pub, null, new[] { typeof(LevelLayout) }, null);
            if (spawn == null)
            {
                WarnOnce(typeName + "#spawn", $"{type.Name} has no public {spawnName}(LevelLayout) - its count checks skipped");
                return false;
            }
            MethodInfo current = clear;
            try
            {
                clear?.Invoke(system, null);
                current = spawn;
                spawn.Invoke(system, new object[] { layout });
            }
            catch (TargetInvocationException e)
            {
                failures.Add($"seed {seed}: {type.Name}.{current.Name} threw {e.InnerException?.GetType().Name}: {e.InnerException?.Message}");
                return false;
            }
            var list = listName != null ? type.GetProperty(listName, Pub) : null;
            if (list != null && list.GetValue(system) is IEnumerable items)
                listed = items.OfType<Component>().Where(c => c != null).ToArray();
            else if (listName != null)
                WarnOnce(typeName + "#list", $"{type.Name} has no public {listName} list - counting by scene scan");
            return true;
        }

        /// <summary>Count one item type against the floor row; -1 when the type is absent.</summary>
        static int CheckCount(int seed, string label, string[] typeNames, Component[] listed, int want, List<string> failures, out Component[] objs)
        {
            objs = listed;
            if (objs == null)
            {
                var t = FindFirstType(typeNames);
                if (t == null) { WarnOnce(label, $"no {label} type ({string.Join(" / ", typeNames)}) - {label} count skipped"); return -1; }
                objs = LiveObjects(t);
            }
            if (objs.Length != want) failures.Add($"seed {seed}: {objs.Length} {label} objects, floor row says {want}");
            return objs.Length;
        }

        static void CheckFloorSystems(int seed, LevelBuilder builder, LevelLayout layout, List<string> failures, ref SeedStats stats)
        {
            stats.Creepers = stats.Medkits = stats.Tripwires = stats.OilCans = -1;
            var profile = builder.Profile;
            if (profile == null || !profile.TryDifficultyFor(builder.DifficultyFloor, out FloorDifficulty row))
            {
                WarnOnce("curve", "profile has no difficulty curve - creeper / item checks skipped");
                return;
            }

            // ---- creepers: count == row, each on the NavMesh inside a room that is neither spawn nor exit ----
            if (RunSpawner(seed, CreeperSpawnerTypeName, "Clear", "Spawn", "Creepers", layout, failures, out var listedCreepers))
            {
                stats.Creepers = CheckCount(seed, "creeper", CreeperTypeNames, listedCreepers, row.creepers, failures, out var creepers);
                foreach (var c in creepers ?? new Component[0])
                {
                    Vector3 p = c.transform.position;
                    if (!NavMesh.SamplePosition(p, out var hit, 1.0f, NavMesh.AllAreas) ||
                        Vector2.Distance(new Vector2(p.x, p.z), new Vector2(hit.position.x, hit.position.z)) > 0.5f)
                        failures.Add($"seed {seed}: creeper {c.name} at {p} is not on the NavMesh");
                    Room room = RoomContaining(builder, layout, p);
                    if (room == null) failures.Add($"seed {seed}: creeper {c.name} at {p} is not inside any room");
                    else if (room.Role == RoomRole.Spawn || room.Role == RoomRole.Exit)
                        failures.Add($"seed {seed}: creeper {c.name} is in the {room.Role} room {room.Id}");
                }
            }

            // ---- items: medkits, trip wires, oil cans ----
            if (RunSpawner(seed, ItemSpawnerTypeName, "Clear", "Spawn", null, layout, failures, out _))
            {
                stats.Medkits = CheckCount(seed, "medkit", MedkitTypeNames, null, row.medkits, failures, out _);
                stats.Tripwires = CheckCount(seed, "trip wire", TripwireTypeNames, null, row.tripwires, failures, out var wires);
                Physics.SyncTransforms();
                foreach (var w in wires ?? new Component[0]) CheckWire(seed, builder, layout, w, failures);
            }

            // ---- oil cans (placed by the lantern system) ----
            if (RunSpawner(seed, LanternSystemTypeName, "ClearOilCans", "SpawnOilCans", "OilCans", layout, failures, out var listedCans))
                stats.OilCans = CheckCount(seed, "oil can", OilCanTypeNames, listedCans, row.oilCans, failures, out _);
        }

        static Room RoomContaining(LevelBuilder builder, LevelLayout layout, Vector3 p)
        {
            foreach (var r in layout.Rooms)
            {
                Vector3 c = builder.RoomWorldCenter(r.Id);
                if (Mathf.Abs(p.x - c.x) <= r.HalfX && Mathf.Abs(p.z - c.z) <= r.HalfZ) return r;
            }
            return null;
        }

        /// <summary>The wire sits within 0.5 m of a corridor midpoint (whole corridor or one leg) and its collider spans >= 90% of the width.</summary>
        static void CheckWire(int seed, LevelBuilder builder, LevelLayout layout, Component wire, List<string> failures)
        {
            Vector3 p = wire.transform.position;
            float best = float.MaxValue; Corridor bestC = null; Vector3 bestDir = Vector3.right;
            foreach (var c in layout.Corridors)
            {
                if (c.Path.Count < 2) continue;
                var mids = new List<(Vector3 mid, Vector3 dir)>
                {
                    (LevelBuilder.ToWorld((c.Path[0] + c.Path[c.Path.Count - 1]) * 0.5),
                     LevelBuilder.ToWorld(c.Path[c.Path.Count - 1]) - LevelBuilder.ToWorld(c.Path[0]))
                };
                for (int i = 0; i + 1 < c.Path.Count; i++)
                    mids.Add((LevelBuilder.ToWorld((c.Path[i] + c.Path[i + 1]) * 0.5),
                              LevelBuilder.ToWorld(c.Path[i + 1]) - LevelBuilder.ToWorld(c.Path[i])));
                foreach (var (mid, dir) in mids)
                {
                    float d = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(mid.x, mid.z));
                    if (d < best) { best = d; bestC = c; bestDir = dir; }
                }
            }
            if (bestC == null || best > WireMaxMidpointDistance)
            {
                failures.Add($"seed {seed}: trip wire {wire.name} at {p} is {best:F2} m from the nearest corridor midpoint (max {WireMaxMidpointDistance})");
                return;
            }
            var col = wire.GetComponentInChildren<Collider>(true);
            if (col == null) { failures.Add($"seed {seed}: trip wire {wire.name} has no Collider"); return; }
            float width = bestC.Width > 0 ? (float)bestC.Width : builder.Profile.corridorWidth;
            // Corridor legs are axis-aligned: the span is the collider's extent across the leg's direction.
            float span = Mathf.Abs(bestDir.x) >= Mathf.Abs(bestDir.z) ? col.bounds.size.z : col.bounds.size.x;
            if (span < WireMinSpanFraction * width)
                failures.Add($"seed {seed}: trip wire {wire.name} in corridor {bestC.Id} spans {span:F2} m of {width:F2} m (< {WireMinSpanFraction:P0})");
        }

        /// <summary>LanternSystem and Gun are installed on the player by SceneBootstrap; components exist in edit mode.</summary>
        static void CheckPlayerComponents(List<string> failures)
        {
            // A null model field means a player build would fall back to (or crash on) an editor-only AssetDatabase load.
            foreach (var (owner, field) in SceneBootstrap.FloorSystemModelFields())
                if (field.GetValue(owner) as GameObject == null)
                    failures.Add($"{owner.GetType().Name}.{field.Name} on \"{owner.name}\" is null - no model reference in Main.unity (regenerate the scene)");

            var fpc = Object.FindAnyObjectByType<Game.Player.FirstPersonController>();
            GameObject player = fpc != null ? fpc.gameObject : GameObject.Find("Player");
            foreach (var name in new[] { "Game.Lantern.LanternSystem", "Game.Weapons.Gun" })
            {
                var t = FindTypeByName(name);
                if (t == null) { WarnOnce(name, $"{name} not present - player component check skipped"); continue; }
                if (player == null) { failures.Add("no Player in Main.unity"); return; }
                if (player.GetComponentInChildren(t, true) == null)
                    failures.Add($"Player has no {t.Name} component (regenerate Main.unity)");
            }
        }

        static string N(int v) => v < 0 ? "-" : v.ToString();

        static System.Type FindTypeByName(string fullName)
        {
            foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType(fullName, false);
                if (t != null) return t;
            }
            return null;
        }

        // ------------------------------------------------------------------ shared

        // Counted inline so this verifier never depends on an optional Core extension method.
        static void CountContents(LevelLayout layout, out int lights, out int props)
        {
            lights = 0;
            props = 0;
            foreach (var r in layout.Rooms)
            {
                if (r.Lights != null) lights += r.Lights.Count;
                if (r.Props != null) props += r.Props.Count;
            }
            foreach (var c in layout.Corridors)
            {
                if (c.Lights != null) lights += c.Lights.Count;
                if (c.Props != null) props += c.Props.Count;
            }
        }

        /// <summary>
        /// True when <paramref name="to"/> is on the NavMesh within <paramref name="sampleRadius"/> and a complete
        /// path exists. <paramref name="sampleFailures"/> null means a sample miss is the caller's problem (it will retry).
        /// </summary>
        static bool CheckPath(int seed, string label, Vector3 from, Vector3 to, float sampleRadius,
                              List<string> failures, List<string> sampleFailures)
        {
            if (!NavMesh.SamplePosition(to, out var hit, sampleRadius, NavMesh.AllAreas))
            {
                var sink = sampleFailures ?? (sampleRadius > 1.0f ? failures : null);
                sink?.Add($"seed {seed}: {label} not on NavMesh at {to} (sample r={sampleRadius})");
                return false;
            }
            var path = new NavMeshPath();
            NavMesh.CalculatePath(from, hit.position, NavMesh.AllAreas, path);
            if (path.status != NavMeshPathStatus.PathComplete)
            {
                failures.Add($"seed {seed}: {label} path status {path.status}");
                return false;
            }
            return true;
        }

        static bool Fail(string msg, bool exitOnDone)
        {
            UnityEngine.Debug.LogError("[HeadlessVerify] " + msg);
            if (exitOnDone) EditorApplication.Exit(1);
            return false;
        }
    }
}
