using System;
using System.Linq;
using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using TugOfWar.Buildings;
using UnityEngine;

namespace CatMenu.UI.Tabs
{
    public sealed class BuildingsTab : ICatMenuTab
    {
        public string Id => "buildings";
        public string Title => "Buildings";
        public bool IsAiAccent => false;

        private sealed class RowState
        {
            public TextMeshProUGUI Label;
            public CatalogEntry Bound;
        }

        private BuildingDefinition _selectedDef;
        private string _selectedName = "(select an owned building)";
        private string _search = "";

        private TextMeshProUGUI _inspectorTitle;
        private Action _overhaulSync;
        private VirtualScrollList<CatalogEntry> _ownedList;
        private VirtualScrollList<CatalogEntry> _bpList;
        private VirtualScrollList<CatalogEntry> _catalogList;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var ownedCard = PastelWidgets.CreateCard("OwnedBuildings", content);
            PastelWidgets.CreateSectionHeader(ownedCard, "Unlocked Codex Buildings (Select to Edit Blueprints & Overhaul)");
            _ownedList = new VirtualScrollList<CatalogEntry>(ownedCard, CreateOwnedRow, BindRow, minHeight: 135f);

            var bpCard = PastelWidgets.CreateCard("BlueprintInspector", content, sakuraBorder: false);
            _inspectorTitle = PastelWidgets.CreateSectionHeader(bpCard, "Blueprints & Overhaul: " + _selectedName, iceGradient: true);
            _overhaulSync = PastelWidgets.CreateValueControl(
                bpCard, "Overhaul Refit Tier", 0, 10, 1, true,
                () => _selectedDef != null ? CatalogIndex.GetOverhaulTier(_selectedDef) : 0,
                v =>
                {
                    if (_selectedDef != null)
                    {
                        ToastBus.Push(CatalogIndex.SetOverhaulTier(_selectedDef, (long)Math.Round(v)).Message);
                        Refresh();
                    }
                });
            _bpList = new VirtualScrollList<CatalogEntry>(bpCard, CreateBpRow, BindRow, minHeight: 120f);

            var catCard = PastelWidgets.CreateCard("FullBuildingCatalog", content);
            PastelWidgets.CreateSectionHeader(catCard, "Full Building Catalog");
            var sRow = PastelWidgets.CreateHorizontalRow("SearchRow", catCard, spacing: 8f);
            PastelWidgets.CreateInputField(sRow, "Search buildings by name, race, or rarity...", q => { _search = q ?? ""; Refresh(); });
            PastelWidgets.CreateButton(sRow, "Refresh", () => { CatalogIndex.InvalidateRunCaches(); Refresh(); }, minWidth: 86f);
            _catalogList = new VirtualScrollList<CatalogEntry>(catCard, CreateCatRow, BindRow, minHeight: 185f);

            Refresh();
        }

        public void Refresh()
        {
            var owned = CatalogIndex.GetOwnedBuildings();
            if (_selectedDef == null && owned.Count > 0 && owned[0].NativeObject is BuildingDefinition firstDef)
            {
                _selectedDef = firstDef;
                _selectedName = owned[0].Name;
            }
            if (_inspectorTitle != null)
                _inspectorTitle.text = "Blueprints & Overhaul: " + _selectedName;

            _ownedList?.SetItems(owned);
            _overhaulSync?.Invoke();
            _bpList?.SetItems(_selectedDef != null ? CatalogIndex.GetBlueprintCatalog(_selectedDef) : Array.Empty<CatalogEntry>());

            string q = (_search ?? "").Trim();
            var all = CatalogIndex.GetBuildingCatalog();
            var filtered = all.Where(b =>
                (CheatsService.OtherRaces || !b.Foreign) &&
                (q.Length == 0 ||
                 b.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 b.Detail.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            _catalogList?.SetItems(filtered);
        }

        private VirtualScrollList<CatalogEntry>.RowHandle CreateOwnedRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("OwnedBldRow", parent, spacing: 6f, minHeight: 26f);
            var st = new RowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            PastelWidgets.CreateButton(row, "Inspect", () =>
            {
                if (st.Bound?.NativeObject is BuildingDefinition d)
                {
                    _selectedDef = d;
                    _selectedName = st.Bound.Name;
                    Refresh();
                }
            }, palette: PastelNoirTheme.IceAccentButtonColors, minWidth: 74f, height: 24f);
            PastelWidgets.CreateButton(row, "Remove", () =>
            {
                if (st.Bound != null) { ToastBus.Push(CatalogIndex.RemoveBuildingFromCodex(st.Bound).Message); Refresh(); }
            }, palette: PastelNoirTheme.CoralDangerButtonColors, minWidth: 74f, height: 24f);
            return new VirtualScrollList<CatalogEntry>.RowHandle { Root = row, State = st };
        }

        private VirtualScrollList<CatalogEntry>.RowHandle CreateBpRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("BpRow", parent, spacing: 6f, minHeight: 26f);
            var st = new RowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            PastelWidgets.CreateButton(row, "+ Base", () =>
            {
                if (_selectedDef != null && st.Bound != null) { ToastBus.Push(CatalogIndex.ApplyOrRemoveBlueprint(_selectedDef, st.Bound.Id, true, false).Message); Refresh(); }
            }, minWidth: 68f, height: 24f);
            PastelWidgets.CreateButton(row, "+ Tier+", () =>
            {
                if (_selectedDef != null && st.Bound != null) { ToastBus.Push(CatalogIndex.ApplyOrRemoveBlueprint(_selectedDef, st.Bound.Id, true, true).Message); Refresh(); }
            }, palette: PastelNoirTheme.MintSafeButtonColors, minWidth: 72f, height: 24f);
            PastelWidgets.CreateButton(row, "Strip", () =>
            {
                if (_selectedDef != null && st.Bound != null) { ToastBus.Push(CatalogIndex.ApplyOrRemoveBlueprint(_selectedDef, st.Bound.Id, false, false).Message); Refresh(); }
            }, palette: PastelNoirTheme.CoralDangerButtonColors, minWidth: 64f, height: 24f);
            return new VirtualScrollList<CatalogEntry>.RowHandle { Root = row, State = st };
        }

        private VirtualScrollList<CatalogEntry>.RowHandle CreateCatRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("CatBldRow", parent, spacing: 6f, minHeight: 26f);
            var st = new RowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            PastelWidgets.CreateButton(row, "Unlock", () =>
            {
                if (st.Bound != null) { ToastBus.Push(CatalogIndex.AddBuildingToCodex(st.Bound).Message); Refresh(); }
            }, palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 78f, height: 24f);
            return new VirtualScrollList<CatalogEntry>.RowHandle { Root = row, State = st };
        }

        private static void BindRow(CatalogEntry item, VirtualScrollList<CatalogEntry>.RowHandle handle)
        {
            var st = (RowState)handle.State;
            st.Bound = item;
            string sz = item.Footprint.x > 1 || item.Footprint.y > 1 ? $" [{item.Footprint.x}x{item.Footprint.y}]" : "";
            st.Label.text = $"<b>{item.Name}</b>{sz}  <color=#A9A4B8>{item.Detail}</color>";
        }
    }
}
