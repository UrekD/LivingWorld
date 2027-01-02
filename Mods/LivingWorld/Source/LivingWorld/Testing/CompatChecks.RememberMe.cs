using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

public static partial class CompatChecks
{
    // The shape of Remember Me?'s own book of the colonists it brought back.
    private sealed class ReturneeBook
    {
        internal static ReturneeBook Instance { get; set; }
        internal Pawn back;
        internal bool broken;

        internal object EntryFor(Pawn pawn) => broken ? throw new InvalidOperationException("stand-in") : pawn == back ? this : null;
    }

    private sealed class ThingBook
    {
        internal static ThingBook Instance => null;
        internal object EntryFor(Thing thing) => thing;
    }

    private sealed class YesNoBook
    {
        internal static YesNoBook Instance => null;
        internal bool EntryFor(Pawn pawn) => true;
    }

    private sealed class LostBook
    {
        internal object EntryFor(Pawn pawn) => pawn;
    }

    private const string ReturneeHouse = "Corvane";

    private static string ReturneeCase()
    {
        const string c = "rm1";
        Func<Pawn, bool> real = RememberMeCompat.Known;
        WChk(c, RememberMeCompat.Active == DwActive(RememberMeCompat.PackageId), "adapter and active mods disagree");
        Rand.PushState(72401);
        try
        {
            ReturneeBinding(c);
            ReturneeRules(c, real);
            ReturneeGroups(c);
        }
        finally
        {
            RememberMeCompat.Known = real;
            ReturneeBook.Instance = null;
            Rand.PopState();
        }
        return null;
    }

    private static void ReturneeBinding(string c)
    {
        foreach (Type changed in new[] { null, typeof(ThingBook), typeof(YesNoBook), typeof(LostBook) })
            WChk(c, RememberMeCompat.Bind(changed) == null, $"accepted {changed?.Name ?? "no book"}");
        Func<Pawn, bool> bound = RememberMeCompat.Known = RememberMeCompat.Bind(typeof(ReturneeBook));
        WChk(c, bound != null, "did not recognize the book");
        if (bound == null) return;
        Faction faction = HostileHumanlike().First();
        Pawn back = TestPeople.New(faction.RandomPawnKind(), faction), other = TestPeople.New(faction.RandomPawnKind(), faction);
        try
        {
            WChk(c, !RememberMeCompat.Returned(back), "asked a book that is not there yet");
            ReturneeBook.Instance = new ReturneeBook { back = back };
            WChk(c, RememberMeCompat.Returned(back) && !RememberMeCompat.Returned(other) && !RememberMeCompat.Returned(null), "read the book wrongly");
            var visit = (VisitExecution)RuntimeHelpers.GetUninitializedObject(typeof(VisitExecution));
            visit.preSpawnPawns = new HashSet<Pawn>();
            WChk(c, Figures.CanReplacePublishedPawn(visit, other) && !Figures.CanReplacePublishedPawn(visit, back), "a returned colonist makes room for an invited parent, or nobody does");
            ReturneeBook.Instance.broken = true;
            WChk(c, !RememberMeCompat.Returned(back) && !RememberMeCompat.Active, "a book that throws stayed in use");
        }
        finally
        {
            back.Destroy();
            other.Destroy();
        }
    }

    /// <summary>A returned colonist who is made ruler keeps the seat and the name, and the chronicle tells it once. Anybody else still yields to the heir or the house.</summary>
    private static void ReturneeRules(string c, Func<Pawn, bool> real)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        SeatChecks.PrepareHeirs(comp);
        if (SeatChecks.OldEnough(comp, c)) SeatChecks.PrepareHeirs(comp); // chiefs are often too young for a grown heir
        FactionState fs = comp.factionStates.FirstOrDefault(s => FactionState.IsSimulated(s.faction) && !s.faction.defeated && !s.faction.def.HasRoyalTitles
            && !s.faction.def.generateNewLeaderFromMapMembersOnly && s.faction.leader is { Dead: false, Name: NameTriple { IsValid: true } } l
            && Find.WorldPawns.Contains(l) && s.rulerThingId == l.thingIDNumber && Houses.For(s) is { } house && !Wards.HeirAway(comp, house)
            && house.HeirFigure(comp)?.pawn is { Dead: false } h && h.Faction == s.faction && Find.WorldPawns.Contains(h));
        if (fs == null)
        {
            WChk(c, false, "no people with a ruler and an heir");
            return;
        }
        Faction f = fs.faction;
        Pawn ruler = f.leader, heir = Houses.For(fs).HeirFigure(comp).pawn;
        HouseRecord record = Houses.For(fs);
        string oldHouse = fs.house;
        int lastId = comp.chronicle.entries.Count > 0 ? comp.chronicle.entries[^1].id : -1;
        var letters = Find.LetterStack.LettersListForReading.ToList();
        var legends = comp.legends;
        var wards = comp.lw_ward;
        var saved = (fs.rulerThingId, fs.lastLeaderThingId, fs.lastLeaderName, fs.houseLeaderId, fs.house, fs.houseGenerations, fs.lw_houseId,
            fs.pendingNewHouse, fs.pendingOldHouse, fs.pendingOldGenerations, fs.pendingOutgoing, fs.pendingIncoming,
            fs.goal, fs.goalTargetId, fs.goalSince, fs.goalProgress, fs.rulerAgeDays, fs.rulerAgeAnchorTick, fs.rulerRollTick);
        var made = new List<Pawn>();
        Pawn newcomer = TestPeople.New(ruler.kindDef, f, 40f);
        Find.WorldPawns.PassToWorld(newcomer, PawnDiscardDecideMode.KeepForever);

