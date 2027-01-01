using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

// Observe the actual near placement before PaySilver undoes a partial merge. Neither patch changes placement.
internal sealed class PackedDrop : IDisposable
{
    private readonly Map map;
    private readonly IntVec3 spot;
    private readonly List<Thing> fill = new();
    private readonly List<(Thing stack, int count)> existing = new();
    private readonly Thing partial;
    private static PackedDrop current;
    private readonly Harmony rig = new(LivingWorldStartup.HarmonyId + ".packedDrop");
    internal int pins, failures;
    internal int Silver => map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(t => t.stackCount);

    internal PackedDrop(Map map, IntVec3? location = null)
    {
        this.map = map;
        spot = location ?? GenRadial.RadialCellsAround(map.Center, 12, true).First(c =>
            c.Standable(map) && !c.Fogged(map) && c.GetItemCount(map) == 0 && c.GetEdifice(map) == null);
        try
        {
            foreach (IntVec3 c in GenRadial.RadialCellsAround(spot, 12.9f, true))
            {
                if (!c.InBounds(map) || !GenSpawn.CanSpawnAt(ThingDefOf.Silver, c, map, Rot4.North)) continue;
                foreach (Thing silver in c.GetThingList(map).Where(t => t.def == ThingDefOf.Silver))
                {
                    existing.Add((silver, silver.stackCount));
                    silver.stackCount = silver.def.stackLimit;
                }
                int slots = c.GetMaxItemsAllowedInCell(map) - c.GetItemCount(map);
                for (int i = 0; i < slots; i++)
                {
                    Thing t = ThingMaker.MakeThing(c == spot && i == 0 ? ThingDefOf.Silver : ThingDefOf.Steel);
                    if (t.def == ThingDefOf.Silver)
                    {
                        partial = t;
                        t.stackCount = t.def.stackLimit - 1;
                    }
                    fill.Add(t);
                    GenSpawn.Spawn(t, c, map);
                }
            }
            if (partial == null) throw new InvalidOperationException("SKIP no partial stack slot");
            rig.Patch(AccessTools.Method(typeof(DropCellFinder), nameof(DropCellFinder.TradeDropSpot)),
                postfix: new HarmonyMethod(typeof(PackedDrop), nameof(Pin)));
            rig.Patch(AccessTools.Method(typeof(GenPlace), nameof(GenPlace.TryPlaceThing),
                new[] { typeof(Thing), typeof(IntVec3), typeof(Map), typeof(ThingPlaceMode), typeof(Action<Thing, int>),
                    typeof(Predicate<IntVec3>), typeof(Rot4?), typeof(int) }), postfix: new HarmonyMethod(typeof(PackedDrop), nameof(Observe)));
            current = this;
        }
        catch { Dispose(); throw; }
    }

    private static void Pin(Map map, ref IntVec3 __result)
    {
        if (current?.map != map) return;
        current.pins++;
        __result = current.spot;
    }

    private static void Observe(Thing thing, Map map, bool __result)
    {
        if (current?.map == map && !__result && thing.def == ThingDefOf.Silver &&
            current.partial.stackCount == ThingDefOf.Silver.stackLimit) current.failures++;
    }

    public void Dispose()
    {
        current = null;
        rig.UnpatchAll(rig.Id);
        foreach (Thing t in fill) if (!t.Destroyed) t.Destroy();
        foreach (var pair in existing) pair.stack.stackCount = pair.count;
        Log.Message($"[LivingWorld:test] packed pins={pins} partial+false={failures}");
    }
}

public static partial class PrisonerChecks
{
    [HarmonyPatch(typeof(PrisonerChecks), nameof(Register))]
    private static class AuditC
    {
        private static void Postfix()
        {
            if (AutoTest.Plan != "prisoners") return;
            Log.Message("[LivingWorld:test] auditC registered C1 C2 C5 expected=3");
            int count = 0;
            AutoTest.AfterReload.Add(() =>
            {
                DX x = DFixture(LivingWorldComponent.Instance, Neighbourhood.Home);
                if (x == null) { FixtureSkip("auditC", "no two-town faction"); return; }
                try
                {
                    DCase(x, "C1", () => Food(x, false));
                    DCase(x, "C1", () => Food(x, false, shortFunds: true)); count++;
                    DCase(x, "C2", () => Food(x, true));
                    DCase(x, "C2", () => Ransom(x, false));
                    DCase(x, "C2", () => Ransom(x, false, shortFunds: true));
                    DCase(x, "C2", () => Ransom(x, false, unanswered: true)); count++;
                    DCase(x, "C5", () => Ransom(x, true));
                    DCase(x, "C5", () => LostHome(x));
                    DCase(x, "C5", () => BountyHome(x));
                    foreach (bool prepared in new[] { false, true })
                        DCase(x, "C5", () => DisabledDeath(x, prepared));
                    count++;
                }
                finally { DRestoreWorld(x); }
            });
            AutoTest.Checks.Add(() => AuditCount("C", count, 3));
        }

