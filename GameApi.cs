using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TugOfWar.Battle;
using TugOfWar.Bootstrap;
using TugOfWar.Buildings;
using TugOfWar.Cards;
using TugOfWar.Cards.Catalog;
using TugOfWar.Map;
using TugOfWar.Relics;
using TugOfWar.Run;
using TugOfWar.Run.Custom;
using TugOfWar.Buildings.Blueprints;

namespace ProcessionDevMenu
{
    /// <summary>One row in a menu list.</summary>
    public class MenuEntry
    {
        public string Id, Name, Detail;
        public object Obj;
        public bool Owned, Upgraded, CanUpgrade, Foreign;
        public string Race;
    }

    public class NodeInfo
    {
        public MapNode Node;
        public int Id, Floor;
        public string Label;
        public bool Current, Visited;
    }

    /// <summary>
    /// Everything that reads or changes the game. All names come from key_classes.txt (the game's own interop DLL).
    /// Every public method returns a short message for the menu's notification bar and never throws.
    /// </summary>
    public static partial class Game
    {
        const string NoRun = "Start or continue a run first.";
        const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        static readonly HashSet<string> _warned = new HashSet<string>();
        public static void Warn(string what, Exception e)
        {
            if (_warned.Add(what)) Plugin.Logger.LogWarning($"[Game] {what}: {(e.InnerException ?? e).Message}");
        }

        static string S(Func<string> f, string fallback = "?")
        {
            try { var s = f(); return string.IsNullOrEmpty(s) ? fallback : s; } catch { return fallback; }
        }

        // Thread-safe clock (some game code may run off the main thread, so patches must not call Unity's Time).
        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        public static float Clock => (float)_clock.Elapsed.TotalSeconds;

        // ------------------------------------------------------------------ run access

        public static GameDirector Director
        {
            get
            {
                try { var d = GameDirector.Instance; return d == null ? null : d; }
                catch (Exception e) { Warn("GameDirector.Instance", e); return null; }
            }
        }

        public static RunState Run
        {
            get
            {
                try { var d = Director; return d == null ? null : d.Run; }
                catch (Exception e) { Warn("GameDirector.Run", e); return null; }
            }
        }

        /// <summary>The live fight, or null when not in a fight.</summary>
        public static BattleController Fight
        {
            get
            {
                try { var b = BattleController.Instance; return b == null ? null : b; }
                catch (Exception e) { Warn("BattleController.Instance", e); return null; }
            }
        }

        public static bool InRun => Run != null;
        public static bool InFight { get { var b = Fight; try { return b != null && b.IsFightActive; } catch { return false; } } }
        public static string CurrentRunId { get; private set; } = "";

        public static string StatusLine()
        {
            var r = Run;
            if (r == null) return "Not in a run. Start or continue a run to use the deck, relic, building and map tabs.";
            string deck = S(() => r.Deck.Count.ToString());
            string relics = S(() => r.Relics.Count.ToString());
            string fight = InFight ? $"    Supply {Supply:0}" : "";
            return $"Gold {RealGold}{(WalletOn ? " (wallet)" : "")}    Act {S(() => r.CurrentAct.ToString())}    Floor {S(() => r.CurrentFloor.ToString())}    " +
                   $"Cards {deck}    Relics {relics}{fight}    Escalation {Escalation}";
        }

        /// <summary>Called every frame from the menu object (main thread).</summary>
        public static void Tick()
        {
            // Chronicle clean-up must also run with no run loaded (main menu, run just ended).
            try { ChronicleStore.Tick(); } catch (Exception e) { Warn("Chronicle store", e); }

            var r = Run;
            if (r == null) { _realGold = -1; CurrentRunId = ""; _supplyLock = -1f; return; }

            string id = S(() => r.RunId, "");
            if (id != CurrentRunId) { CurrentRunId = id; _realGold = -1; ClearRunCaches(); }

            TickWallet(r);
            TickSupplyLock();
            TickDrawSpeed();
            RefreshOwnedCache(r);
            TickAutoplay();
            EventForce.Tick();
            TickEventSnapshot();
            Modes.Tick();
            Trials.Tick();
            TimeRush.Tick();
            Settings.Tick();
            _ = OwnRaceId;   // remember the picked race before Mixed Blood widens it

            // Keep the stronghold topped up while buildings are protected.
            try
            {
                if (Cheats.NoBuildingDamage && r.StrongholdHP < r.StrongholdMaxHP) r.StrongholdHP = r.StrongholdMaxHP;
            }
            catch (Exception e) { Warn("Stronghold HP", e); }
        }

        static void ClearRunCaches()
        {
            _cardCat = null; _relicCat = null; _bldCat = null;
        }

        // ------------------------------------------------------------------ gold (Everything Free = "wallet")
        //
        // The shop breaks if prices are faked to 0, so instead: while Everything Free / Free Shopping is on,
        // you hold 99,999 gold and whatever you spend is put straight back. Your real gold is kept aside
        // (plus anything you earn) and returned when you switch it off.

        public const int WalletGold = 99999;
        static int _realGold = -1;
        public static bool WalletOn => _realGold >= 0;

        static void TickWallet(RunState r)
        {
            try
            {
                if (Cheats.GoldFree)
                {
                    int g = r.Gold;
                    if (_realGold < 0) { _realGold = g; r.Gold = WalletGold; return; }
                    if (g > WalletGold) _realGold += g - WalletGold;      // earned gold goes to your real purse
                    if (g != WalletGold) r.Gold = WalletGold;            // spent gold comes straight back
                }
                else if (_realGold >= 0)
                {
                    r.Gold = _realGold;
                    _realGold = -1;
                }
            }
            catch (Exception e) { Warn("Gold wallet", e); }
        }

        /// <summary>Your gold, not counting the Everything Free wallet.</summary>
        public static int RealGold { get { if (_realGold >= 0) return _realGold; var r = Run; try { return r == null ? 0 : r.Gold; } catch { return 0; } } }

        public static string AddGold(int delta) => SetGold(RealGold + delta);

        public static string SetGold(int value)
        {
            var r = Run;
            if (r == null) return NoRun;
            value = Math.Max(0, value);
            Remember(GoldKey, RealGold);
            try
            {
                if (_realGold >= 0) { _realGold = value; return $"Gold is now {value} (kept aside while Everything Free is on)."; }
                r.Gold = value;
                return $"Gold is now {value}.";
            }
            catch (Exception e) { Warn("SetGold", e); return "Couldn't change gold (see log)."; }
        }

        // ------------------------------------------------------------------ escalation

        public static int Escalation
        {
            get
            {
                try
                {
                    var b = Fight;
                    if (b != null && b.IsFightActive && b.Escalation != null) return b.Escalation.Stacks;
                    var r = Run;
                    return r == null ? 0 : r.PendingEscalationStacks;
                }
                catch { return 0; }
            }
        }

        public static string SetEscalation(long value)
        {
            int v = (int)Math.Clamp(value, 0, int.MaxValue);
            return AddEscalation(v - Escalation);
        }

