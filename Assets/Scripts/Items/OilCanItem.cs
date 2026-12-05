// Makes every Game.Lantern.OilCanPickup a right-hand item. Game.Lantern cannot reference Game.Items (Items
// references Lantern), so instead of OilCanPickup deriving from EquippablePickup this component is added to each
// can when OilCanPickup.Created fires. In the hand the can's own bob is paused (the OilCanPickup component is
// disabled); Use() (right mouse) pours it: + LanternSystem.oilPerCan (60 s) and the can is gone. At a full tank
// nothing happens and the can stays in the hand.
using Game.Lantern;
using UnityEngine;

namespace Game.Items
{
    [DisallowMultipleComponent]
    public sealed class OilCanItem : EquippablePickup
    {
        public const string Name = "Oil can";

        public OilCanPickup Can { get; private set; }
        public override string DisplayName => Name;
        // The can's Visual pivot sits FloatHeight + half the model up from its root: bring it to the hand anchor.
        protected override Vector3 HandPosition =>
            new Vector3(0f, -(OilCanPickup.FloatHeight + OilCanPickup.ModelHeight * 0.5f) * HandScale, 0f);
        protected override float HandScale => 0.6f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Hook()
        {
            OilCanPickup.Created -= OnCanCreated; // domain reload is off: runs every play session
            OilCanPickup.Created += OnCanCreated;
        }

        static void OnCanCreated(OilCanPickup can) => Attach(can);

        /// <summary>Adds (or returns) the equippable on <paramref name="can"/>.</summary>
        public static OilCanItem Attach(OilCanPickup can)
        {
            if (can == null) return null;
            var item = can.GetComponent<OilCanItem>();
            if (item == null) item = can.gameObject.AddComponent<OilCanItem>();
            item.Can = can;
            return item;
        }

        void Awake() { if (Can == null) Can = GetComponent<OilCanPickup>(); }

        public override void OnEquip(Hands h)
        {
            if (Can != null) Can.enabled = false; // stop the floor bob
            Transform visual = transform.Find("Visual");
            if (visual != null)
            {
                visual.localPosition = new Vector3(0f, OilCanPickup.FloatHeight + OilCanPickup.ModelHeight * 0.5f, 0f);
                visual.localRotation = Quaternion.identity;
            }
            base.OnEquip(h);
        }

        public override void OnUnequip(Hands h)
        {
            base.OnUnequip(h);
            if (Can != null) Can.enabled = true;
        }

        public override bool Use(Hands h)
        {
            if (h == null || Can == null || Can.Collected) return false;
            LanternSystem lantern = h.GetComponent<LanternSystem>();
            if (lantern == null) lantern = Can.lantern;
            if (lantern == null || lantern.Oil >= lantern.MaxOil - 0.01f) return false; // full tank: keep the can
            if (Can.lantern == null) Can.lantern = lantern;
            h.Release(this);
            enabled = false;
            Can.Collect(); // + oilPerCan, glug, destroys the can
            return true;
        }
    }
}
