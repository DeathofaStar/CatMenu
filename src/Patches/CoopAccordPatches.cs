using System;
using CatMenu.Features;
using CatMenu.GameBridge;
using TugOfWar.Buildings.Accords;
using TugOfWar.Core;
using TugOfWar.Run;
using TugOfWar.UI.Accords;

namespace CatMenu.Patches
{
    /// <summary>
    /// Single-player cross-race Partner Accord unlocking and foreign-race card preservation on save reload.
    /// Automatically disabled while inside a real online Co-op lobby.
    /// </summary>
    public static class CoopAccordPatches
    {
        public static void Register()
        {
            var me = typeof(CoopAccordPatches);

            PatchRegistry.PatchMethod("Cross-Race", "Preserve foreign race cards on load", typeof(RunSave), "IsForeignRaceCard",
                postfix: PatchRegistry.ResolveHandler(me, nameof(NotForeign_Postfix)));

            foreach (string m in new[] { "get_PartnerAccordsOpen", "MixedSeatFits", "PartnerSeatsFit", "SeatsJoin" })
                PatchRegistry.PatchMethod("Cross-Race", "Unlock Partner Accords in solo", typeof(AccordBoard), m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(CoopSynergyTrue_Postfix)), optional: true);

            foreach (string m in new[] { "Mixed", "get_AnyMixed" })
                PatchRegistry.PatchMethod("Cross-Race", "Treat solo seat as mixed", typeof(AccordSeats), m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(CoopSynergyTrue_Postfix)), optional: true);

            PatchRegistry.PatchMethod("Cross-Race", "PartnerAccordTeam.HasPartner UI", typeof(PartnerAccordTeam), "get_HasPartner",
                postfix: PatchRegistry.ResolveHandler(me, nameof(CoopUiTrue_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Cross-Race", "PartnerAccordView.Available UI", typeof(PartnerAccordView), "get_Available",
                postfix: PatchRegistry.ResolveHandler(me, nameof(CoopUiTrue_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Cross-Race", "PartnerAccordView.CatalogAvailable UI", typeof(PartnerAccordView), "get_CatalogAvailable",
                postfix: PatchRegistry.ResolveHandler(me, nameof(CoopUiTrue_Postfix)), optional: true);
            PatchRegistry.PatchMethod("Cross-Race", "PartnerAccordTeam.IsPartnerRace", typeof(PartnerAccordTeam), "IsPartnerRace",
                postfix: PatchRegistry.ResolveHandler(me, nameof(PartnerRace_Postfix)), optional: true);

            foreach (string m in new[] { "PartnerOwns", "PartnerStands" })
                PatchRegistry.PatchMethod("Cross-Race", "PartnerAccordTeam building ownership", typeof(PartnerAccordTeam), m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(PartnerOwns_Postfix)), optional: true);

            foreach (string m in new[] { "SeatOfRace", "SeatFightingAs" })
                PatchRegistry.PatchMethod("Cross-Race", "AccordSeats local fallback", typeof(AccordSeats), m,
                    postfix: PatchRegistry.ResolveHandler(me, nameof(PartnerSeat_Postfix)), optional: true);
        }

        private static bool SoloSynergyOn => !CoopSyncService.InCoop && CheatsService.CoopSynergies;
        private static bool SoloSynergyUiOn => SoloSynergyOn && CheatsService.CoopUi;

        private static void NotForeign_Postfix(ref bool __result)
        {
            if (!CoopSyncService.InCoop) __result = false;
        }

        private static void CoopSynergyTrue_Postfix(ref bool __result)
        {
            if (SoloSynergyOn) __result = true;
        }

        private static void CoopUiTrue_Postfix(ref bool __result)
        {
            if (SoloSynergyUiOn) __result = true;
        }

        private static void PartnerRace_Postfix(ref bool __result, string race)
        {
            if (!SoloSynergyUiOn || __result || string.IsNullOrEmpty(race)) return;
            try { __result = !string.Equals(race, PartnerAccordTeam.LocalRace, StringComparison.OrdinalIgnoreCase); }
            catch { }
        }

        private static void PartnerOwns_Postfix(ref bool __result, string catalogId)
        {
            if (SoloSynergyUiOn && !__result && CatalogIndex.OwnsBuildingById(catalogId))
                __result = true;
        }

        private static void PartnerSeat_Postfix(ref int __result)
        {
            if (SoloSynergyUiOn && __result < 0)
                __result = PlayerSeat.Local;
        }
    }
}
