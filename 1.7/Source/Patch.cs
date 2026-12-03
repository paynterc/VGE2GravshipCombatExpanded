using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using VanillaGravshipExpanded;
using VanillaGravshipExpanded2;
using Verse;

namespace VGE2GravshipCombatExpanded
{
    [StaticConstructorOnStartup]
    public static class VGE2GravshipCombatExpanded_Mod
    {
        static VGE2GravshipCombatExpanded_Mod()
        {
            var harmony = new Harmony("local.vge2.gravshipcombatexpanded");

            // SettlementProximityGoodwillUtility.CheckConfirmSettle is the point
            // VGE1 hooks into to intercept world-tile selection for gravship launches.
            // We add a Prefix that runs first to block landing on a WarPlatform tile
            // while any enemy thrusters remain standing.
            var original = AccessTools.Method(typeof(SettlementProximityGoodwillUtility), "CheckConfirmSettle");

            if (original == null)
            {
                Log.Warning("[VGE2GravshipCombatExpanded] Could not find SettlementProximityGoodwillUtility.CheckConfirmSettle — patch not applied.");
                return;
            }

            var prefix = new HarmonyMethod(typeof(Patch_BlockDestinationWithActiveThrusters), nameof(Patch_BlockDestinationWithActiveThrusters.Prefix));
            harmony.Patch(original, prefix: prefix);
            Log.Message("[VGE2GravshipCombatExpanded] Loaded.");
        }
    }

    public static class Patch_BlockDestinationWithActiveThrusters
    {
        // Harmony maps prefix parameters by name. The method signature is:
        //   CheckConfirmSettle(PlanetTile tile, ref Action settleAction, Action cancelAction, Building_GravEngine gravEngine)
        // gravEngine is non-null only during a gravship launch (VGE1 sets it).
        // We skip the check for non-gravship actions so regular settler behavior is unaffected.
        public static bool Prefix(PlanetTile tile, Action cancelAction, Building_GravEngine gravEngine)
        {
            if (gravEngine == null)
                return true;

            var mapParent = Find.WorldObjects.MapParentAt(tile);
            if (mapParent is not MapParent_WarPlatform warPlatform || !warPlatform.HasMap)
                return true;

            foreach (var building in warPlatform.Map.listerBuildings.allBuildingsNonColonist)
            {
                if (!building.Destroyed && building.def.HasModExtension<EnemyThrusterExtension>())
                {
                    Messages.Message("VGE2CE_ThrustersStillActive".Translate(), MessageTypeDefOf.RejectInput, false);
                    cancelAction?.Invoke();
                    return false;
                }
            }

            return true;
        }
    }
}
