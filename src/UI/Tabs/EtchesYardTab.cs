using System.Collections.Generic;
using CatMenu.Core;
using CatMenu.GameBridge;
using CatMenu.UI.Graphics;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using TugOfWar.Buildings;
using UnityEngine;
using UnityEngine.UI;

namespace CatMenu.UI.Tabs
{
    /// <summary>
    /// Interactive 12x6 Yard Matrix visualizing Stronghold, Open Yard, Permanent +15% Haste column,
    /// Active Accord Partners, Rubble, and Placed/Etched Buildings with click-to-etch &amp; refund-remove.
    /// </summary>
    public sealed class EtchesYardTab : ICatMenuTab
    {
        public string Id => "etches_yard";
        public string Title => "Etches & Yard";
        public bool IsAiAccent => false;

        private sealed class EtchRowState
        {
            public TextMeshProUGUI Label;
            public EtchEntry Bound;
        }

        private BuildingDefinition _selectedBrush;
        private TextMeshProUGUI _brushLabel;
        private readonly RoundedGlassGraphic[,] _cellBgs = new RoundedGlassGraphic[12, 6];
        private readonly TextMeshProUGUI[,] _cellLabels = new TextMeshProUGUI[12, 6];
        private VirtualScrollList<EtchEntry> _etchList;
        private RectTransform _brushBar;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var matrixCard = PastelWidgets.CreateCard("YardMatrixCard", content);
            PastelWidgets.CreateSectionHeader(matrixCard, "Interactive 12x6 Yard Matrix (Haste Col + Accord Synergy Map)");
            _brushLabel = PastelWidgets.CreateLabel(matrixCard, "Selected Etch Brush: (pick an owned building below)", fontSize: 12.5f, color: PastelNoirTheme.SakuraLight);

            _brushBar = PastelWidgets.CreateHorizontalRow("BrushBar", matrixCard, spacing: 6f, minHeight: 28f);

            var gridRt = PastelWidgets.CreateRect("YardGrid12x6", matrixCard);
            var grid = gridRt.gameObject.AddComponent<GridLayoutGroup>();
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 12;
            grid.cellSize = new Vector2(58f, 34f);
            grid.spacing = new Vector2(4f, 4f);
            var gridLe = gridRt.gameObject.AddComponent<LayoutElement>();
            gridLe.minHeight = 6 * 38f;

            for (int y = 5; y >= 0; y--)
            {
                for (int x = 0; x < 12; x++)
                {
                    int cx = x, cy = y;
                    var (btn, lbl, bg) = PastelWidgets.CreateButton(
                        gridRt,
                        $"{cx},{cy}",
                        () => OnTileClicked(cx, cy),
                        minWidth: 56f,
                        height: 32f,
                        fontSize: 10.5f);
                    _cellBgs[cx, cy] = bg;
                    _cellLabels[cx, cy] = lbl;
                }
            }

            PastelWidgets.CreateLabel(
                matrixCard,
                "<color=#A8D8FF>[H]</color> Permanent +15% Haste Column · <color=#B8F2E6>[A]</color> Active Accord Link · <color=#FFB3D9>[KEEP]</color> Stronghold",
                fontSize: 11.5f,
                color: PastelNoirTheme.MutedLilacSubtext);

            var listCard = PastelWidgets.CreateCard("EtchListCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(listCard, "Active Workshop Etched Buildings", iceGradient: true);
            _etchList = new VirtualScrollList<EtchEntry>(listCard, CreateEtchRow, BindEtchRow, minHeight: 145f);

            Refresh();
        }

