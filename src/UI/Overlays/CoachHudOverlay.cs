using System;
using CatMenu.AI;
using CatMenu.Core;
using CatMenu.UI.Graphics;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CatMenu.UI.Overlays
{
    /// <summary>
    /// Compact draggable Stockfish-style "Pastel Noir" Coach HUD Overlay (toggled via F6 or AI Pilot tab).
    /// Displays live P(Win Fight) &amp; P(Win Run) gradient bars, cat-themed tactical headline,
    /// Top-3 recommended moves with DeltaWin% pills, Yard Accord/Haste tile callouts,
    /// active basalt-start model badge, and active OpenCode steering directive pill.
    /// </summary>
    public sealed class CoachHudOverlay
    {
        private RectTransform _root;
        private TextMeshProUGUI _headlineText;
        private TextMeshProUGUI _realmPillText;
        private RoundedGlassGraphic _realmPillBg;
        private RectTransform _fightFill;
        private TextMeshProUGUI _fightPctText;
        private RectTransform _runFill;
        private TextMeshProUGUI _runPctText;
        private TextMeshProUGUI _basaltBadgeText;
        private TextMeshProUGUI _steeringPillText;
        private GameObject _steeringRowGo;
        private readonly TextMeshProUGUI[] _moveTexts = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] _deltaPills = new TextMeshProUGUI[3];
        private readonly RoundedGlassGraphic[] _deltaBgs = new RoundedGlassGraphic[3];
        private TextMeshProUGUI _yardHighlightText;

        private bool _dragging;
        private Vector2 _dragStartMouse;
        private Vector2 _dragStartPos;

        public bool IsVisible
        {
            get => _root != null && _root.gameObject.activeSelf;
            set { if (_root != null) _root.gameObject.SetActive(value); }
        }

        public void Build(Transform canvasRoot)
        {
            _root = PastelWidgets.CreateRect("PastelCoachHudOverlay", canvasRoot);
            _root.anchorMin = new Vector2(1f, 1f);
            _root.anchorMax = new Vector2(1f, 1f);
            _root.pivot = new Vector2(1f, 1f);
            _root.anchoredPosition = new Vector2(-18f, -18f);
            _root.sizeDelta = new Vector2(368f, 250f);

            var glass = _root.gameObject.AddComponent<RoundedGlassGraphic>();
            glass.Configure(PastelNoirTheme.PrimaryPanel, PastelNoirTheme.SakuraHairline, radius: 10f, thickness: 1.4f);

            var vlg = _root.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(10, 10, 8, 10);
            vlg.spacing = 5f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var csf = _root.gameObject.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Header bar with Paw icon, title, and active SaveRealm badge
            var hdr = PastelWidgets.CreateHorizontalRow("Header", _root, spacing: 6f, minHeight: 24f);
            var pawRt = PastelWidgets.CreateRect("Paw", hdr);
            var paw = pawRt.gameObject.AddComponent<PawMotifGraphic>();
            paw.color = PastelNoirTheme.SakuraPink;
            var pawLe = pawRt.gameObject.AddComponent<LayoutElement>();
            pawLe.minWidth = 18f;
            pawLe.preferredWidth = 18f;
            pawLe.minHeight = 18f;

            var brand = PastelWidgets.CreateLabel(hdr, "=^･^= Coach HUD", fontSize: 13.5f, style: FontStyles.Bold);
            brand.enableVertexGradient = true;
            brand.colorGradient = PastelNoirTheme.BrandSakuraToIceGradient;

            (_realmPillBg, _realmPillText) = PastelWidgets.CreatePillBadge(
                hdr,
                "HUMAN SAFE",
                PastelNoirTheme.SubtleWell,
                PastelNoirTheme.MintHairline,
                PastelNoirTheme.MintPurr,
                minWidth: 118f,
                height: 20f);

            _headlineText = PastelWidgets.CreateLabel(_root, "Prowling · Ready", fontSize: 12.5f, color: PastelNoirTheme.SoftCreamText, style: FontStyles.Bold);

            // Win probability bars
            (_fightFill, _fightPctText) = CreateWinBar(_root, "P(Win Fight)", PastelNoirTheme.SakuraPink);
            (_runFill, _runPctText) = CreateWinBar(_root, "P(Win Run)", PastelNoirTheme.CelestialIce);

            // Top-3 recommended moves
            for (int i = 0; i < 3; i++)
            {
                var mRow = PastelWidgets.CreateHorizontalRow($"Move_{i}", _root, spacing: 6f, minHeight: 22f);
                _moveTexts[i] = PastelWidgets.CreateLabel(mRow, $"{i + 1}. —", fontSize: 11.5f, color: PastelNoirTheme.SoftCreamText);
                var (pBg, pLbl) = PastelWidgets.CreatePillBadge(
                    mRow,
                    "+0.0%",
                    PastelNoirTheme.SubtleWell,
                    PastelNoirTheme.MintHairline,
                    PastelNoirTheme.MintPurr,
                    minWidth: 58f,
                    height: 19f);
                pBg.GetComponent<LayoutElement>().preferredWidth = 62f;
                _deltaBgs[i] = pBg;
                _deltaPills[i] = pLbl;
            }

            _yardHighlightText = PastelWidgets.CreateLabel(
                _root,
                "Yard Focus: Haste Col x=4 (+15%) · Accord watch active",
                fontSize: 11f,
                color: PastelNoirTheme.CelestialLight);

            // Active Basalt model + OpenCode steering directive row
            var metaRow = PastelWidgets.CreateHorizontalRow("MetaRow", _root, spacing: 6f, minHeight: 20f);
            _basaltBadgeText = PastelWidgets.CreateLabel(metaRow, "Basalt: standby", fontSize: 10.5f, color: PastelNoirTheme.MutedLilacSubtext);

            var steerRow = PastelWidgets.CreateHorizontalRow("SteeringRow", _root, spacing: 4f, minHeight: 20f);
            _steeringRowGo = steerRow.gameObject;
            var (_, sTxt) = PastelWidgets.CreatePillBadge(
                steerRow,
                "Steered: none",
                PastelNoirTheme.ParseHex("#281D2DFA"),
                PastelNoirTheme.SakuraHairline,
                PastelNoirTheme.SakuraLight,
                minWidth: 280f,
                height: 20f);
            _steeringPillText = sTxt;
            _steeringRowGo.SetActive(false);

            _root.gameObject.SetActive(CatMenuConfig.ShowCoachOverlay?.Value ?? false);
        }

        public void Tick()
        {
            if (_root == null || !_root.gameObject.activeSelf) return;

            HandleDrag();

            var f = CognitiveTelemetryHub.LatestFrame;
            bool isolated = SaveRealmManager.IsAiIsolated;
            _realmPillText.text = isolated ? "AI VAULT · ISOLATED" : "HUMAN SAFE · READ-ONLY";
            _realmPillText.color = isolated ? PastelNoirTheme.SakuraLight : PastelNoirTheme.MintPurr;
            _realmPillBg.Configure(
                isolated ? PastelNoirTheme.ParseHex("#2A1B2BFA") : PastelNoirTheme.ParseHex("#152928FA"),
                isolated ? PastelNoirTheme.SakuraHairline : PastelNoirTheme.MintHairline,
                radius: 10f);

            _headlineText.text = f.TacticalHeadline;

            float pwf = Math.Clamp(f.PWinFight, 0f, 1f);
            float pwr = Math.Clamp(f.PWinRun, 0f, 1f);
            _fightFill.anchorMax = new Vector2(Math.Max(0.02f, pwf), 1f);
            _fightPctText.text = $"{pwf * 100f:0.0}%";
            _runFill.anchorMax = new Vector2(Math.Max(0.02f, pwr), 1f);
            _runPctText.text = $"{pwr * 100f:0.0}%";

            int count = f.TopCandidates?.Count ?? 0;
            string yardCallout = "Yard Focus: Permanent +15% Haste Col x=4";
            for (int i = 0; i < 3; i++)
            {
                if (i < count)
                {
                    var c = f.TopCandidates[i];
                    _moveTexts[i].text = $"{i + 1}. {c.Action}";
                    float dw = c.DeltaWinPct;
                    _deltaPills[i].text = $"{dw:+0.0;-0.0;0.0}%";
                    bool pos = dw >= 0f;
                    _deltaPills[i].color = pos ? PastelNoirTheme.MintPurr : PastelNoirTheme.CoralAlert;
                    _deltaBgs[i].Configure(
                        PastelNoirTheme.SubtleWell,
                        pos ? PastelNoirTheme.MintHairline : PastelNoirTheme.SakuraHairline,
                        radius: 9f);

                    if (i == 0 && (c.Verb == (int)AiVerb.PlaceBuilding || c.Verb == (int)AiVerb.WorkshopEtch) && c.Target < 72)
                    {
                        int tx = c.Target % 12, ty = c.Target / 12;
                        yardCallout = $"Highlight Tile ({tx},{ty}) · " + (c.CausalTags.Count > 0 ? string.Join(" · ", c.CausalTags) : "Optimal Synergy");
                    }
                }
                else
                {
                    _moveTexts[i].text = $"{i + 1}. —";
                    _deltaPills[i].text = "—";
                }
            }

            _yardHighlightText.text = yardCallout;
            _basaltBadgeText.text = $"Mode: {SaveRealmManager.PilotMode} · Basalt: {f.ActiveBasaltModel} · CVaR HP {f.CvarKeepHp:0}";

            bool hasSteer = !string.IsNullOrWhiteSpace(f.ActiveSteeringDirective);
            if (_steeringRowGo.activeSelf != hasSteer)
                _steeringRowGo.SetActive(hasSteer);
            if (hasSteer)
                _steeringPillText.text = "OpenCode Steer: " + f.ActiveSteeringDirective;
        }

        private static (RectTransform fill, TextMeshProUGUI pctText) CreateWinBar(Transform parent, string label, Color barColor)
        {
            var row = PastelWidgets.CreateHorizontalRow("Bar_" + label, parent, spacing: 6f, minHeight: 18f);
            PastelWidgets.CreateLabel(row, label, fontSize: 11f, color: PastelNoirTheme.MutedLilacSubtext, preferredWidth: 82f);

            var track = PastelWidgets.CreateRect("Track", row);
            var trackBg = track.gameObject.AddComponent<RoundedGlassGraphic>();
            trackBg.Configure(PastelNoirTheme.SubtleWell, PastelNoirTheme.IceHairline, radius: 5f, thickness: 1f);
            var trackLe = track.gameObject.AddComponent<LayoutElement>();
            trackLe.flexibleWidth = 1f;
            trackLe.minHeight = 13f;

            var fill = PastelWidgets.CreateRect("Fill", track);
            fill.anchorMin = Vector2.zero;
            fill.anchorMax = new Vector2(0.5f, 1f);
            fill.offsetMin = Vector2.zero;
            fill.offsetMax = Vector2.zero;
            var fillGraphic = fill.gameObject.AddComponent<RoundedGlassGraphic>();
            fillGraphic.Configure(barColor, Color.clear, radius: 5f, thickness: 0f);

            var pct = PastelWidgets.CreateLabel(row, "50.0%", fontSize: 11f, color: PastelNoirTheme.SoftCreamText, align: TextAlignmentOptions.MidlineRight, preferredWidth: 46f);
            return (fill, pct);
        }

        private void HandleDrag()
        {
            try
            {
                Vector2 mouse = Input.mousePosition;
                if (Input.GetMouseButtonDown(0))
                {
                    float right = Screen.width + _root.anchoredPosition.x;
                    float top = Screen.height + _root.anchoredPosition.y;
                    Rect headerHit = new Rect(right - _root.sizeDelta.x, top - 34f, _root.sizeDelta.x, 34f);
                    if (headerHit.Contains(mouse))
                    {
                        _dragging = true;
                        _dragStartMouse = mouse;
                        _dragStartPos = _root.anchoredPosition;
                    }
                }
                else if (_dragging && Input.GetMouseButton(0))
                {
                    Vector2 delta = mouse - _dragStartMouse;
                    _root.anchoredPosition = _dragStartPos + delta;
                }
                else if (_dragging && Input.GetMouseButtonUp(0))
                {
                    _dragging = false;
                }
            }
            catch { _dragging = false; }
        }
    }
}
