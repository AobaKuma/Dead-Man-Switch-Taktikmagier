using HarmonyLib;
using RimWorld;
using System;
using System.Xml;
using Verse;

namespace Militarmagier
{
    /// <summary>
    /// The ability class for a psycast that a piece of equipment grants through CompEquippableAbility: the
    /// broom's flight (DMST_BroomFlight).
    ///
    /// CompEquippableAbility saves its ability with Scribe_Deep and no constructor arguments, so on load the
    /// game makes it with a parameterless constructor, which vanilla's Psycast does not have. As a plain
    /// Psycast the flight failed to load ("Constructor on type 'RimWorld.Psycast' not found", once per
    /// broom) and was made anew, its cooldown reset. CompEquippableAbility sets the pawn after loading, as
    /// for vanilla's own equipment abilities.
    /// </summary>
    public class EquippablePsycast : Psycast
    {
        public EquippablePsycast() : base((Pawn)null)
        {
        }

        public EquippablePsycast(Pawn pawn) : base(pawn)
        {
        }

        /// <summary>AbilityUtility.MakeAbility.</summary>
        public EquippablePsycast(Pawn pawn, AbilityDef def) : base(pawn, def)
        {
        }
    }

    /// <summary>
    /// Saves from before <see cref="EquippablePsycast"/> name the broom's flight as a plain Psycast, which
    /// cannot be loaded here. When a saved equipment ability names a class the game cannot make without
    /// constructor arguments, and the ability def's own class is a subclass of it that it can make, the
    /// ability is loaded as the def's class instead.
    /// </summary>
    [HarmonyPatch(typeof(CompEquippableAbility), nameof(CompEquippableAbility.PostExposeData))]
    public static class Patch_CompEquippableAbility_PostExposeData
    {
        public static void Prefix(CompEquippableAbility __instance)
        {
            if (Scribe.mode != LoadSaveMode.LoadingVars)
            {
                return;
            }
            Type defClass = (__instance.props as CompProperties_EquippableAbility)?.abilityDef?.abilityClass;
            // Comps save into their thing's own node (ThingWithComps.ExposeData), so this is the saved ability.
            XmlAttribute savedClassAttribute = Scribe.loader.curXmlParent?["ability"]?.Attributes?["Class"];
            if (defClass == null || savedClassAttribute == null)
            {
                return;
            }
            Type savedClass = GenTypes.GetTypeInAnyAssembly(savedClassAttribute.Value);
            if (savedClass != null
                && savedClass != defClass
                && savedClass.IsAssignableFrom(defClass)
                && savedClass.GetConstructor(Type.EmptyTypes) == null
                && defClass.GetConstructor(Type.EmptyTypes) != null)
            {
                savedClassAttribute.Value = defClass.FullName;
            }
        }
    }
}