        public static string AddEscalation(int delta)
        {
            if (InRun) Remember(EscKey, Escalation);
            try
            {
                var b = Fight;
                if (b != null && b.IsFightActive && b.Escalation != null)
                {
                    int v = Math.Max(0, b.Escalation.Stacks + delta);
                    b.Escalation.Stacks = v;
                    return $"Escalation (this fight): {v}";
                }
                var r = Run;
                if (r == null) return NoRun;
                int p = Math.Max(0, r.PendingEscalationStacks + delta);
                r.PendingEscalationStacks = p;
                return $"Escalation for the next fight: {p}";
            }
            catch (Exception e) { Warn("Escalation", e); return "Couldn't change escalation (see log)."; }
        }

        // ------------------------------------------------------------------ supply (fight resource)

        static ResourcePool Pool { get { var b = Fight; try { return b == null ? null : b.PlayerResource; } catch { return null; } } }

        public static float Supply { get { var p = Pool; try { return p == null ? 0f : p.Amount; } catch { return 0f; } } }
        public static float SupplyCap { get { var p = Pool; try { return p == null ? 0f : p.Capacity; } catch { return 0f; } } }
        public static string SupplyName { get { var p = Pool; return p == null ? "Supply" : S(() => p.DisplayName, "Supply"); } }

        public static string AddSupply(int delta)
        {
            var p = Pool;
            if (p == null || !InFight) return "Supply can only be changed during a fight.";
            Remember(SupplyKey, Supply);
            try
            {
                float amt = p.Amount;
                if (delta > 0)
                {
                    float room = p.Capacity - amt;
                    if (room < delta) p.RaiseCapacity(delta - room);   // make room so the full amount fits
                    p.Add(delta);
                }
                else
                {
                    float take = Math.Min(-delta, amt);
                    if (take > 0) p._amount = amt - take;
                }
                if (_supplyLock >= 0) _supplyLock = p.Amount;
                return $"{SupplyName}: {p.Amount:0} / {p.Capacity:0}";
            }
            catch (Exception e) { Warn("Supply", e); return "Couldn't change supply (see log)."; }
        }

        public static string SetSupply(double value)
        {
            if (!InFight) return "Fight supply only changes during a fight. Use Starting supply on the Cheats tab for later fights.";
            return AddSupply((int)Math.Round(Math.Max(0, value) - Supply));
        }

        /// <summary>Extra supply every fight starts with (a run setting, saved with the run).</summary>
        public static float StartBonus { get { var r = Run; try { return r == null ? 0f : r.BonusStartingResource; } catch { return 0f; } } }

        public static float StartSupplyTotal
        {
            get { var r = Run; try { return r == null ? 0f : RunState.FightStartSupply(r, ""); } catch { return StartBonus; } }
        }

        public static string SetStartBonus(double value)
        {
            var r = Run;
            if (r == null) return NoRun;
            Remember(StartKey, StartBonus);
            try
            {
                r.BonusStartingResource = (float)value;
                return $"Fights now start with {StartSupplyTotal:0} supply (bonus {value:0}).";
            }
            catch (Exception e) { Warn("Start supply", e); return "Couldn't change starting supply (see log)."; }
        }

        // Free Play: supply you spend comes straight back (covers anything the cost hooks miss).
        static float _supplyLock = -1f;

        static void TickSupplyLock()
        {
            if (!Cheats.SpellFree || !InFight) { _supplyLock = -1f; return; }
            var p = Pool;
            if (p == null) { _supplyLock = -1f; return; }
            try
            {
                float a = p.Amount;
                if (_supplyLock < 0 || a > _supplyLock) _supplyLock = a;
                else if (a < _supplyLock - 0.001f) p._amount = _supplyLock;
            }
            catch (Exception e) { Warn("Supply refund", e); }
        }

        // ------------------------------------------------------------------ belt speed

        public static string AddBeltSpeed(int steps) => SetBeltSpeed(Math.Round(Cheats.BeltSpeed + steps * 0.1, 2));

        /// <summary>Belt and card-draw speed multiplier. No upper limit; must stay above 0.</summary>
        public static string SetBeltSpeed(double v)
        {
            Cheats.BeltSpeed = (float)Math.Max(0.01, v);
            return $"Belt speed: {Cheats.BeltSpeed:0.##}x";
        }

        // Card draws use a per-seat timer in the fight. We watch which way it naturally moves each frame
        // and push it further in that direction (or hold it back), so draws speed up/slow down with the belt.
        static readonly Dictionary<IntPtr, float> _lastDrawTimer = new Dictionary<IntPtr, float>();
        static readonly Dictionary<IntPtr, int> _drawTimerDir = new Dictionary<IntPtr, int>();

        static void TickDrawSpeed()
        {
            var bc = Fight;
            if (bc == null || !InFight) { _lastDrawTimer.Clear(); _drawTimerDir.Clear(); return; }
            try
            {
                var rows = bc._seatRows;
                if (rows == null) return;
                float m = Cheats.BeltSpeed;
                for (int i = 0; i < rows.Length; i++)
                {
                    var seat = rows[i];
                    if (seat == null) continue;
                    IntPtr key = seat.Pointer;
                    float cur = seat.DrawTimer;
                    if (_lastDrawTimer.TryGetValue(key, out float last))
                    {
                        float nat = cur - last;
                        if (nat != 0f && Math.Abs(nat) < 0.5f)          // ignore resets after a draw
                        {
                            _drawTimerDir.TryGetValue(key, out int votes);
                            votes = Math.Clamp(votes + Math.Sign(nat), -30, 30);
                            _drawTimerDir[key] = votes;
                            if (Math.Abs(m - 1f) > 0.001f && Math.Abs(votes) >= 5 && Math.Sign(nat) == Math.Sign(votes))
                            {
                                cur += nat * (m - 1f);
                                seat.DrawTimer = cur;
                            }
                        }
                    }
                    _lastDrawTimer[key] = cur;
                }
            }
            catch (Exception e) { Warn("Draw speed", e); }
        }

        // ------------------------------------------------------------------ mixed races (keeps other races' content)

        static string[] AllRaceIds()
        {
            var ids = new List<string>();
            foreach (RaceChoice rc in Enum.GetValues(typeof(RaceChoice)))
            {
                try { var id = RaceChoices.IdOf(rc); if (!string.IsNullOrEmpty(id)) ids.Add(id); } catch { }
            }
            return ids.ToArray();
        }

        static HashSet<string> ContentRaces(RunState r)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { set.Add(r.Race.RaceId); } catch { }
            try { var arr = r.Race.ContentRaceIds; if (arr != null) for (int i = 0; i < arr.Length; i++) set.Add(arr[i]); } catch { }
            return set;
        }

        public static bool IsMixed(RunState r)
        {
            try { return RunRules.Blends(r); } catch { return false; }
        }

