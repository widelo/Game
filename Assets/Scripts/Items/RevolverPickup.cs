// The revolver as a floor item (GDD: weapons never kill, they stall). ItemSpawner places `revolvers` (default 1)
// per floor, each a fresh 6-round gun. The ROUNDS LIVE HERE, on the pickup instance, so a dropped gun keeps what
// was left in it and a held gun keeps its rounds across floors.
//
// In the hand its own model is hidden and the player's Gun (IFirearm, Game.Weapons) shows the fitted HeldGun at
// the same right-hand spot; Use() asks that Gun to fire with these rounds (hitscan, stagger, noise, recoil). Walking
// over another revolver while holding one tops this one up from it instead of swapping.
using LevelGen.Unity;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Items
{
    public sealed class RevolverPickup : EquippablePickup
    {
        public const string Name = "Revolver";
        public const int Capacity = 6;
        public const float ModelLength = 0.4f;
        public const float FloatHeight = 0.3f;
        public const float BobAmplitude = 0.04f;
        public const float BobHz = 0.3f;

        int _ammo = Capacity;
        Transform _visual;
        float _phase;
        Material _mat;
        Renderer[] _renderers;

        public int Ammo
        {
            get => _ammo;
            set => _ammo = Mathf.Clamp(value, 0, Capacity);
        }
        public int MaxAmmo => Capacity;
        public int RoomId { get; private set; } = -1;

        public override string DisplayName => Name;
        public override string HandStatus => $"{Name} {Ammo}/{Capacity}";
        public override string UseVerb => "fire";

        /// <summary>A revolver standing <paramref name="floorPoint"/>; <paramref name="model"/> null = primitive gun.</summary>
        public static RevolverPickup Create(Transform parent, Vector3 floorPoint, GameObject model, int roomId = -1, string name = "Revolver")
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = floorPoint;
            go.layer = 2; // Ignore Raycast: out of stalker sight lines and the gun's own hitscan
            var r = go.AddComponent<RevolverPickup>();
            r.RoomId = roomId;
            r.Build(model);
            return r;
        }

        void Build(GameObject model)
        {
            _phase = Random.value * Mathf.PI * 2f;
            _mat = LevelMaterials.Make("FloorRevolver", new Color(0.16f, 0.17f, 0.18f), 0.55f);
            if (_mat.HasProperty("_Metallic")) _mat.SetFloat("_Metallic", 0.8f);

            _visual = new GameObject("Visual").transform;
            _visual.SetParent(transform, false);
            _visual.localPosition = new Vector3(0f, FloatHeight, 0f);

            GameObject m;
            if (model != null)
            {
                m = Instantiate(model, _visual);
                m.name = model.name;
                m.transform.localPosition = Vector3.zero;
                m.transform.localRotation = Quaternion.identity;
                ModelFit.FitToBox(m, new Vector3(ModelLength, ModelLength, ModelLength), true, false, false);
                Bounds b = ModelFit.RendererBounds(m);
                if (b.size != Vector3.zero) m.transform.position += _visual.position - b.center;
                ItemSpawner.DisableColliders(m);
                if (!ItemSpawner.HasTexturedMaterial(m)) Paint(m);
            }
            else
            {
                m = new GameObject("PrimitiveRevolver");
                m.transform.SetParent(_visual, false);
                GenPrimitives.BoxPart(m.transform, "Barrel", _mat, new Vector3(0f, 0.02f, 0.05f), new Vector3(0.04f, 0.05f, 0.30f));
                GenPrimitives.BoxPart(m.transform, "Grip", _mat, new Vector3(0f, -0.06f, -0.10f), new Vector3(0.035f, 0.12f, 0.05f));
                GenPrimitives.BoxPart(m.transform, "Cylinder", _mat, new Vector3(0f, 0f, -0.02f), new Vector3(0.05f, 0.06f, 0.08f));
                ItemSpawner.DisableColliders(m);
            }
            foreach (var t in m.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 2;

            var glow = new GameObject("RevolverGlow").AddComponent<Light>();
            glow.transform.SetParent(transform, false);
            glow.transform.localPosition = new Vector3(0f, FloatHeight + 0.35f, 0f);
            glow.type = UnityEngine.LightType.Point;
            glow.range = 2f;
            glow.intensity = 0.7f;
            glow.color = new Color(0.75f, 0.85f, 1f);
            glow.shadows = LightShadows.None;

            _renderers = GetComponentsInChildren<Renderer>(true);
            foreach (var r in _renderers) r.shadowCastingMode = ShadowCastingMode.Off;
        }

        void Paint(GameObject m)
        {
            foreach (var r in m.GetComponentsInChildren<Renderer>(true))
            {
                var mats = new Material[Mathf.Max(1, r.sharedMaterials.Length)];
                for (int i = 0; i < mats.Length; i++) mats[i] = _mat;
                r.sharedMaterials = mats;
            }
        }

        void OnDestroy() { if (_mat != null) { if (Application.isPlaying) Destroy(_mat); else DestroyImmediate(_mat); } }

        void Update()
        {
            if (IsHeld || _visual == null) return;
            float t = Time.time * BobHz * Mathf.PI * 2f + _phase;
            _visual.localPosition = new Vector3(0f, FloatHeight + Mathf.Sin(t) * BobAmplitude, 0f);
            _visual.localRotation = Quaternion.Euler(0f, Time.time * 25f + _phase * 57.3f, 0f);
        }

        // ------------------------------------------------------------------ hands

        public override bool Absorb(EquippablePickup other)
        {
            var o = other as RevolverPickup;
            if (o == null || o == this) return false;
            int take = Mathf.Min(Capacity - Ammo, o.Ammo);
            if (take <= 0) return false; // full: nothing to gain, leave it on the floor
            Ammo += take;
            o.Ammo -= take;
            if (o.Ammo <= 0) Destroy(o.gameObject);
            return true;
        }

        public override void OnEquip(Hands h)
        {
            base.OnEquip(h);
            h?.Firearm?.SetDrawn(this);
        }

        public override void OnUnequip(Hands h)
        {
            h?.Firearm?.SetDrawn(null);
            base.OnUnequip(h);
        }

        public override bool Use(Hands h)
        {
            IFirearm gun = h != null ? h.Firearm : null;
            return gun != null && gun.Fire(this);
        }

        /// <summary>The floor model is hidden in the hand (the player's HeldGun shows instead).</summary>
        protected override void SetFloorPresence(bool onFloor)
        {
            base.SetFloorPresence(onFloor);
            if (_renderers == null) return;
            foreach (var r in _renderers) if (r != null) r.enabled = onFloor;
        }
    }
}
