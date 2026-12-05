// The hands contract (GDD: hotbar-lite). The lantern is always in the LEFT hand (Game.Lantern); the RIGHT hand
// holds at most one IEquippable, owned by Hands on the player. Floor items implement it through EquippablePickup.
using UnityEngine;

namespace Game.Items
{
    /// <summary>Something the right hand can hold.</summary>
    public interface IEquippable
    {
        /// <summary>Short name for the HUD ("Revolver", "Medkit", "Oil can").</summary>
        string DisplayName { get; }
        /// <summary>The object in the world: parented to the hand while held, put back on the floor when dropped.</summary>
        GameObject WorldObject { get; }
        void OnEquip(Hands h);
        void OnUnequip(Hands h);
        /// <summary>Right mouse. Returns true when something happened (a round fired, health healed, oil added).</summary>
        bool Use(Hands h);
    }

    /// <summary>
    /// The firing mechanism on the player (Game.Weapons.Gun implements it). Game.Items cannot reference Game.Weapons
    /// (Weapons references Items), so the revolver pickup talks to the gun through this.
    /// </summary>
    public interface IFirearm
    {
        /// <summary>Pulls the trigger with <paramref name="revolver"/>'s rounds. True when a round was fired.</summary>
        bool Fire(RevolverPickup revolver);
        /// <summary>The revolver now in the right hand, or null when it left the hand.</summary>
        void SetDrawn(RevolverPickup revolver);
    }
}