        private static void Food(DX x, bool packed, bool shortFunds = false)
        {
            DStance(x.f, 0, false);
            var prior = x.map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
                .Where(t => t.def.ingestible?.IsMeal == true && !t.IsForbidden(Faction.OfPlayer)).ToList();
            var imports = x.tl.importsDaily?.ToArray();
            Pawn p = DSpawn(x, DFresh(x, x.f));
            Lord lord = LordMaker.MakeNewLord(x.f, new LordJob_VisitColony(x.f, x.map.Center), x.map, new[] { p });
            Bridge.ContextOf(lord).originId = x.t.ID; // the group's own record names the nearest town of its people
            Thing meals = ThingMaker.MakeThing(ThingDefOf.MealSimple);
            Thing forbidden = null;
            var always = (VisitorPleas.TestAlways, VisitorPleas.StatPleas);
            IntVec3 MealCell() => GenRadial.RadialCellsAround(x.map.Center, 12, true).First(c =>
                c.Standable(x.map) && !c.Fogged(x.map) && c.GetItemCount(x.map) == 0 && c.GetEdifice(x.map) == null);
            var silver = SilverSnapshot(x.map);
            try
            {
                x.fs.treasury = 12000;
                VisitorPleas.TestAlways = true;
                foreach (Thing t in prior) t.SetForbidden(true, false);
                meals.stackCount = 10;
                GenSpawn.Spawn(meals, MealCell(), x.map);
                meals.SetForbidden(false, false);
                VisitorPleas.TryPlea(x.comp, new IncidentContext { kind = ContextKind.Visit, factionId = x.f.loadID, originId = x.t.ID, originName = x.t.Label,
                    story = (byte)HomeStory.Starving, createdTicks = DNow - 4 * GenDate.TicksPerHour }, lord);
                var l = DNewLetters(x).OfType<ChoiceLetter_VisitorPlea>().Single();
                var click = l.Choices.First().action;
                float money = x.fs.treasury, fame = x.tl.fame;
                if (shortFunds)
                {
                    x.fs.treasury = l.silver - 1;
                    int before = Demands.ColonySilver(x.map);
                    click();
                    DExpect("C1", meals.Spawned && meals.stackCount == 10 && x.fs.treasury == l.silver - 1 &&
                        before == Demands.ColonySilver(x.map), "unfunded food exchange");
                    return;
                }
                if (!packed)
                {
                    forbidden = meals.SplitOff(1);
                    GenSpawn.Spawn(forbidden, MealCell(), x.map);
                    forbidden.SetForbidden(true, false);
                    click();
                    DExpect("C1", meals.Spawned && meals.stackCount == 9 && DNewLetters(x).Contains(l) && x.fs.treasury == money,
                        "short sale consumed meals or closed the offer");
                    l.map = null;
                    click();
                    DExpect("C5", !DNewLetters(x).Contains(l), "lost map left the offer open");
                    return;
                }
                // On the old path taking the meals frees their cell before placement. Keep it outside the search.
                var spot = GenRadial.RadialCellsAround(x.map.Center, 36, true).First(c =>
                    c.DistanceToSquared(meals.Position) > 14 * 14 && c.Standable(x.map) &&
                    !c.Fogged(x.map) && c.GetItemCount(x.map) == 0 && c.GetEdifice(x.map) == null);
                using (var drop = new PackedDrop(x.map, spot))
                {
                    int before = drop.Silver, expiry = l.disappearAtTick;
                    click();
                    DExpect("C2", drop.pins == 1 && drop.failures == 1 && l.disappearAtTick == expiry, "food did not hit real partial merge");
                    DExpect("C2", drop.Silver == before && meals.Spawned && meals.stackCount == 10 && DNewLetters(x).Contains(l)
                        && x.fs.treasury == money && x.tl.fame == fame, "packed food sale mutated property or letter");
                }
                int start = Demands.ColonySilver(x.map);
                click(); click();
                DExpect("C2", !meals.Spawned && !DNewLetters(x).Contains(l) && Demands.ColonySilver(x.map) == start + l.silver
                    && x.fs.treasury == money - l.silver, "food retry did not settle once");
            }
            finally
            {
                silver();
                (VisitorPleas.TestAlways, VisitorPleas.StatPleas) = always;
                if (forbidden is { Destroyed: false }) forbidden.Destroy();
                x.tl.importsDaily = imports;
                foreach (Thing t in prior) if (t.Spawned) t.SetForbidden(false, false);
                if (!meals.Destroyed) meals.Destroy();
                if (x.map.lordManager.lords.Contains(lord)) x.map.lordManager.RemoveLord(lord);
            }
        }

