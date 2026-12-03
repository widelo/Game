// Renders a contact sheet that shows whether the stalker reads as a blob: Logs/blob-preview.png (project root).
// Two copies of Assets/Models/WatcherV2.obj stand side by side, fitted exactly like AStarDirector.SpawnBoss (2.5 m
// tall, X/Z squeezed to 0.8) and given the same plain dark-grey lit material; only the second gets a BlobBody.
//
//   row 1 (grey tag):  the rigid original at every sample time (identical frames: the reference silhouette)
//   row 2 (blue tag):  the blob idling along at 1.5 m/s
//   row 3 (red tag):   the blob hunting at 6 m/s
//   columns:           t = 0, 0.4, 0.8, 1.2, 1.6, 2.0 s, ticked at a fixed 1/60 s between samples, the gait phase
//                      advanced as MonsterAnimator does (2 pi x 0.55 x speed x dt)
// Each cell is 320 x 400, a side three-quarter view against mid-grey with a key, a fill and a rim light, so the
// silhouette and the smooth shading both read. Rendered at 2x and box-filtered down (the URP asset has MSAA off).
//
// Menu: CS462 > Render Blob Preview. Headless (needs a GPU, so not with -nographics):
//   -batchmode -executeMethod Game.Editor.BlobPreview.Render
// In batch mode it exits by itself: 0 on success, 1 on failure (the exception is logged).
//
// Everything lives in a preview scene (as in JumpscareArt), so open scenes are never touched or dirtied, and every
// temporary object, mesh and render texture is destroyed afterwards. The velocity is fed to the blob without moving
// the root, so the body stays framed while its jelly slosh reacts as if it were crawling forward.
//
// NOTE: the sibling namespace Game.Debug shadows the type name Debug, so UnityEngine.Debug is qualified.
using System.Collections.Generic;
using System.IO;
using Game.Enemy;
using LevelGen.Unity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Game.Editor
{
    /// <summary>Renders the rigid-versus-blob contact sheet used to check the stalker's soft-body look.</summary>
    public static class BlobPreview
    {
        /// <summary>Where the sheet is written, relative to the project root.</summary>
        public const string OutputPath = "Logs/blob-preview.png";
        const string ModelPath = "Assets/Models/WatcherV2.obj";
        const int Seed = 462;

        // Same fit as an in-game stalker (AStarDirector.modelHeight / modelWidthScale defaults).
        const float ModelHeight = 2.5f, ModelWidthScale = 0.8f, Separation = 4f;

        const int Rows = 3, Columns = 6, CellWidth = 320, CellHeight = 400, Supersample = 2;
        const float SampleInterval = 0.4f, FixedStep = 1f / 60f;
        const float IdleSpeed = 1.5f, HuntSpeed = 6f, StepsPerMetre = 0.55f, FullMovingSpeed = 1.5f;

        // Camera: side three-quarter (azimuth from the model's +Z facing toward +X), slightly above, with room
        // around the body for the swell, slosh and base spread.
        const float FieldOfView = 30f, Azimuth = 60f, Elevation = 10f, FrameMargin = 1.25f;
        static readonly Color Background = new Color(0.5f, 0.5f, 0.5f);
        static readonly Color Skin = new Color(0.2f, 0.2f, 0.22f);
        static readonly Color Ambient = new Color(0.3f, 0.3f, 0.32f);
        static readonly Color32 GridLine = new Color32(40, 40, 40, 255);
        static readonly Color32[] RowTags =
        {
            new Color32(170, 170, 170, 255), // rigid reference
            new Color32(60, 120, 220, 255),  // blob idle
            new Color32(220, 60, 50, 255),   // blob hunting
        };

        [MenuItem("CS462/Render Blob Preview")]
        public static void Render()
        {
            int exitCode = 1;
            try
            {
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                {
                    UnityEngine.Debug.LogError("[BlobPreview] no graphics device (run without -nographics); nothing written");
                }
                else
                {
                    string summary = RenderSheet();
                    UnityEngine.Debug.Log($"[BlobPreview] wrote {OutputPath} {summary}");
                    exitCode = 0;
                }
            }
            catch (System.Exception exception)
            {
                UnityEngine.Debug.LogError("[BlobPreview] failed: " + exception.Message);
                UnityEngine.Debug.LogException(exception);
            }
            if (Application.isBatchMode) EditorApplication.Exit(exitCode);
        }

        /// <summary>Stages both copies, renders all cells, writes the PNG and returns a one-line summary.</summary>
        static string RenderSheet()
        {
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (asset == null) throw new FileNotFoundException($"stalker model {ModelPath} not found", ModelPath);

            int shotWidth = CellWidth * Supersample, shotHeight = CellHeight * Supersample;
            int sheetWidth = CellWidth * Columns, sheetHeight = CellHeight * Rows;
            Scene preview = EditorSceneManager.NewPreviewScene();
            var temporary = new List<UnityEngine.Object>();
            RenderTexture target = null;
            RenderTexture previousActive = RenderTexture.active;
            bool previousAsync = ShaderUtil.allowAsyncCompilation;
            bool lightingOverridden = false;
            BlobBody blob = null;
            try
            {
                Material skin = MakeSkin(temporary);
                GameObject rigidRoot = Spawn(preview, temporary, "BlobPreviewRigid");
                GameObject blobRoot = Spawn(preview, temporary, "BlobPreviewBlob");
                rigidRoot.transform.position = new Vector3(-0.5f * Separation, 0f, 0f);
                blobRoot.transform.position = new Vector3(0.5f * Separation, 0f, 0f);
                GameObject rigidModel = SpawnModel(asset, preview, rigidRoot, temporary, skin);
                GameObject blobModel = SpawnModel(asset, preview, blobRoot, temporary, skin);
                Bounds rigidBounds = ModelFit.RendererBounds(rigidModel);
                Bounds blobBounds = ModelFit.RendererBounds(blobModel);
                int rigidVertices = CountVertices(rigidModel);

                target = new RenderTexture(shotWidth, shotHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = "BlobPreviewShot",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                target.Create();
                Camera cam = MakeCamera(preview, temporary, target);
                // Key from the camera's side, high; a soft fill from the far side; a cool rim from behind to cut the
                // silhouette out of the grey.
                AddLight(preview, temporary, "Key", Azimuth - 40f, 45f, new Color(1f, 0.96f, 0.9f), 1.6f);
                AddLight(preview, temporary, "Fill", Azimuth - 150f, 10f, new Color(0.8f, 0.85f, 1f), 0.45f);
                AddLight(preview, temporary, "Rim", Azimuth + 150f, 25f, new Color(0.75f, 0.85f, 1f), 1.0f);

                // Synchronous compiles: async would draw variants that are still compiling as cyan placeholders.
                ShaderUtil.allowAsyncCompilation = false;
                // Neutral lighting for the preview scene, so the active scene's ambient, sky and fog stay out of it.
                lightingOverridden = Unsupported.SetOverrideLightingSettings(preview);
                if (lightingOverridden)
                {
                    RenderSettings.ambientMode = AmbientMode.Flat;
                    RenderSettings.ambientLight = Ambient;
                    var probe = new SphericalHarmonicsL2();
                    probe.AddAmbientLight(Ambient);
                    RenderSettings.ambientProbe = probe;
                    RenderSettings.reflectionIntensity = 0f;
                    RenderSettings.fog = false;
                    RenderSettings.skybox = null;
                }

                var read = new Texture2D(shotWidth, shotHeight, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                temporary.Add(read);
                var sheet = new Color32[sheetWidth * sheetHeight];

                // Row 1: the rigid original.
                rigidRoot.SetActive(true);
                blobRoot.SetActive(false);
                Aim(cam, rigidBounds);
                cam.Render(); // anything first compiled here is drawn properly from the next render on
                for (int column = 0; column < Columns; column++) Shoot(cam, target, read, sheet, sheetWidth, 0, column);

                // Rows 2 and 3: a fresh blob each (same seed), so both start from the same state at t = 0.
                rigidRoot.SetActive(false);
                blobRoot.SetActive(true);
                Aim(cam, blobBounds);
                var largest = new float[Rows];
                int blobVertices = 0, blobParts = 0;
                for (int row = 1; row < Rows; row++)
                {
                    blob = BlobBody.Create(blobModel.transform, blobRoot.transform, Seed);
                    if (blob == null) throw new System.InvalidOperationException($"{ModelPath} has no readable mesh (enable Read/Write on its import)");
                    blobVertices = blob.VertexCount;
                    blobParts = blob.PartCount;
                    bool hunting = row == 2;
                    float speed = hunting ? HuntSpeed : IdleSpeed;
                    Vector3 velocity = blobRoot.transform.forward * speed;
                    float moving = Mathf.Clamp01(speed / FullMovingSpeed);
                    float walkPhase = 0f, time = 0f;
                    blob.Tick(0f, velocity, moving, hunting, walkPhase);
                    for (int column = 0; column < Columns; column++)
                    {
                        float sampleAt = column * SampleInterval;
                        while (time < sampleAt - 0.5f * FixedStep)
                        {
                            walkPhase = Mathf.Repeat(walkPhase + Mathf.PI * 2f * StepsPerMetre * speed * FixedStep, Mathf.PI * 2f);
                            blob.Tick(FixedStep, velocity, moving, hunting, walkPhase);
                            time += FixedStep;
                        }
                        largest[row] = Mathf.Max(largest[row], blob.LastMaxDisplacement);
                        Shoot(cam, target, read, sheet, sheetWidth, row, column);
                    }
                    blob.Dispose();
                    blob = null;
                }

                DrawGrid(sheet, sheetWidth, sheetHeight);
                byte[] png = Encode(sheet, sheetWidth, sheetHeight);
                string folder = Path.GetDirectoryName(OutputPath);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                File.WriteAllBytes(OutputPath, png);
                return $"({sheetWidth}x{sheetHeight}: {Rows} rows x {Columns} columns; rigid {rigidVertices} vertices, " +
                       $"blob {blobVertices} vertices in {blobParts} parts; largest displacement idle {largest[1]:F3}, " +
                       $"hunting {largest[2]:F3} mesh units)";
            }
            finally
            {
                blob?.Dispose();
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

        /// <summary>An instance of the model under <paramref name="root"/>, fitted and skinned like an in-game stalker.</summary>
        static GameObject SpawnModel(GameObject asset, Scene scene, GameObject root, List<UnityEngine.Object> temporary, Material skin)
        {
            var instance = PrefabUtility.InstantiatePrefab(asset, scene) as GameObject;
            if (instance == null) throw new System.InvalidOperationException($"could not instantiate {ModelPath}");
            temporary.Add(instance);
            instance.name = "Model";
            instance.transform.SetParent(root.transform, false);
            // Same scale, squeeze and centring as AStarDirector.SpawnBoss.
            ModelFit.FitToHeight(instance, ModelHeight);
            Vector3 centreBefore = ModelFit.RendererBounds(instance).center;
            instance.transform.localScale = Vector3.Scale(instance.transform.localScale, new Vector3(ModelWidthScale, 1f, ModelWidthScale));
            Vector3 drift = ModelFit.RendererBounds(instance).center - centreBefore;
            drift.y = 0f;
            instance.transform.position -= drift;
            foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                Material[] slots = renderer.sharedMaterials;
                if (slots.Length == 0) slots = new Material[1];
                for (int i = 0; i < slots.Length; i++) slots[i] = skin;
                renderer.sharedMaterials = slots;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            }
            return instance;
        }

        static int CountVertices(GameObject model)
        {
            int total = 0;
            foreach (MeshFilter filter in model.GetComponentsInChildren<MeshFilter>(true))
                if (filter.sharedMesh != null) total += filter.sharedMesh.vertexCount;
            return total;
        }

        /// <summary>Plain dark-grey URP Lit (Standard as a fallback), no emission and no environment reflections.</summary>
        static Material MakeSkin(List<UnityEngine.Object> temporary)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) throw new System.InvalidOperationException("no lit shader found");
            var skin = new Material(shader) { name = "BlobPreviewSkin", hideFlags = HideFlags.HideAndDontSave };
            temporary.Add(skin);
            if (skin.HasProperty("_BaseColor")) skin.SetColor("_BaseColor", Skin);
            if (skin.HasProperty("_Color")) skin.SetColor("_Color", Skin);
            if (skin.HasProperty("_Smoothness")) skin.SetFloat("_Smoothness", 0.55f);
            if (skin.HasProperty("_Metallic")) skin.SetFloat("_Metallic", 0f);
            if (skin.HasProperty("_EnvironmentReflections"))
            {
                skin.SetFloat("_EnvironmentReflections", 0f);
                skin.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            }
            return skin;
        }

        static Camera MakeCamera(Scene scene, List<UnityEngine.Object> temporary, RenderTexture target)
        {
            GameObject camGo = Spawn(scene, temporary, "BlobPreviewCamera", typeof(Camera));
            Camera cam = camGo.GetComponent<Camera>();
            cam.enabled = false;
            cam.scene = scene;
            cam.cameraType = CameraType.Game;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Background;
            cam.fieldOfView = FieldOfView;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 60f;
            cam.allowMSAA = false;
            if (!camGo.TryGetComponent(out UniversalAdditionalCameraData data)) data = camGo.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            data.renderShadows = false;
            cam.targetTexture = target;
            return cam;
        }

        /// <summary>Points the camera at <paramref name="body"/> from the three-quarter side, far enough to frame it.</summary>
        static void Aim(Camera cam, Bounds body)
        {
            float halfHeight = body.extents.y * FrameMargin;
            float halfWidth = Mathf.Max(body.extents.x, body.extents.z) * FrameMargin;
            float tanVertical = Mathf.Tan(FieldOfView * 0.5f * Mathf.Deg2Rad);
            float tanHorizontal = tanVertical * CellWidth / CellHeight;
            float distance = Mathf.Max(halfHeight / tanVertical, halfWidth / tanHorizontal)
                           + Mathf.Max(body.extents.x, body.extents.z);
            Vector3 toCamera = Quaternion.Euler(-Elevation, Azimuth, 0f) * Vector3.forward;
            cam.transform.SetPositionAndRotation(body.center + toCamera * distance, Quaternion.LookRotation(-toCamera, Vector3.up));
        }

        /// <summary>A pixel directional light shining from the given azimuth (degrees from +Z toward +X) and elevation.</summary>
        static void AddLight(Scene scene, List<UnityEngine.Object> temporary, string name, float azimuth, float elevation,
                             Color color, float intensity)
        {
            GameObject go = Spawn(scene, temporary, "BlobPreview" + name, typeof(Light));
            Vector3 toLight = Quaternion.Euler(-elevation, azimuth, 0f) * Vector3.forward;
            go.transform.rotation = Quaternion.LookRotation(-toLight);
            Light light = go.GetComponent<Light>();
            light.type = LightType.Directional;
            light.color = color;
            light.intensity = intensity;
            light.shadows = LightShadows.None;
            light.renderMode = LightRenderMode.ForcePixel;
        }

        /// <summary>Renders one frame and box-filters it into cell (<paramref name="row"/> from the top, <paramref name="column"/>).</summary>
        static void Shoot(Camera cam, RenderTexture target, Texture2D read, Color32[] sheet, int sheetWidth, int row, int column)
        {
            int shotWidth = CellWidth * Supersample, shotHeight = CellHeight * Supersample;
            cam.Render();
            RenderTexture.active = target;
            read.ReadPixels(new Rect(0, 0, shotWidth, shotHeight), 0, 0, false);
            Color32[] shot = read.GetPixels32();

            // Pixel rows run bottom-up, so the top row of cells sits at the highest y.
            int x0 = column * CellWidth, y0 = (Rows - 1 - row) * CellHeight;
            const int Samples = Supersample * Supersample;
            for (int y = 0; y < CellHeight; y++)
            {
                for (int x = 0; x < CellWidth; x++)
                {
                    int r = 0, g = 0, b = 0;
                    for (int dy = 0; dy < Supersample; dy++)
                    {
                        int source = (y * Supersample + dy) * shotWidth + x * Supersample;
                        for (int dx = 0; dx < Supersample; dx++)
                        {
                            Color32 c = shot[source + dx];
                            r += c.r; g += c.g; b += c.b;
                        }
                    }
                    sheet[(y0 + y) * sheetWidth + x0 + x] = new Color32((byte)(r / Samples), (byte)(g / Samples), (byte)(b / Samples), 255);
                }
            }
        }

        /// <summary>Dark lines between the cells and a coloured tag strip down the left edge of each row.</summary>
        static void DrawGrid(Color32[] sheet, int width, int height)
        {
            for (int column = 1; column < Columns; column++)
            {
                int x = column * CellWidth;
                for (int y = 0; y < height; y++) { sheet[y * width + x - 1] = GridLine; sheet[y * width + x] = GridLine; }
            }
            for (int row = 1; row < Rows; row++)
            {
                int y = row * CellHeight;
                for (int x = 0; x < width; x++) { sheet[(y - 1) * width + x] = GridLine; sheet[y * width + x] = GridLine; }
            }
            const int TagWidth = 6;
            for (int row = 0; row < Rows; row++)
            {
                int y0 = (Rows - 1 - row) * CellHeight;
                for (int y = y0; y < y0 + CellHeight; y++)
                    for (int x = 0; x < TagWidth; x++) sheet[y * width + x] = RowTags[row];
            }
        }

        static byte[] Encode(Color32[] pixels, int width, int height)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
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
    }
}
