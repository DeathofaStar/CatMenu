using System;
using System.Collections.Generic;
using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;

namespace CatMenu.UI.Tabs
{
    public sealed class CheatsTab : ICatMenuTab
    {
        public string Id => "cheats";
        public string Title => "Cheats";
        public bool IsAiAccent => false;

        private readonly List<Func<bool>> _toggleSyncs = new List<Func<bool>>();
        private Action _beltSync;
        private TextMeshProUGUI _laneModeLabel;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var godCard = PastelWidgets.CreateCard("GodCard", content);
            PastelWidgets.CreateSectionHeader(godCard, "God Mode & Damage / Cost Shields");
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                godCard, "Master God Mode", "Enables all 5 protection, free-build, free-shop, and free-travel switches.",
                () => CheatsService.GodMode, v => { CheatsService.GodMode = v; ToastBus.Push("God Mode " + (v ? "ON" : "OFF")); }));
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                godCard, "No Building & Stronghold Damage", "Player keep and yard buildings never lose HP.",
                () => CheatsService.NoBuildingDamage, v => CheatsService.NoBuildingDamage = v));
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                godCard, "No Friendly Unit Damage", "Player lane units take zero combat damage.",
                () => CheatsService.NoUnitDamage, v => CheatsService.NoUnitDamage = v));
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                godCard, "Free Building Placement", "Place Codex buildings in combat with zero supply cost.",
                () => CheatsService.FreeBuild, v => CheatsService.FreeBuild = v));
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                godCard, "Free Bazaar Purchases (99,999 Shadow Purse)", "Invariant #8 safe: preserves real gold in shadow purse without zeroing item prices.",
                () => CheatsService.FreeShopBuy, v => CheatsService.FreeShopBuy = v));
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                godCard, "Travel Anywhere on Campaign Map", "Jump to any map node regardless of connected paths.",
                () => CheatsService.TravelAnywhere, v => CheatsService.TravelAnywhere = v));

            var ecoCard = PastelWidgets.CreateCard("EconomyCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(ecoCard, "Economy, Cross-Race Accords & Codex View", iceGradient: true);
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                ecoCard, "Everything Free (Gold)", "Activates the 99,999 shadow gold wallet across Bazaar & Workshop.",
                () => CheatsService.FreeEverything, v => CheatsService.FreeEverything = v));
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                ecoCard, "Free Play (Cards & Buildings)", "Locks fight supply so cards and buildings cost nothing.",
                () => CheatsService.FreePlay, v => CheatsService.FreePlay = v));
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                ecoCard, "Other Races & Mixed Blood", "Lists all races' cards/relics/buildings and enables cross-race Partner Accords.",
                () => CheatsService.OtherRaces, v => ToastBus.Push(CheatsService.SetOtherRaces(v))));
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                ecoCard, "Co-Op Partner Synergies", "Allows cross-race buildings to form Accord links solo.",
                () => CheatsService.CoopSynergies, v => ToastBus.Push(CheatsService.SetCoopSynergies(v))));
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                ecoCard, "Show All Codex Items (View-Only)", "Reveals locked Codex entries safely without mutating MetaProgress or Steam stats.",
                () => CheatsService.ShowAllCodex, v => ToastBus.Push(CheatsService.SetShowAllCodex(v))));

            _beltSync = PastelWidgets.CreateValueControl(
                content,
                "Belt & Draw Timer Speed Multiplier",
                0.1,
                5.0,
                0.1,
                integerMode: false,
                () => CheatsService.BeltSpeed,
                v => ToastBus.Push(CheatsService.SetBeltSpeed(v)),
                onReset: () => ToastBus.Push(CheatsService.ResetBeltSpeed()));

            var apCard = PastelWidgets.CreateCard("AutoplayCard", content);
            PastelWidgets.CreateSectionHeader(apCard, "Quick Card Autoplay");
            _toggleSyncs.Add(PastelWidgets.CreateToggleRow(
                apCard, "Quick Belt Card Autoplay", "Automatically plays non-curse untargeted & lane cards as supply allows.",
                () => CheatsService.Autoplay, v => CheatsService.Autoplay = v));

            var laneRow = PastelWidgets.CreateHorizontalRow("LaneModeRow", apCard, spacing: 8f);
            _laneModeLabel = PastelWidgets.CreateLabel(laneRow, "", fontSize: 12.5f, color: PastelNoirTheme.MutedLilacSubtext);
            PastelWidgets.CreateButton(
                laneRow,
                "Cycle Lane Target",
                () =>
                {
                    CheatsService.SetAutoplayLaneMode((CheatsService.AutoplayLaneMode + 1) % 3);
                    Refresh();
                },
                minWidth: 136f);

            Refresh();
        }

        public void Refresh()
        {
            for (int i = 0; i < _toggleSyncs.Count; i++) _toggleSyncs[i]();
            _beltSync?.Invoke();
            if (_laneModeLabel != null)
                _laneModeLabel.text = "Target Lane: " + CheatsService.LaneModeLabels[CheatsService.AutoplayLaneMode];
        }
    }
}