        private static void DisabledDeath(DX x, bool prepared)
        {
            var w = DW(x);
            Pawn p = w.pawn;
            p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            var record = Prisoners.RecordOf(p);
            int revision = LivingWorldMod.RemovalRevision;
            var before = (x.tl.captiveNews, x.fs.grievances.Count, x.comp.chronicle.Count, x.comp.revenge.Count);
            try
            {
                x.comp.preparedForRemoval = prepared;
                using var scope = prepared ? null :
                    (IDisposable)Activator.CreateInstance(AccessTools.Inner(typeof(LivingWorldMod), "RemovalScope"), true);
                DExpect("C5", record != null && Prisoners.DeathRecordAtEntry(p) == null, $"death snapshot prepared={prepared}");
                p.Kill(null);
                Prisoners.MarkDeathInCaptivity(p, record);
            }
            finally
            {
                x.comp.preparedForRemoval = false;
                AccessTools.Property(typeof(LivingWorldMod), "RemovalRevision").SetValue(null, revision);
            }
            Prisoners.DailyCheck(x.comp);
            DExpect("C5", p.Dead && !record.diedCaptive && Prisoners.RecordOf(p) == null &&
                before == (x.tl.captiveNews, x.fs.grievances.Count, x.comp.chronicle.Count, x.comp.revenge.Count),
                $"disabled death leaked effects prepared={prepared}");
        }

        private static void BountyHome(DX x)
        {
            var poster = x.comp.factionStates.Select(s => s.faction).First(p => p is { defeated: false } && p != x.f &&
                FactionState.IsSimulated(p) && !p.HostileTo(Faction.OfPlayer));
            var war = new War { id = x.comp.NextId(), factionA = poster.loadID, factionB = x.f.loadID };
            var old = (Bounties.TestNoHome, LivingWorldMod.Stored.bounties, x.comp.lastBountyTick);
            Bounty b = null;
            try
            {
                x.comp.wars.Add(war);
                LivingWorldMod.Stored.bounties = true;
                var w = DW(x);
                b = Bounties.Post(w, poster, 150);
                // The original home has disappeared. There are still other towns of this faction.
                w.homeId = b.homeId = 987654;
                w.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                var r = Prisoners.RecordOf(w.pawn);
                var l = DNewLetters(x).OfType<ChoiceLetter_BountyHandOver>().SingleOrDefault(a => a.bountyId == b.id);
                DExpect("C5", r?.homeId == w.homeId && r.homeName == w.homeName && b.phase == BountyPhase.Held &&
                    l != null && Bounties.HandOverBlocked(l) == null, "lost home erased capture or blocked bounty");
                if (l == null) return;
                Bounties.TestNoHome = true;
                Bounties.HandOver(l);
                DExpect("C5", b.phase == BountyPhase.Due && Prisoners.RecordOf(w.pawn) == null, "lost home prevented handover");
            }
            finally
            {
                x.comp.wars.Remove(war);
                x.comp.bounties.Remove(b);
                (Bounties.TestNoHome, LivingWorldMod.Stored.bounties, x.comp.lastBountyTick) = old;
            }
        }

        private static void LostHome(DX x)
        {
            var p = DSpawn(x, DFresh(x, x.f));
            var restore = SilverSnapshot(x.map);
            var owner = x.t2.Faction;
            try
            {
                x.comp.preparedForRemoval = true;
                p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                DExpect("C5", Prisoners.RecordOf(p) == null, "capture recorded after preparation");
                x.comp.preparedForRemoval = false;
                x.comp.prisoners.RemoveAll(r => r.pawn == p);
                p.guest.SetGuestStatus(null);
                int revision = LivingWorldMod.RemovalRevision;
                try
                {
                    using ((IDisposable)Activator.CreateInstance(AccessTools.Inner(typeof(LivingWorldMod), "RemovalScope"), true))
                        p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                }
                finally { AccessTools.Property(typeof(LivingWorldMod), "RemovalRevision").SetValue(null, revision); }
                DExpect("C5", Prisoners.RecordOf(p) == null, "capture recorded during preparation");
                x.comp.prisoners.RemoveAll(r => r.pawn == p);
                p.guest.SetGuestStatus(null);
                var r = CaptureFromLord(x, p, lost: true);
                float balance = x.fs.treasury;
                Prisoners.AcceptRansom(p, 100, r.capturedTick);
                DExpect("C5", p.IsPrisonerOfColony && x.fs.treasury == balance, "captured home still accepted ransom");
                if (p.IsPrisonerOfColony)
                {
                    float fame = x.tl.fame;
                    var news = x.tl.captiveNews;
                    p.guest.SetGuestStatus(null);
                    Prisoners.DailyCheck(x.comp);
                    DExpect("C5", Figures.Of(p) == null && fame == x.tl.fame && news == x.tl.captiveNews, "release credited the new owner");
                }
                var vanished = (ChoiceLetter_VisitorPlea)LetterMaker.MakeLetter(LWLetterDefOf.LW_VisitorPlea);
                vanished.kind = PleaKind.Refuge;
                vanished.Label = vanished.Text = "Refuge";
                vanished.map = x.map;
                vanished.faction = x.f;
                vanished.homeId = x.t2.ID;
                Find.LetterStack.ReceiveLetter(vanished);
                vanished.Choices.First().action();
                DExpect("C5", !DNewLetters(x).Contains(vanished), "vanished refugee still pending");
            }
            finally { if (x.t2.Faction != owner) x.t2.SetFaction(owner); restore(); }
        }

