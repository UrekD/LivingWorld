using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "frontier" (specs/frontier-expeditions.md F1, test skeleton; fix round 1 for the review findings R1-R12):
    /// f01 the gate is the whole feature (off: zero draws, zero launches, outstanding records resolved, a never-enabled
    /// world writes no save key), f02 the scout launches only with a legal far-band site, f03 the report is stored and
    /// read, f04 the column launches only after a good report (and an invalid site charges nothing), f05 the site is
    /// rechecked at arrival (taken -> TurnBack, people refunded), f06 the party cap and the one-per-faction rule with
    /// decoys of other factions, f07 the save round trip of every new key (nondefault fields, exact ids, resumed
    /// behaviour), f08 the setting turning off resolves outstanding expeditions through the existing settler paths
    /// (turn back, no report, no founding), f09 the site search is deterministic (no RNG), f10 history generation is
    /// untouched (D1) and the RNG probe really observes draws, f11 a registered scout on an empty site reports good,
    /// f12 a registered column settles on its empty site (a real ColumnOut record), f13 the peaceful-ceiling and
    /// npc-cap launch boundaries, f14 the frontier pass runs every eligible faction in loadID order independent of
    /// the saved list order, f15 removal preparation settles the frontier obligations and clears every report,
    /// f16 a party acts only on its own verified record (off-site scout, foreign-faction column), f17 an OFF world
    /// drops its rows even while expansion is off (N2), f18 the shortlist spans the whole 30-80 band and far
    /// candidates stay choosable (N5). f19 live eligibility and protected ruins, f20 waiting reports and traffic,
    /// f21 lost columns. The weak-tie tag (F2), breakaway reads (F2)
    /// and refugee pushes (F5) are later slices and are not tested here.
    /// Every case builds its own fixture from the world, snapshots every value before it changes one, gives all of it
    /// back, or SKIPs loudly with the reason.
    /// </summary>
    internal static class FrontierChecks
    {
        private const string T = "[LivingWorld:test] frontier ";
        private const int Expected = 21;
        private static readonly List<string> problems = new List<string>();
        private static readonly List<string> skipNotes = new List<string>();
        private static int cases;
        private static int f07Assertions;
        private static bool ran;

        // f07's seeded state, given back after the harness reload.
        private static FrontierExpedition reloadRecord;
        private static int reloadPartyId = -1;
        private static X reloadX;
        private static bool reloadSavedSetting;
        private static bool reloadSavedForce;

        private sealed class Skip : Exception
        {
            internal Skip(string why) : base(why) { }
        }

        internal static void Register()
        {
            if (AutoTest.Plan != "frontier") return;
            AutoTest.OnBegin.Add(Run);
            AutoTest.BeforeSave.Add(SeedForReload);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Finish);
        }

        private static void Expect(string id, bool ok, string message)
        {
            if (!ok) problems.Add($"{id}: {message}");
        }

        private static int Now => Find.TickManager.TicksGame;

        private static void SkipNote(string line)
        {
            skipNotes.Add(line.Replace(T, ""));
            Log.Message(line);
        }

        // ---- the fixture -----------------------------------------------------------------------------------------

        private sealed class X
        {
            internal LivingWorldComponent comp;
            internal FactionState fs;
            internal CompSettlementLife sender;
            internal PlanetTile senderTile = PlanetTile.Invalid;
            internal PlanetTile site = PlanetTile.Invalid;
            internal readonly List<WorldParty> parties = new List<WorldParty>();
            internal readonly List<FrontierExpedition> records = new List<FrontierExpedition>();
            internal float savedTreasury;
            internal float savedSenderPop;
        }

        /// <summary>RimWorld 1.7 declares Rand.iterations as uint: read it as such and fail loudly when it is absent
        /// (a probe that silently reads -1 compares -1 with -1 and proves nothing).</summary>
        private static readonly FieldInfo randIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);

        private static long Iterations
        {
            get
            {
                if (randIterations == null) throw new Skip("the RNG probe is unavailable: Rand.iterations was not found");
                object value = randIterations.GetValue(null);
                if (value is uint n) return n;
                if (value is int i) return i; // an older engine revision
                throw new Skip($"the RNG probe is unavailable: Rand.iterations read as {value?.GetType().Name}");
            }
        }

        /// <summary>Serialize the component through the game's own saver into a scratch file and read the XML back.</summary>
        private static string SaveXml(LivingWorldComponent comp)
        {
            string dir = GenFilePaths.ConfigFolderPath;
            string path = System.IO.Path.Combine(dir, $"lw-frontier-xml-{Guid.NewGuid():N}.xml");
            var saver = new ScribeSaver();
            ScribeSaver oldSaver = Scribe.saver;
            LoadSaveMode oldMode = Scribe.mode;
            try
            {
                Scribe.saver = saver;
                saver.InitSaving(path, "LivingWorld");
                Scribe.mode = LoadSaveMode.Saving;
                comp.ExposeData();
                saver.FinalizeSaving();
                return System.IO.File.ReadAllText(path);
            }
            finally
            {
                Scribe.saver = oldSaver;
                Scribe.mode = oldMode;
                try { System.IO.File.Delete(path); } catch (System.Exception) { }
            }
        }

        /// <summary>
        /// A simulated faction with the sender town the attempt would really use (Expansion.Sender, not "the largest
        /// town": a Migrants faction sends from the farthest qualified town). The fixture changes NO town number and
        /// no treasury (R10): a faction whose sender is not qualified as it stands is passed over, so the shared
        /// save/load snapshot never sees a fixture edit. The first whose search finds a far-band site: a sender whose
        /// island ends within 30 tiles has none. Only cases that can run without a site may fall back to that sender.
        /// </summary>
        private static X Fixture(IEnumerable<X> senders, bool needSite)
        {
            X first = null;
            foreach (X x in senders)
            {
                if (x.site.Valid) return x;
                first ??= x;
            }
            return needSite ? null : first;
        }

        private static IEnumerable<X> Fixtures(LivingWorldComponent comp)
        {
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f?.def == null || f.defeated || comp.FactionById(fs.factionId) != f || fs.settlements.Count == 0 || Tributaries.IsClient(f)) continue;
                if (fs.settlements.Count >= Expansion.Cap(comp, fs)) continue;
                if (PartyBudget.CountOf(LWPartyDefOf.LW_Settlers, f) > 0) continue;
                if (fs.treasury < 600f) continue; // a scout needs the natural budget
                CompSettlementLife sender = Expansion.Sender(fs, fs.splitDisposition);
                if (sender == null) continue;
                var x = new X { comp = comp, fs = fs, sender = sender, senderTile = sender.Settlement.Tile, savedTreasury = fs.treasury, savedSenderPop = sender.population };
                Frontier.TryFindFrontierSite(fs, x.senderTile, out PlanetTile site);
                if (site.Valid) x.site = site;
                yield return x;
            }
        }

        private static X MakeFixture(string caseId)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) throw new Skip("no LivingWorldComponent");
            bool needSite = caseId is "f02" or "f09" or "f14" or "f18";
            X x = Fixture(Fixtures(comp), needSite);
            if (x == null) throw new Skip(needSite ? "no qualified sender has a legal site 30-80 tiles away" : "no simulated faction with a qualified sender town");
            return x;
        }

        private static void GiveBack(X x)
        {
            if (x == null) return;
            foreach (WorldParty p in x.parties)
                if (p != null && !p.Destroyed) p.Disband();
            if (x.comp?.lw_frontierExpeditions != null)
                foreach (FrontierExpedition r in x.records)
                    x.comp.lw_frontierExpeditions.Remove(r);
            if (x.fs != null) x.fs.treasury = x.savedTreasury;
            if (x.sender != null && x.sender.initialized) x.sender.population = x.savedSenderPop;
        }

        private static FrontierExpedition AddRecord(X x, FrontierStatus status, WorldParty party, PlanetTile site, int reportTicks = -1)
        {
            var r = new FrontierExpedition
            {
                factionId = x.fs.faction.loadID,
                senderTownId = x.sender.Settlement.ID,
                partyId = party?.ID ?? -1,
                site = site.Valid ? site : x.site,
                reportTicks = reportTicks,
                status = (byte)status,
            };
            (x.comp.lw_frontierExpeditions ??= new List<FrontierExpedition>()).Add(r);
            x.records.Add(r);
            return r;
        }

        private static WorldParty LaunchDecoy(X x, byte mission, PlanetTile dest)
        {
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Settlers, x.fs.faction, x.sender.Settlement, null, dest);
            p.mission = mission;
            if (x.parties.Count < 40) x.parties.Add(p);
            return p;
        }

        private static bool HasSurfaceTown(FactionState fs)
        {
            foreach (CompSettlementLife s in fs.settlements)
                if (s != null && !s.Settlement.Destroyed && Rebellion.OwnedTown(s, fs.faction) && Territory.LayerOf(s.Settlement.Tile) == Find.WorldGrid.Surface)
                    return true;
            return false;
        }

        /// <summary>A decoy of another faction (so the candidate faction's own CountOf rule cannot mask a cap check).</summary>
        private static WorldParty LaunchForeignDecoy(FactionState other, PlanetTile dest)
        {
            CompSettlementLife town = other.settlements.FirstOrDefault(s => Rebellion.OwnedTown(s, other.faction) && Territory.LayerOf(s.Settlement.Tile) == Find.WorldGrid.Surface);
            if (town == null) return null;
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Settlers, other.faction, town.Settlement, null, dest);
            return p;
        }

        // ---- the run ---------------------------------------------------------------------------------------------

        private static void Run()
        {
            ran = true;
            bool savedSetting = LivingWorldComponent.Instance.frontierEnabled;
            Expect("f00", FrontierYears.Percentile95(Enumerable.Range(1, 60).Reverse().Select(i => (double)i).ToList()) == 57,
                "yearly census did not take the nearest-rank p95");
            var island = new X();
            var mainland = new X { site = Neighbourhood.Home.Tile };
            Expect("f00", Fixture(new[] { island, mainland }, needSite: true) == mainland, "a sender without land hid a usable one");
            Expect("f00", Fixture(new[] { island }, needSite: true) == null, "a case requiring a site accepted a sender without land");
            Expect("f01", savedSetting == LivingWorldMod.Stored.frontierExpeditions, "new world ignored the menu setting");
            bool savedForce = Frontier.ForceAttempt;
            var held = new List<X>();
            try
            {
                Case("f01", Case01GateOff, held);
                Case("f02", Case02ScoutLaunch, held);
                Case("f03", Case03ReportStoredRead, held);
                Case("f04", Case04ColumnAfterGoodReport, held);
                Case("f05", Case05ArrivalRecheck, held);
                Case("f06", Case06Caps, held);
                Case("f08", Case08SettingOffSettles, held);
                Case("f09", Case09SearchDeterminism, held);
                Case("f10", Case10HistorySkipped, held);
                Case("f11", Case11RegisteredScoutReportsGood, held);
                Case("f12", Case12RegisteredColumnSettles, held);
                Case("f13", Case13LaunchBoundaries, held);
                Case("f14", Case14OrderedDailyPass, held);
                Case("f15", Case15RemovalSettles, held);
                Case("f16", Case16ArrivalIdentity, held);
                Case("f17", Case17OffRowsDieWithExpansionOff, held);
                Case("f18", Case18ShortlistSpansBand, held);
                Case("f19", Case19SiteChanges, held);
                Case("f20", Case20WaitingReport, held);
                Case("f21", Case21ColumnLoss, held);
            }
            finally
            {
                foreach (X x in held) GiveBack(x);
                LivingWorldComponent.Instance.frontierEnabled = savedSetting;
                Frontier.ForceAttempt = savedForce;
            }
        }

        /// <summary>Each case's own label comes from its own errors: a null return with accumulated problems is a FAIL,
        /// never a PASS.</summary>
        private static void Case(string id, Func<X, string> body, List<X> held)
        {
            cases++;
            int problemsBefore = problems.Count;
            X x = null;
            try
            {
                x = MakeFixture(id);
                held.Add(x);
                LivingWorldComponent.Instance.frontierEnabled = true;
                Frontier.ForceAttempt = true;
                string skip = body(x);
                if (skip != null) SkipNote($"{T}{id}: SKIP {skip}");
                else if (problems.Count > problemsBefore) Log.Message($"{T}{id}: FAIL (assertions)");
                else Log.Message($"{T}{id}: PASS");
            }
            catch (Skip s)
            {
                SkipNote($"{T}{id}: SKIP {s.Message}");
                if (x != null && !held.Contains(x)) held.Add(x);
            }
            catch (Exception e)
            {
                problems.Add($"{id}: FAIL {e.GetBaseException().Message}");
                Log.Message($"{T}{id}: FAIL {e.GetBaseException().Message}");
                if (x != null && !held.Contains(x)) held.Add(x);
            }
            finally
            {
                if (x != null) { GiveBack(x); held.Remove(x); }
            }
        }

        // ---- f01: the gate is the whole feature --------------------------------------------------------------------

        private static string Case01GateOff(X x)
        {
            LivingWorldComponent.Instance.frontierEnabled = false;
            // A world that never enabled F1 allocates nothing and writes no key (R1): the list is absent, and the
            // component's XML carries no frontier element.
            Expect("f01", x.comp.lw_frontierExpeditions == null, $"a never-enabled world allocated the expedition list ({x.comp.lw_frontierExpeditions?.Count} records)");
            long iterBefore = Iterations;
            int partiesBefore = CountFrontier();
            Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
            Expect("f01", Iterations == iterBefore, $"the setting off drew RNG ({Iterations} vs {iterBefore})");
            Expect("f01", CountFrontier() == partiesBefore, "the setting off launched a party");
            string pristine = SaveXml(x.comp);
            Expect("f01", !pristine.Contains("lw_frontierExpeditions"), "a never-enabled world wrote the expedition key into the save XML");
            // Off mid-flight: an outstanding record is resolved (removed), not kept for a later re-enable (R2).
            int recordsBefore = x.comp.lw_frontierExpeditions?.Count ?? 0;
            AddRecord(x, FrontierStatus.ReportedGood, null, FarTile(x.senderTile), Now);
            Frontier.StepColumns(x.comp);
            Expect("f01", (x.comp.lw_frontierExpeditions?.Count ?? 0) == recordsBefore, "StepColumns kept a record while the setting was off");
            // With the setting on and a record present, the key is written (the additive path still works).
            LivingWorldComponent.Instance.frontierEnabled = true;
            AddRecord(x, FrontierStatus.ReportedGood, null, FarTile(x.senderTile), Now);
            string withRecord = SaveXml(x.comp);
            Expect("f01", withRecord.Contains("lw_frontierExpeditions"), "an enabled world with a record wrote no expedition key");
            // M1: the live OFF transition resolves outstanding expeditions immediately — an immediate save
            // after the switch-off carries no key, re-enabling before any daily step cannot revive the pre-OFF
            // report, and the cleanup never depends on the economy switch.
            bool savedEconomy = LivingWorldMod.Stored.simulateEconomy;
            try
            {
                AddRecord(x, FrontierStatus.ReportedGood, null, FarTile(x.senderTile), Now);
                LivingWorldComponent.Instance.frontierEnabled = false;
                Frontier.Notify_SettingChanged(x.comp); // the settings-dialog transition hook
                Expect("f01", x.comp.lw_frontierExpeditions == null, $"the OFF transition left the list non-null ({x.comp.lw_frontierExpeditions?.Count} rows)");
                string offImmediate = SaveXml(x.comp);
                Expect("f01", !offImmediate.Contains("lw_frontierExpeditions"), "an immediate save after OFF wrote the expedition key");
                LivingWorldComponent.Instance.frontierEnabled = true;
                int partiesM1 = CountFrontier();
                Frontier.StepColumns(x.comp);
                Expect("f01", CountFrontier() == partiesM1, "re-enabling revived a pre-OFF row");
                // The save guard: a save made while the setting is off never carries the key, even with rows outstanding.
                LivingWorldComponent.Instance.frontierEnabled = false;
                var guarded = AddRecord(x, FrontierStatus.ReportedGood, null, FarTile(x.senderTile), Now);
                string offGuarded = SaveXml(x.comp);
                Expect("f01", !offGuarded.Contains("lw_frontierExpeditions"), "a save while OFF wrote the expedition key despite the guard");
                // The OFF transition resolves regardless of the economy switch.
                LivingWorldMod.Stored.simulateEconomy = false;
                Frontier.Notify_SettingChanged(x.comp);
                Expect("f01", x.comp.lw_frontierExpeditions == null || !x.comp.lw_frontierExpeditions.Contains(guarded),
                    "the OFF transition with the economy off kept the row");
            }
            finally
            {
                LivingWorldMod.Stored.simulateEconomy = savedEconomy;
                LivingWorldComponent.Instance.frontierEnabled = false;
            }
            return null;
        }

        // ---- f02: the scout launches only with a legal far-band site -------------------------------------------------

        private static string Case02ScoutLaunch(X x)
        {
            int recordsBefore = x.comp.lw_frontierExpeditions?.Count ?? 0;
            Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
            FrontierExpedition r = x.comp.lw_frontierExpeditions?.LastOrDefault(rec => rec.factionId == x.fs.faction.loadID && rec.partyId >= 0);
            Expect("f02", r != null, "no expedition record after a forced attempt");
            if (r == null) return null;
            x.records.Add(r);
            WorldParty p = LivingWorldComponent.WorldObjectById(r.partyId) as WorldParty;
            Expect("f02", p != null && !p.Destroyed, "no scout party after the attempt");
            if (p == null) return null;
            x.parties.Add(p);
            Expect("f02", p.kind == LWPartyDefOf.LW_Settlers, $"the scout is a {p.kind?.defName}, not settlers");
            Expect("f02", p.mission == Frontier.ScoutMission, $"the scout mission byte is {p.mission}");
            Expect("f02", Mathf.Approximately(p.population, Frontier.ScoutPopulation) && Mathf.Approximately(p.strength, Frontier.ScoutPopulation),
                $"the scout carries {p.population} people / {p.strength} strength");
            Expect("f02", p.Label == "LW_FrontierScouts".Translate().Resolve() && !p.PublicGoal, "scout label missing or private goal exposed");
            Expect("f02", p.Origin == x.sender.Settlement, "the scout did not launch from the sender town");
            float d = Find.WorldGrid.ApproxDistanceInTiles(x.senderTile, p.destinationTile);
            Expect("f02", d >= Frontier.MinTiles && d <= Frontier.MaxTiles, $"the site is {d:F1} tiles out, outside {Frontier.MinTiles}-{Frontier.MaxTiles}");
            Expect("f02", Territory.CanFound(x.fs.faction, p.destinationTile), "the site is not legal for the faction");
            Expect("f02", r.status == (byte)FrontierStatus.ScoutOut && r.senderTownId == x.sender.Settlement.ID, $"the record is {r.Status} from {r.senderTownId}");
            Expect("f02", (x.comp.lw_frontierExpeditions?.Count ?? 0) == recordsBefore + 1, "the attempt wrote more than one record");
            // One per faction: the scout is out, a second attempt finds no room.
            Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
            Expect("f02", (x.comp.lw_frontierExpeditions?.Count ?? 0) == recordsBefore + 1, "a second attempt launched while the scout was out");
            return null;
        }

        // ---- f03: the report is stored and read ----------------------------------------------------------------------

        private static string Case03ReportStoredRead(X x)
        {
            Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
            FrontierExpedition r = x.comp.lw_frontierExpeditions?.LastOrDefault(rec => rec.factionId == x.fs.faction.loadID && rec.partyId >= 0);
            if (r == null) { problems.Add("f03: no scout record to read"); return null; }
            x.records.Add(r);
            WorldParty p = LivingWorldComponent.WorldObjectById(r.partyId) as WorldParty;
            if (p == null) { problems.Add("f03: no scout party to arrive"); return null; }
            x.parties.Add(p);

            // A legal site reports good; the party turns back and its people come home.
            p.Tile = r.site;
            bool done = p.kind.Worker.ArrivedAtDestination(p);
            Expect("f03", !done, "the scout was removed at the site instead of turning back");
            Expect("f03", r.status == (byte)FrontierStatus.ReportedGood, $"a legal site reported {r.Status}");
            Expect("f03", r.reportTicks == Now, $"reportTicks={r.reportTicks}, now={Now}");
            Expect("f03", p.phase == PartyPhase.Returning, $"the scout did not turn back (phase {p.phase})");
            float popBefore = x.sender.population;
            p.kind.Worker.ArrivedHome(p);
            Expect("f03", Mathf.Approximately(x.sender.population, popBefore + Frontier.ScoutPopulation), "the scout's people did not come home");
            Expect("f03", x.comp.lw_frontierExpeditions.Contains(r), "a good report did not survive the scout going home");

            // A taken site reports bad, and the record ends with the scout.
            PlanetTile taken = TakenTile(x);
            if (taken.Valid)
            {
                var r2 = AddRecord(x, FrontierStatus.ScoutOut, null, taken);
                WorldParty p2 = LaunchDecoy(x, Frontier.ScoutMission, taken);
                r2.partyId = p2.ID;
                p2.Tile = taken;
                p2.kind.Worker.ArrivedAtDestination(p2);
                Expect("f03", r2.status == (byte)FrontierStatus.ReportedBad, $"a taken site reported {r2.Status}");
                p2.kind.Worker.ArrivedHome(p2);
                Expect("f03", !x.comp.lw_frontierExpeditions.Contains(r2), "a bad report outlived the scout");
            }
            else SkipNote($"{T}f03: SKIP the taken-site branch (no occupied tile found)");
            return null;
        }

        // ---- f04: the column launches only after a good report --------------------------------------------------------

        private static string Case04ColumnAfterGoodReport(X x)
        {
            float treasuryBase = x.fs.treasury;
            // Good report, no other settler party: the column follows the ordinary settler mechanics.
            if (!x.site.Valid) SkipNote($"{T}f04: SKIP the launch part (no legal 30-80 site)");
            else
            {
                var good = AddRecord(x, FrontierStatus.ReportedGood, null, x.site, Now);
                float popBefore = x.sender.population;
                Frontier.StepColumns(x.comp);
                FrontierExpedition col = x.comp.lw_frontierExpeditions?.FirstOrDefault(rec => rec.factionId == x.fs.faction.loadID && rec.Status == FrontierStatus.ColumnOut);
                Expect("f04", col != null, "no column after a good report");
                if (col != null)
                {
                    WorldParty p = LivingWorldComponent.WorldObjectById(col.partyId) as WorldParty;
                    Expect("f04", p != null && p.mission == Frontier.ColumnMission, "the column is not a frontier mission party");
                    Expect("f04", p != null && col.deadlineTicks == Now + 2 * p.TicksToArrive() + 10 * GenDate.TicksPerDay, "wrong column deadline");
                    float want = Mathf.Max(Tuning.T.minPopulation, popBefore * 0.12f);
                    Expect("f04", p != null && Mathf.Approximately(p.population, want), $"the column carries {p?.population}, expected {want}");
                    Expect("f04", Mathf.Approximately(x.fs.treasury, treasuryBase - 500f), $"the treasury moved to {x.fs.treasury}, expected {treasuryBase - 500f}");
                    Expect("f04", Mathf.Approximately(x.sender.population, popBefore - want), "the sender was not debited the column's people");
                    if (p != null) x.parties.Add(p);
                }
                // The negative cases start from a clean slate: the launched column is disbanded and the treasury restored,
                // so a live settler party of the faction cannot mask what the negative case is testing (R8).
                foreach (WorldParty p in x.parties.ToList())
                    if (p != null && !p.Destroyed) { p.Disband(); x.parties.Remove(p); }
                x.fs.treasury = treasuryBase;
                x.comp.lw_frontierExpeditions.Remove(good);
                x.records.Remove(good);
            }

            // A bad report launches nothing.
            var bad = AddRecord(x, FrontierStatus.ReportedBad, null, x.site.Valid ? x.site : FarTile(x.senderTile), Now);
            int before = CountFrontier();
            Frontier.StepColumns(x.comp);
            Expect("f04", CountFrontier() == before, "a bad report launched a column");
            x.comp.lw_frontierExpeditions.Remove(bad);
            x.records.Remove(bad);

            // A faction with any live settler party launches no column (the existing CountOf rule extends to frontier missions).
            var good2 = AddRecord(x, FrontierStatus.ReportedGood, null, x.site.Valid ? x.site : FarTile(x.senderTile), Now);
            WorldParty decoy = LaunchDecoy(x, 0, FarTile(x.senderTile));
            before = CountFrontier();
            Frontier.StepColumns(x.comp);
            Expect("f04", CountFrontier() == before, "a faction with a live settler party launched a column");
            Expect("f04", x.comp.lw_frontierExpeditions.Contains(good2), "the blocked column's record vanished");
            // N3: the decoy and its record go before the invalid-record step, or the live settler party masks
            // the guard (the same masking pattern as R8).
            decoy.Disband();
            x.parties.Remove(decoy);
            x.comp.lw_frontierExpeditions.Remove(good2);
            x.records.Remove(good2);

            // A good record whose site did not survive the save (invalid) must not charge or launch (R4).
            float treasuryNow = x.fs.treasury;
            float popNow = x.sender.population;
            var invalid = new FrontierExpedition
            {
                factionId = x.fs.faction.loadID,
                senderTownId = x.sender.Settlement.ID,
                partyId = -1,
                site = PlanetTile.Invalid,
                reportTicks = Now,
                status = (byte)FrontierStatus.ReportedGood,
            };
            (x.comp.lw_frontierExpeditions ??= new List<FrontierExpedition>()).Add(invalid);
            x.records.Add(invalid);
            before = CountFrontier();
            Frontier.StepColumns(x.comp);
            Expect("f04", CountFrontier() == before, "an invalid-site record launched a column");
            Expect("f04", Mathf.Approximately(x.fs.treasury, treasuryNow), $"an invalid-site record charged {treasuryNow - x.fs.treasury} silver");
            Expect("f04", Mathf.Approximately(x.sender.population, popNow), "an invalid-site record debited people");

            // N1/D7: a good report whose site closed after the report (another town landed on it) must not
            // charge or launch: the site is rechecked at launch, not just at report time.
            PlanetTile occupiedSite = EmptyBandSite(x);
            FactionState blockerFs = x.comp.factionStates.FirstOrDefault(o => o != x.fs && o.faction != null && !o.faction.defeated && x.comp.FactionById(o.factionId) == o.faction && HasSurfaceTown(o));
            if (!occupiedSite.Valid || blockerFs == null) SkipNote($"{T}f04: SKIP the occupied-site branch (no empty legal site{(blockerFs == null ? " or no other faction" : "")})");
            else
            {
                int lastEntry = x.comp.chronicle.entries.Count == 0 ? 0 : x.comp.chronicle.entries[x.comp.chronicle.entries.Count - 1].id;
                var occupied = AddRecord(x, FrontierStatus.ReportedGood, null, occupiedSite, Now);
                Settlement blocker = SettlementOps.Found(blockerFs.faction, occupiedSite, 1f);
                Expect("f04", blocker != null && !blocker.Destroyed, "could not place the blocking town on the report's site");
                if (blocker != null)
                {
                    float tre = x.fs.treasury;
                    float pop = x.sender.population;
                    int before2 = CountFrontier();
                    Frontier.StepColumns(x.comp);
                    FrontierExpedition launched = x.comp.lw_frontierExpeditions?.FirstOrDefault(rec => rec == occupied && rec.Status == FrontierStatus.ColumnOut);
                    Expect("f04", launched == null, "an occupied-site record launched a column");
                    if (launched != null)
                    {
                        WorldParty lp = LivingWorldComponent.WorldObjectById(launched.partyId) as WorldParty;
                        if (lp != null && !lp.Destroyed) x.parties.Add(lp);
                    }
                    Expect("f04", Mathf.Approximately(x.fs.treasury, tre), $"an occupied-site record charged {tre - x.fs.treasury} silver");
                    Expect("f04", Mathf.Approximately(x.sender.population, pop), "an occupied-site record debited people");
                    Expect("f04", !x.comp.lw_frontierExpeditions.Contains(occupied), "the occupied-site record outlived the blocked launch");
                    blocker.Destroy();
                    x.comp.chronicle.entries.RemoveAll(e => e.id > lastEntry);
                }
            }
            return null;
        }

        // ---- f05: the site is rechecked at arrival ---------------------------------------------------------------------

        private static string Case05ArrivalRecheck(X x)
        {
            PlanetTile taken = TakenTile(x);
            if (!taken.Valid) throw new Skip("no occupied tile to recheck against");
            int rejectedBefore = Expansion.StatSettleRejected;
            var r = AddRecord(x, FrontierStatus.ColumnOut, null, taken, Now);
            WorldParty p = LaunchDecoy(x, Frontier.ColumnMission, taken);
            // The decoy carries real people (a zero-population decoy would refund zero and prove nothing, R8).
            p.population = 5f;
            p.strength = 5f;
            r.partyId = p.ID;
            Settlement before = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Tile == taken && s.Faction == x.fs.faction && !s.Destroyed);
            Expect("f05", before == null, "the fixture tile already holds a town of the sender faction");
            p.Tile = taken;
            bool done = p.kind.Worker.ArrivedAtDestination(p);
            Expect("f05", !done, "the column settled on a taken site");
            Expect("f05", p.phase == PartyPhase.Returning, $"the column did not turn back (phase {p.phase})");
            Expect("f05", Expansion.StatSettleRejected == rejectedBefore + 1, "Settle did not reject the taken site");
            Expect("f05", Find.WorldObjects.Settlements.All(s => s.Tile != taken || s.Faction != x.fs.faction || s.Destroyed), "a town appeared on the taken site");
            float popBefore = x.sender.population;
            p.kind.Worker.ArrivedHome(p);
            Expect("f05", Mathf.Approximately(x.sender.population, popBefore + 5f), $"the turned-back column refunded {x.sender.population - popBefore}, expected 5");
            Expect("f05", !x.comp.lw_frontierExpeditions.Contains(r), "the column's record outlived its turn back");
            return null;
        }

        // ---- f06: the party cap and the one-per-faction rule -----------------------------------------------------------

        private static string Case06Caps(X x)
        {
            // Decoys of OTHER factions (R8): the candidate faction keeps CountOf == 0 throughout, so only the worldwide
            // cap can block the candidate — deleting the cap check fails this case.
            PlanetTile dest = FarTile(x.senderTile);
            var foreign = new List<WorldParty>();
            var others = new List<FactionState>();
            try
            {
                foreach (FactionState fs in x.comp.factionStates)
                {
                    Faction f = fs.faction;
                    if (f == null || f == x.fs.faction || f.defeated || x.comp.FactionById(fs.factionId) != f) continue;
                    if (!HasSurfaceTown(fs)) continue;
                    if (others.Count >= Frontier.MaxParties + 1) break;
                    others.Add(fs);
                }
                if (others.Count < Frontier.MaxParties - 1) throw new Skip($"only {others.Count} other factions with a surface town (need {Frontier.MaxParties - 1})");
                int made = 0;
                foreach (FactionState other in others)
                {
                    if (CountFrontier() >= Frontier.MaxParties - 1) break;
                    WorldParty p = LaunchForeignDecoy(other, dest);
                    if (p == null) continue;
                    p.mission = made % 2 == 0 ? Frontier.ScoutMission : Frontier.ColumnMission;
                    foreign.Add(p);
                    made++;
                }
                Expect("f06", foreign.Count >= Frontier.MaxParties - 1, $"only {foreign.Count} foreign decoys could launch (need {Frontier.MaxParties - 1})");
                if (foreign.Count < Frontier.MaxParties - 1) return null;
                // With MaxParties-1 frontier parties out (none of the candidate faction's), the candidate still launches.
                Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
                FrontierExpedition r = x.comp.lw_frontierExpeditions?.LastOrDefault(rec => rec.factionId == x.fs.faction.loadID && rec.partyId >= 0 && rec.Status == FrontierStatus.ScoutOut);
                Expect("f06", r != null, "the cap blocked the candidate below MaxParties");
                WorldParty scout = LivingWorldComponent.WorldObjectById(r?.partyId ?? -1) as WorldParty;
                Expect("f06", scout != null && !scout.Destroyed, "no candidate scout party below the cap");
                if (r != null) { x.comp.lw_frontierExpeditions.Remove(r); x.records.Remove(r); }
                if (scout != null && !scout.Destroyed) scout.Disband();
                // One more foreign party fills the cap: both the scout and the column paths must refuse now.
                WorldParty last = LaunchForeignDecoy(others[^1], dest);
                if (last != null) { last.mission = Frontier.ColumnMission; foreign.Add(last); }
                Expect("f06", CountFrontier() >= Frontier.MaxParties, $"only {CountFrontier()} frontier parties at the cap");
                int before = CountFrontier();
                Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
                Expect("f06", CountFrontier() == before, "the cap let a scout through");
                var good = AddRecord(x, FrontierStatus.ReportedGood, null, x.site.Valid ? x.site : dest, Now);
                Frontier.StepColumns(x.comp);
                Expect("f06", CountFrontier() == before, "the cap let a column through");
                Expect("f06", x.comp.lw_frontierExpeditions.Contains(good), "the capped column's record vanished");
            }
            finally
            {
                foreach (WorldParty p in foreign)
                    if (p != null && !p.Destroyed) p.Disband();
            }
            return null;
        }

        // ---- f07: the save round trip of every new key (seeded here, asserted after the harness reload) ----------------

        private static void SeedForReload()
        {
            if (!ran) return;
            cases++;
            reloadSavedSetting = LivingWorldComponent.Instance.frontierEnabled;
            reloadSavedForce = Frontier.ForceAttempt;
            try
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                X t = Fixture(Fixtures(comp), needSite: false);
                if (t == null) { RestoreSeedSettings(); SkipNote($"{T}f07: SKIP the save round trip (no fixture at save time)"); return; }
                reloadX = t;
                // The setting stays ON through the save and the reload: an OFF world resolves outstanding expeditions
                // on load (R2), which would erase exactly the key this case must prove survives (R9).
                LivingWorldComponent.Instance.frontierEnabled = true;
                Frontier.ForceAttempt = true;
                PlanetTile far = FarTile(t.senderTile);
                if (!far.Valid) { RestoreSeedSettings(); SkipNote($"{T}f07: SKIP the save round trip (no far tile for the party)"); return; }
                reloadPartyId = -1;
                WorldParty p = LaunchDecoy(t, Frontier.ColumnMission, far);
                p.population = Mathf.Max(Tuning.T.minPopulation, t.sender.population * 0.12f);
                p.strength = p.population;
                reloadPartyId = p.ID;
                // Nondefault values for every field, so Scribe cannot omit any of them and still pass (R9).
                reloadRecord = AddRecord(t, FrontierStatus.ColumnOut, p, far, Now + 12345);
                reloadRecord.deadlineTicks = Now + 424242;
            }
            catch (Exception e)
            {
                RestoreSeedSettings();
                SkipNote($"{T}f07: SKIP the save round trip ({e.GetBaseException().Message})");
            }
            // On success the setting and the force seam stay as seeded; AfterReload restores them after the assertions.
        }

        private static void RestoreSeedSettings()
        {
            LivingWorldComponent.Instance.frontierEnabled = reloadSavedSetting;
            Frontier.ForceAttempt = reloadSavedForce;
        }

        private static void AfterReload()
        {
            if (reloadRecord == null) return;
            try
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                FrontierExpedition r = comp?.lw_frontierExpeditions?.FirstOrDefault(rec => rec.partyId == reloadPartyId);
                f07(comp?.frontierEnabled == true, "the world lost its frontier setting");
                f07(r != null, "the expedition record did not survive the save/reload");
                if (r != null)
                {
                    f07(r.factionId == reloadRecord.factionId, "faction changed across the reload");
                    f07(r.senderTownId == reloadRecord.senderTownId, "sender changed across the reload");
                    f07(r.site.tileId == reloadRecord.site.tileId && r.site.Layer == reloadRecord.site.Layer, "the site changed across the reload");
                    f07(r.reportTicks == reloadRecord.reportTicks, $"reportTicks={r.reportTicks}, seeded {reloadRecord.reportTicks}");
                    f07(r.status == (byte)FrontierStatus.ColumnOut, $"status={r.Status}, seeded ColumnOut");
                    f07(r.deadlineTicks == reloadRecord.deadlineTicks, "deadline changed across the reload");
                    WorldParty p = LivingWorldComponent.WorldObjectById(r.partyId) as WorldParty;
                    f07(p != null && !p.Destroyed && p.mission == Frontier.ColumnMission, "the party link did not rebind by id across the reload");
                    if (p != null)
                    {
                        // The resumed behaviour: a bound ColumnOut record with a live party is left alone by the daily step.
                        int countBefore = comp.lw_frontierExpeditions.Count;
                        Frontier.StepColumns(comp);
                        f07(comp.lw_frontierExpeditions.Count == countBefore && comp.lw_frontierExpeditions.Contains(r), "the reloaded record did not drive the resumed daily step");
                        p.Disband();
                    }
                    comp.lw_frontierExpeditions.Remove(r); // clean up the loaded world by its own ids (R9)
                }
                Log.Message(problems.Any(p => p.StartsWith("f07")) ? $"{T}f07: FAIL" : $"{T}f07: PASS");
            }
            catch (Exception e)
            {
                problems.Add($"f07: FAIL {e.GetBaseException().Message}");
                Log.Message($"{T}f07: FAIL {e.GetBaseException().Message}");
            }
            finally
            {
                if (reloadX != null) GiveBack(reloadX);
                LivingWorldComponent.Instance.frontierEnabled = reloadSavedSetting;
                Frontier.ForceAttempt = reloadSavedForce;
                reloadRecord = null;
                reloadPartyId = -1;
                reloadX = null;
            }
        }

        private static void f07(bool ok, string message)
        {
            f07Assertions++;
            if (!ok) problems.Add($"f07: {message}");
        }

        // ---- f08: the setting turning off resolves outstanding expeditions ------------------------------------------------

        private static string Case08SettingOffSettles(X x)
        {
            // A scout in flight when the setting turns off: it turns back through the existing settler path, reports
            // nothing, and its record ends now (R2's documented rule).
            Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
            FrontierExpedition r = x.comp.lw_frontierExpeditions?.LastOrDefault(rec => rec.factionId == x.fs.faction.loadID && rec.partyId >= 0);
            if (r == null) { problems.Add("f08: no scout record"); return null; }
            x.records.Add(r);
            WorldParty p = LivingWorldComponent.WorldObjectById(r.partyId) as WorldParty;
            if (p == null) { problems.Add("f08: no scout party"); return null; }
            x.parties.Add(p);

            LivingWorldComponent.Instance.frontierEnabled = false;
            long iterBefore = Iterations;
            Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
            Expect("f08", Iterations == iterBefore, "turning the setting off still drew RNG");
            Expect("f08", CountFrontier() == 1, "turning the setting off launched another party");

            p.Tile = r.site;
            p.kind.Worker.ArrivedAtDestination(p);
            Expect("f08", r.status == (byte)FrontierStatus.ScoutOut, $"the in-flight scout reported while off (status {r.Status})");
            Expect("f08", p.phase == PartyPhase.Returning, "the in-flight scout did not turn back");
            Expect("f08", !x.comp.lw_frontierExpeditions.Contains(r), "the off-world scout's record outlived its turn back");
            float popBefore = x.sender.population;
            p.kind.Worker.ArrivedHome(p);
            Expect("f08", Mathf.Approximately(x.sender.population, popBefore + Frontier.ScoutPopulation), "the turned-back scout's people did not come home");

            // A column in flight when the setting turns off: it turns back too — no founding, no settlement (R2).
            PlanetTile site = x.site.Valid ? x.site : FarTile(x.senderTile);
            if (!site.Valid) SkipNote($"{T}f08: SKIP the column branch (no site)");
            else
            {
                var col = AddRecord(x, FrontierStatus.ColumnOut, null, site, Now);
                WorldParty cp = LaunchDecoy(x, Frontier.ColumnMission, site);
                cp.population = 5f;
                cp.strength = 5f;
                col.partyId = cp.ID;
                x.parties.Add(cp);
                int townsBefore = Find.WorldObjects.Settlements.Count(s => !s.Destroyed);
                cp.Tile = site;
                bool settled = cp.kind.Worker.ArrivedAtDestination(cp);
                Expect("f08", !settled, "the in-flight column founded a town while the setting was off");
                Expect("f08", Find.WorldObjects.Settlements.Count(s => !s.Destroyed) == townsBefore, "a town appeared while the setting was off");
                Expect("f08", !x.comp.lw_frontierExpeditions.Contains(col), "the off-world column's record outlived its turn back");
                Expect("f08", cp.phase == PartyPhase.Returning, "the in-flight column did not turn back");
                float colPopBefore = x.sender.population;
                cp.kind.Worker.ArrivedHome(cp);
                Expect("f08", Mathf.Approximately(x.sender.population, colPopBefore + 5f), "the turned-back column's people did not come home");
            }

            // Re-enabling never revives the ended expedition: nothing is left to act on.
            LivingWorldComponent.Instance.frontierEnabled = true;
            int partiesBefore = CountFrontier();
            Frontier.StepColumns(x.comp);
            Expect("f08", CountFrontier() == partiesBefore, "re-enabling revived an ended expedition");
            LivingWorldComponent.Instance.frontierEnabled = false;
            return null;
        }

        // ---- f09: the site search is deterministic ---------------------------------------------------------------------

        private static string Case09SearchDeterminism(X x)
        {
            long iterBefore = Iterations;
            Expect("f09", Frontier.TryFindFrontierSite(x.fs, x.senderTile, out PlanetTile a) && a.Valid, "the search found no site from the sender");
            Expect("f09", Frontier.TryFindFrontierSite(x.fs, x.senderTile, out PlanetTile b) && b.Valid, "the second search found no site");
            Expect("f09", a.tileId == b.tileId, $"the two searches chose {a.tileId} and {b.tileId}");
            Expect("f09", Iterations == iterBefore, $"the search drew RNG ({Iterations} vs {iterBefore})");
            if (!a.Valid || !b.Valid) return null;
            float d = Find.WorldGrid.ApproxDistanceInTiles(x.senderTile, a);
            Expect("f09", d >= Frontier.MinTiles && d <= Frontier.MaxTiles, $"the chosen site is {d:F1} tiles out");
            // R12: the pick among the passers opposes the shortlist rankings — the richer land wins over the nearer
            // land, a ruin beats any score, and an exact-score tie breaks by tile id.
            Expect("f09", !Frontier.BetterCandidate(false, 0.8f, 500, true, 0.1f, 900), "a ruin lost to poorer non-ruin land");
            Expect("f09", Frontier.BetterCandidate(false, 0.9f, 500, false, 0.2f, 100), "poorer land with the smaller id beat richer land");
            Expect("f09", Frontier.BetterCandidate(false, 0.5f, 100, false, 0.5f, 200), "an equal-score tie did not go to the lower tile id");
            Expect("f09", !Frontier.BetterCandidate(false, 0.5f, 200, false, 0.5f, 100), "an equal-score tie went to the higher tile id");
            return null;
        }

        // ---- f10: history generation is untouched (D1) and the probe observes draws ------------------------------------

        private static string Case10HistorySkipped(X x)
        {
            // The probe must really observe draws (R7): one draw advances the counter, or every "no RNG" assertion in
            // this suite is vacuous.
            long probeBefore = Iterations;
            Rand.Chance(0.5f);
            Expect("f10", Iterations > probeBefore, $"the RNG probe did not observe a draw ({Iterations} vs {probeBefore})");
            // The ordinary roll path draws too (the history lines below must then be about the frontier guard only).
            Frontier.ForceAttempt = false;
            try
            {
                using (SimClock.History(0))
                {
                    long iterBefore = Iterations;
                    int before = CountFrontier();
                    Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
                    Frontier.StepColumns(x.comp);
                    Expect("f10", Iterations == iterBefore, $"history generation drew RNG through the frontier ({Iterations} vs {iterBefore})");
                    Expect("f10", CountFrontier() == before, "history generation launched a frontier party");
                }
            }
            finally
            {
                Frontier.ForceAttempt = true;
            }
            return null;
        }

        // ---- f11: a registered scout on an empty site reports good (its own party must not block the report) ----------

        private static string Case11RegisteredScoutReportsGood(X x)
        {
            PlanetTile site = EmptyBandSite(x);
            if (!site.Valid) throw new Skip("no empty legal 30-80 site to test the registered-party report");
            var r = AddRecord(x, FrontierStatus.ScoutOut, null, site);
            WorldParty p = LaunchDecoy(x, Frontier.ScoutMission, site);
            r.partyId = p.ID;
            p.Tile = site;
            bool done = p.kind.Worker.ArrivedAtDestination(p);
            Expect("f11", !done, "the scout was removed at its own site instead of turning back");
            Expect("f11", r.status == (byte)FrontierStatus.ReportedGood, $"a registered scout on an empty site reported {r.Status}");
            p.kind.Worker.ArrivedHome(p);
            return null;
        }

        // ---- f12: a registered column settles on its empty site (a real ColumnOut record, R8) ----------------------------

        private static string Case12RegisteredColumnSettles(X x)
        {
            PlanetTile site = EmptyBandSite(x);
            if (!site.Valid) throw new Skip("no empty legal 30-80 site to test the registered-column settle");
            int lastEntry = x.comp.chronicle.entries.Count == 0 ? 0 : x.comp.chronicle.entries[x.comp.chronicle.entries.Count - 1].id;
            var r = AddRecord(x, FrontierStatus.ColumnOut, null, site, Now); // the record a launched column really carries
            WorldParty p = LaunchDecoy(x, Frontier.ColumnMission, site);
            p.population = Mathf.Max(Tuning.T.minPopulation, x.sender.population * 0.12f);
            p.strength = p.population;
            r.partyId = p.ID;
            p.Tile = site;
            bool done = p.kind.Worker.ArrivedAtDestination(p);
            Settlement s = Find.WorldObjects.SettlementBaseAt(site);
            Expect("f12", p.Label == "LW_FrontierColumn".Translate().Resolve(), "column is indistinguishable from nearby settlers");
            var news = x.comp.chronicle.entries.Where(e => e.id > lastEntry && e.worldObjectId == s?.ID).ToList();
            Expect("f12", news.Count == 1 && news[0].def == LWChronicleDefOf.LW_SettlementFounded
                && news[0].text.Contains(s.Label) && news[0].text.Contains(x.sender.Settlement.Label)
                && news[0].text.Contains("LW_FrontierNews".Translate().Resolve()) && news[0].def.letterDef == null,
                "far founding did not produce exactly one named frontier story without a letter");
            Expect("f12", done, "the column was not consumed by settling");
            Expect("f12", s != null && s.Faction == x.fs.faction && !s.Destroyed, "no town of the sender faction on the column's site");
            Expect("f12", !x.comp.lw_frontierExpeditions.Contains(r), "the settled column's record outlived the town");
            if (s != null && !s.Destroyed) s.Destroy();
            x.comp.chronicle.RollbackAfter(lastEntry);
            return null;
        }

        // ---- f13: the peaceful-ceiling and npc-cap launch boundaries (R6) ------------------------------------------------

        private static string Case13LaunchBoundaries(X x)
        {
            int maxParties = LivingWorldMod.Settings.maxParties;
            int ceiling = PartyBudget.PeacefulCeiling(maxParties);
            int npcCap = maxParties - PartyBudget.ReservedForPlayer;
            if (WorldParty.All.Count >= ceiling) throw new Skip($"the world already holds {WorldParty.All.Count} parties (ceiling {ceiling})");
            PlanetTile dest = FarTile(x.senderTile);
            var mine = new List<WorldParty>();
            WorldParty Fill() { WorldParty p = LaunchDecoy(x, 0, dest); mine.Add(p); return p; }
            int admBefore = PartyBudget.StatPeacefulChecks;
            try
            {
                while (WorldParty.All.Count < ceiling - 1 && mine.Count < 80) Fill();
                Expect("f13", WorldParty.All.Count == ceiling - 1, $"could not fill to one below the ceiling ({WorldParty.All.Count})");
                Expect("f13", PartyBudget.CanLaunchPeaceful(), "a peaceful launch was blocked one below the ceiling");
                Expect("f13", PartyBudget.StatPeacefulChecks > admBefore, "the peaceful-check counter did not observe the admission");
                Fill(); // at the ceiling
                Expect("f13", WorldParty.All.Count == ceiling, $"the fill overshot the ceiling ({WorldParty.All.Count})");
                Expect("f13", !PartyBudget.CanLaunchPeaceful(), "a peaceful launch was allowed at the ceiling");
                Expect("f13", PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_WarBand) && PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Envoy),
                    "war bands or envoys were starved at the peaceful ceiling");
                while (WorldParty.All.Count < npcCap - 1 && mine.Count < 120) Fill();
                Expect("f13", PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Settlers), "an npc launch was blocked one below the npc cap");
                Fill(); // at the npc cap
                Expect("f13", WorldParty.All.Count == npcCap, $"the fill overshot the npc cap ({WorldParty.All.Count})");
                Expect("f13", !PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Settlers), "an npc launch was allowed at the npc cap");
            }
            finally
            {
                foreach (WorldParty p in mine)
                    if (p != null && !p.Destroyed) p.Disband();
            }
            return null;
        }

        // ---- f14: the frontier pass is ordered and independent of the ordinary loop (R5) --------------------------------

        private static string Case14OrderedDailyPass(X x)
        {
            // Reverse a SEPARATE copy of the saved list order (M5: the saved order itself is never mutated and
            // the restoration is asserted below): the pass must run every eligible faction in loadID order
            // anyway, and a faction's frontier attempt must not depend on what its ordinary roll did.
            var original = new List<FactionState>(x.comp.factionStates);
            var reversed = new List<FactionState>(original);
            reversed.Reverse();
            var launched = new List<FrontierExpedition>();
            try
            {
                x.comp.factionStates.Clear();
                x.comp.factionStates.AddRange(reversed);
                int able = Fixtures(x.comp).Count(c => c.site.Valid); // a world can have a single people with a far site in reach
                var existing = new HashSet<FrontierExpedition>(x.comp.lw_frontierExpeditions ?? new List<FrontierExpedition>());
                Frontier.DailyPass(x.comp, 1f); // ForceAttempt: every eligible faction attempts without a roll
                foreach (FrontierExpedition r in x.comp.lw_frontierExpeditions ?? new List<FrontierExpedition>())
                    if (!existing.Contains(r) && r.partyId >= 0 && r.Status == FrontierStatus.ScoutOut)
                        launched.Add(r);
                Expect("f14", launched.Count >= Mathf.Clamp(able, 1, 2), $"only {launched.Count} factions attempted, {able} have a site");
                for (int i = 1; i < launched.Count; i++)
                    Expect("f14", launched[i - 1].factionId < launched[i].factionId,
                        $"the pass ran out of loadID order ({launched[i - 1].factionId} then {launched[i].factionId})");
            }
            finally
            {
                x.comp.factionStates.Clear();
                x.comp.factionStates.AddRange(original);
                foreach (FrontierExpedition r in launched)
                {
                    WorldParty p = LivingWorldComponent.WorldObjectById(r.partyId) as WorldParty;
                    if (p != null && !p.Destroyed) p.Disband();
                    x.comp.lw_frontierExpeditions?.Remove(r);
                    // The attempt debited every sender it used; give the people back (GiveBack covers only this fixture's).
                    if (LivingWorldComponent.WorldObjectById(r.senderTownId) is Settlement town
                        && town.GetComponent<CompSettlementLife>() is { } life && life.initialized)
                        life.population += Frontier.ScoutPopulation;
                }
            }
            // M5: the saved order is back exactly, so the next case's ordinary rolls see the world as it was.
            bool restored = x.comp.factionStates.Count == original.Count;
            for (int i = 0; restored && i < original.Count; i++)
                if (x.comp.factionStates[i] != original[i]) restored = false;
            Expect("f14", restored, "the faction order was not restored after the case (M5)");
            return launched.Count < 2 ? $"only {launched.Count} launches, no pair to compare in reverse order" : null;
        }

        // ---- f15: removal preparation settles the frontier obligations (R3/N4/N8) -------------------------------------------------

        private static string Case15RemovalSettles(X x)
        {
            PlanetTile site = x.site.Valid ? x.site : FarTile(x.senderTile);
            if (!site.Valid) throw new Skip("no site for the seeded expedition");
            // The setting prepares once on and once off: the exact R3 row (a ReportedGood report whose scout
            // is gone) plus an outbound column carrying real people (N4's refund must observe them).
            PrepareAndAssert(x, site, true);
            PrepareAndAssert(x, site, false);
            // M2: the returning phase and the interrupted preparation refund exactly once too.
            PrepareReturningAndAssert(x, site, "f15-ret-on", true);
            PrepareReturningAndAssert(x, site, "f15-ret-off", false);
            return null;
        }

        /// <summary>
        /// M2: a turned-back party (a returning scout, a rejected or OFF-recalled column) is prepaid like an
        /// outbound one: removal credits its people to the origin exactly once and consumes the credit, so an
        /// interrupted preparation — survivors reaching home afterwards — can never refund a second time.
        /// </summary>
        private static void PrepareReturningAndAssert(X x, PlanetTile site, string tag, bool settingOn)
        {
            // A returning scout: launched with its 2 people, already turned back when removal prepares.
            var sr = AddRecord(x, FrontierStatus.ScoutOut, null, site, Now);
            WorldParty sp = LaunchDecoy(x, Frontier.ScoutMission, site);
            sp.population = Frontier.ScoutPopulation;
            sp.strength = Frontier.ScoutPopulation;
            sr.partyId = sp.ID;
            sp.TurnBack();
            // An outbound column whose preparation is interrupted: credited once, then it reaches home and must
            // refund nothing more (the sweep never ran).
            var col = AddRecord(x, FrontierStatus.ColumnOut, null, site, Now);
            WorldParty cp = LaunchDecoy(x, Frontier.ColumnMission, site);
            cp.population = 5f;
            cp.strength = 5f;
            col.partyId = cp.ID;
            x.parties.Add(cp);
            LivingWorldComponent.Instance.frontierEnabled = settingOn;
            float popBefore = x.sender.population;
            Frontier.Notify_PreparedForRemoval(x.comp);
            Expect(tag, sp.phase == PartyPhase.Returning, $"{tag}: the returning scout changed phase ({sp.phase})");
            Expect(tag, Mathf.Approximately(x.sender.population, popBefore + Frontier.ScoutPopulation + 5f),
                $"{tag}: removal refunded {x.sender.population - popBefore:0.#}, expected {Frontier.ScoutPopulation + 5f:0.#} (scout + column, exactly once)");
            cp.kind.Worker.ArrivedHome(cp);
            Expect(tag, Mathf.Approximately(x.sender.population, popBefore + Frontier.ScoutPopulation + 5f),
                $"{tag}: the interrupted preparation refunded the column twice");
            sp.kind.Worker.ArrivedHome(sp);
            Expect(tag, Mathf.Approximately(x.sender.population, popBefore + Frontier.ScoutPopulation + 5f),
                $"{tag}: the returning scout refunded twice");
            Expect(tag, x.comp.lw_frontierExpeditions == null, $"{tag}: removal left the expedition list non-null ({x.comp.lw_frontierExpeditions?.Count} records)");
            x.comp.lw_frontierExpeditions?.Remove(sr);
            x.comp.lw_frontierExpeditions?.Remove(col);
        }

        private static void PrepareAndAssert(X x, PlanetTile site, bool settingOn)
        {
            string tag = settingOn ? "f15-on" : "f15-off";
            var good = AddRecord(x, FrontierStatus.ReportedGood, null, site, Now); // no party: the R3 row
            var col = AddRecord(x, FrontierStatus.ColumnOut, null, site, Now);
            WorldParty cp = LaunchDecoy(x, Frontier.ColumnMission, site);
            cp.population = 5f;
            cp.strength = 5f;
            col.partyId = cp.ID;
            x.parties.Add(cp);
            LivingWorldComponent.Instance.frontierEnabled = settingOn;
            float popBefore = x.sender.population;
            Frontier.Notify_PreparedForRemoval(x.comp);
            Expect(tag, cp.phase == PartyPhase.Returning, $"{tag}: the outbound column did not turn back for removal (phase {cp.phase})");
            Expect(tag, Mathf.Approximately(x.sender.population, popBefore + 5f), $"{tag}: removal did not refund the column's people ({x.sender.population - popBefore:0.#}, expected 5)");
            Expect(tag, x.comp.lw_frontierExpeditions == null, $"{tag}: removal left the expedition list non-null ({x.comp.lw_frontierExpeditions?.Count} records)");
            string xml = SaveXml(x.comp);
            Expect(tag, !xml.Contains("lw_frontierExpeditions"), $"{tag}: a prepared save wrote the expedition key");
            // Re-enabling on the prepared save finds nothing to revive: the daily step launches nothing.
            LivingWorldComponent.Instance.frontierEnabled = true;
            int partiesBefore = CountFrontier();
            Frontier.StepColumns(x.comp);
            Expect(tag, CountFrontier() == partiesBefore, $"{tag}: a re-enabled prepared save revived an expedition");
            Expect(tag, x.comp.lw_frontierExpeditions == null, $"{tag}: the re-enabled prepared save re-allocated the list");
            x.comp.lw_frontierExpeditions?.Remove(good);
            x.comp.lw_frontierExpeditions?.Remove(col);
        }

        // ---- f16: a party acts only on its own verified record (R4) ------------------------------------------------------------

        private static string Case16ArrivalIdentity(X x)
        {
            PlanetTile site = EmptyBandSite(x);
            if (!site.Valid) throw new Skip("no empty legal 30-80 site to test the arrival identity");
            PlanetTile far = FarTile(x.senderTile);

            // A scout that reached a different tile than its record reports nothing, and the unverified record ends.
            if (far.Valid)
            {
                var r = AddRecord(x, FrontierStatus.ScoutOut, null, site);
                WorldParty p = LaunchDecoy(x, Frontier.ScoutMission, site);
                r.partyId = p.ID;
                p.Tile = far;
                p.kind.Worker.ArrivedAtDestination(p);
                Expect("f16", r.status == (byte)FrontierStatus.ScoutOut, $"an off-site scout reported {r.Status}");
                Expect("f16", !x.comp.lw_frontierExpeditions.Contains(r), "an unverified mission's record outlived the turn back");
                Expect("f16", p.phase == PartyPhase.Returning, "the off-site scout did not turn back");
                p.kind.Worker.ArrivedHome(p);
            }
            else SkipNote($"{T}f16: SKIP the off-site branch (no far tile)");

            // A column whose record belongs to another faction does not settle (its own faction never accepted it).
            var foreign = new FrontierExpedition
            {
                factionId = x.fs.faction.loadID + 1000,
                senderTownId = x.sender.Settlement.ID,
                partyId = -1,
                site = site,
                reportTicks = Now,
                status = (byte)FrontierStatus.ColumnOut,
            };
            (x.comp.lw_frontierExpeditions ??= new List<FrontierExpedition>()).Add(foreign);
            x.records.Add(foreign);
            WorldParty p2 = LaunchDecoy(x, Frontier.ColumnMission, site);
            foreign.partyId = p2.ID;
            p2.Tile = site;
            bool done = p2.kind.Worker.ArrivedAtDestination(p2);
            Expect("f16", !done, "a foreign-faction record let a column settle");
            Expect("f16", Find.WorldObjects.SettlementBaseAt(site) == null, "a town appeared from a foreign record");
            Expect("f16", p2.phase == PartyPhase.Returning, "the foreign-record column did not turn back");
            p2.kind.Worker.ArrivedHome(p2);

            // N9: a scout acts only on a ScoutOut record: a wrong-status record lets it turn back unverified.
            var wrong = AddRecord(x, FrontierStatus.ColumnOut, null, site);
            WorldParty pw = LaunchDecoy(x, Frontier.ScoutMission, site);
            wrong.partyId = pw.ID;
            pw.Tile = site;
            pw.kind.Worker.ArrivedAtDestination(pw);
            Expect("f16", wrong.status == (byte)FrontierStatus.ColumnOut, $"a scout acted on a {wrong.Status} record");
            Expect("f16", pw.phase == PartyPhase.Returning, "the wrong-status scout did not turn back");
            pw.kind.Worker.ArrivedHome(pw);
            x.comp.lw_frontierExpeditions?.Remove(wrong);

            // N9: a column arrival checks the sender: a record naming another town does not settle.
            int lastEntry = x.comp.chronicle.entries.Count == 0 ? 0 : x.comp.chronicle.entries[x.comp.chronicle.entries.Count - 1].id;
            var mis = AddRecord(x, FrontierStatus.ColumnOut, null, site, Now);
            mis.senderTownId = x.sender.Settlement.ID + 777777;
            WorldParty p3 = LaunchDecoy(x, Frontier.ColumnMission, site);
            mis.partyId = p3.ID;
            p3.Tile = site;
            bool done3 = p3.kind.Worker.ArrivedAtDestination(p3);
            Expect("f16", !done3, "a column settled under another sender's record");
            Settlement stray = Find.WorldObjects.SettlementBaseAt(site);
            Expect("f16", stray == null, "a town appeared from a wrong-sender record");
            if (stray != null && !stray.Destroyed) stray.Destroy();
            x.comp.chronicle.entries.RemoveAll(e => e.id > lastEntry);
            Expect("f16", p3.phase == PartyPhase.Returning, "the wrong-sender column did not turn back");
            p3.kind.Worker.ArrivedHome(p3);

            // M3: a scout validates only its own record's sender: a row naming another town — even one of the
            // same faction — is discarded at arrival, before the turn back: it can never report for, or charge,
            // that town. Extended through the next column step: the discarded row launches and charges nothing.
            var rr = AddRecord(x, FrontierStatus.ScoutOut, null, site);
            rr.senderTownId = x.sender.Settlement.ID + 777777;
            WorldParty pa = LaunchDecoy(x, Frontier.ScoutMission, site);
            rr.partyId = pa.ID;
            pa.Tile = site;
            pa.kind.Worker.ArrivedAtDestination(pa);
            Expect("f16", !x.comp.lw_frontierExpeditions.Contains(rr), "a scout validated a record naming another sender");
            Expect("f16", rr.status == (byte)FrontierStatus.ScoutOut, $"the mis-addressed row reported {rr.Status}");
            float treA = x.fs.treasury, popA = x.sender.population;
            int beforeA = CountFrontier();
            Frontier.StepColumns(x.comp);
            Expect("f16", CountFrontier() == beforeA, "the mis-addressed row launched a column at the next step");
            Expect("f16", Mathf.Approximately(x.fs.treasury, treA), "the mis-addressed row charged silver");
            Expect("f16", Mathf.Approximately(x.sender.population, popA), "the mis-addressed row debited people");
            pa.kind.Worker.ArrivedHome(pa);

            // M3: a missing sender never matches a missing origin (-1): a record with senderTownId -1 does not
            // act for a party launched without an origin.
            WorldParty pn = WorldParty.Launch(LWPartyDefOf.LW_Settlers, x.fs.faction, null, null, site);
            pn.mission = Frontier.ScoutMission;
            x.parties.Add(pn);
            var rn = AddRecord(x, FrontierStatus.ScoutOut, null, site);
            rn.senderTownId = -1;
            rn.partyId = pn.ID;
            pn.Tile = site;
            pn.kind.Worker.ArrivedAtDestination(pn);
            Expect("f16", !x.comp.lw_frontierExpeditions.Contains(rn), "a -1 sender row acted for a -1 origin");
            Expect("f16", rn.status == (byte)FrontierStatus.ScoutOut, $"the -1 sender row reported {rn.Status}");
            pn.kind.Worker.ArrivedHome(pn);

            // M3: the column leg too — a missing sender never settles under a missing origin.
            int lastEntryN = x.comp.chronicle.entries.Count == 0 ? 0 : x.comp.chronicle.entries[x.comp.chronicle.entries.Count - 1].id;
            var rc = AddRecord(x, FrontierStatus.ColumnOut, null, site, Now);
            rc.senderTownId = -1;
            WorldParty pc = WorldParty.Launch(LWPartyDefOf.LW_Settlers, x.fs.faction, null, null, site);
            pc.mission = Frontier.ColumnMission;
            pc.population = 5f;
            pc.strength = 5f;
            x.parties.Add(pc);
            rc.partyId = pc.ID;
            pc.Tile = site;
            bool doneN = pc.kind.Worker.ArrivedAtDestination(pc);
            Expect("f16", !doneN, "a column settled with a missing sender under a missing origin");
            Settlement strayN = Find.WorldObjects.SettlementBaseAt(site);
            Expect("f16", strayN == null, "a town appeared from a -1 sender record");
            if (strayN != null && !strayN.Destroyed) strayN.Destroy();
            x.comp.chronicle.entries.RemoveAll(e => e.id > lastEntryN);
            // A column without an origin cannot turn back home: the existing settler path disbands it
            // (TurnBack -> ReturnTown null). What must hold is that it never acted on the record: it neither
            // settled nor founded, and it is gone (disbanded) or on its way back.
            Expect("f16", pc.Destroyed || pc.phase == PartyPhase.Returning,
                "the -1-sender column acted on the record (it neither settled, turned back nor was removed)");
            if (!pc.Destroyed) pc.kind.Worker.ArrivedHome(pc);
            return null;
        }

        // ---- f17: an OFF world drops its rows even while expansion is off (N2) ------------------------------------------------

        private static string Case17OffRowsDieWithExpansionOff(X x)
        {
            bool savedAllow = LivingWorldMod.Stored.allowExpansion;
            try
            {
                LivingWorldMod.Stored.allowExpansion = false;
                // A scout reports good while the setting is on, then the setting turns off before it gets home (N2).
                Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
                FrontierExpedition r = x.comp.lw_frontierExpeditions?.LastOrDefault(rec => rec.factionId == x.fs.faction.loadID && rec.partyId >= 0);
                if (r == null) { problems.Add("f17: no scout record"); return null; }
                x.records.Add(r);
                WorldParty p = LivingWorldComponent.WorldObjectById(r.partyId) as WorldParty;
                if (p == null) { problems.Add("f17: no scout party"); return null; }
                x.parties.Add(p);
                p.Tile = r.site;
                p.kind.Worker.ArrivedAtDestination(p);
                Expect("f17", r.status == (byte)FrontierStatus.ReportedGood, $"the scout did not report good before the switch-off ({r.Status})");
                LivingWorldComponent.Instance.frontierEnabled = false;
                p.kind.Worker.ArrivedHome(p);
                Expect("f17", !x.comp.lw_frontierExpeditions.Contains(r), "OnPartyHome kept a ReportedGood row while the setting was off");
                // A row left behind is resolved by the daily step even while expansion is off (N2).
                PlanetTile site = x.site.Valid ? x.site : FarTile(x.senderTile);
                var stranded = AddRecord(x, FrontierStatus.ReportedGood, null, site, Now);
                Expansion.DailyStep(x.comp, 1f);
                Expect("f17", x.comp.lw_frontierExpeditions == null || !x.comp.lw_frontierExpeditions.Contains(stranded),
                    "DailyStep kept a frontier row while allowExpansion was off");
                // OFF -> ON never revives: nothing is left to act on.
                LivingWorldComponent.Instance.frontierEnabled = true;
                int partiesBefore = CountFrontier();
                Frontier.StepColumns(x.comp);
                Expect("f17", CountFrontier() == partiesBefore, "re-enabling revived a pre-OFF row");
                Expect("f17", x.comp.lw_frontierExpeditions == null, "the resolved list survived as non-null");
            }
            finally
            {
                LivingWorldMod.Stored.allowExpansion = savedAllow;
                LivingWorldComponent.Instance.frontierEnabled = false;
            }
            return null;
        }

        // ---- f18: the shortlist spans the whole band and far candidates stay choosable (N5/D3) ---------------------------------

        private static string Case18ShortlistSpansBand(X x)
        {
            var grid = Find.WorldGrid;
            PlanetLayer surface = grid.Surface;
            var flood = new List<PlanetTile>(8192);
            Territory.PassableWithin(x.senderTile, Frontier.FloodSteps, flood);
            var band = new List<PlanetTile>();
            var ruins = new Dictionary<int, DestroyedSettlement>();
            foreach (DestroyedSettlement ruin in Find.WorldObjects.DestroyedSettlements)
                if (!ruin.HasMap && Territory.LayerOf(ruin.Tile) == surface) ruins[ruin.Tile.tileId] = ruin;
            foreach (PlanetTile t in flood)
            {
                float d = grid.ApproxDistanceInTiles(x.senderTile, t);
                if (d >= Frontier.MinTiles && d <= Frontier.MaxTiles) band.Add(t);
            }
            var shortlist = Frontier.BuildShortlist(x.senderTile, band, ruins);
            Expect("f18", shortlist.Count > 0, "the shortlist is empty");
            if (shortlist.Count == 0) return null;
            int rings = 0;
            float maxD = 0f;
            int outer = 0;
            foreach (var (_, _, id) in shortlist)
            {
                float d = grid.ApproxDistanceInTiles(x.senderTile, new PlanetTile(id, surface));
                if (d > maxD) maxD = d;
                if (d >= 55f) outer++;
                int ring = (int)((d - Frontier.MinTiles) / 10f) + 1;
                if (ring > rings) rings = ring;
            }
            // The inner rim must not monopolise the shortlist: tiles beyond the near rings have to appear (N5).
            // On a small island the band itself ends early: only ask for the distance it has.
            int bandOuter = band.Count(t => grid.ApproxDistanceInTiles(x.senderTile, t) >= 55f);
            int bandRings = band.Max(t => (int)((grid.ApproxDistanceInTiles(x.senderTile, t) - Frontier.MinTiles) / 10f) + 1);
            Expect("f18", outer >= Mathf.Min(4, bandOuter), $"only {outer} of {shortlist.Count} shortlisted tiles are beyond 55 tiles (the inner rim monopolises)");
            Expect("f18", rings >= Mathf.Min(4, bandRings), $"the shortlist spans {rings} of the band's 10-tile rings (max {maxD:F0} tiles)");
            // M6: every populated ring gets its quota of the cap (the 64 slots split 12/13/13/13/13 over the
            // five 10-tile rings, 70-80 included) and the total never exceeds the cap. Counting only the
            // highest ring index lets four far tiles alone pass.
            const int cap = 64, ringTotal = 5;
            int baseQuota = cap / ringTotal, extraSlots = cap % ringTotal;
            Expect("f18", shortlist.Count <= cap, $"the shortlist holds {shortlist.Count} tiles, above the {cap} cap");
            var bandPerRing = new int[ringTotal];
            var gotPerRing = new int[ringTotal];
            foreach (PlanetTile t in band)
                bandPerRing[Mathf.Clamp((int)((grid.ApproxDistanceInTiles(x.senderTile, t) - Frontier.MinTiles) / 10f), 0, ringTotal - 1)]++;
            foreach (var (_, _, id) in shortlist)
                gotPerRing[Mathf.Clamp((int)((grid.ApproxDistanceInTiles(x.senderTile, new PlanetTile(id, surface)) - Frontier.MinTiles) / 10f), 0, ringTotal - 1)]++;
            for (int i = 0; i < ringTotal; i++)
            {
                if (bandPerRing[i] == 0) continue;
                int want = Mathf.Min(bandPerRing[i], baseQuota + (i >= ringTotal - extraSlots ? 1 : 0));
                Expect("f18", gotPerRing[i] == want,
                    $"ring {i} ({Frontier.MinTiles + 10 * i}-{Frontier.MinTiles + 10 * (i + 1)} tiles) has {bandPerRing[i]} band tiles and got {gotPerRing[i]} shortlist slots, expected {want}");
            }
            // A band of only 60-80-tile candidates must stay choosable through the whole pipeline. A sender on a small
            // island has none that far out: measure from another town then, the pick only needs a starting tile.
            PlanetTile farFrom = x.senderTile;
            List<PlanetTile> farBand = FarBand(farFrom);
            if (farBand.Count == 0)
                foreach (Settlement town in Find.WorldObjects.Settlements)
                {
                    if (Territory.LayerOf(town.Tile) != surface) continue;
                    List<PlanetTile> other = FarBand(town.Tile);
                    if (other.Count <= farBand.Count) continue;
                    farBand = other;
                    farFrom = town.Tile;
                    if (farBand.Count >= 200) break;
                }
            if (farBand.Count == 0) SkipNote($"{T}f18: SKIP the far-only branch (no band tile beyond 60 around any town)");
            else if (!Frontier.ChooseFromBand(x.fs, farFrom, surface, farBand, ruins, out PlanetTile far))
                problems.Add("f18: a 60-80 tile band found no choosable site");
            else
            {
                float fd = grid.ApproxDistanceInTiles(farFrom, far);
                Expect("f18", fd >= 60f && fd <= Frontier.MaxTiles, $"the far-only pick is {fd:F1} tiles out");
            }
            return null;

            List<PlanetTile> FarBand(PlanetTile from)
            {
                var reach = new List<PlanetTile>(8192);
                Territory.PassableWithin(from, Frontier.FloodSteps, reach);
                reach.RemoveAll(t => grid.ApproxDistanceInTiles(from, t) is < 60f or > Frontier.MaxTiles);
                return reach;
            }
        }

        // ---- helpers ---------------------------------------------------------------------------------------------------

        private static string Case19SiteChanges(X x)
        {
            PlanetTile site = EmptyBandSite(x);
            if (!site.Valid) throw new Skip("no far site");
            var near = LaunchDecoy(x, Frontier.ColumnMission, x.senderTile);
            var shortTrip = AddRecord(x, FrontierStatus.ColumnOut, near, x.senderTile, Now);
            Expect("f19", !Frontier.OnColumnArrival(near), "a column verified a destination outside its band");
            near.Disband();
            x.comp.lw_frontierExpeditions.Remove(shortTrip);

            var p = LaunchDecoy(x, Frontier.ColumnMission, site);
            var row = AddRecord(x, FrontierStatus.ColumnOut, p, site, Now);
            p.Tile = site;
            // A capture can fill the cap between index rebuilds. Model the additional owned
            // settlements in the live collection only. Never run the actual founding here.
            var towns = Find.WorldObjects.Settlements;
            int before = towns.Count;
            try
            {
                for (int i = 0; i < Mathf.CeilToInt(Expansion.Cap(x.comp, x.fs)); i++) towns.Add(x.sender.Settlement);
                Expect("f19", !Frontier.OnColumnArrival(p) && p.phase == PartyPhase.Returning, "column ignored a newly full cap");
            }
            finally { towns.RemoveRange(before, towns.Count - before); }
            p.Disband();
            x.comp.lw_frontierExpeditions.Remove(row);

            var ruin = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.DestroyedSettlement);
            ruin.Tile = site;
            Find.WorldObjects.Add(ruin);
            var saved = x.comp.lw_ruinExpeditions;
            try
            {
                var visit = new RuinExpedition { ruinId = ruin.ID, State = RuinExpeditionState.Outbound };
                x.comp.lw_ruinExpeditions = new List<RuinExpedition> { visit };
                bool Chosen() => Frontier.ChooseFromBand(x.fs, x.senderTile, Find.WorldGrid.Surface,
                    new List<PlanetTile> { site }, new Dictionary<int, DestroyedSettlement> { [site.tileId] = ruin }, out _);
                Expect("f19", !Chosen(), "scouts chose a ruin a caravan is visiting");
                visit.State = RuinExpeditionState.Known;
                Expect("f19", Chosen(), "an idle ruin was excluded");
                ruin.questTags = new List<string> { "foreignQuest" };
                Expect("f19", !Chosen(), "scouts chose a quest ruin");
                var column = LaunchDecoy(x, Frontier.ColumnMission, site);
                AddRecord(x, FrontierStatus.ColumnOut, column, site, Now);
                column.Tile = site;
                Expect("f19", !Frontier.OnColumnArrival(column) && ruin.Spawned, "a late quest did not protect the ruin");
            }
            finally
            {
                x.comp.lw_ruinExpeditions = saved;
                ruin.questTags = null;
                if (!ruin.Destroyed) ruin.Destroy();
            }
            return null;
        }

        private static string Case20WaitingReport(X x)
        {
            if (!x.site.Valid) throw new Skip("no far site");
            var report = AddRecord(x, FrontierStatus.ReportedGood, null, x.site, Now);
            Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
            Expect("f20", PartyBudget.CountOf(LWPartyDefOf.LW_Settlers, x.fs.faction) == 0, "another scout overtook a waiting report");
            Expect("f20", Frontier.ReportCurrent(1, GenDate.TicksPerYear) && !Frontier.ReportCurrent(1, GenDate.TicksPerYear + 1)
                && !Frontier.ReportCurrent(2, 1), "report lifetime did not end after a year or accepted a future date");
            report.reportTicks = Now - GenDate.TicksPerYear;
            Frontier.StepColumns(x.comp);
            Expect("f20", !x.comp.lw_frontierExpeditions.Contains(report), "a year-old report was kept or launched");
            int cap = LivingWorldMod.Stored.maxParties;
            try
            {
                LivingWorldMod.Stored.maxParties = WorldParty.All.Count + PartyBudget.ReservedForPlayer;
                Frontier.ForceAttempt = false;
                long before = Iterations;
                Frontier.Attempt(x.comp, x.fs, x.fs.splitDisposition, 1f);
                Expect("f20", before == Iterations, "no NPC slot but frontier rolled anyway");
            }
            finally { LivingWorldMod.Stored.maxParties = cap; }
            var missingLayer = new PlanetTile(x.site.tileId, int.MaxValue);
            var other = AddRecord(x, FrontierStatus.ReportedGood, null, missingLayer, Now);
            Frontier.StepColumns(x.comp);
            Expect("f20", !x.comp.lw_frontierExpeditions.Contains(other) && x.fs.treasury == x.savedTreasury,
                "a report on a missing layer survived or charged the sender");
            var invalid = AddRecord(x, FrontierStatus.ReportedGood, null, x.senderTile, Now);
            Frontier.StepColumns(x.comp);
            Expect("f20", !x.comp.lw_frontierExpeditions.Contains(invalid), "near site survived as a frontier report");
            return null;
        }

        private static string Case21ColumnLoss(X x)
        {
            if (!x.site.Valid) throw new Skip("no far site");
            var log = x.comp.chronicle;
            int last = log.entries.LastOrDefault()?.id ?? 0;
            int Losses() => log.entries.Count(e => e.id > last && e.defName == "LW_ExpeditionLost");
            var f = x.fs.faction;
            try
            {
                var column = LaunchDecoy(x, Frontier.ColumnMission, x.site);
                column.population = 10;
                var row = AddRecord(x, FrontierStatus.ColumnOut, column, x.site, Now);
                Frontier.StepColumns(x.comp);
                Expect("f21", !column.Destroyed && row.deadlineTicks > Now, "old mission did not receive a grace period");
                row.deadlineTicks = Now;
                Frontier.StepColumns(x.comp);
                Frontier.StepColumns(x.comp);
                Expect("f21", column.Destroyed && !x.comp.lw_frontierExpeditions.Contains(row) && Losses() == 1, "late column did not end exactly once");
                Expect("f21", x.sender.population == x.savedSenderPop && x.fs.treasury == x.savedTreasury, "lost column refunded people or silver");

                var returning = LaunchDecoy(x, Frontier.ColumnMission, x.site);
                AddRecord(x, FrontierStatus.ColumnOut, returning, x.site, Now).deadlineTicks = Now;
                returning.TurnBack();
                Frontier.StepColumns(x.comp);
                Expect("f21", !returning.Destroyed && Losses() == 1, "returning settlers counted as lost");
                returning.Disband();

                var decoy = LaunchDecoy(x, 0, x.site);
                AddRecord(x, FrontierStatus.ColumnOut, decoy, x.site, Now).deadlineTicks = Now;
                Frontier.StepColumns(x.comp);
                Expect("f21", !decoy.Destroyed && Losses() == 1, "bad record consumed ordinary settlers");
                decoy.Disband();

                var defeated = LaunchDecoy(x, Frontier.ColumnMission, x.site);
                AddRecord(x, FrontierStatus.ColumnOut, defeated, x.site, Now);
                f.defeated = true;
                Frontier.StepColumns(x.comp);
                Expect("f21", defeated.Destroyed && Losses() == 2, "defeat did not record the loss");
                f.defeated = false;

                var late = LaunchDecoy(x, Frontier.ColumnMission, x.site);
                AddRecord(x, FrontierStatus.ColumnOut, late, x.site, Now).deadlineTicks = Now;
                late.Tile = x.site;
                Expect("f21", late.kind.Worker.ArrivedAtDestination(late) && Losses() == 3 && Find.WorldObjects.SettlementBaseAt(x.site) == null,
                    "an overdue arrival beat the daily check");
            }
            finally
            {
                f.defeated = false;
                log.RollbackAfter(last);
            }
            return null;
        }

        /// <summary>A deterministic empty legal site in the sender's 30-80 band (no ruin, no object, vanilla-valid):
        /// the registered-party cases need a site the ordinary search would not necessarily pick (it prefers ruins).</summary>
        private static PlanetTile EmptyBandSite(X x)
        {
            var grid = Find.WorldGrid;
            PlanetLayer surface = grid.Surface;
            var flood = new List<PlanetTile>(8192);
            Territory.PassableWithin(x.senderTile, Frontier.FloodSteps, flood);
            foreach (PlanetTile t in flood)
            {
                float d = grid.ApproxDistanceInTiles(x.senderTile, t);
                if (d < Frontier.MinTiles || d > Frontier.MaxTiles) continue;
                if (Find.WorldObjects.DestroyedSettlementAt(t) != null) continue;
                if (Find.WorldObjects.AnyWorldObjectAt(t) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)) continue;
                if (!Territory.CanFound(x.fs.faction, t)) continue;
                if (!TileFinder.IsValidTileForNewSettlement(t)) continue;
                return t;
            }
            return PlanetTile.Invalid;
        }

        /// <summary>A tile that holds a settlement of another faction (Settle rejects it: taken).</summary>
        private static PlanetTile TakenTile(X x)
        {
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s is { Destroyed: false } && s.Faction != null && s.Faction != x.fs.faction && Territory.LayerOf(s.Tile) == Find.WorldGrid.Surface)
                    return s.Tile;
            return PlanetTile.Invalid;
        }

        /// <summary>A surface tile well outside the sender's band (a decoy party's destination it cannot reach within the run).</summary>
        private static PlanetTile FarTile(PlanetTile from)
        {
            var grid = Find.WorldGrid;
            PlanetLayer surface = grid.Surface;
            var tiles = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(surface.Tiles);
            for (int id = surface.TilesCount - 1; id >= 0; id--)
            {
                PlanetTile t = new PlanetTile(id, surface);
                if (tiles[id].hilliness == Hilliness.Impassable || tiles[id].PrimaryBiome.impassable) continue;
                if (Find.WorldGrid.ApproxDistanceInTiles(from, t) >= Frontier.MaxTiles + 20f) return t;
            }
            return PlanetTile.Invalid;
        }

        private static int CountFrontier()
        {
            int n = 0;
            foreach (WorldParty p in WorldParty.All)
                if (p.kind == LWPartyDefOf.LW_Settlers && (p.mission == Frontier.ScoutMission || p.mission == Frontier.ColumnMission)) n++;
            return n;
        }

        private static IEnumerable<string> Finish()
        {
            if (!ran) return problems;
            Expect("f00", cases >= Expected, $"only {cases} of {Expected} cases ran");
            // M4: every skip is collected HERE and counted as a problem — including the ones the save-time seed
            // logs after Run ends — and f07's reload assertions are required unconditionally: a skipped seed
            // fails the run, it never suppresses the minimum.
            foreach (string note in skipNotes)
                problems.Add($"skipped part: {note}");
            Expect("f00", f07Assertions >= 8, $"f07 completed only {f07Assertions} of 8 assertions (the reload round trip must run)");
            return problems;
        }
    }
}