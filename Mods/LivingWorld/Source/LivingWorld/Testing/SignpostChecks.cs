using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Plan "signposts": every line of UI/Signposts.cs once where it is shown and once for each thing that takes it away.</summary>
internal static class SignpostChecks
{
    private static readonly List<string> problems = new();
    private static int cases;
    private static bool finished;

    internal static void Register()
    {
        if (AutoTest.Plan != "signposts") return;
        AutoTest.OnBegin.Add(Run);
        AutoTest.Checks.Add(() =>
        {
            Expect(finished, "the cases did not run to the end");
            Log.Message($"[LivingWorld:test] signposts: {cases} checks, {problems.Count} problems");
            return problems;
        });
    }

    private static void Expect(bool ok, string message)
    {
        cases++;
        if (!ok) problems.Add("signposts: " + message);
    }

    private static void Shown(string line, string what) =>
        Expect(!line.NullOrEmpty() && !line.Contains("LW_") && !line.Contains('{'), $"{what}: no line, or a raw one: {line ?? "null"}");

    private static void Gone(string line, string what) => Expect(line == null, $"{what}: still shown: {line}");

    private static void Run()
    {
        foreach (Action<Stage> run in new Action<Stage>[] { Words, Hire, Storyteller, Gates, GatesAfterMeals, Meals, Family, Free, Feud, Rise, Trade })
        {
            try
            {
                using var stage = new Stage();
                run(stage);
                Log.Message($"[LivingWorld:test] signposts {run.Method.Name}: done, {problems.Count} problems so far");
            }
            catch (Exception e) { problems.Add($"signposts: {run.Method.Name} threw {e}"); }
        }
        finished = true;
    }

    /// <summary>What a case changed, taken back in the opposite order.</summary>
    private sealed class Stage : IDisposable
    {
        private readonly Stack<Action> undo = new();
        internal void Undo(Action restore) => undo.Push(restore);

        public void Dispose()
        {
            while (undo.TryPop(out Action restore))
            {
                try { restore(); }
                catch (Exception e) { problems.Add("signposts: cleanup threw " + e); }
            }
        }
    }

    // ---- Cases ----

    private static void Words(Stage _)
    {
        var keys = LanguageDatabase.activeLanguage.keyedReplacements.Keys.Where(k => k.StartsWith("LW_Sign_")).ToList();
        Expect(keys.Count == 11, $"{keys.Count} lines, not 11");
        foreach (string key in keys.Concat(new[] { "LW_Grey_Known", "LW_Grey_KnownFar" }))
        {
            int words = key.Translate().RawText.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length;
            Expect(words is > 0 and <= 20, $"{key} has {words} words");
        }
        Shown("LW_Sign_Letters".Translate().Resolve(), "letters setting");
    }

