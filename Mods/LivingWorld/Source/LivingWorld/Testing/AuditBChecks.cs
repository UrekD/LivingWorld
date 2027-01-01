using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(WorldChecks), nameof(WorldChecks.Register))]
internal static class AuditBChecks
{
    private static readonly List<string> errors = new();
    private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
    private static string Selector => Environment.GetEnvironmentVariable("LW_AUDIT_SAVE");
    private static int injections, cases, attacker, defender, count, hits, target, tick;
    private static bool observe, entered;
    private static List<FactionState> Archive => Traverse.Create(Comp).Field("displacedFactionStates").GetValue<List<FactionState>>() ?? new();
    private static Dictionary<int, FactionState> Index => AccessTools.FieldRefAccess<LivingWorldComponent, Dictionary<int, FactionState>>("stateById")(Comp);
    private static void Check(bool ok, string error)
    {
        if (!ok) errors.Add(error);
    }

    private static void Postfix()
    {
        // The separate producer may start from a disposable stock save instead of the encounter plan.
        bool produce = AutoTest.Plan == "load" && !string.IsNullOrEmpty(Selector)
            && Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_FACTION_STATES") == "produce";
        if (AutoTest.Plan == "load" && Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_FACTION_STATES") is "verify1" or "verify2")
        {
            Log.Message($"[LivingWorld:test] audit B verify selector={Selector}");
            new Harmony("urekd.livingworld.test.duplicatewarnings").Patch(AccessTools.Method(typeof(LWLog), "Warning"),
                prefix: new HarmonyMethod(typeof(AuditBChecks), nameof(Warning)));
            return;
        }
        if (!produce && AutoTest.Plan != "auditfix") return;
        Log.Message($"[LivingWorld:test] audit B registered selector={Selector ?? "midpoint"}");
        if (string.IsNullOrEmpty(Selector))
        {
            // The windowed encounter plan exercises live ticks after landing.
            LivingWorldMod.Stored.historyYears = 0;
            new Harmony("urekd.livingworld.test.auditframes").Patch(AccessTools.DeclaredMethod(typeof(AutoTest), "RunTicks"),
                postfix: new HarmonyMethod(typeof(AuditBChecks), nameof(BatchTicks)));
            AutoTest.Hourly.Add(() =>
            {
                if (Find.TickManager.TicksGame / GenDate.TicksPerHour % 6 == 0)
                    Log.Message($"[LivingWorld:test] auditfix tick={Find.TickManager.TicksGame}");
            });
            AutoTest.BeforeSave.Insert(0, SeedDueSiege);
            AutoTest.AfterReload.Insert(0, Paused);
            new Harmony("urekd.livingworld.test.shadows").Patch(AccessTools.Method(typeof(LivingWorldComponent), "ExposeData"),
                prefix: new HarmonyMethod(typeof(AuditBChecks), nameof(Inject)));
            AutoTest.Checks.Add(() =>
            {
                Log.Message($"[LivingWorld:test] B1/B2/B3 cases={cases}/3 injections={injections} failures={errors.Count}");
                Check(cases == 3 && injections == 1, "B missing midpoint probes");
                return errors;
            });
        }
        // Register at run start so this destructive producer follows the ordinary end checks.
        else AutoTest.OnBegin.Add(() => AutoTest.Checks.Add(Produce));
    }

    private static readonly List<string> warnings = new();
    private static void Warning(string text) => warnings.Add(text);

    // Software rendering can take seconds per 80 ms tick slice. Reuse the normal driver
    // (including hourly hooks and UI cleanup) and yield for each scene change or long event.
    private static bool batching;
    private static void BatchTicks()
    {
        if (batching) return;
        batching = true;
        try
        {
            for (int i = 1; i < 24 && !AutoTest.TearingDown && !LongEventHandler.AnyEventNowOrWaiting
                && Find.TickManager.TicksGame - AutoTest.StartTick < AutoTest.Days * GenDate.TicksPerDay; i++)
                AutoTest.Update();
        }
        finally { batching = false; }
    }

    private static void SeedDueSiege()
    {
        var c = Comp;
        var from = c.activeSettlements.First(s => s.Active && s.Settlement.Faction.def.permanentEnemy);
        var town = c.activeSettlements.First(s => s.Active && Military.CanAttack(from.Settlement.Faction, s)
            && !Sieges.MapBusy(s.Settlement) && s.garrison > 50);
        int now = Find.TickManager.TicksGame;
        WorldParty band = null;
        for (int i = 0; i < 256; i++)
        {
            band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, from.Settlement.Faction, from.Settlement, town.Settlement);
            if ((now + 1 + band.HashOffset()) % 15 == 0) break;
            band.Destroy();
            band = null;
        }
        if (band == null) throw new InvalidOperationException("B1 SKIP no next-tick band");
        band.Tile = town.Settlement.Tile;
        band.strength = 1;
        band.siegeUntilTick = now - 1;
        band.siegeFactionId = town.Settlement.Faction.loadID;
        band.siegeEngagedTick = -1;
        attacker = band.Faction.loadID;
        defender = band.siegeFactionId;
        target = town.Settlement.ID;
        foreach (int id in new[] { attacker, defender })
        {
            var fs = c.ExistingStateFor(c.FactionById(id));
            fs.techProgress = .625f;
            fs.warWeariness = .25f;
            fs.treasury = id == attacker ? 700 : 1000;
        }
        count = c.factionStates.Count;
        Log.Message($"[LivingWorld:test] B1 seeded {attacker}/{defender} band={band.ID} next={now + 1}");
    }

