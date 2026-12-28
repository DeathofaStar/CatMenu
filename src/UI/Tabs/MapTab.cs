using System.Collections.Generic;
using CatMenu.Core;
using CatMenu.GameBridge;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;

namespace CatMenu.UI.Tabs
{
    public sealed class MapTab : ICatMenuTab
    {
        public string Id => "map";
        public string Title => "Map";
        public bool IsAiAccent => false;

        private sealed class NodeRowState
        {
            public TextMeshProUGUI Label;
            public MapNodeSnapshot Bound;
        }

        private TextMeshProUGUI _actStatus;
        private VirtualScrollList<MapNodeSnapshot> _nodeList;
        private int _conditionCursor;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var actCard = PastelWidgets.CreateCard("ActSwitchCard", content);
            PastelWidgets.CreateSectionHeader(actCard, "Campaign Act Switcher & Teleport");
            _actStatus = PastelWidgets.CreateLabel(actCard, "", fontSize: 13f, style: FontStyles.Bold);

            var actBtns = PastelWidgets.CreateHorizontalRow("ActBtns", actCard, spacing: 8f);
            for (int act = 1; act <= 3; act++)
            {
                int targetAct = act;
                PastelWidgets.CreateButton(
                    actBtns,
                    $"Jump to Act {targetAct}",
                    () => { ToastBus.Push(CampaignBridge.SwitchAct(targetAct).Message); Refresh(); },
                    palette: PastelNoirTheme.IceAccentButtonColors,
                    minWidth: 124f);
            }
            PastelWidgets.CreateButton(actBtns, "Refresh Map", Refresh, minWidth: 108f);

            var mapCard = PastelWidgets.CreateCard("MapNodesCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(mapCard, "Floor-by-Floor Campaign Map Nodes", iceGradient: true);
            _nodeList = new VirtualScrollList<MapNodeSnapshot>(mapCard, CreateNodeRow, BindNodeRow, minHeight: 280f);

            Refresh();
        }

        public void Refresh()
        {
            if (_actStatus != null)
                _actStatus.text = $"Current Act: {RunContext.CurrentAct} / {RunContext.ActCount} · Floor: {RunContext.CurrentFloor}";

            var flat = new List<MapNodeSnapshot>();
            foreach (var floor in CampaignBridge.CaptureMapFloors())
                flat.AddRange(floor);
            _nodeList?.SetItems(flat);
        }

        private VirtualScrollList<MapNodeSnapshot>.RowHandle CreateNodeRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("MapNodeRow", parent, spacing: 6f, minHeight: 27f);
            var st = new NodeRowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            PastelWidgets.CreateButton(row, "Travel", () =>
            {
                if (st.Bound != null) { ToastBus.Push(CampaignBridge.TravelToNode(st.Bound).Message); Refresh(); }
            }, palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 74f, height: 24f);

            PastelWidgets.CreateButton(row, "Cycle Cond", () =>
            {
                if (st.Bound == null) return;
                var conds = CatalogIndex.AllConditionIds();
                if (conds.Count == 0) return;
                string pick = conds[_conditionCursor++ % conds.Count];
                ToastBus.Push(CampaignBridge.SetNodeCondition(st.Bound, pick).Message);
                Refresh();
            }, minWidth: 92f, height: 24f);

            PastelWidgets.CreateButton(row, "Clear Cond", () =>
            {
                if (st.Bound != null) { ToastBus.Push(CampaignBridge.SetNodeCondition(st.Bound, null).Message); Refresh(); }
            }, minWidth: 86f, height: 24f);

            return new VirtualScrollList<MapNodeSnapshot>.RowHandle { Root = row, State = st };
        }

        private static void BindNodeRow(MapNodeSnapshot item, VirtualScrollList<MapNodeSnapshot>.RowHandle handle)
        {
            var st = (NodeRowState)handle.State;
            st.Bound = item;
            string badge = item.IsCurrent
                ? "<color=#FFB3D9>[HERE]</color> "
                : (item.IsReachableNext ? "<color=#B8F2E6>[NEXT]</color> " : (item.IsVisited ? "<color=#A9A4B8>[DONE]</color> " : ""));
            string cond = string.IsNullOrEmpty(item.ConditionId) ? "" : $" · Cond: <color=#FFD6A5>{CatalogIndex.ConditionNameSafe(item.ConditionId)}</color>";
            st.Label.text = $"{badge}Floor {item.Floor + 1} Col {item.Column + 1} · <b>{item.TypeLabel}</b>{cond}";
        }
    }
}
