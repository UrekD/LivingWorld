using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

/// <summary>Plan "faith-spread" (specs/faith-spread.md): who carries the colony's ideoligion home, how fast a town turns, what its rulers say, and
/// what is kept in the save. With the switch off, in classic mode and without Ideology the same plan checks that nothing happens.</summary>
internal static class FaithSpreadChecks
{
    private static readonly List<string> failures = new();
    private static readonly Func<ulong> randomState = AccessTools.PropertyGetter(typeof(Rand), "StateCompressed").CreateDelegate<Func<ulong>>();
    private static LivingWorldComponent World => LivingWorldComponent.Instance;
    private static Ideo Ours => Faction.OfPlayer.ideos?.PrimaryIdeo;
    private static bool reloaded;
    private static bool expectSpread;
    private static int savedTown, savedPawn, savedBan;

    internal static void Register()
    {
        AutoTest.OnBegin.Add(Run);
        AutoTest.BeforeSave.Add(BeforeSave);
        AutoTest.AfterReload.Add(AfterReload);
        AutoTest.Checks.Add(Finish);
    }

    private static void Check(bool ok, string why)
    {
        if (!ok) failures.Add("faith spread: " + why);
    }

    private static bool Near(float a, float b) => Mathf.Abs(a - b) < 0.002f;

    private static void Run()
    {
        World.RebuildIndexes(seedMissing: true);
        Check(World.lw_preachers == null, "a new world has preachers");
        // Standalone runs use the setup directly. Regression also names the setup it requested.
        string mode = !ModsConfig.IdeologyActive ? "nodlc" : Find.IdeoManager?.classicMode == true ? "classic"
            : LivingWorldMod.Settings.faiths && LivingWorldMod.Settings.faithSpread ? "on" : "off";
        string expected = Environment.GetEnvironmentVariable("LIVINGWORLD_FAITH_SPREAD_CASE") ?? mode;
        expectSpread = expected == "on";
        if (mode != expected || Dlc.FaithSpread != expectSpread)
        {
            Check(false, $"expected {expected}, got {mode} with Dlc.FaithSpread={Dlc.FaithSpread}");
            return;
        }
        if (!expectSpread)
        {
            if (Dlc.Faiths) SwitchedOff();
            Inert();
            return;
        }
        // Rulers of another faith who may forbid ours, and whose goodwill can move.
        CompSettlementLife s = World.activeSettlements.Where(t => t.Active && t.Settlement.Faction is { } f && Faiths.EnsureMix(t) && Ours != null
                && FaithSpread.BanMark(t.Settlement, Ours) < 1f && f.CanChangeGoodwillFor(Faction.OfPlayer, 1) && f.leader != null)
            .OrderBy(t => t.Settlement.Faction.HostileTo(Faction.OfPlayer)).FirstOrDefault();
        if (s == null)
        {
            Check(false, "needs a colony ideoligion and a town whose rulers would forbid it");
            return;
        }
        Faction owner = s.Settlement.Faction;
        var was = (s.garrison, s.population, s.faithKeys, s.faithShares, s.faithMajority, owner.PlayerGoodwill);
        try
        {
            WhoCounts(s);
            WaysHome(s);
            BrokeOut(s);
            Emancipated(s);
            BoughtSlave(s);
            GuestHeir(s);
            DownedRaider(s);
            ConvertedBack(s);
            ArrivalFaithSaved();
            HandedBackForPeace(s);
            StayedWithCaptors(s);
            Weights(s);
            Pace(s);
            TwoFaiths(s);
            FormerFaith(s);
            Told(s);
            Forbidden(s);
            HeldTown(s);
            AttackGoodwill(s);
            LastDay(s);
            YearOfAnswers(s);
            Glad(s);
            Conquered(s);
            Drift(s);
            BanMarkText(s);
            RulerUnrest(s);
            Stopped(s);
            SwitchedOff(s);
            LivingWorldMod.Stored.faithSpread = false;
            Inert();
        }
        finally
        {
            LivingWorldMod.Stored.faithSpread = true;
            (s.garrison, s.population, s.faithKeys, s.faithShares, s.faithMajority, _) = was;
            Goodwill(owner, was.PlayerGoodwill);
            World.lw_preachers = null;
            World.lw_faithAnswers = null;
            FaithSpread.ResetStatics();
            Faiths.TestInvalidate();
        }
    }

    // ---- The pieces of a case ----

    private static void Reset(CompSettlementLife s, float population = 100f, float share = 0f)
    {
        World.lw_preachers = null;
        World.lw_faithAnswers = null;
        FaithSpread.ResetStatics();
        s.population = population;
        Mix(s, share);
    }

    private static void Mix(CompSettlementLife s, float share)
    {
        s.faithKeys = new List<string> { Faiths.KeyOf(Faiths.OwnerFaith(s)) };
        s.faithShares = new List<float> { 1f - share };
        if (share <= 0f) return;
        s.faithKeys.Add(Faiths.KeyOf(Ours));
        s.faithShares.Add(share);
    }

    private static float Share(CompSettlementLife s) => TownMix.Get(s.faithKeys, s.faithShares, Faiths.KeyOf(Ours));

    private static Pawn Convert(Faction f)
    {
        Pawn p = TestPeople.New(f.RandomPawnKind(), f);
        p.ideo.SetIdeo(Ours);
        return p;
    }

    /// <summary>A converted person of the town's people is home; their record.</summary>
    private static PreacherRecord Home(CompSettlementLife s, Pawn p = null)
    {
        p ??= Convert(s.Settlement.Faction);
        FaithSpread.CameHome(p, s.Settlement, since: -1);
        return RecordOf(p);
    }

    private static PreacherRecord RecordOf(Pawn p) => World.lw_preachers?.SingleOrDefault(r => r.pawnId == p.thingIDNumber);

    private static void Days(int days)
    {
        for (int i = 0; i < days; i++) FaithSpread.DailyStep(World);
    }

