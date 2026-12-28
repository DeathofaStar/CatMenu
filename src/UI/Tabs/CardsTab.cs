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
    public sealed class CardsTab : ICatMenuTab
    {
        public string Id => "cards";
        public string Title => "Cards";
        public bool IsAiAccent => false;

        private sealed class DeckRowState
        {
            public TextMeshProUGUI Label;
            public CatalogEntry Bound;
        }

        private sealed class CatRowState
        {
            public TextMeshProUGUI Label;
            public CatalogEntry Bound;
        }

        private string _search = "";
        private Func<bool> _otherRacesSync;
        private VirtualScrollList<CatalogEntry> _deckList;
        private VirtualScrollList<CatalogEntry> _catalogList;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var deckCard = PastelWidgets.CreateCard("DeckCard", content);
            PastelWidgets.CreateSectionHeader(deckCard, "Current Run Deck (Upgrade / Revert / Remove)");
            _deckList = new VirtualScrollList<CatalogEntry>(deckCard, CreateDeckRow, BindDeckRow, minHeight: 165f);

            var catCard = PastelWidgets.CreateCard("CatalogCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(catCard, "Full Card Catalog", iceGradient: true);
            _otherRacesSync = PastelWidgets.CreateToggleRow(
                catCard, "Show Other Races' Cards", "Automatically enables Mixed Blood when adding foreign-race cards.",
                () => CheatsService.OtherRaces, v => { ToastBus.Push(CheatsService.SetOtherRaces(v)); Refresh(); });

            var searchRow = PastelWidgets.CreateHorizontalRow("SearchRow", catCard, spacing: 8f);
            PastelWidgets.CreateInputField(searchRow, "Filter cards by name, ID, race, or rarity...", q => { _search = q ?? ""; Refresh(); });
            PastelWidgets.CreateButton(searchRow, "Refresh", () => { CatalogIndex.InvalidateRunCaches(); Refresh(); }, minWidth: 86f);

            _catalogList = new VirtualScrollList<CatalogEntry>(catCard, CreateCatRow, BindCatRow, minHeight: 210f);
            Refresh();
        }

        public void Refresh()
        {
            _otherRacesSync?.Invoke();
            _deckList?.SetItems(CatalogIndex.GetDeckCards());

            var all = CatalogIndex.GetCardCatalog();
            string q = (_search ?? "").Trim();
            var filtered = all.Where(c =>
                (CheatsService.OtherRaces || !c.Foreign) &&
                (q.Length == 0 ||
                 c.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 c.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 c.Detail.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            _catalogList?.SetItems(filtered);
        }

        private VirtualScrollList<CatalogEntry>.RowHandle CreateDeckRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("DeckRow", parent, spacing: 6f, minHeight: 26f);
            var st = new DeckRowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            PastelWidgets.CreateButton(row, "Upgrade", () => { if (st.Bound != null) { ToastBus.Push(CatalogIndex.UpgradeDeckCard(st.Bound).Message); Refresh(); } }, palette: PastelNoirTheme.MintSafeButtonColors, minWidth: 74f, height: 24f);
            PastelWidgets.CreateButton(row, "Base", () => { if (st.Bound != null) { ToastBus.Push(CatalogIndex.DowngradeDeckCard(st.Bound).Message); Refresh(); } }, minWidth: 58f, height: 24f);
            PastelWidgets.CreateButton(row, "Remove", () => { if (st.Bound != null) { ToastBus.Push(CatalogIndex.RemoveDeckCard(st.Bound).Message); Refresh(); } }, palette: PastelNoirTheme.CoralDangerButtonColors, minWidth: 72f, height: 24f);
            return new VirtualScrollList<CatalogEntry>.RowHandle { Root = row, State = st };
        }

        private static void BindDeckRow(CatalogEntry item, VirtualScrollList<CatalogEntry>.RowHandle handle)
        {
            var st = (DeckRowState)handle.State;
            st.Bound = item;
            string up = item.Upgraded ? " <color=#B8F2E6>(+)</color>" : "";
            st.Label.text = $"<b>{item.Name}</b>{up}  <color=#A9A4B8>{item.Detail}</color>";
        }

        private VirtualScrollList<CatalogEntry>.RowHandle CreateCatRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("CatCardRow", parent, spacing: 6f, minHeight: 26f);
            var st = new CatRowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            PastelWidgets.CreateButton(row, "+ Base", () => { if (st.Bound != null) { ToastBus.Push(CatalogIndex.AddCardToDeck(st.Bound.Id, false).Message); Refresh(); } }, minWidth: 68f, height: 24f);
            PastelWidgets.CreateButton(row, "+ Upgraded", () => { if (st.Bound != null) { ToastBus.Push(CatalogIndex.AddCardToDeck(st.Bound.Id, true).Message); Refresh(); } }, palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 88f, height: 24f);
            return new VirtualScrollList<CatalogEntry>.RowHandle { Root = row, State = st };
        }

        private static void BindCatRow(CatalogEntry item, VirtualScrollList<CatalogEntry>.RowHandle handle)
        {
            var st = (CatRowState)handle.State;
            st.Bound = item;
            st.Label.text = $"<b>{item.Name}</b>  <color=#A9A4B8>{item.Detail}</color>";
        }
    }
}
