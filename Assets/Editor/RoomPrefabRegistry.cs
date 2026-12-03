// Auto-registration of hand-built room prefabs.
//
// A teammate drops a room prefab into Assets/RoomFolder/Prefabs and runs CS462 > Create Main Scene (or just
// presses Play: the bootstrap runs EnsureLevelGenAssets). For every prefab there that no RoomTemplateAsset
// references, this creates Assets/LevelGen/Templates/<PrefabName>.asset with a measured footprint, a centring
// offset, a floor decision and the ONE doorway side detected by casting rays at the prefab's walls. The
// template is added to the default profile. Nothing else to author.
//
// Idempotent: a template it created is flagged `autoRegistered` and is RE-MEASURED on every run (footprint,
// offset, floor, door side), but its weight / affinity / min-max doors / rotation are only written when it is
// created, so a teammate may tweak those in the inspector. A prefab referenced by any hand-made template is
// left alone (if an auto template also exists for it, that one is dropped from the profile to avoid doubles).
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LevelGen.Core;
using LevelGen.Unity;
using UnityEditor;
using UnityEngine;

namespace Game.Editor
{
    [InitializeOnLoad]
    public static class RoomPrefabRegistry
    {
        // "Just press Play" also works: entering play mode with a prefab in the folder that no template references
        // runs the same EnsureLevelGenAssets pass as CS462 > Create Main Scene (only then - it is not free).
        static RoomPrefabRegistry()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.ExitingEditMode) return;
                var pending = UnregisteredPrefabPaths();
                if (pending.Count == 0) return;
                UnityEngine.Debug.Log($"[RoomPrefabRegistry] new room prefab(s) {string.Join(", ", pending)} - registering before Play");
                SceneBootstrap.EnsureLevelGenAssets();
            };
        }

        /// <summary>Prefabs in <see cref="RoomPrefabFolder"/> that no RoomTemplateAsset references. Cheap: no instantiation.</summary>
        public static List<string> UnregisteredPrefabPaths()
        {
            var result = new List<string>();
            if (!AssetDatabase.IsValidFolder(RoomPrefabFolder)) return result;
            var referenced = new HashSet<GameObject>(AssetDatabase.FindAssets("t:RoomTemplateAsset")
                .Select(g => AssetDatabase.LoadAssetAtPath<RoomTemplateAsset>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(t => t != null && t.prefab != null).Select(t => t.prefab));
            foreach (string path in AssetDatabase.FindAssets("t:Prefab", new[] { RoomPrefabFolder })
                         .Select(AssetDatabase.GUIDToAssetPath).Distinct())
            {
                if (!path.EndsWith(".prefab", System.StringComparison.OrdinalIgnoreCase)) continue;
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go != null && !referenced.Contains(go)) result.Add(path);
            }
            return result;
        }

        /// <summary>Folder scanned for room prefabs (only *.prefab files; models are ignored).</summary>
        public const string RoomPrefabFolder = "Assets/RoomFolder/Prefabs";

        // ---- door-side detection ----
        /// <summary>Probe heights (m above the floor): above furniture and skirting, below a door lintel.</summary>
        static readonly float[] ProbeHeights = { 1.2f, 2.0f };
        /// <summary>Spacing of probe points along each wall line.</summary>
        const float ProbeStep = 0.2f;
        /// <summary>Rays start this far outside the wall line...</summary>
        const float ProbeOutside = 0.3f;
        /// <summary>...and are this long, so they reach 0.3 m inside it.</summary>
        const float ProbeLength = 0.6f;
        /// <summary>A run of open probe points at least this long is a doorway (the corridor is ~2.4 m wide).</summary>
        public const float MinOpening = 2.4f;

        /// <summary>
        /// Creates or re-measures an auto template for every unreferenced prefab in <see cref="RoomPrefabFolder"/>.
        /// Returns the auto templates to put in the profile; <paramref name="drop"/> receives auto templates that
        /// must be REMOVED from the profile (prefab deleted, or a hand-made template now owns the prefab).
        /// </summary>
        public static List<ScriptableObject> RegisterAll(out HashSet<Object> drop)
        {
            var keep = new List<ScriptableObject>();
            drop = new HashSet<Object>();

            // Every RoomTemplateAsset in the project, wherever it lives, grouped by the prefab it references.
            var allTemplates = AssetDatabase.FindAssets("t:RoomTemplateAsset")
                .Select(g => AssetDatabase.LoadAssetAtPath<RoomTemplateAsset>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(t => t != null).ToList();
            foreach (var t in allTemplates.Where(t => t.autoRegistered && t.prefab == null))
            {
                drop.Add(t);
                UnityEngine.Debug.LogWarning($"[RoomPrefabRegistry] {AssetDatabase.GetAssetPath(t)}: its prefab is gone - removed from " +
                                 "the profile (delete the asset if the room is retired)");
            }

            if (!AssetDatabase.IsValidFolder(RoomPrefabFolder)) return keep;

            var prefabPaths = AssetDatabase.FindAssets("t:Prefab", new[] { RoomPrefabFolder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => p.EndsWith(".prefab", System.StringComparison.OrdinalIgnoreCase))
                .Distinct().OrderBy(p => p).ToList();

            foreach (string path in prefabPaths)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;

                var refs = allTemplates.Where(t => t.prefab == prefab).ToList();
                var manual = refs.Where(t => !t.autoRegistered).ToList();
                var auto = refs.FirstOrDefault(t => t.autoRegistered);
                if (manual.Count > 0)
                {
                    // Stock templates (SpawnRoom, EndRoom, TeammateRoom) and teammates' hand-made ones own their prefab.
                    if (auto != null)
                    {
                        drop.Add(auto);
                        UnityEngine.Debug.LogWarning($"[RoomPrefabRegistry] {prefab.name}: hand-made template " +
                                         $"{AssetDatabase.GetAssetPath(manual[0])} references it; the auto template " +
                                         $"{AssetDatabase.GetAssetPath(auto)} is removed from the profile (delete it)");
                    }
                    continue;
                }

                bool created = false;
                if (auto == null)
                {
                    string assetPath = $"{SceneBootstrap.TemplatesFolder}/{prefab.name}.asset";
                    var clash = AssetDatabase.LoadAssetAtPath<ScriptableObject>(assetPath);
                    if (clash != null)
                    {
                        UnityEngine.Debug.LogWarning($"[RoomPrefabRegistry] {prefab.name}: {assetPath} already exists and is not an " +
                                         "auto-registered template for this prefab - not registered. Rename one of them.");
                        continue;
                    }
                    auto = ScriptableObject.CreateInstance<RoomTemplateAsset>();
                    AssetDatabase.CreateAsset(auto, assetPath);
                    created = true;
                }

                prefab = Configure(auto, prefab, path, created, out string summary);
                UnityEngine.Debug.Log($"[RoomPrefabRegistry] {(created ? "registered" : "updated")} {path} -> " +
                          $"{AssetDatabase.GetAssetPath(auto)}: {summary}");
                keep.Add(auto);
            }
            return keep;
        }

        /// <summary>Writes the template. Returns the (possibly reloaded) prefab.</summary>
        static GameObject Configure(RoomTemplateAsset asset, GameObject prefab, string prefabPath, bool created, out string summary)
        {
            bool noColliders = prefab.GetComponentsInChildren<Collider>(true).Length == 0;
            bool addColliders = noColliders && asset.addCollidersIfMissing;
            if (addColliders && EnsureRendererMeshesReadable(prefab) > 0)
                prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);   // reimport may replace the object

            Vector2 footprint = SceneBootstrap.MeasureFootprintXZ(prefab, out Vector2 centre);
            bool hasFloor = SceneBootstrap.HasFloorCollider(prefab, footprint, addColliders, out string floorWhy);
            DoorSides door = DetectDoorSide(prefab, footprint, centre, out string report);
            UnityEngine.Debug.Log($"[RoomPrefabRegistry] {prefab.name} doorway scan: {report}");

            var so = SceneBootstrap.BeginLog(asset);
            if (created)
            {
                SceneBootstrap.SetString(so, "templateName", prefab.name);
                SceneBootstrap.SetFloat(so, "weight", 1f);
                SceneBootstrap.SetEnum(so, "affinity", (int)RoleAffinity.Any);
                SceneBootstrap.SetInt(so, "minDoors", 1);
                SceneBootstrap.SetInt(so, "maxDoors", 1);
                SceneBootstrap.SetBool(so, "allowRotation", true);
                SceneBootstrap.SetBool(so, "useForcedType", false);
                SceneBootstrap.SetEnum(so, "shape", (int)RoomShape.Rectangle);
                SceneBootstrap.SetBool(so, "overrideShape", false);
                SceneBootstrap.SetBool(so, "generateWalls", false);
                SceneBootstrap.SetBool(so, "generateCeiling", false);
                SceneBootstrap.SetBool(so, "generateProps", false);
                SceneBootstrap.SetBool(so, "generateLights", true);
                SceneBootstrap.SetBool(so, "addCollidersIfMissing", true);
                SceneBootstrap.SetBool(so, "autoRegistered", true);
            }
            // Measured values: rewritten on every run.
            SceneBootstrap.SetObject(so, "prefab", prefab);
            SceneBootstrap.SetFloat(so, "fixedSizeX", footprint.x);
            SceneBootstrap.SetFloat(so, "fixedSizeZ", footprint.y);
            SceneBootstrap.SetVector3(so, "prefabOffset", new Vector3(-centre.x, 0f, -centre.y));
            SceneBootstrap.SetBool(so, "generateFloor", !hasFloor);
            SceneBootstrap.SetAllowedDoors(so, door);
            SceneBootstrap.EndLog(so, asset);

            summary = $"{footprint.x} x {footprint.y} m, door {door}, floor collider {hasFloor} ({floorWhy})" +
                      (noColliders ? $", no colliders in prefab -> {(addColliders ? "MeshColliders added at build" : "NONE added (addCollidersIfMissing off)")}" : "");
            return prefab;
        }

        /// <summary>
        /// MeshColliders added at runtime need Read/Write meshes in a player build (and the NavMesh bake reads them),
        /// so flip Read/Write on every model a renderer of this prefab uses. Returns the number of models reimported.
        /// </summary>
        static int EnsureRendererMeshesReadable(GameObject prefab)
        {
            var paths = new HashSet<string>();
            foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = mf.sharedMesh;
                if (mesh == null || mesh.isReadable) continue;
                string path = AssetDatabase.GetAssetPath(mesh);
                if (string.IsNullOrEmpty(path) || !paths.Add(path)) continue;
                if (AssetImporter.GetAtPath(path) is ModelImporter importer)
                {
                    importer.isReadable = true;
                    importer.SaveAndReimport();
                    UnityEngine.Debug.Log($"[RoomPrefabRegistry] Read/Write enabled on {path} (renderer meshes of collider-less {prefab.name})");
                }
                else
                {
                    paths.Remove(path);
                    UnityEngine.Debug.LogWarning($"[RoomPrefabRegistry] {prefab.name}: mesh '{mesh.name}' ({path}) is not readable and is " +
                                     "not a model import - its runtime MeshCollider will not work in a player build");
                }
            }
            return paths.Count;
        }

        // =============================================================== door-side detection

        /// <summary>
        /// Which side of the prefab has its doorway, in the prefab's own frame (the frame the builder places it in:
        /// root position and rotation dropped, root scale kept). The prefab is instantiated at the origin; if it has
        /// no colliders, temporary MeshColliders are added to its renderers (what the builder does). For each side
        /// of the wall rectangle, points 0.2 m apart along the wall line are probed at 1.2 m and 2.0 m with a 0.6 m
        /// ray cast inward from 0.3 m outside; a point is open when both heights miss. The longest run of open
        /// points is that side's opening; a side counts when it is >= 2.4 m. Ties go North, East, South, West.
        /// Returns <see cref="DoorSides.All"/> (and warns) when no side has an opening.
        /// </summary>
        /// <param name="footprint">Measured footprint (MeasureFootprintXZ); the fallback wall rectangle.</param>
        /// <param name="centre">Measured XZ centre of the geometry relative to the root.</param>
        public static DoorSides DetectDoorSide(GameObject prefab, Vector2 footprint, Vector2 centre, out string report)
        {
            if (prefab == null) { report = "prefab null"; return DoorSides.All; }

            var temp = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            bool backfaces = Physics.queriesHitBackfaces;
            var sb = new StringBuilder();
            try
            {
                temp.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                int added = 0;
                if (temp.GetComponentsInChildren<Collider>(true).Length == 0)
                    added = LevelBuilder.AddMeshCollidersToRenderers(temp, prefab);
                Physics.SyncTransforms();
                // Hand-built walls are often single planes; whichever way their normal faces, they block.
                Physics.queriesHitBackfaces = true;

                Rect wall = WallRect(temp, footprint, centre, out string wallWhy);
                sb.Append($"wall rect x[{wall.xMin:F2},{wall.xMax:F2}] z[{wall.yMin:F2},{wall.yMax:F2}] ({wallWhy})");
                if (added > 0) sb.Append($", {added} temp MeshColliders");

                var sides = new[] { DoorSides.North, DoorSides.East, DoorSides.South, DoorSides.West };
                DoorSides best = DoorSides.None;
                float bestLen = 0f;
                foreach (var side in sides)
                {
                    float len = LongestOpening(temp.transform, wall, side, out float offset);
                    sb.Append($"; {side} {len:F1} m");
                    if (len > 0f) sb.Append($" (centre offset {offset:+0.0;-0.0;0.0} m)");
                    if (len >= MinOpening && len > bestLen) { best = side; bestLen = len; }
                }

                if (best == DoorSides.None)
                {
                    sb.Append($" -> no opening >= {MinOpening} m: All");
                    UnityEngine.Debug.LogWarning($"[RoomPrefabRegistry] {prefab.name}: no doorway found (no wall gap >= {MinOpening} m at " +
                                     "1.2 m and 2.0 m height). The room is registered with doors on All sides, but its walls " +
                                     "will seal it: it is a dead end until a doorway is cut into one wall.");
                    report = sb.ToString();
                    return DoorSides.All;
                }
                sb.Append($" -> {best}");
                report = sb.ToString();
                return best;
            }
            finally
            {
                Physics.queriesHitBackfaces = backfaces;
                Object.DestroyImmediate(temp);
            }
        }

        /// <summary>
        /// The wall line: XZ bounds of the renderers that reach the probe band (taller than 0.5 m and spanning
        /// some of 1.2..2.0 m), so an oversized floor plane does not push the probe line out past the walls.
        /// Falls back to the footprint rectangle.
        /// </summary>
        static Rect WallRect(GameObject instance, Vector2 footprint, Vector2 centre, out string why)
        {
            bool any = false;
            Bounds b = default;
            var root = instance.transform;
            foreach (var r in instance.GetComponentsInChildren<Renderer>(true))
            {
                if (SceneBootstrap.IgnoredForFootprint(r.transform, root)) continue;
                var wb = r.bounds;   // instance sits at the origin with identity rotation: world == placement frame
                if (wb.size.y < 0.5f || wb.max.y < ProbeHeights[0] || wb.min.y > ProbeHeights[ProbeHeights.Length - 1]) continue;
                if (!any) { b = wb; any = true; } else b.Encapsulate(wb);
            }
            if (!any || b.size.x < 1f || b.size.z < 1f)
            {
                why = "no wall-height geometry, using the footprint";
                return new Rect(centre.x - footprint.x * 0.5f, centre.y - footprint.y * 0.5f, footprint.x, footprint.y);
            }
            why = "wall-height renderers";
            return new Rect(b.min.x, b.min.z, b.size.x, b.size.z);
        }

        /// <summary>Longest run of open probe points along one side, in metres, and its centre's offset from the side's middle.</summary>
        static float LongestOpening(Transform root, Rect wall, DoorSides side, out float centreOffset)
        {
            bool alongX = side == DoorSides.North || side == DoorSides.South;
            float from = alongX ? wall.xMin : wall.yMin, to = alongX ? wall.xMax : wall.yMax;
            float line = side == DoorSides.North ? wall.yMax : side == DoorSides.South ? wall.yMin
                       : side == DoorSides.East ? wall.xMax : wall.xMin;
            // Outward normal of this side; rays travel against it.
            Vector3 outward = side == DoorSides.North ? Vector3.forward : side == DoorSides.South ? Vector3.back
                            : side == DoorSides.East ? Vector3.right : Vector3.left;

            int n = Mathf.Max(1, Mathf.FloorToInt((to - from) / ProbeStep));
            float start = from + ((to - from) - (n - 1) * ProbeStep) * 0.5f;   // centred sample row
            int bestRun = 0, bestEnd = -1, run = 0;
            for (int i = 0; i < n; i++)
            {
                float t = start + i * ProbeStep;
                bool open = true;
                foreach (float h in ProbeHeights)
                {
                    Vector3 onLine = alongX ? new Vector3(t, h, line) : new Vector3(line, h, t);
                    Vector3 origin = onLine + outward * ProbeOutside;
                    if (HitsInstance(root, origin, -outward)) { open = false; break; }
                }
                run = open ? run + 1 : 0;
                if (run > bestRun) { bestRun = run; bestEnd = i; }
            }
            if (bestRun == 0) { centreOffset = 0f; return 0f; }
            float runMid = start + (bestEnd - (bestRun - 1) * 0.5f) * ProbeStep;
            centreOffset = runMid - (from + to) * 0.5f;
            return bestRun * ProbeStep;
        }

        static bool HitsInstance(Transform root, Vector3 origin, Vector3 dir)
        {
            // RaycastAll + ownership filter: the open scene may hold a built level at the origin too.
            foreach (var hit in Physics.RaycastAll(origin, dir, ProbeLength, ~0, QueryTriggerInteraction.Ignore))
                if (hit.collider != null && hit.collider.transform.IsChildOf(root)) return true;
            return false;
        }
    }
}