        private static PrisonerRecord CaptureFromLord(DX x, Pawn p, bool lost)
        {
            var near = Bridge.NearestSettlement(x.f, x.map.Tile);
            var source = near == x.t ? x.t2 : x.t;
            var lord = LordMaker.MakeNewLord(x.f, new LordJob_VisitColony(x.f, x.map.Center), x.map);
            try
            {
                lord.AddPawn(p);
                var ctx = Bridge.ContextOf(lord);
                if (ctx == null)
                {
                    ctx = new IncidentContext { id = x.comp.NextId(), kind = ContextKind.Visit, lordId = lord.loadID, factionId = x.f.loadID };
                    x.comp.contexts.Add(ctx);
                }
                ctx.originId = source.ID;
                ctx.originName = source.Label;
                if (lost) source.SetFaction(x.u.Faction);
                DExpect("C5", p.GetLord() == lord && Figures.Of(p) == null && source != near, "invalid origin fixture");
                p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                var r = Prisoners.RecordOf(p);
                DExpect("C5", r?.homeId == source.ID && r.homeName == ctx.originName && r.factionId == x.f.loadID,
                    $"lost lord origin expected {source.ID} got {r?.homeId}");
                return r;
            }
            finally
            {
                x.comp.contexts.RemoveAll(c => c.lordId == lord.loadID);
                if (x.map.lordManager.lords.Contains(lord)) x.map.lordManager.RemoveLord(lord);
            }
        }

        private static void Ransom(DX x, bool stale, bool shortFunds = false, bool unanswered = false)
        {
            Pawn p = DSpawn(x, DFresh(x, x.f));
            var r = CaptureFromLord(x, p, lost: false);
            x.fs.treasury = 12000;
            var restore = SilverSnapshot(x.map);
            bool now = Prisoners.TestOfferNow;
            try
            {
                Prisoners.TestOfferNow = true;
                Prisoners.DailyCheck(x.comp);
                var l = DNewLetters(x).OfType<ChoiceLetter_Ransom>().Single(a => a.prisoner == p);
                if (unanswered)
                {
                    string text = l.Text.Resolve().StripTags();
                    int goodwill = x.f.PlayerGoodwill;
                    DExpect("C2", text.Contains(r.homeName) && text.Contains($"They wait {Prisoners.OfferDays} days for your answer")
                        && l.disappearAtTick == DNow + Prisoners.OfferDays * GenDate.TicksPerDay, $"ransom town or deadline differs from its text: {text}");
                    l.disappearAtTick = DNow;
                    Find.LetterStack.LetterStackUpdate();
                    DExpect("C2", !DNewLetters(x).Contains(l) && p.IsPrisonerOfColony && Prisoners.RecordOf(p) == r && x.fs.treasury == 12000
                        && x.f.PlayerGoodwill == goodwill, $"unanswered ransom changed custody, silver or goodwill ({goodwill} -> {x.f.PlayerGoodwill})");
                    return;
                }
                l.amount = ThingDefOf.Silver.stackLimit + 50;
                var click = l.Choices.First().action;
                int entries = x.comp.chronicle.Count;
                if (shortFunds)
                {
                    x.fs.treasury = l.amount - 1;
                    int before = Demands.ColonySilver(x.map);
                    click();
                    DExpect("C2", p.IsPrisonerOfColony && Prisoners.RecordOf(p) == r && x.fs.treasury == l.amount - 1 &&
                        before == Demands.ColonySilver(x.map), "unfunded ransom released custody");
                    return;
                }
                if (stale)
                {
                    x.f.defeated = true;
                    click();
                    DExpect("C5", x.fs.treasury == 12000 && p.IsPrisonerOfColony && !DNewLetters(x).Contains(l),
                        "defeated issuer paid or left a live offer");
                    return;
                }
                using (var drop = new PackedDrop(x.map))
                {
                    int before = drop.Silver, expiry = l.disappearAtTick;
                    click();
                    DExpect("C2", drop.pins == 1 && drop.failures == 1 && l.disappearAtTick == expiry, "ransom did not hit real partial merge");
                    DExpect("C2", drop.Silver == before && p.IsPrisonerOfColony && Prisoners.RecordOf(p) == r &&
                        x.fs.treasury == 12000 && DNewLetters(x).Contains(l) && x.comp.chronicle.Count == entries,
                        "packed ransom changed silver, custody, records or letter");
                }
                int start = Demands.ColonySilver(x.map);
                click(); click();
                DExpect("C2", (!p.Spawned || p.guest.Released) && Prisoners.RecordOf(p) == null && !DNewLetters(x).Contains(l)
                    && Demands.ColonySilver(x.map) == start + l.amount && x.fs.treasury == 12000 - l.amount,
                    "ransom retry did not settle once");
                HomewardChecks.Abandon(p); // walk out, then leave the town as the fixture found it
                DExpect("C2", !p.Spawned && !p.IsPrisonerOfColony && Demands.ColonySilver(x.map) == start + l.amount
                    && x.fs.treasury == 12000 - l.amount, "ransom retry left the prisoner in custody or paid again at the edge");
            }
            finally { Prisoners.TestOfferNow = now; restore(); }
        }
    }

