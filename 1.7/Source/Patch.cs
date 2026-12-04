using System;
using System.Collections.Generic;
using System.Reflection;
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

            // Patch 1: block travel to mobile enemy gravship
            var checkConfirmSettle = AccessTools.Method(typeof(SettlementProximityGoodwillUtility), "CheckConfirmSettle");
            if (checkConfirmSettle == null)
            {
                Log.Warning("[VGE2GravshipCombatExpanded] Could not find SettlementProximityGoodwillUtility.CheckConfirmSettle — travel-block patch not applied.");
            }
            else
            {
                harmony.Patch(checkConfirmSettle,
                    prefix: new HarmonyMethod(typeof(Patch_BlockMobileEnemyGravship), nameof(Patch_BlockMobileEnemyGravship.Prefix)));
            }

            // Patch 2: suppress the pre-captured texture draw on warplatform maps entirely
            var drawAt = AccessTools.Method(typeof(LandingStructureBase), "DrawAt");
            if (drawAt == null)
            {
                Log.Warning("[VGE2GravshipCombatExpanded] Could not find LandingStructureBase.DrawAt — draw-suppress patch not applied.");
            }
            else
            {
                harmony.Patch(drawAt,
                    prefix: new HarmonyMethod(typeof(Patch_FogEnemyGravshipInterior), nameof(Patch_FogEnemyGravshipInterior.DrawAtPrefix)));
            }

            // Patch 4: skip the approach animation so Impact() fires on the next tick
            var spawnSetup = AccessTools.Method(typeof(LandingStructureBase), "SpawnSetup");
            if (spawnSetup == null)
            {
                Log.Warning("[VGE2GravshipCombatExpanded] Could not find LandingStructureBase.SpawnSetup — animation-skip patch not applied.");
            }
            else
            {
                harmony.Patch(spawnSetup,
                    postfix: new HarmonyMethod(typeof(Patch_FogEnemyGravshipInterior), nameof(Patch_FogEnemyGravshipInterior.SpawnSetupPostfix)));
            }

            // Patch 4: fog enemy gravship interior after Impact() generates the ship
            var impact = AccessTools.Method(typeof(LandingStructure_StructureSet), "Impact");
            if (impact == null)
            {
                Log.Warning("[VGE2GravshipCombatExpanded] Could not find LandingStructure_StructureSet.Impact — fog patch not applied.");
            }
            else
            {
                harmony.Patch(impact,
                    prefix:  new HarmonyMethod(typeof(Patch_FogEnemyGravshipInterior), nameof(Patch_FogEnemyGravshipInterior.ImpactPrefix)),
                    postfix: new HarmonyMethod(typeof(Patch_FogEnemyGravshipInterior), nameof(Patch_FogEnemyGravshipInterior.ImpactPostfix)));
            }

            // Patch 5: reveal a room when its roof is removed
            var setRoof = AccessTools.Method(typeof(RoofGrid), "SetRoof");
            if (setRoof == null)
            {
                Log.Warning("[VGE2GravshipCombatExpanded] Could not find RoofGrid.SetRoof — roof-reveal patch not applied.");
            }
            else
            {
                harmony.Patch(setRoof,
                    postfix: new HarmonyMethod(typeof(Patch_FogEnemyGravshipInterior), nameof(Patch_FogEnemyGravshipInterior.SetRoofPostfix)));
            }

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

    // Fog the interior of an enemy gravship when it impacts (spawns its content), then
    // reveal each room as its roof is destroyed.
    public static class Patch_FogEnemyGravshipInterior
    {
        // SetAllFogged() is internal — access it once via reflection.
        private static readonly MethodInfo _setAllFogged =
            AccessTools.Method(typeof(FogGrid), "SetAllFogged")
            ?? throw new Exception("[VGE2GravshipCombatExpanded] FogGrid.SetAllFogged not found.");

        // RoofGrid.map is private — cache the FieldInfo for the postfix.
        private static readonly FieldInfo _roofGridMap =
            AccessTools.Field(typeof(RoofGrid), "map")
            ?? throw new Exception("[VGE2GravshipCombatExpanded] RoofGrid.map not found.");

        // Map captured in the prefix, consumed in the postfix.
        private static Map? _pendingRefogMap;

        // ── Patch 2: suppress draw on warplatform maps ──────────────────────────

        // Skip rendering the pre-captured ship texture entirely while on a
        // warplatform map. The ship will simply not be visible during approach.
        public static bool DrawAtPrefix(LandingStructureBase __instance)
        {
            return __instance.Map?.Parent is not MapParent_WarPlatform;
        }

        // ── Patch 4: skip approach animation ────────────────────────────────────

        // Set ticksToImpact = 1 so the ship impacts on the very next tick,
        // giving the interior texture no time to be visible.
        public static void SpawnSetupPostfix(LandingStructureBase __instance, bool respawningAfterLoad)
        {
            if (respawningAfterLoad) return;
            if (__instance.Map?.Parent is not MapParent_WarPlatform) return;
            __instance.ticksToImpact = 1;
        }

        // ── Patch 5 & 6 helpers ─────────────────────────────────────────────────

        // Capture the map BEFORE Impact() runs and destroys the structure.
        public static void ImpactPrefix(Thing __instance)
        {
            Map? map = __instance.Map;
            _pendingRefogMap = (map?.Parent is MapParent_WarPlatform) ? map : null;
        }

        // After Impact() has placed buildings, unfogged everything, and self-destructed,
        // re-fog the entire map and then flood-unfog from an exterior space cell so only
        // the interior (behind hull walls) stays hidden.
        public static void ImpactPostfix()
        {
            if (_pendingRefogMap is not Map map)
                return;
            _pendingRefogMap = null;

            // Fog every cell on the map.
            _setAllFogged.Invoke(map.fogGrid, null);

            // Mark all fog-of-war mesh sections dirty so the view updates.
            foreach (IntVec3 c in map.AllCells)
                map.mapDrawer.MapMeshDirty(c, MapMeshFlagDefOf.FogOfWar);

            // Flood-unfog from the map corner (always exterior space on a gravship map).
            // The hull walls block the flood fill, leaving ship interiors fogged.
            FloodFillerFog.FloodUnfog(IntVec3.Zero, map);
        }

        // ── Patch 5 helper ──────────────────────────────────────────────────────

        // When a roof cell is removed on a warplatform map, flood-unfog from that cell
        // so the now-open area (and any connected room accessible through the breach)
        // becomes visible.
        public static void SetRoofPostfix(RoofGrid __instance, IntVec3 c, RoofDef def)
        {
            // We only care about roof removal (def == null).
            if (def != null)
                return;

            var map = _roofGridMap.GetValue(__instance) as Map;
            if (map?.Parent is not MapParent_WarPlatform)
                return;

            // Only unfog if the cell is currently fogged; avoids redundant flood fills
            // during initial structure generation (before our ImpactPostfix has run).
            if (map.fogGrid.IsFogged(c))
                FloodFillerFog.FloodUnfog(c, map);
        }
    }
}
