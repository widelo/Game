// One oil can: lantern.obj fitted to 0.4 m, standing on the floor with a slow bob and a small warm light.
// It is NOT collected on contact any more: it is a right-hand item. Game.Items (which this assembly cannot
// reference) hears Created and adds an OilCanItem (EquippablePickup) to every can, so Hands picks it up with the
// key distance rule and right mouse calls Collect(): + LanternSystem.oilPerCan (60 s, clamped to MaxOil), the
// synthesized glug, and the can is gone. The equippable disables this component while the can is in the hand.
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Lantern
{
    public sealed class OilCanPickup : MonoBehaviour
    {
        public const float ModelHeight = 0.4f;
        public const float FloatHeight = 0.25f;   // model bottom this far off the floor at rest
        public const float BobAmplitude = 0.06f;
        public const float BobHz = 0.35f;

        public LanternSystem lantern;
        public bool Collected { get; private set; }

        /// <summary>Raised for every new can, after it is built (Game.Items makes it an equippable here).</summary>
        public static event System.Action<OilCanPickup> Created;

        Transform _visual;
        Material _mat;
        float _phase;

        public static OilCanPickup Create(Transform parent, Vector3 floorPoint, LanternSystem owner, string name = "OilCan")
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(floorPoint.x, floorPoint.y, floorPoint.z);
            var can = go.AddComponent<OilCanPickup>();
            can.lantern = owner;
            can.Build();
            Created?.Invoke(can);
            return can;
        }

        void Build()
        {
            _phase = Random.value * Mathf.PI * 2f;
            _mat = LevelGen.Unity.LevelMaterials.Make("OilCan", new Color(0.62f, 0.38f, 0.14f), 0.55f);
            _mat.EnableKeyword("_EMISSION");
            if (_mat.HasProperty("_EmissionColor")) _mat.SetColor("_EmissionColor", new Color(1f, 0.6f, 0.2f) * 0.35f);

            var spin = new GameObject("Visual").transform;
            spin.SetParent(transform, false);
            spin.localPosition = new Vector3(0f, FloatHeight + ModelHeight * 0.5f, 0f);
            _visual = spin;

            GameObject m = LanternSystem.InstantiateModel(spin, lantern);
            if (m != null)
            {
                LevelGen.Unity.ModelFit.FitToHeight(m, ModelHeight, false, true);
                Bounds b = LevelGen.Unity.ModelFit.RendererBounds(m);
                if (b.size != Vector3.zero) m.transform.position += spin.position - b.center;
                if (!Game.Objectives.ObjectiveTracker.HasOwnMaterial(m))
                    foreach (var r in m.GetComponentsInChildren<Renderer>(true))
                    {
                        var mats = new Material[Mathf.Max(1, r.sharedMaterials.Length)];
                        for (int k = 0; k < mats.Length; k++) mats[k] = _mat;
                        r.sharedMaterials = mats;
                    }
            }
            else
            {
                HeldLantern.Part(spin, PrimitiveType.Cylinder, _mat, Vector3.zero, new Vector3(0.22f, ModelHeight * 0.5f, 0.22f));
                HeldLantern.Part(spin, PrimitiveType.Cylinder, _mat, new Vector3(0.06f, ModelHeight * 0.55f, 0f), new Vector3(0.05f, 0.04f, 0.05f));
            }
            foreach (var r in spin.GetComponentsInChildren<Renderer>(true)) r.shadowCastingMode = ShadowCastingMode.Off;

            var lightGo = new GameObject("OilCanGlow");
            lightGo.transform.SetParent(transform, false);
            lightGo.transform.localPosition = new Vector3(0f, FloatHeight + ModelHeight + 0.15f, 0f);
            var light = lightGo.AddComponent<Light>();
            light.type = UnityEngine.LightType.Point;
            light.color = HeldLantern.LightColour;
            light.range = 2.5f;
            light.intensity = 0.9f;
            light.shadows = LightShadows.None;
        }

        void OnDestroy() { if (_mat != null) LanternSystem.DestroySafe(_mat); }

        void Update()
        {
            if (Collected) return;
            if (_visual != null)
            {
                float t = Time.time * BobHz * Mathf.PI * 2f + _phase;
                _visual.localPosition = new Vector3(0f, FloatHeight + ModelHeight * 0.5f + Mathf.Sin(t) * BobAmplitude, 0f);
                _visual.localRotation = Quaternion.Euler(0f, Time.time * 20f + _phase * 57.3f, 0f);
            }
        }

        /// <summary>Pours the can into the lantern (+oilPerCan) and destroys it. Called on Use from the hand.</summary>
        public void Collect()
        {
            if (Collected) return;
            Collected = true;
            if (lantern != null) lantern.NotifyCanCollected(this);
            LanternSystem.DestroySafe(gameObject);
        }
    }
}