    private static void Goodwill(Faction f, int level)
    {
        for (int i = 0; i < 5 && f.PlayerGoodwill != level; i++)
            f.TryAffectGoodwillWith(Faction.OfPlayer, level - f.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
    }

    private static List<string> Messages(Action run)
    {
        Verse.Messages.Clear(); // the game takes no message that already stands on the screen with the same words
        var before = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
        run();
        return Find.Archive.ArchivablesListForReading.Where(a => !before.Contains(a)).OfType<Message>().Select(m => m.text.StripTags()).ToList();
    }

    /// <summary>Exactly this message, on as many lines as it takes.</summary>
    private static bool Says(List<string> told, string key, CompSettlementLife s, Ideo faith = null)
    {
        List<string> lines = MessageLines.Split(Text(key, s, faith));
        return told.Count == lines.Count && lines.All(told.Contains);
    }

    private static string Text(string key, CompSettlementLife s, Ideo faith = null)
    {
        Ideo ideo = faith ?? Ours;
        string text = key.Translate(ideo.name.Named("FAITH"), s.Settlement.Label.Named("TOWN"),
            s.Settlement.Faction.Name.Named("FACTION")).Resolve().StripTags();
        if (key == "LW_Preach_Rooted")
        {
            float mark = FaithSpread.BanMark(s.Settlement, ideo);
            if (mark <= 1f)
                text += " " + "LW_Preach_BanMark".Translate(mark.ToStringPercent("0.#").Named("MARK")).Resolve().StripTags();
        }
        return text;
    }

    // ---- The rules ----

    private static void WhoCounts(CompSettlementLife s)
    {
        Reset(s);
        Faction f = s.Settlement.Faction;
        Pawn p = Convert(f);
        FaithSpread.CameHome(p, s.Settlement, since: Find.TickManager.TicksGame);
        Check(World.lw_preachers == null, "someone who followed the faith before they came counts");
        FaithSpread.CameHome(TestPeople.New(f.RandomPawnKind(), f), s.Settlement, since: -1);
        Check(World.lw_preachers == null, "someone who was not converted counts");
        using (SimClock.History(-GenDate.TicksPerDay)) FaithSpread.CameHome(p, s.Settlement, since: -1);
        Check(World.lw_preachers == null, "the time before the landing has a preacher");
        List<string> told = Messages(() => Home(s, p));
        Check(RecordOf(p) is { weight: 1 } r && Near(r.left, FaithSpread.PeoplePerSeason) && r.townId == s.Settlement.ID, "a convert who came home does not count");
        string first = "LW_Preach_First".Translate((p.Name?.ToStringShort ?? p.LabelShort).Named("NAME"), s.Settlement.Label.Named("TOWN"),
            Ours.name.Named("FAITH")).Resolve().StripTags();
        List<string> firstLines = MessageLines.Split(first);
        Check(told.Count == firstLines.Count && firstLines.All(told.Contains), "the first coming home was not told: " + string.Join(" | ", told));
        Days(FaithSpread.SeasonDays + 1);
        float share = Share(s);
        FaithSpread.CameHome(p, s.Settlement, since: -1);
        Days(3);
        Check(World.lw_preachers.Count == 1 && RecordOf(p).left <= 0f && Near(Share(s), share), "the same person counted twice");
    }

    private static void WaysHome(CompSettlementLife s)
    {
        Reset(s);
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        Map map = Neighbourhood.Home;
        // Released, taken again and released again.
        Pawn captive = TestPeople.New(f.RandomPawnKind(), f);
        GenSpawn.Spawn(captive, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
        for (int i = 0; i < 2; i++)
        {
            captive.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            if (Prisoners.RecordOf(captive) is not { } record)
            {
                Check(false, "the fixture's prisoner has no record");
                break;
            }
            record.homeId = town.ID;
            record.capturedTick = Find.TickManager.TicksGame - 1;
            if (i == 0) captive.ideo.SetIdeo(Ours);
            captive.guest.SetGuestStatus(null);
            Prisoners.DailyCheck(World);
            Check(RecordOf(captive)?.townId == town.ID && World.lw_preachers.Count == 1, $"released {i + 1} times");
        }
        // Someone who gets away is sent home by nobody.
        Pawn escaped = Convert(f);
        var gone = new PrisonerRecord { pawn = escaped, factionId = f.loadID, homeId = town.ID, homeName = town.Label, name = escaped.LabelShort, capturedTick = -1 };
        World.prisoners.Add(gone);
        Prisoners.Notify_Escaped(escaped);
        Check(RecordOf(escaped) == null, "someone who escaped counts");
        // Ransomed.
        Pawn ransomed = Convert(f);
        Homeward.SendOff(new PrisonerRecord { pawn = ransomed, factionId = f.loadID, homeId = town.ID, capturedTick = -1 }, f, town, HomewardReason.Ransomed);
        Check(RecordOf(ransomed)?.townId == town.ID, "a ransomed prisoner does not count");
        // A guest or a trader who leaves. One who fought here is no guest, a traveller passing by goes on, and a way out that failed leads nowhere.
        foreach ((ContextKind kind, bool completed, bool unlinked, bool counts) in new[]
                 {
                     (ContextKind.Visit, true, false, true), (ContextKind.Trade, true, false, true), (ContextKind.Raid, true, false, false), (ContextKind.Aid, true, false, false),
                     (ContextKind.Passing, true, false, false), (ContextKind.Visit, false, false, false), (ContextKind.Visit, true, true, false)
                 })
        {
            Pawn p = Convert(f);
            var ctx = new IncidentContext { kind = kind, factionId = f.loadID, originId = town.ID, createdTicks = -1, originUnlinked = unlinked };
            Bridge.EndExit(new Bridge.SeenExit { pawn = p, ctx = ctx, done = true }, completed);
            Check(RecordOf(p)?.townId == (counts ? town.ID : (int?)null), $"{kind}{(completed ? "" : ", the way out failed")}{(unlinked ? ", of no known town" : "")}: {(counts ? "does not count" : "counts")}");
        }
        // A patient of the town.
        Pawn patient = Convert(f);
        patient.ideo.joinTick = 1;
        World.townPatients.Add(new TownPatient { pawnId = patient.thingIDNumber, townId = town.ID, owner = f.loadID, outbreak = -1, discharged = true });
        TownPatients.Finish(patient, died: false);
        Check(RecordOf(patient)?.townId == town.ID, "a converted patient does not count");
        // A colonist who gives up and has their home there.
        Pawn colonist = Colonist(town);
        colonist.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
        HomewardChecks.Walk(colonist); // they walk home (Story/Homeward.cs): the faith counts when they arrive
        Check(RecordOf(colonist)?.townId == town.ID, "a colonist who went home does not count");
        if (captive.Spawned) captive.Destroy();
    }

    /// <summary>One of the colony's own, of its faith, on its map, who came from this town.</summary>
    private static Pawn Colonist(Settlement town)
    {
        Map map = Neighbourhood.Home;
        Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
        GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
        if (p.Ideo != Ours) p.ideo.SetIdeo(Ours);
        World.roots.RemoveAll(r => r.pawn == p);
        World.roots.Add(new PawnRoot { pawn = p, settlementId = town.ID, settlementName = town.Label, factionId = town.Faction.loadID });
        return p;
    }

    /// <summary>Slaves and prisoners who break out are home, but nobody sent them: they do not preach, also when shut gates keep them waiting first.</summary>
    private static void BrokeOut(CompSettlementLife s)
    {
        Reset(s);
        Settlement town = s.Settlement;
        foreach (GuestStatus status in new[] { GuestStatus.Slave, GuestStatus.Prisoner })
            foreach (bool shut in new[] { false, true })
            {
                Pawn p = Colonist(town);
                p.guest.SetGuestStatus(Faction.OfPlayer, status);
                Check(Leavers.Held(p), $"the fixture's {status} is free");
                if (shut) (s.sickKind, s.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
                p.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
                if (shut)
                {
                    Check(Roots.Of(p) is { waiting: true, fled: true }, $"shut gates did not keep the {status} waiting");
                    Sickness.Clear(s);
                    Leavers.RetryHomes(World);
                }
                Check(p.Faction == town.Faction && Roots.Of(p) is not { waiting: true } and not { fled: true }, $"the {status} who broke out is not home");
                Check(RecordOf(p) == null, $"a {status} who broke out preaches{(shut ? " once the gates open" : "")}");
            }
        // The same wait does not silence who left freely.
        Pawn free = Colonist(town);
        (s.sickKind, s.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
        free.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
        bool walking = HomewardChecks.Walk(free, toGate: true); // on the road they wait before the shut gates instead
        Check(RecordOf(free) == null, "preaches behind shut gates");
        Sickness.Clear(s);
        if (!walking) Leavers.RetryHomes(World);
        else HomewardChecks.Walk(free);
        Check(RecordOf(free)?.townId == town.ID, "a colonist who waited for the gates does not count");
    }

    private static void Emancipated(CompSettlementLife s)
    {
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        Map map = Neighbourhood.Home;
        var was = (s.sickKind, s.sickSince, LivingWorldMod.Stored.figures, World.chronicle, World.lw_preachers, World.lw_faithAnswers);
        foreach (bool converted in new[] { false, true })
            foreach (bool shut in new[] { false, true })
            {
                Pawn p = TestPeople.New(f.RandomPawnKind(), f);
                try
                {
                    LivingWorldMod.Stored.figures = false; // no parent or former colonist left in the world
                    World.chronicle = new ChronicleLog();
                    World.lw_preachers = null;
                    World.lw_faithAnswers = null;
                    FaithSpread.ResetStatics();
                    Ideo arrived = converted ? Another() : Ours;
                    if (p.Ideo != arrived) p.ideo.SetIdeo(arrived);
                    GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
                    p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                    if (Prisoners.RecordOf(p) is not { } held)
                    {
                        Check(false, "no captive to emancipate");
                        continue;
                    }
                    held.homeId = town.ID;
                    if (converted) p.ideo.SetIdeo(Ours); // same tick, before enslavement
                    p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
                    Check(p.IsSlave && Prisoners.RecordOf(p) == null, "enslavement did not end captivity");
                    GenGuest.SlaveRelease(p);
                    p.mindState.SetNoAidRelationsGainUntilTick(int.MaxValue);
                    if (shut) (s.sickKind, s.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
                    p.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
                    HomewardTrip trip = Homeward.TripOf(p); // they walk home (Story/Homeward.cs); the capture travels on the trip
                    if (shut)
                    {
                        if (trip != null)
                        {
                            HomewardChecks.Walk(p, toGate: true);
                            Check(trip.faith == Faiths.KeyOf(arrived) && trip.capturedTick == held.capturedTick && RecordOf(p) == null && Roots.Of(p) is { waiting: false }
                                && Homeward.TripOf(p) == trip, "lost the capture while waiting for the gates");
                        }
                        else Check(Roots.Of(p) is { waiting: true, fled: false } root && root.arrivalFaith == Faiths.KeyOf(arrived)
                            && root.capturedTick == held.capturedTick && RecordOf(p) == null, "lost the capture while waiting for the gates");
                        (s.sickKind, s.sickSince) = (was.sickKind, was.sickSince);
                        if (trip == null) Leavers.RetryHomes(World);
                    }
                    HomewardChecks.Walk(p);
                    Check(p.Faction == f && !Leavers.Held(p) && Roots.Of(p) is { waiting: false }, "the emancipated pawn did not get home free");
                    Check(converted ? RecordOf(p)?.townId == town.ID : RecordOf(p) == null,
                        $"emancipated with gates shut={shut}, converted={converted}: wrong preacher record");
                }
                finally
                {
                    (s.sickKind, s.sickSince, LivingWorldMod.Stored.figures, World.chronicle, World.lw_preachers, World.lw_faithAnswers) = was;
                    FaithSpread.ResetStatics();
                    World.prisoners.RemoveAll(r => r.pawn == p);
                    World.roots.RemoveAll(r => r.pawn == p);
                    if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                    else if (p.Spawned) p.Destroy();
                }
            }
    }

    private static void BoughtSlave(CompSettlementLife s)
    {
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        Map map = Neighbourhood.Home;
        Pawn buyer = map.mapPawns.FreeColonistsSpawned.First();
        var was = (LivingWorldMod.Stored.figures, World.chronicle, World.lw_preachers, World.lw_faithAnswers);
        foreach ((bool converted, bool legacy) in new[] { (false, false), (true, false), (true, true) })
        {
            Pawn p = TestPeople.New(f.RandomPawnKind(), f);
            try
            {
                LivingWorldMod.Stored.figures = false;
                World.chronicle = new ChronicleLog();
                World.lw_preachers = null;
                World.lw_faithAnswers = null;
                FaithSpread.ResetStatics();
                Ideo arrived = converted ? Another() : Ours;
                if (p.Ideo != arrived) p.ideo.SetIdeo(arrived);
                p.equipment?.DestroyAllEquipment();
                p.inventory.innerContainer.ClearAndDestroyContents();
                GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
                p.guest.joinStatus = JoinStatus.JoinAsSlave;
                p.PreTraded(TradeAction.PlayerBuys, buyer, town);
                if (!p.IsSlaveOfColony || Prisoners.RecordOf(p) != null || Roots.Of(p) is not { } root)
                {
                    Check(false, "the purchase did not give a slave a home without a prisoner record");
                    continue;
                }
                root.settlementId = town.ID;
                Check(root.arrivalFaith == Faiths.KeyOf(arrived) && root.capturedTick == Find.TickManager.TicksGame,
                    "the purchase lost the slave's arrival faith or tick");
                if (converted) p.ideo.SetIdeo(Ours);
                if (legacy) (root.arrivalFaith, root.capturedTick) = (null, -1);

                // Run the load step with pawn references resolved, including an ordinary colonist.
                var colonist = new PawnRoot { pawn = buyer };
                LoadSaveMode mode = Scribe.mode;
                try
                {
                    Scribe.mode = LoadSaveMode.PostLoadInit;
                    root.ExposeData();
                    colonist.ExposeData();
                }
                finally { Scribe.mode = mode; }
                Check(colonist.capturedTick == -1 && colonist.arrivalFaith == null, "loading treated a colonist as a slave");
                Check(root.capturedTick == Find.TickManager.TicksGame && root.arrivalFaith == Faiths.KeyOf(legacy ? Ours : arrived),
                    $"wrong slave arrival on load, legacy={legacy}");

                GenGuest.SlaveRelease(p);
                p.mindState.SetNoAidRelationsGainUntilTick(int.MaxValue);
                p.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
                HomewardChecks.Walk(p); // they walk home (Story/Homeward.cs)
                Check(p.Faction == f && !Leavers.Held(p) && !root.waiting, "the bought slave did not get home free");
                Check(converted && !legacy ? World.lw_preachers?.Count == 1 && RecordOf(p)?.townId == town.ID : World.lw_preachers == null,
                    $"wrong preacher count after purchase, converted={converted}, legacy={legacy}");
            }
            finally
            {
                (LivingWorldMod.Stored.figures, World.chronicle, World.lw_preachers, World.lw_faithAnswers) = was;
                FaithSpread.ResetStatics();
                World.prisoners.RemoveAll(r => r.pawn == p);
                World.roots.RemoveAll(r => r.pawn == p);
                if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                else if (p.Spawned) p.Destroy();
            }
        }
    }

    /// <summary>A guest heir converted during the stay preaches at the seat of the house; one who broke out of the colony's prison does not.</summary>
    private static void GuestHeir(CompSettlementLife s)
    {
        foreach (bool held in new[] { false, true })
        {
            Reset(s);
            FactionState fs = WardChecks.People();
            Pawn heir = Houses.For(fs).HeirFigure(World).pawn;
            heir.ideo.SetIdeo(Another());
            WardRecord w = WardChecks.Place(fs);
            heir.ideo.SetIdeo(Ours);
            if (held) heir.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            heir.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
            Wards.DailyStep(World);
            Check(World.lw_ward?.Contains(w) != true && heir.Faction == fs.faction, "the guest heir is not home");
            if (held) Check(RecordOf(heir) == null, "a guest heir who broke out preaches");
            else Check(RecordOf(heir) is { weight: 3 } r && r.townId == Houses.SeatTown(World, Houses.For(fs))?.ID, "a guest heir who went home does not count");
            WardChecks.Clear();
        }
    }

    private static Ideo Another() => Find.IdeoManager.IdeosListForReading.First(i => i != Ours);

    /// <summary>A raider comes from a town that is not the nearest of their people, goes down, is captured, converted and released: the faith goes to that town.</summary>
    private static void DownedRaider(CompSettlementLife s)
    {
        Reset(s);
        Map map = Neighbourhood.Home;
        CompSettlementLife far = World.activeSettlements.FirstOrDefault(t => t.Active && t.Settlement.Faction is { } people && FactionState.IsSimulated(people)
            && Faiths.EnsureMix(t) && Faiths.OwnerFaith(t) != Ours && people.leader?.Ideo != Ours && Bridge.NearestSettlement(people, map.Tile) is { } near && near != t.Settlement);
        if (far == null)
        {
            Check(false, "needs a people with two towns");
            return;
        }
        Settlement town = far.Settlement;
        Faction f = town.Faction;
        float garrison = far.garrison;
        Pawn raider = TestPeople.New(f.RandomPawnKind(), f);
        GenSpawn.Spawn(raider, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
        IncidentContext before = Bridge.Scope;
        Bridge.Scope = new IncidentContext
        {
            id = World.NextId(), kind = ContextKind.Raid, originId = town.ID, originName = town.Label, factionId = f.loadID, createdTicks = Find.TickManager.TicksGame
        };
        try { LordMaker.MakeNewLord(f, new LordJob_AssaultColony(f), map, new List<Pawn> { raider }); }
        finally { Bridge.Scope = before; }
        Check(Bridge.ContextOf(raider.GetLord())?.originId == town.ID, "the fixture's raider has no town");
        HealthUtility.DamageUntilDowned(raider, allowBleedingWounds: false);
        Check(raider is { Dead: false, Downed: true } && raider.GetLord() == null && World.lw_downed?.Count(d => d.pawnId == raider.thingIDNumber && d.townId == town.ID) == 1,
            "the town of a raider who went down is not kept");
        Prisoners.DailyCheck(World);
        raider.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        if (Prisoners.RecordOf(raider) is { } record)
        {
            Check(record.homeId == town.ID && record.homeName == town.Label, $"a captured raider is of {record.homeName}, not of {town.Label}");
            Check(World.lw_downed == null, "the town of a captive is kept twice");
            record.capturedTick = Find.TickManager.TicksGame - 1;
            raider.ideo.SetIdeo(Ours);
            raider.guest.SetGuestStatus(null);
            Prisoners.DailyCheck(World);
            Check(RecordOf(raider)?.townId == town.ID, "the faith went to another town than the raider's");
        }
        else Check(false, "the captured raider has no record");
        World.lw_downed = new List<DownedRecord> { new() { pawnId = int.MaxValue, factionId = f.loadID, townId = town.ID } };
        Prisoners.DailyCheck(World);
        Check(World.lw_downed == null, "who left the map is still waited for");
        if (raider.Spawned) raider.Destroy();
        far.garrison = garrison;
    }

    /// <summary>What counts is the faith they came with: who came with the colony's, was converted away and back, is no convert. Who was converted at the
    /// very moment they came is one.</summary>
    private static void ConvertedBack(CompSettlementLife s)
    {
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        Map map = Neighbourhood.Home;
        void AwayAndBack(Pawn p)
        {
            p.ideo.SetIdeo(Another());
            p.ideo.SetIdeo(Ours);
        }

        // Prisoners. The last one is of an older save, which kept no faith: there the time of the conversion decides.
        foreach ((bool ours, bool old, bool counts) in new[] { (true, false, false), (false, false, true), (false, true, true) })
        {
            Reset(s);
            Pawn captive = ours ? Convert(f) : TestPeople.New(f.RandomPawnKind(), f);
            GenSpawn.Spawn(captive, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
            captive.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            if (Prisoners.RecordOf(captive) is { } record)
            {
                record.homeId = town.ID;
                Check(record.lw_faith != null && record.lw_faith == Faiths.KeyOf(captive.Ideo), "the faith of a captive is not written down");
                if (old) (record.lw_faith, record.capturedTick) = (null, Find.TickManager.TicksGame - 1);
                if (ours) AwayAndBack(captive);
                else captive.ideo.SetIdeo(Ours);
                captive.guest.SetGuestStatus(null);
                Prisoners.DailyCheck(World);
                Check(RecordOf(captive) != null == counts, $"a prisoner who came with {(ours ? "our" : "another")} faith{(old ? ", older save" : "")}: {(counts ? "does not count" : "counts")}");
            }
            else Check(false, "the fixture's prisoner has no record");
            if (captive.Spawned) captive.Destroy();
        }

        // Guests, from the arrival of a real group to their way out.
        Reset(s);
        Pawn back = Convert(f), convert = TestPeople.New(f.RandomPawnKind(), f);
        foreach (Pawn p in new[] { back, convert }) GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
        bool figures = LivingWorldMod.Stored.figures;
        IncidentContext before = Bridge.Scope;
        var parties = new HashSet<WorldParty>(WorldParty.All);
        try
        {
            LivingWorldMod.Stored.figures = false; // nobody known takes the place of one of the two
            Bridge.Scope = new IncidentContext
            {
                id = World.NextId(), kind = ContextKind.Visit, originId = town.ID, originName = town.Label, factionId = f.loadID, createdTicks = Find.TickManager.TicksGame
            };
            try { LordMaker.MakeNewLord(f, new LordJob_VisitColony(f, map.Center), map, new List<Pawn> { back, convert }); }
            finally { Bridge.Scope = before; }
            Check(Bridge.ContextOf(back.GetLord())?.lw_faiths is { Count: 2 } faiths && faiths[back.thingIDNumber] == Faiths.KeyOf(Ours)
                && faiths[convert.thingIDNumber] == Faiths.KeyOf(convert.Ideo), "the faiths of a group are not written down");
            AwayAndBack(back);
            convert.ideo.SetIdeo(Ours);
            foreach (Pawn p in new[] { back, convert }) p.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
        }
        finally
        {
            LivingWorldMod.Stored.figures = figures;
            foreach (WorldParty party in WorldParty.All.Where(p => !parties.Contains(p)).ToList()) party.Disband();
        }
        Check(RecordOf(back) == null, "a guest who came with our faith counts");
        Check(RecordOf(convert)?.townId == town.ID, "a guest converted at the moment they came does not count");

        // A patient.
        Reset(s);
        Pawn patient = Convert(f);
        AwayAndBack(patient);
        World.townPatients.Add(new TownPatient { pawnId = patient.thingIDNumber, townId = town.ID, owner = f.loadID, outbreak = -1, discharged = true, faith = Faiths.KeyOf(Ours) });
        TownPatients.Finish(patient, died: false);
        Check(RecordOf(patient) == null, "a patient who came with our faith counts");

        // A guest heir.
        FactionState fs = WardChecks.People();
        Pawn heir = Houses.For(fs).HeirFigure(World).pawn;
        heir.ideo.SetIdeo(Ours);
        Check(Wards.Ask(World, Houses.For(fs)).faith == Faiths.KeyOf(Ours), "the faith of an heir who is asked for is not written down");
        WardChecks.Clear();
        WardChecks.Place(fs);
        AwayAndBack(heir);
        heir.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
        Wards.DailyStep(World);
        Check(heir.Faction == fs.faction && RecordOf(heir) == null, "a guest heir who came with our faith counts, or is not home");
        WardChecks.Clear();
    }

    /// <summary>A converted hostage goes home for peace.</summary>
    private static void HandedBackForPeace(CompSettlementLife s)
    {
        Reset(s);
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        Map map = Neighbourhood.Home;
        bool hostages = LivingWorldMod.Stored.hostages;
        Pawn captive = TestPeople.New(f.RandomPawnKind(), f);
        GenSpawn.Spawn(captive, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
        try
        {
            LivingWorldMod.Stored.hostages = true;
            WardChecks.Relate(f, FactionRelationKind.Hostile, -80);
            if (!Hostages.PeaceOpen(f, out string reason))
            {
                Log.Message($"[LivingWorld:test] faith spread: no peace with {f.Name} ({reason}), the hostage is not checked");
                return;
            }
            captive.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            if (Prisoners.RecordOf(captive) is not { } record)
            {
                Check(false, "the fixture's hostage has no record");
                return;
            }
            (record.homeId, record.lw_kind) = (town.ID, HostageKind.Ruler);
            captive.ideo.SetIdeo(Ours);
            Check(Hostages.CountingFor(f) == record, "the fixture's hostage does not count for their people");
            Hostages.AcceptPeace(captive, record.capturedTick);
            HomewardChecks.Walk(captive);
            Check(!f.HostileTo(Faction.OfPlayer) && Prisoners.RecordOf(captive) == null, "no peace for the hostage");
            Check(RecordOf(captive)?.townId == town.ID, "a prisoner handed back for peace does not count");
        }
        finally
        {
            LivingWorldMod.Stored.hostages = hostages;
            WardChecks.Clear(); // the relations as they were
            World.prisoners.RemoveAll(r => r.pawn == captive);
            if (captive.Spawned) captive.Destroy();
        }
    }

    /// <summary>A kidnapped colonist becomes one of the captors: they preach in the town that held them, when they follow the colony's ideoligion.</summary>
    private static void StayedWithCaptors(CompSettlementLife s)
    {
        Settlement town = s.Settlement;
        foreach (bool ours in new[] { true, false })
        {
            Reset(s);
            Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            Ideo faith = ours ? Ours : Another();
            if (p.Ideo != faith) p.ideo.SetIdeo(faith);
            p.SetFaction(town.Faction); // the game's own roll won them over
            Find.WorldPawns.PassToWorld(p);
            var taken = new TakenRecord { pawn = p, factionId = town.Faction.loadID, townId = town.ID, townName = town.Label, tile = town.Tile, sinceTick = Find.TickManager.TicksGame };
            (World.lw_taken ??= new List<TakenRecord>()).Add(taken);
            Taken.DailyCheck(World);
            Check(Taken.Of(p) == null && p.Faction == town.Faction, "the kidnapped colonist did not stay");
            Check(RecordOf(p)?.townId == (ours ? town.ID : (int?)null), $"a colonist of {(ours ? "our" : "another")} faith who stays with the captors {(ours ? "does not count" : "counts")}");
        }
    }

    /// <summary>The faith they came with is in the save, and a save without it loads with none.</summary>
    private static void ArrivalFaithSaved()
    {
        foreach (string faith in new[] { "Ideo_1", null })
        {
            Check(Reloaded(new PrisonerRecord { lw_faith = faith }).lw_faith == faith, "a prisoner's faith changed on reload");
            PawnRoot root = Reloaded(faith == null ? new PawnRoot() : new PawnRoot { arrivalFaith = faith, capturedTick = 42 });
            Check(root.arrivalFaith == faith && root.capturedTick == (faith == null ? -1 : 42), "an enslaved captive's arrival changed on reload");
            Check(Reloaded(new WardRecord { faith = faith }).faith == faith, "an heir's faith changed on reload");
            Check(Reloaded(new TownPatient { faith = faith }).faith == faith, "a patient's faith changed on reload");
            var group = new IncidentContext { kind = ContextKind.Visit, lw_faiths = faith == null ? null : new Dictionary<int, string> { [7] = faith } };
            Check(Reloaded(group).lw_faiths?.GetValueOrDefault(7) == faith, "a guest's faith changed on reload");
        }
    }

    private static T Reloaded<T>(T record) where T : class, IExposable
    {
        string path = System.IO.Path.GetTempFileName();
        try
        {
            Scribe.saver.InitSaving(path, "Block");
            try { Scribe_Deep.Look(ref record, "record"); }
            finally { Scribe.saver.FinalizeSaving(); }
            T loaded = null;
            Scribe.loader.InitLoading(path);
            try { Scribe_Deep.Look(ref loaded, "record"); }
            finally { Scribe.loader.FinalizeLoading(); }
            return loaded;
        }
        finally { System.IO.File.Delete(path); }
    }

    private static void Weights(CompSettlementLife s)
    {
        Reset(s);
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        Pawn known = Convert(f);
        Figure figure = Figures.RegisterFreed(known, town, null);
        if (figure == null)
        {
            Check(false, "the fixture's person is not remembered");
            return;
        }
        figure.role = FigureRole.Merchant;
        Check(Home(s, known)?.weight == 2, "a known figure");
        if (World.ExistingStateFor(f) is { } fs && Houses.For(fs) is { } house)
        {
            int heir = house.heirId;
            house.heirId = figure.id;
            World.lw_preachers = null;
            Check(Home(s, known)?.weight == 3, "an heir");
            house.heirId = heir;
        }
        else Log.Message("[LivingWorld:test] faith spread: " + f.Name + " has no ruling house, the heir is not checked");
        WithRulerOfOurs(f, () => Check(Home(s, f.leader) is { weight: 4 } r && Near(r.left, 4f * FaithSpread.PeoplePerSeason), "a ruler"));
    }

    private static void WithRulerOfOurs(Faction f, Action run)
    {
        Ideo faith = f.leader.Ideo;
        f.leader.ideo.SetIdeo(Ours);
        try { run(); }
        finally { f.leader.ideo.SetIdeo(faith); }
    }

    private static void Pace(CompSettlementLife s)
    {
        var shares = new List<float>();
        foreach (float population in new[] { 60f, 600f, 8f })
        {
            Reset(s, population);
            Home(s);
            ulong dice = randomState();
            Days(FaithSpread.SeasonDays * 2);
            // In the city nothing is told, and so no sound is picked either.
            if (population > 100f) Check(randomState() == dice, "the daily step drew a random number");
            shares.Add(Share(s));
        }
        Check(Near(shares[0], 8f / 60f) && Near(shares[1], 8f / 600f) && Near(shares[2], 0.2f), "village, city, hamlet: " + string.Join(", ", shares));
        // One ordinary person is enough for the first message in a village, also with the rulers' faith pulling against them.
        Reset(s, 60f);
        PreacherRecord alone = Home(s);
        for (int i = 0; i < 3; i++)
        {
            Days(FaithSpread.SeasonDays / 3);
            Faiths.TestTownStep(World, s, 1f);
        }
        Check(alone is { left: 0f, told: 1 } && Share(s) > FaithSpread.RootShare, "one person did not take root in a village: " + Share(s));
        Reset(s);
        for (int i = 0; i < 10; i++) Home(s);
        Days(1);
        Check(Near(Share(s), FaithSpread.DailyLimit) && Near(World.lw_preachers.Sum(r => r.left), 10f * FaithSpread.PeoplePerSeason - 1f), "ten at once won " + Share(s));
    }

    /// <summary>A faith of the colony beside its present one, which no ruler of the town holds; null when the world has none.</summary>
    private static Ideo Former(CompSettlementLife s) => Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != Ours && i != Faiths.OwnerFaith(s)
        && i != s.Settlement.Faction.leader?.Ideo && !i.hidden && Faiths.Resolve(Faiths.KeyOf(i)) == i);

    /// <summary>The colony changed its faith while somebody still preached the old one: both share the day of the town, unless one of them is forbidden.</summary>
    private static void TwoFaiths(CompSettlementLife s)
    {
        if (Former(s) is not { } former)
        {
            Check(false, "needs a third faith");
            return;
        }
        foreach (bool banned in new[] { false, true })
        {
            Reset(s, 8f);
            PreacherRecord old = Home(s), now = Home(s);
            old.faith = Faiths.KeyOf(former);
            if (banned)
            {
                PreacherRecord silenced = Home(s);
                (silenced.faith, silenced.left, silenced.answeredBy) = (old.faith, 0f, s.Settlement.Faction.loadID);
                silenced.banUntil = Find.TickManager.TicksGame + GenDate.TicksPerDay;
            }
            float credit = old.left + now.left;
            Days(1);
            float others = TownMix.Get(s.faithKeys, s.faithShares, Faiths.KeyOf(Faiths.OwnerFaith(s)));
            Check(Mathf.Abs(1f - FaithSpread.DailyLimit - others) < 0.0005f, $"two faiths won {1f - others} of the town in a day{(banned ? ", one forbidden" : "")}");
            Check(Near(credit - old.left - now.left, FaithSpread.SmallestTown * FaithSpread.DailyLimit), "they spent more than the town's day");
            Check(Near(old.left, banned ? FaithSpread.PeoplePerSeason : now.left), "they did not share the day");
        }
    }

    private static string Named(string key, PreacherRecord r) => key.Translate(r.name.Named("NAMES")).Resolve();

    /// <summary>What a former faith of the colony does in a town is told and shown by its name, never as the colony's ideoligion.</summary>
    private static void FormerFaith(CompSettlementLife s)
    {
        if (Former(s) is not { } former) return; // reported above
        string key = Faiths.KeyOf(former);
        float mark = FaithSpread.BanMark(s.Settlement, former);
        Reset(s);
        (s.faithKeys, s.faithShares) = (new List<string> { Faiths.KeyOf(Faiths.OwnerFaith(s)), key }, new List<float> { 0.905f, 0.095f });
        PreacherRecord old = Home(s);
        old.faith = key;
        List<string> told = Messages(() => Days(3));
        Check(Says(told, "LW_Preach_RootedFormer", s, former), "a former faith takes root: " + string.Join(" | ", told));
        string line = FaithSpread.TabLine(s), yours = "LW_Preach_Tab".Translate("".Named("FAITH"), "".Named("SHARE")).Resolve().Split(',')[0];
        Check(line != null && line.Contains(former.name) && line.Contains(Named("LW_Preach_TabActive", old)) && !line.Contains(yours) && !line.Contains("LW_"), "the tab of a former faith: " + line);
        // With the present one beside it: the first three are done, the fourth still preaches and must be named.
        for (int i = 0; i < 4; i++) Home(s).left = i < 3 ? 0f : 3f;
        PreacherRecord fourth = World.lw_preachers[4];
        FaithSpread.ResetStatics();
        line = FaithSpread.TabLine(s);
        Check(line != null && line.StartsWith(yours) && line.Contains(Named("LW_Preach_TabActive", fourth)) && line.Contains(former.name), "the tab of both faiths: " + line);
        if (mark < 1f)
        {
            s.faithShares = new List<float> { 1f - mark - 0.01f, mark + 0.01f };
            s.faithKeys = new List<string> { Faiths.KeyOf(Faiths.OwnerFaith(s)), key };
            Days(1);
            line = FaithSpread.TabLine(s);
            Check(old.left <= 0f && FaithSpread.BanEnd(World, s.Settlement, key) > 0 && line?.Split('\n').Length == 2, "the tab hides the ban of a former faith: " + line);
        }
        // Done and not forbidden: nothing to tell of it any more.
        old.left = 0f;
        old.banUntil = -1;
        FaithSpread.ResetStatics();
        line = FaithSpread.TabLine(s);
        Check(line != null && !line.Contains("\n") && line.StartsWith(yours), "the tab still shows a former faith nobody preaches: " + line);
    }

    private static void Told(CompSettlementLife s)
    {
        Reset(s, share: 0.095f);
        Home(s);
        Home(s);
        List<string> told = Messages(() => Days(3));
        Check(Says(told, "LW_Preach_Rooted", s), "taking root: " + string.Join(" | ", told));
        // Under a ruler who follows it, so that nobody forbids it on the way.
        WithRulerOfOurs(s.Settlement.Faction, () =>
        {
            Mix(s, 0.495f);
            told = Messages(() => Days(3));
        });
        Check(Says(told, "LW_Preach_Largest", s), "the largest faith: " + string.Join(" | ", told));
        Mix(s, 0.05f);
        Home(s);
        told = Messages(() => Days(8)); // not as far as the strictest mark
        Check(told.Count == 0, "told again: " + string.Join(" | ", told));
        // What stood there before the first of them came is no news.
        Reset(s, share: 0.12f);
        Home(s);
        told = Messages(() => Days(1));
        Check(told.Count == 0, "an old following was told as news: " + string.Join(" | ", told));
    }

    private static void Forbidden(CompSettlementLife s)
    {
        Faction f = s.Settlement.Faction;
        float mark = FaithSpread.BanMark(s.Settlement, Ours);
        Check(mark is >= 0.149f and <= 0.301f, "the mark is " + mark);
        Reset(s, share: mark + 0.01f);
        Goodwill(f, 0);
        PreacherRecord first = Home(s), second = Home(s);
        int before = f.PlayerGoodwill, entries = World.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyFaithForbidden);
        List<string> told = Messages(() => Days(1));
        Check(first.left <= 0f && second.left <= 0f && Near(Share(s), mark + 0.01f), "the preachers were not silenced");
        Check(f.PlayerGoodwill == before - FaithSpread.BanGoodwill, $"goodwill went from {before} to {f.PlayerGoodwill}");
        string text = string.Join(" ", told);
        Check(text.Contains(first.name) && text.Contains(second.name) && text.Contains("-4") && !text.Contains("LW_"), "the ban: " + text);
        Check(World.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyFaithForbidden) == entries + 1, "no line in the Chronicle");
        int now = Find.TickManager.TicksGame;
        Check(FaithSpread.BanEnd(World, s.Settlement, first.faith) == now + GenDate.TicksPerYear, "the ban does not last a year");
        PreacherRecord waiting = Home(s);
        Mix(s, 0.05f);
        Days(5);
        Check(Near(waiting.left, FaithSpread.PeoplePerSeason) && Near(Share(s), 0.05f), "preached under the ban");
        FaithSpread.ResetStatics();
        string line = FaithSpread.TabLine(s);
        Check(line != null && line.Contains((GenDate.TicksPerYear).ToStringTicksToPeriod(allowSeconds: false)) && line.Contains(first.name) && !line.Contains("LW_")
            && line.Contains(Named("LW_Preach_TabWaiting", waiting)), "the tab under a ban: " + line);
        first.answeredBy = -2; // the town fell to others
        Check(FaithSpread.BanEnd(World, s.Settlement, first.faith) < 0, "a new owner is bound by the old ban");
        first.answeredBy = f.loadID;
        first.banUntil = now;
        Days(1);
        Check(waiting.left < FaithSpread.PeoplePerSeason && Share(s) > 0.05f, "no preaching after the ban");
        FaithSpread.ResetStatics();
        line = FaithSpread.TabLine(s);
        Check(line != null && line.Contains(Named("LW_Preach_TabActive", waiting)), "the tab while they preach: " + line);
    }

    private static void HeldTown(CompSettlementLife s)
    {
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        float mark = FaithSpread.BanMark(town, Ours);
        string warning = "LW_Preach_BanMark".Translate(mark.ToStringPercent("0.#").Named("MARK")).Resolve().StripTags();
        var record = new TributaryRecord { settlementId = town.ID, clientFactionId = f.loadID, state = TributaryState.Yielded };
        var was = (s.population, s.faithKeys, s.faithShares, World.lw_preachers, World.lw_faithAnswers, World.chronicle, f.PlayerGoodwill);
        using var messages = new CommissionChecks.MessageScope();
        try
        {
            World.tributaries.Add(record);
            World.chronicle = new ChronicleLog();
            Reset(s, share: 0.095f);
            Goodwill(f, 0);
            int before = f.PlayerGoodwill;
            PreacherRecord first = Home(s);
            Check(FaithSpread.TabLine(s)?.StripTags().Contains(warning) == true, "no warning before the hold");
            Tributaries.BeginHold(World, record);
            Check(FaithSpread.TabLine(s)?.StripTags().Contains(warning) == false, "the tab kept the warning on taking the town");
            List<string> told = Messages(() => Days(2));
            Check(Says(told, "LW_Preach_Rooted", s) && told.All(t => !t.Contains(warning)), "a held town taking root: " + string.Join(" | ", told));

            // Cross the mark, then start a day above it.
            Mix(s, mark - 0.002f);
            told = Messages(() => Days(2));
            Check(Share(s) > mark && first.left > 0f && first.banUntil < 0 && told.Count == 0, "a held town forbade the faith");
            Check(World.lw_faithAnswers == null && f.PlayerGoodwill == before && !World.chronicle.entries.Any(e => e.def == LWChronicleDefOf.LW_ColonyFaithForbidden),
                "a held town charged or recorded a ban");
            Check(FaithSpread.TabLine(s)?.StripTags().Contains(warning) == false, "the held town warns of a ban");
            record.state = TributaryState.Released;
            Check(FaithSpread.TabLine(s)?.StripTags().Contains(warning) == true && f.PlayerGoodwill == before, "the tab missed release or charged for the hold");
            Days(1);
            Check(first.banUntil > 0 && f.PlayerGoodwill == before - FaithSpread.BanGoodwill && World.lw_faithAnswers?.Count == 1,
                "expected one ban on the first day after release");

            // The same rulers submit again. Only those still waiting can preach.
            PreacherRecord waiting = Home(s);
            record.resubmit = true;
            Tributaries.BeginHold(World, record);
            Check(FaithSpread.BanEnd(World, town, first.faith) < 0 && FaithSpread.TabLine(s)?.Contains(Named("LW_Preach_TabActive", waiting)) == true,
                "the old ban still stands in the held town");
            waiting.left = 0.3f;
            Days(1);
            Check(first.left == 0f && waiting.left == 0f && waiting.banUntil < 0, "the last day in a held town");
            record.state = TributaryState.Lost;
            Days(1);
            Check(FaithSpread.BanMark(town, Ours) == mark && FaithSpread.BanEnd(World, town, first.faith) < 0
                && f.PlayerGoodwill == before - FaithSpread.BanGoodwill && World.lw_faithAnswers?.Count == 1,
                "losing the town revived a ban or charged for past preaching");
            Tributaries.BeginHold(World, record);
            Glad(s);
        }
        finally
        {
            World.tributaries.Remove(record);
            (s.population, s.faithKeys, s.faithShares, World.lw_preachers, World.lw_faithAnswers, World.chronicle, _) = was;
            FaithSpread.ResetStatics();
            Goodwill(f, was.PlayerGoodwill);
        }
    }

    /// <summary>An assault caps the displayed goodwill, but the ban is charged once to the base value and appears when the map closes.</summary>
    private static void AttackGoodwill(CompSettlementLife s)
    {
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        Faction player = Faction.OfPlayer;
        FactionRelation relation = f.RelationWith(player), back = player.RelationWith(f);
        int goodwill = relation.baseGoodwill;
        FactionRelationKind kind = relation.kind;
        TributaryChecks.Assault attack = null;
        try
        {
            float mark = FaithSpread.BanMark(s.Settlement, Ours);
            Reset(s, share: mark + 0.01f);
            // The hostile threshold makes the attack fixture's own relation change a no-op.
            Goodwill(f, -75);
            attack = TributaryChecks.Attack(town);
            Find.GoodwillSituationManager.RecalculateAll(canSendHostilityChangedLetter: false);
            Check(Find.GoodwillSituationManager.GetMaxGoodwill(f) == -80 && f.PlayerGoodwill == -80,
                $"the attack fixture did not cap goodwill: {f.PlayerGoodwill}");
            int before = f.BaseGoodwillWith(player);
            Home(s);
            Days(1);
            int after = f.BaseGoodwillWith(player);
            FaithAnswer[] answers = World.lw_faithAnswers?.Where(a => a.factionId == f.loadID).ToArray() ?? Array.Empty<FaithAnswer>();
            Check(after == before - FaithSpread.BanGoodwill, $"the cap hid the base change: {before} -> {after}");
            Check(answers.Length == 1 && answers[0].amount == FaithSpread.BanGoodwill,
                $"the cap hid the answer: {answers.Length} change(s)");
            Check(f.PlayerGoodwill == -80, $"the attack cap did not hold the change: {f.PlayerGoodwill}");
            TributaryChecks.Leave(attack);
            attack = null;
            Find.GoodwillSituationManager.RecalculateAll(canSendHostilityChangedLetter: false);
            Check(f.PlayerGoodwill == after && after == before - FaithSpread.BanGoodwill,
                $"the full value did not return: {f.PlayerGoodwill}, base {after}");
        }
        finally
        {
            if (attack != null) TributaryChecks.Leave(attack);
            relation.baseGoodwill = back.baseGoodwill = goodwill;
            relation.kind = back.kind = kind;
            Find.GoodwillSituationManager.RecalculateAll(canSendHostilityChangedLetter: false);
        }
    }

    /// <summary>The last word of the last preacher takes the faith over the mark: the rulers answer on that day, not when the next one comes.</summary>
    private static void LastDay(CompSettlementLife s)
    {
        Faction f = s.Settlement.Faction;
        float mark = FaithSpread.BanMark(s.Settlement, Ours);
        Reset(s, share: mark - 0.002f);
        Goodwill(f, 0);
        PreacherRecord last = Home(s);
        last.left = 0.3f;
        int before = f.PlayerGoodwill;
        List<string> told = Messages(() => Days(1));
        Check(Share(s) >= mark && last.left <= 0f, $"the fixture did not cross the mark of {mark}: {Share(s)}");
        Check(FaithSpread.BanEnd(World, s.Settlement, last.faith) > 0 && before - f.PlayerGoodwill == FaithSpread.BanGoodwill && string.Join(" ", told).Contains(last.name),
            "a last day over the mark was not answered: " + string.Join(" | ", told));
    }

    private static void YearOfAnswers(CompSettlementLife s)
    {
        Faction f = s.Settlement.Faction;
        Reset(s, share: FaithSpread.BanMark(s.Settlement, Ours) + 0.01f);
        Goodwill(f, 0);
        int before = f.PlayerGoodwill;
        for (int i = 0; i < 6; i++)
        {
            Home(s);
            Days(1);
            foreach (PreacherRecord r in World.lw_preachers) r.banUntil = -1;
        }
        Check(before - f.PlayerGoodwill == AidRequests.FilledGoodwill, $"six bans in a year cost {before - f.PlayerGoodwill} goodwill");
        // A year after the first of them only that one is forgotten.
        World.lw_faithAnswers[0].tick -= GenDate.TicksPerYear;
        int freed = World.lw_faithAnswers[0].amount;
        before = f.PlayerGoodwill;
        for (int i = 0; i < 2; i++)
        {
            Home(s);
            Days(1);
            foreach (PreacherRecord r in World.lw_preachers) r.banUntil = -1;
        }
        Check(before - f.PlayerGoodwill == freed && World.lw_faithAnswers.Sum(a => a.amount) == AidRequests.FilledGoodwill,
            $"a year after an answer of {freed} the next ones cost {before - f.PlayerGoodwill}");
    }

    private static void Glad(CompSettlementLife s)
    {
        Faction f = s.Settlement.Faction;
        Reset(s, share: 0.6f);
        Goodwill(f, 0);
        int before = f.PlayerGoodwill;
        WithRulerOfOurs(f, () =>
        {
            Pawn p = Convert(f);
            List<string> told = Messages(() => Home(s, p));
            Check(f.PlayerGoodwill - before == FaithSpread.GladGoodwill, $"a glad ruler gave {f.PlayerGoodwill - before}");
            string glad = "LW_Preach_Glad".Translate((p.Name?.ToStringShort ?? p.LabelShort).Named("NAME"), Ours.name.Named("FAITH"),
                s.Settlement.Label.Named("TOWN"), f.Name.Named("FACTION"), FaithSpread.GladGoodwill.ToStringWithSign().Named("GOODWILL")).Resolve().StripTags();
            Check(MessageLines.Split(glad).All(told.Contains), "missing the ruler's thanks: " + string.Join(" | ", told));
            Days(1);
            Check(FaithSpread.BanMark(s.Settlement, Ours) > 1f && World.lw_preachers.All(r => r.banUntil < 0 && r.left > 0f), "a ruler of the faith forbade it");
        });
    }

    /// <summary>The ban of a conqueror does not wipe out what the former rulers gave this year.</summary>
    private static void Conquered(CompSettlementLife s)
    {
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        Faction other = World.factionStates.Select(x => x.faction).FirstOrDefault(x => x != null && x != f && !x.defeated && x.leader != null && FaithSpread.RulerBanMark(x, Ours) < 1f
            && x.CanChangeGoodwillFor(Faction.OfPlayer, 1));
        if (other == null)
        {
            Log.Message("[LivingWorld:test] faith spread: no second people that would forbid it, the conquest is not checked");
            return;
        }
        Reset(s, share: 0.6f);
        Goodwill(f, 0);
        int others = other.PlayerGoodwill, before = f.PlayerGoodwill;
        WithRulerOfOurs(f, () =>
        {
            for (int i = 0; i < 8; i++) Home(s);
            Check(f.PlayerGoodwill - before == AidRequests.FilledGoodwill, $"eight welcomes in a year gave {f.PlayerGoodwill - before}");
            Goodwill(other, 0);
            string forbidden = null;
            try
            {
                town.SetFaction(other);
                Days(1);
                Check(FaithSpread.BanEnd(World, town, Faiths.KeyOf(Ours)) > 0 && other.PlayerGoodwill == -FaithSpread.BanGoodwill, "the conqueror did not forbid it");
                forbidden = FaithSpread.TabLine(s);
            }
            finally { town.SetFaction(f); }
            Check(FaithSpread.BanEnd(World, town, Faiths.KeyOf(Ours)) < 0, "the conqueror's ban survived the change of owner");
            Check(forbidden != null && FaithSpread.TabLine(s) != forbidden, "the tab shows the ban of rulers who are gone: " + forbidden);
            Home(s);
            Check(f.PlayerGoodwill - before == AidRequests.FilledGoodwill, $"after the conquest the year's welcomes gave {f.PlayerGoodwill - before}");
        });
        Goodwill(other, others);
    }

    private static void Drift(CompSettlementLife s)
    {
        Faction f = s.Settlement.Faction;
        bool all = Faiths.TestStepAll;
        Reset(s, share: 0.6f);
        Home(s);
        try
        {
            Faiths.TestStepAll = true;
            for (int i = 0; i < 3; i++) Faiths.DailyStep(World, 1f);
        }
        finally { Faiths.TestStepAll = all; }
        Check(!f.ideos.Has(Ours) && Share(s) > 0.5f, "the faction took the colony's faith up, or the town may not drift");
        // A town that is full of faiths keeps the one that was brought.
        if (!Crowd(s)) return;
        foreach (string carried in new[] { Faiths.KeyOf(Ours), "none", null })
        {
            bool brought = carried == Faiths.KeyOf(Ours);
            Reset(s);
            // A faith that is gone from the world leaves no place behind for others.
            if (carried != null) Home(s).faith = carried;
            Crowd(s);
            Faiths.TestTownStep(World, s, 1f);
            Check(Share(s) > 0f == brought, brought ? "a full town dropped the faith" : $"a full town keeps a fourth faith that nobody brought ({carried ?? "no record"})");
        }
        // What one person won in a day is little in a city, but they go on.
        Reset(s, 600f);
        PreacherRecord speaker = Home(s);
        Days(1);
        Faiths.TestTownStep(World, s, 1f);
        Check(Share(s) is > 0f and < 0.001f, "a city dropped the first of the faith: " + Share(s));
        speaker.left = 0f;
        Faiths.TestTownStep(World, s, 1f);
        Check(Share(s) <= 0f, "a city keeps a trace nobody preaches any more");
    }

    /// <summary>The town's mix becomes three faiths and ours as the fourth, the smallest.</summary>
    private static bool Crowd(CompSettlementLife s)
    {
        List<Ideo> others = Find.IdeoManager.IdeosListForReading.Where(i => i != Ours && i != Faiths.OwnerFaith(s) && Faiths.Resolve(Faiths.KeyOf(i)) == i).Take(2).ToList();
        if (others.Count < 2 || Tuning.T.faithMaxPerTown != 3)
        {
            Check(false, "needs two more faiths and three to a town");
            return false;
        }
        s.faithKeys = new List<string> { Faiths.KeyOf(Faiths.OwnerFaith(s)), Faiths.KeyOf(others[0]), Faiths.KeyOf(others[1]), Faiths.KeyOf(Ours) };
        s.faithShares = new List<float> { 0.4f, 0.3f, 0.25f, 0.05f };
        return true;
    }

    /// <summary>The run with the switch off: the case picks its own town and leaves it as it was.</summary>
    private static void SwitchedOff()
    {
        CompSettlementLife s = World.activeSettlements.FirstOrDefault(t => t.Active && t.Settlement.Faction != null && Faiths.EnsureMix(t) && Ours != null
            && FaithSpread.BanMark(t.Settlement, Ours) < 1f);
        if (s == null)
        {
            Check(false, "needs a colony ideoligion and a town whose rulers would forbid it");
            return;
        }
        var was = (s.population, s.faithKeys, s.faithShares, s.faithMajority);
        try { SwitchedOff(s); }
        finally
        {
            (s.population, s.faithKeys, s.faithShares, s.faithMajority) = was;
            World.lw_preachers = null;
            World.lw_faithAnswers = null;
            FaithSpread.ResetStatics();
            Faiths.TestInvalidate();
        }
    }

    /// <summary>With the switch off a town full of faiths keeps the one that was brought: its share moves only as the towns' own drift moves it, the record waits, and
    /// both go on once the switch is on again.</summary>
    private static void SwitchedOff(CompSettlementLife s)
    {
        bool stored = LivingWorldMod.Stored.faithSpread;
        try
        {
            LivingWorldMod.Stored.faithSpread = true;
            Reset(s);
            PreacherRecord r = Home(s);
            Check(r is { left: > 0f }, "the fixture's convert does not preach");
            if (r == null || !Crowd(s)) return;
            float left = r.left;
            for (int i = 0; i < 4; i++) Faiths.TestTownStep(World, s, 1f);
            float drifted = Share(s);
            Crowd(s);
            LivingWorldMod.Stored.faithSpread = false;
            for (int i = 0; i < 4; i++)
            {
                Days(5);
                Faiths.TestTownStep(World, s, 1f);
            }
            Check(drifted > 0f && Share(s) == drifted, $"off, a full town went to {Share(s)} of the faith, by its own drift {drifted}");
            LivingWorldMod.Stored.faithSpread = true;
            Check(World.lw_preachers is { Count: 1 } && World.lw_preachers[0] == r && r.left == left && r.banUntil < 0 && Share(s) == drifted, "off and on again changed the record or the share");
            Days(1);
            Check(Share(s) > drifted && r.left < left, "on again, and the one who waited does not go on");
        }
        finally { LivingWorldMod.Stored.faithSpread = stored; }
    }

    /// <summary>Off: nobody is written down, nobody preaches, nothing is shown; what is written down waits.</summary>
    private static void Inert()
    {
        World.lw_preachers = null;
        FaithSpread.ResetStatics();
        CompSettlementLife s = World.activeSettlements.First(t => t.Active);
        Pawn colonist = Neighbourhood.Home.mapPawns.FreeColonistsSpawned.First();
        FaithSpread.CameHome(colonist, s.Settlement, since: null);
        Check(World.lw_preachers == null, "off, and someone counts");
        string faith = Ours == null ? "none" : Faiths.KeyOf(Ours);
        var waiting = new PreacherRecord { pawnId = int.MaxValue, name = "Hal", townId = s.Settlement.ID, faith = faith, left = 3f };
        World.lw_preachers = new List<PreacherRecord> { waiting };
        float share = TownMix.Get(s.faithKeys, s.faithShares, faith);
        Days(3);
        Check(Near(waiting.left, 3f) && Near(TownMix.Get(s.faithKeys, s.faithShares, faith), share), "off, and someone preaches");
        Check(FaithSpread.TabLine(s) == null && (Dlc.Faiths || FaithSpread.Carried(World, s) == null), "off, and the town shows it");
        World.lw_preachers = null;
    }

    private static void BanMarkText(CompSettlementLife s)
    {
        Faction f = s.Settlement.Faction;
        float mark = FaithSpread.BanMark(s.Settlement, Ours);
        Check(mark <= 1f, "the fixture's rulers never forbid it");
        Reset(s, share: 0.095f);
        Pawn convert = Convert(f);
        Home(s, convert);
        List<string> told = Messages(() => Days(2));
        string tab = FaithSpread.TabLine(s)?.StripTags();
        string warning = "Its rulers will forbid it at " + mark.ToStringPercent("0.#");
        Check(tab != null && tab.Contains(warning), "the tab does not tell the ban mark: " + tab);
        Check(told.Any(t => t.Contains(warning)), "the root message does not tell the ban mark: " + string.Join(" | ", told));
        // The same tab, share and preachers in the same hour, under a different ruler.
        Pawn ruler = f.leader;
        try
        {
            f.leader = convert;
            string changed = FaithSpread.TabLine(s)?.StripTags();
            Check(changed != null && !changed.Contains(warning), "the tab kept the previous ruler's ban mark: " + changed);
        }
        finally { f.leader = ruler; }
        Check(FaithSpread.TabLine(s)?.StripTags().Contains(warning) == true, "the tab lost the returning ruler's ban mark");
        Reset(s, share: 0.095f);
        WithRulerOfOurs(f, () =>
        {
            Home(s);
            told = Messages(() => Days(2));
            tab = FaithSpread.TabLine(s)?.StripTags();
        });
        Check(tab != null && !tab.Contains("Its rulers will forbid it"), "a sharing ruler is told to forbid: " + tab);
        Check(told.All(t => !t.Contains("Its rulers will forbid it")), "a sharing ruler's message tells a ban: " + string.Join(" | ", told));
    }

    private static void RulerUnrest(CompSettlementLife s)
    {
        Reset(s);
        Faction f = s.Settlement.Faction;
        Ideo main = Faiths.OwnerFaith(s);
        var keys = s.faithKeys;
        var shares = s.faithShares;
        WithRulerOfOurs(f, () =>
        {
            Ideo other = Former(s);
            if (other == null)
            {
                Check(false, "needs a third faith for the ruler's unrest");
                return;
            }
            try
            {
                s.faithKeys = new List<string> { Faiths.KeyOf(main), Faiths.KeyOf(Ours), Faiths.KeyOf(other) };
                s.faithShares = new List<float> { 0.1f, 0.3f, 0.6f };
                float own = 0.4f;
                float want = Mathf.Min(Tuning.T.faithUnrest * Mathf.Clamp01((0.5f - own) / 0.5f) * Faiths.Intolerance(main), Tuning.T.faithUnrestMax);
                float got = Faiths.UnrestTerm(s);
                Check(Near(got, want), $"the ruler's faith did not count towards unrest: {got:F4}, expected {want:F4}");
            }
            finally { s.faithKeys = keys; s.faithShares = shares; }
        });
    }

    private static void Stopped(CompSettlementLife s)
    {
        Reset(s);
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        Map map = Neighbourhood.Home;
        Pawn captive = Convert(f);
        GenSpawn.Spawn(captive, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
        PreacherRecord held = Home(s, captive);
        captive.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        Check(Prisoners.RecordOf(captive) != null, "the fixture's pawn was not captured");
        Check(held != null && held.left == 0f, $"a prisoner kept preaching: {held?.left}");
        if (captive.Spawned) captive.Destroy();
        World.prisoners.RemoveAll(r => r.pawn == captive);

        Pawn joined = Convert(f);
        PreacherRecord joinedRecord = Home(s, joined);
        joined.SetFaction(Faction.OfPlayer);
        Check(joinedRecord != null && joinedRecord.left == 0f, $"someone who joined the colony kept preaching: {joinedRecord?.left}");
        joined.SetFaction(f);
        World.roots.RemoveAll(r => r.pawn == joined);

        // Death ends it, for somebody the world remembers and for anybody else; who brought the faith stays written down.
        foreach (bool remembered in new[] { false, true })
        {
            Reset(s, share: 0.05f);
            Pawn dead = Convert(f);
            Find.WorldPawns.PassToWorld(dead);
            if (remembered) Check(Figures.RegisterFreed(dead, town, null) != null, "the fixture's person is not remembered");
            Check(Figures.Of(dead) != null == remembered, "the fixture's person is no figure, or one that should not be");
            PreacherRecord record = Home(s, dead);
            Check(record is { left: > 0f } && FaithSpread.TabLine(s)?.Contains(Named("LW_Preach_TabActive", record)) == true, "the fixture's convert does not preach");
            dead.Kill(null);
            Check(dead.Dead && record is { left: 0f } && RecordOf(dead) == record, $"the dead go on preaching, or are forgotten (a figure: {remembered}): {record?.left}");
            if (record == null) continue;
            string tab = FaithSpread.TabLine(s);
            Check(tab?.Contains(Named("LW_Preach_TabPast", record)) == true && !tab.Contains(Named("LW_Preach_TabActive", record)), "the tab still shows the dead at work: " + tab);
            float share = Share(s);
            Days(3);
            Check(Share(s) == share, "the dead won somebody over");
        }
    }

    // ---- The save ----

    private static void BeforeSave()
    {
        CompSettlementLife s = World.activeSettlements.First(t => t.Active);
        Pawn colonist = Neighbourhood.Home.mapPawns.FreeColonistsSpawned.First();
        savedTown = s.Settlement.ID;
        savedPawn = colonist.thingIDNumber;
        savedBan = Find.TickManager.TicksGame + GenDate.TicksPerDay;
        World.lw_preachers = new List<PreacherRecord>
        {
            new()
            {
                pawnId = savedPawn, name = "Hal", townId = savedTown, faith = "Ideo_1", weight = 3, left = 7.5f, told = 1,
                answeredBy = s.Settlement.Faction.loadID, banUntil = savedBan
            },
            new() { pawnId = int.MaxValue, name = "Ree", townId = savedTown, faith = "Ideo_1" }
        };
        World.lw_faithAnswers = new List<FaithAnswer> { new() { factionId = 7, amount = 4, tick = 5 } };
        World.lw_downed = new List<DownedRecord> { new() { pawnId = int.MaxValue, factionId = 7, townId = savedTown, townName = "Hill" } };
    }

    private static void AfterReload()
    {
        CompSettlementLife s = Find.WorldObjects.Settlements.First(t => t.ID == savedTown).GetComponent<CompSettlementLife>();
        Check(World.lw_preachers is { Count: 2 } list && list[0] is { name: "Hal", faith: "Ideo_1", weight: 3, told: 1 } r
            && r.pawnId == savedPawn && r.townId == savedTown && Near(r.left, 7.5f) && r.answeredBy == s.Settlement.Faction.loadID && r.banUntil == savedBan
            && list[1] is { left: 0f, banUntil: -1, answeredBy: -1, weight: 1 }, "changed on reload");
        Check(World.lw_faithAnswers is { Count: 1 } answers && answers[0] is { factionId: 7, amount: 4, tick: 5 }, "what the rulers answered is lost on reload");
        Check(World.lw_downed is { Count: 1 } downed && downed[0] is { pawnId: int.MaxValue, factionId: 7, townName: "Hill" } d && d.townId == savedTown, "the town of someone who went down is lost on reload");
        Pawn colonist = Neighbourhood.Home.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.thingIDNumber == savedPawn);
        Check(colonist != null, "the fixture's colonist is gone after the reload");
        Check(Dlc.FaithSpread == expectSpread, $"expected Dlc.FaithSpread={expectSpread} after reload");
        if (colonist != null)
        {
            Ideo previous = colonist.Ideo;
            try
            {
                if (expectSpread && Ours != null && previous != Ours) colonist.ideo.SetIdeo(Ours);
                FaithSpread.CameHome(colonist, s.Settlement, since: null);
            }
            finally { if (colonist.Ideo != previous) colonist.ideo.SetIdeo(previous); }
        }
        Check(World.lw_preachers?.Count == 2, "counted again after a reload");
        reloaded = true;
    }

    private static IEnumerable<string> Finish()
    {
        Check(reloaded, "missing reload");
        LivingWorldMod.PrepareForRemoval();
        Check(!Dlc.FaithSpread && World?.lw_preachers == null && World?.lw_faithAnswers == null && World?.lw_downed == null, "left after removal");
        return failures;
    }
}
