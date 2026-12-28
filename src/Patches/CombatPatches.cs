using System;
using System.Linq;
using System.Reflection;
using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using TugOfWar.Battle;
using TugOfWar.Buildings;
using TugOfWar.Cards;
using TugOfWar.UI;
using TugOfWar.Units;

namespace CatMenu.Patches
{
    /// <summary>
    /// Combat Harmony hooks: God Mode damage shield, Free Play/Build cost zeroes &amp; placement supply refund,
    /// deterministic Belt &amp; Seat DrawTimer delta scaling, overhaul uplift multipliers, and WallButtonUI cost hooks.
    /// Enforces Invariant #3: routes wall cost pricing exclusively through WallButtonUI.{CheapestWallPrice,CheapestWallCost}.
    /// </summary>
    public static class CombatPatches
    {
        private static PropertyInfo _unitTeamProp;
        private static bool _unitTeamResolved;

        public static void Register()
        {
            var me = typeof(CombatPatches);

            // God Mode damage protection
            PatchRegistry.PatchMethod("God Mode", "Buildings take no damage", typeof(BuildingInstance), "ApplyDamage",
                prefix: PatchRegistry.ResolveHandler(me, nameof(BuildingDamage_Prefix)));
            PatchRegistry.PatchMethod("God Mode", "Units take no damage", typeof(UnitInstance), "ApplyDamage",
                prefix: PatchRegistry.ResolveHandler(me, nameof(UnitDamage_Prefix)));
            PatchRegistry.PatchMethod("God Mode", "Player Stronghold takes no damage", typeof(Stronghold), "ApplyDamage",
                prefix: PatchRegistry.ResolveHandler(me, nameof(StrongholdDamage_Prefix)));

            // Free Play spell costs
            foreach (string m in new[] { "SpellCostOf", "ListedSpellCostOf", "DiscountedSpellCostOf" })
                PatchRegistry.PatchMethod("Free Play", "Card spell cost = 0", typeof(CardCost), m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(SpellZero_Postfix)));
            PatchRegistry.PatchMethod("Free Play", "Cards always affordable", typeof(CardCost), "IsSpellAffordable",
                postfix: PatchRegistry.ResolveHandler(me, nameof(SpellTrue_Postfix)));
            PatchRegistry.PatchMethod("Free Play", "Zero spell payment (<3 args)", typeof(CardCost), "TryPaySpellCost",
                prefix: PatchRegistry.ResolveHandler(me, nameof(SpellPay_Prefix)),
                filter: m => m.GetParameters().Length < 3);
            PatchRegistry.PatchMethod("Free Play", "Zero spell payment (pool overload)", typeof(CardCost), "TryPaySpellCost",
                prefix: PatchRegistry.ResolveHandler(me, nameof(SpellPayPool_Prefix)),
                filter: m => m.GetParameters().Length == 3, optional: true);

            // Free Build building costs
            foreach (string m in new[] { "EffectiveBuildingCost", "EffectiveBuildingCostOnceLanded", "BuildingCostWith", "WorldseedPriceAtTile", "CheapestWorldseedPrice" })
                PatchRegistry.PatchMethod("Free Build", "Building cost = 0", typeof(BattleController), m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(BuildZero_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Free Build", "Refund codex placement supply", typeof(BattleController), "TryPlaceFromCodex",
                prefix: PatchRegistry.ResolveHandler(me, nameof(PlaceCodex_Prefix)),
                postfix: PatchRegistry.ResolveHandler(me, nameof(PlaceCodex_Postfix)));
            PatchRegistry.PatchMethod("Free Build", "Building card cost = 0", typeof(CardCost), "BuildResourceCostOf",
                postfix: PatchRegistry.ResolveHandler(me, nameof(BuildZero_Postfix)));
            PatchRegistry.PatchMethod("Free Build", "Building card affordable", typeof(CardCost), "IsBuildAffordable",
                postfix: PatchRegistry.ResolveHandler(me, nameof(BuildTrue_Postfix)));

            // Deterministic Belt + Seat DrawTimer speed scaling
            PatchRegistry.PatchMethod("Belt Speed", "Deterministic belt & draw delta scaling", typeof(DeckState), "Tick",
                prefix: PatchRegistry.ResolveHandler(me, nameof(DeckTick_Prefix)));

            // Safe WallButtonUI pricing hooks (Invariant #3)
            foreach (string m in new[] { "CheapestWallPrice", "CheapestWallCost" })
                PatchRegistry.PatchMethod("Walls", "WallButtonUI random-cost & free-build pricing", typeof(WallButtonUI), m,
                    prefix: PatchRegistry.ResolveHandler(me, nameof(WallPrice_Prefix)),
                    postfix: PatchRegistry.ResolveHandler(me, nameof(WallPrice_Postfix)), optional: true);

            // Modded overhaul tiers > 1
            PatchRegistry.PatchMethod("Overhaul", "Overhaul tier multiplier", typeof(BuildingInstance), "TryApplyRefit",
                prefix: PatchRegistry.ResolveHandler(me, nameof(Refit_Prefix)),
                postfix: PatchRegistry.ResolveHandler(me, nameof(Refit_Postfix)));
        }

