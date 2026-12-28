using CatMenu.Core;
using CatMenu.Features;
using CatMenu.GameBridge;
using CatMenu.UI.Graphics;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CatMenu.UI.Overlays
{
    /// <summary>
    /// Persistent Pastel Noir uGUI HUD pills for Time Rush / Trial 11 &amp; 13 countdowns,
    /// Trial 12 / Random Cost active supply multiplier, and ToastBus feedback notifications.
    /// </summary>
    public sealed class TimeAndCostHudOverlay
    {
        private GameObject _clockGo;
        private TextMeshProUGUI _clockText;
        private RoundedGlassGraphic _clockBg;

        private GameObject _costGo;
        private TextMeshProUGUI _costText;
        private RoundedGlassGraphic _costBg;

        private GameObject _toastGo;
        private TextMeshProUGUI _toastText;

        public void Build(Transform canvasRoot)
        {
            var stack = PastelWidgets.CreateRect("PastelStatusHudStack", canvasRoot);
            stack.anchorMin = new Vector2(0.5f, 1f);
            stack.anchorMax = new Vector2(0.5f, 1f);
            stack.pivot = new Vector2(0.5f, 1f);
            stack.anchoredPosition = new Vector2(0f, -14f);
            stack.sizeDelta = new Vector2(540f, 96f);

            var vlg = stack.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 5f;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = false;
            vlg.childForceExpandHeight = false;

            var topPills = PastelWidgets.CreateHorizontalRow("TopPills", stack, spacing: 8f, minHeight: 26f);

            (_clockBg, _clockText) = PastelWidgets.CreatePillBadge(
                topPills,
                "20:00",
                PastelNoirTheme.PrimaryPanel,
                PastelNoirTheme.SakuraHairline,
                PastelNoirTheme.SoftCreamText,
                minWidth: 164f,
                height: 26f);
            _clockGo = _clockBg.gameObject;

            (_costBg, _costText) = PastelWidgets.CreatePillBadge(
                topPills,
                "Cost x1.00 (3 left)",
                PastelNoirTheme.PrimaryPanel,
                PastelNoirTheme.IceHairline,
                PastelNoirTheme.CelestialLight,
                minWidth: 184f,
                height: 26f);
            _costGo = _costBg.gameObject;

            var (tBg, tTxt) = PastelWidgets.CreatePillBadge(
                stack,
                "",
                PastelNoirTheme.ElevatedCard,
                PastelNoirTheme.SakuraHairline,
                PastelNoirTheme.SakuraLight,
                minWidth: 340f,
                height: 26f);
            _toastGo = tBg.gameObject;
            _toastText = tTxt;

            _clockGo.SetActive(false);
            _costGo.SetActive(false);
            _toastGo.SetActive(false);
        }

        public void Tick()
        {
            bool showClock = RunContext.InRun && (TimeRushService.EffectiveOn || TimeRushService.ShowRunClock);
            if (_clockGo != null && _clockGo.activeSelf != showClock)
                _clockGo.SetActive(showClock);

            if (showClock && _clockText != null)
            {
                if (TimeRushService.EffectiveOn)
                {
                    double rem = TimeRushService.Remaining;
                    bool low = rem <= 90.0;
                    _clockText.text = $"⏱ {TimeRushService.FormatTime(rem)} left";
                    _clockText.color = low ? PastelNoirTheme.CoralAlert : PastelNoirTheme.MintPurr;
                    _clockBg.Configure(PastelNoirTheme.PrimaryPanel, low ? PastelNoirTheme.SakuraHairline : PastelNoirTheme.MintHairline, 12f);
                }
                else
                {
                    _clockText.text = $"⏱ Run {TimeRushService.FormatTime(TimeRushService.Elapsed)}";
                    _clockText.color = PastelNoirTheme.CelestialLight;
                }
            }

            bool showCost = RunContext.InFight && ModesService.EffectiveRandomCostActive && ModesService.ShowMultBox;
            if (_costGo != null && _costGo.activeSelf != showCost)
                _costGo.SetActive(showCost);

            if (showCost && _costText != null)
            {
                double m = ModesService.CurrentMultiplier;
                _costText.text = $"Supply Cost x{m:0.00} ({ModesService.PlaysRemaining} play{(ModesService.PlaysRemaining == 1 ? "" : "s")})";
                _costText.color = m <= 1.0 ? PastelNoirTheme.MintPurr : PastelNoirTheme.PeachWarning;
            }

            var latestToast = ToastBus.Latest(maxAgeSeconds: 4.5f);
            bool hasToast = latestToast.HasValue;
            if (_toastGo != null && _toastGo.activeSelf != hasToast)
                _toastGo.SetActive(hasToast);
            if (hasToast && _toastText != null)
                _toastText.text = "=^･^= " + latestToast.Value.Message;
        }
    }
}
