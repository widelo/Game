// The lantern in the player's hand: lantern.obj (0.35 m) as a child of the camera pivot at local
// (0.32, -0.28, 0.45), on the DEFAULT layer (not PlayerBody, which the first-person camera culls), with a warm
// point light and a small emissive flame whose brightness follows the oil.
//
// Light vs oil (f = LanternSystem.Fraction): range 3.5 -> 9 m and intensity 0.6 -> 2.2 as f goes 0 -> 1, plus a
// procedural flicker that deepens as f drops; below 20 % it sputters (random 80-200 ms dips to 30 %, more often
// the lower it gets). Empty or unlit: intensity 0.15, range 2 (not black: fog and room lights remain). Shadows
// off for performance.
//
// Sway: the hand lags the player's velocity (expressed in the pivot's frame) and bobs with horizontal speed.
using Game.Player;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Lantern
{
    [DisallowMultipleComponent]
    public sealed class HeldLantern : MonoBehaviour
    {
        public static readonly Vector3 RestPosition = new Vector3(-0.32f, -0.28f, 0.45f);
        public const float ModelHeight = 0.35f;
        public static readonly Color LightColour = new Color(1.0f, 0.75f, 0.45f);

        public const float FullRange = 9f, EmptyRange = 3.5f;
        public const float FullIntensity = 2.2f, EmptyIntensity = 0.6f;
        public const float DeadRange = 2f, DeadIntensity = 0.15f;
        public const float SputterBelow = 0.2f;

        [Header("Sway")]
        public float lagPerMetrePerSecond = 0.012f;
        public float maxLag = 0.06f;
        public float lagSmoothing = 8f;
        public float bobAmplitude = 0.012f;
        public float bobStride = 1.6f; // metres per bob cycle

        public LanternSystem lantern;
        public Light PointLight { get; private set; }
        public Transform Model { get; private set; }

        FirstPersonController _fpc;
        Transform _flame;
        Material _flameMat, _brassMat;
        Vector3 _lag;
        float _bobPhase, _noiseSeed;
        float _dipUntil = -1f, _nextDip;

        /// <summary>Builds the held lantern under <paramref name="pivot"/>.</summary>
        public static HeldLantern Create(Transform pivot, LanternSystem owner)
        {
            var go = new GameObject("HeldLantern");
            go.layer = 0; // Default: visible to the first-person camera
            go.transform.SetParent(pivot, false);
            go.transform.localPosition = RestPosition;
            go.transform.localRotation = Quaternion.Euler(0f, -12f, 0f);
            var held = go.AddComponent<HeldLantern>();
            held.lantern = owner;
            held._fpc = owner != null ? owner.GetComponent<FirstPersonController>() : null;
            held.Build();
            return held;
        }

        void Build()
        {
            _noiseSeed = Random.value * 100f;
            _brassMat = LevelGen.Unity.LevelMaterials.Make("LanternBrass", new Color(0.55f, 0.42f, 0.2f), 0.6f);

            GameObject m = LanternSystem.InstantiateModel(transform, lantern);
            if (m != null)
            {
                LevelGen.Unity.ModelFit.FitToHeight(m, ModelHeight, false, true);
                // Centre the model's bounds on the hand point.
                Bounds b = LevelGen.Unity.ModelFit.RendererBounds(m);
                if (b.size != Vector3.zero) m.transform.position += transform.position - b.center;
                if (!Game.Objectives.ObjectiveTracker.HasOwnMaterial(m))
                    foreach (var r in m.GetComponentsInChildren<Renderer>(true))
                    {
                        var mats = new Material[Mathf.Max(1, r.sharedMaterials.Length)];
                        for (int k = 0; k < mats.Length; k++) mats[k] = _brassMat;
                        r.sharedMaterials = mats;
                    }
                Model = m.transform;
            }
            else Model = BuildPrimitive(transform, _brassMat, ModelHeight);

            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
                r.gameObject.layer = 0;
            }

            // Flame: small emissive sphere in the glass.
            _flameMat = LevelGen.Unity.LevelMaterials.Make("LanternFlame", new Color(1f, 0.7f, 0.3f), 0.1f);
            _flameMat.EnableKeyword("_EMISSION");
            var flame = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            flame.name = "Flame";
            LanternSystem.DestroySafe(flame.GetComponent<Collider>());
            flame.transform.SetParent(transform, false);
            flame.transform.localPosition = new Vector3(0f, -0.01f, 0f);
            flame.transform.localScale = new Vector3(0.035f, 0.06f, 0.035f);
            var fr = flame.GetComponent<Renderer>();
            fr.sharedMaterial = _flameMat;
            fr.shadowCastingMode = ShadowCastingMode.Off;
            _flame = flame.transform;

            var lightGo = new GameObject("LanternLight");
            lightGo.transform.SetParent(transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 0.02f, 0f);
            PointLight = lightGo.AddComponent<Light>();
            PointLight.type = LightType.Point;
            PointLight.color = LightColour;
            PointLight.shadows = LightShadows.None;
            PointLight.renderMode = LightRenderMode.ForcePixel;
            PointLight.range = FullRange;
            PointLight.intensity = FullIntensity;
        }

        /// <summary>Placeholder when no model is available: base, glass column, cap and handle, ~0.35 m.</summary>
        static Transform BuildPrimitive(Transform parent, Material mat, float h)
        {
            var root = new GameObject("LanternPrimitive").transform;
            root.SetParent(parent, false);
            Part(root, PrimitiveType.Cylinder, mat, new Vector3(0f, -h * 0.45f, 0f), new Vector3(0.12f, h * 0.05f, 0.12f));
            Part(root, PrimitiveType.Cylinder, mat, new Vector3(0f, h * 0.38f, 0f), new Vector3(0.10f, h * 0.06f, 0.10f));
            for (int i = 0; i < 4; i++)
            {
                float a = i * Mathf.PI * 0.5f + Mathf.PI * 0.25f;
                Part(root, PrimitiveType.Cube, mat, new Vector3(Mathf.Cos(a) * 0.045f, 0f, Mathf.Sin(a) * 0.045f),
                     new Vector3(0.012f, h * 0.75f, 0.012f));
            }
            Part(root, PrimitiveType.Cube, mat, new Vector3(0f, h * 0.5f, 0f), new Vector3(0.08f, 0.01f, 0.01f));
            return root;
        }

        internal static void Part(Transform parent, PrimitiveType type, Material mat, Vector3 pos, Vector3 scale)
        {
            var go = GameObject.CreatePrimitive(type);
            LanternSystem.DestroySafe(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
        }

        void OnDestroy()
        {
            if (_flameMat != null) LanternSystem.DestroySafe(_flameMat);
            if (_brassMat != null) LanternSystem.DestroySafe(_brassMat);
        }

        void LateUpdate()
        {
            float dt = Time.deltaTime;
            UpdateSway(dt);
            UpdateLight();
        }

        void UpdateSway(float dt)
        {
            Vector3 vel = _fpc != null ? _fpc.Velocity : Vector3.zero;
            Transform pivot = transform.parent;
            Vector3 localVel = pivot != null ? pivot.InverseTransformDirection(vel) : vel;
            Vector3 targetLag = Vector3.ClampMagnitude(-localVel * lagPerMetrePerSecond, maxLag);
            _lag = Vector3.Lerp(_lag, targetLag, 1f - Mathf.Exp(-lagSmoothing * dt));

            float speed = new Vector2(vel.x, vel.z).magnitude;
            bool grounded = _fpc == null || _fpc.IsGrounded;
            if (grounded) _bobPhase += speed / Mathf.Max(0.1f, bobStride) * Mathf.PI * 2f * dt;
            float amp = bobAmplitude * Mathf.Clamp01(speed / 5f);
            Vector3 bob = new Vector3(Mathf.Cos(_bobPhase * 0.5f) * amp * 0.6f, Mathf.Abs(Mathf.Sin(_bobPhase * 0.5f)) * amp, 0f);

            transform.localPosition = RestPosition + _lag + bob;
            // The lantern hangs: tilt it slightly against the lag.
            transform.localRotation = Quaternion.Euler(_lag.z * 120f, -12f, -_lag.x * 160f);
        }

        void UpdateLight()
        {
            if (PointLight == null) return;
            float f = lantern != null ? lantern.Fraction : 1f;
            bool dead = lantern == null ? false : (!lantern.IsLit || lantern.IsEmpty);
            float flame;

            if (dead)
            {
                PointLight.range = DeadRange;
                PointLight.intensity = DeadIntensity;
                flame = 0.07f;
            }
            else
            {
                float baseI = Mathf.Lerp(EmptyIntensity, FullIntensity, f);
                PointLight.range = Mathf.Lerp(EmptyRange, FullRange, f);

                // Flicker: two octaves of Perlin noise, amplitude 4 % at full oil -> 18 % near empty.
                float t = Time.time;
                float amp = Mathf.Lerp(0.18f, 0.04f, f);
                float n = (Mathf.PerlinNoise(_noiseSeed, t * 7f) - 0.5f) * 2f
                        + (Mathf.PerlinNoise(_noiseSeed + 13f, t * 19f) - 0.5f);
                float mul = 1f + n * amp;

                // Sputter below 20 %: random 80-200 ms dips to 30 %, more frequent the lower the oil.
                if (f < SputterBelow)
                {
                    if (t >= _nextDip && t > _dipUntil)
                    {
                        _dipUntil = t + Random.Range(0.08f, 0.2f);
                        float lowness = 1f - f / SputterBelow; // 0 at 20 %, 1 at empty
                        _nextDip = _dipUntil + Random.Range(0.15f, 2.5f) * Mathf.Lerp(1f, 0.25f, lowness);
                    }
                    if (t < _dipUntil) mul = 0.3f;
                }
                else _nextDip = 0f;

                PointLight.intensity = baseI * Mathf.Max(0f, mul);
                flame = Mathf.Lerp(0.35f, 1f, f) * mul;
            }

            if (_flame != null) _flame.localScale = new Vector3(0.035f, 0.06f, 0.035f) * Mathf.Lerp(0.5f, 1f, Mathf.Clamp01(flame));
            if (_flameMat != null && _flameMat.HasProperty("_EmissionColor"))
                _flameMat.SetColor("_EmissionColor", new Color(1f, 0.62f, 0.25f) * (3f * Mathf.Max(0f, flame)));
        }
    }
}