    private static void Inject()
    {
        if (injections != 0 || Scribe.mode != LoadSaveMode.LoadingVars || Scribe.loader.curXmlParent?["factionStates"] is not XmlElement list) return;
        var winner = list.ChildNodes.Cast<XmlElement>().Single(x => x["factionId"]?.InnerText == attacker.ToString());
        foreach (int value in new[] { 117, 419 })
        {
            var shadow = (XmlElement)winner.CloneNode(true);
            shadow["treasury"].InnerText = value.ToString();
            shadow["techProgress"].InnerText = "0.125";
            list.InsertBefore(shadow, winner);
        }
        injections++;
    }

    private static void Paused()
    {
        var c = Comp;
        int found = c.factionStates.Count(fs => fs.faction != null && c.ExistingStateFor(fs.faction) == fs);
        Log.Message($"[LivingWorld:test] B1 paused indexed={found}/{count} active={c.factionStates.Count}");
        Check(found == count && !Traverse.Create(c).Field("indexesBuilt").GetValue<bool>(), $"B1 paused index {found}/{count}");
        cases++;
        var winner = c.ExistingStateFor(c.FactionById(attacker));
        Check(c.factionStates.Count == count && winner is { treasury: 700, techProgress: .625f } &&
              Archive.Select(x => x.treasury).SequenceEqual(new float[] { 117, 419 }) && Archive.All(x => x.techProgress == .125f),
            $"B3 active={c.factionStates.Count}/{count} archive={Archive.Count} indexed={winner?.treasury}");
        cases++;
        Inspect(false);
        cases++;
        // Separate from the normal round trip. A returning settler must not enrich a conqueror.
        var town = (Settlement)LivingWorldComponent.WorldObjectById(target);
        var life = town.GetComponent<CompSettlementLife>();
        float before = life.population;
        var party = WorldParty.Launch(LWPartyDefOf.LW_Settlers, c.FactionById(attacker), town, null);
        try
        {
            party.population = 37;
            new PartyWorker_Settlers().ArrivedHome(party);
            Check(life.population == before, $"A settlers gave foreign town {life.population - before}");
        }
        finally { life.population = before; party.Destroy(); }
        Log.Message($"[LivingWorld:test] B1/B2/B3 paused cases={cases}/3 injections={injections} failures={errors.Count} {string.Join(", ", errors)}");
    }