        public void Refresh()
        {
            // Populate quick building brush buttons from owned Codex buildings
            if (_brushBar != null)
            {
                for (int i = _brushBar.childCount - 1; i >= 0; i--)
                    UnityEngine.Object.Destroy(_brushBar.GetChild(i).gameObject);

                var owned = CatalogIndex.GetOwnedBuildings();
                for (int i = 0; i < System.Math.Min(6, owned.Count); i++)
                {
                    var item = owned[i];
                    if (!(item.NativeObject is BuildingDefinition def)) continue;
                    if (_selectedBrush == null) _selectedBrush = def;
                    PastelWidgets.CreateButton(
                        _brushBar,
                        item.Name,
                        () => { _selectedBrush = def; Refresh(); },
                        palette: CatalogIndex.SameBuilding(_selectedBrush, def)
                            ? PastelNoirTheme.SakuraAccentButtonColors
                            : PastelNoirTheme.PrimaryButtonColors,
                        minWidth: 110f,
                        height: 25f,
                        fontSize: 11.5f);
                }
            }

            if (_brushLabel != null)
            {
                _brushLabel.text = _selectedBrush != null
                    ? $"Selected Etch Brush: {CatalogIndex.BuildingName(_selectedBrush)} ({CampaignBridge.GetEtchPrice(_selectedBrush)}g) — click any open yard tile to place or etch!"
                    : "Selected Etch Brush: none (start a run to load Codex buildings)";
            }

            var yard = BattleBridge.CaptureYardSnapshot();
            for (int x = 0; x < 12; x++)
            {
                for (int y = 0; y < 6; y++)
                {
                    var bg = _cellBgs[x, y];
                    var lbl = _cellLabels[x, y];
                    if (bg == null || lbl == null) continue;

                    if (yard.TileKind == null || x >= yard.Width || y >= yard.Height)
                    {
                        bg.Configure(PastelNoirTheme.SubtleWell, PastelNoirTheme.IceHairline, 5f);
                        lbl.text = $"{x},{y}";
                        lbl.color = PastelNoirTheme.MutedLilacSubtext;
                        continue;
                    }

                    int kind = yard.TileKind[x, y];
                    bool haste = yard.PermanentHasteColumn != null && yard.PermanentHasteColumn[x, y];
                    bool accord = yard.AccordActive != null && yard.AccordActive[x, y];

                    if (kind == 2)
                    {
                        bg.Configure(PastelNoirTheme.ParseHex("#2C1D2EFA"), PastelNoirTheme.SakuraHairline, 5f);
                        lbl.text = "KEEP";
                        lbl.color = PastelNoirTheme.SakuraPink;
                    }
                    else if (kind == 3)
                    {
                        bg.Configure(
                            accord ? PastelNoirTheme.ParseHex("#173330FA") : PastelNoirTheme.ParseHex("#1E283BFA"),
                            accord ? PastelNoirTheme.MintHairline : PastelNoirTheme.IceHairline,
                            5f);
                        string shortName = (yard.OccupantName[x, y] ?? "BLD");
                        if (shortName.Length > 5) shortName = shortName.Substring(0, 5);
                        lbl.text = shortName + (accord ? " [A]" : "");
                        lbl.color = accord ? PastelNoirTheme.MintPurr : PastelNoirTheme.CelestialLight;
                    }
                    else if (kind == 4)
                    {
                        bg.Configure(PastelNoirTheme.ParseHex("#2E1E1FFA"), PastelNoirTheme.SakuraHairline, 5f);
                        lbl.text = "RUBBLE";
                        lbl.color = PastelNoirTheme.CoralAlert;
                    }
                    else
                    {
                        bg.Configure(
                            haste ? PastelNoirTheme.ParseHex("#162334FA") : PastelNoirTheme.SubtleWell,
                            haste ? PastelNoirTheme.CelestialIce : PastelNoirTheme.IceHairline,
                            5f);
                        lbl.text = haste ? $"{x},{y}[H]" : $"{x},{y}";
                        lbl.color = haste ? PastelNoirTheme.CelestialIce : PastelNoirTheme.MutedLilacSubtext;
                    }
                }
            }

            _etchList?.SetItems(CampaignBridge.GetEtches());
        }

        private void OnTileClicked(int x, int y)
        {
            if (_selectedBrush == null)
            {
                ToastBus.Push("Select a building brush first.");
                return;
            }
            if (RunContext.InFight)
                ToastBus.Push(BattleBridge.PlaceCodexBuilding(_selectedBrush, x, y).Message);
            else
                ToastBus.Push(CampaignBridge.PlaceNewEtch(_selectedBrush, x, y).Message);
            Refresh();
        }

        private VirtualScrollList<EtchEntry>.RowHandle CreateEtchRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("EtchRow", parent, spacing: 6f, minHeight: 26f);
            var st = new EtchRowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            PastelWidgets.CreateButton(row, "Refund & Remove", () =>
            {
                if (st.Bound != null) { ToastBus.Push(CampaignBridge.RemoveEtch(st.Bound, refundGold: true).Message); Refresh(); }
            }, palette: PastelNoirTheme.CoralDangerButtonColors, minWidth: 128f, height: 24f);
            return new VirtualScrollList<EtchEntry>.RowHandle { Root = row, State = st };
        }

        private static void BindEtchRow(EtchEntry item, VirtualScrollList<EtchEntry>.RowHandle handle)
        {
            var st = (EtchRowState)handle.State;
            st.Bound = item;
            st.Label.text = $"<b>{item.Name}</b>  <color=#A9A4B8>{item.Detail}</color>";
        }
    }
}
