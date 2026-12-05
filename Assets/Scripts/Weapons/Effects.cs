// Cheap one-off visuals for the gun: unlit quads, no particle systems.
using UnityEngine;

namespace Game.Weapons
{
    public static class Effects
    {
        static Material _flashMat, _splashMat;

        /// <summary>A collider-less quad with an unlit material of <paramref name="colour"/> (cached per use).</summary>
        public static GameObject UnlitQuad(string name, Color colour)
        {
            var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
            q.name = name;
            Object.DestroyImmediate(q.GetComponent<Collider>());
            var r = q.GetComponent<Renderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            bool flash = name == "MuzzleFlash";
            ref Material mat = ref flash ? ref _flashMat : ref _splashMat;
            if (mat == null) mat = MakeUnlit(colour);
            r.sharedMaterial = mat;
            return q;
        }

        static Material MakeUnlit(Color colour)
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) sh = Shader.Find("Unlit/Color");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            var m = new Material(sh);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", colour);
            if (m.HasProperty("_Color")) m.SetColor("_Color", colour);
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f); // double-sided
            return m;
        }

        /// <summary>Three small dark quads at the hit point that drift off the surface and shrink away (0.35 s).</summary>
        public static void Splash(Vector3 point, Vector3 normal, Transform viewer)
        {
            var root = new GameObject("StallSplash");
            root.transform.position = point + normal * 0.02f;
            for (int i = 0; i < 3; i++)
            {
                var q = UnlitQuad("SplashQuad", new Color(0.07f, 0.01f, 0.01f));
                q.transform.SetParent(root.transform, false);
                q.transform.localPosition = Random.insideUnitSphere * 0.08f;
                q.transform.localScale = Vector3.one * Random.Range(0.07f, 0.13f);
            }
            var fx = root.AddComponent<SplashFade>();
            fx.viewer = viewer;
            fx.drift = (normal + Random.insideUnitSphere * 0.5f).normalized * 0.6f;
        }

        sealed class SplashFade : MonoBehaviour
        {
            public Transform viewer;
            public Vector3 drift;
            const float Life = 0.35f;
            float _age;
            Vector3[] _scales;

            void Start()
            {
                _scales = new Vector3[transform.childCount];
                for (int i = 0; i < _scales.Length; i++) _scales[i] = transform.GetChild(i).localScale;
            }

            void Update()
            {
                _age += Time.deltaTime;
                float k = 1f - Mathf.Clamp01(_age / Life);
                transform.position += drift * Time.deltaTime;
                drift += Physics.gravity * 0.3f * Time.deltaTime;
                for (int i = 0; i < _scales.Length; i++)
                {
                    Transform c = transform.GetChild(i);
                    c.localScale = _scales[i] * k;
                    if (viewer != null) c.rotation = Quaternion.LookRotation(c.position - viewer.position);
                }
                if (_age >= Life) Destroy(gameObject);
            }
        }
    }
}
