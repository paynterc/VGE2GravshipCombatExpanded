using System;
using System.Collections.Generic;
using HarmonyLib;
using PipeSystem;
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

            var original = AccessTools.Method(typeof(SettlementProximityGoodwillUtility), "CheckConfirmSettle");

            if (original == null)
            {
                Log.Warning("[VGE2GravshipCombatExpanded] Could not find SettlementProximityGoodwillUtility.CheckConfirmSettle — patch not applied.");
                return;
            }

            var prefix = new HarmonyMethod(typeof(Patch_BlockMobileEnemyGravship), nameof(Patch_BlockMobileEnemyGravship.Prefix));
            harmony.Patch(original, prefix: prefix);
            Log.Message("[VGE2GravshipCombatExpanded] Loaded.");
        }
    }

    public static class Patch_BlockMobileEnemyGravship
    {
        // Covers gravjumper (cockpit), gravship (console), gravhulk (bridge).
        private static readonly HashSet<string> PilotDefNames = new HashSet<string>
        {
            "VGE_EnemyPilotCockpit",
            "VGE_EnemyPilotConsole",
            "VGE_EnemyPilotBridge",
        };

        public static bool Prefix(PlanetTile tile, Action cancelAction, Building_GravEngine gravEngine)
        {
            if (gravEngine == null)
                return true;

            var mapParent = Find.WorldObjects.MapParentAt(tile);
            if (mapParent is not MapParent_WarPlatform warPlatform || !warPlatform.HasMap)
                return true;

            if (IsImmobile(warPlatform.Map))
                return true;

            Messages.Message("VGE2CE_GravshipStillMobile".Translate(), MessageTypeDefOf.RejectInput, false);
            cancelAction?.Invoke();
            return false;
        }

        // The enemy ship is considered immobile — and boarding it is allowed — if ANY of:
        //   • its engine is destroyed
        //   • all pilot controls (console/cockpit/bridge) are destroyed
        //   • all thrusters are destroyed
        //   • all astrofuel storage is depleted
        private static bool IsImmobile(Map map)
        {
            var buildings = map.listerBuildings.allBuildingsNonColonist;

            if (!buildings.Exists(b => !b.Destroyed && b is Building_EnemyGravEngine))
                return true;

            if (!buildings.Exists(b => !b.Destroyed && PilotDefNames.Contains(b.def.defName)))
                return true;

            if (!buildings.Exists(b => !b.Destroyed && b.def.HasModExtension<EnemyThrusterExtension>()))
                return true;

            // Only check fuel if the ship actually uses astrofuel storage.
            // Ships with electric engines have no CompResourceStorage, so the fuel
            // condition does not apply to them.
            var allThings = map.listerThings.AllThings;
            var hasFuelStorage = allThings.Exists(t => t.TryGetComp<CompResourceStorage>() != null);
            if (hasFuelStorage && !allThings.Exists(
                t => t.TryGetComp<CompResourceStorage>() is CompResourceStorage s && s.AmountStored > 0))
                return true;

            return false;
        }
    }
}
