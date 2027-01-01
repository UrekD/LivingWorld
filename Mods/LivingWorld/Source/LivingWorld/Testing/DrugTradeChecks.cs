using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Plan "drugs": which drugs count, what a real deal at a town adds, the cap, the daily recovery, the work lost, the texts against the effect,
    /// the setting, the trouble message, the epidemic (letter, goodwill, grudge, chronicle, ban, unrest, guards, prosperity) and its end, the cure
    /// by medicine, what the addicts use, the story at home, the addicts among arrivals, save and reload, and the preparation for removal. Every case starts from a town of 300 without an addict.</summary>
    internal static class DrugTradeChecks
    {
        private const float People = 300f, SavedHooked = 42.5f;
        private static readonly List<string> problems = new List<string>();
        private static bool ran, reloadChecked;
        private static int savedTown = -1, savedLord, savedTrader;

        private static ThingDef Flake => Drug("Flake");
        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

        internal static void Register()
        {
            if (AutoTest.Plan != "drugs") return;
            AutoTest.OnBegin.Add(Run);
            AutoTest.BeforeSave.Add(BeforeSave);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Finish);
        }

        private static ThingDef Drug(string defName) => DefDatabase<ThingDef>.GetNamed(defName);

        private static void Expect(string id, bool ok, string what)
        {
            if (!ok) problems.Add($"drugs {id}: {what}");
        }

        private static bool Near(float a, float b, float within = 0.001f) => Mathf.Abs(a - b) <= within;

        private static CompSettlementLife PickTown() =>
            AgencyChecks.TradeMemoryFixture.FindTown(t => t.TraderKind.WillTrade(Flake) && t.TraderKind.WillTrade(Drug("Beer"))
                && ArmsTrade.Buyer(t.GetComponent<CompSettlementLife>(), t.Faction) != null);

        private static void Run()
        {
            ran = true;
            Comp.RebuildIndexes(seedMissing: true);
            CompSettlementLife town = PickTown();
            if (town == null)
            {
                problems.Add("drugs: no town at peace with the colony buys drugs for silver");
                return;
            }
            Case("D1 which drugs count", town, CountedDrugs);
            Case("D2 a sale", town, Sale);
            Case("D2 split sale", town, (id, s) =>
            {
                s.population = 100f;
                Deal(id, s, false, null, (Flake, 120));
                Deal(id, s, true, () => Expect(id, Row(Flake).GetPriceTooltip(TradeAction.PlayerSells).Contains("will have 12 addicts"),
                    "second sale ignored the first"), (Flake, 120));
                Expect(id, Near(s.hooked, 12f) && DrugTrade.Epidemic(s), "splitting 240 flake avoided the epidemic");
                DrugTrade.DailyStep(Comp, 1f);
                Expect(id, s.drugExposure == 0 && s.hooked < 12f, "exposure survived recovery");
            });
            Case("D3 beer and luciferium", town, OthersHookNobody);
            Case("D4 bought back", town, BoughtBack);
            Case("D4 counted stock", town, (id, s) =>
            {
                Thing old = ThingMaker.MakeThing(Flake), merged = ThingMaker.MakeThing(Flake);
                old.stackCount = 60;
                merged.stackCount = 65;
                var doses = Doses(Flake, 20);
                DrugTrade.Consume(doses, new() { [old] = 60 }, new() { merged });
                Expect(id, merged.stackCount == 60 && doses[Flake] == 5, "a repacked sale consumed old doses or credited missing ones");
                old.Destroy();
                merged.Destroy();
            });
            Case("D5 the most", town, TheMost);
            Case("D6 recovery", town, Recovery);
            Case("D7 work", town, Work);
            Case("D8 merchants", town, Merchants);
            Case("D9 setting off", town, SettingOff);
            Case("D10 the tooltip tells what the deal does", town, Tooltip);
            Case("D10 rounded epidemic", town, (id, s) =>
            {
                s.population = 100f;
                s.hooked = 4.4f;
                Deal(id, s, false, () =>
                {
                    string tip = Row(Flake).GetPriceTooltip(TradeAction.PlayerSells);
                    Expect(id, tip.Contains("will have 12 addicts") && tip.Contains("LW_Drug_TipBan".Translate().Resolve()), "missing ban at 11.816");
                }, (Flake, 180));
                Expect(id, DrugTrade.Addicts(s) == 12 && DrugTrade.Epidemic(s), "ban disagrees with preview");
            });
            Case("D11 a gift", town, Gift);
            Case("D12 who counts", town, WhoCounts);
            Case("E1 marks", town, Marks);
            Case("E2 trouble", town, Trouble);
            Case("E3 epidemic", town, EpidemicOnce);
            Case("E4 ban", town, Ban);
            Case("E5 over and again", town, OverAndAgain);
            Case("E6 terms", town, Terms);
            Case("E7 new owner", town, NewOwner);
            Case("E8 hamlet", town, Hamlet);
            Case("E9 the texts tell the effects", town, Texts);
            Case("F1 cure", town, Cure);
            Case("F2 the medicine's tooltip tells what the deal does", town, CureTooltip);
            Case("F3 the cure's price", town, CurePrice);
            Case("F4 what the addicts use", town, Demand);
            Case("F5 the story of a hooked home", town, HookedStory);
            Case("F6 colonists from there", town, HomeTown);
            Case("G1 the drug they are hooked on", town, Chemical);
            Case("G2 how many arrive addicted", town, ArrivalCounts);
            Case("G3 who does not", town, ArrivalsSpared);
            Case("G4 a group that walks in", town, WalkIn);
        }

        /// <summary>Runs a case on the town and puts back all of the town, its standing with the colony and the settings that a case may touch.</summary>
        private static void Case(string id, CompSettlementLife s, Action<string, CompSettlementLife> body)
        {
            int before = problems.Count;
            LivingWorldSettings set = LivingWorldMod.Stored;
            var settings = (set.drugEpidemics, set.simulateEconomy, set.marketPrices, set.armsTrade);
            var exposure = (s.drugOpening, s.drugExposure, s.drugCured);
            var numbers = (s.population, s.prosperity, s.garrison, s.unrest, s.recentTrade, s.famineDays, s.hunger, s.growthState, s.originalFactionId, s.occupiedSinceTicks, s.hooked, s.hookedTold, s.hookedOn);
            float[] stock = (float[])s.stock.Clone(), imports = (float[])s.importsDaily?.Clone(), produced = (float[])s.producedDaily?.Clone();
            Faction owner = s.Settlement.Faction;
            var relations = Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer)
                .SelectMany(f => new[] { f.RelationWith(Faction.OfPlayer, allowNull: true), Faction.OfPlayer.RelationWith(f, allowNull: true) })
                .Where(r => r != null).Select(r => (relation: r, goodwill: r.baseGoodwill, r.kind)).ToList();
            var grudges = Comp.factionStates.Select(fs => (state: fs, all: fs.grievances.ToList(), amounts: fs.grievances.Select(g => (g.amount, g.reason)).ToList())).ToList();
            ChronicleLog.State chronicle = Comp.chronicle.Snapshot();
            List<Letter> letters = Find.LetterStack.LettersListForReading.ToList();
            List<IArchivable> archive = Find.Archive.ArchivablesListForReading.ToList();
            (float most, float pace) = (Tuning.T.drugShareMax, set.pace);
            try
            {
                set.drugEpidemics = set.simulateEconomy = true;
                s.population = People;
                DrugTrade.ResetDay(s);
                (s.hooked, s.hookedTold, s.hookedOn) = (0f, DrugStage.None, null);
                set.pace = 1f;
                SetGoodwill(owner, 0);
                Messages.Clear(); // the game drops a message whose text still stands on the screen
                body(id.Split(' ')[0], s);
            }
            catch (Exception e)
            {
                problems.Add($"drugs {id}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                if (TradeSession.Active) TradeSession.Close();
                (set.drugEpidemics, set.simulateEconomy, set.marketPrices, set.armsTrade) = settings;
                (s.population, s.prosperity, s.garrison, s.unrest, s.recentTrade, s.famineDays, s.hunger, s.growthState, s.originalFactionId, s.occupiedSinceTicks, s.hooked, s.hookedTold, s.hookedOn) = numbers;
                (s.drugOpening, s.drugExposure, s.drugCured) = exposure;
                (s.stock, s.importsDaily, s.producedDaily) = (stock, imports, produced);
                (Tuning.T.drugShareMax, set.pace) = (most, pace);
                if (s.Settlement.Faction != owner) s.Settlement.SetFaction(owner);
                foreach (var (relation, goodwill, kind) in relations) (relation.baseGoodwill, relation.kind) = (goodwill, kind);
                foreach (var (state, all, amounts) in grudges)
                {
                    state.grievances.Clear();
                    state.grievances.AddRange(all);
                    for (int i = 0; i < all.Count; i++) (all[i].amount, all[i].reason) = amounts[i];
                }
                Comp.chronicle.Restore(chronicle);
                foreach (Letter letter in Find.LetterStack.LettersListForReading.Where(l => !letters.Contains(l)).ToList()) Find.LetterStack.RemoveLetter(letter);
                foreach (IArchivable entry in Find.Archive.ArchivablesListForReading.Where(a => !archive.Contains(a)).ToList()) Find.Archive.Remove(entry);
                Comp.RebuildIndexes(seedMissing: false);
            }
            Log.Message($"[LivingWorld:test] drugs: case '{id}' done, {problems.Count - before} problems");
        }

        private static void SetGoodwill(Faction f, int goodwill)
        {
            foreach (FactionRelation r in new[] { f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(f) })
                (r.baseGoodwill, r.kind) = (goodwill, FactionRelationKind.Neutral);
        }

        /// <summary>A real deal at the town by a caravan standing there. A positive count is sold or given, a negative one bought. <paramref name="look"/> runs with the counts set, before the deal.</summary>
        private static void Deal(string id, CompSettlementLife s, bool gift, Action look, params (ThingDef def, int count)[] rows) =>
            Window(id, s, gift, look, execute: true, rows);

        private static void Window(string id, CompSettlementLife s, bool gift, Action look, bool execute, (ThingDef def, int count)[] rows)
        {
            using var fixture = new AgencyChecks.TradeMemoryFixture(s);
            foreach ((ThingDef def, int count) in rows)
                for (int left = Mathf.Abs(count); left > 0; left -= def.stackLimit)
                    fixture.Add(count > 0 ? fixture.Inventory : fixture.Stock, def, Mathf.Min(left, def.stackLimit));
            fixture.Add(fixture.Stock, ThingDefOf.Silver, 100000);
            fixture.Add(fixture.Inventory, ThingDefOf.Silver, 100000);
            TradeSession.SetupWith(s.Settlement, fixture.Carrier, gift);
            try
            {
                foreach ((ThingDef def, int count) in rows) Row(def).ForceToDestination(count);
                TradeSession.deal.UpdateCurrencyCount();
                look?.Invoke();
                if (!execute) return;
                var doses = DrugTrade.Counts(s, s.Settlement.Faction) ? DrugTrade.Given(TradeSession.deal.AllTradeables) : null;
                int old = fixture.Stock.TotalStackCountOfDef(Flake);
                bool ok = TradeSession.deal.TryExecute(out bool traded);
                if (doses != null && doses.TryGetValue(Flake, out int sold) && sold > 0)
                    Expect(id, fixture.Stock.TotalStackCountOfDef(Flake) == old, "counted flake can be bought back");
                Expect(id, ok && (traded || gift), $"the deal did not go through (executed {ok}, traded {traded})");
            }
            finally { TradeSession.Close(); }
        }

        private static Tradeable Row(ThingDef def) => TradeSession.deal.AllTradeables.First(t => t.ThingDef == def);

        private static Dictionary<ThingDef, int> Doses(ThingDef def, int count) => new Dictionary<ThingDef, int> { [def] = count };

        private static void CountedDrugs(string id, CompSettlementLife s)
        {
            foreach ((string name, float chance) in new[] { ("Flake", 0.05f), ("GoJuice", 0.026f), ("WakeUp", 0.02f), ("Yayo", 0.01f) })
                Expect(id, Near(DrugTrade.HookChance(Drug(name)), chance), $"{name} hooks {DrugTrade.HookChance(Drug(name))} of its first users, expected {chance}");
            foreach (string name in new[] { "Beer", "SmokeleafJoint", "PsychiteTea", "Ambrosia", "Penoxycyline", "Luciferium", "Steel" })
                Expect(id, DrugTrade.HookChance(Drug(name)) == 0f, $"{name} counts ({DrugTrade.HookChance(Drug(name))})");
        }

        private static void Sale(string id, CompSettlementLife s)
        {
            Deal(id, s, false, null, (Flake, 20));
            Expect(id, Near(s.hooked, 1f), $"20 flake hooked {s.hooked}, expected 1");
            Deal(id, s, false, null, (Flake, 200));
            Expect(id, Near(s.hooked, 11f), $"200 more made {s.hooked}");
        }

        private static void OthersHookNobody(string id, CompSettlementLife s)
        {
            Deal(id, s, false, null, (Drug("Beer"), 100), (Drug("Luciferium"), 20));
            Expect(id, s.hooked == 0f, $"beer and luciferium hooked {s.hooked}");
            Deal(id, s, false, null, (Flake, -100));
            Expect(id, s.hooked == 0f, $"flake bought from the town hooked {s.hooked}");
        }

        private static void BoughtBack(string id, CompSettlementLife s)
        {
            Tradeable Moved(int count)
            {
                var row = new Tradeable(ThingMaker.MakeThing(Flake), ThingMaker.MakeThing(Flake));
                row.ForceToDestination(count);
                return row;
            }
            Dictionary<ThingDef, int> given = DrugTrade.Given(new List<Tradeable> { Moved(60), Moved(-40) });
            Expect(id, given != null && given[Flake] == 20, $"60 sold and 40 bought back count as {(given == null ? "none" : given[Flake].ToString())}");
            DrugTrade.Notify_Deal(s, given);
            Expect(id, Near(s.hooked, 1f), $"20 flake after netting hooked {s.hooked}");
            DrugTrade.Notify_Deal(s, DrugTrade.Given(new List<Tradeable> { Moved(10), Moved(-40) }));
            Expect(id, Near(s.hooked, 1f), $"more bought than sold changed the addicts to {s.hooked}");
        }

        private static void TheMost(string id, CompSettlementLife s)
        {
            s.hooked = 37.5f;
            Expect(id, Near(DrugTrade.Project(s, Doses(Flake, 20), 0f).Added, 0.5f), "half way to the most, 20 flake should add 0.5");
            Deal(id, s, false, null, (Flake, 5000));
            Expect(id, Near(s.hooked, 75f), $"5000 flake hooked {s.hooked} of 300, expected a quarter");
            DrugTrade.Notify_Deal(s, Doses(Flake, 5000));
            Expect(id, Near(s.hooked, 75f), $"a sale past the most made {s.hooked}");
            s.population = 100f;
            DrugTrade.DailyStep(Comp, 1f);
            Expect(id, Near(s.hooked, 25f), $"a town that shrank to 100 has {s.hooked} addicts, expected 25");
        }

        private static void Recovery(string id, CompSettlementLife s)
        {
            s.hooked = 60f;
            for (int day = 0; day < 60; day++) DrugTrade.DailyStep(Comp, 1f);
            Expect(id, Near(s.hooked / 60f, Mathf.Exp(-1f), 0.01f), $"after 60 days {s.hooked / 60f:F3} of the addicts are left, expected about 1/e");
            s.hooked = 60f;
            DrugTrade.DailyStep(Comp, 2f);
            Expect(id, Near(s.hooked, 60f * 59f / 60f * 59f / 60f), $"a day at pace 2 left {s.hooked}");
            s.hooked = 0.05f;
            DrugTrade.DailyStep(Comp, 1f);
            Expect(id, s.hooked == 0f, $"the last bit of an addict stays: {s.hooked}");
        }

        private static float FoodMade(CompSettlementLife s, float hooked) => Made(s, hooked, LWDefOf.LW_Food);

        private static float Made(CompSettlementLife s, float hooked, CommodityDef good) => Made(s, hooked, good, out _);

        /// <summary>What a day with this many addicts makes of a good, and what it leaves of it in the stores; the town is put back after it.</summary>
        private static float Made(CompSettlementLife s, float hooked, CommodityDef good, out float left)
        {
            var before = (s.prosperity, s.garrison, s.unrest, s.population, s.recentTrade);
            float[] stock = (float[])s.stock.Clone();
            s.hooked = hooked;
            SettlementEconomy.DailyStep(s, Comp.StateFor(s.Settlement.Faction), 1f, atWar: false);
            (s.prosperity, s.garrison, s.unrest, s.population, s.recentTrade) = before;
            left = s.stock[good.index];
            stock.CopyTo(s.stock, 0);
            return s.producedDaily[good.index];
        }

        private static void Work(string id, CompSettlementLife s)
        {
            float clean = FoodMade(s, 0f), tenth = FoodMade(s, 30f), most = FoodMade(s, 200f);
            Expect(id, clean > 0f && Near(tenth / clean, 0.92f), $"with a tenth hooked the town makes {tenth / clean:F4} of its food, expected 0.92");
            Expect(id, Near(most / clean, 0.8f), $"with more than a quarter hooked the town makes {most / clean:F4} of its food, expected 0.8");
            s.hooked = 0f;
            Expect(id, DrugTrade.WorkFactor(s) == 1f, "the work factor without an addict is not exactly 1");
            Expect(id, DrugTrade.TabLine(s) == null, "the tab shows drug trouble without an addict");
            s.hooked = 8f;
            Expect(id, DrugTrade.TabLine(s) == null, "8 addicts of 300 show as trouble");
            s.hooked = 9f;
            string line = DrugTrade.TabLine(s);
            Expect(id, line != null && line.Contains("9 addicts (3 %)") && line.Contains("2 % less work"), $"the tab line at 9 addicts reads '{line}'");
        }

        private static void Merchants(string id, CompSettlementLife s)
        {
            CommodityDef drugs = Commodities.Of(Flake);
            float stock = s.Stock(drugs);
            Trade.Deliver(Comp, Comp.activeSettlements.First(x => x != s).Settlement, s, drugs.index, 500f, out _);
            Expect(id, s.Stock(drugs) > stock + 499f && s.hooked == 0f, $"a merchant's delivery moved the stock by {s.Stock(drugs) - stock} and hooked {s.hooked}");
        }

        private static void SettingOff(string id, CompSettlementLife s)
        {
            s.hooked = 30f;
            foreach (bool economy in new[] { false, true })
            {
                (LivingWorldMod.Stored.drugEpidemics, LivingWorldMod.Stored.simulateEconomy) = (!economy, economy);
                Deal(id, s, false, () => Expect(id, !Row(Flake).GetPriceTooltip(TradeAction.PlayerSells).Contains("addict"), "the tooltip warns with the part off"), (Flake, 200));
                DrugTrade.DailyStep(Comp, 1f);
                Expect(id, s.hooked == 30f, $"off (economy {economy}): the number moved to {s.hooked}");
                Expect(id, DrugTrade.WorkFactor(s) == 1f && DrugTrade.TabLine(s) == null, $"off (economy {economy}): the addicts still count");
            }
        }

        private static void Tooltip(string id, CompSettlementLife s)
        {
            s.hooked = 4f;
            float expected = 0f;
            Deal(id, s, false, () =>
            {
                string tip = Row(Flake).GetPriceTooltip(TradeAction.PlayerSells);
                expected = DrugTrade.Project(s, DrugTrade.Given(TradeSession.deal.AllTradeables), 0f).Added;
                string adds = "LW_Drug_TipDeal".Translate(CountLabel.Of("LW_Drug_Addicts", Mathf.RoundToInt(4f + expected)).Named("TOTAL")).Resolve();
                Expect(id, tip.Contains("1 user in 20") && tip.Contains("300 people and 4 addicts") && tip.Contains(adds), $"the tooltip lacks a number (deal line '{adds}'):\n{tip}");
                Expect(id, tip.Contains("LW_Drug_TipTrouble".Translate(9.Named("LOW")).Resolve()), $"the tooltip lacks the mark of 9 addicts:\n{tip}");
                Expect(id, !Row(Flake).GetPriceTooltip(TradeAction.PlayerBuys).Contains("addict"), "the buying price warns");
                Expect(id, !Row(Drug("Beer")).GetPriceTooltip(TradeAction.PlayerSells).Contains("addict"), "beer warns");
                s.population = 16f;
                tip = Row(Flake).GetPriceTooltip(TradeAction.PlayerSells);
                Expect(id, !tip.Contains("Trouble shows"), $"a place of 16, too small for 5 addicts, names the mark:\n{tip}");
                s.population = People;
            }, (Flake, 100), (Drug("Yayo"), 100), (Drug("Beer"), 10));
            Expect(id, Near(s.hooked - 4f, expected) && Near(expected, 6f * (1f - 4f / 75f)), $"the deal added {s.hooked - 4f}, the tooltip said {expected}");
            Deal(id, s, false, () =>
            {
                string tip = Row(Flake).GetPriceTooltip(TradeAction.PlayerSells);
                Expect(id, tip.Contains("will have 10 addicts"), $"5 flake: the tooltip lacks the final total:\n{tip}");
            }, (Flake, 5));
        }

        private static void Gift(string id, CompSettlementLife s)
        {
            string tip = null;
            Deal(id, s, true, () => tip = Row(Flake).GetPriceTooltip(TradeAction.PlayerSells), (Flake, 100));
            Expect(id, Near(s.hooked, 5f), $"a gift of 100 flake hooked {s.hooked}, expected 5");
            Expect(id, tip.Contains("5 addicts"), $"the gift's tooltip lacks its 5 addicts:\n{tip}");
        }

        private static void WhoCounts(string id, CompSettlementLife s)
        {
            Faction owner = s.Settlement.Faction;
            Faction other = Comp.factionStates.Select(f => f.faction).FirstOrDefault(f => f != null && f != owner && Diplomacy.Diplomatic(f));
            Expect(id, DrugTrade.Counts(s, owner), "the town's own trader does not count");
            Expect(id, !DrugTrade.Counts(s, null) && (other == null || !DrugTrade.Counts(s, other)), "a trader whose town another faction holds counts");
            FactionRelation ab = owner.RelationWith(Faction.OfPlayer), ba = Faction.OfPlayer.RelationWith(owner);
            ab.kind = ba.kind = FactionRelationKind.Hostile;
            Expect(id, !DrugTrade.Counts(s, owner), "a gift to a hostile town counts");
        }

        private static void Marks(string id, CompSettlementLife s)
        {
            foreach ((float people, int trouble, int epidemic) in new[] { (80f, 5, 12), (300f, 9, 30), (600f, 18, 60) })
            {
                s.population = people;
                Expect(id, DrugTrade.TroubleAt(s) == trouble && DrugTrade.EpidemicAt(s) == epidemic,
                    $"{people} people: trouble at {DrugTrade.TroubleAt(s)}, epidemic at {DrugTrade.EpidemicAt(s)}, expected {trouble} and {epidemic}");
            }
        }

        private static int Told(string text) => Find.Archive.ArchivablesListForReading.OfType<Message>().Count(m => m.text == text);

        private static string TroubleText(CompSettlementLife s, int addicts) =>
            "LW_Drug_TroubleMsg".Translate(Faction.OfPlayer.Name.Named("COLONY"), s.Settlement.Label.Named("TOWN"), addicts.Named("ADDICTS")).Resolve();

        private static List<ChoiceLetter> EpidemicLetters(CompSettlementLife s)
        {
            string label = "LW_Drug_EpidemicLabel".Translate(s.Settlement.Label.Named("TOWN")).Resolve();
            return Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Where(l => l.Label.Resolve() == label).ToList();
        }

        private static int Entries(ChronicleEventDef def, CompSettlementLife s) => Comp.chronicle.entries.Count(e => e.def == def && e.worldObjectId == s.Settlement.ID);

        private static float Grudge(Faction f) => Diplomacy.GrudgeAgainst(Comp.StateFor(f), Faction.OfPlayer);

        private static void Trouble(string id, CompSettlementLife s)
        {
            int goodwill = s.Settlement.Faction.PlayerGoodwill;
            DrugTrade.Notify_Deal(s, Doses(Flake, 160));
            Expect(id, s.hookedTold == DrugStage.None && Told(TroubleText(s, 8)) == 0, $"8 addicts of 300 are told as {s.hookedTold}");
            DrugTrade.Notify_Deal(s, Doses(Flake, 40));
            Expect(id, s.hookedTold == DrugStage.Trouble && Told(TroubleText(s, 10)) == 1, $"at {s.hooked} addicts the stage is {s.hookedTold}, trouble messages {Told(TroubleText(s, 10))}");
            DrugTrade.Notify_Deal(s, Doses(Flake, 40));
            Expect(id, Told(TroubleText(s, 12)) == 0, "a further sale told of the trouble again");
            Expect(id, EpidemicLetters(s).Count == 0 && s.Settlement.Faction.PlayerGoodwill == goodwill && Entries(LWChronicleDefOf.LW_DrugEpidemic, s) == 0, "trouble alone cost goodwill or made news");
        }

        private static void EpidemicOnce(string id, CompSettlementLife s)
        {
            Faction f = s.Settlement.Faction;
            int goodwill = f.PlayerGoodwill, loss = DrugTrade.GoodwillLoss(f), entries = Entries(LWChronicleDefOf.LW_DrugEpidemic, s);
            float grudge = Grudge(f);
            Expect(id, loss > 0 && loss <= Tuning.T.drugGoodwill, $"the goodwill to lose is {loss}, expected 1 to {Tuning.T.drugGoodwill}");
            DrugTrade.Notify_Deal(s, Doses(Flake, 600));
            List<ChoiceLetter> letters = EpidemicLetters(s);
            Expect(id, s.hookedTold == DrugStage.Epidemic && letters.Count == 1, $"600 flake at once: stage {s.hookedTold}, {letters.Count} letters");
            Expect(id, Told(TroubleText(s, 30)) == 0, "the epidemic also sent the trouble message");
            Expect(id, goodwill - f.PlayerGoodwill == loss, $"goodwill fell by {goodwill - f.PlayerGoodwill}, told {loss}");
            Expect(id, Near(Grudge(f) - grudge, Tuning.T.drugGrudge), $"the grudge rose by {Grudge(f) - grudge}");
            Expect(id, Entries(LWChronicleDefOf.LW_DrugEpidemic, s) == entries + 1, "the epidemic is not in the Chronicle exactly once");
            string text = letters.Count == 0 ? "" : letters[0].Text.Resolve();
            Expect(id, text.Contains("30 of the 300 people") && text.Contains($"falls by {loss}.") && text.Contains(CountLabel.Days(DrugTrade.DaysLeft(s)))
                && text.Contains("Plague patients come first") && text.Contains($"every {Tuning.T.drugCureSilver} silver"), $"the letter lacks a number:\n{text}");
            DrugTrade.Notify_Deal(s, Doses(Flake, 600));
            Expect(id, EpidemicLetters(s).Count == 1 && goodwill - f.PlayerGoodwill == loss && Near(Grudge(f) - grudge, Tuning.T.drugGrudge)
                && Entries(LWChronicleDefOf.LW_DrugEpidemic, s) == entries + 1, "a sale in the epidemic was told or paid for again");
        }

        private static void Ban(string id, CompSettlementLife s)
        {
            void See(string when, bool gift, bool flake)
            {
                (ThingDef def, int count)[] rows = gift ? new[] { (Flake, 10), (Drug("Beer"), 10) } : new[] { (Flake, 10), (Drug("Yayo"), -10), (Drug("Beer"), 10) };
                Window(id, s, gift, () =>
                {
                    Expect(id, Row(Flake).TraderWillTrade == flake, $"{when}, gift {gift}: the colony's flake is tradeable: {!flake}");
                    if (!gift) Expect(id, Row(Drug("Yayo")).TraderWillTrade == flake, $"{when}: the town's yayo is tradeable: {!flake}");
                    Expect(id, Row(Drug("Beer")).TraderWillTrade, $"{when}, gift {gift}: beer is refused");
                    if (flake) return;
                    Expect(id, !TradeSession.deal.TryExecute(out bool traded) && !traded, $"a preset bypassed the ban, gift {gift}");
                    if (!gift)
                    {
                        Row(Flake).ForceToDestination(0);
                        Expect(id, !TradeSession.deal.TryExecute(out traded) && !traded, "a preset bought banned yayo");
                    }
                }, execute: false, rows);
            }
            s.hooked = 29f;
            s.hookedTold = DrugStage.Trouble;
            See("trouble", false, true);
            s.hookedTold = DrugStage.Epidemic;
            See("epidemic", false, false);
            See("epidemic", true, false);
            LivingWorldMod.Stored.drugEpidemics = false;
            See("epidemic with the setting off", false, true);
            LivingWorldMod.Stored.drugEpidemics = true;
            s.hooked = 5f;
            DrugTrade.DailyStep(Comp, 1f);
            See("over", false, true);
        }

        private static void OverAndAgain(string id, CompSettlementLife s)
        {
            string over = "LW_Drug_OverMsg".Translate(s.Settlement.Label.Named("TOWN")).Resolve() + " " + "LW_Drug_OverTrade".Translate().Resolve();
            int entries = Entries(LWChronicleDefOf.LW_DrugEpidemicOver, s);
            DrugTrade.Notify_Deal(s, Doses(Flake, 600));
            int days = 0, told = DrugTrade.DaysLeft(s);
            while (s.hookedTold == DrugStage.Epidemic && days++ < 400)
            {
                Expect(id, Told(over) == 0 && s.hooked >= 6f, $"day {days}: {s.hooked} addicts, over told {Told(over)} times before the end");
                DrugTrade.DailyStep(Comp, 1f);
            }
            Expect(id, s.hookedTold == DrugStage.None && s.hooked < 6f, $"after {days} days the stage is {s.hookedTold} with {s.hooked} addicts");
            Expect(id, Mathf.Abs(days - told) <= 1, $"the letter said {told} days, it took {days}");
            Expect(id, Told(over) == 1 && Entries(LWChronicleDefOf.LW_DrugEpidemicOver, s) == entries + 1, $"the end was told {Told(over)} times");
            Faction f = s.Settlement.Faction;
            int goodwill = f.PlayerGoodwill, loss = DrugTrade.GoodwillLoss(f);
            DrugTrade.Notify_Deal(s, Doses(Flake, 600));
            Expect(id, s.hookedTold == DrugStage.Epidemic && EpidemicLetters(s).Count == 2 && goodwill - f.PlayerGoodwill == loss, $"a second epidemic: stage {s.hookedTold}, {EpidemicLetters(s).Count} letters in all");
            (s.hooked, s.hookedTold) = (3f, DrugStage.Trouble);
            DrugTrade.DailyStep(Comp, 1f);
            Expect(id, s.hookedTold == DrugStage.None && Entries(LWChronicleDefOf.LW_DrugEpidemicOver, s) == entries + 1, "the end of mere trouble was told as the end of an epidemic");
        }

        /// <summary>Unrest and garrison after many days that change nothing else: where the daily step takes them.</summary>
        private static (float unrest, float garrison) Settled(CompSettlementLife s, float hooked, DrugStage told)
        {
            var before = (s.population, s.prosperity, s.recentTrade, s.unrest, s.garrison);
            FactionState fs = Comp.StateFor(s.Settlement.Faction);
            (s.hooked, s.hookedTold) = (hooked, told);
            for (int day = 0; day < 150; day++)
            {
                (s.population, s.prosperity, s.recentTrade) = (before.population, 0.4f, before.recentTrade);
                foreach (CommodityDef c in Commodities.All) s.stock[c.index] = s.TargetStock(c);
                SettlementEconomy.DailyStep(s, fs, 1f, atWar: false);
            }
            var settled = (s.unrest, s.garrison);
            (s.population, s.prosperity, s.recentTrade, s.unrest, s.garrison) = before;
            return settled;
        }

        private static void Terms(string id, CompSettlementLife s)
        {
            (s.originalFactionId, s.occupiedSinceTicks) = (s.Settlement.Faction.loadID, -1); // an occupied town could already be at the top of the scale
            (float unrest, float garrison) clean = Settled(s, 0f, DrugStage.None), trouble = Settled(s, 30f, DrugStage.Trouble), epidemic = Settled(s, 30f, DrugStage.Epidemic);
            Expect(id, Mathf.Abs(epidemic.unrest - clean.unrest - 0.15f) <= 0.03f, $"a tenth hooked moves unrest from {clean.unrest:F3} to {epidemic.unrest:F3}, expected about 0.15 more");
            Expect(id, Near(epidemic.garrison / clean.garrison, 0.9f, 0.01f), $"the epidemic keeps {epidemic.garrison / clean.garrison:F3} of the garrison, expected 0.9");
            Expect(id, Near(trouble.garrison / clean.garrison, 1f, 0.01f), $"without an epidemic the garrison is {trouble.garrison / clean.garrison:F3} of itself");
            FactionState fs = Comp.StateFor(s.Settlement.Faction);
            (s.hooked, s.hookedTold) = (30f, DrugStage.Trouble);
            float full = SettlementEconomy.TargetGarrison(s, fs, includePay: false);
            Expect(id, DrugTrade.ProsperityLoss(s) == 0f && DrugTrade.GarrisonFactor(s) == 1f, "trouble alone costs prosperity or guards");
            s.hookedTold = DrugStage.Epidemic;
            Expect(id, Near(DrugTrade.ProsperityLoss(s), 0.05f), $"the prosperity target falls by {DrugTrade.ProsperityLoss(s)}, expected 0.05");
            Expect(id, SettlementEconomy.TargetGarrison(s, fs, includePay: false) == full, "the size the town's people call for follows the addicts");
            s.hooked = 75f;
            Expect(id, Near(DrugTrade.UnrestTerm(s), 0.375f), $"a quarter hooked adds {DrugTrade.UnrestTerm(s)} unrest, expected 0.375");
            Tuning.T.drugShareMax = 0.5f;
            s.hooked = 150f;
            Expect(id, Near(DrugTrade.UnrestTerm(s), 0.45f), $"the unrest term passes its cap: {DrugTrade.UnrestTerm(s)}");
        }

        private static void NewOwner(string id, CompSettlementLife s)
        {
            Faction owner = s.Settlement.Faction;
            Faction other = Comp.factionStates.Select(fs => fs.faction).FirstOrDefault(f => f != null && f != owner && Diplomacy.Diplomatic(f) && !f.def.permanentEnemyToEveryoneExceptPlayer
                && f.CanChangeGoodwillFor(Faction.OfPlayer, -1));
            if (other == null)
            {
                Expect(id, false, "no second faction to take the town");
                return;
            }
            DrugTrade.Notify_Deal(s, Doses(Flake, 600));
            float hooked = s.hooked;
            SetGoodwill(other, 0);
            s.Settlement.SetFaction(other);
            Comp.RebuildIndexes(seedMissing: false);
            DrugTrade.DailyStep(Comp, 1f);
            Expect(id, s.hookedTold == DrugStage.Epidemic && s.hooked < hooked && s.hooked > hooked * 0.95f, $"the new owner's town has {s.hooked} addicts, stage {s.hookedTold}");
            Expect(id, other.PlayerGoodwill == 0 && EpidemicLetters(s).Count == 1, "the new owner blames the colony for the old epidemic");
            s.hooked = 5f;
            DrugTrade.DailyStep(Comp, 1f);
            int loss = DrugTrade.GoodwillLoss(other), before = other.PlayerGoodwill, old = owner.PlayerGoodwill;
            DrugTrade.Notify_Deal(s, Doses(Flake, 700));
            Expect(id, loss > 0 && before - other.PlayerGoodwill == loss && owner.PlayerGoodwill == old, $"a new epidemic cost {before - other.PlayerGoodwill} with the new owner and {old - owner.PlayerGoodwill} with the old, expected {loss} and 0");
        }

        private static void Hamlet(string id, CompSettlementLife s)
        {
            s.population = 40f;
            Window(id, s, false, () =>
            {
                string tip = Row(Flake).GetPriceTooltip(TradeAction.PlayerSells);
                Expect(id, tip.Contains("Trouble shows at 5") && !tip.Contains("bears a grudge"), $"a place of 40, too small for 12 addicts, is threatened with an epidemic:\n{tip}");
            }, execute: false, new[] { (Flake, 100) });
            DrugTrade.Notify_Deal(s, Doses(Flake, 5000));
            Expect(id, Near(s.hooked, 10f) && s.hookedTold == DrugStage.Trouble, $"5000 flake for 40 people: {s.hooked} addicts, stage {s.hookedTold}");
        }

        private static void Texts(string id, CompSettlementLife s)
        {
            Faction f = s.Settlement.Faction;
            Window(id, s, false, () =>
            {
                string tip = Row(Flake).GetPriceTooltip(TradeAction.PlayerSells);
                Expect(id, tip.Contains("30 addicts in all after treatment") && tip.Contains("bears a grudge") && tip.Contains($"falls by {DrugTrade.GoodwillLoss(f)}."), $"the tooltip lacks the epidemic's mark or price:\n{tip}");
            }, execute: false, new[] { (Flake, 100) });
            (s.hooked, s.hookedTold) = (30f, DrugStage.Epidemic);
            string line = DrugTrade.TabLine(s);
            Expect(id, line != null && line.Contains("30 addicts (10 %)") && line.Contains("8 % less work") && line.Contains("10 % fewer guards") && line.Contains(CountLabel.Days(DrugTrade.DaysLeft(s))),
                $"the tab line reads '{line}'");
            Expect(id, DrugTrade.DaysLeft(s) == 96, $"a tenth hooked takes {DrugTrade.DaysLeft(s)} days, expected 96");
            LivingWorldMod.Stored.drugEpidemics = false;
            Expect(id, DrugTrade.TabLine(s) == null && DrugTrade.UnrestTerm(s) == 0f && DrugTrade.GarrisonFactor(s) == 1f && DrugTrade.ProsperityLoss(s) == 0f && s.hookedTold == DrugStage.Epidemic,
                "with the setting off the epidemic still counts, or its stage was forgotten");
        }

        private static ThingDef Medicine => ThingDefOf.MedicineIndustrial;

        /// <summary>The addicts so many units of medicine cure, from its market value alone.</summary>
        private static float CuredBy(int count) => count * Medicine.BaseMarketValue / 40f;

        private static void Cure(string id, CompSettlementLife s)
        {
            s.hooked = 30f;
            Deal(id, s, false, null, (Medicine, 20));
            Expect(id, Near(s.hooked, 30f - CuredBy(20), 0.01f), $"20 medicine sold left {s.hooked} of 30 addicts, expected {30f - CuredBy(20)}");
            Deal(id, s, true, null, (Medicine, 20));
            Expect(id, Near(s.hooked, 30f - CuredBy(40), 0.01f), $"20 more given left {s.hooked}, expected {30f - CuredBy(40)}");
            float left = s.hooked;
            Deal(id, s, false, null, (Medicine, -20));
            Expect(id, s.hooked == left, $"medicine bought from the town moved the addicts from {left} to {s.hooked}");
            Deal(id, s, false, null, (Medicine, 300));
            Expect(id, s.hooked == 0f, $"more medicine than the addicts need left {s.hooked}");
            DrugTrade.ResetDay(s);
            Deal(id, s, false, null, (Flake, 400), (Medicine, 20));
            Expect(id, Near(s.hooked, 20f - CuredBy(20), 0.01f) && s.hookedTold == DrugStage.Trouble, $"400 flake and 20 medicine in one deal made {s.hooked}, stage {s.hookedTold}");
            (s.hooked, s.hookedTold) = (0f, DrugStage.None);
            DrugTrade.ResetDay(s);
            DrugTrade.Notify_Deal(s, Doses(Flake, 600), 40f);
            Expect(id, Near(s.hooked, 29f) && s.hookedTold == DrugStage.Trouble && EpidemicLetters(s).Count == 0, $"600 flake with medicine for one: {s.hooked} addicts, stage {s.hookedTold}");
            (s.hooked, s.hookedTold) = (30f, DrugStage.Epidemic);
            DrugTrade.ResetDay(s);
            DrugTrade.Notify_Deal(s, null, 1040f);
            Expect(id, Near(s.hooked, 4f), $"1040 silver of medicine left {s.hooked} of 30, expected 4");
            int entries = Entries(LWChronicleDefOf.LW_DrugEpidemicOver, s);
            DrugTrade.DailyStep(Comp, 1f);
            Expect(id, s.hookedTold == DrugStage.None && Entries(LWChronicleDefOf.LW_DrugEpidemicOver, s) == entries + 1, $"the day after the cure the stage is {s.hookedTold}");
            Faction owner = s.Settlement.Faction;
            FactionRelation ab = owner.RelationWith(Faction.OfPlayer), ba = Faction.OfPlayer.RelationWith(owner);
            ab.kind = ba.kind = FactionRelationKind.Hostile;
            Expect(id, DrugTrade.Cures(s, owner) && !DrugTrade.Cures(s, null), "medicine given to a hostile town does not cure, or a stranger's does");
            LivingWorldMod.Stored.drugEpidemics = false;
            s.hooked = 30f;
            DrugTrade.Notify_Deal(s, null, 400f);
            Expect(id, s.hooked == 30f && !DrugTrade.Cures(s, owner), $"with the setting off medicine moved the number to {s.hooked}");
        }

        private static void CureTooltip(string id, CompSettlementLife s)
        {
            Window(id, s, false, () => Expect(id, !Row(Medicine).GetPriceTooltip(TradeAction.PlayerSells).Contains("addict"), "medicine speaks of addicts in a town without one"), execute: false, new[] { (Medicine, 10) });
            foreach (bool gift in new[] { false, true })
            {
                s.hooked = 12f;
                DrugTrade.ResetDay(s);
                float cured = 0f;
                Deal(id, s, gift, () =>
                {
                    string tip = Row(Medicine).GetPriceTooltip(TradeAction.PlayerSells);
                    cured = DrugTrade.Project(s, null, DrugTrade.Medicine(TradeSession.deal.AllTradeables)).Cured;
                    string line = "LW_Drug_TipCureDeal".Translate(CountLabel.Of("LW_Drug_Addicts", Mathf.RoundToInt(cured)).Named("CURED")).Resolve();
                    Expect(id, tip.Contains("12 addicts") && tip.Contains("40 silver") && tip.Contains(line), $"gift {gift}: the medicine's tooltip lacks a number (deal line '{line}'):\n{tip}");
                    Expect(id, !Row(Medicine).GetPriceTooltip(TradeAction.PlayerBuys).Contains("addict"), "the buying price speaks of the cure");
                }, (Medicine, 20));
                Expect(id, Near(cured, CuredBy(20), 0.01f) && Near(12f - s.hooked, cured, 0.01f), $"gift {gift}: the deal cured {12f - s.hooked}, the tooltip said {cured}");
            }
            s.hooked = 12f;
            DrugTrade.ResetDay(s);
            Window(id, s, false, () =>
            {
                string tip = Row(Medicine).GetPriceTooltip(TradeAction.PlayerSells), flake = Row(Flake).GetPriceTooltip(TradeAction.PlayerSells);
                Expect(id, tip.Contains("LW_Drug_TipCureDealFew".Translate().Resolve()) && flake.Contains("LW_Drug_TipCureDealFew".Translate().Resolve()), $"medicine for less than one addict:\n{tip}\n{flake}");
            }, execute: false, new[] { (Medicine, 1), (Flake, 100) });
        }

        private static void CurePrice(string id, CompSettlementLife s)
        {
            LivingWorldMod.Stored.marketPrices = true;
            CommodityDef medicine = LWDefOf.LW_Medicine;
            s.importsDaily = null; // imports fade from day to day
            s.hookedTold = DrugStage.None;
            float made = Made(s, 0f, medicine), price = MarketTrade.PlayerFactorAt(s, medicine, playerBuys: false);
            s.hookedTold = DrugStage.Epidemic;
            float hookedMade = Made(s, 75f, medicine), hookedPrice = MarketTrade.PlayerFactorAt(s, medicine, playerBuys: false);
            Expect(id, made > 0f && hookedMade == made, $"a quarter hooked: the town makes {hookedMade} medicine, without addicts {made}");
            Expect(id, hookedPrice == price, $"a quarter hooked: medicine sells at {hookedPrice}, without addicts at {price}");
        }

        private static void Demand(string id, CompSettlementLife s)
        {
            LivingWorldMod.Stored.marketPrices = true;
            CommodityDef drugs = LWDefOf.LW_Drugs;
            FoodMade(s, 0f); // the town has a day's output to change below
            s.importsDaily = null;
            s.producedDaily[drugs.index] = s.DailyConsumption(drugs);
            s.stock[drugs.index] = s.TargetStock(drugs);
            float Price(DrugStage told)
            {
                (s.hooked, s.hookedTold) = (30f, told);
                return MarketTrade.PlayerFactorAt(s, drugs, playerBuys: false);
            }
            float trouble = Price(DrugStage.Trouble), epidemic = Price(DrugStage.Epidemic);
            Expect(id, epidemic / trouble > 1.05f && epidemic / trouble < 1.2f, $"a tenth hooked moves the price of drugs by {epidemic / trouble:F3}, expected 1.05 to 1.20");
            Expect(id, Near(DrugTrade.Demand(s, drugs), 3f) && DrugTrade.Demand(s, LWDefOf.LW_Food) == 0f, $"30 addicts use {DrugTrade.Demand(s, drugs)} units more, expected 3");
            float Left(DrugStage told)
            {
                s.hookedTold = told;
                Made(s, 30f, drugs, out float left);
                return left;
            }
            float used = Left(DrugStage.Trouble) - Left(DrugStage.Epidemic);
            Expect(id, Near(used, 3f, 0.01f), $"a day of the epidemic takes {used} units more from the stores, expected 3");
            LivingWorldMod.Stored.drugEpidemics = false;
            Expect(id, DrugTrade.Demand(s, drugs) == 0f, "with the setting off the addicts still use drugs");
        }

        private static void HookedStory(string id, CompSettlementLife s)
        {
            Settlement town = s.Settlement;
            CaptiveNews news = s.captiveNews;
            int fight = s.lastFightTicks;
            Pawn visitor = null;
            try
            {
                s.captiveNews = CaptiveNews.None;
                (s.hunger, s.famineDays) = (0f, 0);
                Comp.chronicle.entries.RemoveAll(e => e.worldObjectId == town.ID); // the case puts the Chronicle back
                s.lastFightTicks = SimClock.Now;
                (s.hooked, s.hookedTold) = (20f, DrugStage.Trouble);
                Expect(id, VisitorStories.StoryOf(Comp, town) == HomeStory.War, $"trouble in a town at war is told as {VisitorStories.StoryOf(Comp, town)}");
                (s.hooked, s.hookedTold) = (30f, DrugStage.Epidemic);
                Expect(id, VisitorStories.StoryOf(Comp, town) == HomeStory.Hooked, $"an epidemic in a town at war is told as {VisitorStories.StoryOf(Comp, town)}");
                s.hunger = 0.5f;
                Expect(id, VisitorStories.StoryOf(Comp, town) == HomeStory.Starving, $"an epidemic in a starving town is told as {VisitorStories.StoryOf(Comp, town)}");
                visitor = TestPeople.New(town.Faction.def.basicMemberKind ?? town.Faction.RandomPawnKind(), town.Faction);
                VisitorStories.ApplyArrivalStory(visitor, (byte)HomeStory.Hooked);
                Thought_Memory memory = visitor.needs?.mood?.thoughts.memories.GetFirstMemoryOfDef(LWThoughtDefOf.LW_Visitor_HomeHooked);
                Expect(id, memory != null && LWThoughtDefOf.LW_Visitor_HomeHooked.stages[0].baseMoodEffect == -6f, "a visitor from there does not carry the thought");
                Expect(id, "LW_Inspect_Story_Hooked".CanTranslate() && "LW_KnownVoices_StoryHooked".CanTranslate(), "the story has no words in the inspect pane or the report");
            }
            finally
            {
                (s.captiveNews, s.lastFightTicks) = (news, fight);
                visitor?.Destroy();
            }
        }

        private static void HomeTown(string id, CompSettlementLife s)
        {
            Map map = Neighbourhood.Home;
            List<Pawn> colonists = map?.mapPawns.FreeColonistsSpawned.Where(p => p.needs?.mood != null).Take(2).ToList();
            if (colonists == null || colonists.Count < 2)
            {
                Expect(id, false, "no two colonists at home");
                return;
            }
            List<PawnRoot> roots = Comp.roots.ToList();
            bool Minds(Pawn p) => p.needs.mood.thoughts.memories.GetFirstMemoryOfDef(LWThoughtDefOf.LW_HomeHookedByUs) != null;
            try
            {
                Comp.roots.Clear();
                Comp.roots.Add(new PawnRoot { pawn = colonists[0], settlementId = s.Settlement.ID, settlementName = s.Settlement.Label, factionId = s.Settlement.Faction.loadID });
                DrugTrade.Notify_Deal(s, Doses(Flake, 400));
                Expect(id, !Minds(colonists[0]), "trouble alone reached the colonist from there");
                DrugTrade.Notify_Deal(s, Doses(Flake, 600));
                Expect(id, s.hookedTold == DrugStage.Epidemic && Minds(colonists[0]) && !Minds(colonists[1]), $"stage {s.hookedTold}: the colonist from there minds {Minds(colonists[0])}, another {Minds(colonists[1])}");
                Expect(id, Told("LW_HomeNews_Hooked".Translate(colonists[0].Named("PAWN"), s.Settlement.Label.Named("HOME")).Resolve().StripTags()) == 1, "the news did not reach the colonist exactly once");
            }
            finally
            {
                Comp.roots.Clear();
                Comp.roots.AddRange(roots);
                foreach (Pawn p in colonists) p.needs.mood.thoughts.memories.RemoveMemoriesOfDef(LWThoughtDefOf.LW_HomeHookedByUs);
            }
        }

        private static ChemicalDef Psychite => DefDatabase<ChemicalDef>.GetNamed("Psychite");

        private static void Chemical(string id, CompSettlementLife s)
        {
            void Expects(string chemical, string after) => Expect(id, s.hookedOn == chemical, $"after {after} the town is hooked on '{s.hookedOn}', expected '{chemical}'");
            DrugTrade.Notify_Deal(s, new Dictionary<ThingDef, int> { [Drug("GoJuice")] = 100, [Flake] = 40, [Drug("Yayo")] = 100 });
            Expects("Psychite", "100 go-juice, 40 flake and 100 yayo in one deal");
            DrugTrade.Notify_Deal(s, Doses(Drug("GoJuice"), 100));
            Expects("Psychite", "a small sale of go-juice");
            DrugTrade.Notify_Deal(s, Doses(Drug("GoJuice"), 1000));
            Expects("GoJuice", "a sale of go-juice that hooks more than there were");
            DrugTrade.Notify_Deal(s, null, 10000f);
            Expects(null, "the cure of all");
            DrugTrade.Notify_Deal(s, Doses(Flake, 20));
            s.hooked = 0.05f;
            DrugTrade.DailyStep(Comp, 1f);
            Expects(null, "the last addict's recovery");
        }

        private static bool Addicted(Pawn p) => p.health.hediffSet.HasHediff(Psychite.addictionHediff);

        private static IncidentContext From(CompSettlementLife s, ContextKind kind, int partyId = -1) => new IncidentContext
        {
            kind = kind, partyId = partyId, originId = s.Settlement.ID, originName = s.Settlement.Label, factionId = s.Settlement.Faction.loadID, createdTicks = Find.TickManager.TicksGame,
        };

        /// <summary>A grown member of the faction who could become an addict and is none.</summary>
        private static Pawn Member(Faction f)
        {
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            for (int i = 0; i < 40; i++)
            {
                Pawn p = TestPeople.New(kind, f);
                if (p.DevelopmentalStage.Adult() && !p.IsTeetotaler() && !AddictionUtility.AddictedToAnything(p) && (p.genes == null || p.genes.AddictionChanceFactor(Psychite) > 0f)) return p;
                p.Destroy();
            }
            throw new InvalidOperationException($"no member of {f.Name} can be hooked");
        }

        /// <summary>Runs a body with a group of this many people of the town's faction on the colony's map, and takes the group apart after it.</summary>
        internal static void WithGroup(CompSettlementLife s, int count, IncidentContext scope, Action<Lord> body)
        {
            Map map = Neighbourhood.Home ?? throw new InvalidOperationException("no colony map");
            Faction f = s.Settlement.Faction;
            var people = new List<Pawn>();
            Lord lord = null;
            IncidentContext previous = Bridge.Scope;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    people.Add(Member(f));
                    GenSpawn.Spawn(people[i], CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                }
                Bridge.Scope = scope;
                lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, people);
                Bridge.Scope = previous;
                body(lord);
            }
            finally
            {
                Bridge.Scope = previous;
                if (lord != null) Comp.contexts.RemoveAll(c => c.lordId == lord.loadID);
                foreach (Pawn p in people)
                {
                    p.GetLord()?.Notify_PawnLost(p, PawnLostCondition.Vanished);
                    if (!p.Destroyed) p.Destroy();
                }
                if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            }
        }

        private static void ArrivalCounts(string id, CompSettlementLife s)
        {
            s.hookedOn = Psychite.defName;
            foreach ((int people, int few, int tenth, int most) in new[] { (3, 0, 1, 1), (5, 0, 1, 1), (12, 0, 1, 3) })
                WithGroup(s, people, null, lord =>
                {
                    foreach ((float hooked, DrugStage told, int expected) in new[] { (12f, DrugStage.Trouble, few), (30f, DrugStage.Epidemic, tenth), (75f, DrugStage.Epidemic, most) })
                    {
                        (s.hooked, s.hookedTold) = (hooked, told);
                        for (int again = 0; again < 2; again++) DrugTrade.HookArrivals(lord, From(s, ContextKind.Visit)); // those already addicted count
                        int addicts = lord.ownedPawns.Count(Addicted);
                        Expect(id, addicts == expected && DrugTrade.AddictsAmong(s, people) == expected, $"{hooked} addicts of 300: {addicts} of a group of {people} are addicts, expected {expected}");
                        foreach (Pawn p in lord.ownedPawns.Where(Addicted).ToList()) p.health.RemoveHediff(p.health.hediffSet.GetFirstHediffOfDef(Psychite.addictionHediff));
                    }
                });
        }

        private static void ArrivalsSpared(string id, CompSettlementLife s)
        {
            Faction f = s.Settlement.Faction;
            Pawn ruler = f.leader;
            bool figures = LivingWorldMod.Stored.figures;
            Figure figure = null;
            (s.hooked, s.hookedTold, s.hookedOn) = (75f, DrugStage.Epidemic, Psychite.defName);
            try
            {
                LivingWorldMod.Stored.figures = true;
                WithGroup(s, 3, null, lord =>
                {
                    List<Pawn> people = lord.ownedPawns.ToList();
                    void Nobody(string why, IncidentContext ctx)
                    {
                        DrugTrade.HookArrivals(lord, ctx);
                        Expect(id, !people.Any(Addicted), $"{why}: {people.Count(Addicted)} addicts in the group");
                    }
                    Nobody("a raid that only guesses its town", From(s, ContextKind.Raid));
                    s.hookedOn = "LW_NoSuchChemical";
                    Nobody("a chemical that is gone", From(s, ContextKind.Visit));
                    s.hookedOn = null;
                    Nobody("no chemical known", From(s, ContextKind.Visit));
                    s.hookedOn = Psychite.defName;
                    LivingWorldMod.Stored.drugEpidemics = false;
                    Nobody("the setting off", From(s, ContextKind.Visit));
                    LivingWorldMod.Stored.drugEpidemics = true;
                    people[0].mindState.wantsToTradeWithColony = true;
                    figure = Figures.Register(people[1], FigureRole.Traveller, s.Settlement);
                    f.leader = people[2];
                    Nobody("a trader, a known figure and the ruler", From(s, ContextKind.Visit));
                    Expect(id, figure != null, "the known figure could not be registered");
                    f.leader = ruler;
                    DrugTrade.HookArrivals(lord, From(s, ContextKind.Raid, partyId: 1));
                    Expect(id, Addicted(people[2]) && people.Count(Addicted) == 1, $"a war band from the town: {people.Count(Addicted)} addicts, the only free member is one: {Addicted(people[2])}");
                    Comp.figures.Remove(figure); // before the group is taken apart: its pawn dies with it
                    Figures.ResetCache();
                });
            }
            finally
            {
                f.leader = ruler;
                LivingWorldMod.Stored.figures = figures;
                if (figure != null) Comp.figures.Remove(figure);
                Figures.ResetCache();
            }
        }

        private static void WalkIn(string id, CompSettlementLife s)
        {
            (s.hooked, s.hookedTold, s.hookedOn) = (30f, DrugStage.Epidemic, Psychite.defName);
            WithGroup(s, 3, From(s, ContextKind.Visit), lord =>
            {
                Pawn first = lord.ownedPawns[0];
                Expect(id, Bridge.ContextOf(lord)?.originId == s.Settlement.ID && !lord.ownedPawns.Any(Addicted), "the group has no home town, or its addicts were chosen before its trader");
                first.mindState.wantsToTradeWithColony = true; // as vanilla does after the lord is made
                Expect(id, Comp.drugArrivals.Any(a => a.lord == lord && a.ctx == Bridge.ContextOf(lord)), "arrival missing from its world");
                DrugTrade.Tick(Comp);
                Expect(id, Comp.drugArrivals.Count == 0, "drained arrivals still held by the world");
                Expect(id, !Addicted(first) && lord.ownedPawns.Count(Addicted) == 1, $"{lord.ownedPawns.Count(Addicted)} of 3 are addicts, the trader is one: {Addicted(first)}");
            });
        }

        private static void BeforeSave()
        {
            CompSettlementLife s = PickTown();
            if (s == null) return;
            savedTown = s.Settlement.ID;
            (s.drugOpening, s.drugExposure, s.drugCured) = (0f, 43.5d, 1f);
            (s.hooked, s.hookedTold, s.hookedOn) = (SavedHooked, DrugStage.Epidemic, Psychite.defName);
            Map map = Neighbourhood.Home;
            Faction f = s.Settlement.Faction;
            Pawn trader = Member(f), guard = Member(f);
            foreach (Pawn p in new[] { trader, guard })
                GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
            var previous = Bridge.Scope;
            try
            {
                Bridge.Scope = From(s, ContextKind.Trade);
                Lord lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, new[] { trader, guard });
                trader.mindState.wantsToTradeWithColony = true;
                (savedLord, savedTrader) = (lord.loadID, trader.thingIDNumber);
                Expect("G4", Comp.drugArrivals.Any(a => a.lord == lord) && !Addicted(guard), "no arrival waiting at save");
            }
            finally { Bridge.Scope = previous; }
        }

        private static void AfterReload()
        {
            if (savedTown < 0) return;
            reloadChecked = true;
            Comp.WorldComponentTick();
            Lord lord = VisitorStories.FindLord(savedLord);
            Pawn guard = lord.ownedPawns.Single(p => p.thingIDNumber != savedTrader);
            Expect("G4", Addicted(guard) && lord.ownedPawns.Count(Addicted) == 1, "arrival lost or trader hooked on reload");
            if (Addicted(guard)) guard.health.RemoveHediff(guard.health.hediffSet.GetFirstHediffOfDef(Psychite.addictionHediff));
            const string slot = "LW-drugs-consumed";
            GameDataSaveLoader.SaveGame(slot);
            AutoTest.SecondLoadName = slot;
            AutoTest.AfterSecondLoad.Add(() =>
            {
                Comp.WorldComponentTick();
                Expect("G4", !VisitorStories.FindLord(savedLord).ownedPawns.Any(Addicted), "drained arrival reapplied after a second load");
                System.IO.File.Delete(GenFilePaths.FilePathForSavedGame(slot));
            });
            foreach (CompSettlementLife s in Comp.activeSettlements.Concat(new[] { Saved() }).Where(x => x != null).Distinct())
            {
                bool saved = s.Settlement.ID == savedTown;
                if (saved) Expect("D20", s.drugExposure == 43.5d && s.drugCured == 1f, "daily exposure lost on reload");
                Expect("D20", s.hooked == (saved ? SavedHooked : 0f) && s.hookedTold == (saved ? DrugStage.Epidemic : DrugStage.None) && s.hookedOn == (saved ? Psychite.defName : null),
                    $"{s.Settlement.Label} came back with {s.hooked} addicts, stage {s.hookedTold}, hooked on '{s.hookedOn}'");
            }
        }

        private static CompSettlementLife Saved() => Find.WorldObjects.Settlements.FirstOrDefault(t => t.ID == savedTown)?.GetComponent<CompSettlementLife>();

        private static IEnumerable<string> Finish()
        {
            Expect("D20", ran && reloadChecked, "the cases or the reload did not run");
            CompSettlementLife s = Saved();
            Expect("D21", s == null || s.hooked > 0f && s.hooked < SavedHooked, $"after the days since the save the town has {s?.hooked} addicts, saved with {SavedHooked}"); // null: a war took the town
            LivingWorldMod.PrepareForRemoval();
            Expect("D22", Comp.preparedForRemoval && !DrugTrade.On && Find.WorldObjects.Settlements.All(t => t.GetComponent<CompSettlementLife>() is not { } life || life.hooked == 0f && life.hookedTold == DrugStage.None && life.hookedOn == null),
                "a prepared save still holds addicts");
            return problems;
        }
    }
}