        private static bool BuildingDamage_Prefix(BuildingInstance __instance, ref float __result)
        {
            if (!CheatsService.NoBuildingDamage || CoopSyncService.InCoop) return true;
            try
            {
                if (RunContext.IsPlayerTeam(__instance._team)) { __result = 0f; return false; }
            }
            catch { }
            return true;
        }

        private static bool StrongholdDamage_Prefix(Stronghold __instance, ref float __result)
        {
            if (!CheatsService.NoBuildingDamage || CoopSyncService.InCoop) return true;
            try
            {
                var bc = RunContext.Fight;
                if (bc == null) return true;
                var enemy = bc.EnemyStronghold;
                if (enemy != null && enemy.Pointer == __instance.Pointer) return true;
                __result = 0f;
                return false;
            }
            catch { return true; }
        }

        private static bool UnitDamage_Prefix(UnitInstance __instance, ref float __result)
        {
            if (!CheatsService.NoUnitDamage || CoopSyncService.InCoop) return true;
            try
            {
                if (!_unitTeamResolved)
                {
                    _unitTeamResolved = true;
                    var props = typeof(UnitInstance).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                        .Where(p => p.PropertyType == typeof(TugOfWar.Core.Team) && p.GetIndexParameters().Length == 0).ToList();
                    _unitTeamProp = props.FirstOrDefault(p => p.Name == "_team") ?? props.FirstOrDefault(p => p.Name == "Team") ?? props.FirstOrDefault();
                }
                if (_unitTeamProp != null && RunContext.IsPlayerTeam(_unitTeamProp.GetValue(__instance)))
                {
                    __result = 0f;
                    return false;
                }
            }
            catch { }
            return true;
        }

        private static void SpellZero_Postfix(ref int __result) { if (CheatsService.SpellFree) __result = 0; }
        private static void SpellTrue_Postfix(ref bool __result) { if (CheatsService.SpellFree) __result = true; }

        private static bool SpellPay_Prefix(ref bool __result)
        {
            if (!CheatsService.SpellFree) return true;
            __result = true;
            return false;
        }

        private static bool SpellPayPool_Prefix(ref bool __result, ref int paidFromPool)
        {
            if (!CheatsService.SpellFree) return true;
            __result = true;
            paidFromPool = 0;
            return false;
        }

        private static void BuildZero_Postfix(ref float __result) { if (CheatsService.BuildFree) __result = 0f; }
        private static void BuildTrue_Postfix(ref bool __result) { if (CheatsService.BuildFree) __result = true; }

        private static void PlaceCodex_Prefix(BattleController __instance, out float __state)
        {
            __state = float.NaN;
            if (!CheatsService.BuildFree) return;
            try { var p = __instance?.PlayerResource; if (p != null) __state = p.Amount; } catch { }
        }

        private static void PlaceCodex_Postfix(BattleController __instance, float __state)
        {
            if (float.IsNaN(__state)) return;
            try { var p = __instance?.PlayerResource; if (p != null && p.Amount < __state) p._amount = __state; } catch { }
        }

        /// <summary>
        /// Deterministic delta scaling for both DeckState belt advance and per-seat DrawTimer countdown
        /// (replaces legacy frame-direction voting).
        /// </summary>
        private static void DeckTick_Prefix(ref float dt)
        {
            if (CoopSyncService.InCoop) return;
            float mult = CheatsService.BeltSpeed;
            if (mult <= 0f || Math.Abs(mult - 1f) <= 0.001f) return;
            float baseDt = dt;
            dt = baseDt * mult;

            try
            {
                var rows = RunContext.Fight?._seatRows;
                if (rows == null) return;
                float extraDelta = baseDt * (mult - 1f);
                for (int i = 0; i < rows.Length; i++)
                {
                    var seat = rows[i];
                    if (seat == null) continue;
                    float cur = seat.DrawTimer;
                    if (cur > 0f)
                        seat.DrawTimer = Math.Max(0f, cur - extraDelta);
                }
            }
            catch { }
        }

        private static void WallPrice_Prefix() => ModesService.EnterCostGetter();

        private static void WallPrice_Postfix(ref int __result)
        {
            ModesService.ExitCostGetterInt(ref __result);
            if (CheatsService.BuildFree) __result = 0;
        }

        private static void Refit_Prefix(BuildingInstance __instance, out float __state)
        {
            __state = float.NaN;
            try
            {
                var def = __instance?._def;
                if (def == null) return;
                int tier = CatalogIndex.GetLiveOverhaulTier(def.CatalogId);
                if (tier > 1)
                {
                    __state = BuildingInstance.OverhaulUplift;
                    BuildingInstance.OverhaulUplift = __state * tier;
                }
            }
            catch { }
        }

        private static void Refit_Postfix(float __state)
        {
            if (float.IsNaN(__state)) return;
            try { BuildingInstance.OverhaulUplift = __state; } catch { }
        }
    }
}