        /// <summary>
        /// Turns on the game's own "Mixed Blood" rule for this run with every race, the same thing a custom
        /// mixed-race run does. Without it the game deletes other races' cards, relics and buildings
        /// when a fight starts or the save loads.
        /// </summary>
        public static bool EnsureMixedBlood(RunState r, out string note)
        {
            note = "";
            if (r == null) return false;
            if (_mixedRun == CurrentRunId && IsMixed(r)) return true;
            try
            {
                var setup = r.Setup;
                if (setup == null)
                {
                    setup = (RunSetup)Activator.CreateInstance(typeof(RunSetup));
                    r.Setup = setup;
                }
                if (setup.Rules == null) setup.Rules = new Il2CppSystem.Collections.Generic.List<string>();
                if (setup.MixedRaces == null) setup.MixedRaces = new Il2CppSystem.Collections.Generic.List<string>();
                string mb = RunRules.MixedBlood;
                if (!setup.Rules.Contains(mb)) setup.Rules.Add(mb);
                foreach (var id in AllRaceIds()) if (!setup.MixedRaces.Contains(id)) setup.MixedRaces.Add(id);

                RunRules.WidenRace(r);
                if (!IsMixed(r))
                {
                    // Some builds only blend in custom runs.
                    try { setup.Mode = RunSetup.CustomMode; } catch { }
                    RunRules.WidenRace(r);
                }
                ClearRunCaches();
                bool ok = IsMixed(r);
                if (ok) _mixedRun = CurrentRunId;
                Plugin.Logger.LogInfo($"[Game] Mixed Blood on: {ok}. Content races now: {string.Join(", ", ContentRaces(r))}");
                note = ok ? " Mixed Blood is now on for this run so the game keeps it." : " (Couldn't turn on Mixed Blood; it may disappear after a fight.)";
                return ok;
            }
            catch (Exception e) { Warn("Mixed Blood", e); note = " (Couldn't turn on Mixed Blood; see log.)"; return false; }
        }

        static string _mixedRun = null;

        static bool IsForeignRace(RunState r, string raceId)
        {
            if (string.IsNullOrEmpty(raceId)) return false;
            return !ContentRaces(r).Contains(raceId);
        }

        // ------------------------------------------------------------------ cards

        static List<MenuEntry> _cardCat;

        static CardContentContext Ctx()
        {
            try { var r = Run; return r == null ? null : r.Race.CardContext; }
            catch (Exception e) { Warn("Race.CardContext", e); return null; }
        }

        static CardDefinition BuildCard(string id)
        {
            try { return CardCatalog.Build(id, Ctx()); }
            catch (Exception e) { Warn("CardCatalog.Build " + id, e); return null; }
        }

        public static string CardName(CardDefinition c) => S(() => c.DisplayName, S(() => c.CatalogId));

        static string CardDetail(CardDefinition c)
        {
            string d = S(() => c.Type.ToString(), "") + "  " + S(() => c.Rarity.ToString(), "") + "  cost " + S(() => c.Cost.ToString());
            try { if (c.BuildingTarget != null) d += "  (building)"; } catch { }
            return d;
        }

        static bool IsUpgraded(RunState r, CardDefinition c)
        {
            try { if (c.TemperUpgraded) return true; } catch { }
            try { return r.IsCardUpgraded(c); } catch { return false; }
        }

        public static List<MenuEntry> CardCatalogList(bool refresh)
        {
            if (_cardCat != null && !refresh) return _cardCat;
            var list = new List<MenuEntry>();
            var seen = new HashSet<string>();
            var r = Run;
            if (r == null) return list;
            try { CardCatalog.EnsureIndex(); } catch (Exception e) { Warn("CardCatalog.EnsureIndex", e); }
            var ctx = Ctx();
            bool mixed = IsMixed(r);
            try
            {
                foreach (var b in CardCatalog._all)
                {
                    if (b == null) continue;
                    CardDefinition c = null;
                    try { c = CardCatalog.BuildTagged(b, ctx); } catch { }
                    if (c == null) continue;
                    string id = S(() => c.CatalogId, "");
                    if (id.Length == 0 || !seen.Add(id)) continue;
                    bool canUp = false, foreign = false;
                    try { canUp = CardUpgrades.Has(id); } catch { }
                    try { foreign = !mixed && RunSave.IsForeignRaceCard(c, r.Race); } catch { }
                    string race = CardRace(c);
                    list.Add(new MenuEntry { Id = id, Name = CardName(c), Detail = CardDetail(c) + (race.Length > 0 ? "  " + race : "") + (foreign ? "  other race" : ""), CanUpgrade = canUp, Foreign = foreign, Race = race });
                }
            }
            catch (Exception e) { Warn("Card catalog", e); }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _cardCat = list;
            if (list.Count == 0) Plugin.Logger.LogWarning("[Game] Card catalog came back empty.");
            return list;
        }

        public static List<MenuEntry> DeckList()
        {
            var list = new List<MenuEntry>();
            var r = Run;
            if (r == null) return list;
            try
            {
                foreach (var c in r.Deck)
                {
                    if (c == null) continue;
                    string id = S(() => c.CatalogId, "");
                    bool canUp = false;
                    try { canUp = CardUpgrades.Has(id); } catch { }
                    list.Add(new MenuEntry { Id = id, Name = CardName(c), Detail = CardDetail(c), Obj = c, Upgraded = IsUpgraded(r, c), CanUpgrade = canUp });
                }
            }
            catch (Exception e) { Warn("Deck list", e); }
            return list;
        }

        public static string AddCard(string id, bool upgraded)
        {
            var r = Run;
            if (r == null) return NoRun;
            var c = BuildCard(id);
            if (c == null) return "Couldn't create that card (see BepInEx log).";
            string note = "";
            bool foreign = false;
            try { foreign = RunSave.IsForeignRaceCard(c, r.Race); } catch { }
            if (foreign)
            {
                EnsureMixedBlood(r, out note);
                var again = BuildCard(id);   // rebuild with the widened race so it's the game's own version
                if (again != null) c = again;
            }
            try { r.Deck.Add(c); } catch (Exception e) { Warn("Deck.Add", e); return "Couldn't add the card (see log)."; }
            string extra = "";
            if (upgraded) extra = UpgradeCardCore(r, c) ? " (upgraded)" : " (no upgrade exists for it)";
            return $"Added {CardName(c)}{extra} to your deck.{note}";
        }

        static bool UpgradeCardCore(RunState r, CardDefinition c)
        {
            if (IsUpgraded(r, c)) return true;
            try { if (r.TemperCard(c)) return true; } catch (Exception e) { Warn("RunState.TemperCard", e); }
            try
            {
                if (CardUpgrades.Apply(c))
                {
                    try { r.UpgradedCards.Add(c); } catch { }
                    try { c.TemperUpgraded = true; } catch { }
                    return true;
                }
            }
            catch (Exception e) { Warn("CardUpgrades.Apply", e); }
            return false;
        }

