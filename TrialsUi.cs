using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using TugOfWar.Bootstrap;
using TugOfWar.Run;
using UnityEngine;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Puts the modded trials into the game's own screens: the trial picker on race select goes up to 13, and the
    /// Chronicle marks modded runs, gives them their own MODDED tab, and leaves them out of the normal tabs and stats.
    /// The game itself still only records a Trial 10 run, so nothing modded ends up in the save.
    /// </summary>
    public static class TrialsUi
    {
        public const int ModTop = 13;

        // ------------------------------------------------------------------ trial picker

        static readonly HashSet<string> _logged = new HashSet<string>();

        /// <summary>Highest trial (from the game's own records) this race has beaten.</summary>
        public static int VanillaBeaten(string raceId)
        {
            int b = 0;
            try { b = Math.Max(b, MetaProgress.HighestTrialBeaten(raceId)); } catch { }
            try { b = Math.Max(b, TugOfWar.UI.RaceSelectController.TrialBest(raceId)); } catch { }
            return b;
        }

        /// <summary>
        /// Progression: beating Trial 10 opens 11, beating 11 opens 12, beating 12 opens 13.
        /// Trial 10 beaten comes from the game's own records; 11 and 12 from the mod's file.
        /// </summary>
        public static int Reach(string raceId, int vanillaReach)
        {
            int beaten = VanillaBeaten(raceId);
            int best = Trials.BestBeaten(raceId);
            int reach = beaten >= Trials.VanillaMax ? Math.Min(ModTop, Math.Max(Trials.VanillaMax + 1, best + 1)) : Math.Min(vanillaReach, Trials.VanillaMax);
            if (_logged.Add(raceId + "|" + reach))
                Plugin.Logger.LogInfo($"[Trials] {raceId}: game says beaten {beaten}, picker {vanillaReach}; modded best {best} -> open up to {reach}");
            return reach;
        }

        // ---- the modded pick
        //
        // The game itself only ever holds Trial 1-10: its own trial field rests at 10 while 11-13 is picked. The mod keeps
        // the modded pick and, only while the game draws the picker, shows it as the selected trial, so the picker looks
        // exactly like the game's own. Confirm therefore hands the game a plain Trial 10 run, which the mod then tags.

        /// <summary>The modded trial picked (0 = none).</summary>
        public static int ModPick;
        static int _handledFrame = -1;
        static readonly HashSet<IntPtr> _wired = new HashSet<IntPtr>();
        static string _selRace;
        static bool _selecting;

        /// <summary>RefreshTrialUI postfix: the game has drawn Trial 1-10 as usual; a modded pick is then written over it.</summary>
        public static void RefreshPost(TugOfWar.UI.RaceSelectController c)
        {
            try
            {
                Wire(c);
                FixTrialTexts(c);
                int reach = CurrentReach();
                if (ModPick > Trials.VanillaMax)
                {
                    if (c._trialDownBtn != null) c._trialDownBtn.interactable = true;
                    if (c._trialUpBtn != null) c._trialUpBtn.interactable = ModPick < reach;
                }
                else if (c._selectedTrial == Trials.VanillaMax && reach > Trials.VanillaMax && c._trialUpBtn != null)
                    c._trialUpBtn.interactable = true;
            }
            catch (Exception e) { Game.Warn("Trial picker", e); }
        }

        static int CurrentReach() => Reach(_selRace ?? "", Trials.VanillaMax);

        static void Redraw(TugOfWar.UI.RaceSelectController c)
        {
            try { c.RefreshTrialUI(); } catch (Exception e) { Game.Warn("Trial picker redraw", e); }
            Remember(c);
        }

        /// <summary>SetTrial prefix: steps inside 11-13 are handled here and never reach the game.</summary>
        public static bool SetTrialPre(TugOfWar.UI.RaceSelectController c, int level)
        {
            _handledFrame = Time.frameCount;
            try
            {
                int cur = c._selectedTrial;
                if (ModPick > Trials.VanillaMax)
                {
                    if (level == cur + 1) ModPick = Math.Min(ModPick + 1, CurrentReach());
                    else if (level == cur - 1) { ModPick--; if (ModPick <= Trials.VanillaMax) ModPick = 0; }
                    else if (level == cur) { }
                    else { ModPick = 0; return true; }
                    Redraw(c);
                    return false;
                }
                if (level > Trials.VanillaMax)
                {
                    if (CurrentReach() > Trials.VanillaMax) { ModPick = Trials.VanillaMax + 1; Redraw(c); }
                    return false;
                }
            }
            catch (Exception e) { Game.Warn("Trial picker", e); }
            return true;
        }

        public static void SetTrialPost(TugOfWar.UI.RaceSelectController c) { Remember(c); }

        /// <summary>The game won't call SetTrial past its own top (10), so the + arrow also gets a listener of ours.</summary>
        static void Wire(TugOfWar.UI.RaceSelectController c)
        {
            try
            {
                if (c._trialUpBtn == null || !_wired.Add(c.Pointer)) return;
                var me = c;
                c._trialUpBtn.onClick.AddListener(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new Action(() =>
                {
                    if (_handledFrame == Time.frameCount) return;
                    try
                    {
                        if (me._selectedTrial != Trials.VanillaMax) return;
                        int reach = CurrentReach(), was = ModPick;
                        ModPick = ModPick > Trials.VanillaMax ? Math.Min(ModPick + 1, reach) : reach > Trials.VanillaMax ? Trials.VanillaMax + 1 : 0;
                        if (ModPick != was) Redraw(me);
                    }
                    catch (Exception e) { Game.Warn("Trial up", e); }
                })));
            }
            catch (Exception e) { Game.Warn("Trial picker wiring", e); }
        }

        // ---- remember the trial picked per race (also across Back presses and restarts)

        public static void BeginSelect(TugOfWar.Bootstrap.RaceChoice choice)
        {
            _selecting = true;
            try { _selRace = TugOfWar.UI.RaceSelectController.RaceIdFor(choice); } catch { _selRace = null; }
        }

        public static void EndSelect(TugOfWar.UI.RaceSelectController c)
        {
            _selecting = false;
            try
            {
                int reach = CurrentReach();
                int want = Trials.SavedPick(_selRace);
                if (want <= 0) want = reach;                       // never picked: the highest open trial, like the game
                if (want > Trials.VanillaMax)
                {
                    ModPick = reach > Trials.VanillaMax ? Math.Min(want, reach) : 0;
                    if (ModPick == 0) want = Trials.VanillaMax;
                }
                else ModPick = 0;
                if (ModPick == 0 && want != c._selectedTrial) c.SetTrial(want);   // the game clamps it to what's open
                else Redraw(c);
            }
            catch (Exception e) { Game.Warn("Restore picked trial", e); }
        }

        static void Remember(TugOfWar.UI.RaceSelectController c)
        {
            if (_selecting) return;   // the game's own default while switching race, not a pick
            try { Trials.SetSavedPick(_selRace, ModPick > Trials.VanillaMax ? ModPick : c._selectedTrial); } catch { }
        }

        public static string Name(int level) => level switch { 11 => "The Quickening", 12 => "Unreliable Workers", 13 => "Insanity", _ => null };

        public static string StackedExtra(int level)
        {
            var parts = new List<string>();
            for (int l = 11; l <= level; l++) parts.Add($"Trial {l} - {Name(l)}: {Trials.Description(l)}");
            return string.Join("\n", parts);
        }

        static readonly Regex OutOfTen = new Regex(@"(\d+)\s*/\s*10\b");

        /// <summary>RefreshTrialUI postfix: "10/10" is no longer the top, and the label shows the modded tag.</summary>
        public static void FixTrialTexts(TugOfWar.UI.RaceSelectController c)
        {
            try
            {
                int n = ModPick;
                string race = _selRace ?? "";
                int reach = CurrentReach();
                int best = Trials.BestBeaten(race);

                if (n > Trials.VanillaMax)
                {
                    // The game drew Trial 10; turn its texts into the modded trial's, in the same style.
                    string name10 = "", eff10 = "";
                    try { name10 = TrialLadderInfo.Name(Trials.VanillaMax) ?? ""; } catch { }
                    try { eff10 = TrialLadderInfo.Effect(Trials.VanillaMax) ?? ""; } catch { }
                    if (c._trialLabel != null)
                        c._trialLabel.text = Regex.Replace(StripTag(c._trialLabel.text), @"\b10\s*/\s*1[03]\b.*$", $"{n}/{ModTop}") + "  " + Pastel("MODDED");
                    if (c._trialChallenge != null)
                    {
                        string t = c._trialChallenge.text ?? "";
                        t = new Regex(@"\b10\b").Replace(t, n.ToString(), 1);
                        if (name10.Length > 0) { int i = t.IndexOf(name10, StringComparison.Ordinal); if (i >= 0) t = t.Substring(0, i) + Name(n) + t.Substring(i + name10.Length); }
                        if (eff10.Length > 0) { int i = t.IndexOf(eff10, StringComparison.Ordinal); if (i >= 0) t = t.Substring(0, i) + Trials.Description(n) + t.Substring(i + eff10.Length); }
                        var extra = new List<string>();
                        if (name10.Length > 0) extra.Add(name10);
                        for (int l = Trials.VanillaMax + 1; l < n; l++) extra.Add(Name(l));
                        if (extra.Count > 0) t = t.TrimEnd() + " \u00b7 " + string.Join(" \u00b7 ", extra);
                        c._trialChallenge.text = t;
                    }
                }
                else
                {
                    if (c._trialLabel != null)
                    {
                        string s = StripTag(c._trialLabel.text);
                        string r = OutOfTen.Replace(s, m => m.Groups[1].Value + "/" + ModTop + (m.Groups[1].Value == "10" ? " - Max Unmodded Trial" : ""));
                        if (r != c._trialLabel.text) c._trialLabel.text = r;
                    }
                }

                if (c._trialBest != null)
                {
                    string s = c._trialBest.text ?? "";
                    string r = s;
                    if (reach > Trials.VanillaMax) r = Regex.Replace(r, @"Trial\s+\d+\s+unlocked", $"Trial {reach} unlocked");
                    if (best > Trials.VanillaMax) r = Regex.Replace(r, @"Trial\s+10\s+cleared", $"Trial {best} cleared");
                    if (r != s) c._trialBest.text = r;
                }
            }
            catch (Exception e) { Game.Warn("Trial texts", e); }
        }

        static string StripTag(string s) => (s ?? "").Replace("  " + Pastel("MODDED"), "").Replace(Pastel("MODDED"), "").TrimEnd();

        // ------------------------------------------------------------------ chronicle

        /// <summary>The menu title's pastel pink / blue, letter by letter.</summary>
        public static string Pastel(string text)
        {
            string[] cols = { "#FFB3D9", "#A8D8FF", "#FFC8E4", "#B8E2FF" };
            var sb = new System.Text.StringBuilder();
            int k = 0;
            foreach (char ch in text)
            {
                if (ch == ' ') { sb.Append(' '); continue; }
                sb.Append("<color=").Append(cols[k++ % cols.Length]).Append('>').Append(ch).Append("</color>");
            }
            return sb.ToString();
        }

        static readonly Regex TrialTen = new Regex(@"Trial\s+10\b", RegexOptions.IgnoreCase);

        static void Relabel(GameObject root, string runId)
        {
            if (root == null) return;
            int lv = Trials.LevelOf(runId);
            if (lv <= Trials.VanillaMax) return;
            try
            {
                foreach (var t in root.GetComponentsInChildren<TMPro.TMP_Text>(true))
                {
                    string s = t.text;
                    if (string.IsNullOrEmpty(s) || s.Contains("MODDED")) continue;
                    if (TrialTen.IsMatch(s)) t.text = TrialTen.Replace(s, m => (char.IsUpper(m.Value[1]) ? "TRIAL " : "Trial ") + lv + " - " + Pastel("MODDED"), 1);
                }
            }
            catch (Exception e) { Game.Warn("Chronicle label", e); }
        }

        public static bool ModdedView;
        static readonly Dictionary<IntPtr, List<RunTelemetry.Record>> _all = new Dictionary<IntPtr, List<RunTelemetry.Record>>();

        static bool IsModded(RunTelemetry.Record r)
        {
            try { return r != null && Trials.IsModdedRun(r.RunId); } catch { return false; }
        }

        /// <summary>Keeps the full list aside, and shows either only normal runs (normal tabs) or only modded ones (MODDED tab).</summary>
        public static void Filter(RunHistoryScreen s)
        {
            try
            {
                var recs = s._records;
                if (recs == null) return;
                IntPtr key = s.Pointer;
                if (!_all.TryGetValue(key, out var all))
                {
                    all = new List<RunTelemetry.Record>();
                    var ids = new HashSet<string>();
                    foreach (var r in recs) { all.Add(r); try { ids.Add(r.RunId); } catch { } }
                    foreach (var r in ChronicleStore.ModRecords())
                    {
                        string rid = null;
                        try { rid = r.RunId; } catch { }
                        if (rid != null && ids.Add(rid)) all.Add(r);
                    }
                    _all[key] = all;
                }
                else
                {
                    // the game may have reloaded its list: take in anything new
                    foreach (var r in recs) if (!all.Any(a => a.Pointer == r.Pointer)) all.Add(r);
                }
                recs.Clear();
                int runs = 0, wins = 0;
                foreach (var r in all)
                {
                    if (IsModded(r) != ModdedView) continue;
                    recs.Add(r);
                    runs++;
                    try { if (r.Victory) wins++; } catch { }
                }
                FixHeaderCount(s, runs, wins);
            }
            catch (Exception e) { Game.Warn("Chronicle filter", e); }
        }

        static readonly Regex HeaderRx = new Regex(@"\d+(\s+runs?\s*\S\s*)\d+(\s+victor)", RegexOptions.IgnoreCase);

        /// <summary>The "N runs · N victories" line next to CHRONICLE counts only the runs in the current view (normal or MOD).</summary>
        static void FixHeaderCount(RunHistoryScreen s, int runs, int wins)
        {
            try
            {
                foreach (var t in s.GetComponentsInChildren<TMPro.TMP_Text>(true))
                {
                    string txt = t.text;
                    if (string.IsNullOrEmpty(txt) || !HeaderRx.IsMatch(txt)) continue;
                    string n = HeaderRx.Replace(txt, m => runs + m.Groups[1].Value + wins + m.Groups[2].Value, 1);
                    if (n != txt) t.text = n;
                }
            }
            catch (Exception e) { Game.Warn("Chronicle run count", e); }
        }

        public static void Forget(RunHistoryScreen s) { try { _all.Remove(s.Pointer); } catch { } }

        public static void AfterAddRow(RunHistoryScreen s, RunTelemetry.Record rec)
        {
            try
            {
                var content = s._listContent;
                if (content == null || content.childCount == 0) return;
                Relabel(content.GetChild(content.childCount - 1).gameObject, rec?.RunId);
            }
            catch (Exception e) { Game.Warn("Chronicle row", e); }
        }

        /// <summary>
        /// The detail line (RACE | TRIAL | DATE) is laid out once by the game for the original text. After the trial text
        /// gets longer, the pieces are moved apart again with the game's own spacing so nothing overlaps.
        /// </summary>
        static void Reflow(RectTransform row)
        {
            try
            {
                var kids = new List<RectTransform>();
                for (int i = 0; i < row.childCount; i++)
                {
                    var c = row.GetChild(i).TryCast<RectTransform>();
                    if (c != null && c.gameObject.activeSelf) kids.Add(c);
                }
                if (kids.Count < 2) return;
                // a layout group does it for us
                var lg = row.GetComponent<UnityEngine.UI.HorizontalLayoutGroup>();
                if (lg != null)
                {
                    foreach (var k in kids) { var t = k.GetComponent<TMPro.TMP_Text>(); if (t != null) SetWidth(k, Math.Max(k.rect.width, t.GetPreferredValues(t.text).x)); }
                    UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(row);
                    return;
                }
                kids.Sort((a, b) => Left(a).CompareTo(Left(b)));
                float gap = float.MaxValue;
                for (int i = 0; i < kids.Count - 1; i++) gap = Math.Min(gap, Math.Max(0, Left(kids[i + 1]) - Right(kids[i])));
                if (gap == float.MaxValue || gap > 40) gap = 12;
                float x = Left(kids[0]);
                foreach (var k in kids)
                {
                    var t = k.GetComponent<TMPro.TMP_Text>();
                    float w = k.rect.width;
                    if (t != null)
                    {
                        float need = t.GetPreferredValues(t.text).x + 2;
                        if (need > w) { SetWidth(k, need); w = need; }
                    }
                    var lp = k.localPosition;
                    k.localPosition = new Vector3(x + k.pivot.x * w, lp.y, lp.z);
                    x += w + gap;
                }
            }
            catch (Exception e) { Game.Warn("Chronicle detail layout", e); }
        }

        public static void AfterSetDetail(RunHistoryScreen s, RunTelemetry.Record rec)
        {
            try
            {
                string id = rec?.RunId;
                if (s._detailTitle != null) Relabel(s._detailTitle.transform.parent?.gameObject, id);
                if (s._detailChips != null) { Relabel(s._detailChips.gameObject, id); Reflow(s._detailChips); }
                if (s._detailContent != null) Relabel(s._detailContent.gameObject, id);
            }
            catch (Exception e) { Game.Warn("Chronicle detail", e); }
        }

        /// <summary>
        /// BuildTopBar postfix: adds a MOD toggle at the start of the left group (ALL / VICTORIES / DEFEATS), then shrinks
        /// that group's pills a little so they still fit where the game put them. The race pills are left alone.
        /// </summary>
        public static void AddModdedPill(RunHistoryScreen s)
        {
            try
            {
                var labels = s._filterLabels;
                if (labels == null || labels.Count < 3) return;
                var first = labels[0].Item2;
                if (first == null) return;
                var bar = first.rectTransform.parent?.TryCast<RectTransform>();
                if (bar == null) return;

                var pills = new List<(RectTransform rt, TMPro.TMP_Text txt)>();
                for (int i = 0; i < labels.Count; i++)
                {
                    var t = labels[i];
                    if (t.Item2 == null) continue;
                    var rt = t.Item2.rectTransform;
                    if (rt.parent == null || rt.parent.Pointer != bar.Pointer) continue;
                    pills.Add((rt, t.Item1));
                }
                if (pills.Count < 2) return;
                pills.Sort((x, y) => Left(x.rt).CompareTo(Left(y.rt)));

                // the left group ends at the biggest gap (the separator)
                int split = pills.Count;
                float bigGap = -1, smallGap = float.MaxValue;
                for (int i = 0; i < pills.Count - 1; i++)
                {
                    float g = Left(pills[i + 1].rt) - Right(pills[i].rt);
                    if (g > bigGap) { bigGap = g; split = i + 1; }
                    smallGap = Math.Min(smallGap, Math.Max(0, g));
                }
                if (smallGap == float.MaxValue) smallGap = 8;
                var group = pills.Take(split).ToList();
                float L = Left(group[0].rt), R = Right(group[group.Count - 1].rt);

                int before = labels.Count;
                var isActive = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Func<bool>>(new Func<bool>(() => ModdedView));
                var screen = s;
                var onClick = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() =>
                {
                    ModdedView = !ModdedView;
                    try { screen.RebuildList(); } catch (Exception e) { Game.Warn("Chronicle rebuild", e); }
                    try { screen.RefreshStatsBand(); } catch { }
                    try { screen.RefreshFilterLabels(); } catch { }
                    SyncModPill(screen);
                }));
                s.FilterPill(bar, "ModdedPill", "MOD", L, isActive, onClick);

                _modRt = null; _modTxt = null; _modImg = null;
                if (labels.Count > before && labels[labels.Count - 1].Item2 != null)
                { _modImg = labels[labels.Count - 1].Item2; _modRt = _modImg.rectTransform; _modTxt = labels[labels.Count - 1].Item1; }
                if (_modRt == null) { Plugin.Logger.LogWarning("[Chronicle] MOD pill not found after FilterPill"); return; }

                // MOD first, then the game's left-group pills, squeezed into the same span
                float minW = group.Min(p => p.rt.rect.width);
                var order = new List<(RectTransform rt, TMPro.TMP_Text txt, float w)> { (_modRt, _modTxt, minW) };
                foreach (var p in group) order.Add((p.rt, p.txt, p.rt.rect.width));
                float need = order.Sum(o => o.w) + smallGap * (order.Count - 1);
                float k = need > 0 ? Math.Min(1f, (R - L) / need) : 1f;

                float y = group[0].rt.localPosition.y, x = L;
                foreach (var o in order)
                {
                    float w = o.w * k;
                    SetWidth(o.rt, w);
                    var lp = o.rt.localPosition;
                    o.rt.localPosition = new Vector3(x + o.rt.pivot.x * w, o.rt.Pointer == _modRt.Pointer ? y : lp.y, lp.z);
                    if (o.txt != null && k < 0.999f)
                    {
                        try
                        {
                            float fs = o.txt.fontSize;
                            o.txt.enableAutoSizing = true;
                            o.txt.fontSizeMax = fs;
                            o.txt.fontSizeMin = fs * 0.55f;
                        }
                        catch { }
                    }
                    x += w + smallGap * k;
                }
                SyncModPill(s);
                Plugin.Logger.LogInfo($"[Chronicle] MOD added to the left group ({group.Count} pills, scale {k:0.00})");
            }
            catch (Exception e) { Game.Warn("Chronicle MOD tab", e); }
        }

        static RectTransform _modRt;
        static UnityEngine.UI.Image _modImg;
        static TMPro.TMP_Text _modTxt;

        /// <summary>Makes the MOD pill look lit / unlit exactly like the game's own pills (copied from one in the same state).</summary>
        public static void SyncModPill(RunHistoryScreen s)
        {
            try
            {
                if (_modImg == null) return;
                var labels = s._filterLabels;
                if (labels == null) return;
                for (int i = 0; i < labels.Count; i++)
                {
                    var t = labels[i];
                    if (t.Item2 == null || t.Item2.Pointer == _modImg.Pointer || t.Item3 == null) continue;
                    bool on;
                    try { on = t.Item3.Invoke(); } catch { continue; }
                    if (on != ModdedView) continue;
                    _modImg.sprite = t.Item2.sprite;
                    _modImg.color = t.Item2.color;
                    if (_modTxt != null && t.Item1 != null) _modTxt.color = t.Item1.color;
                    return;
                }
            }
            catch (Exception e) { Game.Warn("Chronicle MOD look", e); }
        }

        static float Left(RectTransform rt) => rt.localPosition.x + rt.rect.xMin;
        static float Right(RectTransform rt) => rt.localPosition.x + rt.rect.xMax;

        static void SetWidth(RectTransform rt, float w)
        {
            if (Math.Abs(rt.anchorMin.x - rt.anchorMax.x) < 0.0001f) { var sd = rt.sizeDelta; rt.sizeDelta = new Vector2(w, sd.y); }
            else rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, w);
        }
    }
}