        void Restore()
        {
            f.leader = ruler;
            (fs.rulerThingId, fs.lastLeaderThingId, fs.lastLeaderName, fs.houseLeaderId, fs.house, fs.houseGenerations, fs.lw_houseId,
                fs.pendingNewHouse, fs.pendingOldHouse, fs.pendingOldGenerations, fs.pendingOutgoing, fs.pendingIncoming,
                fs.goal, fs.goalTargetId, fs.goalSince, fs.goalProgress, fs.rulerAgeDays, fs.rulerAgeAnchorTick, fs.rulerRollTick) = saved;
            comp.chronicle.RollbackAfter(lastId);
            comp.legends = legends;
        }
        // The ruler is gone and the game has picked the newcomer.
        void Pick(string surname)
        {
            Restore();
            newcomer.Name = new NameTriple("Ansa", "Ansa", surname);
            f.leader = newcomer;
            fs.lastLeaderThingId = fs.houseLeaderId = ruler.thingIDNumber;
            fs.lastLeaderName = Rulers.DisplayName(ruler);
        }
        // Each of the twelve streams would seat the heir or rename a stranger in two cases of three.
        (int heirs, int renamed) Twelve(string surname)
        {
            int heirs = 0, renamed = 0;
            for (int seed = 0; seed < 12; seed++)
            {
                Rand.PushState(72410 + seed);
                try
                {
                    Pick(surname);
                    Houses.PreferHeir(f, fs, knownBefore: false);
                    if (f.leader == heir) heirs++;
                    Pick(surname);
                    Rulers.Succeed(fs, newcomer, succession: true);
                    if (((NameTriple)newcomer.Name).Last != surname) renamed++;
                }
                finally
                {
                    Rand.PopState();
                }
            }
            return (heirs, renamed);
        }
        // The daily look at the rulers, twice: what it tells of this succession, it tells once and with the name they came with.
        void Told(string how, Pawn leader, string name)
        {
            WChk(c, leader != heir && leader != ruler && Rulers.DisplayName(leader) == name, $"{how}: {name} came back and {Rulers.DisplayName(leader)} rules");
            WChk(c, leader.Name is not NameTriple { IsValid: true } nt || fs.house == nt.Last, $"{how}: House {fs.house} rules under {name}");
            fs.rulerThingId = leader.thingIDNumber; // no new temperament: a succession may split a people
            fs.goal = RulerGoalKind.Hold;
            fs.goalSince = fs.rulerRollTick = SimClock.Now;
            comp.legends = legends.ToList();
            Narrative.FactionDay(fs);
            Narrative.FactionDay(fs);
            var told = comp.chronicle.entries.Where(e => e.id > lastId).ToList();
            foreach (ChronicleEventDef def in new[] { LWChronicleDefOf.LW_LeaderChanged, LWChronicleDefOf.LW_NewHouse })
            {
                int expected = def == LWChronicleDefOf.LW_NewHouse && fs.house == oldHouse ? 0 : 1;
                var entries = told.Where(e => e.defName == def.defName).ToList();
                WChk(c, entries.Count == expected && entries.All(e => e.text.Contains(name)), $"{how}: {def.defName} {entries.Count} times, expected {expected} with {name}: {string.Join(" | ", entries.Select(e => e.text))}");
            }
        }