    internal static Action SilverSnapshot(Map map)
    {
        var before = map.listerThings.ThingsOfDef(ThingDefOf.Silver).ToDictionary(t => t, t => t.stackCount);
        return () =>
        {
            foreach (var t in map.listerThings.ThingsOfDef(ThingDefOf.Silver).ToArray())
                if (before.TryGetValue(t, out int n)) t.stackCount = n;
                else t.Destroy();
        };
    }

    internal static IEnumerable<string> AuditCount(string batch, int count, int expected)
    {
        Log.Message($"[LivingWorld:test] audit{batch} executed={count} expected={expected}");
        if (count != expected) yield return $"audit{batch}: {count}/{expected} cases ran";
    }
}

public static partial class CommissionChecks
{
    private static ThingOwner rejecting;
    private static int attempts, rejectAt, silverAtRefusal;
    private static bool RefuseSilver(ThingOwner __instance, Thing item)
    {
        if (__instance != rejecting || item.def != ThingDefOf.Silver) return true;
        if (++attempts != rejectAt) return true;
        silverAtRefusal = __instance.Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount);
        return false;
    }

    private static void RefusedPayment(TownFixture t, Caravan car, int ordinal, bool lapse = false)
    {
        if (car == null) { problems.Add("C4 SKIP no caravan"); return; }
        var rig = new Harmony(LivingWorldStartup.HarmonyId + ".townReceipt");
        var merchant = NewMerchant(t.fs.faction, t.town);
        int price = ThingDefOf.Silver.stackLimit + 75;
        t.fs.treasury = Rich;
        Commissions.Accept(OfferFor(merchant, price, false, -1));
        int id = merchant.commissionId, before = CaravanSilver(car);
        Expect(id >= 0 && merchant.commissionPrice == price && t.fs.treasury == Rich - price, "C4 unfunded town order");
        bool Deliver() => Commissions.DeliverAtTown(merchant.id, id, car, t.town);
        try
        {
            rejecting = car.PawnsListForReading.Single().inventory.innerContainer;
            attempts = 0;
            silverAtRefusal = -1;
            rejectAt = ordinal;
            rig.Patch(AccessTools.Method(typeof(ThingOwner<Thing>), "TryAdd", new[] { typeof(Thing), typeof(bool) }),
                prefix: new HarmonyMethod(typeof(CommissionChecks), nameof(RefuseSilver)));
            bool ok = Deliver();
            Log.Message($"[LivingWorld:test] auditC C4 refused stack={ordinal} attempts={attempts} inserted={silverAtRefusal-before} received={CaravanSilver(car)-before} reserve={merchant.commissionPrice}");
            Expect(silverAtRefusal - before == (ordinal - 1) * ThingDefOf.Silver.stackLimit, "C4 refusal missed prior receipt");
            Expect(attempts == ordinal && !ok && merchant.commissionId == id && Handover.Count(car, Parka) == 2 &&
                CaravanSilver(car) == before && merchant.commissionPrice == price && t.fs.treasury == Rich - price,
                $"C4 rejected stack {ordinal} changed silver, reserve or goods");
        }
        finally { rejecting = null; rig.UnpatchAll(rig.Id); }
        if (lapse)
        {
            merchant.commissionDue = Find.TickManager.TicksGame - Commissions.DueDays * GenDate.TicksPerDay - 1;
            Commissions.DailyCheck(LivingWorldComponent.Instance);
            Log.Message($"[LivingWorld:test] auditC C4 lapse received={CaravanSilver(car)-before} refund={t.fs.treasury - (Rich - price)} reserve={merchant.commissionPrice}");
            Expect(merchant.commissionDef == null && merchant.commissionPrice == 0 && t.fs.treasury == Rich &&
                CaravanSilver(car) == before && Handover.Count(car, Parka) == 2, "C4 lapse after refusal failed full refund");
            float refunded = t.fs.treasury;
            Commissions.DailyCheck(LivingWorldComponent.Instance);
            Expect(t.fs.treasury == refunded, "C4 repeated lapse refund");
            return;
        }
        Expect(Deliver() && !Deliver() && Handover.Count(car, Parka) == 0 && CaravanSilver(car) - before == price &&
            merchant.commissionDef == null && t.fs.treasury == Rich - price, $"C4 stack {ordinal} retry was not exact");
    }

    private static void MissingIssuer(LivingWorldComponent comp, Figure merchant, FactionState fs)
    {
        fs.treasury = Rich;
        Commissions.Accept(OfferFor(merchant, 100, false, -1));
        var all = Find.FactionManager.AllFactionsListForReading;
        var fac = fs.faction;
        int pos = all.IndexOf(fac);
        try
        {
            all.RemoveAt(pos);
            fs.faction = null;
            Expect(comp.FactionById(fac.loadID) == null, "C4 faction still registered");
            Commissions.DailyCheck(comp);
            Commissions.End(merchant);
            Expect(fs.treasury == Rich && merchant.commissionPrice == 0, "C4 removed faction lost refund");
        }
        finally { fs.faction = fac; all.Insert(pos, fac); }
        fs.treasury = Rich;
        Commissions.Accept(OfferFor(merchant, 100, false, -1));
        int order = merchant.commissionId;
        merchant.factionId = int.MaxValue;
        try
        {
            Commissions.DailyCheck(comp);
            Commissions.End(merchant);
            Expect(merchant.commissionPrice == 100 && merchant.commissionId == order && fs.treasury == Rich - 100,
                "C4 unprovable reserve erased");
        }
        finally { merchant.factionId = fac.loadID; }
        merchant.commissionDef = null;
        Commissions.DailyCheck(comp);
        Expect(fs.treasury == Rich && merchant.commissionPrice == 0, "C4 missing goods lost reserve");
    }

    private static void PausedRefund()
    {
        if (!crossSnapshot || OpenOrder() is not Figure f) { problems.Add("C4 SKIP no saved reserve"); return; }
        var comp = LivingWorldComponent.Instance;
        var state = comp.factionStates.Last(s => s.factionId == crossFaction);
        var before = (state.treasury, f.commissionDef, f.commissionId, f.commissionCount, f.commissionPrice, f.commissionDue, f.commissionSummoned);
        try
        {
            Commissions.End(f);
            Commissions.End(f);
            Expect(state.treasury == before.treasury + crossPrice && f.commissionPrice == 0, "C4 pre-tick refund lost");
        }
        finally
        {
            (state.treasury, f.commissionDef, f.commissionId, f.commissionCount, f.commissionPrice, f.commissionDue, f.commissionSummoned) = before;
        }
    }

    [HarmonyPatch(typeof(CommissionChecks), nameof(Register))]
    private static class AuditOrders
    {
        private static void Postfix()
        {
            if (AutoTest.Plan != "commissions") return;
            Log.Message("[LivingWorld:test] auditC registered C3 C4 expected=2");
            AutoTest.AfterReload.Insert(0, PausedRefund);
            AutoTest.OnBegin.Insert(0, RunDaily);
            AutoTest.AfterReload.Add(() =>
            {
                Expect(!Find.WorldPawns.AllPawnsAliveOrDead.Concat(Neighbourhood.Home.mapPawns.AllPawnsSpawned)
                    .Any(p => generated.Contains(p.thingIDNumber)), "C3 generated pawn survived reload");
                generated.Clear();
            });
            AutoTest.Checks.Add(() => PrisonerChecks.AuditCount("C", count, 2));
        }

        private static readonly HashSet<int> generated = new();
        private static IEnumerator<bool> fixture;
        private static readonly System.Diagnostics.Stopwatch fixtureWatch = new();
        private static int count;

        private static void RunDaily()
        {
            var rig = new Harmony(LivingWorldStartup.HarmonyId + ".dailyTail");
            try
            {
                // Bracket the real call in DailyStep. No direct invocation of its continuation.
                rig.Patch(AccessTools.Method(typeof(WarDead), nameof(WarDead.DailyCheck)),
                    postfix: new HarmonyMethod(typeof(AuditOrders), nameof(Begin)));
                rig.Patch(AccessTools.Method(typeof(PurchaseOrders), nameof(PurchaseOrders.DailyCheck)),
                    prefix: new HarmonyMethod(typeof(AuditOrders), nameof(Tail)));
                fixtureWatch.Reset();
                LivingWorldComponent.Instance.DailyStep();
                Log.Message($"[LivingWorld:test] auditC C3 fixture time inside its own daily step (wardead and purchases parts): {fixtureWatch.Elapsed.TotalMilliseconds:F1} of {LivingWorldComponent.Instance.lastDailyMs:F1} ms, not a cost in play");
            }
            catch (InvalidOperationException e) { problems.Add("C3 daily iteration aborted " + e.Message); }
            finally
            {
                rig.UnpatchAll(rig.Id);
                fixture?.Dispose();
                fixture = null;
            }
        }

        private static void Begin()
        {
            fixture = Cases();
            Step();
        }

        private static void Tail() => Step();

        private static void Step()
        {
            fixtureWatch.Start();
            try { fixture?.MoveNext(); }
            finally { fixtureWatch.Stop(); }
        }

        private static IEnumerator<bool> Cases()
        {
            var comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            var fs = comp.factionStates.FirstOrDefault(s => s.faction is { defeated: false } fac &&
                !fac.HostileTo(Faction.OfPlayer) && s.settlements.Count(t => t.Active) >= 2 && Neighbours.CanSendTraders(fac, map));
            if (fs == null) { problems.Add("C3 C4 SKIP no friendly trader with two towns"); yield break; }
            var near = Bridge.NearestSettlement(fs.faction, map.Tile);
            var town = fs.settlements.FirstOrDefault(t => t.Active && t.Settlement != near &&
                Find.WorldReachability.CanReach(t.Settlement.Tile, map.Tile))?.Settlement;
            if (near == null || town == null) { problems.Add("C3 C4 SKIP no reachable second town"); yield break; }
            var traderKind = SuccessionPawnKind(fs.faction, map);
            if (traderKind == null) { problems.Add("C3 C4 SKIP no trader pawn kind"); yield break; }
            var life = town.GetComponent<CompSettlementLife>();
            var settings = LivingWorldMod.Stored;
            var old = (fs.treasury, life.fame, settings.maxParties, settings.figures, settings.worldParties);
            var restore = NoticesChecks.SnapshotTributePresentation();
            var figures = comp.figures.ToArray();
            var lords = map.lordManager.lords.ToArray();
            var pawns = map.mapPawns.AllPawnsSpawned.ToHashSet();
            var world = Find.WorldPawns.AllPawnsAliveOrDead.ToHashSet();
            var history = comp.chronicle.Snapshot();
            var contexts = comp.contexts.ToArray();
            Rand.PushState(5231);
            try
            {
                settings.figures = settings.worldParties = true;
                settings.maxParties = 0; // the hard stop: a full map refuses no trader any more
                // FindTrader checks the pawn kind, even after the merchant takes over the generated trader's stock.
                Pawn trader = PawnGenerator.GeneratePawn(new PawnGenerationRequest(traderKind, fs.faction,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                Find.WorldPawns.PassToWorld(trader);
                Figure merchant = Figures.Register(trader, FigureRole.Merchant, town);
                if (merchant == null || trader.GetTraderCaravanRole() != TraderCaravanRole.Trader)
                {
                    problems.Add("C3 C4 SKIP no registered trader");
                    yield break;
                }
                fs.treasury = Rich;
                settings.figures = false;
                Commissions.Accept(OfferFor(merchant, 100, false, -1));
                Expect(merchant.commissionDef == null && fs.treasury == Rich, "C4 disabled offer reserved silver");
                Commissions.End(merchant);
                foreach (string route in new[] { "decline", "deliver", "daily", "visit", "expiry" })
                {
                    settings.figures = true;
                    fs.treasury = Rich;
                    Commissions.Accept(OfferFor(merchant, 100, false, -1));
                    Expect(fs.treasury == Rich - 100, "C4 setup reserve");
                    var l = OfferFor(merchant, 100, true, merchant.commissionId);
                    merchant.commissionDue = Find.TickManager.TicksGame - 30 * GenDate.TicksPerDay;
                    settings.figures = false;
                    switch (route)
                    {
                        case "decline": Commissions.Decline(l); break;
                        case "deliver": Commissions.Accept(l); break;
                        case "visit": Visit(merchant, town, map); break;
                        case "expiry": l.Removed(); break;
                        default: Commissions.DailyCheck(comp); break;
                    }
                    Expect(merchant.commissionDef == null && fs.treasury == Rich && life.fame == old.fame,
                        $"C4 {route} failed refund or changed fame");
                    Commissions.End(merchant);
                    Expect(fs.treasury == Rich, "C4 repeated refund");
                    life.fame = old.fame;
                }
                count++;
                settings.figures = true;
                MissingIssuer(comp, merchant, fs);
                Figure tail = NewMerchant(fs.faction, town);
                foreach (var m in new[] { merchant, tail })
                {
                    Commissions.Accept(OfferFor(m, 100, false, -1));
                    m.commissionSummoned = Find.TickManager.TicksGame - 10 * GenDate.TicksPerDay;
                    m.commissionDue = Find.TickManager.TicksGame;
                }
                tail.commissionDue -= 30 * GenDate.TicksPerDay;
                Expect(merchant.Available && Figures.FindFor(near.ID, FigureRole.Merchant) == null
                    && PurchaseOrders.OriginFor(fs.faction, map) == null, "C3 setup merchant or preferred origin");
                int hits = 0;
                Figure distinct = null;
                registration = () =>
                {
                    distinct = NewMerchant(fs.faction, near);
                    if (distinct != null && distinct != merchant && distinct != tail && comp.figures.Contains(distinct)) hits++;
                };
                try { Commissions.DailyCheck(comp); }
                catch (InvalidOperationException e) { problems.Add("C3 iteration aborted " + e.Message); }
                var arrivals = map.lordManager.lords.Except(lords).Where(l => l.LordJob is LordJob_TradeWithColony).ToArray();
                var arrived = arrivals.FirstOrDefault();
                var ctx = arrived == null ? null : Bridge.ContextOf(arrived);
                Pawn actual = arrived == null ? null : TraderCaravanUtility.FindTrader(arrived);
                Log.Message($"[LivingWorld:test] auditC C3 registration hits={hits} lords={arrivals.Length} origin={ctx?.originId} expected={town.ID} trader={actual?.thingIDNumber} expectedTrader={trader.thingIDNumber}");
                Expect(hits == 1 && arrivals.Length == 1 && arrived.faction == fs.faction && ctx != null &&
                    !arrived.ownedPawns.Contains(distinct.pawn), "C3 no unique immediate trader or distinct registration");
                Expect(ctx?.originId == town.ID && ctx.factionId == fs.faction.loadID && ctx.lordId == arrived.loadID,
                    "C3 wrong immediate origin");
                Expect(actual == trader, "C3 wrong immediate merchant");
                Expect(tail.commissionDef == null, "C3 skipped next order");

                // Even the last MoveNext used to throw after synchronous registration.
                // Exercise the daily continuation with just one open order.
                Commissions.End(merchant);
                Commissions.End(tail);
                Figure last = NewMerchant(fs.faction, town);
                Commissions.Accept(OfferFor(last, 100, false, -1));
                last.commissionDue = Find.TickManager.TicksGame;
                last.commissionSummoned = last.commissionDue - 10 * GenDate.TicksPerDay;
                hits = 0;
                yield return true;
                Log.Message($"[LivingWorld:test] auditC C3 real daily tail hits={hits}");
                Expect(hits == 1 && distinct != last, "C3 no distinct registration on last order");
                count++;
            }
            finally
            {
                registration = null;
                foreach (var lord in map.lordManager.lords.Except(lords).ToArray()) map.lordManager.RemoveLord(lord);
                var visitors = map.mapPawns.AllPawnsSpawned.Except(pawns).ToArray();
                foreach (var p in visitors)
                {
                    p.DeSpawn();
                    if (world.Contains(p) && !Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
                }
                var created = visitors.Concat(Find.WorldPawns.AllPawnsAliveOrDead).Except(world).Except(pawns).ToArray();
                foreach (var p in created)
                {
                    generated.Add(p.thingIDNumber);
                    p.relations?.ClearAllRelations();
                    if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                    else if (!p.Discarded) DiscardSuccessionPawn(p);
                }
                comp.chronicle.Restore(history);
                comp.contexts.Clear();
                comp.contexts.AddRange(contexts);
                made.RemoveAll(m => !figures.Contains(m));
                comp.figures.Clear();
                comp.figures.AddRange(figures);
                Figures.ResetCache();
                (fs.treasury, life.fame, settings.maxParties, settings.figures, settings.worldParties) = old;
                restore();
                Rand.PopState();
            }
        }
    }

    private static Action registration;

    [HarmonyPatch(typeof(Neighbours), nameof(Neighbours.Send))]
    private static class DuringDispatch
    {
        private static void Postfix() => registration?.Invoke();
    }
}
