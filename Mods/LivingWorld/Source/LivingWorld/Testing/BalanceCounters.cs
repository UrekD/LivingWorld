using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Opt-in, unsaved balance measurements for tests. No random draw or simulation decision reads them.</summary>
    public static class BalanceCounters
    {
        public static readonly bool Enabled = Environment.GetEnvironmentVariable("LIVINGWORLD_BALANCE") == "1";
        public static bool On => AutoTest.Active && Enabled;

        private sealed class TownStat
        {
            public string Name = "?";
            public int Days, Attacks, Storms;
        }

        private sealed class PairStat
        {
            public string Attacker = "?", Town = "?";
            public int Attacks, Battles, Repelled, Captures, Razes;
        }

        private sealed class PeopleStat
        {
            public string Name = "?";
            public int Days;
        }

        private sealed class TreasuryStat
        {
            public double Average, Highest, MarauderGarrison;
            public string HighestName = "?";
        }

        private struct Rate
        {
            public double Value;
            public string Name;
            public int Count;
            public Rate(double value, string name, int count) { Value = value; Name = name; Count = count; }
        }

        private static readonly Dictionary<int, TownStat> towns = new Dictionary<int, TownStat>();
        private static readonly Dictionary<(int attacker, int town), PairStat> pairs = new Dictionary<(int attacker, int town), PairStat>();
        private static readonly HashSet<int> launchedParties = new HashSet<int>();
        private static readonly Dictionary<string, double> silver = new Dictionary<string, double>();
        private static readonly Dictionary<int, TreasuryStat> treasuryYears = new Dictionary<int, TreasuryStat>();
        private static readonly Dictionary<int, PeopleStat> broke = new Dictionary<int, PeopleStat>();
        private static readonly List<double> razingStorms = new List<double>();
        private static int elapsedDays, totalAttacks, totalBattles, totalRepelled;
        private static int brokeFactionDays, marauderFactionDays;
        private static double marauderGarrisonSum, marauderHighest;
        private static string marauderHighestName = "?";
        private static long lastNow;
        private static bool haveNow, historyWritten, testWritten;

        public static void ResetStatics()
        {
            if (!Enabled) return;
            towns.Clear(); pairs.Clear(); launchedParties.Clear(); silver.Clear(); treasuryYears.Clear(); broke.Clear(); razingStorms.Clear();
            elapsedDays = totalAttacks = totalBattles = totalRepelled = 0;
            brokeFactionDays = marauderFactionDays = 0;
            marauderGarrisonSum = marauderHighest = 0;
            marauderHighestName = "?";
            lastNow = 0; haveNow = historyWritten = testWritten = false;
        }

        /// <summary>One read-only sample after a simulated day.</summary>
        public static void Day(LivingWorldComponent comp)
        {
            if (!On || comp == null) return;
            elapsedDays++;
            lastNow = SimClock.Now;
            haveNow = true;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                TownStat town = TownFor(s);
                if (town != null) town.Days++;
            }
            foreach (FactionState fs in comp.factionStates)
            {
                if (!Eligible(fs)) continue;
                if (fs.treasury <= 0.01f)
                {
                    if (!broke.TryGetValue(fs.factionId, out PeopleStat people))
                    {
                        people = new PeopleStat { Name = fs.Name };
                        broke.Add(fs.factionId, people);
                    }
                    people.Name = fs.Name;
                    people.Days++;
                    brokeFactionDays++;
                }
                if (!IsMarauder(fs)) continue;
                double garrison = 0;
                foreach (CompSettlementLife s in fs.settlements) garrison += s.garrison;
                marauderGarrisonSum += garrison;
                marauderFactionDays++;
                if (garrison > marauderHighest)
                {
                    marauderHighest = garrison;
                    marauderHighestName = fs.Name;
                }
            }
            if (!SimClock.InHistory) Year(comp, elapsedDays / GenDate.DaysPerYear);
        }

        /// <summary>A treasury snapshot at year zero, each tenth year, and the final history year.</summary>
        public static void Year(LivingWorldComponent comp, int year, bool force = false)
        {
            if (!On || comp == null || year < 0) return;
            bool final = year == WorldHistory.LastYearsUsed;
            if (!force && year % 10 != 0 && !final) return;
            var sample = new TreasuryStat();
            int people = 0;
            double total = 0, highest = double.NegativeInfinity;
            foreach (FactionState fs in comp.factionStates)
            {
                if (!Eligible(fs)) continue;
                people++;
                total += fs.treasury;
                if (fs.treasury > highest)
                {
                    highest = fs.treasury;
                    sample.HighestName = fs.Name;
                }
                if (IsMarauder(fs))
                    foreach (CompSettlementLife s in fs.settlements) sample.MarauderGarrison += s.garrison;
            }
            sample.Average = people == 0 ? 0 : total / people;
            sample.Highest = people == 0 ? 0 : highest;
            if (people == 0) sample.HighestName = "-";
            treasuryYears[year] = sample;
        }

        /// <summary>Signed treasury flows are income positive and spending negative; loot and tribute are gross transfer volumes.</summary>
        public static void Silver(string flow, double amount)
        {
            if (!On) return;
            silver.TryGetValue(flow, out double old);
            silver[flow] = old + amount;
        }

        /// <summary>Count a travelling attack once, keyed by its party so its later battle is not counted twice.</summary>
        public static void Launch(Faction attacker, CompSettlementLife target, int partyId)
        {
            if (!On || attacker == null || target?.Settlement == null) return;
            PairStat pair = PairFor(attacker, target);
            TownStat town = TownFor(target);
            pair.Attacks++;
            town.Attacks++;
            town.Storms++;
            totalAttacks++;
            if (partyId >= 0) launchedParties.Add(partyId);
        }

        /// <summary>Count an attack at battle entry; a travelling party already counted at launch is de-duplicated by party id.</summary>
        public static void Attack(Faction attacker, CompSettlementLife target, int partyId)
        {
            if (!On || attacker == null || target?.Settlement == null) return;
            if (partyId >= 0 && launchedParties.Remove(partyId)) return;
            PairStat pair = PairFor(attacker, target);
            TownStat town = TownFor(target);
            pair.Attacks++;
            town.Attacks++;
            town.Storms++;
            totalAttacks++;
        }

        /// <summary>Record a battle outcome after its result is known.</summary>
        public static void Battle(Faction attacker, CompSettlementLife target, BattleResult result)
        {
            if (!On || attacker == null || target?.Settlement == null) return;
            PairStat pair = PairFor(attacker, target);
            TownStat town = TownFor(target);
            pair.Battles++;
            totalBattles++;
            if (!result.attackerWon)
            {
                pair.Repelled++;
                totalRepelled++;
            }
            if (result.captured) pair.Captures++;
            if (result.razed)
            {
                pair.Razes++;
                razingStorms.Add(town.Storms);
                town.Storms = 0;
            }
        }

        public static void LogHistory(LivingWorldComponent comp)
        {
            if (!On || historyWritten || comp == null) return;
            Year(comp, WorldHistory.LastYearsUsed, force: true);
            Write(comp, "history");
            historyWritten = true;
        }

        public static void LogTest()
        {
            if (!On || testWritten) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null)
            {
                Log.ResetMessageCount();
                Fact("test", "status", "no_world");
                testWritten = true;
                return;
            }
            Year(comp, elapsedDays / GenDate.DaysPerYear, force: true);
            Write(comp, "test");
            testWritten = true;
        }

        private static bool Eligible(FactionState fs) =>
            fs?.faction?.def != null && !fs.faction.defeated && FactionState.IsSimulated(fs.faction);

        private static bool IsMarauder(FactionState fs) =>
            fs.faction.def.permanentEnemy || fs.TraitFactor(t => t.tradeVolume) < 0.5f;

        private static TownStat TownFor(CompSettlementLife settlement)
        {
            if (settlement?.Settlement == null) return null;
            int id = settlement.Settlement.ID;
            if (!towns.TryGetValue(id, out TownStat town))
            {
                town = new TownStat();
                towns.Add(id, town);
            }
            town.Name = Clean(settlement.Settlement.Label);
            return town;
        }

        private static PairStat PairFor(Faction attacker, CompSettlementLife target)
        {
            var key = (attacker.loadID, target.Settlement.ID);
            if (!pairs.TryGetValue(key, out PairStat pair))
            {
                pair = new PairStat();
                pairs.Add(key, pair);
            }
            pair.Attacker = Clean(attacker.Name);
            pair.Town = Clean(target.Settlement.Label);
            return pair;
        }

        private static void Write(LivingWorldComponent comp, string scope)
        {
            Log.ResetMessageCount();
            if (!haveNow)
            {
                lastNow = SimClock.Now;
                haveNow = true;
            }
            Fact(scope, "run_days", elapsedDays);
            Fact(scope, "attacks_total", totalAttacks);
            WriteDistribution(scope, "town_year", TownRates());
            WriteDistribution(scope, "pair_year", PairRates());
            int mostTown = 0, mostPair = 0;
            string mostTownName = "-", mostPairName = "-";
            foreach (TownStat town in towns.Values)
                if (town.Attacks > mostTown) { mostTown = town.Attacks; mostTownName = town.Name; }
            foreach (PairStat pair in pairs.Values)
                if (pair.Attacks > mostPair) { mostPair = pair.Attacks; mostPairName = pair.Attacker + "/" + pair.Town; }
            Fact(scope, "town_attacks_most", Named(mostTown, mostTownName));
            Fact(scope, "pair_attacks_most", Named(mostPair, mostPairName));
            Fact(scope, "battles", totalBattles);
            Fact(scope, "repelled_count", totalRepelled);
            Fact(scope, "repelled_share", totalAttacks == 0 ? 0 : (double)totalRepelled / totalAttacks);
            Fact(scope, "repelled_of_battles", totalBattles == 0 ? 0 : (double)totalRepelled / totalBattles);
            double storms = 0;
            foreach (double n in razingStorms) storms += n;
            if (razingStorms.Count > 0) storms /= razingStorms.Count;
            Fact(scope, "storms_before_razing_mean", storms);
            var stormValues = new List<double>(razingStorms);
            Fact(scope, "storms_before_razing_median", Percentile(stormValues, 0.5));
            Fact(scope, "storms_before_razing_p95", Percentile(stormValues, 0.95));
            double highestStorm = 0;
            foreach (double n in stormValues) if (n > highestStorm) highestStorm = n;
            Fact(scope, "storms_before_razing_highest", highestStorm);
            Fact(scope, "razings", razingStorms.Count);

            List<Rate> wars = WarRates(comp, out int withoutBattle);
            WriteDistribution(scope, "war_days", wars);
            Fact(scope, "wars_started", wars.Count);
            Fact(scope, "wars_without_battle", withoutBattle);

            double years = Math.Max(1, elapsedDays) / (double)GenDate.DaysPerYear;
            foreach (string flow in new[] { "taxes", "garrison_upkeep", "trade_profit", "founding", "roads", "court", "loot", "tribute" })
                Fact(scope, "silver_" + flow + "_per_year", Silver(flow) / years);

            Fact(scope, "treasury_samples", treasuryYears.Count);
            List<int> sampleYears = new List<int>(treasuryYears.Keys);
            sampleYears.Sort();
            foreach (int year in sampleYears)
            {
                TreasuryStat sample = treasuryYears[year];
                Fact(scope, $"treasury_year_{year}_average", sample.Average);
                Fact(scope, $"treasury_year_{year}_highest", Named(sample.Highest, sample.HighestName));
                Fact(scope, $"marauder_garrison_year_{year}", sample.MarauderGarrison);
            }
            Fact(scope, "broke_faction_days", brokeFactionDays);
            Fact(scope, "broke_people", broke.Count);
            PeopleStat poorest = null;
            foreach (PeopleStat people in broke.Values)
                if (poorest == null || people.Days > poorest.Days || people.Days == poorest.Days && string.CompareOrdinal(people.Name, poorest.Name) < 0)
                    poorest = people;
            Fact(scope, "broke_days_highest", poorest == null ? Named(0, "-") : Named(poorest.Days, poorest.Name));
            Fact(scope, "marauder_people_days", marauderFactionDays);
            Fact(scope, "marauder_garrison_mean", marauderFactionDays == 0 ? 0 : marauderGarrisonSum / marauderFactionDays);
            Fact(scope, "marauder_garrison_highest", Named(marauderHighest, marauderHighestName));
        }

        private static List<Rate> TownRates()
        {
            var rates = new List<Rate>();
            foreach (TownStat town in towns.Values)
            {
                int days = town.Days > 0 ? town.Days : Math.Max(1, elapsedDays);
                if (days >= GenDate.DaysPerYear) // a rate of a town that stood for days says nothing: one attack on its first day is 60 a year
                    rates.Add(new Rate(town.Attacks / (days / (double)GenDate.DaysPerYear), town.Name, town.Attacks));
            }
            return rates;
        }

        private static List<Rate> PairRates()
        {
            var rates = new List<Rate>();
            foreach (KeyValuePair<(int attacker, int town), PairStat> entry in pairs)
            {
                PairStat pair = entry.Value;
                int days = towns.TryGetValue(entry.Key.town, out TownStat town) ? town.Days : 0;
                if (days <= 0) days = Math.Max(1, elapsedDays);
                if (days < GenDate.DaysPerYear) continue;
                rates.Add(new Rate(pair.Attacks / (days / (double)GenDate.DaysPerYear), pair.Attacker + "/" + pair.Town, pair.Attacks));
            }
            return rates;
        }

        private static List<Rate> WarRates(LivingWorldComponent comp, out int withoutBattle)
        {
            var rates = new List<Rate>();
            withoutBattle = 0;
            foreach (War war in comp.wars)
            {
                if (war.ancient) continue;
                long end = war.ended ? war.endTicks : lastNow;
                double days = Math.Max(0, (end - (long)war.startTicks) / (double)GenDate.TicksPerDay);
                rates.Add(new Rate(days, Clean(war.nameA) + "/" + Clean(war.nameB), war.battles));
                if (war.battles == 0) withoutBattle++;
            }
            return rates;
        }

        private static void WriteDistribution(string scope, string prefix, List<Rate> rates)
        {
            var values = new List<double>(rates.Count);
            foreach (Rate rate in rates) values.Add(rate.Value);
            Fact(scope, prefix + "_median", Percentile(values, 0.5));
            Fact(scope, prefix + "_p95", Percentile(values, 0.95));
            Rate highest = Highest(rates);
            Fact(scope, prefix + "_highest", Named(highest.Value, highest.Name));
            Fact(scope, prefix + "_highest_count", highest.Count);
        }

        private static double Percentile(List<double> values, double fraction)
        {
            if (values.Count == 0) return 0;
            values.Sort();
            double at = (values.Count - 1) * fraction;
            int low = (int)at, high = (int)Math.Ceiling(at);
            return values[low] + (values[high] - values[low]) * (at - low);
        }

        private static Rate Highest(List<Rate> rates)
        {
            if (rates.Count == 0) return new Rate(0, "-", 0);
            Rate best = rates[0];
            foreach (Rate rate in rates)
                if (rate.Value > best.Value || rate.Value == best.Value && string.CompareOrdinal(rate.Name, best.Name) < 0)
                    best = rate;
            return best;
        }

        private static double Silver(string flow) => silver.TryGetValue(flow, out double value) ? value : 0;

        private static string Named(double value, string name) =>
            value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "@" + Clean(name);

        private static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return "?";
            return text.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ")
                .Replace("=", "_").Replace(":", "_").Replace("@", "_").Replace(" ", "_");
        }

        private static void Fact(string scope, string key, int value) =>
            Fact(scope, key, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

        private static void Fact(string scope, string key, double value) =>
            Fact(scope, key, value.ToString("R", System.Globalization.CultureInfo.InvariantCulture));

        private static void Fact(string scope, string key, string value) =>
            Log.Message($"[LivingWorld:balance] scope={scope} {key}={value}");
    }
}