        public static string UpgradeCard(MenuEntry e)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (!(e.Obj is CardDefinition c)) return "That card is gone; press Refresh.";
            return UpgradeCardCore(r, c) ? $"Upgraded {e.Name}." : $"{e.Name} has no upgrade.";
        }

        /// <summary>Upgrades can't be undone in the game, so "downgrade" swaps the card for a fresh base copy.</summary>
        public static string DowngradeCard(MenuEntry e)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (!(e.Obj is CardDefinition c)) return "That card is gone; press Refresh.";
            var fresh = BuildCard(e.Id);
            if (fresh == null) return "Couldn't create a base copy (see log).";
            try
            {
                int i = r.Deck.IndexOf(c);
                if (i < 0) return "That card is no longer in your deck.";
                r.Deck[i] = fresh;
                try { r.UpgradedCards.Remove(c); } catch { }
                return $"{e.Name} is back to its base version.";
            }
            catch (Exception ex) { Warn("Downgrade", ex); return "Couldn't downgrade (see log)."; }
        }

        public static string RemoveCard(MenuEntry e)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (!(e.Obj is CardDefinition c)) return "That card is gone; press Refresh.";
            try
            {
                bool ok = r.Deck.Remove(c);
                try { r.UpgradedCards.Remove(c); } catch { }
                return ok ? $"Removed {e.Name} from your deck." : "That card was already gone.";
            }
            catch (Exception ex) { Warn("RemoveCard", ex); return "Couldn't remove (see log)."; }
        }

        // ------------------------------------------------------------------ races (from the building sets)

        static List<BuildingCatalogs.BuildingSet> _sets;
        static List<BuildingCatalogs.BuildingSet> Sets()
        {
            if (_sets != null) return _sets;
            _sets = new List<BuildingCatalogs.BuildingSet>();
            try { _sets.Add(BuildingCatalogs.CreateBloomwarden()); } catch (Exception e) { Warn("CreateBloomwarden", e); }
            try { _sets.Add(BuildingCatalogs.CreateIronConcord()); } catch (Exception e) { Warn("CreateIronConcord", e); }
            try { _sets.Add(BuildingCatalogs.CreateHollowChoir()); } catch (Exception e) { Warn("CreateHollowChoir", e); }
            return _sets;
        }

        static IEnumerable<string> RaceIds()
        {
            foreach (var s in Sets())
            {
                string id = S(() => s.RaceId, "");
                if (id.Length > 0) yield return id;
            }
        }

        // ------------------------------------------------------------------ relics

        static List<MenuEntry> _relicCat;
        static bool _relicCatAll;

        public static string RelicName(RelicDefinition d) => S(() => d.DisplayName, S(() => d.Id));
        static string RelicDetail(RelicDefinition d) => S(() => d.Rarity.ToString(), "") + "  " + S(() => d.RaceId, "neutral");

        public static List<MenuEntry> RelicsOwned()
        {
            var list = new List<MenuEntry>();
            var r = Run;
            if (r == null) return list;
            try
            {
                foreach (var d in r.Relics._relics)
                    if (d != null) list.Add(new MenuEntry { Id = S(() => d.Id, ""), Name = RelicName(d), Detail = RelicDetail(d), Obj = d });
            }
            catch (Exception e) { Warn("Relic list", e); }
            return list;
        }

        public static List<MenuEntry> RelicCatalogList(bool allRaces, bool refresh)
        {
            if (_relicCat != null && !refresh && _relicCatAll == allRaces) return _relicCat;
            var list = new List<MenuEntry>();
            var seen = new HashSet<string>();
            var r = Run;
            if (r == null) return list;

            void Add(RelicDefinition d)
            {
                if (d == null) return;
                string id = S(() => d.Id, "");
                if (id.Length == 0 || !seen.Add(id)) return;
                string race = S(() => d.RaceId, "");
                bool foreign = IsForeignRace(r, race);
                list.Add(new MenuEntry { Id = id, Name = RelicName(d), Detail = RelicDetail(d) + (foreign ? "  other race" : ""), Obj = d, Race = race, Foreign = foreign });
            }

            try { foreach (var d in RelicCatalog.BuildAllFor(r.Race)) Add(d); }
            catch (Exception e) { Warn("RelicCatalog.BuildAllFor", e); }
            if (allRaces)
                foreach (var rid in RaceIds())
                {
                    try { foreach (var d in RelicCatalog.BuildAllForRace(rid)) Add(d); }
                    catch (Exception e) { Warn("RelicCatalog.BuildAllForRace " + rid, e); }
                }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _relicCat = list; _relicCatAll = allRaces;
            return list;
        }

        public static string AddRelic(MenuEntry e)
        {
            var r = Run;
            if (r == null) return NoRun;
            var src = e.Obj as RelicDefinition;
            if (src == null) return "Press Refresh and try again.";

            // Build a fresh copy so the same relic can be added more than once.
            RelicDefinition def = null;
            try { def = RelicCatalog.Build(S(() => src.RaceId, ""), e.Id); } catch { }
            if (def == null) try { def = RelicCatalog.BuildFor(r.Race, e.Id); } catch { }
            if (def == null) def = src;

            string note = "";
            string raceId = S(() => def.RaceId, "");
            if (IsForeignRace(r, raceId))
            {
                EnsureMixedBlood(r, out note);
                try { var again = RelicCatalog.BuildFor(r.Race, e.Id); if (again != null) def = again; } catch { }
            }
            try
            {
                r.Relics.Add(def);
                if (Cheats.RelicPickupEffect) { try { def.OnAcquired(r); } catch (Exception ex) { Warn("Relic.OnAcquired", ex); } }
                try { r.Relics.Recompute(); } catch { }
                return $"Added relic {e.Name}.{note}";
            }
            catch (Exception ex) { Warn("AddRelic", ex); return "Couldn't add the relic (see log)."; }
        }

        public static string RemoveRelic(MenuEntry e)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (!(e.Obj is RelicDefinition d)) return "Press Refresh and try again.";
            try { r.Relics.Remove(d); try { r.Relics.Recompute(); } catch { } return $"Removed relic {e.Name}."; }
            catch (Exception ex) { Warn("RemoveRelic", ex); return "Couldn't remove the relic (see log)."; }
        }

        // ------------------------------------------------------------------ buildings (the run's Codex)

        static List<MenuEntry> _bldCat;

        public static string BuildingName(BuildingDefinition d) => S(() => d.DisplayName, S(() => d.CatalogId));

        public static List<MenuEntry> BuildingsOwned()
        {
            var list = new List<MenuEntry>();
            var r = Run;
            if (r == null) return list;
            try
            {
                foreach (var d in r.Codex._unlocked)
                {
                    if (d == null) continue;
                    int tier = Overhauls.Get(d);
                    int bps = 0;
                    try { if (r.Codex._appliedBlueprints.TryGetValue(d, out var set)) bps = set.Count - (tier > 0 ? 1 : 0); } catch { }
                    string det = S(() => d.Rarity.ToString(), "");
                    if (bps > 0) det += $"  {bps} blueprint{(bps == 1 ? "" : "s")}";
                    if (tier > 0) det += $"  overhaul {tier}";
                    list.Add(new MenuEntry { Id = S(() => d.CatalogId, ""), Name = BuildingName(d), Detail = det, Obj = d });
                }
            }
            catch (Exception e) { Warn("Building list", e); }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        public static List<MenuEntry> BuildingCatalogList(bool refresh)
        {
            var r = Run;
            if (r == null) return new List<MenuEntry>();
            if (_bldCat == null || refresh)
            {
                var list = new List<MenuEntry>();
                var seen = new HashSet<string>();
                var dir = Director;
                foreach (var set in Sets())
                {
                    string race = S(() => set.RaceId, "");
                    try
                    {
                        foreach (var d in set.All)
                        {
                            if (d == null) continue;
                            string id = S(() => d.CatalogId, "");
                            if (id.Length == 0 || !seen.Add(id)) continue;
                            // Prefer the game's own copy of the building so blueprints/overhauls line up.
                            BuildingDefinition live = RaceBuilding(r, id);
                            if (live == null) try { if (dir != null) live = dir.FindBuildingDef(id); } catch { }
                            var use = live ?? d;
                            bool foreign = RaceBuilding(r, id) == null;
                            list.Add(new MenuEntry { Id = id, Name = BuildingName(use), Detail = race + "  " + S(() => d.Rarity.ToString(), "") + (foreign ? "  other race" : ""), Obj = use, Race = race, Foreign = foreign });
                        }
                    }
                    catch (Exception e) { Warn("Building set " + race, e); }
                }
                list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                _bldCat = list;
            }
            var owned = new HashSet<string>(BuildingsOwned().Select(x => x.Id));
            foreach (var e in _bldCat) e.Owned = owned.Contains(e.Id);
            return _bldCat;
        }

        /// <summary>The run race's own copy of a building (after Mixed Blood this includes other races).</summary>
        static BuildingDefinition RaceBuilding(RunState r, string catalogId)
        {
            try
            {
                foreach (var d in r.Race.Buildings)
                    if (d != null && S(() => d.CatalogId, "") == catalogId) return d;
            }
            catch { }
            return null;
        }

        public static string AddBuilding(MenuEntry e)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (!(e.Obj is BuildingDefinition d)) return "Press Refresh and try again.";
            string note = "";
            if (RaceBuilding(r, e.Id) == null)
            {
                EnsureMixedBlood(r, out note);
                var live = RaceBuilding(r, e.Id);
                if (live != null) d = live;
            }
            try
            {
                bool ok = r.Codex.UnlockWithoutDiscovery(d);
                _bldCat = null;
                return ok ? $"Added building {e.Name}.{note}" : $"You already have {e.Name}.";
            }
            catch (Exception ex) { Warn("AddBuilding", ex); return "Couldn't add the building (see log)."; }
        }

        public static string RemoveBuilding(MenuEntry e)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (!(e.Obj is BuildingDefinition d)) return "Press Refresh and try again.";
            try
            {
                var c = r.Codex;
                bool ok = c._unlocked.Remove(d);
                try { c._unlockedInIdOrder.Remove(d); } catch { }
                try { c._unlockedInIdOrderRevision = -1; } catch { }
                try { c.Changed(); } catch { }
                return ok ? $"Removed building {e.Name}." : $"{e.Name} was already gone.";
            }
            catch (Exception ex) { Warn("RemoveBuilding", ex); return "Couldn't remove the building (see log)."; }
        }

        // ------------------------------------------------------------------ blueprints

        static bool _bpSeeded;

        /// <summary>The game fills its blueprint/overhaul tables lazily (first shop visit). Make sure they're filled.</summary>
        static void EnsureBlueprintData()
        {
            if (_bpSeeded) return;
            _bpSeeded = true;
            try { BlueprintRoster.SeedAll(); } catch (Exception e) { Warn("BlueprintRoster.SeedAll", e); }
            try { BlueprintRegistry.EnsureSeeded(); } catch (Exception e) { Warn("BlueprintRegistry.EnsureSeeded", e); }
            try { if (BuildingUpgrades.Count == 0) BuildingUpgrades.RegisterAll(); } catch (Exception e) { Warn("BuildingUpgrades.RegisterAll", e); }
            try { if (BlueprintUpgrades.Count == 0) BlueprintUpgrades.RegisterAll(); } catch (Exception e) { Warn("BlueprintUpgrades.RegisterAll", e); }
            try
            {
                var keys = new List<string>();
                foreach (var k in BlueprintRegistry._byBuildingId.Keys) { keys.Add(k); if (keys.Count >= 6) break; }
                Plugin.Logger.LogInfo($"[Game] Blueprint table: {BlueprintRegistry._byBuildingId.Count} buildings (e.g. {string.Join(", ", keys)}), overhauls: {BuildingUpgrades.Count}");
            }
            catch { }
        }

        static string Norm(string s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        /// <summary>Every name the game might use for this building.</summary>
        internal static List<string> NamesOf(BuildingDefinition d)
        {
            var l = new List<string>();
            void Add(Func<string> f) { try { var v = f(); if (!string.IsNullOrEmpty(v) && !l.Contains(v)) l.Add(v); } catch { } }
            Add(() => d.CatalogId); Add(() => d._catalogId); Add(() => d.name); Add(() => d.DisplayName); Add(() => d.TextKey);
            return l;
        }

        static readonly Dictionary<string, string> _bpKeyCache = new Dictionary<string, string>();

        /// <summary>The key the blueprint table uses for this building (or null if it has none).</summary>
        internal static string BpKey(BuildingDefinition d)
        {
            if (d == null) return null;
            EnsureBlueprintData();
            var names = NamesOf(d);
            string cacheKey = names.Count > 0 ? names[0] : "";
            if (_bpKeyCache.TryGetValue(cacheKey, out var hit)) return hit;
            string found = null;
            try
            {
                var dict = BlueprintRegistry._byBuildingId;
                foreach (var n in names) if (dict.ContainsKey(n)) { found = n; break; }
                if (found == null)
                {
                    var norms = names.Select(Norm).Where(x => x.Length > 0).ToList();
                    foreach (var k in dict.Keys)
                    {
                        string nk = Norm(k);
                        if (norms.Any(n => n == nk || nk.EndsWith(n) || n.EndsWith(nk))) { found = k; break; }
                    }
                }
            }
            catch (Exception e) { Warn("Blueprint key", e); }
            if (found == null) Plugin.Logger.LogInfo($"[Game] No blueprint entry for building names: {string.Join(" / ", names)}");
            _bpKeyCache[cacheKey] = found;
            return found;
        }

        static string BpName(string buildingId, string baseEffectId)
        {
            try
            {
                if (BlueprintRegistry._byBuildingId.TryGetValue(buildingId, out var lst))
                    foreach (var en in lst)
                        if (en.EffectId == baseEffectId) return S(() => en.VariantName, S(() => en.VariantId, baseEffectId));
            }
            catch { }
            return baseEffectId;
        }

        static string TierId(string baseId) { try { return baseId + Codex.UpgradedTierSuffix; } catch { return baseId + "+"; } }

        /// <summary>Blueprints that exist for this building.</summary>
        public static List<MenuEntry> BlueprintCatalog(BuildingDefinition def)
        {
            var list = new List<MenuEntry>();
            if (def == null) return list;
            string bid = BpKey(def);
            if (bid == null) return list;
            try
            {
                if (BlueprintRegistry._byBuildingId.TryGetValue(bid, out var lst))
                    foreach (var en in lst)
                    {
                        string id = S(() => en.EffectId, "");
                        if (id.Length == 0) continue;
                        bool tier = false;
                        try { tier = BlueprintUpgrades.HasTier(id); } catch { }
                        list.Add(new MenuEntry
                        {
                            Id = id,
                            Name = S(() => en.VariantName, S(() => en.VariantId, id)),
                            Detail = S(() => en.Rarity.ToString(), "") + (tier ? "  can be upgraded" : ""),
                            CanUpgrade = tier
                        });
                    }
            }
            catch (Exception e) { Warn("Blueprint catalog", e); }
            return list;
        }

        /// <summary>Blueprints currently on this building (the overhaul is shown separately).</summary>
        public static List<MenuEntry> BlueprintsApplied(BuildingDefinition def)
        {
            var list = new List<MenuEntry>();
            var r = Run;
            if (r == null || def == null) return list;
            string bid = BpKey(def) ?? "";
            try
            {
                if (!r.Codex._appliedBlueprints.TryGetValue(def, out var set)) return list;
                foreach (var id in set)
                {
                    bool refit = false, up = false;
                    try { refit = Codex.IsRefitEffectId(id); } catch { }
                    if (refit) continue;
                    try { up = Codex.IsUpgradedTierEffectId(id); } catch { }
                    string baseId = id;
                    if (up) try { baseId = Codex.BaseEffectIdOf(id); } catch { }
                    bool canUp = false;
                    if (!up) try { canUp = BlueprintUpgrades.HasTier(id); } catch { }
                    list.Add(new MenuEntry
                    {
                        Id = id,
                        Name = BpName(bid, baseId) + (up ? " (upgraded)" : ""),
                        Detail = up ? "upgraded" : (canUp ? "can be upgraded" : ""),
                        Upgraded = up,
                        CanUpgrade = canUp,
                        Obj = baseId
                    });
                }
            }
            catch (Exception e) { Warn("Applied blueprints", e); }
            return list;
        }

        internal static bool RemoveEffectRaw(Codex c, BuildingDefinition def, string effectId)
        {
            try
            {
                if (c._appliedBlueprints.TryGetValue(def, out var set)) return set.Remove(effectId);
            }
            catch (Exception e) { Warn("Remove blueprint", e); }
            return false;
        }

        internal static bool AddEffectRaw(Codex c, BuildingDefinition def, string effectId)
        {
            try
            {
                if (!c._appliedBlueprints.TryGetValue(def, out var set))
                {
                    set = new Il2CppSystem.Collections.Generic.HashSet<string>();
                    c._appliedBlueprints.Add(def, set);
                }
                return set.Add(effectId);
            }
            catch (Exception e) { Warn("Add blueprint", e); return false; }
        }

        public static string AddBlueprint(BuildingDefinition def, string baseId, bool upgraded)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (def == null) return "Pick one of your buildings first.";
            var c = r.Codex;
            string tierId = TierId(baseId);
            string want = upgraded ? tierId : baseId;
            string other = upgraded ? baseId : tierId;
            try
            {
                RemoveEffectRaw(c, def, other);
                bool ok = false;
                try { ok = c.ApplyBlueprint(def, want, false); } catch (Exception e) { Warn("Codex.ApplyBlueprint", e); }
                if (!ok) ok = AddEffectRaw(c, def, want);
                try { c.Changed(); } catch { }
                int n = SyncEtches(r, def, new[] { other }, want);
                string name = BpName(BpKey(def) ?? "", baseId);
                return ok ? $"Added blueprint {name}{(upgraded ? " (upgraded)" : "")} to {BuildingName(def)}.{EtchNote(n)} Takes effect next fight."
                          : $"{BuildingName(def)} already has {name}.{EtchNote(n)}";
            }
            catch (Exception e) { Warn("AddBlueprint", e); return "Couldn't add the blueprint (see log)."; }
        }

        public static string RemoveBlueprint(BuildingDefinition def, MenuEntry e)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (def == null) return "Pick one of your buildings first.";
            bool ok = RemoveEffectRaw(r.Codex, def, e.Id);
            try { r.Codex.Changed(); } catch { }
            int n = SyncEtches(r, def, new[] { e.Id }, null);
            return ok ? $"Removed {e.Name} from {BuildingName(def)}.{EtchNote(n)}" : "That blueprint was already gone.";
        }

        // ------------------------------------------------------------------ map

        public static List<List<NodeInfo>> MapFloors()
        {
            var floors = new List<List<NodeInfo>>();
            var r = Run;
            if (r == null) return floors;
            try
            {
                var map = r.Map;
                if (map == null) return floors;
                var byFloor = new SortedDictionary<int, List<NodeInfo>>();
                int cur = r.CurrentNodeId;
                foreach (var n in map.Nodes)
                {
                    if (n == null) continue;
                    var info = new NodeInfo { Node = n, Id = n.Id, Floor = n.Floor, Label = S(() => n.Type.ToString()), Current = n.Id == cur };
                    try { info.Visited = r.VisitedNodeIds.Contains(n.Id); } catch { }
                    if (!byFloor.TryGetValue(n.Floor, out var l)) byFloor[n.Floor] = l = new List<NodeInfo>();
                    l.Add(info);
                }
                foreach (var kv in byFloor)
                {
                    kv.Value.Sort((a, b) => a.Node.Column.CompareTo(b.Node.Column));
                    floors.Add(kv.Value);
                }
            }
            catch (Exception e) { Warn("Map", e); }
            return floors;
        }

        public static string GoTo(NodeInfo n)
        {
            var d = Director;
            if (d == null || Run == null) return NoRun;
            if (InFight) return "Finish or leave the current fight first.";
            try { d.EnterNode(n.Node); return $"Going to floor {n.Floor + 1}: {n.Label}."; }
            catch (Exception e) { Warn("EnterNode", e); return "Couldn't travel there (see log)."; }
        }

        // ------------------------------------------------------------------ teams (who is "the player")

        static int _playerTeam = int.MinValue;
        static BepInEx.Configuration.ConfigEntry<string> _teamCfg;

        public static string[] TeamNames
        {
            get { try { return Enum.GetNames(typeof(TugOfWar.Core.Team)); } catch { return new string[0]; } }
        }

        public static string PlayerTeamName
        {
            get
            {
                int v = PlayerTeamValue;
                try { return Enum.GetName(typeof(TugOfWar.Core.Team), v) ?? v.ToString(); } catch { return v.ToString(); }
            }
        }

        public static int PlayerTeamValue
        {
            get
            {
                if (_playerTeam != int.MinValue) return _playerTeam;
                if (_teamCfg == null) _teamCfg = Plugin.Cfg.Bind("General", "PlayerTeam", "", "Which Team value is you (leave empty to auto-detect).");
                var names = TeamNames;
                string pick = _teamCfg.Value;
                if (string.IsNullOrEmpty(pick) || !names.Contains(pick))
                {
                    string[] prefer = { "Player", "Ally", "Allies", "Friendly", "Left", "Home", "Own", "Blue", "Hero", "Us" };
                    pick = names.FirstOrDefault(n => prefer.Any(p => n.Equals(p, StringComparison.OrdinalIgnoreCase)))
                           ?? names.FirstOrDefault(n => prefer.Any(p => n.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0))
                           ?? names.FirstOrDefault();
                }
                try { _playerTeam = pick == null ? 0 : Convert.ToInt32(Enum.Parse(typeof(TugOfWar.Core.Team), pick)); } catch { _playerTeam = 0; }
                Plugin.Logger.LogInfo($"[Game] Team values: {string.Join(", ", names)}. Treating '{pick}' as the player.");
                return _playerTeam;
            }
        }

        public static void CyclePlayerTeam()
        {
            var names = TeamNames;
            if (names.Length == 0) return;
            int i = Array.IndexOf(names, PlayerTeamName);
            string next = names[(i + 1 + names.Length) % names.Length];
            if (_teamCfg == null) _teamCfg = Plugin.Cfg.Bind("General", "PlayerTeam", "", "Which Team value is you (leave empty to auto-detect).");
            _teamCfg.Value = next;
            _playerTeam = int.MinValue;
            DevMenu.Toast("Player team set to " + PlayerTeamName);
        }

        public static bool IsPlayerTeam(object team)
        {
            try { return team != null && Convert.ToInt32(team) == PlayerTeamValue; } catch { return false; }
        }

        // ------------------------------------------------------------------ owned buildings (for co-op hooks)

        static HashSet<string> _owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static float _ownedNext;

        static void RefreshOwnedCache(RunState r)
        {
            if (!Cheats.CoopSynergies || Clock < _ownedNext) return;
            _ownedNext = Clock + 1f;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { foreach (var d in r.Codex._unlocked) if (d != null) foreach (var n in NamesOf(d)) set.Add(n); } catch { }
            _owned = set;
        }

        /// <summary>Read by the co-op hooks (any thread): do you own a building by this id?</summary>
        public static bool OwnsBuilding(string id) => !string.IsNullOrEmpty(id) && _owned.Contains(id);

        // ------------------------------------------------------------------ fight tools

        public static string InstantWin()
        {
            var bc = Fight;
            if (bc == null || !InFight) return "Only works during a fight.";
            try { bc.ForceVictory(); return "Victory!"; }
            catch (Exception e)
            {
                Warn("ForceVictory", e);
                try { TugOfWar.Core.PeQa.WinFight(); return "Victory!"; } catch (Exception e2) { Warn("PeQa.WinFight", e2); }
                return "Couldn't force the win (see log).";
            }
        }

        public static string SpawnEnemyWave()
        {
            var bc = Fight;
            if (bc == null || !InFight) return "Only works during a fight.";
            try { bc.FireEnemyReinforcementWave(); return "Enemy reinforcement wave sent."; }
            catch (Exception e) { Warn("Reinforcement wave", e); return "Couldn't spawn a wave (see log)."; }
        }

        /// <summary>Kills units (never buildings). lane: 0 = Lane A, 1 = Lane B, -1 = both.</summary>
        public static string Nuke(int lane, bool enemies, bool players) => Nuke(lane, enemies, players, Cheats.NukeSparesYards);

        public static string Nuke(int lane, bool enemies, bool players, bool spareYards)
        {
            if (!InFight) return "Only works during a fight.";
            if (!enemies && !players) return "Pick enemy units, your units, or both first.";
            int killed = 0, spared = 0;
            try
            {
                foreach (var u in Il2Reflect.FindAll<TugOfWar.Units.UnitInstance>())
                {
                    try
                    {
                        if (u == null || u.IsDead) continue;
                        bool mine = IsPlayerTeam(u.Team);
                        if (mine ? !players : !enemies) continue;
                        if (lane >= 0 && u.LaneIndex != lane) continue;
                        if (spareYards)
                        {
                            var tile = BattleGrid.WorldToTile(u.WorldPosition);
                            if (BattleGrid.IsInPlayerYard(tile.x) || BattleGrid.IsInEnemyYard(tile.x)) { spared++; continue; }
                        }
                        u.Die();
                        killed++;
                    }
                    catch { }
                }
            }
            catch (Exception e) { Warn("Nuke", e); return "Nuke failed (see log)."; }
            string where = lane < 0 ? "both lanes" : lane == 0 ? "Lane A" : "Lane B";
            return $"Nuked {killed} unit{(killed == 1 ? "" : "s")} in {where}." + (spared > 0 ? $" Spared {spared} inside the yards." : "");
        }

        // ------------------------------------------------------------------ etches (buildings pre-built in your yard)

        public class EtchInfo
        {
            public EtchedBuilding Etch;
            public BuildingDefinition Def;
            public string Name, Detail;
        }

        static BuildingDefinition EtchDef(RunState r, string buildingName)
        {
            try { var d = RunYard.RosterBuilding(r, buildingName); if (d != null) return d; } catch { }
            try { var d = WorkshopScreen.FindBuildingDef(r, buildingName); if (d != null) return d; } catch { }
            return null;
        }

        public static List<EtchInfo> Etches()
        {
            var list = new List<EtchInfo>();
            var r = Run;
            if (r == null) return list;
            try
            {
                if (r.EtchedBuildings == null) return list;
                foreach (var eb in r.EtchedBuildings)
                {
                    if (eb == null) continue;
                    var def = EtchDef(r, S(() => eb.BuildingName, ""));
                    int bps = 0;
                    bool refit = false;
                    try
                    {
                        foreach (var id in eb.EffectIds)
                        {
                            bool isRefit = false;
                            try { isRefit = Codex.IsRefitEffectId(id); } catch { }
                            if (isRefit) refit = true; else bps++;
                        }
                    }
                    catch { }
                    list.Add(new EtchInfo
                    {
                        Etch = eb,
                        Def = def,
                        Name = def != null ? BuildingName(def) : S(() => eb.BuildingName),
                        Detail = $"tile {S(() => eb.TileX.ToString())},{S(() => eb.TileY.ToString())}   {bps} blueprint{(bps == 1 ? "" : "s")}{(refit ? "   overhauled" : "")}   paid {S(() => eb.PaidGold.ToString())}g"
                    });
                }
            }
            catch (Exception e) { Warn("Etch list", e); }
            return list;
        }

        public static List<MenuEntry> EtchBlueprints(EtchInfo ei)
        {
            var list = new List<MenuEntry>();
            if (ei?.Etch == null) return list;
            string bid = ei.Def != null ? (BpKey(ei.Def) ?? "") : "";
            try
            {
                foreach (var id in ei.Etch.EffectIds)
                {
                    bool refit = false, up = false;
                    try { refit = Codex.IsRefitEffectId(id); } catch { }
                    if (refit) continue;
                    try { up = Codex.IsUpgradedTierEffectId(id); } catch { }
                    string baseId = id;
                    if (up) try { baseId = Codex.BaseEffectIdOf(id); } catch { }
                    bool canUp = false;
                    if (!up) try { canUp = BlueprintUpgrades.HasTier(id); } catch { }
                    list.Add(new MenuEntry { Id = id, Name = BpName(bid, baseId) + (up ? " (upgraded)" : ""), Detail = up ? "upgraded" : (canUp ? "can be upgraded" : ""), Upgraded = up, CanUpgrade = canUp, Obj = baseId });
                }
            }
            catch (Exception e) { Warn("Etch blueprints", e); }
            return list;
        }

        public static string EtchSetBlueprint(EtchInfo ei, string baseId, bool add, bool upgraded)
        {
            if (ei?.Etch == null) return "Pick an etch first.";
            var r = Run;
            if (r == null) return NoRun;
            if (ei.Def != null)
            {
                // Blueprints belong to the building: change it on the building itself and on every etch of it.
                var cdef = CodexDefFor(r, ei.Def) ?? ei.Def;
                return add ? AddBlueprint(cdef, baseId, upgraded) : RemoveBlueprintBase(cdef, baseId);
            }
            try
            {
                var ids = ei.Etch.EffectIds;
                if (ids == null) { ids = new Il2CppSystem.Collections.Generic.List<string>(); ei.Etch.EffectIds = ids; }
                string tier = TierId(baseId);
                ids.Remove(baseId);
                ids.Remove(tier);
                if (add) ids.Add(upgraded ? tier : baseId);
                string name = BpName(ei.Def != null ? (BpKey(ei.Def) ?? "") : "", baseId);
                return add ? $"{ei.Name} etch: {name}{(upgraded ? " (upgraded)" : "")} set." : $"{ei.Name} etch: removed {name}.";
            }
            catch (Exception e) { Warn("Etch blueprint", e); return "Couldn't change the etch (see log)."; }
        }

        public static int EtchOverhaulTier(EtchInfo ei)
        {
            if (ei?.Etch == null || ei.Def == null) return 0;
            try
            {
                string refit = Codex.RefitEffectIdOf(ei.Def);
                if (string.IsNullOrEmpty(refit) || !ei.Etch.EffectIds.Contains(refit)) return 0;
                int t = Overhauls.TierForLive(S(() => ei.Def.CatalogId, ""));
                return t > 0 ? t : 1;
            }
            catch { return 0; }
        }

        public static string EtchSetOverhaul(EtchInfo ei, long tier)
        {
            if (ei?.Etch == null || ei.Def == null) return "Pick an etch first.";
            var rr = Run;
            var cdef = rr == null ? null : CodexDefFor(rr, ei.Def);
            if (cdef != null) return Overhauls.Set(cdef, tier);   // the building and all its etches
            if (!Overhauls.Exists(ei.Def)) return $"{ei.Name} has no overhaul.";
            try
            {
                string refit = Codex.RefitEffectIdOf(ei.Def);
                if (string.IsNullOrEmpty(refit)) return $"{ei.Name} has no overhaul.";
                var ids = ei.Etch.EffectIds;
                if (ids == null) { ids = new Il2CppSystem.Collections.Generic.List<string>(); ei.Etch.EffectIds = ids; }
                ids.Remove(refit);
                int t = (int)Math.Clamp(tier, 0, int.MaxValue);
                if (t > 0) { ids.Add(refit); Overhauls.SetTierOnly(ei.Def, t); }
                return t == 0 ? $"{ei.Name} etch: overhaul removed." : $"{ei.Name} etch: overhaul tier {t}.";
            }
            catch (Exception e) { Warn("Etch overhaul", e); return "Couldn't change the etch (see log)."; }
        }

        public static string RemoveEtch(EtchInfo ei, bool refund)
        {
            var r = Run;
            if (r == null) return NoRun;
            if (ei?.Etch == null) return "Pick an etch first.";
            try
            {
                int paid = 0;
                try { paid = ei.Etch.PaidGold; } catch { }
                bool ok = r.EtchedBuildings.Remove(ei.Etch);
                if (!ok) return "That etch was already gone.";
                if (refund && paid > 0) AddGold(paid);
                return $"Removed the {ei.Name} etch{(refund && paid > 0 ? $" and refunded {paid} gold" : "")}.";
            }
            catch (Exception e) { Warn("Remove etch", e); return "Couldn't remove the etch (see log)."; }
        }

        // ------------------------------------------------------------------ co-op synergies

        public static string SetCoopSynergies(bool on)
        {
            if (!on) return "Co-Op synergies OFF.";
            var r = Run;
            string note = "";
            if (r != null) EnsureMixedBlood(r, out note);
            return "Co-Op synergies ON: buildings of different races can form partner accords. Add another race's buildings to use them." + note;
        }
    }

    /// <summary>
    /// Overhauls. The game stores one overhaul per building (its "refit"). Tiers above 1 are this mod's addition:
    /// while the game applies the overhaul to a building in a fight, its strength is multiplied by the tier.
    /// </summary>
    public static class Overhauls
    {
        static readonly Dictionary<string, int> _tiers = new Dictionary<string, int>();
        static string FilePath => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "CatMenu_overhauls.txt");
        public const int MaxTier = 99;

        static string Key(string runId, string catalogId) => runId + "|" + catalogId;

        public static void Load()
        {
            try
            {
                if (!System.IO.File.Exists(FilePath)) return;
                foreach (var line in System.IO.File.ReadAllLines(FilePath))
                {
                    var p = line.Split('\t');
                    if (p.Length == 2 && int.TryParse(p[1], out var t)) _tiers[p[0]] = t;
                }
            }
            catch (Exception e) { Plugin.Logger.LogWarning("[Overhauls] load: " + e.Message); }
        }

        static void Save()
        {
            try { System.IO.File.WriteAllLines(FilePath, _tiers.Select(kv => kv.Key + "\t" + kv.Value)); }
            catch (Exception e) { Plugin.Logger.LogWarning("[Overhauls] save: " + e.Message); }
        }

        public static bool Exists(BuildingDefinition def)
        {
            if (def == null) return false;
            Game.BpKey(def);   // makes sure the game's tables are filled
            try
            {
                if (BuildingUpgrades.Count == 0) return true;   // table unavailable: don't block
                foreach (var n in Game.NamesOf(def)) if (BuildingUpgrades.Has(n)) return true;
                return false;
            }
            catch { return true; }
        }

        public static int Get(BuildingDefinition def)
        {
            var r = Game.Run;
            if (r == null || def == null) return 0;
            bool on = false;
            try { on = r.Codex.IsRefit(def); } catch { }
            if (!on) return 0;
            string id = "";
            try { id = def.CatalogId; } catch { }
            return _tiers.TryGetValue(Key(Game.CurrentRunId, id), out var t) && t > 0 ? t : 1;
        }

        /// <summary>Used by the patch while the game applies an overhaul in a fight. -1 = not set by the mod.</summary>
        public static int TierForLive(string catalogId)
        {
            return _tiers.TryGetValue(Key(Game.CurrentRunId, catalogId), out var t) ? t : -1;
        }

        /// <summary>Remember a tier without touching the run's own building (used for etches).</summary>
        public static void SetTierOnly(BuildingDefinition def, int tier)
        {
            try { _tiers[Key(Game.CurrentRunId, def.CatalogId)] = tier; Save(); } catch { }
        }

        public static string Set(BuildingDefinition def, long tierIn)
        {
            var r = Game.Run;
            if (r == null) return "Start or continue a run first.";
            if (def == null) return "Pick one of your buildings first.";
            string name = Game.BuildingName(def);
            if (!Exists(def)) return $"{name} has no overhaul in this game.";
            int tier = (int)Math.Clamp(tierIn, 0, int.MaxValue);
            try
            {
                var c = r.Codex;
                string refitId = Codex.RefitEffectIdOf(def);
                if (tier == 0)
                {
                    if (!string.IsNullOrEmpty(refitId)) Game.RemoveEffectRaw(c, def, refitId);
                }
                else if (!c.IsRefit(def))
                {
                    bool ok = false;
                    try { ok = c.ApplyRefit(def); } catch (Exception e) { Game.Warn("Codex.ApplyRefit", e); }
                    if (!ok && !string.IsNullOrEmpty(refitId)) Game.AddEffectRaw(c, def, refitId);
                }
                try { c.Changed(); } catch { }
                _tiers[Key(Game.CurrentRunId, def.CatalogId)] = tier;
                Save();
                int n = string.IsNullOrEmpty(refitId) ? 0 : Game.SyncEtches(r, def, tier == 0 ? new[] { refitId } : null, tier == 0 ? null : refitId);
                string en = n > 0 ? $" Also on its {n} etch{(n == 1 ? "" : "es")}." : "";
                return tier == 0 ? $"Removed the overhaul from {name}.{en}" : $"{name}: overhaul tier {tier}.{en} Takes effect next fight.";
            }
            catch (Exception e) { Game.Warn("Overhaul", e); return "Couldn't change the overhaul (see log)."; }
        }
    }
}