    private static void Inspect(bool prepared)
    {
        using var random = Rand.Block(178);
        var c = Comp;
        var town = Find.WorldObjects.Settlements.First(s => s.GetComponent<CompSettlementLife>() is { Active: true, famineDays: 0, hunger: <= .2f }
            && !s.Faction.HostileTo(Faction.OfPlayer) && s.Faction.HasGoodwill && !s.Faction.defeated
            && c.ExistingStateFor(s.Faction)?.rulerTraits.Count > 0 && Find.GoodwillSituationManager.GetMaxGoodwill(s.Faction) >= 25
            && Find.WorldReachability.CanReach(Neighbourhood.Home.Tile, s.Tile)
            && VisitorStories.StoryOf(c, s) is HomeStory.None or HomeStory.Fair or HomeStory.Thriving or HomeStory.War or HomeStory.PeopleAtWar);
        var f = town.Faction;
        var original = c.factionStates.ToList();
        var living = c.livingStates.ToList();
        var saved = new Dictionary<int, FactionState>(Index);
        var relationship = f.RelationWith(Faction.OfPlayer);
        int goodwill = relationship.baseGoodwill;
        var leader = f.leader;
        var tech = Abroad.TestColonyTech;
        var state = saved[f.loadID];
        var position = original.IndexOf(state);
        var livingPosition = living.IndexOf(state);
        // Freeze values, not references to mutable rows.
        object[] Snapshot() => c.factionStates.Select(x => (object)(x.factionId, x.treasury, x.techBonus, x.techProgress,
            x.warWeariness, x.house, x.rulerThingId, x.goal, x.goalProgress, x.capitalFellTick, x.retiredYear,
            string.Join(",", x.rulerFriends), string.Join(",", x.rulerTraits.Select(t => t.defName)))).ToArray();
        Pawn visitor = null;
        Figure merchant = null;
        ulong Stream() => Traverse.Create(typeof(Rand)).Property("StateCompressed").GetValue<ulong>();
        try
        {
            relationship.baseGoodwill = 25;
            Abroad.TestColonyTech = (TechLevel)((int)KnowHow.Effective(f) - 1);
            if (prepared)
            {
                Check(c.preparedForRemoval && !c.tributaries.Any(r => r.Live), "B2 not prepared or clients still active");
                var map = Neighbourhood.Home;
                visitor = PawnGenerator.GeneratePawn(new PawnGenerationRequest(f.RandomPawnKind(), f,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                GenSpawn.Spawn(visitor, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                Check(visitor.Faction == f && visitor.RaceProps.Humanlike, "B2 wrong visitor");
                merchant = new Figure { id = -1, pawn = visitor, visits = 2, factionId = f.loadID,
                    role = FigureRole.Merchant, homeId = town.ID, homeName = town.Label };
                f.leader = visitor;
                Reads();
                var before = Snapshot();
                LivingWorldMod.ReEnable(c);
                Check(!c.preparedForRemoval && before.SequenceEqual(Snapshot()), "B2 re-enable altered faction states");
            }
            Reads();

            void Reads()
            {
                foreach (bool missing in new[] { false, true })
                {
                    if (missing)
                    {
                        c.factionStates.Remove(state);
                        c.livingStates.Remove(state);
                        Index.Remove(f.loadID);
                    }
                    string phase = $"prepared={c.preparedForRemoval} missing={missing}";
                    var before = Snapshot();
                    ulong stream = Stream();
                    if (visitor != null)
                    {
                        var ruler = PawnInspect.ExtraLines(visitor);
                        Check(missing ? ruler == null : !string.IsNullOrEmpty(ruler), $"B2 leader {phase}");
                        c.figures.Add(merchant);
                        var lines = PawnInspect.ExtraLines(visitor);
                        Check(lines?.Contains(town.Label) == true && lines.Contains(merchant.RoleLabel, StringComparison.OrdinalIgnoreCase), $"B2 merchant {phase}");
                        c.figures.Remove(merchant);
                    }
                    var story = VisitorStories.StoryOf(c, town);
                    Check(story is HomeStory.None or HomeStory.Fair or HomeStory.Thriving or HomeStory.War or HomeStory.PeopleAtWar, $"B2 early story {story}");
                    var offer = Abroad.Offer(town);
                    var command = town.GetComponent<CompSettlementLife>().GetGizmos().OfType<Command_Action>()
                        .SingleOrDefault(g => g.defaultLabel == "LW_Abroad_Gizmo".Translate().Resolve());
                    bool enabled = !c.preparedForRemoval && !missing;
                    Check(enabled ? offer.kind == AbroadKind.Learn && offer.gap == 1 && offer.cannot == null
                        : offer.kind == AbroadKind.None && offer.cannot == "LW_Abroad_Off".Translate().Resolve(),
                        $"B2 offer {phase} {offer.kind} {offer.cannot}");
                    Check(command != null && command.Disabled == !enabled, $"B2 gizmo {phase}");
                    Check(before.SequenceEqual(Snapshot()) && stream == Stream() && Index.ContainsKey(f.loadID) == !missing,
                        $"B2 paused reads {phase} {before.Length}->{c.factionStates.Count}");
                    Log.Message($"[LivingWorld:test] B2 {phase} visitors={(visitor != null ? 2 : 0)} offer={offer.kind} disabled={command?.Disabled}");
                    if (missing)
                    {
                        c.factionStates.RemoveAll(x => x.factionId == f.loadID);
                        c.livingStates.RemoveAll(x => x.factionId == f.loadID);
                        c.factionStates.Insert(position, state);
                        if (livingPosition >= 0) c.livingStates.Insert(livingPosition, state);
                        Index[f.loadID] = state;
                    }
                }
            }
        }
        finally
        {
            Abroad.TestColonyTech = tech;
            f.leader = leader;
            if (merchant != null) c.figures.Remove(merchant);
            if (visitor != null)
            {
                if (visitor.Spawned) visitor.DeSpawn();
                visitor.Discard(silentlyRemoveReferences: true);
            }
            relationship.baseGoodwill = goodwill;
            c.factionStates.Clear();
            c.factionStates.AddRange(original);
            c.livingStates.Clear();
            c.livingStates.AddRange(living);
            Index.Clear();
            foreach (var pair in saved) Index.Add(pair.Key, pair.Value);
        }
    }

    // Keep the original producer file beside LivingWorldAutotest.rws on both passes.
    private static XmlDocument Read(string name)
    {
        var doc = new XmlDocument();
        doc.Load(GenFilePaths.FilePathForSavedGame(name));
        return doc;
    }

    private static XmlElement World(XmlDocument doc) => (XmlElement)doc.SelectSingleNode("//factionStates/..");

    private static XmlElement Save(string name)
    {
        string path = GenFilePaths.FilePathForSavedGame(name);
        if (File.Exists(path)) throw new IOException("Use fresh private save data for " + name);
        GameDataSaveLoader.SaveGame(name);
        var doc = Read(name);
        if (doc.SelectSingleNode("//factionStates") == null) throw new IOException("Missing faction states");
        Log.Message($"[LivingWorld:test] wrote {name} rows={doc.SelectNodes("//factionStates/li").Count}");
        return World(doc);
    }

    private static IEnumerable<string> Produce()
    {
        Comp.RebuildIndexes(false);
        switch (Selector)
        {
            case "B1": SeedDueSiege(); break;
            case "RoadLive": case "RoadPrepared":
                if (Selector == "RoadPrepared") LivingWorldMod.PrepareForRemoval();
                SeedShared();
                break;
            case "B2": case "B2Stale":
                KnowHow.TestPendingSplits = new() { Comp.factionStates.First().factionId };
                LivingWorldMod.PrepareForRemoval();
                Check(Comp.preparedForRemoval && KnowHow.TestPendingSplits.Count == 0, "G2 Prepare kept queue");
                if (Selector == "B2Stale")
                {
                    Comp.pendingSplits.Add(Comp.factionStates.First().factionId);
                    Comp.contexts.Add(new IncidentContext { id = Comp.NextId(), kind = ContextKind.Visit, lordId = int.MaxValue });
                }
                break;
            case "B3Cancel": case "B3Deliver": case "B3Prepare": Fund(); break;
            default: throw new ArgumentException(Selector);
        }
        var fixture = Save(Selector);
        if (Selector.StartsWith("B3") || Selector.StartsWith("Road"))
        {
            // Start the producer from the released save. Carry its schema and absent keys
            // through the fixture write, before the verifier ever sees the file.
            var stock = World(Read("LivingWorldAutotest"));
            foreach (string key in new[] { "lw_displacedFactionStates", "lw_pendingSplits" })
            {
                if (stock[key] != null || fixture[key]?.HasChildNodes == true)
                    throw new InvalidOperationException($"Expected clean v0.2.0 input, found {key}");
                if (fixture[key] != null) fixture.RemoveChild(fixture[key]);
            }
            Check(stock["schema"]?.InnerText == "1", "Expected released schema 1");
            fixture["schema"].InnerText = "1";
            fixture.OwnerDocument.Save(GenFilePaths.FilePathForSavedGame(Selector));
        }
        if (Selector == "B1")
        {
            // At strength one against a defended town the band loses for every combat roll.
            using var random = Rand.Block(312);
            Sieges.Step(WorldParty.All.Single(x => x.Besieging && x.strength == 1), Find.TickManager.TicksGame + 1);
            CheckBattle();
        }
        // Same live index, obligations and map before any load or migration.
        if (Selector.StartsWith("B3")) Close(false, control: true);
        return errors;
    }

    internal static void Verify(bool second)
    {
        string output = second ? "AuditPass2" : "AuditPass1";
        var c = Comp;
        Check(c.factionStates.All(x => x.faction == null || c.ExistingStateFor(x.faction) == x), "B1 incomplete paused index");
        switch (Selector)
        {
            case "B1":
                var source = Read(Selector);
                var band = (XmlElement)source.SelectSingleNode("//li[siegeFaction and strength='1']");
                defender = int.Parse(band["siegeFaction"].InnerText);
                attacker = int.Parse(World(source).SelectSingleNode("factionStates/li[techProgress='0.625' and treasury='700']/factionId").InnerText);
                target = int.Parse(band["destinationId"].InnerText);
                count = World(source)["factionStates"].ChildNodes.Count;
                if (second) CheckBattle();
                tick = Find.TickManager.TicksGame + 1;
                observe = true;
                var h = new Harmony("urekd.livingworld.test.firstbattle");
                h.Patch(AccessTools.Method(typeof(Battle), "Resolve"), prefix: new HarmonyMethod(typeof(AuditBChecks), nameof(BattleStarted)));
                h.Patch(AccessTools.Method(typeof(LivingWorldComponent), "WorldComponentTick"), prefix: new HarmonyMethod(typeof(AuditBChecks), nameof(ComponentStarted)));
                AutoTest.Hourly.Insert(0, () =>
                {
                    if (!observe) return;
                    observe = false;
                    Check(hits == (second ? 0 : 1) && entered && Find.TickManager.TicksGame == tick && c.factionStates.Count == count,
                        $"B1 hits={hits} entered={entered} tick={Find.TickManager.TicksGame}/{tick} states={c.factionStates.Count}/{count}");
                    CheckBattle();
                    Save(output);
                });
                break;
            case "B2": case "B2Stale":
                var input = World(Read("LivingWorldAutotest"));
                int stale = !second && Selector == "B2Stale" ? 1 : 0;
                Check(input.SelectNodes("lw_pendingSplits/li").Count == stale && input.SelectNodes("contexts/li").Count == stale,
                    $"B2 wrong prepared input, expected {stale} stale entries");
                Check(c.preparedForRemoval && c.contexts.Count == 0 && KnowHow.TestPendingSplits.Count == 0,
                    $"B2 prepared cleanup contexts={c.contexts.Count} splits={KnowHow.TestPendingSplits.Count}");
                if (!second) Save(output);
                Inspect(true);
                break;
            case "stock": break;
            case "RoadLive": case "RoadPrepared": CheckRoads(second); break;
            case "B3Cancel": case "B3Deliver": case "B3Prepare": Close(second); break;
            case "B4": case "B4False":
                Check(Find.TickManager.TicksGame < GenDate.TicksPerDay && LivingWorldMod.Stored.historyYears > 0 &&
                    c.historyDone == (Selector == "B4"), $"B4 {Selector} historyDone={c.historyDone}");
                break;
            default: Check(false, $"B verify unknown selector '{Selector}'"); break;
        }
        if (!observe && (second || Selector is not ("B2" or "B2Stale")))
        {
            var result = Save(output);
            if (Selector == "stock" || Selector?.StartsWith("B3") == true) CheckRows(result, second);
        }
        if (Selector == "RoadPrepared" && !second)
        {
            LivingWorldMod.ReEnable(c);
            CheckShared(true);
        }
        AutoTest.Checks.Add(() =>
        {
            Check(!observe, "B1 missed first tick");
            Log.Message($"[LivingWorld:test] {Selector} {output} hits={hits} failures={errors.Count}");
            return errors;
        });
    }

    private static void BattleStarted(Faction attacker, CompSettlementLife target)
    {
        if (!observe || attacker.loadID != AuditBChecks.attacker || target.Settlement.ID != AuditBChecks.target) return;
        Check(!entered && Find.TickManager.TicksGame == tick, "B1 unexpected battle order");
        hits++;
    }

    private static void ComponentStarted() { if (observe) entered = true; }

    private static void CheckBattle()
    {
        foreach (var (id, treasury, wear) in new[] { (attacker, 700, .29f), (defender, 1000, .26f) })
            Check(Comp.factionStates.Count(x => x.factionId == id && x.techProgress == .625f && x.treasury == treasury && Math.Abs(x.warWeariness - wear) < .0001f) == 1,
                $"B1 lost battle progress T={treasury} wear={wear}");
    }

    private static void SeedShared()
    {
        var st = Comp.roadState;
        var route = st.routes.Last();
        if (route.claimed.Count < 2 || route.next < 2) throw new InvalidOperationException("R1 SKIP need two paid links");
        long key = Roads.EdgeKey(route.tiles[0], route.tiles[1]);
        var edge = st.Edge(key);
        if (edge == null || edge.player || !route.claimed.Remove(key) || !edge.claims.Remove(route.id))
            throw new InvalidOperationException("R1 SKIP first link was not paid");
        var payer = new RoadRoute { id = Comp.NextId(), state = RouteState.Finished, def = edge.written,
            factionId = route.factionId, builderId = route.builderId, otherId = -1,
            tiles = route.tiles.Take(2).ToList(), next = 1, changed = 1, claimed = new() { key } };
        st.Add(payer);
        edge.claims.Add(payer.id);
        CheckShared(false);
    }

    // A copy of the released save, with a second route crossing the first paid edge for free.
    // On the live path let the payer release it, then prove a current save respects that gap.
    private static void CheckRoads(bool second)
    {
        bool prepared = Selector == "RoadPrepared";
        Check(Comp.preparedForRemoval == prepared, "R1 wrong prepared state");
        CheckShared(!prepared, released: !prepared && second);
        if (prepared)
        {
            if (!second) return;
            LivingWorldMod.ReEnable(Comp);
            CheckShared(true);
        }
        else if (!second)
        {
            var st = Comp.roadState;
            var payer = st.routes[^1];
            payer.decaying = true;
            Roads.DecayDue(st, new List<RoadRoute> { payer });
            CheckShared(true, released: true);
        }
    }

    private static void CheckShared(bool shared, bool released = false)
    {
        var st = Comp.roadState;
        var payer = st.routes[^1];
        var route = st.routes[^2];
        long key = Roads.EdgeKey(payer.tiles[0], payer.tiles[1]);
        var edge = st.Edge(key);
        Check(edge != null && edge.WrittenDef == Roads.RoadBetween(payer.tiles[0], payer.tiles[1])
            && payer.decaying == released && edge.claims.Count(i => i == payer.id) == (released ? 0 : 1)
            && payer.claimed.Contains(key) == !released
            && edge.claims.Count(i => i == route.id) == (shared ? 1 : 0)
            && route.claimed.Count(k => k == key) == (shared ? 1 : 0),
            $"R1 shared={shared} payer decaying={payer.decaying} claims={edge?.claims.Count}");
        Log.Message($"[LivingWorld:test] R1 prepared={Comp.preparedForRemoval} edge={key} payer={payer.id} route={route.id} claims={edge?.claims.Count}");
    }

    private static void CheckRows(XmlElement result, bool second)
    {
        var original = World(Read(Selector));
        Check(original["lw_displacedFactionStates"] == null && original["lw_pendingSplits"] == null, "B3 expected legacy input");
        var rows = original["factionStates"].ChildNodes.Cast<XmlElement>().ToArray();
        var groups = rows.GroupBy(x => x["factionId"].InnerText).ToArray();
        var winners = groups.Select(g => g.Last()).ToHashSet();
        var expected = groups.Where(g => g.Count() > 1 && !second).Select(g =>
            $"Kept the active record for faction {g.Key} and archived {g.Count() - 1} older records.").ToList();
        Check("LW_Audit_DuplicateState".CanTranslate(), "B3 duplicate warning key missing");
        var actual = warnings.Where(w => w.StartsWith("Kept the active record for faction ")).ToList();
        Check(expected.Count == actual.Count && expected.All(w => actual.Count(a => a.StartsWith(w)) == 1),
            $"B3 warnings={actual.Count}/{expected.Count}");
        Check(rows.Where(x => !winners.Contains(x)).Select(x => x.OuterXml)
            .SequenceEqual(result.SelectNodes("lw_displacedFactionStates/li").Cast<XmlElement>().Select(x => x.OuterXml)), "B3 archive changed");
        if (Selector is "B3Cancel" or "B3Prepare")
            foreach (var row in winners.Where(x => x["house"]?.InnerText.StartsWith("Winner") == true))
                row["treasury"].InnerText = (int.Parse(row["treasury"].InnerText) + 300).ToString();
        Check(rows.Where(winners.Contains).Select(x => x.OuterXml)
            .SequenceEqual(result["factionStates"].ChildNodes.Cast<XmlElement>().Select(x => x.OuterXml)), "B3 survivor order or fields changed");
        Log.Message($"[LivingWorld:test] {Selector} original={rows.Length} survivors={winners.Count} archive={Archive.Count} warnings={actual.Count}");
    }

    // Four independent payers in each disposable file. Even slots fund the last record,
    // odd slots fund the first before a second balance of 1000 becomes authoritative.
    private static void Fund()
    {
        var c = Comp;
        // The released normal plan may already have funded an order. Refund it
        // before installing the four controlled opening balances.
        foreach (var existing in c.figures) Commissions.End(existing);
        Check(c.figures.All(f => f.commissionPrice == 0) && c.bounties.Count == 0, "B3 pre-existing reserve");
        var payers = c.factionStates.Where(x => x.faction?.leader is { Dead: false } && x.settlements.Any(t => t.Active)
            && !x.faction.defeated && !x.faction.def.permanentEnemy).Take(4).ToList();
        if (payers.Count != 4) throw new InvalidOperationException("B3 SKIP need four payers");
        var restore = NoticesChecks.SnapshotTributePresentation();
        try
        {
            for (int i = 0; i < 4; i++)
            {
                var fs = payers[i];
                var f = fs.faction;
                var town = fs.settlements.First(t => t.Active).Settlement;
                var figure = new Figure { id = c.NextId(), factionId = f.loadID, homeId = town.ID, homeName = town.Label,
                    pawn = f.leader, role = i < 2 ? FigureRole.Merchant : FigureRole.Warlord, name = f.leader.LabelShort };
                c.figures.Add(figure);
                void Reserve()
                {
                    if (i < 2) Commissions.Accept(new ChoiceLetter_Commission { figureId = figure.id, thing = ThingDefOf.Steel, count = 1, price = 300 });
                    else Bounties.Post(figure, f, 300);
                    Check(c.StateFor(f).treasury == 700, $"B3 debit slot={i}");
                }
                fs.treasury = 1000;
                fs.house = $"First{i}";
                fs.techProgress = .125f;
                if (i % 2 == 1) Reserve();
                c.factionStates.Add(new FactionState { factionId = f.loadID, treasury = 119, house = $"Middle{i}" });
                var winner = new FactionState { factionId = f.loadID, house = $"Winner{i}", treasury = 1000,
                    techProgress = .75f, capitalFellTick = 4567, retiredYear = 77, pendingOldHouse = $"Old{i}" };
                c.factionStates.Add(winner);
                c.RebuildIndexes(false);
                Check(c.StateFor(f) == winner && c.ExistingStateFor(f) == winner, $"B3 wrong indexed payer {i}");
                if (i % 2 == 0) Reserve();
            }
            if (Commissions.CountOn(Neighbourhood.Home, ThingDefOf.Steel) < 2)
            {
                var steel = ThingMaker.MakeThing(ThingDefOf.Steel);
                steel.stackCount = 2;
                GenPlace.TryPlaceThing(steel, DropCellFinder.TradeDropSpot(Neighbourhood.Home), Neighbourhood.Home, ThingPlaceMode.Near);
            }
        }
        finally { restore(); }
    }

    private static void Close(bool second, bool control = false)
    {
        var c = Comp;
        bool deliver = Selector == "B3Deliver";
        bool prepare = Selector == "B3Prepare";
        var map = Neighbourhood.Home;
        var winners = Enumerable.Range(0, 4).Select(i => c.factionStates.Single(x => x.house == $"Winner{i}")).ToArray();
        for (int i = 0; i < winners.Length; i++)
        {
            var fs = winners[i];
            var shadows = (control ? c.factionStates : Archive).Where(x => x != fs && x.factionId == fs.factionId).ToArray();
            Check(shadows.Length == 2 && shadows[0].house == $"First{i}" && shadows[0].techProgress == .125f &&
                shadows[0].treasury == (i % 2 == 0 ? 1000 : 700) && shadows[1].treasury == 119 &&
                shadows[1].house == $"Middle{i}" && c.factionStates.Count(x => x.factionId == fs.factionId) == (control ? 3 : 1) &&
                c.ExistingStateFor(fs.faction) == fs && fs.techProgress == .75f && fs.capitalFellTick == 4567 &&
                fs.retiredYear == 77 && fs.pendingOldHouse == $"Old{i}", $"B3 slot {i} archive={shadows.Length} or progress");
        }
        var original = Read(Selector);
        var world = World(original);
        int Original(ThingDef def) => original.SelectNodes($"//maps/li/things/*[def='{def.defName}'] | //maps/li/things/*[contains(@Class,'Skyfaller') or contains(@Class,'DropPod')]//*[def='{def.defName}']")
            .Cast<XmlElement>().Sum(t => int.Parse(t["stackCount"]?.InnerText ?? "1"));
        int Physical(ThingDef def) => map.listerThings.ThingsOfDef(def).Sum(x => x.stackCount)
            + map.listerThings.AllThings.OfType<Skyfaller>().SelectMany(p => ThingOwnerUtility.GetAllThingsRecursively(p))
                .Where(x => x.def == def).Sum(x => x.stackCount);
        int Steel() => Physical(ThingDefOf.Steel);
        int Silver() => Physical(ThingDefOf.Silver);
        int Reserve(int id) => c.figures.Where(x => x.factionId == id).Sum(x => x.commissionPrice)
            + c.bounties.Where(x => x.posterId == id).Sum(x => x.reward);
        int steel = Steel(), silver = Silver();
        int paidBefore = silver - Original(ThingDefOf.Silver);
        float opening = winners.Sum(x => x.treasury + Reserve(x.factionId)) + paidBefore;
        Check(opening == 4600, $"B3 opening treasury + reserves + physical payout = {opening}");
        int takenBefore = Original(ThingDefOf.Steel) - steel;
        Check(paidBefore == (second && deliver ? 1200 : 0) && takenBefore == (second && deliver ? 2 : 0),
            $"B3 reloaded silver={silver} steel={steel} prior paid={paidBefore} taken={takenBefore}");
        for (int i = 0; i < winners.Length; i++)
        {
            var fs = winners[i];
            int total = i % 2 == 0 ? 1000 : 1300;
            int reserve = Reserve(fs.factionId);
            var record = (XmlElement)world.SelectSingleNode(i < 2
                ? $"figures/li[faction='{fs.factionId}' and commissionPrice='300']"
                : $"lw_bounties/li[poster='{fs.factionId}' and reward='300']");
            if (record == null) throw new InvalidOperationException($"B3 missing obligation for slot {i}");
            int obligation = int.Parse(record[i < 2 ? "commissionId" : "id"].InnerText);
            int figureId = int.Parse(record[i < 2 ? "id" : "figure"].InnerText);
            int matches = i < 2
                ? c.figures.Count(x => x.id == figureId && x.factionId == fs.factionId && x.commissionId == obligation &&
                    x.commissionDef == ThingDefOf.Steel && x.commissionCount == 1 && x.commissionPrice == 300)
                : c.bounties.Count(x => x.id == obligation && x.posterId == fs.factionId && x.figureId == figureId && x.reward == 300);
            Check(obligation > 0 && matches == (second ? 0 : 1), $"B3 slot {i} obligation={obligation} matches={matches}");
            int indexed = int.Parse(world.SelectSingleNode($"factionStates/li[house='Winner{i}']/treasury").InnerText);
            Check(reserve == (second ? 0 : 300) && fs.treasury == (second && !deliver ? total : indexed),
                $"B3 slot={i} opening T={fs.treasury} R={reserve}");
            if (prepare) continue;
            int paid = Silver();
            if (i < 2)
            {
                var figure = c.figures.Single(x => x.id == figureId);
                var order = new ChoiceLetter_Commission { figureId = figure.id, orderId = obligation, thing = ThingDefOf.Steel,
                    count = 1, price = 300, delivery = true };
                if (deliver) CommissionChecks.While(figure, map, () => { Commissions.Accept(order); Commissions.Accept(order); });
                else { Commissions.End(figure); Commissions.End(figure); }
            }
            else
            {
                var bounty = c.bounties.SingleOrDefault(x => x.posterId == fs.factionId) ?? new Bounty { id = obligation, figureId = figureId, posterId = fs.factionId, reward = 300 };
                if (deliver) { Bounties.TryPay(bounty); Bounties.TryPay(bounty); }
                else { Bounties.End(bounty, BountyEnd.Off); Bounties.End(bounty, BountyEnd.Off); }
            }
            Check(Silver() - paid == (deliver && !second ? 300 : 0), $"B3 slot {i} payout={Silver() - paid}");
        }
        if (prepare)
        {
            LivingWorldMod.PrepareForRemoval();
            Check(c.preparedForRemoval, "B3 Prepare refused");
            LivingWorldMod.ReEnable(c);
        }
        for (int i = 0; i < winners.Length; i++)
        {
            var fs = winners[i];
            Check(Reserve(fs.factionId) == 0 && fs.treasury == (i % 2 == 0 ? 1000 : 1300) - (deliver ? 300 : 0),
                $"B3 slot {i} closing T={fs.treasury} R={Reserve(fs.factionId)}");
        }
        Check(winners.Sum(x => x.treasury) + paidBefore + Silver() - silver == opening, "B3 conservation after closure");
        Check(Silver() - silver == (deliver && !second ? 1200 : 0) && steel - Steel() == (deliver && !second ? 2 : 0), "B3 goods/silver");
        Log.Message($"[LivingWorld:test] {Selector} control={control} T={string.Join(",", winners.Select(x => x.treasury))} silver={Silver()} steel={Steel()} P={Silver()-silver} goods={steel-Steel()} prior={paidBefore}/{takenBefore} archive={Archive.Count}");
    }
}
