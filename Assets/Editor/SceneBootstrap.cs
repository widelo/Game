// Builds Assets/Scenes/Main.unity from code so the playable scene is reproducible and reviewable in git
// as a generator rather than hand-edited YAML. Headless-safe: callable with
//   -batchmode -nographics -quit -executeMethod Game.Editor.SceneBootstrap.CreateMainScene
// so nothing here may touch UI focus, Selection, or the active window.
//
// v3 / URP notes
// -------------
// The project is URP 17.6 Forward+ (Assets/Settings/PC_RPAsset.asset). Built-in-pipeline knobs are GONE:
// Camera.renderingPath, Camera.allowHDR, QualitySettings.pixelLightCount and QualitySettings.shadows do
// nothing under URP, so what used to be "deferred + 16 pixel lights" is now a property of the URP ASSET.
// Two of the three URP properties we need are read-only in the C# API, so the asset is edited through
// SerializedObject with its serialized field names (verified against the asset's own YAML).
//
// This file also authors the generated LevelGen assets (profile + room templates). They are created with
// AssetDatabase.CreateAsset and filled through SerializedObject rather than typed field access, because
// LevelGen.Unity.LevelGenProfile / RoomTemplateAsset live in a different assembly: resolving them by name at
// runtime means SceneBootstrap keeps compiling while those types evolve, and a renamed field degrades to a
// warning in the log instead of a red editor.
//
// NOTE: the sibling namespace Game.Debug shadows the type name Debug, so UnityEngine.Debug is qualified.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Game.Editor
{
    public static class SceneBootstrap
    {
        const string SceneFolder = "Assets/Scenes";
        const string ScenePath = "Assets/Scenes/Main.unity";
        const int DefaultSeed = 42;

        // ---- URP ----
        const string UrpAssetPath = "Assets/Settings/PC_RPAsset.asset";
        const int WantedMaxAdditionalLights = 8;

        // ---- generated assets ----
        const string LevelGenFolder = "Assets/LevelGen";
        internal const string TemplatesFolder = "Assets/LevelGen/Templates";
        // The default profile lives in a Resources folder so LevelBuilder can find it by name at runtime
        // (Resources.Load) when its scene reference is empty - in the editor, in play mode and in builds.
        const string ResourcesFolder = "Assets/LevelGen/Resources";
        public const string ProfileAssetPath = "Assets/LevelGen/Resources/" + LevelGen.Unity.LevelBuilder.DefaultProfileResourceName + ".asset";
        const string TeammateTemplatePath = "Assets/LevelGen/Templates/TeammateRoom.asset";
        const string SpawnTemplatePath = "Assets/LevelGen/Templates/SpawnRoom_OneDoor.asset";
        const string ProceduralTemplatePath = "Assets/LevelGen/Templates/Procedural.asset";
        // Asset file names are kept for compatibility (scenes / profiles reference them by GUID); the
        // templateName written inside is what Room.TemplateName, the HUD and HeadlessVerify match on.
        const string EndTemplatePath = "Assets/LevelGen/Templates/endRoom.asset";

        /// <summary>Teammate-built walled spawn room: ONE doorway, on its EAST side (root-local frame).</summary>
        public const string SpawnPrefabPath = "Assets/RoomFolder/Prefabs/Spawn.prefab";
        /// <summary>Teammate-built walled end room: ONE doorway, on its WEST side (root-local frame).</summary>
        public const string EndRoomPrefabPath = "Assets/RoomFolder/Prefabs/End Room.prefab";
        /// <summary>Padlock model hung on the exit gate.</summary>
        public const string PadlockPrefabPath = "Assets/Nollie Inward Game Assets/Padlock/Prefabs/Padlock.prefab";
        /// <summary>Key pickup model (Fil). When missing, ObjectiveTracker builds its procedural gold key.</summary>
        public const string KeyModelPath = "Assets/Prefabs/key.fbx";

        public const string SpawnTemplateName = "SpawnRoom";
        public const string EndTemplateName = "EndRoom";
        public const string TeammateTemplateName = "TeammateRoom";

        // ---- objectives (Game.Objectives assembly, resolved by name so the scene builds without it) ----
        const string ObjectiveTrackerTypeName = "Game.Objectives.ObjectiveTracker";
        const string ObjectiveHudTypeName = "Game.Objectives.ObjectiveHud";

        /// <summary>Renderers whose name (or any ancestor's) contains this are not part of the room footprint.</summary>
        const string FootprintIgnoreToken = "Balloon";

        const string ProfileTypeName = "LevelGen.Unity.LevelGenProfile";
        const string TemplateTypeName = "LevelGen.Unity.RoomTemplateAsset";

        // ---- teammates' imported models, mapped onto the default profile ----
        const string BedPrefabPath = "Assets/CobleGames/Prefabs/hospital bed.prefab";
        const string ChairPrefabPath = "Assets/GeniusCrate_Games/Chair_sofa_set(interior)/Prefab/Chair_sofa_set/Chair_01.prefab";
        const string CorridorLightPrefabPath = "Assets/PolyKebap/LED Light Essentials Pack/Prefabs/ON/LED_Light_3.prefab";

        // ---- placeholder enemy (Game.Enemy assembly, resolved by name so the scene builds without it) ----
        /// <summary>Enemy model, best first: the stalker ("Watcher") model when present, else the original monster.</summary>
        public static readonly string[] MonsterModelCandidates =
        {
            "Assets/Models/WatcherV2.obj",
            "Assets/Models/basicmonster.obj",
        };
        public static string MonsterModelPath
        {
            get
            {
                foreach (var path in MonsterModelCandidates)
                    if (AssetDatabase.LoadAssetAtPath<GameObject>(path) != null) return path;
                return MonsterModelCandidates[MonsterModelCandidates.Length - 1];
            }
        }

        /// <summary>
        /// When the A* stalker package is present, install its director into Main.unity (it disables the
        /// placeholder EnemySpawner and reuses its model) so one scene carries the real AI AND the key/exit loop.
        /// </summary>
        public const bool InstallAStarEnemy = true;
        const string EnemySpawnerTypeName = "Game.Enemy.EnemySpawner";
        const string EnemyHudTypeName = "Game.Enemy.EnemyHud";
        const float MonsterHeight = 2.8f;
        const int EnemyCount = 1;

        public const string SampleScenePath = "Assets/Scenes/SampleScene.unity";

        [MenuItem("CS462/Create Main Scene")]
        public static void CreateMainScene()
        {
            // Render pipeline and generated assets first: the scene references the profile, and the URP asset
            // is a project-level setting the scene has no say over.
            ApplyUrpSettings();
            ScriptableObject profile = EnsureLevelGenAssets();
            int readable = ReadableMeshes.EnsureReadable(ReadableMeshes.CollectProfilePrefabs());
            if (readable > 0) UnityEngine.Debug.Log($"[SceneBootstrap] enabled Read/Write on {readable} collider mesh asset(s)");

            // AssetDatabase.Refresh/SaveAssets inside EnsureLevelGenAssets can reload the asset, which turns the
            // reference we hold into a destroyed (fake-null) object. Re-resolve it by path before using it.
            profile = AssetDatabase.LoadAssetAtPath<ScriptableObject>(ProfileAssetPath);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            // ---- level builder ----
            var builderGo = new GameObject("LevelBuilder");
            var builder = builderGo.AddComponent<LevelGen.Unity.LevelBuilder>();
            var so = new SerializedObject(builder);
            SetInt(so, "seed", DefaultSeed);
            SetBool(so, "randomSeedOnStart", false);
            if (profile != null) SetObject(so, "profile", profile);
            so.ApplyModifiedPropertiesWithoutUndo();
            UnityEngine.Debug.Log($"[SceneBootstrap] builder profile = {(profile != null ? AssetDatabase.GetAssetPath(profile) : "not assigned in scene; LevelBuilder will load Resources/" + LevelGen.Unity.LevelBuilder.DefaultProfileResourceName)}");

            // ---- player ----
            var playerGo = new GameObject("Player");
            playerGo.transform.position = new Vector3(0f, 1.1f, 0f);

            var cc = playerGo.AddComponent<CharacterController>();
            cc.height = 1.8f;
            cc.radius = 0.4f;
            cc.center = new Vector3(0f, 0.9f, 0f);
            cc.slopeLimit = 45f;
            cc.stepOffset = 0.4f;
            cc.skinWidth = 0.08f;

            var fpc = playerGo.AddComponent<Game.Player.FirstPersonController>();

            // Reuse the default scene's Main Camera (it already carries the MainCamera tag + AudioListener)
            // instead of deleting and re-tagging, which is one more thing to get wrong headlessly.
            var camGo = FindCameraGameObject(scene);
            if (camGo == null)
            {
                camGo = new GameObject("Camera");
                camGo.AddComponent<Camera>();
                camGo.AddComponent<AudioListener>();
                camGo.tag = "MainCamera";
            }
            camGo.name = "Camera";
            if (camGo.GetComponent<AudioListener>() == null) camGo.AddComponent<AudioListener>();
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(playerGo.transform, false);
            camGo.transform.localPosition = new Vector3(0f, 1.6f, 0f);
            camGo.transform.localRotation = Quaternion.identity;
            camGo.transform.localScale = Vector3.one;

            var cam = camGo.GetComponent<Camera>();
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 150f;
            cam.fieldOfView = 75f;
            ConfigureUrpCamera(cam);

            fpc.cameraPivot = camGo.transform;

            // Visible body for mirrors (layer "PlayerBody" = 30, hidden from the first-person camera by the body itself).
            EnsureLayerName(30, "PlayerBody");
            var bodyInstall = FindType("Game.Player.PlayerBody")?.GetMethod("Install", new[] { typeof(GameObject) });
            if (bodyInstall != null)
            {
                bodyInstall.Invoke(null, new object[] { playerGo });
                // The teammate's player model (any model or prefab under a folder whose name contains
                // "lowpolycharacter") replaces the primitive body when present; the primitives stay otherwise.
                GameObject playerModel = FindPlayerModel();
                var body = playerGo.GetComponent(FindType("Game.Player.PlayerBody"));
                if (body != null && playerModel != null)
                {
                    var bso = new SerializedObject(body);
                    SetObject(bso, "customModelPrefab", playerModel);
                    bso.ApplyModifiedPropertiesWithoutUndo();
                }
                UnityEngine.Debug.Log($"[SceneBootstrap] PlayerBody installed (layer 30 PlayerBody) model={(playerModel != null ? AssetDatabase.GetAssetPath(playerModel) : "primitives")}");
            }

            // ---- debug driver ----
            var debugGo = new GameObject("Debug");
            var dbg = debugGo.AddComponent<Game.Debug.LevelDebugController>();
            dbg.builder = builder;
            dbg.player = playerGo.transform;

            var overhead = debugGo.AddComponent<Game.Debug.OverheadDebugView>();
            overhead.builder = builder;
            overhead.player = fpc;
            overhead.playerCamera = cam;

            // ---- placeholder enemy ----
            AddEnemies(builder, playerGo.transform);

            // ---- core loop: keys, locked exit, next floor ----
            AddObjectives(builder, playerGo.transform);

            // ---- per-floor threats and items: install explicitly so the scene never relies on self-install ----
            InstallFloorSystems(playerGo);

            // LevelBuilder owns fog and ambient at Build() time. The profile's values are ALSO stamped into the
            // saved scene: with "Automatic" fog stripping, a build whose scenes are all saved with fog off loses the
            // fog shader variants, so runtime fog would show in the Editor but not in the Windows/WebGL builds.
            var atmosphere = profile as LevelGen.Unity.LevelGenProfile;
            if (atmosphere == null)
                atmosphere = Resources.Load<LevelGen.Unity.LevelGenProfile>(LevelGen.Unity.LevelBuilder.DefaultProfileResourceName);
            if (atmosphere != null)
                LevelGen.Unity.LightRig.ApplyRenderSettings(atmosphere.ambientLight, atmosphere.fogEnabled,
                                                            atmosphere.fogColor, atmosphere.fogDensity,
                                                            atmosphere.reflectionIntensity);

            // The sun is only a faint blue wash; the builder's fixtures do the lighting (and may kill it outright).
            var sun = FindDirectionalLight(scene);
            if (sun != null)
            {
                sun.intensity = 0.05f;
                sun.color = new Color(0.72f, 0.78f, 1f, 1f);
                sun.shadows = LightShadows.Soft;
            }

            if (PlayerSettings.colorSpace != ColorSpace.Linear)
            {
                PlayerSettings.colorSpace = ColorSpace.Linear;
                UnityEngine.Debug.Log("[SceneBootstrap] colorSpace -> Linear");
            }
            DemoSettings.Apply();

            if (!Directory.Exists(SceneFolder)) Directory.CreateDirectory(SceneFolder);
            if (InstallAStarEnemy)
            {
                var tools = FindType("CS462.StalkerAI.Editor.StalkerSceneTools");
                var install = tools != null ? tools.GetMethod("Install", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) : null;
                if (install != null)
                {
                    install.Invoke(null, null);
                    UnityEngine.Debug.Log("[SceneBootstrap] A* stalker director installed into Main.unity (placeholder EnemySpawner disabled)");
                }
                else UnityEngine.Debug.Log("[SceneBootstrap] A* stalker package not present; Main.unity keeps the placeholder enemy");
            }

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            EnsureBuildSceneOrder();

            UnityEngine.Debug.Log("[SceneBootstrap] wrote Assets/Scenes/Main.unity");
        }

        // =============================================================== URP

        /// <summary>
        /// The builder places one real-time point light per fixture (20+ visible, with shadows). Under URP that
        /// budget lives on the pipeline ASSET, not on the camera or in QualitySettings:
        ///   m_AdditionalLightShadowsSupported   -> lamps cast shadows at all
        ///   m_AdditionalLightsRenderingMode     -> PerPixel (PerVertex would flatten every lamp)
        ///   m_AdditionalLightsPerObjectLimit    -> how many lamps may light one mesh (the "max additional lights")
        /// supportsAdditionalLightShadows and additionalLightsRenderingMode are read-only properties in URP 17,
        /// so the typed asset is used to READ/assert and SerializedObject to WRITE. Forward+ ignores the
        /// per-object limit at draw time, but it is still the value the inspector shows and Forward (non-plus)
        /// honours it, so it is kept correct either way.
        /// </summary>
        [MenuItem("CS462/Apply URP Settings")]
        public static void ApplyUrpSettings()
        {
            var urp = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(UrpAssetPath);
            if (urp == null)
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] no UniversalRenderPipelineAsset at {UrpAssetPath} " +
                                             "- URP light budget NOT applied. Is the project still on URP?");
                return;
            }

            var before = $"additionalLightShadows={urp.supportsAdditionalLightShadows} " +
                         $"additionalLightsMode={urp.additionalLightsRenderingMode} " +
                         $"maxAdditionalLights={urp.maxAdditionalLightsCount}";

            var so = new SerializedObject(urp);
            var changes = new List<string>();
            if (SetBoolIfDifferent(so, "m_AdditionalLightShadowsSupported", true, changes)) { }
            if (SetEnumIfDifferent(so, "m_AdditionalLightsRenderingMode", (int)LightRenderingMode.PerPixel,
                                   LightRenderingMode.PerPixel.ToString(), changes)) { }
            if (SetIntIfDifferent(so, "m_AdditionalLightsPerObjectLimit", WantedMaxAdditionalLights, changes)) { }

            if (changes.Count == 0)
            {
                UnityEngine.Debug.Log($"[SceneBootstrap] URP asset already correct ({before})");
                return;
            }

            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(urp);
            AssetDatabase.SaveAssets();
            UnityEngine.Debug.Log($"[SceneBootstrap] URP {UrpAssetPath}: changed {string.Join(", ", changes)} (was {before})");
        }

        /// <summary>
        /// URP adds UniversalAdditionalCameraData itself the first time it renders, but the scene is authored
        /// headlessly and never renders here, so it is added explicitly and post-processing is turned off
        /// (there is no volume profile for Main.unity, and an uninitialised post stack is a black screen risk).
        /// </summary>
        static void ConfigureUrpCamera(Camera cam)
        {
            var data = cam.GetComponent<UniversalAdditionalCameraData>();
            if (data == null) data = cam.gameObject.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            data.renderShadows = true;
            data.requiresColorOption = CameraOverrideOption.UsePipelineSettings;
            data.requiresDepthOption = CameraOverrideOption.UsePipelineSettings;
            UnityEngine.Debug.Log("[SceneBootstrap] camera: UniversalAdditionalCameraData present, postProcessing=off, shadows=on");
        }

        /// <summary>
        /// Build Settings order: Main.unity at index 0 (the scene a player build OPENS - the demo exe must start
        /// in the game, not the template scene), SampleScene.unity second, every other scene after in its
        /// existing order. Nothing is dropped: teammates' scenes survive. Main and SampleScene are force-enabled;
        /// other scenes keep their enabled flag. Idempotent; logs the final order either way.
        /// </summary>
        [MenuItem("CS462/Fix Build Scene Order")]
        public static void EnsureBuildSceneOrder()
        {
            var existing = (EditorBuildSettings.scenes ?? new EditorBuildSettingsScene[0])
                .Where(s => s != null && !string.IsNullOrEmpty(s.path))
                .ToList();

            var ordered = new List<EditorBuildSettingsScene> { new EditorBuildSettingsScene(ScenePath, true) };
            if (File.Exists(SampleScenePath) || existing.Any(s => s.path == SampleScenePath))
                ordered.Add(new EditorBuildSettingsScene(SampleScenePath, true));
            foreach (var s in existing)
                if (s.path != ScenePath && s.path != SampleScenePath && ordered.All(o => o.path != s.path))
                    ordered.Add(s);

            bool same = ordered.Count == existing.Count &&
                        ordered.Zip(existing, (a, b) => a.path == b.path && a.enabled == b.enabled).All(x => x);
            if (!same) EditorBuildSettings.scenes = ordered.ToArray();

            UnityEngine.Debug.Log($"[SceneBootstrap] build scene order {(same ? "already correct" : "updated")}: " +
                                  string.Join(", ", EditorBuildSettings.scenes.Select((s, i) =>
                                      $"[{i}] {s.path}{(s.enabled ? "" : " (disabled)")}")));
        }

        // =============================================================== generated LevelGen assets

        /// <summary>
        /// Creates (if missing) the default profile plus the four room templates (Procedural, TeammateRoom,
        /// SpawnRoom, EndRoom), auto-registers every other prefab in Assets/RoomFolder/Prefabs
        /// (RoomPrefabRegistry), and returns the profile. Idempotent: existing asset FILES are reused, but every
        /// template value and the profile's exit / rotation knobs are FORCED from code and logged on each run.
        /// </summary>
        [MenuItem("CS462/Create Default Level Gen Assets")]
        public static void CreateDefaultLevelGenAssetsMenu()
        {
            var p = EnsureLevelGenAssets();
            UnityEngine.Debug.Log(p != null
                ? $"[SceneBootstrap] profile ready at {ProfileAssetPath}"
                : "[SceneBootstrap] could not create the profile - see warnings above");
        }

        public static ScriptableObject EnsureLevelGenAssets()
        {
            EnsureFolder(LevelGenFolder);
            EnsureFolder(TemplatesFolder);
            EnsureFolder(ResourcesFolder);

            var profileType = FindType(ProfileTypeName);
            var templateType = FindType(TemplateTypeName);
            if (profileType == null)
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] type {ProfileTypeName} not found - the LevelGen.Unity " +
                                             "assembly has not defined it yet. Skipping profile creation.");
                return null;
            }

            var profile = LoadOrCreate(ProfileAssetPath, profileType);
            if (profile == null) return null;

            // Teammates' furniture / fixture models. Independent of templates, so done before that early-out.
            ConfigurePrefabMaps(profile);

            if (templateType == null)
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] type {TemplateTypeName} not found - profile created " +
                                             "with no templates (everything will generate procedurally).");
                return profile;
            }

            // Every value below is FORCED from code on every run (the teammates hand-edited these assets; the
            // code is the source of truth) and every write is logged.
            //
            // 1. Plain procedural template, weight 4: the ordinary generated hospital room.
            var procedural = LoadOrCreate(ProceduralTemplatePath, templateType);
            ConfigureProcedural(procedural);

            // 2. A plain Any-affinity prefab sample (Spawn.prefab reused): proves an ordinary room can be a prefab.
            var teammate = LoadOrCreate(TeammateTemplatePath, templateType);
            ConfigureTeammateRoom(teammate);

            // 3. The spawn room: Spawn.prefab, SpawnOnly, one EAST doorway, rotated by the generator to fit.
            var spawn = LoadOrCreate(SpawnTemplatePath, templateType);
            ConfigureSpawnRoom(spawn);

            // 4. The exit room: End Room.prefab, ExitOnly, one WEST doorway, rotated by the generator to fit.
            var end = LoadOrCreate(EndTemplatePath, templateType);
            ConfigureEndRoom(end);

            // 5. Every other prefab dropped into Assets/RoomFolder/Prefabs that no template references yet gets
            //    its own auto-registered template (measured footprint, detected doorway). See RoomPrefabRegistry.
            var auto = RoomPrefabRegistry.RegisterAll(out HashSet<UnityEngine.Object> autoDrop);

            var all = new List<ScriptableObject> { procedural, teammate, spawn, end };
            all.AddRange(auto);
            AssignTemplates(profile, all.ToArray(), autoDrop);
            ConfigureProfileExit(profile);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            // No AssetDatabase.Refresh() here: a refresh can reimport the asset we just saved and destroy the
            // managed reference callers still hold. Callers re-resolve the asset by path when they need it.
            return profile;
        }

        // =============================================================== prefab maps (teammates' models)

        /// <summary>
        /// Maps the teammates' imported models onto the profile's propPrefabs / lightPrefabs. Each entry is found
        /// by its <c>type</c> value and updated in place, or appended; a missing asset is skipped with a warning
        /// (its entry, if any, is left alone). Idempotent. Field names follow LevelGen.Unity.PropPrefabEntry /
        /// LightPrefabEntry; a field the runtime does not have yet warns and is skipped, never throws.
        /// </summary>
        static void ConfigurePrefabMaps(ScriptableObject profile)
        {
            var so = new SerializedObject(profile);
            var bed = LoadMapped(BedPrefabPath, "HospitalBed/Gurney");
            var chair = LoadMapped(ChairPrefabPath, "Chair");
            var strip = LoadMapped(CorridorLightPrefabPath, "CorridorStrip");

            if (bed != null)
            {
                MapProp(so, LevelGen.Core.PropType.HospitalBed, bed, "FitFootprint");
                MapProp(so, LevelGen.Core.PropType.Gurney, bed, "FitFootprint");
            }
            if (chair != null) MapProp(so, LevelGen.Core.PropType.Chair, chair, "UniformToHeight");
            if (strip != null)
            {
                var e = FindOrAppendEntry(so, "lightPrefabs", (int)LevelGen.Core.LightType.CorridorStrip);
                if (e != null)
                {
                    RelObject(e, "prefab", strip);
                    RelBool(e, "applyDataToLight", true);
                    RelBool(e, "disableExtraLights", true);
                    RelBool(e, "fitToFixture", true);
                    RelFloat(e, "fixtureHeightMetres", 0.15f);
                    RelVector3(e, "extraRotationEuler", Vector3.zero);
                    RelVector3(e, "mountOffset", new Vector3(0f, -0.05f, 0f)); // hang just under the ceiling plane
                    UnityEngine.Debug.Log($"[SceneBootstrap] light map CorridorStrip -> {strip.name} " +
                                          "(disableExtraLights, applyDataToLight, fitToFixture 0.15 m, mountOffset y=-0.05)");
                }
            }

            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(profile);
        }

        static GameObject LoadMapped(string path, string label)
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (go == null)
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] prefab map {label}: {path} not found - left unmapped (primitives are used)");
            return go;
        }

        static void MapProp(SerializedObject so, LevelGen.Core.PropType type, GameObject prefab, string fit)
        {
            var e = FindOrAppendEntry(so, "propPrefabs", (int)type);
            if (e == null) return;
            // Every field is written, not just the interesting ones: an appended element starts as a COPY of
            // the previous one, so anything left unwritten would silently inherit another archetype's setting.
            RelObject(e, "prefab", prefab);
            RelBool(e, "addColliderIfMissing", true);
            RelEnumByName(e, "fit", fit);
            RelBool(e, "groundToFloor", true);
            RelBool(e, "centreXZ", true);
            RelVector3(e, "extraRotationEuler", Vector3.zero);
            RelBool(e, "keepPrefabColliders", false);
            UnityEngine.Debug.Log($"[SceneBootstrap] prop map {type} -> {prefab.name} (fit {fit}, groundToFloor, centreXZ, keepPrefabColliders false)");
        }

        /// <summary>Element of array <paramref name="arrayName"/> whose <c>type</c> enum equals <paramref name="typeValue"/>; appended if absent.</summary>
        static SerializedProperty FindOrAppendEntry(SerializedObject so, string arrayName, int typeValue)
        {
            var arr = so.FindProperty(arrayName);
            if (arr == null || !arr.isArray)
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] profile has no serialized array '{arrayName}' - prefab map skipped");
                return null;
            }
            for (int i = 0; i < arr.arraySize; i++)
            {
                var el = arr.GetArrayElementAtIndex(i);
                var key = el.FindPropertyRelative("type");
                if (key != null && key.intValue == typeValue) return el;
            }
            arr.arraySize++;
            var added = arr.GetArrayElementAtIndex(arr.arraySize - 1);
            var k = added.FindPropertyRelative("type");
            if (k == null)
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] '{arrayName}' elements have no 'type' field - prefab map skipped");
                arr.arraySize--;
                return null;
            }
            k.intValue = typeValue;
            return added;
        }

        static SerializedProperty Rel(SerializedProperty el, string name)
        {
            var p = el.FindPropertyRelative(name);
            if (p == null)
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] {el.propertyPath}: no field '{name}' (runtime not updated yet?) - skipped");
            return p;
        }

        static void RelBool(SerializedProperty el, string n, bool v) { var p = Rel(el, n); if (p != null) p.boolValue = v; }
        static void RelFloat(SerializedProperty el, string n, float v) { var p = Rel(el, n); if (p != null) p.floatValue = v; }
        static void RelObject(SerializedProperty el, string n, UnityEngine.Object v) { var p = Rel(el, n); if (p != null) p.objectReferenceValue = v; }
        static void RelVector3(SerializedProperty el, string n, Vector3 v) { var p = Rel(el, n); if (p != null) p.vector3Value = v; }

        /// <summary>Sets an enum field by member NAME, so a reordered enum cannot silently pick the wrong mode.</summary>
        static void RelEnumByName(SerializedProperty el, string n, string member)
        {
            var p = Rel(el, n);
            if (p == null) return;
            int idx = p.propertyType == SerializedPropertyType.Enum ? Array.IndexOf(p.enumNames, member) : -1;
            if (idx < 0)
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] {p.propertyPath}: enum has no member '{member}' - skipped");
                return;
            }
            p.enumValueIndex = idx;
        }

        // =============================================================== placeholder enemy

        /// <summary>
        /// "Enemies" object with Game.Enemy.EnemySpawner + EnemyHud. Both types are resolved by name, so Main.unity
        /// still builds (enemy-less, with a warning) on a checkout where the Game.Enemy assembly is missing.
        /// A missing monster model leaves modelPrefab empty, which makes the spawner use its capsule fallback.
        /// </summary>
        static void AddEnemies(LevelGen.Unity.LevelBuilder builder, Transform player)
        {
            var spawnerType = FindType(EnemySpawnerTypeName);
            if (spawnerType == null)
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] {EnemySpawnerTypeName} not found (Game.Enemy assembly missing?) - " +
                                             "scene built WITHOUT an enemy");
                return;
            }

            var go = new GameObject("Enemies");
            var spawner = go.AddComponent(spawnerType);
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(MonsterModelPath);
            if (model == null)
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] monster model {MonsterModelPath} not found - modelPrefab left empty, " +
                                             "the spawner's capsule fallback is used");

            var so = new SerializedObject(spawner);
            SetObject(so, "builder", builder);
            SetObject(so, "player", player);
            SetObject(so, "modelPrefab", model);
            SetFloat(so, "modelHeight", MonsterHeight);
            SetBool(so, "spawnOnLevelBuilt", true);
            SetInt(so, "enemyCount", EnemyCount);
            so.ApplyModifiedPropertiesWithoutUndo();

            var hudType = FindType(EnemyHudTypeName);
            if (hudType != null)
            {
                var hud = go.AddComponent(hudType);
                // Optional wiring: only if the HUD exposes a spawner slot (no warning when it does not).
                var hso = new SerializedObject(hud);
                var slot = hso.FindProperty("spawner");
                if (slot != null && slot.propertyType == SerializedPropertyType.ObjectReference)
                {
                    slot.objectReferenceValue = spawner;
                    hso.ApplyModifiedPropertiesWithoutUndo();
                }
            }
            else UnityEngine.Debug.LogWarning($"[SceneBootstrap] {EnemyHudTypeName} not found - no enemy HUD");

            UnityEngine.Debug.Log($"[SceneBootstrap] Enemies: {spawnerType.Name} count={EnemyCount} height={MonsterHeight} " +
                                  $"model={(model != null ? MonsterModelPath : "(capsule fallback)")} hud={(hudType != null)}");
        }

        /// <summary>
        /// "Objectives" object with Game.Objectives.ObjectiveTracker (builder, player, padlockPrefab) and
        /// ObjectiveHud. Resolved by name, like the enemy, so Main.unity still builds without the assembly.
        /// </summary>
        static void AddObjectives(LevelGen.Unity.LevelBuilder builder, Transform player)
        {
            var trackerType = FindType(ObjectiveTrackerTypeName);
            if (trackerType == null)
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] {ObjectiveTrackerTypeName} not found (Game.Objectives " +
                                             "assembly missing?) - scene built WITHOUT keys / exit");
                return;
            }

            var go = new GameObject("Objectives");
            var tracker = go.AddComponent(trackerType);
            var padlock = AssetDatabase.LoadAssetAtPath<GameObject>(PadlockPrefabPath);
            if (padlock == null)
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] padlock {PadlockPrefabPath} not found - the gate uses its red box fallback");

            var so = new SerializedObject(tracker);
            SetObject(so, "builder", builder);
            SetObject(so, "player", player);
            SetObject(so, "padlockPrefab", padlock);
            var keyModel = AssetDatabase.LoadAssetAtPath<GameObject>(KeyModelPath);
            if (keyModel == null) UnityEngine.Debug.LogWarning($"[SceneBootstrap] key model {KeyModelPath} not found - procedural gold key stays");
            SetObject(so, "keyPrefab", keyModel);
            so.ApplyModifiedPropertiesWithoutUndo();

            var hudType = FindType(ObjectiveHudTypeName);
            if (hudType != null)
            {
                var hud = go.AddComponent(hudType);
                var hso = new SerializedObject(hud);
                var slot = hso.FindProperty("tracker");
                if (slot != null) { slot.objectReferenceValue = tracker; hso.ApplyModifiedPropertiesWithoutUndo(); }
            }
            else UnityEngine.Debug.LogWarning($"[SceneBootstrap] {ObjectiveHudTypeName} not found - no objective HUD");

            UnityEngine.Debug.Log($"[SceneBootstrap] Objectives: tracker padlock={(padlock != null ? PadlockPrefabPath : "(red box)")} hud={hudType != null} key={(keyModel != null ? KeyModelPath : "(procedural)")}");
        }

        /// <summary>
        /// Creepers, items, lantern and gun, each resolved by name so the scene builds while any of them is absent.
        /// Every system also self-installs through RuntimeInitializeOnLoadMethod; installing here puts the objects
        /// (and the player's components) into Main.unity so the verifier and the Inspector can see them.
        /// </summary>
        static void InstallFloorSystems(GameObject playerGo)
        {
            InstallByName("Game.Creeper.CreeperSpawner", null);
            InstallByName("Game.Items.ItemSpawner", null);
            InstallByName("Game.Lantern.LanternSystem", playerGo);
            InstallByName("Game.Weapons.Gun", playerGo);
            AssignFloorSystemModels();
        }

        // ---- models for the floor systems ----
        // The systems load their OBJ/FBX with AssetDatabase in the editor only; a player build gets null unless the
        // scene holds a serialized reference. So every GameObject field whose name contains "model" or "prefab" on
        // a component from one of these assemblies is filled here, matched by a keyword in the field name (or,
        // for a generic name such as "modelPrefab", in the component's type name).
        static readonly string[] FloorSystemNamespaces = { "Game.Creeper", "Game.Items", "Game.Lantern", "Game.Weapons" };
        static readonly (string[] keys, string path)[] FloorSystemModels =
        {
            (new[] { "creeper" }, "Assets/Models/Creeper.obj"),
            (new[] { "medkit" }, "Assets/Models/Medkit.obj"),
            (new[] { "wire", "trip" }, "Assets/Models/WiretrapandWire.obj"),
            (new[] { "gun", "revolver", "weapon" }, "Assets/Models/SciFiGunLight.FBX"),
            (new[] { "lantern", "oil" }, "Assets/Models/lantern.obj"),
        };

        /// <summary>Every (component, field) in the open scene that must hold a model reference for a player build.</summary>
        internal static List<(Component owner, System.Reflection.FieldInfo field)> FloorSystemModelFields()
        {
            var result = new List<(Component, System.Reflection.FieldInfo)>();
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            foreach (var mb in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var t = mb.GetType();
                if (t.Namespace == null || !FloorSystemNamespaces.Any(n => t.Namespace == n || t.Namespace.StartsWith(n + "."))) continue;
                for (var type = t; type != null && type != typeof(MonoBehaviour); type = type.BaseType)
                    foreach (var f in type.GetFields(F | System.Reflection.BindingFlags.DeclaredOnly))
                    {
                        if (f.FieldType != typeof(GameObject)) continue;
                        if (!f.IsPublic && !Attribute.IsDefined(f, typeof(SerializeField))) continue;
                        if (Attribute.IsDefined(f, typeof(NonSerializedAttribute))) continue;
                        string n = f.Name.ToLowerInvariant();
                        if (n.Contains("model") || n.Contains("prefab")) result.Add((mb, f));
                    }
            }
            return result;
        }

        static string ModelPathFor(string name)
        {
            string n = name.ToLowerInvariant();
            foreach (var (keys, path) in FloorSystemModels)
                if (keys.Any(k => n.Contains(k))) return path;
            return null;
        }

        static void AssignFloorSystemModels()
        {
            foreach (var (owner, field) in FloorSystemModelFields())
            {
                string label = $"{owner.GetType().Name}.{field.Name}";
                string path = ModelPathFor(field.Name) ?? ModelPathFor(owner.GetType().Name);
                var model = path != null ? AssetDatabase.LoadAssetAtPath<GameObject>(path) : null;
                if (model == null)
                {
                    UnityEngine.Debug.LogWarning($"[SceneBootstrap] model field {label}: " +
                        (path == null ? "no model mapped for this name" : $"{path} not found") + " - left as is");
                    continue;
                }
                field.SetValue(owner, model);
                EditorUtility.SetDirty(owner);
                UnityEngine.Debug.Log($"[SceneBootstrap] model {label} -> {path}");
            }

            // LanternSystem.ModelOverride is static: set for this editor session only (statics are not serialized).
            var lantern = FindType("Game.Lantern.LanternSystem");
            var overrideMember = lantern?.GetField("ModelOverride", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            var overrideProp = overrideMember == null ? lantern?.GetProperty("ModelOverride", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) : null;
            var lanternModel = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/lantern.obj");
            if (lanternModel != null && overrideMember != null && overrideMember.FieldType == typeof(GameObject))
                overrideMember.SetValue(null, lanternModel);
            else if (lanternModel != null && overrideProp != null && overrideProp.CanWrite && overrideProp.PropertyType == typeof(GameObject))
                overrideProp.SetValue(null, lanternModel);
            else return;
            UnityEngine.Debug.Log("[SceneBootstrap] LanternSystem.ModelOverride -> Assets/Models/lantern.obj (editor session only)");
        }

        static void InstallByName(string typeName, GameObject player)
        {
            var type = FindType(typeName);
            var sig = player != null ? new[] { typeof(GameObject) } : Type.EmptyTypes;
            var install = type?.GetMethod("Install", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null, sig, null);
            if (install == null)
            {
                UnityEngine.Debug.Log($"[SceneBootstrap] {typeName} {(type == null ? "not present" : "has no public static Install(" + (player != null ? "GameObject" : "") + ")")} - skipped");
                return;
            }
            object result = install.Invoke(null, player != null ? new object[] { player } : null);
            string where = result is Component c ? c.gameObject.name : result is GameObject g ? g.name : "(no object returned)";
            UnityEngine.Debug.Log($"[SceneBootstrap] {type.Name}.Install({(player != null ? player.name : "")}) -> {where}");
        }

        static void ConfigureProcedural(ScriptableObject asset)
        {
            if (asset == null) return;
            var so = BeginLog(asset);
            // Pinned explicitly: RoomTemplateAsset falls back to the ASSET FILE NAME when templateName is empty,
            // and Room.TemplateName (which HeadlessVerify and the HUD match on) must not change if someone
            // renames the file.
            SetString(so, "templateName", "Procedural");
            SetFloat(so, "weight", 4f);
            SetEnum(so, "affinity", (int)LevelGen.Core.RoleAffinity.Any);
            SetFloat(so, "fixedSizeX", 0f);
            SetFloat(so, "fixedSizeZ", 0f);
            SetInt(so, "minDoors", 1);
            SetInt(so, "maxDoors", 4);
            SetAllowedDoors(so, LevelGen.Core.DoorSides.All);
            SetBool(so, "allowRotation", true);
            SetBool(so, "useForcedType", false);
            SetBool(so, "generateFloor", true);
            SetBool(so, "generateWalls", true);
            SetBool(so, "generateCeiling", true);
            SetBool(so, "generateProps", true);
            SetBool(so, "generateLights", true);
            SetObject(so, "prefab", null);
            SetVector3(so, "prefabOffset", Vector3.zero);
            EndLog(so, asset);
        }

        /// <summary>
        /// Shared setup for a hand-built, walled, ONE-doorway prefab room: footprint and offset measured from the
        /// prefab in its root-local frame, the doorway side authored in that same frame, rotation allowed so the
        /// generator can turn the room to face whatever corridor the lattice provides. The prefab brings walls,
        /// ceiling and furniture; we generate a floor only when the prefab has no floor of its own.
        /// </summary>
        static void ConfigureOneDoorPrefabRoom(SerializedObject so, string templateName, string prefabPath,
                                               LevelGen.Core.RoleAffinity affinity, LevelGen.Core.DoorSides door,
                                               float weight)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Vector2 footprint = MeasureFootprintXZ(prefab, out Vector2 prefabCentre);
            string floorWhy = "prefab missing";
            // A floor only counts if it has a COLLIDER: the NavMesh bake and the player both need one. A
            // renderer-only floor (End Room.prefab) means we must still generate ours underneath.
            bool hasFloor = prefab != null && HasFloorCollider(prefab, footprint, out floorWhy);
            UnityEngine.Debug.Log($"[SceneBootstrap] {templateName}: floor collider in {prefabPath}: {hasFloor} ({floorWhy})");

            SetString(so, "templateName", templateName);
            SetFloat(so, "weight", weight);
            SetEnum(so, "affinity", (int)affinity);
            SetEnum(so, "shape", (int)LevelGen.Core.RoomShape.Rectangle);
            SetBool(so, "overrideShape", false);
            SetFloat(so, "fixedSizeX", footprint.x);
            SetFloat(so, "fixedSizeZ", footprint.y);
            SetAllowedDoors(so, door);
            SetBool(so, "allowRotation", true);
            SetInt(so, "minDoors", 1);
            SetInt(so, "maxDoors", 1);
            // The prefab has its own floor (with a collider, so the NavMesh bakes on it); otherwise generate one.
            SetBool(so, "generateFloor", !hasFloor);
            SetBool(so, "generateWalls", false);
            SetBool(so, "generateCeiling", false);
            SetBool(so, "generateProps", false);
            SetBool(so, "generateLights", true);
            SetObject(so, "prefab", prefab);
            // The generator places the prefab ROOT at the room centre (rotated by TemplateRotationDeg, and the
            // offset with it); shift it so the measured geometry centre lands there instead.
            SetVector3(so, "prefabOffset", new Vector3(-prefabCentre.x, 0f, -prefabCentre.y));

            if (prefab == null)
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] {templateName}: {prefabPath} missing; template left " +
                                             $"prefab-less with a {footprint.x} x {footprint.y} m fallback footprint.");
        }

        static void ConfigureTeammateRoom(ScriptableObject asset)
        {
            if (asset == null) return;
            var so = BeginLog(asset);
            // A plain Any-affinity sample: Spawn.prefab reused as an ordinary dead-end room, so the "a normal room
            // can be a prefab" path keeps being exercised. One East doorway, rotated to fit.
            ConfigureOneDoorPrefabRoom(so, TeammateTemplateName, SpawnPrefabPath, LevelGen.Core.RoleAffinity.Any,
                                       LevelGen.Core.DoorSides.East, 1f);
            SetBool(so, "useForcedType", false);
            EndLog(so, asset);
        }

        static void ConfigureSpawnRoom(ScriptableObject asset)
        {
            if (asset == null) return;
            var so = BeginLog(asset);
            ConfigureOneDoorPrefabRoom(so, SpawnTemplateName, SpawnPrefabPath, LevelGen.Core.RoleAffinity.SpawnOnly,
                                       LevelGen.Core.DoorSides.East, 1f);
            SetForcedType(so, LevelGen.Core.RoomType.Lobby);
            EndLog(so, asset);
        }

        static void ConfigureEndRoom(ScriptableObject asset)
        {
            if (asset == null) return;
            var so = BeginLog(asset);
            ConfigureOneDoorPrefabRoom(so, EndTemplateName, EndRoomPrefabPath, LevelGen.Core.RoleAffinity.ExitOnly,
                                       LevelGen.Core.DoorSides.West, 1f);
            SetBool(so, "useForcedType", false);
            EndLog(so, asset);
        }

        /// <summary>Profile v4 knobs: an exit room exists, at least 2 corridors from spawn, templates may rotate.</summary>
        static void ConfigureProfileExit(ScriptableObject profile)
        {
            var so = BeginLog(profile);
            SetBool(so, "exitRoom", true);
            SetInt(so, "exitMinDistance", 2);
            SetBool(so, "allowTemplateRotation", true);
            EndLog(so, profile);
        }

        /// <summary>
        /// Does the prefab bring its own floor? A renderer, in root-local space, that is thin (&lt; 0.5 m), sits at
        /// y ~ 0 (top within -0.3..0.3 m) and covers at least half the measured footprint, AND carries a Collider
        /// (the NavMesh bakes from colliders, so a floor without one is not a floor for our purposes).
        /// </summary>
        /// <summary>A collider that is wide, flat and at floor level, measured in the prefab root's local frame.</summary>
        public static bool HasFloorCollider(GameObject prefab, Vector2 footprint, out string why) =>
            HasFloorCollider(prefab, footprint, false, out why);

        /// <param name="addMissingColliders">Mirror LevelBuilder's addCollidersIfMissing: when the prefab has no
        /// Collider at all, judge it with the MeshColliders the builder will add to its renderers.</param>
        public static bool HasFloorCollider(GameObject prefab, Vector2 footprint, bool addMissingColliders, out string why)
        {
            // Collider.bounds is empty on a prefab ASSET (no physics scene); measure a throwaway instance instead.
            GameObject temp = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                temp.transform.position = Vector3.zero;
                temp.transform.rotation = Quaternion.identity;
                if (addMissingColliders && temp.GetComponentsInChildren<Collider>(true).Length == 0)
                    LevelGen.Unity.LevelBuilder.AddMeshCollidersToRenderers(temp, prefab);
                Physics.SyncTransforms();
                return HasFloorColliderOnInstance(temp, footprint, out why);
            }
            finally { UnityEngine.Object.DestroyImmediate(temp); }
        }

        static bool HasFloorColliderOnInstance(GameObject instance, Vector2 footprint, out string why)
        {
            var root = instance.transform;
            foreach (var col in instance.GetComponentsInChildren<Collider>(true))
            {
                var wb = col.bounds;
                Vector3 min = ToPlacementFrame(root, wb.min), max = ToPlacementFrame(root, wb.max);
                float sx = Mathf.Abs(max.x - min.x), sy = Mathf.Abs(max.y - min.y), sz = Mathf.Abs(max.z - min.z);
                float bottom = Mathf.Min(min.y, max.y);
                if (sx >= footprint.x * 0.5f && sz >= footprint.y * 0.5f && sy <= 0.6f && bottom > -0.4f && bottom < 0.4f)
                {
                    why = $"collider '{col.name}' {sx:F1} x {sz:F1} m, {sy:F2} thick at y {bottom:F2}";
                    return true;
                }
            }
            why = "no wide flat collider at floor level";
            return false;
        }

        public static bool HasFloorLikeRenderer(GameObject prefab, Vector2 footprint, out string why)
        {
            why = "no thin renderer at y=0 covering >= 50% of the footprint";
            if (prefab == null) { why = "prefab null"; return false; }
            var root = prefab.transform;
            float need = 0.5f * footprint.x * footprint.y;
            foreach (var r in prefab.GetComponentsInChildren<Renderer>(true))
            {
                if (IgnoredForFootprint(r.transform, root)) continue;
                var wb = r.bounds;
                bool any = false; Bounds lb = default;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? wb.min.x : wb.max.x,
                                             (i & 2) == 0 ? wb.min.y : wb.max.y,
                                             (i & 4) == 0 ? wb.min.z : wb.max.z);
                    var local = ToPlacementFrame(root, corner);
                    if (!any) { lb = new Bounds(local, Vector3.zero); any = true; } else lb.Encapsulate(local);
                }
                if (lb.size.y >= 0.5f || lb.max.y < -0.3f || lb.max.y > 0.3f) continue;
                if (lb.size.x * lb.size.z < need) continue;
                if (r.GetComponent<Collider>() == null)
                {
                    why = $"'{r.name}' looks like a floor but has no Collider - generating one";
                    continue;
                }
                why = $"'{r.name}' {lb.size.x:F1} x {lb.size.z:F1} m, top y={lb.max.y:F2}, has {r.GetComponent<Collider>().GetType().Name}";
                return true;
            }
            return false;
        }

        /// <summary>
        /// Combined XZ renderer bounds of a prefab, balloon excluded, rounded UP to the next 0.5 m so the
        /// generated floor is never a hair smaller than the prefab's own walls. Falls back to 12 x 12 m
        /// when the prefab cannot be loaded (so the template is still a usable demo).
        /// </summary>
        public static Vector2 MeasureFootprintXZ(GameObject prefab) => MeasureFootprintXZ(prefab, out _);

        /// <summary>Footprint size (rounded up to 0.5 m) plus the XZ centre of the prefab's renderers relative to its origin.</summary>
        public static Vector2 MeasureFootprintXZ(GameObject prefab, out Vector2 centreXZ)
        {
            centreXZ = Vector2.zero;
            if (prefab == null) return new Vector2(12f, 12f);

            // Measure relative to the prefab ROOT. The builder places the root at the room centre (plus
            // prefabOffset), so what matters is where the geometry sits relative to the root, not where the
            // root happens to be parked inside the prefab asset. The root's own scale is KEPT by the builder,
            // so it is applied here too (see ToPlacementFrame).
            bool any = false;
            Bounds combined = default;
            var root = prefab.transform;
            foreach (var r in prefab.GetComponentsInChildren<Renderer>(true))
            {
                if (IgnoredForFootprint(r.transform, root)) continue;
                var wb = r.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? wb.min.x : wb.max.x,
                                             (i & 2) == 0 ? wb.min.y : wb.max.y,
                                             (i & 4) == 0 ? wb.min.z : wb.max.z);
                    var local = ToPlacementFrame(root, corner);
                    if (!any) { combined = new Bounds(local, Vector3.zero); any = true; }
                    else combined.Encapsulate(local);
                }
            }
            if (!any)
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] {prefab.name} has no usable Renderer - falling back to 12 x 12 m");
                return new Vector2(12f, 12f);
            }

            var size = new Vector2(RoundUpTo(combined.size.x, 0.5f), RoundUpTo(combined.size.z, 0.5f));
            centreXZ = new Vector2(combined.center.x, combined.center.z);
            UnityEngine.Debug.Log($"[SceneBootstrap] measured {prefab.name}: root-local XZ = {combined.size.x:F3} x {combined.size.z:F3} m " +
                                  $"(centre {combined.center.x:F2},{combined.center.z:F2} relative to the prefab root) -> fixedSize {size.x} x {size.y} m " +
                                  $"(ignoring renderers named *{FootprintIgnoreToken}*)");
            return size;
        }

        /// <summary>
        /// World point -> the frame the builder places the prefab in. LevelBuilder OVERWRITES the root's position
        /// and rotation (room centre + yaw) but KEEPS its authored scale, so measure with the root's position and
        /// rotation removed and its scale applied. Same as InverseTransformPoint for an unscaled root.
        /// </summary>
        internal static Vector3 ToPlacementFrame(Transform root, Vector3 world) =>
            Quaternion.Inverse(root.rotation) * (world - root.position);

        internal static bool IgnoredForFootprint(Transform t, Transform root)
        {
            for (var cur = t; cur != null; cur = cur.parent)
            {
                if (cur.name.IndexOf(FootprintIgnoreToken, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (cur == root) break;
            }
            return false;
        }

        static float RoundUpTo(float v, float step) => Mathf.Ceil(Mathf.Abs(v) / step) * step;

        /// <summary>Fills the profile's <c>templates</c> list with the given assets, in order.</summary>
        static void AssignTemplates(ScriptableObject profile, ScriptableObject[] templates,
                                    HashSet<UnityEngine.Object> drop = null)
        {
            var so = new SerializedObject(profile);
            var list = so.FindProperty("templates");
            if (list == null || !list.isArray)
            {
                UnityEngine.Debug.LogWarning("[SceneBootstrap] profile has no serialized array 'templates' - templates not wired up.");
                return;
            }
            // Our four templates come first; any template a teammate added to the profile by hand is KEPT after
            // them, so adding a room is "create a Room Template asset, drag it into the profile" and nothing else.
            var wanted = templates.Where(t => t != null).ToList();
            var ours = new HashSet<UnityEngine.Object>(wanted);
            for (int i = 0; i < list.arraySize; i++)
            {
                var existing = list.GetArrayElementAtIndex(i).objectReferenceValue;
                if (existing != null && !ours.Contains(existing) && !wanted.Contains(existing as ScriptableObject) &&
                    (drop == null || !drop.Contains(existing)))
                    wanted.Add((ScriptableObject)existing);
            }
            list.arraySize = wanted.Count;
            for (int i = 0; i < wanted.Count; i++)
                list.GetArrayElementAtIndex(i).objectReferenceValue = wanted[i];
            so.ApplyModifiedPropertiesWithoutUndo();
            UnityEngine.Debug.Log($"[SceneBootstrap] profile templates = {string.Join(", ", wanted.Select(t => t.name))}" +
                                  (wanted.Count > templates.Count(t => t != null) ? " (teammate templates kept)" : ""));
        }

        internal static ScriptableObject LoadOrCreate(string path, Type type)
        {
            var existing = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            if (existing != null) return existing;

            var created = ScriptableObject.CreateInstance(type);
            if (created == null)
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] could not instantiate {type.FullName}");
                return null;
            }
            AssetDatabase.CreateAsset(created, path);
            UnityEngine.Debug.Log($"[SceneBootstrap] created {path} ({type.FullName})");
            return created;
        }

        internal static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            string leaf = Path.GetFileName(folder);
            if (!AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, leaf);
            UnityEngine.Debug.Log($"[SceneBootstrap] created folder {folder}");
        }

        /// <summary>Resolves a type by full name across the loaded assemblies (the LevelGen.Unity assembly may rename it).</summary>
        static Type FindType(string fullName)
        {
            var t = Type.GetType(fullName);
            if (t != null) return t;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                t = asm.GetType(fullName, false);
                if (t != null) return t;
            }
            return null;
        }

        // =============================================================== SerializedObject helpers
        // Every setter is name-tolerant: a missing property warns once and is skipped, so a field rename in
        // a rename in another assembly cannot break scene generation.

        static SerializedProperty Find(SerializedObject so, string name, params string[] alternates)
        {
            var p = so.FindProperty(name);
            if (p != null) return p;
            foreach (var alt in alternates)
            {
                p = so.FindProperty(alt);
                if (p != null) return p;
            }
            UnityEngine.Debug.LogWarning($"[SceneBootstrap] {so.targetObject?.name}: no serialized property '{name}' - skipped");
            return null;
        }

        internal static void SetInt(SerializedObject so, string n, int v) { var p = Find(so, n); if (p != null) { p.intValue = v; Note(n, v); } }
        internal static void SetFloat(SerializedObject so, string n, float v) { var p = Find(so, n); if (p != null) { p.floatValue = v; Note(n, v); } }
        internal static void SetBool(SerializedObject so, string n, bool v) { var p = Find(so, n); if (p != null) { p.boolValue = v; Note(n, v); } }
        internal static void SetString(SerializedObject so, string n, string v) { var p = Find(so, n); if (p != null) { p.stringValue = v; Note(n, v); } }
        internal static void SetEnum(SerializedObject so, string n, int v)
        {
            var p = Find(so, n);
            if (p == null) return;
            p.intValue = v;
            string label = p.propertyType == SerializedPropertyType.Enum && v >= 0 && v < p.enumNames.Length ? p.enumNames[v] : v.ToString();
            Note(n, label);
        }
        internal static void SetObject(SerializedObject so, string n, UnityEngine.Object v)
        {
            var p = Find(so, n);
            if (p == null) return;
            p.objectReferenceValue = v;
            Note(n, v != null ? (AssetDatabase.GetAssetPath(v) is string ap && ap.Length > 0 ? ap : v.name) : "null");
        }
        internal static void SetVector3(SerializedObject so, string n, Vector3 v) { var p = Find(so, n); if (p != null) { p.vector3Value = v; Note(n, v.ToString("F3")); } }

        // ---- write log: generated-asset writes between BeginLog and EndLog are collected and printed per asset ----
        static List<string> _writeLog;

        internal static SerializedObject BeginLog(ScriptableObject asset)
        {
            _writeLog = new List<string>();
            return new SerializedObject(asset);
        }

        internal static void EndLog(SerializedObject so, ScriptableObject asset)
        {
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
            UnityEngine.Debug.Log($"[SceneBootstrap] {AssetDatabase.GetAssetPath(asset)} <- {string.Join(", ", _writeLog ?? new List<string>())}");
            _writeLog = null;
        }

        static void Note(string name, object value)
        {
            if (_writeLog == null) return;
            _writeLog.Add(value is float f ? $"{name}={f:0.###}" : value is bool b ? $"{name}={(b ? "true" : "false")}" : $"{name}={value}");
        }

        /// <summary>
        /// Allowed doors may be authored either as one DoorSides mask or as four bools, depending on how the
        /// RoomTemplateAsset is authored. Both are written if present.
        /// </summary>
        internal static void SetAllowedDoors(SerializedObject so, LevelGen.Core.DoorSides sides)
        {
            Note("allowedDoors", sides);
            var mask = so.FindProperty("allowedDoors") ?? so.FindProperty("doorSides");
            if (mask != null) { mask.intValue = (int)sides; return; }

            bool wroteAny = false;
            wroteAny |= TrySetBool(so, "doorNorth", Has(sides, LevelGen.Core.DoorSides.North));
            wroteAny |= TrySetBool(so, "doorEast", Has(sides, LevelGen.Core.DoorSides.East));
            wroteAny |= TrySetBool(so, "doorSouth", Has(sides, LevelGen.Core.DoorSides.South));
            wroteAny |= TrySetBool(so, "doorWest", Has(sides, LevelGen.Core.DoorSides.West));
            if (!wroteAny)
                UnityEngine.Debug.LogWarning("[SceneBootstrap] RoomTemplateAsset exposes neither 'allowedDoors' nor door*-bools - doors left at their defaults");
        }

        /// <summary>RoomType? cannot be serialized, so it is a bool+enum pair or an enum with a None member.</summary>
        static void SetForcedType(SerializedObject so, LevelGen.Core.RoomType type)
        {
            var p = so.FindProperty("forcedType");
            if (p != null) { p.intValue = (int)type; Note("forcedType", type); }
            TrySetBool(so, "hasForcedType", true);
            if (TrySetBool(so, "useForcedType", true)) Note("useForcedType", true);
            TrySetBool(so, "forceType", true);
            if (p == null)
                UnityEngine.Debug.LogWarning("[SceneBootstrap] RoomTemplateAsset has no 'forcedType' - spawn template left un-forced");
        }

        static bool Has(LevelGen.Core.DoorSides mask, LevelGen.Core.DoorSides flag) => (mask & flag) != 0;

        static bool TrySetBool(SerializedObject so, string n, bool v)
        {
            var p = so.FindProperty(n);
            if (p == null) return false;
            p.boolValue = v;
            return true;
        }

        static bool SetBoolIfDifferent(SerializedObject so, string n, bool v, List<string> changes)
        {
            var p = so.FindProperty(n);
            if (p == null) { UnityEngine.Debug.LogWarning($"[SceneBootstrap] URP asset has no '{n}'"); return false; }
            if (p.boolValue == v) return false;
            p.boolValue = v;
            changes.Add($"{n}: {!v} -> {v}");
            return true;
        }

        static bool SetIntIfDifferent(SerializedObject so, string n, int v, List<string> changes)
        {
            var p = so.FindProperty(n);
            if (p == null) { UnityEngine.Debug.LogWarning($"[SceneBootstrap] URP asset has no '{n}'"); return false; }
            if (p.intValue == v) return false;
            changes.Add($"{n}: {p.intValue} -> {v}");
            p.intValue = v;
            return true;
        }

        static bool SetEnumIfDifferent(SerializedObject so, string n, int v, string label, List<string> changes)
        {
            var p = so.FindProperty(n);
            if (p == null) { UnityEngine.Debug.LogWarning($"[SceneBootstrap] URP asset has no '{n}'"); return false; }
            if (p.intValue == v) return false;
            changes.Add($"{n}: {p.intValue} -> {v} ({label})");
            p.intValue = v;
            return true;
        }

        // =============================================================== scene helpers

        static Light FindDirectionalLight(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var l in root.GetComponentsInChildren<Light>(true))
                    if (l.type == LightType.Directional) return l;
            }
            return null;
        }

        /// <summary>Rebuild the open scene's level in edit mode - eyeball layouts without entering Play.</summary>
        [MenuItem("CS462/Rebuild Level In Scene")]
        public static void RebuildLevelInScene()
        {
            var builder = FindBuilderInOpenScene();
            if (builder == null)
            {
                UnityEngine.Debug.LogWarning("[SceneBootstrap] no LevelBuilder in the open scene.");
                return;
            }

            var so = new SerializedObject(builder);
            var seedProp = so.FindProperty("seed");
            int seed = seedProp != null ? seedProp.intValue : DefaultSeed;
            builder.Build(seed);
            UnityEngine.Debug.Log("[SceneBootstrap] rebuilt level with seed " + seed);
        }

        static LevelGen.Unity.LevelBuilder FindBuilderInOpenScene()
        {
            var scene = SceneManager.GetActiveScene();
            foreach (var root in scene.GetRootGameObjects())
            {
                var found = root.GetComponentInChildren<LevelGen.Unity.LevelBuilder>(true);
                if (found != null) return found;
            }
            return null;
        }

        static GameObject FindCameraGameObject(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects())
            {
                var cam = root.GetComponentInChildren<Camera>(true);
                if (cam != null) return cam.gameObject;
            }
            return null;
        }
        /// <summary>Names a user layer in ProjectSettings/TagManager.asset if it is unnamed or already that name.</summary>
        static void EnsureLayerName(int index, string name)
        {
            var tagManager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var layers = tagManager.FindProperty("layers");
            if (layers == null || index >= layers.arraySize) return;
            var slot = layers.GetArrayElementAtIndex(index);
            if (slot.stringValue == name) return;
            if (!string.IsNullOrEmpty(slot.stringValue))
            {
                UnityEngine.Debug.LogWarning($"[SceneBootstrap] layer {index} is already named '{slot.stringValue}'; leaving it (PlayerBody falls back to index 30 regardless)");
                return;
            }
            slot.stringValue = name;
            tagManager.ApplyModifiedPropertiesWithoutUndo();
            UnityEngine.Debug.Log($"[SceneBootstrap] layer {index} named '{name}'");
        }

        /// <summary>First prefab or model asset under a folder named like "lowpolycharacter*"; null when the teammate has not pushed it yet.</summary>
        static GameObject FindPlayerModel()
        {
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab t:Model", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.IndexOf("lowpolycharacter", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go != null) return go;
            }
            return null;
        }

    }
}
