// The visible first-person gun: SciFiGunLight fitted to ~0.45 m, parented to the camera pivot, lower right.
//
// The FBX arrives at an unknown scale and axis convention, so the model is measured, not trusted:
//  * longest bounds axis -> +Z (barrel), second-longest -> +Y (grip/body height), thinnest -> +X;
//  * signs: the grip hangs DOWN and sits toward the BACK, so the vertices in the bottom third of the height are
//    used to decide which way is down and which way is back (needs a readable mesh; the FBX imports isReadable).
//    flipForward / flipUp override the guess if it is wrong.
// Renders on the Default layer (not PlayerBody, layer 30, which the first-person camera culls). No colliders.
// Hidden while Game.Debug.OverheadDebugView is active.
using Game.Player;
using LevelGen.Unity;
using UnityEngine;

namespace Game.Weapons
{
    [DisallowMultipleComponent]
    public sealed class HeldGun : MonoBehaviour
    {
        public const string ModelPath = "Assets/Models/SciFiGunLight.FBX";
        public static readonly Vector3 RestPosition = new Vector3(0.28f, -0.22f, 0.5f);
        public const float TargetLength = 0.45f;

        [Tooltip("Gun model; when null the editor loads " + ModelPath + ", a build falls back to primitives.")]
        public GameObject modelPrefab;
        public bool flipForward;
        public bool flipUp;

        [Header("Feel")]
        public float recoilDegrees = 8f;
        public float recoilSettle = 0.25f;
        [Tooltip("Metres of lag per m/s of player velocity (camera-local).")]
        public float swayPerSpeed = 0.006f;
        public float swayMax = 0.05f;
        public float swaySmoothing = 8f;

        FirstPersonController _fpc;
        Game.Debug.OverheadDebugView _overhead;
        Transform _model;
        Renderer[] _renderers;
        Vector3 _sway;
        float _recoilT = 1f;
        bool _visible = true;

        /// <summary>Muzzle point in this transform's local space (front of the fitted model).</summary>
        public Vector3 MuzzleLocal { get; private set; } = new Vector3(0f, 0.03f, TargetLength * 0.5f);
        public Vector3 MuzzleWorld => transform.TransformPoint(MuzzleLocal);
        public bool UsesModel { get; private set; }

        /// <summary>Creates (or returns) the held gun under <paramref name="cameraPivot"/>.</summary>
        public static HeldGun Create(Transform cameraPivot, FirstPersonController fpc, GameObject prefab)
        {
            var existing = cameraPivot.GetComponentInChildren<HeldGun>(true);
            if (existing != null) return existing;
            var go = new GameObject("HeldGun") { layer = 0 };
            go.transform.SetParent(cameraPivot, false);
            go.transform.localPosition = RestPosition;
            var held = go.AddComponent<HeldGun>();
            held._fpc = fpc;
            held.modelPrefab = prefab;
            held.Build();
            return held;
        }