    private static void Hire(Stage stage)
    {
        Faction enemy = Enemy(stage.Undo);
        Shown(Signposts.Hire(enemy), "an enemy somebody would march on");
        LivingWorldSettings s = LivingWorldMod.Stored;
        bool on = s.hireWarBands;
        stage.Undo(() => s.hireWarBands = on);
        s.hireWarBands = false;
        Gone(Signposts.Hire(enemy), "hiring switched off");
        s.hireWarBands = true;
        Relation(stage.Undo, enemy, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
        Gone(Signposts.Hire(enemy), "peace with the target");
    }

    private static void Storyteller(Stage _)
    {
        Shown(Signposts.Storyteller(StorytellerDefOf.Cassandra), "another storyteller");
        Gone(Signposts.Storyteller(Reeve.Def), "The Reeve already tells the story");
        Gone(Signposts.Storyteller(null), "no storyteller");
    }

    private static void Gates(Stage stage)
    {
        CompSettlementLife town = Sick(stage, LivingWorldComponent.Instance.activeSettlements.First(s => s.Active && s.Settlement.Spawned && !s.Settlement.Faction.IsPlayer));
        Shown(Signposts.Gates(town), "gates shut against plague");
        town.sickSince = SimClock.Now;
        Gone(Signposts.Gates(town), "plague with open gates");
        town.sickKind = SickKind.None;
        Gone(Signposts.Gates(town), "a healthy town");
    }

    private static void GatesAfterMeals(Stage stage)
    {
        if (!ModsConfig.AnomalyActive) return;
        LivingWorldSettings set = LivingWorldMod.Stored;
        bool on = set.anomalyTowns;
        stage.Undo(() => set.anomalyTowns = on);
        set.anomalyTowns = true;
        CompSettlementLife town = Sick(stage, LivingWorldComponent.Instance.activeSettlements.First(s => s.Active && s.Settlement.Spawned && !s.Settlement.Faction.IsPlayer));
        string plague = Signposts.Gates(town);
        var was = (town.greyUntil, town.foodBanUntil, town.foodBanAllowsPurchases);
        stage.Undo(() => (town.greyUntil, town.foodBanUntil, town.foodBanAllowsPurchases) = was);
        town.foodBanUntil = SimClock.Now + 20 * GenDate.TicksPerDay;
        string banned = Signposts.Gates(town);
        Shown(banned, "plague and a food ban");
        // With a ban no food is traded, so the line of the plague would promise too much.
        Expect(banned != plague && banned.EndsWith(GreyOutbreak.BanLine(town)) && !banned.Contains(plague), $"plague and a food ban: {banned}");
        town.greyUntil = SimClock.Now + 6 * GenDate.TicksPerDay;
        string outbreak = Signposts.Gates(town);
        Shown(outbreak, "gates shut after an outbreak");
        Expect(outbreak != banned && outbreak.EndsWith(GreyOutbreak.BanLine(town)), $"an outbreak reads like a plague: {outbreak}");
        town.sickKind = SickKind.None;
        town.greyUntil = 0;
        Gone(Signposts.Gates(town), "a food ban with open gates");
    }

    private static void Meals(Stage stage)
    {
        CompSettlementLife town = AgencyChecks.TradeMemoryFixture.FindTown() ?? throw new InvalidOperationException("no town to trade with");
        Settlement at = town.Settlement;
        string near = "LW_Grey_Known".Translate(at.Label.Named("TOWN")).Resolve(), far = "LW_Grey_KnownFar".Translate(at.Label.Named("TOWN")).Resolve();
        Expect(!GreyOutbreak.CanReach(at), "the colony has a radio or a caravan there already");
        Expect(near != far && GreyOutbreak.KnownText(at) == far, "without a radio or a caravan the message names a button that is off");
        using (new AgencyChecks.TradeMemoryFixture(town))
            Expect(GreyOutbreak.KnownText(at) == near, "with a caravan there the message does not name the button");
    }

    private static void Family(Stage stage)
    {
        var (child, parent) = Parent(stage.Undo);
        string line = Signposts.Family(child);
        Shown(line, "a parent who can be invited");
        Expect(line != null && line.Contains(parent.name) && PawnInspect.ExtraLines(child).Contains(line), "the colonist's pane does not hold the line: " + line);
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        comp.invitation = new Invitation { figureId = parent.id };
        Gone(Signposts.Family(child), "an invitation is open");
        comp.invitation = null;
        LivingWorldMod.Stored.figures = false;
        Gone(Signposts.Family(child), "figures switched off");
        LivingWorldMod.Stored.figures = true;
        Relation(stage.Undo, parent.pawn.Faction, Faction.OfPlayer, FactionRelationKind.Hostile, -80);
        Gone(Signposts.Family(child), "the parent's people are enemies");
    }

    private static void Free(Stage stage)
    {
        CompSettlementLife life = LivingWorldComponent.Instance.activeSettlements.First(s => s.Active && s.Settlement.Spawned && !s.Settlement.Faction.IsPlayer
            && !s.Settlement.Faction.def.permanentEnemy && !Sickness.Shut(s));
        Settlement town = life.Settlement;
        Pawn captive = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
        stage.Undo(() => Forget(captive));
        Relation(stage.Undo, town.Faction, Faction.OfPlayer, FactionRelationKind.Hostile, -80);
        Shown(Signposts.Free(captive, town), "a captive in an enemy town");
        Sick(stage, life);
        Gone(Signposts.Free(captive, town), "the gates are shut");
        life.sickKind = SickKind.None;
        Relation(stage.Undo, town.Faction, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
        Gone(Signposts.Free(captive, town), "the town is no enemy");
    }

    private static void Feud(Stage stage)
    {
        Figure avenger = Avenger(stage.Undo);
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Faction people = comp.FactionById(avenger.factionId);
        string line = Signposts.Feud(people);
        Shown(line, "a feud with people who receive envoys");
        Expect(OpenMatters.Build(GenTicks.TicksGame).Any(m => m.kind == MatterKind.Feud && m.due == line), "the feud's row on the Region page does not hold the line");
        FactionState fs = comp.ExistingStateFor(people);
        int envoy = fs.lastPlayerEnvoyTick;
        stage.Undo(() => fs.lastPlayerEnvoyTick = envoy);
        fs.lastPlayerEnvoyTick = GenTicks.TicksGame;
        Gone(Signposts.Feud(people), "an envoy was there a moment ago");
        fs.lastPlayerEnvoyTick = envoy;
        avenger.avenges = null;
        Gone(Signposts.Feud(people), "no feud");
    }

    private static void Rise(Stage stage)
    {
        var fixture = new RisingChecks.Fixture();
        stage.Undo(fixture.Dispose);
        string line = Signposts.Back(fixture.Town);
        Shown(line, "a restless occupied town");
        Expect(line != null && line.Contains(fixture.Founders.Name), "the line does not name the founders: " + line);
        fixture.Back();
        Gone(Signposts.Back(fixture.Town), "the rising is paid for");
        fixture.Stage();
        fixture.FoundersState.lastPlayerEnvoyTick = GenTicks.TicksGame;
        Gone(Signposts.Back(fixture.Town), "the founders had an envoy a moment ago");
        fixture.Stage();
        fixture.Town.originalFactionId = -1;
        Gone(Signposts.Back(fixture.Town), "a town nobody took");
    }

    private static void Trade(Stage stage)
    {
        WorldParty party = Merchants(stage.Undo);
        string line = Signposts.Trade(party);
        Shown(line, "traders of a people at peace with the colony");
        Expect(line != null && party.GetInspectString().Contains(line), "the traders' pane does not hold the line");
        party.kind = LWPartyDefOf.LW_Visitors;
        Gone(Signposts.Trade(party), "visitors");
        party.kind = LWPartyDefOf.LW_Merchants;
        Relation(stage.Undo, party.Faction, Faction.OfPlayer, FactionRelationKind.Hostile, -80);
        Gone(Signposts.Trade(party), "traders of an enemy");
        Expect(!party.GetInspectString().Contains("LW_Sign_Trade".Translate().Resolve()), "the pane of an enemy's traders holds the line");
    }

    // ---- What the cases and the picture tour stage ----

    private static CompSettlementLife Sick(Stage stage, CompSettlementLife town)
    {
        LivingWorldSettings set = LivingWorldMod.Stored;
        var on = (set.simulateEconomy, set.silentTowns);
        var was = (town.sickKind, town.sickSince);
        stage.Undo(() =>
        {
            (set.simulateEconomy, set.silentTowns) = on;
            (town.sickKind, town.sickSince) = was;
        });
        set.simulateEconomy = set.silentTowns = true;
        (town.sickKind, town.sickSince) = (SickKind.Plague, SimClock.Now - 4 * GenDate.TicksPerDay);
        return town;
    }

    /// <summary>The fields only, both ways: nobody is told of a change that is taken back.</summary>
    internal static void Relation(Action<Action> undo, Faction a, Faction b, FactionRelationKind kind, int goodwill)
    {
        foreach (FactionRelation side in new[] { a.RelationWith(b), b.RelationWith(a) })
        {
            var was = (side.kind, side.baseGoodwill);
            undo(() => (side.kind, side.baseGoodwill) = was);
            (side.kind, side.baseGoodwill) = (kind, goodwill);
        }
    }

    /// <summary>An enemy of the colony with a town that a friendlier people would march on for silver.</summary>
    internal static Faction Enemy(Action<Action> undo)
    {
        // Before the first tick the game has no goodwill numbers yet.
        Find.GoodwillSituationManager.RecalculateAll(canSendHostilityChangedLetter: false);
        List<Faction> peoples = LivingWorldComponent.Instance.factionStates.Where(s => s.settlements.Count > 0 && s.faction is { defeated: false } f && Diplomacy.Diplomatic(f))
            .Select(s => s.faction).ToList();
        foreach (Faction enemy in peoples)
            foreach (Faction hirer in peoples.Where(f => f != enemy))
            {
                var back = new Stack<Action>();
                Relation(back.Push, enemy, Faction.OfPlayer, FactionRelationKind.Hostile, -80);
                Relation(back.Push, hirer, Faction.OfPlayer, FactionRelationKind.Neutral, 20);
                Relation(back.Push, hirer, enemy, FactionRelationKind.Hostile, -80);
                void Restore() { while (back.TryPop(out Action one)) one(); }
                if (Signposts.Hire(enemy) != null)
                {
                    undo(Restore);
                    return enemy;
                }
                Restore();
            }
        throw new InvalidOperationException("no people here would march on another");
    }

    /// <summary>A parent in a friendly town, for a colonist at home who can invite them.</summary>
    internal static (Pawn child, Figure parent) Parent(Action<Action> undo)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        LivingWorldSettings set = LivingWorldMod.Stored;
        var was = (set.figures, set.worldParties, comp.invitation);
        undo(() =>
        {
            (set.figures, set.worldParties, comp.invitation) = was;
            Figures.ResetCache();
        });
        (set.figures, set.worldParties, comp.invitation) = (true, true, null);
        Map home = Neighbourhood.Home;
        Pawn child = home.mapPawns.FreeColonistsSpawned.First(p => !p.IsQuestLodger() && !p.IsSlave);
        CompSettlementLife town = comp.activeSettlements.Where(t => t.Active && Bridge.PartiesAllowed(t.Settlement.Faction) && !Sickness.Shut(t)
                && Invitations.CheckWalking(t, home, null) == InviteBlock.None)
            .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(t.Settlement.Tile, home.Tile)).FirstOrDefault() ?? throw new InvalidOperationException("no town a parent could come from");
        Pawn pawn = TestPeople.New(town.Settlement.Faction.RandomPawnKind(), town.Settlement.Faction);
        undo(() => Forget(pawn));
        Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
        Figure figure = Figures.Register(pawn, FigureRole.Kin, town.Settlement);
        undo(() => comp.figures.Remove(figure));
        figure.kinOfId = child.thingIDNumber;
        child.relations.AddDirectRelation(PawnRelationDefOf.Parent, pawn);
        undo(() => child.relations.TryRemoveDirectRelation(PawnRelationDefOf.Parent, pawn));
        Figures.ResetCache();
        return (child, figure);
    }

