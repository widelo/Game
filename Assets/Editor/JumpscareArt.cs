// Renders the jumpscare art, Assets/Art/Resources/Jumpscare/jumpscare.png, from the stalker model: a very close,
// slightly low, tilted shot of the head, lit harshly red/white from below-front with a cold rim from behind, then
// graded on the CPU (levels, contrast, partial desaturation toward blood red, two painted burning eyes because the
// model has no face, chromatic offset, a couple of tears, scanlines, vignette, film grain).
// Game.Jumpscare.JumpscareOverlay loads the result through Resources.
//
// Menu: CS462 > Render Jumpscare PNG. Headless (needs a GPU, so not with -nographics):
//   -batchmode -quit -executeMethod Game.Editor.JumpscareArt.Render
//
// Everything lives in a preview scene (hidden, unsaved objects moved out of the active scene the same way
// PreviewRenderUtility does it), so the open scenes are never touched or dirtied and no scene has to be open.
// Rendered at 2x and box-filtered down: the URP asset has MSAA off, so a multisampled target would not help.
// Deterministic for a given model, GPU and seed.
//
// NOTE: the sibling namespace Game.Debug shadows the type name Debug, so UnityEngine.Debug is qualified.
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using LevelGen.Unity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Game.Editor
{
    public static class JumpscareArt
    {
        public const string Folder = "Assets/Art/Resources/Jumpscare";
        public const string PngPath = Folder + "/jumpscare.png";
        public const int Width = 1920, Height = 1080;
        const int Supersample = 2;
        const int Seed = 462;
        const string MainScenePath = "Assets/Scenes/Main.unity";
        const string FallbackModelPath = "Assets/Models/WatcherV2.obj";
        const string DirectorScriptFile = "AStarDirector.cs";

        // Same fit as an in-game stalker (AStarDirector.modelHeight / modelWidthScale defaults).
        const float ModelHeight = 2.5f, ModelWidthScale = 0.8f;
        // The head is the top 35% of the bounds; FrameFill < 1 crops into it so it overfills the frame.
        const float HeadFraction = 0.35f, FrameFill = 0.82f, FieldOfView = 35f, DutchDegrees = 4f;
        // Painted eye line, as a fraction of the frame height from the bottom.
        const float EyeRow = 0.57f;
        static readonly Color Background = new Color(5f / 255f, 3f / 255f, 3f / 255f);
        // MonsterAnimator's runtime skin: near-black with a red emissive glow (dimmer here so the lights shape it).
        static readonly Color Skin = new Color(0.08f, 0.07f, 0.09f);
        static readonly Color Glow = new Color(0.12f, 0.008f, 0.006f);
        static readonly Regex GuidPattern = new Regex("guid: ([0-9a-f]{32})");

        [MenuItem("CS462/Render Jumpscare PNG")]
        public static void Render()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Fail("no graphics device (run without -nographics); nothing written");
                return;
            }

            int sceneCount = SceneManager.sceneCount;
            var wasDirty = new bool[sceneCount];
            for (int i = 0; i < sceneCount; i++) wasDirty[i] = SceneManager.GetSceneAt(i).isDirty;

            Color32[] shot = Shoot(out string modelName);
            Downsample(shot, out float[] r, out float[] g, out float[] b);
            float coverage = Coverage(r, g, b);
            if (coverage < 0.01f)
            {
                Fail($"the render came back empty ({coverage:P1} of the frame above the clear colour); nothing written");
                return;
            }
            Grade(r, g, b, Width, Height);
            WriteAndImport(Encode(r, g, b));

            for (int i = 0; i < sceneCount && i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!wasDirty[i] && scene.isDirty)
                    UnityEngine.Debug.LogWarning($"[JumpscareArt] {scene.path} became dirty while rendering; nothing in it was meant to change");
            }
            UnityEngine.Debug.Log($"[JumpscareArt] wrote {PngPath} {Width}x{Height} model={modelName}");
        }

        static void Fail(string reason)
        {
            UnityEngine.Debug.LogError("[JumpscareArt] " + reason);
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }

        // =============================================================== shot

        /// <summary>Stages model, camera and lights in a preview scene and returns the 2x-size RGBA pixels.</summary>
        static Color32[] Shoot(out string modelName)
        {
            int rw = Width * Supersample, rh = Height * Supersample;
            Scene preview = EditorSceneManager.NewPreviewScene();
            var temporary = new List<UnityEngine.Object>();
            RenderTexture target = null;
            RenderTexture previousActive = RenderTexture.active;
            bool previousAsync = ShaderUtil.allowAsyncCompilation;
            bool lightingOverridden = false;
            try
            {
                GameObject model = SpawnModel(preview, temporary, out modelName);
                Bounds body = FitLikeAStalker(model);
                ApplySkin(model, temporary);

                target = new RenderTexture(rw, rh, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = "JumpscareShot",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                target.Create();
                Camera cam = Stage(preview, body, temporary, target);

                // Synchronous compiles: async would draw variants that are still compiling as cyan placeholders.
                ShaderUtil.allowAsyncCompilation = false;
                // Neutral lighting for the preview scene (as PreviewRenderUtility does): otherwise ambient, sky
                // reflections and fog come from whichever scene is active and the art changes with it.
                lightingOverridden = Unsupported.SetOverrideLightingSettings(preview);
                if (lightingOverridden)
                {
                    RenderSettings.ambientMode = AmbientMode.Flat;
                    RenderSettings.ambientLight = Color.black;
                    RenderSettings.ambientProbe = new SphericalHarmonicsL2();
                    RenderSettings.reflectionIntensity = 0f;
                    RenderSettings.fog = false;
                    RenderSettings.skybox = null;
                }
                cam.Render();
                cam.Render(); // anything first compiled during the first pass is drawn properly in the second

                RenderTexture.active = target;
                var read = new Texture2D(rw, rh, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                temporary.Add(read);
                read.ReadPixels(new Rect(0, 0, rw, rh), 0, 0, false);
                cam.targetTexture = null;
                return read.GetPixels32();
            }
            finally
            {
                if (lightingOverridden) Unsupported.RestoreOverrideLightingSettings();
                ShaderUtil.allowAsyncCompilation = previousAsync;
                RenderTexture.active = previousActive;
                EditorSceneManager.ClosePreviewScene(preview);
                if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
                foreach (UnityEngine.Object o in temporary)
                    if (o != null) UnityEngine.Object.DestroyImmediate(o);
            }
        }

        /// <summary>Created hidden and unsaved, then moved into the preview scene: never part of a user scene.</summary>
        static GameObject Spawn(Scene scene, List<UnityEngine.Object> temporary, string name, params System.Type[] components)
        {
            GameObject go = EditorUtility.CreateGameObjectWithHideFlags(name, HideFlags.HideAndDontSave, components);
            SceneManager.MoveGameObjectToScene(go, scene);
            temporary.Add(go);
            return go;
        }

        static GameObject SpawnModel(Scene scene, List<UnityEngine.Object> temporary, out string modelName)
        {
            string path = StalkerModelPath();
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (asset != null && PrefabUtility.InstantiatePrefab(asset, scene) is GameObject instance)
            {
                temporary.Add(instance);
                modelName = asset.name;
                return instance;
            }
            UnityEngine.Debug.LogWarning($"[JumpscareArt] stalker model {path} not found; rendering a placeholder capsule");
            modelName = "Capsule (placeholder)";
            Mesh mesh = CapsuleMesh();
            temporary.Add(mesh);
            GameObject go = Spawn(scene, temporary, "Placeholder", typeof(MeshFilter), typeof(MeshRenderer));
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            return go;
        }

        /// <summary>
        /// The model the stalkers spawn with: AStarDirector.modelPrefab as saved in Main.unity (read from the file,
        /// so no scene is opened), else SceneBootstrap's enemy model pick (WatcherV2 first), else WatcherV2.
        /// </summary>
        static string StalkerModelPath()
        {
            string fromScene = DirectorModelInScene(MainScenePath);
            if (IsModel(fromScene)) return fromScene;
            string fromBootstrap = SceneBootstrap.MonsterModelPath;
            if (IsModel(fromBootstrap)) return fromBootstrap;
            return FallbackModelPath;
        }

        static bool IsModel(string path) => !string.IsNullOrEmpty(path) && AssetDatabase.LoadAssetAtPath<GameObject>(path) != null;

        /// <summary>Asset path of the modelPrefab field of the AStarDirector block in a text-serialized scene, or null.</summary>
        static string DirectorModelInScene(string scenePath)
        {
            if (!File.Exists(scenePath)) return null;
            string scriptGuid = null;
            foreach (string guid in AssetDatabase.FindAssets("AStarDirector t:MonoScript"))
                if (Path.GetFileName(AssetDatabase.GUIDToAssetPath(guid)) == DirectorScriptFile) { scriptGuid = guid; break; }
            if (scriptGuid == null) return null;

            bool inDirector = false;
            foreach (string line in File.ReadLines(scenePath))
            {
                if (line.StartsWith("--- ", System.StringComparison.Ordinal)) { inDirector = false; continue; }
                if (line.StartsWith("  m_Script:", System.StringComparison.Ordinal)) { inDirector = line.Contains(scriptGuid); continue; }
                if (!inDirector || !line.StartsWith("  modelPrefab:", System.StringComparison.Ordinal)) continue;
                Match match = GuidPattern.Match(line);
                return match.Success ? AssetDatabase.GUIDToAssetPath(match.Groups[1].Value) : null;
            }
            return null;
        }

        /// <summary>Same scale, squeeze and grounding as AStarDirector.SpawnBoss. Returns the world bounds.</summary>
        static Bounds FitLikeAStalker(GameObject model)
        {
            model.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            ModelFit.FitToHeight(model, ModelHeight);
            Vector3 centreBefore = ModelFit.RendererBounds(model).center;
            model.transform.localScale = Vector3.Scale(model.transform.localScale, new Vector3(ModelWidthScale, 1f, ModelWidthScale));
            Vector3 drift = ModelFit.RendererBounds(model).center - centreBefore;
            drift.y = 0f;
            model.transform.position -= drift;
            return ModelFit.RendererBounds(model);
        }

        static void ApplySkin(GameObject model, List<UnityEngine.Object> temporary)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) return;
            var skin = new Material(shader) { name = "JumpscareSkin", hideFlags = HideFlags.HideAndDontSave };
            temporary.Add(skin);
            if (skin.HasProperty("_BaseColor")) skin.SetColor("_BaseColor", Skin);
            if (skin.HasProperty("_Color")) skin.SetColor("_Color", Skin);
            if (skin.HasProperty("_Smoothness")) skin.SetFloat("_Smoothness", 0.42f);
            if (skin.HasProperty("_Metallic")) skin.SetFloat("_Metallic", 0f);
            // No environment reflections: the sky of whichever scene is active must not leak into the shot.
            if (skin.HasProperty("_EnvironmentReflections"))
            {
                skin.SetFloat("_EnvironmentReflections", 0f);
                skin.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            }
            if (skin.HasProperty("_EmissionColor"))
            {
                skin.EnableKeyword("_EMISSION");
                skin.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
                skin.SetColor("_EmissionColor", Glow);
            }
            foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                Material[] slots = renderer.sharedMaterials;
                if (slots.Length == 0) slots = new Material[1];
                for (int i = 0; i < slots.Length; i++) slots[i] = skin;
                renderer.sharedMaterials = slots;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            }
        }

        /// <summary>Camera close on the head from slightly below, plus key, under and rim lights, all in the preview scene.</summary>
        static Camera Stage(Scene scene, Bounds body, List<UnityEngine.Object> temporary, RenderTexture target)
        {
            float headHeight = body.size.y * HeadFraction;
            var head = new Vector3(body.center.x, body.max.y - headHeight * 0.5f, body.center.z);
            float distance = headHeight * FrameFill * 0.5f / Mathf.Tan(FieldOfView * 0.5f * Mathf.Deg2Rad);
            distance = Mathf.Max(distance, body.extents.z + 0.3f);
            // The model faces +Z (the stalker root's forward), so the camera stands on +Z looking back at the face.
            Vector3 forward = Vector3.forward, up = Vector3.up, right = Vector3.right;
            Vector3 eye = head + forward * distance - up * (distance * 0.22f);
            Vector3 lookAt = head + up * (headHeight * 0.04f);

            GameObject camGo = Spawn(scene, temporary, "JumpscareCamera", typeof(Camera));
            Camera cam = camGo.GetComponent<Camera>();
            cam.enabled = false;
            cam.scene = scene;
            cam.cameraType = CameraType.Game;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Background;
            cam.fieldOfView = FieldOfView;
            cam.nearClipPlane = 0.03f;
            cam.farClipPlane = 30f;
            cam.allowMSAA = false;
            cam.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(lookAt - eye, up) * Quaternion.Euler(0f, 0f, DutchDegrees));
            var data = camGo.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            data.renderShadows = false;
            cam.targetTexture = target;

            // Harsh red-white key from below-front; the brightest directional, so URP takes it as the main light.
            AddLight(scene, temporary, "Key", LightType.Directional, head + forward * 1f - up * 1.1f + right * 0.35f, head,
                     new Color(1f, 0.62f, 0.55f), 3f, 0f);
            // A deep red bounce under the chin.
            AddLight(scene, temporary, "Under", LightType.Point, head + forward * (distance * 0.55f) - up * (headHeight * 0.9f), head,
                     new Color(1f, 0.06f, 0.03f), 5f, 4f);
            // A cold rim from behind and above that cuts the silhouette out of the black.
            AddLight(scene, temporary, "Rim", LightType.Directional, head - forward * 1.2f + up * 0.9f - right * 0.5f, head,
                     new Color(0.55f, 0.7f, 1f), 2.4f, 0f);
            return cam;
        }

        static void AddLight(Scene scene, List<UnityEngine.Object> temporary, string name, LightType type, Vector3 from, Vector3 at,
                             Color color, float intensity, float range)
        {
            GameObject go = Spawn(scene, temporary, "Jumpscare" + name, typeof(Light));
            go.transform.SetPositionAndRotation(from, Quaternion.LookRotation(at - from));
            Light light = go.GetComponent<Light>();
            light.type = type;
            light.color = color;
            light.intensity = intensity;
            light.shadows = LightShadows.None;
            light.renderMode = LightRenderMode.ForcePixel;
            if (range > 0f) light.range = range;
        }

        /// <summary>A capsule-like placeholder (stretched sphere) built in code, so no built-in asset is needed.</summary>
        static Mesh CapsuleMesh()
        {
            const int Rings = 16, Segments = 24;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (int ring = 0; ring <= Rings; ring++)
            {
                float phi = ring / (float)Rings * Mathf.PI;
                float y = -Mathf.Cos(phi), radius = Mathf.Sin(phi);
                for (int s = 0; s <= Segments; s++)
                {
                    float theta = s / (float)Segments * 2f * Mathf.PI;
                    vertices.Add(new Vector3(Mathf.Cos(theta) * radius * 0.5f, 1f + y, Mathf.Sin(theta) * radius * 0.5f));
                }
            }
            for (int ring = 0; ring < Rings; ring++)
            {
                for (int s = 0; s < Segments; s++)
                {
                    int a = ring * (Segments + 1) + s, above = a + Segments + 1;
                    triangles.Add(a); triangles.Add(above); triangles.Add(above + 1);
                    triangles.Add(a); triangles.Add(above + 1); triangles.Add(a + 1);
                }
            }
            var mesh = new Mesh { name = "JumpscarePlaceholder", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // =============================================================== grade (sRGB values, 0..1)

        static void Downsample(Color32[] src, out float[] r, out float[] g, out float[] b)
        {
            const float Scale = 1f / (255f * Supersample * Supersample);
            int n = Width * Height, srcWidth = Width * Supersample;
            r = new float[n]; g = new float[n]; b = new float[n];
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int sr = 0, sg = 0, sb = 0;
                    for (int dy = 0; dy < Supersample; dy++)
                    {
                        int row = (y * Supersample + dy) * srcWidth + x * Supersample;
                        for (int dx = 0; dx < Supersample; dx++)
                        {
                            Color32 c = src[row + dx];
                            sr += c.r; sg += c.g; sb += c.b;
                        }
                    }
                    int i = y * Width + x;
                    r[i] = sr * Scale; g[i] = sg * Scale; b[i] = sb * Scale;
                }
            }
        }

        /// <summary>Fraction of the frame clearly brighter than the clear colour (0 means the render failed).</summary>
        static float Coverage(float[] r, float[] g, float[] b)
        {
            int lit = 0;
            for (int i = 0; i < r.Length; i++) if (Luma(r[i], g[i], b[i]) > 0.06f) lit++;
            return lit / (float)r.Length;
        }

        static void Grade(float[] r, float[] g, float[] b, int w, int h)
        {
            var rng = new Rng(Seed);
            Levels(r, g, b);
            float eyeLine = EyeLine(r, g, b, w, h, out float eyeSpan);
            for (int i = 0; i < r.Length; i++)
            {
                float cr = Contrast(r[i]), cg = Contrast(g[i]), cb = Contrast(b[i]);
                float lum = Luma(cr, cg, cb);
                // Partial desaturation, then a blood ramp: black -> maroon -> blood red, pale only at the very top.
                cr = Mathf.Lerp(cr, lum, 0.55f); cg = Mathf.Lerp(cg, lum, 0.55f); cb = Mathf.Lerp(cb, lum, 0.55f);
                float tr = Mathf.Pow(lum, 0.8f) * 1.1f + 0.015f;
                float tg = Mathf.Pow(lum, 2.4f) * 0.75f;
                float tb = Mathf.Pow(lum, 2.6f) * 0.7f;
                r[i] = Mathf.Lerp(cr, tr, 0.7f); g[i] = Mathf.Lerp(cg, tg, 0.7f); b[i] = Mathf.Lerp(cb, tb, 0.7f);
            }
            // After the tint, so the face keeps its own colours; before the lens effects, so those cover it too.
            if (eyeSpan > 0f)
            {
                ShadeFace(r, g, b, w, h, eyeLine, eyeSpan);
                PaintMouth(r, g, b, w, h, eyeLine, eyeSpan);
                PaintEyes(r, g, b, w, h, eyeLine, eyeSpan);
            }
            ChromaticOffset(r, b, w, h);
            Tears(r, g, b, w, h, ref rng);
            Finish(r, g, b, w, h, ref rng);
        }

        /// <summary>
        /// Where the painted eyes go: the row a little above the middle of the frame, centred on the head's lit
        /// silhouette there. Returns the x centre and the silhouette width (0 when no head crosses that row).
        /// </summary>
        static float EyeLine(float[] r, float[] g, float[] b, int w, int h, out float span)
        {
            int row = Mathf.RoundToInt(h * EyeRow);
            int left = -1, right = -1;
            for (int x = 0; x < w; x++)
            {
                int i = row * w + x;
                if (Luma(r[i], g[i], b[i]) <= 0.06f) continue;
                if (left < 0) left = x;
                right = x;
            }
            span = left < 0 || right - left < w * 0.05f ? 0f : right - left;
            return (left + right) * 0.5f;
        }

        /// <summary>
        /// WatcherV2 has no modelled face, so a close-up of its head reads as a lump. Two burning slit-pupil eyes
        /// are painted where a face would be (placed from the rendered silhouette, so no mesh access is needed),
        /// echoing the red glow stalkers have in game. Delete the face block in Grade for a plain render.
        /// </summary>
        static void PaintEyes(float[] r, float[] g, float[] b, int w, int h, float centre, float span)
        {
            float row = Mathf.Round(h * EyeRow); // rows run bottom-up
            float halfWidth = span * 0.085f, halfHeight = span * 0.03f, separation = span * 0.17f;
            float glowX = halfWidth * 1.8f, glowY = halfWidth * 1.0f, socket = halfWidth * 1.7f;
            int reach = Mathf.CeilToInt(halfWidth * 4.5f);
            var hot = new Color(1f, 0.94f, 0.8f);
            var ember = new Color(1f, 0.3f, 0.06f);
            var glow = new Color(1f, 0.12f, 0.05f);
            var pupil = new Color(0.05f, 0f, 0f);
            for (int side = -1; side <= 1; side += 2)
            {
                float ex = centre + side * separation, ey = row;
                // Inner corners dip toward the nose: the angry slant.
                float angle = side * 12f * Mathf.Deg2Rad, cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
                int x0 = Mathf.Max(0, (int)ex - reach), x1 = Mathf.Min(w - 1, (int)ex + reach);
                int y0 = Mathf.Max(0, (int)ey - reach), y1 = Mathf.Min(h - 1, (int)ey + reach);
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        int i = y * w + x;
                        float dx = x - ex, dy = y - ey;
                        float u = (dx * cos + dy * sin) / halfWidth, v = (-dx * sin + dy * cos) / halfHeight;
                        float hollow = Mathf.Exp(-(dx * dx + dy * dy) / (2f * socket * socket));
                        float halo = Mathf.Exp(-(dx * dx / (2f * glowX * glowX) + dy * dy / (2f * glowY * glowY)));
                        float pr = r[i] * (1f - 0.55f * hollow) + glow.r * halo * 1.2f;
                        float pg = g[i] * (1f - 0.55f * hollow) + glow.g * halo * 1.2f;
                        float pb = b[i] * (1f - 0.55f * hollow) + glow.b * halo * 1.2f;
                        // Almond: the lids are parabolas meeting at u = +-1; soft edge over the outer 30%. The iris
                        // burns from ember red at the lids to white-hot along the middle.
                        float lid = 1f - u * u;
                        float depth = lid > 0f ? Mathf.Clamp01(1f - Mathf.Abs(v) / lid) : 0f;
                        float inside = Mathf.Clamp01(depth / 0.3f);
                        float heat = depth * Mathf.Max(lid, 0f);
                        Color iris = Color.Lerp(ember, hot, heat * Mathf.Sqrt(heat));
                        float slit = inside * Mathf.Clamp01(1f - Mathf.Abs(u) / 0.16f);
                        pr = Mathf.Lerp(Mathf.Lerp(pr, iris.r, inside), pupil.r, slit);
                        pg = Mathf.Lerp(Mathf.Lerp(pg, iris.g, inside), pupil.g, slit);
                        pb = Mathf.Lerp(Mathf.Lerp(pb, iris.b, inside), pupil.b, slit);
                        r[i] = pr; g[i] = pg; b[i] = pb;
                    }
                }
            }
        }

        /// <summary>
        /// The flat-lit block reads as a pink slab, so the face falls off into the dark away from the eyes and mouth,
        /// as if lit only by its own glow. The brightest rim highlights survive to keep the silhouette.
        /// </summary>
        static void ShadeFace(float[] r, float[] g, float[] b, int w, int h, float centre, float span)
        {
            float cy = Mathf.Round(h * EyeRow) - span * 0.15f;
            float sx = span * 0.5f, sy = span * 0.6f;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    float dx = (x - centre) / sx, dy = (y - cy) / sy;
                    float light = Mathf.Exp(-(dx * dx + dy * dy) * 1.4f);
                    float t = Mathf.Clamp01((Luma(r[i], g[i], b[i]) - 0.55f) / 0.3f);
                    float rim = t * t * (3f - 2f * t);
                    float k = Mathf.Max(0.12f + 0.88f * light, rim);
                    r[i] *= k; g[i] *= k; b[i] *= k;
                }
            }
        }

        /// <summary>
        /// A wide grin under the eyes, corners curled up, slightly open on jagged teeth that hang from the upper lip
        /// and rise from the lower one; black at the lips with a dull red glow deep in the throat.
        /// </summary>
        static void PaintMouth(float[] r, float[] g, float[] b, int w, int h, float centre, float span)
        {
            const int Teeth = 13;
            float cy = Mathf.Round(h * EyeRow) - span * 0.33f; // rows run bottom-up: below the eyes
            float halfWidth = span * 0.30f, open = span * 0.07f, curl = span * 0.08f;
            var bone = new Color(0.78f, 0.66f, 0.55f);
            var maw = new Color(0.02f, 0f, 0f);
            var throat = new Color(0.55f, 0.03f, 0.02f);
            float margin = span * 0.05f;
            int x0 = Mathf.Max(0, (int)(centre - halfWidth) - 2), x1 = Mathf.Min(w - 1, (int)(centre + halfWidth) + 2);
            int y0 = Mathf.Max(0, (int)(cy - open - margin)), y1 = Mathf.Min(h - 1, (int)(cy + open + curl + margin));
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float u = (x - centre) / halfWidth; // -1..1 across the mouth
                    if (u <= -1f || u >= 1f) continue;
                    float mid = cy + curl * u * u;
                    float half = open * Mathf.Sqrt(1f - u * u) + 1.5f;
                    float v = (y - mid) / half;         // -1 at the lower lip, +1 at the upper lip
                    int i = y * w + x;
                    if (Mathf.Abs(v) >= 1f)
                    {
                        // A shadowed band hugging the opening.
                        float lip = Mathf.Clamp01(1f - (Mathf.Abs(v) - 1f) / 0.35f);
                        float k = 1f - 0.6f * lip;
                        r[i] *= k; g[i] *= k; b[i] *= k;
                        continue;
                    }
                    float deep = (1f - Mathf.Abs(v)) * (1f - Mathf.Abs(u));
                    Color c = Color.Lerp(maw, throat, deep * deep * 0.9f);
                    // Saw-tooth triangles: 1 at a tooth's centre, 0 in the gaps; the lower row is offset half a tooth.
                    float tu = (u + 1f) * 0.5f * Teeth;
                    float upperT = 1f - Mathf.Abs(2f * (tu - Mathf.Floor(tu)) - 1f);
                    float lowerT = 1f - Mathf.Abs(2f * (tu + 0.5f - Mathf.Floor(tu + 0.5f)) - 1f);
                    float fromTop = 1f - v, fromBottom = 1f + v; // 0 at that lip, 2 at the other
                    float upperLen = 0.85f * (0.6f + 0.4f * (1f - Mathf.Abs(u))) * upperT;
                    float lowerLen = 0.68f * (0.6f + 0.4f * (1f - Mathf.Abs(u))) * lowerT;
                    bool upper = fromTop < upperLen, lower = fromBottom < lowerLen;
                    if (upper || lower)
                    {
                        float tip = upper ? fromTop / Mathf.Max(1e-3f, upperLen) : fromBottom / Mathf.Max(1e-3f, lowerLen);
                        float shade = Mathf.Lerp(1f, 0.45f, tip) * Mathf.Lerp(1f, 0.6f, Mathf.Abs(u));
                        c = new Color(bone.r * shade, bone.g * shade * 0.92f, bone.b * shade * 0.85f);
                    }
                    r[i] = c.r; g[i] = c.g; b[i] = c.b;
                }
            }
        }

        /// <summary>Stretches the 1st..99.6th luminance percentiles to 0..0.9, whatever the lights produced.</summary>
        static void Levels(float[] r, float[] g, float[] b)
        {
            const int Bins = 1024;
            var histogram = new int[Bins];
            for (int i = 0; i < r.Length; i++)
                histogram[Mathf.Clamp((int)(Luma(r[i], g[i], b[i]) * Bins), 0, Bins - 1)]++;
            float lo = Percentile(histogram, r.Length, 0.01f), hi = Percentile(histogram, r.Length, 0.996f);
            float gain = Mathf.Clamp(0.9f / Mathf.Max(hi - lo, 0.04f), 0.8f, 8f);
            for (int i = 0; i < r.Length; i++)
            {
                r[i] = Mathf.Max(0f, (r[i] - lo) * gain);
                g[i] = Mathf.Max(0f, (g[i] - lo) * gain);
                b[i] = Mathf.Max(0f, (b[i] - lo) * gain);
            }
        }

        static float Percentile(int[] histogram, int count, float q)
        {
            int wanted = Mathf.CeilToInt(q * count), seen = 0;
            for (int i = 0; i < histogram.Length; i++)
            {
                seen += histogram[i];
                if (seen >= wanted) return (i + 0.5f) / histogram.Length;
            }
            return 1f;
        }

        /// <summary>S-curve toward smoothstep, then a gamma that crushes the shadows.</summary>
        static float Contrast(float v)
        {
            v = Mathf.Clamp01(v);
            float s = v * v * (3f - 2f * v);
            return Mathf.Pow(Mathf.Lerp(v, s, 0.8f), 1.35f);
        }

        /// <summary>Red pushed out and right, blue pulled in and left: a few pixels of fringe, most at the edges.</summary>
        static void ChromaticOffset(float[] r, float[] b, int w, int h)
        {
            const float Spread = 0.0035f, Shift = 2.5f;
            var srcR = (float[])r.Clone();
            var srcB = (float[])b.Clone();
            float cx = (w - 1) * 0.5f, cy = (h - 1) * 0.5f;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float dx = x - cx, dy = y - cy;
                    int i = y * w + x;
                    r[i] = Sample(srcR, w, h, cx + dx * (1f - Spread) - Shift, cy + dy * (1f - Spread));
                    b[i] = Sample(srcB, w, h, cx + dx * (1f + Spread) + Shift, cy + dy * (1f + Spread));
                }
            }
        }

        /// <summary>Two horizontal tears: a band of rows slid sideways and lifted, with a bright seam on top.</summary>
        static void Tears(float[] r, float[] g, float[] b, int w, int h, ref Rng rng)
        {
            var row = new float[w * 3];
            for (int k = 0; k < 2; k++)
            {
                int bandHeight = 3 + (int)(rng.Next01() * 12f);
                int y0 = (int)Mathf.Lerp(h * 0.12f, h * 0.88f - bandHeight, rng.Next01());
                int offset = (int)((20f + rng.Next01() * 50f) * (rng.Next01() < 0.5f ? -1f : 1f));
                float lift = 1.15f + rng.Next01() * 0.2f;
                for (int y = y0; y < y0 + bandHeight; y++)
                {
                    int start = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        row[x] = r[start + x]; row[w + x] = g[start + x]; row[2 * w + x] = b[start + x];
                    }
                    for (int x = 0; x < w; x++)
                    {
                        int sx = Mathf.Clamp(x - offset, 0, w - 1);
                        r[start + x] = row[sx] * lift + 0.03f;
                        g[start + x] = row[w + sx] * lift;
                        b[start + x] = row[2 * w + sx] * lift;
                    }
                }
                int seam = (y0 + bandHeight) * w;
                for (int x = 0; x < w; x++)
                {
                    r[seam + x] += 0.15f; g[seam + x] += 0.07f; b[seam + x] += 0.07f;
                }
            }
        }

        /// <summary>Vignette, faint scanlines and luminance-weighted film grain.</summary>
        static void Finish(float[] r, float[] g, float[] b, int w, int h, ref Rng rng)
        {
            float cx = (w - 1) * 0.5f, cy = (h - 1) * 0.5f;
            for (int y = 0; y < h; y++)
            {
                float scan = y % 3 == 0 ? 0.93f : 1f;
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    float nx = (x - cx) / cx, ny = (y - cy) / cy;
                    float d = Mathf.Sqrt(nx * nx + ny * ny) * 0.7071f; // 0 at the centre, 1 in the corners
                    float vignette = 1f - 0.93f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.28f, 1f, d));
                    float m = vignette * scan;
                    float lum = Mathf.Clamp01(Luma(r[i], g[i], b[i]));
                    float grain = (rng.Next01() + rng.Next01() + rng.Next01() - 1.5f) * 0.09f * (0.55f + 0.45f * (1f - lum));
                    r[i] = r[i] * m + grain + (rng.Next01() - 0.5f) * 0.02f;
                    g[i] = g[i] * m + grain * 0.85f;
                    b[i] = b[i] * m + grain * 0.85f;
                }
            }
        }

        static float Sample(float[] c, int w, int h, float x, float y)
        {
            x = Mathf.Clamp(x, 0f, w - 1.001f);
            y = Mathf.Clamp(y, 0f, h - 1.001f);
            int x0 = (int)x, y0 = (int)y;
            float fx = x - x0, fy = y - y0;
            int i = y0 * w + x0;
            float top = c[i] + (c[i + 1] - c[i]) * fx;
            float bottom = c[i + w] + (c[i + w + 1] - c[i + w]) * fx;
            return top + (bottom - top) * fy;
        }

        static float Luma(float r, float g, float b) => 0.2126f * r + 0.7152f * g + 0.0722f * b;

        // =============================================================== output

        static byte[] Encode(float[] r, float[] g, float[] b)
        {
            var pixels = new Color32[r.Length];
            for (int i = 0; i < r.Length; i++) pixels[i] = new Color32(ToByte(r[i]), ToByte(g[i]), ToByte(b[i]), 255);
            var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                texture.SetPixels32(pixels);
                return texture.EncodeToPNG();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        static byte ToByte(float v) => (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);

        static void WriteAndImport(byte[] png)
        {
            EnsureFolder(Folder);
            File.WriteAllBytes(PngPath, png);
            AssetDatabase.ImportAsset(PngPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(PngPath) as TextureImporter;
            if (importer == null)
            {
                UnityEngine.Debug.LogWarning($"[JumpscareArt] {PngPath} has no TextureImporter; import settings left at defaults");
                return;
            }
            importer.textureType = TextureImporterType.Default;
            importer.textureShape = TextureImporterShape.Texture2D;
            importer.mipmapEnabled = false;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.maxTextureSize = 2048;
            importer.sRGBTexture = true;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.alphaSource = TextureImporterAlphaSource.None;
            importer.isReadable = false;
            importer.SaveAndReimport();
        }

        static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
            if (Directory.Exists(folder)) AssetDatabase.ImportAsset(folder); // on disk but not imported yet
            else AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        struct Rng
        {
            uint _s;
            public Rng(int seed) { _s = (uint)seed * 2654435761u + 1u; if (_s == 0) _s = 1; }
            public uint NextU() { _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5; return _s; }
            public float Next01() => (NextU() >> 8) * (1f / 16777216f);
        }
    }
}
