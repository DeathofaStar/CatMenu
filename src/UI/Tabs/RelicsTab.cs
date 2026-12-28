using System;
using System.Collections.Generic;
using System.Linq;
using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;

namespace CatMenu.UI.Tabs
{
    public sealed class RelicsTab : ICatMenuTab
    {
        public string Id => "relics";
        public string Title => "Relics";
        public bool IsAiAccent => false;

        private sealed class RowState
        {
            public TextMeshProUGUI Label;
            public CatalogEntry Bound;
        }

        private string _search = "";
        private Func<bool> _pickupSync;
        private Func<bool> _otherRacesSync;
        private VirtualScrollList<CatalogEntry> _ownedList;
        private VirtualScrollList<CatalogEntry> _catalogList;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var ownedCard = PastelWidgets.CreateCard("OwnedRelics", content);
            PastelWidgets.CreateSectionHeader(ownedCard, "Active Relics in Current Run");
            _ownedList = new VirtualScrollList<CatalogEntry>(ownedCard, CreateOwnedRow, BindRow, minHeight: 145f);

            var catCard = PastelWidgets.CreateCard("RelicCatalog", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(catCard, "Full Relic Catalog", iceGradient: true);
            _pickupSync = PastelWidgets.CreateToggleRow(
                catCard, "Trigger On-Pickup Relic Effect", "Executes immediate acquisition bonuses when granting a relic.",
                () => CheatsService.RelicPickupEffect, v => CheatsService.RelicPickupEffect = v);
            _otherRacesSync = PastelWidgets.CreateToggleRow(
                catCard, "Show Other Races' Relics", "Enables Mixed Blood automatically when granting foreign-race relics.",
                () => CheatsService.OtherRaces, v => { ToastBus.Push(CheatsService.SetOtherRaces(v)); Refresh(); });

            var sRow = PastelWidgets.CreateHorizontalRow("SearchRow", catCard, spacing: 8f);
            PastelWidgets.CreateInputField(sRow, "Search relics by name, ID, race, or rarity...", q => { _search = q ?? ""; Refresh(); });
            PastelWidgets.CreateButton(sRow, "Refresh", () => { CatalogIndex.InvalidateRunCaches(); Refresh(); }, minWidth: 86f);

            _catalogList = new VirtualScrollList<CatalogEntry>(catCard, CreateCatRow, BindRow, minHeight: 205f);
            Refresh();
        }

        public void Refresh()
        {
            _pickupSync?.Invoke();
            _otherRacesSync?.Invoke();
            _ownedList?.SetItems(CatalogIndex.GetOwnedRelics());

            string q = (_search ?? "").Trim();
            var all = CatalogIndex.GetRelicCatalog(CheatsService.OtherRaces);
            var filtered = all.Where(r =>
                q.Length == 0 ||
                r.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                r.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                r.Detail.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            _catalogList?.SetItems(filtered);
        }

        private VirtualScrollList<CatalogEntry>.RowHandle CreateOwnedRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("OwnedRelicRow", parent, spacing: 6f, minHeight: 26f);
            var st = new RowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            PastelWidgets.CreateButton(row, "Remove", () => { if (st.Bound != null) { ToastBus.Push(CatalogIndex.RemoveRelic(st.Bound).Message); Refresh(); } }, palette: PastelNoirTheme.CoralDangerButtonColors, minWidth: 78f, height: 24f);
            return new VirtualScrollList<CatalogEntry>.RowHandle { Root = row, State = st };
        }

        private VirtualScrollList<CatalogEntry>.RowHandle CreateCatRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("CatRelicRow", parent, spacing: 6f, minHeight: 26f);
            var st = new RowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            PastelWidgets.CreateButton(row, "+ Grant", () => { if (st.Bound != null) { ToastBus.Push(CatalogIndex.AddRelic(st.Bound).Message); Refresh(); } }, palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 82f, height: 24f);
            return new VirtualScrollList<CatalogEntry>.RowHandle { Root = row, State = st };
        }

        private static void BindRow(CatalogEntry item, VirtualScrollList<CatalogEntry>.RowHandle handle)
        {
            var st = (RowState)handle.State;
            st.Bound = item;
            st.Label.text = $"<b>{item.Name}</b>  <color=#A9A4B8>{item.Detail}</color>";
        }
    }
}