        void Build()
        {
            GameObject prefab = modelPrefab;
#if UNITY_EDITOR
            if (prefab == null) prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
#endif
            GameObject model = prefab != null ? Instantiate(prefab) : BuildPrimitiveGun();
            UsesModel = prefab != null;
            model.name = "GunModel";
            model.transform.SetParent(transform, false);
            model.transform.localPosition = Vector3.zero;
            model.transform.localRotation = Quaternion.identity;
            foreach (var c in model.GetComponentsInChildren<Collider>(true)) DestroyImmediate(c);
            foreach (var t in model.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 0;

            Material metal = MakeLit(new Color(0.16f, 0.17f, 0.18f), 0.55f);
            foreach (var r in model.GetComponentsInChildren<Renderer>(true))
            {
                var mats = new Material[Mathf.Max(1, r.sharedMaterials.Length)];
                for (int i = 0; i < mats.Length; i++) mats[i] = metal;
                r.sharedMaterials = mats;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
            }

            Fit(model);
            _model = model.transform;
            _renderers = GetComponentsInChildren<Renderer>(true);
        }

        /// <summary>Long axis to +Z at TargetLength, centred on this transform; records the muzzle.</summary>
        void Fit(GameObject model)
        {
            Bounds local = ModelFit.LocalBounds(model);
            Vector3 size = local.size;
            int longAx = 0, midAx = 0, thinAx = 0;
            for (int i = 1; i < 3; i++) if (size[i] > size[longAx]) longAx = i;
            for (int i = 0; i < 3; i++) if (size[i] < size[thinAx]) thinAx = i;
            midAx = 3 - longAx - thinAx;
            if (midAx == longAx || midAx == thinAx) { longAx = 2; midAx = 1; thinAx = 0; } // degenerate cube

            Vector3 fwd = Axis(longAx), up = Axis(midAx);
            GuessSigns(model, local, longAx, midAx, ref fwd, ref up);
            if (flipForward) fwd = -fwd;
            if (flipUp) up = -up;

            var target = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            target[longAx] = TargetLength;
            ModelFit.FitToBox(model, target, uniform: true, groundToFloor: false, centreXZ: false);

            // LookRotation maps Z->fwd, Y->up; its inverse maps the model's fwd/up onto +Z/+Y.
            model.transform.localRotation = Quaternion.Inverse(Quaternion.LookRotation(fwd, up));
            // Centre the bounds on this transform. LocalBounds is in the model root's own frame (scale excluded).
            Vector3 sc = model.transform.localScale;
            model.transform.localPosition = -(model.transform.localRotation * Vector3.Scale(local.center, sc));
            float halfLen = Mathf.Max(0.05f, local.size[longAx] * Mathf.Abs(sc[longAx]) * 0.5f);
            MuzzleLocal = new Vector3(0f, 0.02f, halfLen);
        }

        /// <summary>Grip vertices (bottom third of the height) sit low and to the back: use them to orient.</summary>
        static void GuessSigns(GameObject model, Bounds local, int longAx, int midAx, ref Vector3 fwd, ref Vector3 up)
        {
            Matrix4x4 toModel = model.transform.worldToLocalMatrix;
            double sumMid = 0; int count = 0;
            var filters = model.GetComponentsInChildren<MeshFilter>(true);
            // Pass 1: vertex mean along the height axis. Most of the mass is in the body/barrel, so the mean sits
            // ABOVE the bounds centre; if it is below, the model is upside down along this axis.
            foreach (var mf in filters)
            {
                Mesh m = mf.sharedMesh;
                if (m == null || !m.isReadable) continue;
                Matrix4x4 k = toModel * mf.transform.localToWorldMatrix;
                foreach (var v in m.vertices) { sumMid += k.MultiplyPoint3x4(v)[midAx]; count++; }
            }
            if (count == 0) return;
            float meanMid = (float)(sumMid / count);
            float upSign = meanMid >= local.center[midAx] ? 1f : -1f;
            up = Axis(midAx) * upSign;

            // Pass 2: among grip vertices (lowest third in the corrected up direction), the mean along the long axis
            // is the BACK of the gun; forward is the other way.
            float lowCut = upSign > 0f ? local.min[midAx] + local.size[midAx] / 3f : local.max[midAx] - local.size[midAx] / 3f;
            double sumLong = 0; int grip = 0;
            foreach (var mf in filters)
            {
                Mesh m = mf.sharedMesh;
                if (m == null || !m.isReadable) continue;
                Matrix4x4 k = toModel * mf.transform.localToWorldMatrix;
                foreach (var v in m.vertices)
                {
                    Vector3 p = k.MultiplyPoint3x4(v);
                    bool low = upSign > 0f ? p[midAx] <= lowCut : p[midAx] >= lowCut;
                    if (low) { sumLong += p[longAx]; grip++; }
                }
            }
            if (grip == 0) return;
            float gripLong = (float)(sumLong / grip);
            fwd = Axis(longAx) * (gripLong <= local.center[longAx] ? 1f : -1f);
        }

        static Vector3 Axis(int i) { var a = Vector3.zero; a[i] = 1f; return a; }

        static GameObject BuildPrimitiveGun()
        {
            var root = new GameObject("PrimitiveGun");
            void Part(Vector3 pos, Vector3 scale)
            {
                var p = GameObject.CreatePrimitive(PrimitiveType.Cube);
                p.transform.SetParent(root.transform, false);
                p.transform.localPosition = pos;
                p.transform.localScale = scale;
            }
            Part(new Vector3(0f, 0.02f, 0.05f), new Vector3(0.04f, 0.05f, 0.40f));   // barrel + frame
            Part(new Vector3(0f, -0.06f, -0.10f), new Vector3(0.035f, 0.12f, 0.05f)); // grip
            Part(new Vector3(0f, 0.0f, -0.02f), new Vector3(0.05f, 0.06f, 0.08f));    // cylinder
            return root;
        }

        internal static Material MakeLit(Color colour, float smoothness)
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            var m = new Material(sh) { name = "GunMetal" };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", colour);
            if (m.HasProperty("_Color")) m.SetColor("_Color", colour);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.8f);
            return m;
        }

        /// <summary>Kicks the gun up by recoilDegrees; it settles back over recoilSettle seconds.</summary>
        public void Kick() => _recoilT = 0f;

        void LateUpdate()
        {
            if (_overhead == null) _overhead = FindAnyObjectByType<Game.Debug.OverheadDebugView>();
            bool show = _overhead == null || !_overhead.IsActive;
            if (show != _visible)
            {
                _visible = show;
                if (_renderers != null) foreach (var r in _renderers) if (r != null) r.enabled = show;
            }

            float dt = Time.deltaTime;
            Vector3 vel = _fpc != null && transform.parent != null
                ? transform.parent.InverseTransformDirection(_fpc.Velocity) : Vector3.zero;
            Vector3 want = Vector3.ClampMagnitude(-vel * swayPerSpeed, swayMax);
            _sway = Vector3.Lerp(_sway, want, 1f - Mathf.Exp(-swaySmoothing * dt));
            transform.localPosition = RestPosition + _sway;

            _recoilT = Mathf.Min(1f, _recoilT + dt / Mathf.Max(0.01f, recoilSettle));
            float k = 1f - _recoilT;
            float kick = recoilDegrees * k * k; // ease-out back to rest
            transform.localRotation = Quaternion.Euler(-kick, 0f, 0f);
            transform.localPosition += new Vector3(0f, 0f, -0.03f * k * k);
        }

        public bool IsShown => _visible;
    }
}
