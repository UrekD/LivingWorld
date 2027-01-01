using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// The Reeve checks (specs/storyteller-reeve.md): the def shape (the two commerce comps sit in Cassandra's positions
    /// with Cassandra's numbers, every other comp type-identical), the rate curve, the Neighbours stand-down gate and the
    /// A/B's commerce-fire observer. Registered for the "reeve" plan only (LivingWorldStartup); the control and the test
    /// arm differ by LIVINGWORLD_STORYTELLER alone. Also what a player meets: the save never names the def, a reload keeps the choice, a switch in the game's page
    /// gives the commerce back, the Region page explains the rate. The plan "reeveremoval" makes the saves for tools/removal-check.sh. Red-first history: on the def-only base the curve and the gate
    /// failed loudly (LivingWorld.Reeve missing) and the def-shape check failed on the placeholder comps.
    /// </summary>
    public static class ReeveChecks
    {
        private const string Tag = "[LivingWorld:test] reeve: ";
        private static readonly string[] CommerceIncidents = { "TraderCaravanArrival", "VisitorGroup" };
        private static readonly string[] ScalarFields = { "incident", "minDaysPassed", "minSpacingDays", "baseIncidentsPerYear", "onDays", "offDays" };

        public static void Register()
        {
            AutoTest.Checks.Add(DefShape);
            AutoTest.Checks.Add(Curve);
            AutoTest.Checks.Add(FirstStep);
            AutoTest.Checks.Add(BestTied);
            AutoTest.Checks.Add(Gate);
            AutoTest.Checks.Add(Live);
            AutoTest.Checks.Add(Summary);
            AutoTest.Checks.Add(CassandraRate);
            AutoTest.Checks.Add(Dates);
            AutoTest.Checks.Add(DayTies);
            AutoTest.Checks.Add(() => reloadSeen ? ReloadProblems : new List<string> { "the run was never saved and loaded halfway" });
            // The last ones change the storyteller and put it back.
            AutoTest.Checks.Add(Switch);
            AutoTest.Checks.Add(SilentHook);
            AutoTest.Checks.Add(OtherPatches);
            ReeveCensusChecks.Register();
            AutoTest.AfterReload.Add(AfterReload);
            var tied = new List<string> { "tied visits: the halfway reload did not run the checks" };
            AutoTest.AfterReload.Add(() => BridgeChecks.CheckTiedVisits(tied));
            AutoTest.Checks.Add(() => tied);
            AutoTest.DailyMetrics.Add(Metrics);
        }

        /// <summary>Plan reeveremoval: only the saves for tools/removal-check.sh.</summary>
        public static void RegisterRemoval()
        {
            if (AutoTest.LoadSaveName == null) AutoTest.Checks.Add(RemovalSaves);
        }

        internal static List<string> ReturnLoad(string name)
        {
            var bad = new List<string>();
            RemovalLetters.Check(RemovalLetters.Read(name), bad);
            bool raw = name == "LW-reeve-raw";
            if (Find.Storyteller.def != (raw ? Reeve.Def : StorytellerDefOf.Cassandra) || (CommerceComps() > 0) != raw)
                bad.Add($"{name} restored {Find.Storyteller.def?.defName} with {CommerceComps()} commerce components");
            return bad;
        }

        /// <summary>The storyteller this run selected: the environment's name, or Cassandra (the control arm).</summary>
        private static string ExpectedStoryteller()
        {
            string env = Environment.GetEnvironmentVariable("LIVINGWORLD_STORYTELLER");
            return string.IsNullOrEmpty(env) ? StorytellerDefOf.Cassandra.defName : env;
        }

        /// <summary>LW_Reeve against Cassandra: same comp count and order; the trader/visitor slots carry the commerce
        /// comp class with Cassandra's incident and spacing; every other slot keeps its exact class.</summary>
        public static IEnumerable<string> DefShape()
        {
            var bad = new List<string>();
            StorytellerDef reeve = DefDatabase<StorytellerDef>.GetNamedSilentFail("LW_Reeve");
            if (reeve == null)
            {
                bad.Add("def LW_Reeve missing");
                return bad;
            }
            List<StorytellerCompProperties> cassandra = StorytellerDefOf.Cassandra.comps, reeveComps = reeve.comps;
            if (cassandra == null || reeveComps == null || cassandra.Count != reeveComps.Count)
            {
                bad.Add($"comp count: Cassandra {cassandra?.Count.ToString() ?? "null"} vs Reeve {reeveComps?.Count.ToString() ?? "null"} (positions must not drift)");
                return bad;
            }
            for (int i = 0; i < cassandra.Count; i++)
            {
                StorytellerCompProperties a = cassandra[i], b = reeveComps[i];
                if (a is StorytellerCompProperties_FactionInteraction fa && Array.IndexOf(CommerceIncidents, fa.incident?.defName) >= 0)
                {
                    if (b.GetType().Name != "StorytellerCompProperties_LW_Commerce")
                        bad.Add($"comp {i} ({fa.incident?.defName}): class {b.GetType().Name}, expected StorytellerCompProperties_LW_Commerce in Cassandra's position");
                    CompareScalars(bad, i, a, b);
                }
                else if (a.GetType() != b.GetType())
                {
                    bad.Add($"comp {i}: {a.GetType().Name} vs {b.GetType().Name} (every non-commerce comp must be verbatim)");
                }
                else
                {
                    CompareScalars(bad, i, a, b);
                }
            }
            return bad;
        }

        private static void CompareScalars(List<string> bad, int i, StorytellerCompProperties a, StorytellerCompProperties b)
        {
            foreach (string name in ScalarFields)
            {
                FieldInfo fa = a.GetType().GetField(name), fb = b.GetType().GetField(name);
                if (fa == null || fb == null) continue;
                object va = fa.GetValue(a), vb = fb.GetValue(b);
                if (va == null || vb == null) continue;
                if (!Equals(va, vb)) bad.Add($"comp {i} field {name}: Cassandra {va} vs Reeve {vb}");
            }
        }

        private const float CurveRange = Neighbours.Range;
        /// <summary>The least, a middle and the full share of friendly factions the game thins every storyteller's visits by.</summary>
        private static readonly float[] Friends = { 0.6f, 0.8f, 1f };

        /// <summary>A made-up town, a neutral village without a name for us unless told otherwise.</summary>
        private static Reeve.TownTerms Town(int faction, int goodwill = 0, float fame = 0f, float distance = 10f, bool pact = false, bool road = false, bool war = false,
            bool link = false, bool trades = true) => new Reeve.TownTerms(null, faction, goodwill, fame, 1f, distance, false, pact, road, war, link, trades);

        /// <summary>The colonies the curve is tried on, from nobody in reach to more ties than the ceiling needs.</summary>
        private static List<(string Name, List<Reeve.TownTerms> Towns)> Colonies() => new List<(string, List<Reeve.TownTerms>)>
        {
            ("nobody", new List<Reeve.TownTerms>()),
            ("a neutral village", new List<Reeve.TownTerms> { Town(1) }),
            ("neutral, no merchants", new List<Reeve.TownTerms> { Town(1, trades: false) }),
            ("one friend", new List<Reeve.TownTerms> { Town(1, 40, 0.3f), Town(2, distance: 16f, link: true) }),
            ("friends, some without merchants", new List<Reeve.TownTerms> { Town(1, 40, 0.3f, trades: false), Town(2, 20, distance: 14f), Town(3, 70, 0.4f, trades: false) }),
            ("connected", new List<Reeve.TownTerms> { Town(1, 60, 0.5f, 6f, pact: true, road: true, link: true), Town(2, 10, distance: 15f) }),
            ("everybody's friend", new List<Reeve.TownTerms> { Town(1, 100, 1f, 3f, true, true), Town(2, 100, 1f, 3f, true, true), Town(3, 100, 1f, 3f, true, true) })
        };

        /// <summary>
        /// The visits a year (specs/storyteller-reeve.md section 3) on made-up colonies: no ties are Cassandra's numbers exactly; every term raises them; they are never fewer
        /// than Cassandra's plus the daily check of Neighbours, up to the ceiling itself; a war near by lowers them, the traders by something a player notices, but never below Cassandra's. Nobody comes without a friendly faction.
        /// </summary>
        public static IEnumerable<string> Curve()
        {
            var bad = new List<string>();
            LivingWorldTuningDef t = Tuning.T;
            if (t == null)
            {
                bad.Add("curve: tuning def missing");
                return bad;
            }
            Reeve.Ties Ties(List<Reeve.TownTerms> towns, float renown = 1f) => Reeve.Ties.Of(towns, CurveRange, renown);
            float Rate(bool traders, Reeve.Ties ties, float friends) => Reeve.VisitsPerYear(traders, ties, friends, t);

            foreach (bool traders in new[] { true, false })
            {
                string kind = traders ? "traders" : "visitors";
                float hers = StorytellerDefOf.Cassandra.comps.OfType<StorytellerCompProperties_FactionInteraction>()
                    .First(c => c.incident == (traders ? IncidentDefOf.TraderCaravanArrival : IncidentDefOf.VisitorGroup)).baseIncidentsPerYear;
                float ceiling = traders ? t.reeveCommerceMaxTradersPerYear : t.reeveCommerceMaxVisitorsPerYear;
                Expect(bad, Rate(traders, default, 0f), 0f, $"{kind} without a friendly faction");
                foreach (float friends in Friends)
                {
                    float least = friends * hers;
                    Expect(bad, Rate(traders, default, friends), least, $"{kind} without ties (Cassandra's)");
                    foreach ((string name, List<Reeve.TownTerms> towns) in Colonies())
                    {
                        string where = $"{kind}, {name}, friends {friends:0.0}";
                        Reeve.Ties ties = Ties(towns);
                        float rate = Rate(traders, ties, friends);
                        if (rate < least - 0.0001f || rate > ceiling) bad.Add($"curve: {where}: {rate:0.###} a year is outside {least:0.#} to {ceiling:0.#}");
                        (float moreTraders, float moreVisitors) = Neighbours.PerYear(ties);
                        float both = least + (traders ? moreTraders : moreVisitors);
                        if (rate < Math.Min(both, ceiling) - 0.001f) bad.Add($"curve: {where}: {rate:0.###} come in a year, fewer than the {both:0.###} under Cassandra with the neighbours");

                        Rises("renown", Ties(towns, 1.4f));
                        Rises("one more town", Ties(towns.Append(Town(8)).ToList()));
                        Rises("one more town without merchants", Ties(towns.Append(Town(8, 40, trades: false)).ToList()));
                        Rises("one more town in a war", Ties(towns.Append(Town(8, war: true)).ToList()));
                        for (int i = 0; i < towns.Count; i++)
                        {
                            Reeve.TownTerms town = towns[i];
                            Rises("goodwill", With(town with { Goodwill = town.Goodwill + 10 }));
                            Rises("fame", With(town with { Fame = town.Fame + 0.1f }));
                            Rises("trade", With(town with { TradeFactor = town.TradeFactor + 0.4f }));
                            Rises("nearness", With(town with { Distance = town.Distance - 1f }));
                            Rises("a fair", With(town with { Fair = true }));
                            Rises("a pact", With(town with { Pact = true }));
                            Rises("a road", With(town with { Road = true }));
                            Rises("a trade link", With(town with { Link = true }));

                            Reeve.Ties With(Reeve.TownTerms changed)
                            {
                                var copy = new List<Reeve.TownTerms>(towns) { [i] = changed };
                                return Ties(copy);
                            }
                        }

                        float war = Rate(traders, Ties(towns.Select(s => s with { War = true }).ToList()), friends);
                        if (war < least - 0.0001f) bad.Add($"curve: {where}: a war brings it to {war:0.###}, below Cassandra's {least:0.#}");
                        // Where the neighbours alone bring as many as the best ties would, a war has nothing to take.
                        bool ground = Rate(traders, ties with { strength = 0f }, friends) < Rate(traders, ties with { strength = float.MaxValue }, friends) - 0.0001f;
                        if (war > rate || towns.Count > 0 && ground && ties.Factor(t) < 1f && war >= rate) bad.Add($"curve: {where}: a war does not lower it ({rate:0.###} -> {war:0.###})");

                        void Rises(string term, Reeve.Ties more)
                        {
                            float now = Rate(traders, more, friends);
                            if (now < rate - 0.0001f) bad.Add($"curve: {where}: {term} lowers it ({rate:0.###} -> {now:0.###})");
                        }
                    }
                }
            }

            // A war among the neighbours takes at least one caravan a year from a colony with a friend, and leaves the visitors their own part.
            foreach (string name in new[] { "one friend", "connected" })
            {
                List<Reeve.TownTerms> towns = Colonies().First(c => c.Name == name).Towns;
                Reeve.Ties peace = Ties(towns), war = Ties(towns.Select(s => s with { War = true }).ToList());
                float lost = Rate(true, peace, 0.8f) - Rate(true, war, 0.8f);
                if (lost < 1f) bad.Add($"curve: a war costs {name} only {lost:0.###} traders a year");
                Expect(bad, Reeve.NeighbourVisits(false, war), Reeve.NeighbourVisits(false, peace), $"visitors of {name} from towns at war");
            }
            // Only a war between two that both have a town in reach counts.
            War Between(int a, int b, bool ended = false) => new War { factionA = a, factionB = b, ended = ended };
            var wars = new List<War> { Between(1, 9), Between(9, 2), Between(1, 2, ended: true), Between(2, 1) };
            List<War> near = Reeve.WarsBetween(wars, new HashSet<int> { 1, 2, 3 });
            if (near.Count != 1 || near[0] != wars[3]) bad.Add($"curve: {near.Count} wars are near by, expected the last one alone");

            // One town of a faction that has no traders, while few factions are friendly: the neighbours' visits come in full on top of Cassandra's thinned ones, past the thinned ceiling of 4.8.
            var noTraders = new Reeve.Ties { towns = 1, bestScore = 0.15f, scoreSum = 0.15f, renown = 1f };
            float full = 0.6f * t.reeveCommerceVisitorsPerYear + Neighbours.PerYear(noTraders).Visitors;
            if (full <= 0.6f * t.reeveCommerceMaxVisitorsPerYear || full >= t.reeveCommerceMaxVisitorsPerYear) bad.Add($"curve: {full:0.###} visitors do not lie between the two ceilings (the setup)");
            Expect(bad, Rate(false, noTraders, 0.6f), full, "visitors of a town without traders, friends 0.6");

            // Every tie shows: a neutral village and each further step are seen in the page's one decimal.
            float before = Rate(true, default, 1f);
            foreach (Reeve.TownTerms step in new[] { Town(1), Town(1, 40), Town(1, 40, 0.3f), Town(1, 40, 0.3f, road: true), Town(1, 40, 0.3f, road: true, pact: true) })
            {
                float now = Rate(true, Ties(new List<Reeve.TownTerms> { step }), 1f);
                if (now < before + 0.1f) bad.Add($"curve: a step hardly shows ({before:0.##} -> {now:0.##} traders a year for {step})");
                before = now;
            }
            Expect(bad, Ties(Colonies().Last().Towns).Factor(t), 1f, "the ceiling is within reach");
            return bad;
        }

        /// <summary>The first step the Region page names, on made-up towns: always one when a town is in reach, and the one that pays.</summary>
        public static IEnumerable<string> FirstStep()
        {
            var bad = new List<string>();
            LivingWorldTuningDef t = Tuning.T;
            if (t == null)
            {
                bad.Add("first step: tuning def missing");
                return bad;
            }
            var none = new List<Reeve.TownTerms>();
            void Want(string what, Page_Region.StepKind kind, int faction, List<Reeve.TownTerms> towns, List<Reeve.TownTerms> cold, int guestsFrom = -1, bool roads = true,
                float friends = 0.8f, float thawed = 0.8f, float least = 0f)
            {
                var step = Page_Region.FirstStep(towns, cold, CurveRange, 1f, friends, _ => thawed, roads, s => s.FactionId == guestsFrom, t);
                if (step.Kind != kind || kind != Page_Region.StepKind.None && (step.Town.FactionId != faction || step.Gain <= least))
                    bad.Add($"first step: {what}: {step.Kind} with faction {step.Town.FactionId} for {step.Gain:0.##} visits, expected {kind} with {faction}");
            }
            Want("nobody in reach", Page_Region.StepKind.None, 0, none, none);
            Want("a neutral village", Page_Region.StepKind.Gift, 1, new List<Reeve.TownTerms> { Town(1) }, none);
            Want("the nearer of two", Page_Region.StepKind.Gift, 2, new List<Reeve.TownTerms> { Town(1, distance: 18f), Town(2, distance: 6f) }, none);
            Want("its people are here", Page_Region.StepKind.Guests, 1, new List<Reeve.TownTerms> { Town(1) }, none, guestsFrom: 1);
            Want("a village next door", Page_Region.StepKind.Road, 1, new List<Reeve.TownTerms> { Town(1, distance: 3f) }, none);
            Want("next door, roads off", Page_Region.StepKind.Gift, 1, new List<Reeve.TownTerms> { Town(1, distance: 3f) }, none, roads: false);
            Want("one gift from counting", Page_Region.StepKind.Thaw, 1, none, new List<Reeve.TownTerms> { Town(1, -8), Town(2, -60, distance: 5f) });
            Want("only enemies", Page_Region.StepKind.Thaw, 2, none, new List<Reeve.TownTerms> { Town(1, -80, distance: 5f), Town(2, -40) });
            // Nobody comes while all are enemies; with the first of them at peace Cassandra's visits are back, and its towns add theirs.
            var enemies = new List<Reeve.TownTerms> { Town(1, -80, distance: 5f), Town(2, -40) };
            Want("only enemies, and so no visits at all", Page_Region.StepKind.Thaw, 2, none, enemies, friends: 0f, thawed: 0.6f, least: 0.6f * (t.reeveCommerceTradersPerYear + t.reeveCommerceVisitorsPerYear));
            Want("no visits after a peace either", Page_Region.StepKind.None, 0, none, enemies, friends: 0f, thawed: 0f);
            // The share counted for that is the game's own, and a peace never lowers it.
            float game = Math.Max(0f, StorytellerUtility.AllyIncidentFraction(fullAlliesOnly: false));
            if (Math.Abs(Reeve.FriendsIf(null) - game) > 0.0001f) bad.Add($"first step: the share of friendly factions is {Reeve.FriendsIf(null):0.###}, the game's {game:0.###}");
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading.Where(f => !f.Hidden && !f.IsPlayer && !f.temporary))
            {
                float then = Reeve.FriendsIf(f);
                if (f.HostileTo(Faction.OfPlayer) ? then < game : Math.Abs(then - game) > 0.0001f) bad.Add($"first step: peace with {f.Name} changes the share of friendly factions from {game:0.###} to {then:0.###}");
            }
            Want("a neutral village and an enemy", Page_Region.StepKind.Gift, 1, new List<Reeve.TownTerms> { Town(1) }, new List<Reeve.TownTerms> { Town(2, -80, distance: 3f) });
            return bad;
        }

        /// <summary>The town an added visit comes from, on made-up towns, and only the ties that decided it.</summary>
        public static IEnumerable<string> BestTied()
        {
            var bad = new List<string>();
            void Want(string what, int place, Reeve.Tie why, params Reeve.TownTerms[] towns)
            {
                int got = Reeve.BestTied(towns.ToList(), CurveRange, traders: true, out Reeve.Tie reasons);
                if (got != place || reasons != why) bad.Add($"best tied: {what}: town {got} for {reasons}, expected {place} for {why}");
            }
            Want("nobody in reach", -1, Reeve.Tie.None);
            Want("friends without a tie", -1, Reeve.Tie.None, Town(1, 100, distance: 2f), Town(2, 60, 0.04f));
            Want("a far road beside a near friend", 1, Reeve.Tie.Road, Town(1, 100, distance: 2f), Town(2, distance: 16f, road: true));
            Want("a pact", 0, Reeve.Tie.Pact, Town(1, pact: true), Town(2, 100));
            Want("a good name", 1, Reeve.Tie.Name, Town(1, 100), Town(2, fame: 0.3f));
            Want("a name that changed nothing", 0, Reeve.Tie.Road, Town(1, fame: 0.1f, road: true), Town(2, distance: 11f, pact: true));
            Want("either would have been enough", 0, Reeve.Tie.Road | Reeve.Tie.Pact, Town(1, distance: 4f, pact: true, road: true), Town(2, distance: 18f, road: true));
            Want("a road to a town at war", 1, Reeve.Tie.Pact, Town(1, distance: 8f, road: true, war: true), Town(2, pact: true));
            return bad;
        }

        private static void Expect(List<string> bad, float actual, float expected, string what)
        {
            if (System.Math.Abs(actual - expected) > 0.0001f) bad.Add($"curve: {what}: expected {expected:0.###}, got {actual:0.###}");
        }

        /// <summary>The Neighbours stand-down gate's truth table (spec section 4): only the Reeve's own def, live and
        /// out of history, with a ready simulation, owns the rate; every other combination stands down.</summary>
        public static IEnumerable<string> Gate()
        {
            var bad = new List<string>();
            StorytellerDef reeve = DefDatabase<StorytellerDef>.GetNamedSilentFail("LW_Reeve");
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (reeve == null || comp == null)
            {
                bad.Add("gate: LW_Reeve def or component missing");
                return bad;
            }
            if (!Reeve.OwnsCommerce(reeve, comp, false, true)) bad.Add("gate: Reeve + live + out of history + ready must own commerce");
            if (Reeve.OwnsCommerce(StorytellerDefOf.Cassandra, comp, false, true)) bad.Add("gate: Cassandra must not own commerce");
            if (Reeve.OwnsCommerce(reeve, comp, true, true)) bad.Add("gate: history must not own commerce");
            if (Reeve.OwnsCommerce(reeve, comp, false, false)) bad.Add("gate: an unready simulation must not own commerce");
            if (Reeve.OwnsCommerce(reeve, null, false, true)) bad.Add("gate: a missing component must not own commerce");
            bool savedHistory = comp.historyDone, savedPrepared = comp.preparedForRemoval, savedFailed = comp.historyFailed;
            try
            {
                comp.historyDone = false;
                if (Reeve.OwnsCommerce(reeve, comp, false, true)) bad.Add("gate: a component without historyDone must not own commerce");
                comp.historyDone = savedHistory;
                comp.preparedForRemoval = true;
                if (Reeve.OwnsCommerce(reeve, comp, false, true)) bad.Add("gate: a prepared-for-removal component must not own commerce");
                comp.preparedForRemoval = savedPrepared;
                comp.historyFailed = true;
                if (Reeve.OwnsCommerce(reeve, comp, false, true)) bad.Add("gate: a component whose history broke off must not own commerce");
            }
            finally
            {
                comp.historyDone = savedHistory;
                comp.preparedForRemoval = savedPrepared;
                comp.historyFailed = savedFailed;
            }
            return bad;
        }

        /// <summary>The live world: under LW_Reeve the gate owns commerce and Neighbours stood down every daily check;
        /// under any other def it stands down and Neighbours was never gated.</summary>
        public static IEnumerable<string> Live()
        {
            var bad = new List<string>();
            string expected = ExpectedStoryteller();
            bool owns = Reeve.OwnsCommerce(LivingWorldComponent.Instance);
            if (expected == "LW_Reeve")
            {
                if (!owns) bad.Add("live: under LW_Reeve the gate must own commerce");
                if (Neighbours.StatGated <= 0) bad.Add($"live: under LW_Reeve Neighbours must have stood down (gated {Neighbours.StatGated} times)");
            }
            else
            {
                if (owns) bad.Add($"live: under {expected} the gate must stand down");
                if (Neighbours.StatGated != 0) bad.Add($"live: under {expected} Neighbours must never be gated (gated {Neighbours.StatGated} times)");
            }
            // One town or one faction more than it reads is too many, whoever they are; exactly as many is not.
            if (Neighbourhood.Home is { } here && LivingWorldComponent.Instance is { } world && Reeve.TryReach(world, here.Tile, float.MaxValue, out List<CompSettlementLife> all) && all.Count > 1)
            {
                int factions = all.Select(s => s.Settlement.Faction.loadID).Distinct().Count();
                if (!Reeve.TryReach(world, here.Tile, float.MaxValue, out _, all.Count, factions) || Reeve.TryReach(world, here.Tile, float.MaxValue, out _, all.Count - 1, factions)
                    || Reeve.TryReach(world, here.Tile, float.MaxValue, out _, all.Count, factions - 1))
                    bad.Add($"live: the limits on what The Reeve reads do not hold at {all.Count} towns of {factions} factions");
            }
            // A home in orbit has no ties to the towns below, whatever number its tile has (with Odyssey; Core has the surface alone).
            if (Neighbourhood.Home is { } home && LivingWorldComponent.Instance is { } comp && Find.WorldGrid.PlanetLayers.Values.FirstOrDefault(l => !l.IsRootSurface) is { } space)
            {
                var at = new PlanetTile(0, space);
                var towns = new List<Reeve.TownTerms>();
                bool read = Reeve.TryGather(comp, at, home, float.MaxValue, _ => false, towns);
                int cold = Reeve.ColdTowns(comp, at, home, float.MaxValue).Count;
                if (!read || towns.Count > 0 || cold > 0) bad.Add($"live: a home off the surface counts {towns.Count} towns and {cold} cold ones on it");
            }
            return bad;
        }

        /// <summary>The colony's daily connectedness and the gate's state, for the A/B's reachability reading.</summary>
        private static string Metrics()
        {
            Map home = Neighbourhood.Home;
            float factor = home == null || Tuning.T == null ? -1f : Reeve.TiesOfDay(home).Factor(Tuning.T);
            return $"connectedness={factor:F3} neighbours sent={Neighbours.StatSent} gated={Neighbours.StatGated}";
        }

        /// <summary>The A/B's numbers: the commerce incidents this run fired, logged for the two arms to be compared.</summary>
        public static IEnumerable<string> Summary()
        {
            var bad = new List<string>();
            (int traders, int visitors) = Patch_StoryState_ReeveCommerceObserve.Take();
            string def = Find.Storyteller?.def?.defName ?? "?";
            string expected = ExpectedStoryteller();
            if (def != expected) bad.Add($"storyteller {def}, expected {expected} (LIVINGWORLD_STORYTELLER)");
            LWLog.Message($"{Tag}commerce fires over the run: traders={traders} visitors={visitors} (storyteller={def}, gated={Neighbours.StatGated}, seed={Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") ?? "livingworld"})");
            return bad;
        }

        // ---- The save ------------------------------------------------------------------------

        private const string RunSave = "LivingWorldAutotest", CheckSave = "LW-reeve-check";
        private static readonly List<string> ReloadProblems = new List<string>();
        private static bool reloadSeen;

        /// <summary>What a save file says: the storyteller the game will read, our key (null when it is not written), and whether the file names our def anywhere but in
        /// <see cref="OtherNode"/>.</summary>
        private static (string Def, string Key, bool Named) ReadSave(string name)
        {
            string path = GenFilePaths.FilePathForSavedGame(name);
            XDocument xml = XDocument.Load(path);
            int others = xml.Descendants(OtherNode).Count(e => ((string)e).Contains(Reeve.DefName));
            return ((string)xml.Root?.Element("game")?.Element("storyteller")?.Element("def"), (string)xml.Descendants("lw_reeve").FirstOrDefault(),
                File.ReadLines(path).Count(l => l.Contains(Reeve.DefName)) > others);
        }

        /// <summary>The file of a save made under <paramref name="chosen"/>: The Reeve is Cassandra and our key, everybody else is themselves and no key.</summary>
        private static void CheckSaved(List<string> bad, string name, StorytellerDef chosen, string when)
        {
            (string def, string key, bool named) = ReadSave(name);
            bool reeve = Reeve.Is(chosen);
            string wanted = reeve ? StorytellerDefOf.Cassandra.defName : chosen.defName;
            if (def != wanted) bad.Add($"{when}: the file's storyteller is {def ?? "none"}, expected {wanted}");
            if (key != (reeve ? "True" : null)) bad.Add($"{when}: the key lw_reeve is {key ?? "not written"}, expected {(reeve ? "True" : "not written")}");
            if (named) bad.Add($"{when}: the file names {Reeve.DefName}");
        }

        private static void Save(string name) => GameDataSaveLoader.SaveGame(name);

        /// <summary>What the game's own page does with another storyteller (Page_SelectStorytellerInGame).</summary>
        internal static void Choose(StorytellerDef def)
        {
            Find.Storyteller.def = def;
            Find.Storyteller.Notify_DefChanged();
        }

        private static int CommerceComps() => Find.Storyteller.storytellerComps.Count(c => c is StorytellerComp_LW_Commerce);

        /// <summary>The halfway save and its reload, before the first tick: the file, and the storyteller the player has again, with the comps to it.</summary>
        private static void AfterReload()
        {
            reloadSeen = true;
            try
            {
                StorytellerDef expected = DefDatabase<StorytellerDef>.GetNamed(ExpectedStoryteller());
                CheckSaved(ReloadProblems, RunSave, expected, "the halfway save");
                if (Find.Storyteller.def != expected) ReloadProblems.Add($"after the reload the storyteller is {Find.Storyteller.def?.defName ?? "none"}, expected {expected.defName}");
                int comps = CommerceComps(), wanted = Reeve.Is(expected) ? 2 : 0;
                if (comps != wanted) ReloadProblems.Add($"after the reload the storyteller has {comps} commerce comps, expected {wanted}");
            }
            catch (Exception e)
            {
                ReloadProblems.Add($"after the reload: {e.GetType().Name}: {e.Message}");
            }
        }

        // ---- The rate outside the gate ---------------------------------------------------------

        /// <summary>Outside the gate each slot's rate is the one in Cassandra's def; her spacing holds at her rate, and a higher rate still fits its year.
        /// The page has both portraits, and recruitment follows the def's eight points.</summary>
        public static IEnumerable<string> CassandraRate()
        {
            var bad = new List<string>();
            StorytellerDef reeve = Reeve.Def;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Neighbourhood.Home;
            if (reeve == null || comp == null || home == null)
            {
                bad.Add("rate: LW_Reeve def, component or home map missing");
                return bad;
            }
            var slots = new Storyteller(reeve, Find.Storyteller.difficultyDef, Find.Storyteller.difficulty).storytellerComps.OfType<StorytellerComp_LW_Commerce>().ToList();
            if (slots.Count != 2) bad.Add($"rate: The Reeve has {slots.Count} commerce comps, expected 2");
            StorytellerDef before = Find.Storyteller.def;
            bool prepared = comp.preparedForRemoval;
            try
            {
                Choose(reeve);
                comp.preparedForRemoval = true;
                bool owns = Reeve.OwnsCommerce(comp);
                foreach (StorytellerComp_LW_Commerce slot in slots)
                {
                    IncidentDef incident = ((StorytellerCompProperties_LW_Commerce)slot.props).incident;
                    float hers = StorytellerDefOf.Cassandra.comps.OfType<StorytellerCompProperties_FactionInteraction>().First(c => c.incident == incident).baseIncidentsPerYear;
                    Expect(bad, slot.VisitsPerYear(home, owns, 1f), hers, $"{incident.defName} per year outside the gate (Cassandra's)");
                }
            }
            finally
            {
                comp.preparedForRemoval = prepared;
                Choose(before);
            }
            Expect(bad, Reeve.SpacingDays(6f, 5f), 6f, "spacing at Cassandra's 5 traders");
            Expect(bad, Reeve.SpacingDays(5f, 4f), 5f, "spacing at Cassandra's 4 visitors");
            Expect(bad, Reeve.SpacingDays(6f, 12f), 2.5f, "spacing at 12 traders");
            if (!reeve.listVisible || reeve.portraitLargeTex == null || reeve.portraitTinyTex == null || reeve.portraitLargeTex == BaseContent.BadTex || reeve.portraitTinyTex == BaseContent.BadTex)
                bad.Add("page: The Reeve is not on the storyteller page with both portraits");
            People(bad, reeve.populationIntentFactorFromPopCurve);
            return bad;
        }

        // ---- The dates ---------------------------------------------------------------------------

        /// <summary>
        /// A year of dates of each slot at a low rate, a high one, and both changes between two days. Cassandra's dates are in all of them as her comp has them. The added ones keep their distance
        /// to the last visit, are the same before the change as without it, and the same again from the last visit alone, which is all a save keeps. Over many years the average is the number wanted.
        /// A change in the share of friendly factions can move her dates; then the slot has them where her comp has them.
        /// </summary>
        public static IEnumerable<string> Dates()
        {
            const int years = 20, year = (int)(Reeve.CycleDays * GenDate.TicksPerDay) / Reeve.IntervalTicks, change = year * 2 / 5; // 24 days, a day boundary
            var bad = new List<string>();
            StorytellerDef before = Find.Storyteller.def;
            Map home = Neighbourhood.Home;
            if (Reeve.Def == null || home == null)
            {
                bad.Add("dates: LW_Reeve def or home map missing");
                return bad;
            }
            int tick = Find.TickManager.TicksGame;
            try
            {
                Choose(Reeve.Def);
                foreach (StorytellerComp_LW_Commerce slot in Find.Storyteller.storytellerComps.OfType<StorytellerComp_LW_Commerce>())
                    foreach (float friends in Friends)
                    {
                        var props = (StorytellerCompProperties_LW_Commerce)slot.props;
                        StorytellerCompProperties_FactionInteraction cassandra = StorytellerDefOf.Cassandra.comps.OfType<StorytellerCompProperties_FactionInteraction>().First(c => c.incident == props.incident);
                        bool traders = props.incident == IncidentDefOf.TraderCaravanArrival;
                        float hers = friends * props.baseIncidentsPerYear, most = traders ? Tuning.T.reeveCommerceMaxTradersPerYear : Tuning.T.reeveCommerceMaxVisitorsPerYear, some = hers + 1f;
                        // The first interval her dates count from; the game's clock of the settling is behind the game's own by SettleTick.
                        int first = (Find.TickManager.SettleTick + (int)(props.minDaysPassed * GenDate.TicksPerDay)) / Reeve.IntervalTicks + 1;
                        string where = $"dates: {props.incident.defName}, friends {friends:0.0}";
                        void At(int interval) => Find.TickManager.DebugSetTicksGame((first + interval) * Reeve.IntervalTicks);

                        var own = new HashSet<int>();
                        int index = Find.Storyteller.storytellerComps.IndexOf(slot), twice = 0;
                        for (int i = 0; i < years * year; i++)
                        {
                            At(i);
                            int count = slot.CassandraCount(home, friends);
                            twice += Math.Max(0, count - 1);
                            if (count > 0) own.Add(i);
                            if (i < year && count != IncidentCycleUtility.IncidentCountThisInterval(home, index, cassandra.minDaysPassed, 60f, 0f, cassandra.minSpacingDays,
                                cassandra.baseIncidentsPerYear, cassandra.baseIncidentsPerYear, friends))
                                bad.Add($"{where}: interval {i} is not as in Cassandra's comp");
                        }

                        // In the second year: the game spaces a year's first date from the last one of the year before, so there the change can move dates that were already kept.
                        foreach (float then in Friends.Where(f => f != friends))
                        {
                            int moved = 0;
                            for (int i = year; i < 2 * year; i++)
                            {
                                At(i);
                                float share = i < year + change ? friends : then;
                                int count = slot.CassandraCount(home, share);
                                if (count != IncidentCycleUtility.IncidentCountThisInterval(home, index, cassandra.minDaysPassed, 60f, 0f, cassandra.minSpacingDays,
                                    cassandra.baseIncidentsPerYear, cassandra.baseIncidentsPerYear, share))
                                    bad.Add($"{where}: interval {i} is not as in Cassandra's comp when the friends become {then:0.0}");
                                if (count > 0 != own.Contains(i)) moved++;
                            }
                            LWLog.Message($"{Tag}{where}: {moved} of Cassandra's dates come or go when the friends become {then:0.0} in the second year");
                        }

                        List<int> Run(Func<int, float> wanted, int from, int to, int? last)
                        {
                            var came = new List<int>();
                            for (int i = from; i < to; i++)
                            {
                                At(i);
                                bool added = !own.Contains(i) && slot.ExtraNow(home, wanted(i), friends, (first + last) * Reeve.IntervalTicks);
                                if (!added && !own.Contains(i)) continue;
                                if (added && i - last < Reeve.SpacingDays(props.minSpacingDays, wanted(i)) * year / Reeve.CycleDays) bad.Add($"{where}: an added visit at {i} follows the one at {last}");
                                came.Add(i);
                                last = i;
                            }
                            return came;
                        }
                        float Low(int i) => some;
                        float High(int i) => most;
                        float Rising(int i) => i < change ? some : most;
                        float Falling(int i) => i < change ? most : some;
                        List<int> low = Run(Low, 0, year, null), high = Run(High, 0, year, null), rising = Run(Rising, 0, year, null), falling = Run(Falling, 0, year, null);
                        foreach ((string name, List<int> run, List<int> start) in new[] { ("low", low, low), ("high", high, high), ("rising", rising, low), ("falling", falling, high) })
                        {
                            int missing = own.Count(i => i < year && !run.Contains(i));
                            if (missing > 0) bad.Add($"{where}, {name}: {missing} of Cassandra's visits are missing");
                            if (!run.Where(i => i < change).SequenceEqual(start.Where(i => i < change))) bad.Add($"{where}, {name}: the change moves visits before it");
                        }
                        foreach (int reload in new[] { 60, change, change + 1, year / 2, year - 60 })
                        {
                            int[] past = rising.Where(i => i < reload).ToArray();
                            if (!past.Concat(Run(Rising, reload, year, past.Length > 0 ? past[^1] : null)).SequenceEqual(rising)) bad.Add($"{where}: a reload at {reload} changes the visits");
                        }

                        foreach (float wanted in new[] { hers, some, most })
                        {
                            float came = (Run(_ => wanted, 0, years * year, null).Count + twice) / (float)years;
                            // Against what her dates really bring in these years; the added ones may stray as far as so many draws do.
                            float expected = (own.Count + twice) / (float)years + wanted - hers, stray = 0.05f * wanted + 2.5f * (float)Math.Sqrt((wanted - hers) / years);
                            LWLog.Message($"{Tag}{where}: {came:0.##} visits a year for {wanted:0.##} wanted");
                            if (Math.Abs(came - expected) > stray) bad.Add($"{where}: {came:0.##} visits a year, expected {expected:0.##}");
                        }
                    }
            }
            catch (Exception e)
            {
                bad.Add($"dates: {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                Find.TickManager.DebugSetTicksGame(tick);
                Choose(before);
            }
            return bad;
        }

        /// <summary>The ties of a day: what changes at noon counts from the next day on, or from a load on, as the count is not in the save. After a load it holds for the rest of the day
        /// as well. The change here is the setting for parties, without which nobody is sent: any world has it.</summary>
        public static IEnumerable<string> DayTies()
        {
            var bad = new List<string>();
            Map home = Neighbourhood.Home;
            if (home == null || !Neighbourhood.OnSurface(home) || LivingWorldComponent.Instance is not { indexesBuilt: true })
            {
                bad.Add("day ties: component or home map on the surface missing");
                return bad;
            }
            int tick = Find.TickManager.TicksGame, noon = (tick / GenDate.TicksPerDay + 1) * GenDate.TicksPerDay + GenDate.TicksPerDay / 2;
            bool parties = LivingWorldMod.Settings.worldParties;
            float At(int ticks, bool sent)
            {
                Find.TickManager.DebugSetTicksGame(ticks);
                LivingWorldMod.Settings.worldParties = sent;
                return Reeve.TiesOfDay(home).renown;
            }
            try
            {
                float morning = At(noon - Reeve.IntervalTicks, true), after = At(noon, false);
                if (morning <= 0f || after != morning) bad.Add($"day ties: a change at noon moves them on the same day ({morning:0.###} -> {after:0.###})");
                Reeve.ResetStatics(); // as a load does
                float loaded = At(noon + Reeve.IntervalTicks, false), evening = At(noon + 2 * Reeve.IntervalTicks, true), next = At(noon + GenDate.TicksPerDay, true);
                if (loaded != 0f || evening != 0f || next <= 0f) bad.Add($"day ties: after a load {loaded:0.###}, in the evening {evening:0.###}, the next day {next:0.###}; expected 0, 0 and more");
            }
            finally
            {
                LivingWorldMod.Settings.worldParties = parties;
                Find.TickManager.DebugSetTicksGame(tick);
                Reeve.ResetStatics();
            }
            return bad;
        }

        /// <summary>Recruitment as specs/storyteller-reeve.md section 6 has it: people and factor, in order.</summary>
        private static readonly (float People, float Factor)[] PopulationPoints =
            { (0f, 8f), (1f, 2f), (4f, 1f), (7f, 0.6f), (11f, 0.35f), (20f, 0.15f), (30f, 0f), (45f, -1f) };

        /// <summary>The curve has these points and no others: the game adds a parent's points in front of a def's own unless told not to, and then reads the parent's zero at 11 people.</summary>
        private static void People(List<string> bad, SimpleCurve people)
        {
            string got = string.Join(" ", people.Points.Select(p => $"{p.x:0.##}:{p.y:0.##}")), want = string.Join(" ", PopulationPoints.Select(p => $"{p.People:0.##}:{p.Factor:0.##}"));
            if (got != want) bad.Add($"population: the curve is {got}, expected {want}");
            foreach ((float at, float factor) in PopulationPoints)
                if (Math.Abs(people.Evaluate(at) - factor) > 0.0001f) bad.Add($"population: {people.Evaluate(at):0.###} at {at:0} people, expected {factor:0.###}");
        }

        // ---- Another storyteller and back --------------------------------------------------------

        /// <summary>
        /// The game's page, both ways. Under Phoebe: Neighbours goes past the gate, the save has her name and no key, the Region page is silent. Back under
        /// The Reeve: Neighbours stands down, the save has the key, the page explains the rate, also when the save is prepared for removal.
        /// </summary>
        public static IEnumerable<string> Switch()
        {
            var bad = new List<string>();
            StorytellerDef reeve = Reeve.Def, before = Find.Storyteller.def, phoebe = DefDatabase<StorytellerDef>.GetNamedSilentFail("Phoebe");
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (reeve == null || phoebe == null || comp == null || Neighbourhood.Home == null)
            {
                bad.Add("switch: LW_Reeve or Phoebe def, component or home map missing");
                return bad;
            }
            int gated = Neighbours.StatGated, lastVisit = comp.lastNeighbourVisitTick;
            bool prepared = comp.preparedForRemoval;
            var page = new Page_Region();
            try
            {
                comp.lastNeighbourVisitTick = Find.TickManager.TicksGame; // past the gate the check ends at once: nobody is sent and nothing rolled
                Choose(reeve);
                Neighbours.DailyCheck(comp);
                if (Neighbours.StatGated != gated + 1) bad.Add("switch: under The Reeve Neighbours did not stand down (the setup)");
                Choose(phoebe);
                Neighbours.DailyCheck(comp);
                if (Neighbours.StatGated != gated + 1 || Reeve.OwnsCommerce(comp)) bad.Add("switch: under Phoebe Neighbours still stands down");
                if (CommerceComps() != 0) bad.Add($"switch: under Phoebe {CommerceComps()} commerce comps are left");
                page.RefreshReeve(comp.chronicle, 0f);
                if (page.reeveLines.Count != 0) bad.Add($"switch: under Phoebe the Region page still says \"{page.reeveLines[0]}\"");
                Save(CheckSave);
                CheckSaved(bad, CheckSave, phoebe, "a save under Phoebe");
                Choose(reeve);
                Neighbours.DailyCheck(comp);
                if (Neighbours.StatGated != gated + 2 || !Reeve.OwnsCommerce(comp)) bad.Add("switch: back under The Reeve Neighbours does not stand down");
                if (CommerceComps() != 2) bad.Add($"switch: back under The Reeve there are {CommerceComps()} commerce comps, expected 2");
                Save(CheckSave);
                CheckSaved(bad, CheckSave, reeve, "a save back under The Reeve");
                if (Find.Storyteller.def != reeve) bad.Add($"switch: after the save the running game has {Find.Storyteller.def?.defName ?? "none"}");
                string off = "LW_Reeve_Off".Translate(StorytellerDefOf.Cassandra.LabelCap).Resolve();
                page.RefreshReeve(comp.chronicle, 10f);
                if (page.reeveLines.Count < 2 || page.reeveLines.Contains(off)) bad.Add($"switch: under The Reeve the Region page has {page.reeveLines.Count} lines ({string.Join(" / ", page.reeveLines)})");
                foreach (string line in page.reeveLines) LWLog.Message($"{Tag}Region page: {line}");
                WarLine(comp, Neighbourhood.Home, bad);
                comp.preparedForRemoval = true;
                page.RefreshReeve(comp.chronicle, 20f);
                if (page.reeveLines.Count != 1 || page.reeveLines[0] != off) bad.Add($"switch: in a prepared save the Region page says {string.Join(" / ", page.reeveLines)}");
            }
            catch (Exception e)
            {
                bad.Add($"switch: {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                comp.preparedForRemoval = prepared;
                comp.lastNeighbourVisitTick = lastVisit;
                Neighbours.StatGated = gated;
                Choose(before);
            }
            return bad;
        }

        /// <summary>The page names a war between a friendly faction and another one in reach, with both sides, and is silent on a war with somebody far away. At full goodwill, so that the war costs enough to be named.</summary>
        private static void WarLine(LivingWorldComponent comp, Map home, List<string> bad)
        {
            float range = Neighbourhood.RadiusNoStore(home.Tile, Neighbours.Range);
            var towns = new List<Reeve.TownTerms>();
            Reeve.GatherTies(comp, home, range, towns);
            Reeve.TryReach(comp, home.Tile, range, out List<CompSettlementLife> reach);
            Faction friend = towns.Where(s => s.Trades).Select(s => s.Town.Settlement.Faction).FirstOrDefault();
            Faction near = reach.Select(s => s.Settlement.Faction).FirstOrDefault(f => f != friend);
            Faction far = comp.factionStates.Select(s => s.faction).FirstOrDefault(f => f != null && !reach.Exists(s => s.Settlement.Faction == f));
            List<War> wars = comp.wars;
            FactionRelation relation = friend?.RelationWith(Faction.OfPlayer);
            int goodwill = relation?.baseGoodwill ?? 0;
            string With(Faction enemy)
            {
                comp.wars = new List<War> { new War { factionA = friend.loadID, nameA = friend.Name, factionB = enemy.loadID, nameB = enemy.Name } };
                var lines = new List<string>();
                Page_Region.ReeveLines(comp, home, Tuning.T, lines);
                return lines.Find(l => l.Contains("LW_Reeve_War_Between".Translate(friend.Name, enemy.Name).Resolve()));
            }
            try
            {
                if (relation != null) relation.baseGoodwill = 100;
                if (friend == null || near == null) LWLog.Message($"{Tag}no two factions in reach with a friendly one that trades: the page's line on a war near by is not checked");
                else if (With(near) is { } line) LWLog.Message($"{Tag}Region page: {line}");
                else bad.Add($"switch: the Region page does not name the war of {friend.Name} with {near.Name}");
                if (friend != null && far != null && With(far) is { } wrong) bad.Add($"switch: a war with {far.Name}, who has no town in reach, is on the Region page: {wrong}");
            }
            finally
            {
                comp.wars = wars;
                if (relation != null) relation.baseGoodwill = goodwill;
            }
        }

        /// <summary>
        /// The two hooks of the save, one at a time and both; only without both the player is asked to save again. Without either one the first file is right already and the guard puts the hook back; without the storyteller's finalizer the
        /// component puts The Reeve back into the running game. Without both the file names our def, so the scan of the other checks can fail.
        /// </summary>
        public static IEnumerable<string> SilentHook()
        {
            var bad = new List<string>();
            StorytellerDef reeve = Reeve.Def, before = Find.Storyteller.def;
            if (reeve == null)
            {
                bad.Add("silent hook: LW_Reeve def missing");
                return bad;
            }
            HookGuard.Hook hook = HookGuard.StorytellerSave, value = HookGuard.StorytellerValue;
            void Repairs(int ofHook, int ofValue, string when)
            {
                if (hook.repairs != ofHook || value.repairs != ofValue) bad.Add($"silent hook: {when}: {hook.repairs} and {value.repairs} repairs (want {ofHook} and {ofValue})");
            }
            try
            {
                Choose(reeve);
                int valueRepairs = value.repairs, hookRepairs = hook.repairs, notSafe = Reeve.UnsafeSaves;
                HookGuardChecks.WithHookOff(hook, () =>
                {
                    Save(CheckSave);
                    CheckSaved(bad, CheckSave, reeve, "the first save without the storyteller's hook");
                    Repairs(1, valueRepairs, "without the storyteller's hook");
                    Save(CheckSave);
                    CheckSaved(bad, CheckSave, reeve, "the save after the repair");
                    Repairs(1, valueRepairs, "with the hook back");
                    new Harmony(LivingWorldStartup.HarmonyId).Unpatch(hook.Target, hook.Finalizer);
                    Save(CheckSave);
                    CheckSaved(bad, CheckSave, reeve, "the save without our finalizer");
                    if (Find.Storyteller.def != reeve) bad.Add($"silent hook: without our finalizer the running game is left with {Find.Storyteller.def?.defName ?? "none"}");
                    Repairs(2, valueRepairs, "without our finalizer");
                    if (!hook.HasFinalizer) bad.Add("silent hook: the finalizer is not back");
                });
                HookGuardChecks.WithHookOff(value, () =>
                {
                    Save(CheckSave);
                    CheckSaved(bad, CheckSave, reeve, "the first save without the value's hook");
                    Repairs(hookRepairs, 1, "without the value's hook");
                    Save(CheckSave);
                    CheckSaved(bad, CheckSave, reeve, "the save after the repair of the value's hook");
                    Repairs(hookRepairs, 1, "with the value's hook back");
                });
                if (Reeve.UnsafeSaves != notSafe) bad.Add($"silent hook: {Reeve.UnsafeSaves - notSafe} good files with one hook silent are called unsafe");
                // A save that breaks off after the storyteller, with both hooks at work, says nothing about the next one.
                BrokenSave(bad, reeve);
                HookGuardChecks.WithHookOff(hook, () => HookGuardChecks.WithHookOff(value, () =>
                {
                    Save(CheckSave);
                    if (!ReadSave(CheckSave).Named) bad.Add($"silent hook: a save without both hooks does not name {Reeve.DefName} (the setup)");
                    if (Reeve.UnsafeSaves != notSafe + 1) bad.Add("silent hook: nobody is told that the save without both hooks names The Reeve");
                    Repairs(1, 1, "without both hooks, after a save that broke off");
                    Save(CheckSave);
                    CheckSaved(bad, CheckSave, reeve, "the save after both repairs");
                    Repairs(1, 1, "with both hooks back");
                }));
            }
            catch (Exception e)
            {
                bad.Add($"silent hook: {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                Choose(before);
            }
            return bad;
        }

        /// <summary>
        /// Other mods in the same method: one gives the storyteller its own def back after ours took it out, one throws there. The file has Cassandra and our key, the running game keeps
        /// The Reeve. A third gives our name back where the value is written, a fourth keeps it from being written: the player is told.
        /// A fifth writes a def of the same name into its own data there, which stays as it is. And the key on a load: it counts with Cassandra in the file alone, and never in a prepared save.
        /// </summary>
        public static IEnumerable<string> OtherPatches()
        {
            var bad = new List<string>();
            StorytellerDef reeve = Reeve.Def, before = Find.Storyteller.def, phoebe = DefDatabase<StorytellerDef>.GetNamedSilentFail("Phoebe");
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (reeve == null || phoebe == null || comp == null)
            {
                bad.Add("other patches: LW_Reeve or Phoebe def or component missing");
                return bad;
            }
            bool prepared = comp.preparedForRemoval, key = comp.lw_reeve;
            var other = new Harmony(LivingWorldStartup.HarmonyId + ".reevechecks");
            MethodInfo target = HookGuard.StorytellerSave.Target;
            try
            {
                Choose(reeve);
                int repairs = HookGuard.Repairs;
                other.Patch(target, prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ReeveChecks), nameof(GiveBack))) { priority = Priority.Last });
                Save(CheckSave);
                CheckSaved(bad, CheckSave, reeve, "a save with a patch that gives the def back");
                other.UnpatchAll(other.Id);
                if (Find.Storyteller.def != reeve) bad.Add($"other patches: after a patch that gives the def back the running game has {Find.Storyteller.def?.defName ?? "none"}");
                BrokenSave(bad, reeve);
                Save(CheckSave);
                CheckSaved(bad, CheckSave, reeve, "the save after one that broke off");
                var data = new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ReeveChecks), nameof(OtherData)));
                void Other(string when)
                {
                    other.Patch(target, postfix: data);
                    Save(CheckSave);
                    other.UnpatchAll(other.Id);
                    CheckSaved(bad, CheckSave, reeve, when);
                    string[] kept = XDocument.Load(GenFilePaths.FilePathForSavedGame(CheckSave)).Descendants(OtherNode).Select(e => (string)e.Element("def")).ToArray();
                    if (kept.Length != 1 || kept[0] != Reeve.DefName) bad.Add($"other patches: {when}: the other mod's data has {string.Join(", ", kept)}, expected {Reeve.DefName}");
                }
                Other("a save with another mod's def of our name");
                int notSafe = Reeve.UnsafeSaves;
                foreach (string patch in new[] { nameof(NameAgain), nameof(KeepOut) })
                {
                    other.Patch(HookGuard.StorytellerValue.Target, prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ReeveChecks), patch)) { priority = Priority.Last });
                    Save(CheckSave);
                    other.UnpatchAll(other.Id);
                    (string def, _, bool named) = ReadSave(CheckSave);
                    if (patch == nameof(NameAgain) ? !named || def != Reeve.DefName : def != null) bad.Add($"other patches: with {patch} the file's storyteller is {def ?? "none"} (the setup)");
                    if (Reeve.UnsafeSaves != ++notSafe) bad.Add($"other patches: with {patch} the save counts as safe");
                    notSafe = Reeve.UnsafeSaves;
                }
                Save(CheckSave);
                CheckSaved(bad, CheckSave, reeve, "the save after the patches at the value");
                if (Reeve.UnsafeSaves != notSafe) bad.Add("other patches: a good save counts as unsafe");
                if (HookGuard.Repairs != repairs) bad.Add($"other patches: {HookGuard.Repairs - repairs} repairs of hooks that were not silent");
                HookGuardChecks.WithHookOff(HookGuard.StorytellerSave, () => Other("a save with another mod's def of our name and without the storyteller's hook"));
                foreach ((StorytellerDef saved, bool ready, StorytellerDef wanted) in new[] { (StorytellerDefOf.Cassandra, false, reeve), (StorytellerDefOf.Cassandra, true, StorytellerDefOf.Cassandra), (phoebe, false, phoebe) })
                {
                    Choose(saved);
                    comp.lw_reeve = true;
                    comp.preparedForRemoval = ready;
                    Reeve.Notify_Loaded(comp);
                    if (Find.Storyteller.def != wanted) bad.Add($"other patches: a file with {saved.defName} and the key{(ready ? ", prepared" : "")} gives {Find.Storyteller.def?.defName ?? "none"}, expected {wanted.defName}");
                }
            }
            catch (Exception e)
            {
                bad.Add($"other patches: {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                other.UnpatchAll(other.Id);
                comp.preparedForRemoval = prepared;
                comp.lw_reeve = key;
                Choose(before);
            }
            return bad;
        }

        private static void GiveBack(Storyteller __instance)
        {
            if (Scribe.mode == LoadSaveMode.Saving && __instance.def == StorytellerDefOf.Cassandra) __instance.def = Reeve.Def;
        }

        private const string OtherNode = "lwCheckOther";

        /// <summary>Another mod's data in the storyteller's element, with a def of our name.</summary>
        private static void OtherData()
        {
            if (Scribe.mode != LoadSaveMode.Saving || !Scribe.EnterNode(OtherNode)) return;
            string name = Reeve.DefName;
            Scribe_Values.Look(ref name, "def");
            Scribe.ExitNode();
        }

        private static void NameAgain(string elementName, ref string value)
        {
            if (elementName == "def" && value == StorytellerDefOf.Cassandra.defName) value = Reeve.DefName;
        }

        private static bool KeepOut(string elementName, string value) => elementName != "def" || value != StorytellerDefOf.Cassandra.defName;

        private static void Throw() => throw new InvalidOperationException(Tag + "a save that breaks off");

        /// <summary>The game's saver on a file of our own, up to the storyteller; there another mod's patch throws. (Through the game's own save it would be an error in the log.)</summary>
        private static void BrokenSave(List<string> bad, StorytellerDef reeve)
        {
            var other = new Harmony(LivingWorldStartup.HarmonyId + ".reevechecks.throw");
            string path = GenFilePaths.FilePathForSavedGame(CheckSave + "-broken");
            bool thrown = false;
            try
            {
                other.Patch(HookGuard.StorytellerSave.Target, postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ReeveChecks), nameof(Throw))));
                Scribe.saver.InitSaving(path, "savegame");
                Find.Storyteller.ExposeData();
            }
            catch (InvalidOperationException)
            {
                thrown = true;
            }
            finally
            {
                Scribe.ForceStop();
                other.UnpatchAll(other.Id);
                File.Delete(path);
            }
            if (!thrown) bad.Add("a save that breaks off: nothing was thrown (the setup)");
            if (Find.Storyteller.def != reeve) bad.Add($"a save that breaks off leaves the running game with {Find.Storyteller.def?.defName ?? "none"}");
        }

        // ---- Plan reeveremoval: the saves for tools/removal-check.sh -------------------------------

        /// <summary>
        /// Three saves of one world, loaded without the mod by tools/removal-probe: under Cassandra (the baseline of load errors), under The Reeve and not prepared, and
        /// prepared from there. The two of The Reeve have a sidecar file, which asks the probe for Cassandra, her comps and an incident.
        /// </summary>
        private static IEnumerable<string> RemovalSaves()
        {
            var bad = new List<string>();
            try
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                comp.RebuildIndexes(seedMissing: true);
                foreach (WorldParty p in WorldParty.All.ToArray()) p.Destroy(); // none of the world's parties are in the unprepared saves
                Choose(StorytellerDefOf.Cassandra);
                Save("LW-reeve-baseline-raw");
                CheckSaved(bad, "LW-reeve-baseline-raw", StorytellerDefOf.Cassandra, "the baseline");
                Choose(Reeve.Def);
                Settlement a = Find.WorldObjects.Settlements.First(s => s.Faction != null && !s.Faction.IsPlayer);
                Settlement b = Find.WorldObjects.Settlements.First(s => s.Faction != null && !s.Faction.IsPlayer && s.Faction != a.Faction);
                const string body = "Two neighbours have gone to war.";
                var entry = comp.chronicle.Record(LWChronicleDefOf.LW_WarDeclared, body, a.Faction, b.Faction, a, silent: true);
                var war = (StandardLetter)LetterMaker.MakeLetter("War declared", body, LetterDefOf.NeutralEvent, new LookTargets(a), a.Faction);
                Find.LetterStack.ReceiveLetter(war);
                Why.LinkLetter(war, entry.id);
                string info = RemovalLetters.Create(a, b, war);
                Save("LW-reeve-raw");
                CheckSaved(bad, "LW-reeve-raw", Reeve.Def, "the save that is not prepared");
                LivingWorldMod.PrepareForRemoval();
                if (!comp.preparedForRemoval) bad.Add("reeve removal: the preparation did not set its flag");
                if (Find.Storyteller.def != StorytellerDefOf.Cassandra || CommerceComps() != 0) bad.Add($"reeve removal: after the preparation the running game has {Find.Storyteller.def?.defName ?? "none"} with {CommerceComps()} commerce comps");
                Save("LW-reeve");
                CheckSaved(bad, "LW-reeve", StorytellerDefOf.Cassandra, "the prepared save");
                Choose(Reeve.Def); // chosen again in the prepared game: the file stays one for a game without the mod, and keeps no choice
                Save("LW-reeve-again");
                CheckSaved(bad, "LW-reeve-again", StorytellerDefOf.Cassandra, "the prepared save with The Reeve chosen again");
                Choose(StorytellerDefOf.Cassandra);
                foreach (string name in new[] { "LW-reeve-raw", "LW-reeve" })
                    File.WriteAllText(Path.Combine(GenFilePaths.SavedGamesFolderPath, name + ".info"), info);
                comp.preparedForRemoval = false;
                Log.Message($"{Tag}removal saves made");
            }
            catch (Exception e)
            {
                bad.Add($"reeve removal: {e.GetType().Name}: {e.Message}");
            }
            return bad;
        }
    }

    /// <summary>Observer only (no Rand, no counterfactual rolls): counts the commerce incidents that fire through the
    /// storyteller's own notification, mirroring <c>StoryState.Notify_IncidentFired</c>'s forced/wrong-target guard.
    /// Counts nothing outside the "reeve" plan, so no other run sees a new call.</summary>
    [HarmonyPatch(typeof(StoryState), nameof(StoryState.Notify_IncidentFired))]
    public static class Patch_StoryState_ReeveCommerceObserve
    {
        private static int traders, visitors;

        public static void Postfix(StoryState __instance, FiringIncident fi)
        {
            if (!AutoTest.Active || AutoTest.Plan != "reeve" || fi?.def == null || fi.parms == null) return;
            if (fi.parms.forced || fi.parms.target != __instance.Target) return;
            if (fi.def == IncidentDefOf.TraderCaravanArrival) traders++;
            else if (fi.def == IncidentDefOf.VisitorGroup) visitors++;
        }

        internal static (int Traders, int Visitors) Take() => (traders, visitors);
    }
}