    /// <summary>The only figure there is: one who has sworn to avenge a death, of a people that receives the colony's envoys.</summary>
    internal static Figure Avenger(Action<Action> undo)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Settlement town = comp.activeSettlements.FirstOrDefault(s => s.Active && PlayerDiplomacy.CannotSend(s.Settlement.Faction) == null)?.Settlement
            ?? throw new InvalidOperationException("no people here receives an envoy");
        Pawn slayer = Neighbourhood.Home.mapPawns.FreeColonistsSpawned.First(), pawn = TestPeople.New(town.Faction.RandomPawnKind(), town.Faction);
        undo(() => Forget(pawn));
        Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
        List<Figure> was = comp.figures;
        undo(() =>
        {
            comp.figures = was;
            Figures.ResetCache();
        });
        var avenger = new Figure
        {
            id = comp.NextId(), pawn = pawn, role = FigureRole.Warlord, status = FigureStatus.Active, factionId = town.Faction.loadID, homeId = town.ID, homeName = town.Label,
            name = pawn.LabelShort, nemesis = slayer, nemesisName = slayer.LabelShort, avenges = "Oxe Rook",
        };
        comp.figures = new List<Figure> { avenger };
        Figures.ResetCache();
        return avenger;
    }

    /// <summary>Traders on the road between two towns, of a people neither friend nor enemy.</summary>
    internal static WorldParty Merchants(Action<Action> undo)
    {
        var towns = LivingWorldComponent.Instance.activeSettlements.Where(s => s.Active && s.Settlement.Spawned).Select(s => s.Settlement).ToList();
        Settlement from = towns.First(t => !t.Faction.IsPlayer && !t.Faction.def.permanentEnemy && t.Faction.def.caravanTraderKinds is { Count: > 0 });
        Relation(undo, from.Faction, Faction.OfPlayer, FactionRelationKind.Neutral, 20);
        WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_Merchants, from.Faction, from, towns.First(t => t != from && t.Tile.Layer == from.Tile.Layer));
        undo(() => { if (!party.Destroyed) party.Disband(); });
        return party;
    }

    private static void Forget(Pawn pawn)
    {
        if (!pawn.Destroyed) pawn.Destroy();
        if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
        if (!pawn.Discarded) pawn.Discard(silentlyRemoveReferences: true);
    }
}