        Pawn death = Rulers.DeathLeader;
        try
        {
            Rulers.DeathLeader = ruler;
            RememberMeCompat.Known = _ => false;
            var stranger = Twelve(ReturneeHouse);
            WChk(c, stranger.heirs is > 0 and < 12 && stranger.renamed is > 0 and < 12, $"a stranger yielded to the heir {stranger.heirs} times and was renamed {stranger.renamed} times of 12");
            RememberMeCompat.Known = p => p == newcomer;
            var back = Twelve(ReturneeHouse);
            WChk(c, back.heirs == 0, $"a returned colonist was passed over for the heir {back.heirs} times of 12");
            WChk(c, back.renamed == 0, $"a returned colonist was renamed for the house {back.renamed} times of 12");
            back = Twelve(oldHouse);
            WChk(c, back.heirs == 0, $"a returned colonist with the surname of the house was passed over {back.heirs} times of 12");

            // The heir is on his way home: a stranger only holds the seat for him.
            foreach (bool known in new[] { false, true })
            {
                var ward = new WardRecord { houseId = record.id, house = record.house, factionId = fs.factionId, figureId = record.heirId, pawn = heir, state = WardState.GoingHome };
                comp.lw_ward = new List<WardRecord> { ward };
                RememberMeCompat.Known = p => known && p == newcomer;
                Pick(ReturneeHouse);
                bool held = Wards.HoldSeat(fs);
                WChk(c, held == !known && ward.called == !known, $"{(known ? "a returned colonist" : "a stranger")} {(held ? "holds the seat for the heir" : "rules")}, heir called {ward.called}");
            }
            comp.lw_ward = wards;

            // The game's own pick, as after a death.
            int rounds = 0;
            for (int seed = 0; seed < 8 && rounds < 4; seed++)
            {
                Pick(ReturneeHouse);
                Pawn picked = null;
                string name = null;
                RememberMeCompat.Known = p =>
                {
                    if (picked == null && p == f.leader)
                    {
                        picked = p;
                        name = Rulers.DisplayName(p);
                    }
                    return p == picked && p != heir && p != ruler && p != newcomer;
                };
                Rand.PushState(72430 + seed);
                try
                {
                    f.leader = null;
                    Rulers.ReplaceLeader(f, ruler);
                }
                finally
                {
                    Rand.PopState();
                }
                if (f.leader != null) made.Add(f.leader);
                if (picked == heir || picked == ruler || picked == newcomer) continue; // the game may take somebody it has
                rounds++;
                if (picked == null) WChk(c, false, $"the game's pick: nobody asked whether {Rulers.DisplayName(f.leader)} came back");
                else Told("the game's pick", f.leader, name);
            }
            WChk(c, rounds > 0, "the game made no new ruler in 8 tries");

            if (real != null)
            {
                RememberMeCompat.Known = real;
                Pick(ReturneeHouse);
                object archived = AccessTools.Method("PastLives.MyList:Snapshot").Invoke(null, new object[] { newcomer });
                for (int seed = 0; seed < 4; seed++)
                {
                    Pick(ReturneeHouse);
                    AccessTools.Field(archived.GetType(), "Key").SetValue(archived, "living-world-test#" + seed);
                    f.leader = null;
                    Rand.PushState(72440 + seed);
                    try
                    {
                        AccessTools.Method("PastLives.DevForce:Run").Invoke(null, new object[] { archived, 1, (Action)(() => Rulers.ReplaceLeader(f, ruler)) });
                    }
                    finally
                    {
                        Rand.PopState();
                    }
                    Pawn leader = f.leader;
                    if (leader != null) made.Add(leader);
                    WChk(c, leader != newcomer && RememberMeCompat.Returned(leader) && !RememberMeCompat.Returned(heir), $"Remember Me?: {Rulers.DisplayName(leader)} is not in its book");
                    Told("Remember Me?", leader, Rulers.DisplayName(newcomer));
                }
                Log.Message($"{WTag}rm1: Remember Me? made four rulers, checked with its own book");
            }
        }
        finally
        {
            Rulers.DeathLeader = death;
            comp.lw_ward = wards;
            Restore();
            foreach (Pawn p in made)
                if (p != ruler && p != heir) Find.WorldPawns.ForcefullyKeptPawns.Remove(p); // the world's own cleaning takes them
            Find.WorldPawns.RemoveAndDiscardPawnViaGC(newcomer);
            foreach (Letter l in Find.LetterStack.LettersListForReading.Except(letters).ToList()) Find.LetterStack.RemoveLetter(l);
        }
    }

    /// <summary>Somebody we know takes the place of an ordinary member, never that of a returned colonist, who may become known like anybody else.</summary>
    private static void ReturneeGroups(string c)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Map map = Neighbourhood.Home;
        // Hostile: a group made here is nobody's visit until the case says so, and no ruler comes along.
        Settlement home = HostileHumanlike().Select(f => DiplomacyChecks.UnknownTown(comp, comp.ExistingStateFor(f))).FirstOrDefault(t => t != null);
        if (map == null || home == null)
        {
            WChk(c, false, "no colony map or no hostile town without known people");
            return;
        }
        Faction faction = home.Faction;
        PawnKindDef member = faction.def.basicMemberKind ?? faction.RandomPawnKind(), trader = DefDatabase<PawnKindDef>.AllDefs.First(k => k.trader && k.RaceProps.Humanlike);

        // The members' ages, who of them came back, and who should make room for the one we know (-1: nobody).
        void Group(string what, ContextKind kind, FigureRole? role, float[] ages, int[] back, int leaves, bool knownCameBack = false)
        {
            var people = new List<Pawn>();
            Pawn known = role == null ? null : TestPeople.New(member, faction, 40f);
            Figure figure = null;
            Lord lord = null;
            try
            {
                for (int i = 0; i < ages.Length; i++)
                {
                    Pawn p = TestPeople.New(kind == ContextKind.Trade && i == 0 ? trader : member, faction, ages[i]);
                    people.Add(p);
                    GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                }
                var returned = back.Select(i => people[i]).ToList();
                if (knownCameBack) returned.Add(known);
                RememberMeCompat.Known = returned.Contains;
                if (known != null)
                {
                    Find.WorldPawns.PassToWorld(known);
                    figure = Figures.Register(known, role.Value, home);
                }
                lord = LordMaker.MakeNewLord(faction, kind == ContextKind.Visit ? new LordJob_VisitColony(faction, map.Center) : new LordJob_DefendPoint(map.Center), map, people);
                Figures.Notify_GroupArrived(lord, new IncidentContext { id = comp.NextId(), kind = kind, originId = home.ID, originName = home.Label, factionId = faction.loadID,
                    partyId = comp.NextId(), lw_figureId = role == FigureRole.Warlord ? figure.id : -1, points = Tuning.T.warlordMinPoints });
                var gone = Enumerable.Range(0, people.Count).Where(i => !people[i].Spawned || people[i].GetLord() != lord).ToList();
                WChk(c, gone.SequenceEqual(leaves < 0 ? new int[0] : new[] { leaves }), $"{what}: [{string.Join(", ", gone)}] made room, expected {(leaves < 0 ? "nobody" : leaves)}");
                if (known == null)
                {
                    figure = Figures.Of(people[back[0]]);
                    WChk(c, figure != null, $"{what}: nobody remembers the returned colonist");
                    return;
                }
                bool came = known.Spawned && known.GetLord() == lord;
                WChk(c, came == leaves >= 0 && (came || Find.WorldPawns.Contains(known)) && figure.visits == (came ? 1 : 0), $"{what}: came {came}, {figure.visits} visits");
                WChk(c, lord.ownedPawns.Count == people.Count && lord.numPawnsEverGained == people.Count, $"{what}: {lord.ownedPawns.Count} of {people.Count} in the group");
            }
            finally
            {
                if (known != null) people.Add(known);
                DiplomacyChecks.DropGroup(comp, map, lord, figure, people);
            }
        }

        var none = new int[0];
        Group("visit of strangers", ContextKind.Visit, FigureRole.Traveller, new[] { 30f, 50f, 40f }, none, 1);
        Group("visit", ContextKind.Visit, FigureRole.Traveller, new[] { 30f, 50f, 40f }, new[] { 1 }, 2);
        Group("visit of returned colonists", ContextKind.Visit, FigureRole.Traveller, new[] { 30f, 50f }, new[] { 0, 1 }, -1);
        Group("visit of a known returned colonist", ContextKind.Visit, FigureRole.Traveller, new[] { 30f, 50f }, none, 1, knownCameBack: true);
        Group("first visit", ContextKind.Visit, null, new[] { 30f, 50f }, new[] { 1 }, -1);
        Group("passing", ContextKind.Passing, FigureRole.Traveller, new[] { 60f, 50f, 40f }, new[] { 1 }, 2);
        Group("caravan", ContextKind.Trade, FigureRole.Merchant, new[] { 40f, 30f }, new[] { 0 }, -1);
        var band = Enumerable.Repeat(40f, Math.Max(2, Tuning.T.warlordMinFighters)).ToArray();
        Group("raid", ContextKind.Raid, FigureRole.Warlord, band, new[] { 0 }, 1);
        Group("raid of returned colonists", ContextKind.Raid, FigureRole.Warlord, band, Enumerable.Range(0, band.Length).ToArray(), -1);
    }
}
