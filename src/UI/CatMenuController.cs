using System;
using System.Collections.Generic;
using CatMenu.AI;
using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using CatMenu.UI.Graphics;
using CatMenu.UI.Overlays;
using CatMenu.UI.Tabs;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using Il2CppInterop.Runtime.Injection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CatMenu.UI
{
    /// <summary>
    /// Root native Unity uGUI + TextMeshPro controller for CatMenu v1.0 ("Pastel Noir" Cute Cat Redesign).
    /// Pure native uGUI raycasting: uses DPI-scaled CanvasScaler, GraphicRaycaster,
    /// procedural vector MaskableGraphics (CatEarTabGraphic, PawMotifGraphic, RoundedGlassGraphic),
    /// unmistakable SaveRealm header pill, 15 modular tabs, and live Coach HUD overlays.
    /// </summary>
    public static class CatMenuController
    {
        private static bool _typesRegistered;
        private static Canvas _canvas;
        private static CanvasScaler _scaler;
        private static RectTransform _windowRoot;
        private static TextMeshProUGUI _statusLineText;
        private static RoundedGlassGraphic _realmPillBg;
        private static TextMeshProUGUI _realmPillText;

        private static readonly List<ICatMenuTab> Tabs = new List<ICatMenuTab>();
        private static readonly List<RectTransform> TabPanels = new List<RectTransform>();
        private static readonly List<CatEarTabGraphic> TabGraphics = new List<CatEarTabGraphic>();
        private static readonly List<TextMeshProUGUI> TabLabels = new List<TextMeshProUGUI>();
        private static int _activeTabIndex;
        private static float _nextUiRefreshAt;

        private static readonly CoachHudOverlay CoachOverlay = new CoachHudOverlay();
        private static readonly TimeAndCostHudOverlay StatusOverlay = new TimeAndCostHudOverlay();

        public static bool IsMenuOpen
        {
            get => _windowRoot != null && _windowRoot.gameObject.activeSelf;
            set
            {
                if (_windowRoot == null) return;
                _windowRoot.gameObject.SetActive(value);
                if (value) RefreshActiveTab();
            }
        }

        public static void Install(GameObject hostGo)
        {
            if (AiVaultStore.IsHeadlessWorker)
            {
                Plugin.LogInfo("[CatMenu.UI] Headless worker active (CATMENU_AI_WORKER=1); skipping uGUI Canvas creation.");
                return;
            }

            RegisterIl2CppUiTypes();
            PastelWidgets.WireHotkeyFocusGuard();

            EnsureEventSystem();
            BuildCanvasAndWindow(hostGo.transform);

            HotkeyManager.OnToggleMenuRequested = () => IsMenuOpen = !IsMenuOpen;
            HotkeyManager.OnToggleCoachRequested = () =>
            {
                CoachOverlay.IsVisible = !CoachOverlay.IsVisible;
                if (CatMenuConfig.ShowCoachOverlay != null)
                    CatMenuConfig.ShowCoachOverlay.Value = CoachOverlay.IsVisible;
            };
            SaveRealmManager.OnRealmChanged += (_, __) => UpdateHeaderBar();
            Plugin.OnMainThreadTick += TickUi;
        }

        private static void RegisterIl2CppUiTypes()
        {
            if (_typesRegistered) return;
            _typesRegistered = true;
            try { ClassInjector.RegisterTypeInIl2Cpp<RoundedGlassGraphic>(); } catch { }
            try { ClassInjector.RegisterTypeInIl2Cpp<CatEarTabGraphic>(); } catch { }
            try { ClassInjector.RegisterTypeInIl2Cpp<PawMotifGraphic>(); } catch { }
        }

        private static void EnsureEventSystem()
        {
            try
            {
                if (EventSystem.current != null) return;
                var esGo = new GameObject("CatMenu_EventSystem");
                UnityEngine.Object.DontDestroyOnLoad(esGo);
                esGo.hideFlags = HideFlags.HideAndDontSave;
                EventSystem.current = esGo.AddComponent<EventSystem>();
                esGo.AddComponent<StandaloneInputModule>();
            }
            catch { }
        }

        private static void BuildCanvasAndWindow(Transform parent)
        {
            var canvasGo = new GameObject("CatMenu_PastelNoirCanvas");
            canvasGo.transform.SetParent(parent, worldPositionStays: false);

            _canvas = canvasGo.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.overrideSorting = true;
            _canvas.sortingOrder = 32000;

            _scaler = canvasGo.AddComponent<CanvasScaler>();
            _scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            float userScale = Math.Clamp(CatMenuConfig.UiScale?.Value ?? 1f, 0.6f, 2.2f);
            _scaler.referenceResolution = new Vector2(1920f / userScale, 1080f / userScale);
            _scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            _scaler.matchWidthOrHeight = 0.5f;

            canvasGo.AddComponent<GraphicRaycaster>();

            // Persistent HUD overlays (Coach HUD + TimeRush/RandomCost/Toast pills)
            StatusOverlay.Build(canvasGo.transform);
            CoachOverlay.Build(canvasGo.transform);

            // Main Pastel Noir Frosted Obsidian-Plum Window
            _windowRoot = PastelWidgets.CreateRect("CatMenuWindow", canvasGo.transform);
            _windowRoot.anchorMin = new Vector2(0.5f, 0.5f);
            _windowRoot.anchorMax = new Vector2(0.5f, 0.5f);
            _windowRoot.pivot = new Vector2(0.5f, 0.5f);
            float winW = Math.Clamp(CatMenuConfig.WindowWidth?.Value ?? 1240f, 880f, 1760f);
            float winH = Math.Clamp(CatMenuConfig.WindowHeight?.Value ?? 760f, 560f, 980f);
            _windowRoot.sizeDelta = new Vector2(winW, winH);

            var winGlass = _windowRoot.gameObject.AddComponent<RoundedGlassGraphic>();
            winGlass.Configure(PastelNoirTheme.PrimaryPanel, PastelNoirTheme.SakuraHairline, radius: 12f, thickness: 1.5f);

            var rootVlg = _windowRoot.gameObject.AddComponent<VerticalLayoutGroup>();
            rootVlg.padding = new RectOffset(14, 14, 12, 14);
            rootVlg.spacing = 8f;
            rootVlg.childControlWidth = true;
            rootVlg.childControlHeight = true;
            rootVlg.childForceExpandWidth = true;
            rootVlg.childForceExpandHeight = false;

            BuildHeaderBar(_windowRoot);
            BuildTabStrip(_windowRoot);
            BuildTabViewport(_windowRoot);

            SelectTab(0);
            _windowRoot.gameObject.SetActive(false); // Hidden until F1 pressed
        }

        private static void BuildHeaderBar(Transform parent)
        {
            var hdr = PastelWidgets.CreateHorizontalRow("BrandHeaderBar", parent, spacing: 10f, minHeight: 34f);

            var pawRt = PastelWidgets.CreateRect("BrandPaw", hdr);
            var paw = pawRt.gameObject.AddComponent<PawMotifGraphic>();
            paw.color = PastelNoirTheme.SakuraPink;
            var pawLe = pawRt.gameObject.AddComponent<LayoutElement>();
            pawLe.minWidth = 24f;
            pawLe.preferredWidth = 24f;
            pawLe.minHeight = 24f;

            var title = PastelWidgets.CreateLabel(hdr, "=^･^= CatMenu v1.0", fontSize: 18f, style: FontStyles.Bold, preferredWidth: 196f);
            title.enableVertexGradient = true;
            title.colorGradient = PastelNoirTheme.BrandSakuraToIceGradient;

            (_realmPillBg, _realmPillText) = PastelWidgets.CreatePillBadge(
                hdr,
                SaveRealmManager.RealmBadgeText,
                PastelNoirTheme.ParseHex("#152928FA"),
                PastelNoirTheme.MintHairline,
                PastelNoirTheme.MintPurr,
                minWidth: 320f,
                height: 26f);

            _statusLineText = PastelWidgets.CreateLabel(hdr, "", fontSize: 12f, color: PastelNoirTheme.MutedLilacSubtext);

            PastelWidgets.CreateButton(
                hdr,
                "Coach HUD (F6)",
                () => CoachOverlay.IsVisible = !CoachOverlay.IsVisible,
                palette: PastelNoirTheme.IceAccentButtonColors,
                minWidth: 118f,
                height: 26f,
                fontSize: 12f);

            PastelWidgets.CreateButton(
                hdr,
                "Close (F1)",
                () => IsMenuOpen = false,
                palette: PastelNoirTheme.SakuraAccentButtonColors,
                minWidth: 92f,
                height: 26f,
                fontSize: 12f);
        }

        private static void BuildTabStrip(Transform parent)
        {
            Tabs.Clear();
            TabGraphics.Clear();
            TabLabels.Clear();

            Tabs.Add(new CheatsTab());
            Tabs.Add(new FightTab());
            Tabs.Add(new ModesTab());
            Tabs.Add(new TimeRushTab());
            Tabs.Add(new TrialsCoopTab());
            Tabs.Add(new CardsTab());
            Tabs.Add(new RelicsTab());
            Tabs.Add(new BuildingsTab());
            Tabs.Add(new EtchesYardTab());
            Tabs.Add(new MapTab());
            Tabs.Add(new EventsTab());
            Tabs.Add(new PresetsTab());
            Tabs.Add(new HotkeysDiagTab());
            Tabs.Add(new AiPilotTab(CoachOverlay));
            Tabs.Add(new QaHarnessTab());

            var stripWrap = PastelWidgets.CreateRect("CatEarTabStrip", parent);
            var grid = stripWrap.gameObject.AddComponent<GridLayoutGroup>();
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 8;
            grid.cellSize = new Vector2(146f, 32f);
            grid.spacing = new Vector2(5f, 5f);
            var le = stripWrap.gameObject.AddComponent<LayoutElement>();
            le.minHeight = 70f;

            for (int i = 0; i < Tabs.Count; i++)
            {
                int tabIdx = i;
                var tab = Tabs[i];
                var btnRt = PastelWidgets.CreateRect("TabBtn_" + tab.Id, stripWrap);
                var earGraphic = btnRt.gameObject.AddComponent<CatEarTabGraphic>();
                earGraphic.SetSelected(false, tab.IsAiAccent ? PastelNoirTheme.CelestialIce : PastelNoirTheme.SakuraPink);

                var btn = btnRt.gameObject.AddComponent<Button>();
                btn.targetGraphic = earGraphic;
                btn.onClick.AddListener((Action)(() => SelectTab(tabIdx)));

                var lblRt = PastelWidgets.CreateRect("Text", btnRt);
                lblRt.anchorMin = Vector2.zero;
                lblRt.anchorMax = Vector2.one;
                lblRt.offsetMin = new Vector2(4f, 1f);
                lblRt.offsetMax = new Vector2(-4f, -4f);

                var tmp = lblRt.gameObject.AddComponent<TextMeshProUGUI>();
                tmp.text = (tab.IsAiAccent ? "★ " : "") + tab.Title;
                tmp.fontSize = 12.5f;
                tmp.fontStyle = FontStyles.Bold;
                tmp.alignment = TextAlignmentOptions.Midline;
                tmp.raycastTarget = false;

                TabGraphics.Add(earGraphic);
                TabLabels.Add(tmp);
            }
        }

        private static void BuildTabViewport(Transform parent)
        {
            TabPanels.Clear();
            var viewport = PastelWidgets.CreateRect("TabViewport", parent);
            var le = viewport.gameObject.AddComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.flexibleHeight = 1f;
            le.minHeight = 560f;

            for (int i = 0; i < Tabs.Count; i++)
            {
                var panel = PastelWidgets.CreateRect("Panel_" + Tabs[i].Id, viewport);
                panel.anchorMin = Vector2.zero;
                panel.anchorMax = Vector2.one;
                panel.offsetMin = Vector2.zero;
                panel.offsetMax = Vector2.zero;

                var vlg = panel.gameObject.AddComponent<VerticalLayoutGroup>();
                vlg.childControlWidth = true;
                vlg.childControlHeight = true;
                vlg.childForceExpandWidth = true;
                vlg.childForceExpandHeight = true;

                Tabs[i].Build(panel);
                panel.gameObject.SetActive(false);
                TabPanels.Add(panel);
            }
        }

        public static void SelectTab(int index)
        {
            if (index < 0 || index >= Tabs.Count) return;
            _activeTabIndex = index;

            for (int i = 0; i < Tabs.Count; i++)
            {
                bool active = i == index;
                TabPanels[i].gameObject.SetActive(active);
                Color accent = Tabs[i].IsAiAccent ? PastelNoirTheme.CelestialIce : PastelNoirTheme.SakuraPink;
                TabGraphics[i].SetSelected(active, accent);
                TabLabels[i].color = active
                    ? (Tabs[i].IsAiAccent ? PastelNoirTheme.CelestialLight : PastelNoirTheme.SakuraLight)
                    : PastelNoirTheme.MutedLilacSubtext;
            }
            RefreshActiveTab();
        }

        private static void TickUi()
        {
            StatusOverlay.Tick();
            CoachOverlay.Tick();

            if (!IsMenuOpen) return;
            float now = InstanceRegistry.Clock;
            if (now < _nextUiRefreshAt) return;
            _nextUiRefreshAt = now + 0.35f;
            RefreshActiveTab();
        }

        private static void RefreshActiveTab()
        {
            UpdateHeaderBar();
            if (_activeTabIndex >= 0 && _activeTabIndex < Tabs.Count)
            {
                try { Tabs[_activeTabIndex].Refresh(); }
                catch (Exception e) { Plugin.LogWarn("Tab.Refresh:" + Tabs[_activeTabIndex].Id, e); }
            }
        }

        private static void UpdateHeaderBar()
        {
            if (_statusLineText != null)
                _statusLineText.text = RunContext.BuildStatusLine();

            if (_realmPillBg != null && _realmPillText != null)
            {
                bool iso = SaveRealmManager.IsAiIsolated;
                _realmPillText.text = SaveRealmManager.RealmBadgeText;
                _realmPillText.color = iso ? PastelNoirTheme.SakuraLight : PastelNoirTheme.MintPurr;
                _realmPillBg.Configure(
                    iso ? PastelNoirTheme.ParseHex("#2B1C2DFA") : PastelNoirTheme.ParseHex("#152928FA"),
                    iso ? PastelNoirTheme.SakuraHairline : PastelNoirTheme.MintHairline,
                    radius: 12f,
                    thickness: 1.3f);
            }
        }
    }
}
