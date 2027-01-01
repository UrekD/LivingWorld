using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

internal static partial class HomewardChecks
{
    // homeward, 2 days, Ideology + They Remember. Set the flag even if the mod failed to load.
    internal static bool CheckRecognition => Environment.GetEnvironmentVariable("LIVINGWORLD_REMEMBER") == "1"
        || ModLister.GetActiveModWithIdentifier(TheyRememberCompat.PackageId, ignorePostfix: true) != null;

    // Pick someone other than the first colonist. Hostility can cap positive opinions at zero.
    internal static int Favourite(Pawn p)
    {
        List<Pawn> colonists = p.Map.mapPawns.FreeColonistsSpawned.ToList();
        Pawn liked = colonists.Skip(1).First(c => c.DevelopmentalStage.Adult());
        foreach (Pawn c in colonists)
        {
            var memory = (Thought_MemorySocial)ThoughtMaker.MakeThought(ThoughtDefOf.RescuedMe);
            memory.opinionOffset = c == liked ? 100f : -100f;
            p.needs.mood.thoughts.memories.TryGainMemory(memory, c);
        }
        if (colonists.Any(c => c != liked && p.relations.OpinionOf(c) >= p.relations.OpinionOf(liked)))
            throw new InvalidOperationException("no unique favourite among the colonists");
        return liked.thingIDNumber;
    }

    // Paid releases use They Remember's neutral "walkedout", not the friendship relation.
    internal static bool Recognised(Pawn p, int favourite) => TheyRememberCompat.Active
        && p.relations.DirectRelations.SingleOrDefault(r => r.def.defName is "TR_WalkedOutBy" or "TR_Liberator") is { } link
        && link.def.defName == "TR_WalkedOutBy" && link.otherPawn.thingIDNumber == favourite;

    private sealed record PaidWalk(int PawnId, int PartyId, int Town, int FavouriteId, int Captured, string OldFaith,
        bool Merchant, float Garrison, float Treasury);

    private static readonly List<PaidWalk> paid = new();
    private static readonly Dictionary<int, int> ransomNews = new();
    private static bool recognised;

    private static bool RecognitionRun => AutoTest.Days == 2 || CheckRecognition;

    private static void RegisterRecognition()
    {
        if (!RecognitionRun) return;
        AutoTest.BeforeSave.Add(() => Case("two converted captives", StagePaid, clear: false));
        AutoTest.Checks.Add(() => recognised ? Array.Empty<string>() : new[] { "homeward: recognition did not finish" });
    }

    private static void Heard(int homeId, CaptiveNews news)
    {
        if (news == CaptiveNews.Ransomed && ransomNews.ContainsKey(homeId)) ransomNews[homeId]++;
    }

    private static void StagePaid()
    {
        if (!TheyRememberCompat.Active || !Dlc.FaithSpread || !LivingWorldMod.Settings.figures)
            throw new InvalidOperationException("requires They Remember, Ideology, faith spread and notable people");
        new Harmony("urekd.livingworld.test.ransoms").Patch(AccessTools.Method(typeof(Prisoners), nameof(Prisoners.SetNews),
            new[] { typeof(int), typeof(Faction), typeof(CaptiveNews) }), postfix: new HarmonyMethod(typeof(HomewardChecks), nameof(Heard)));
        Ideo ours = Faction.OfPlayer.ideos.PrimaryIdeo;
        Ideo other = Find.IdeoManager.IdeosListForReading.First(i => i != ours);
        int silver = Demands.ColonySilver(Home);
        foreach (Faction f in Comp.livingStates.Select(s => s.faction).Where(f => f != null && FactionNews.IsLive(Comp, f))
                     .OrderByDescending(f => f.HostileTo(Faction.OfPlayer)).ToList())
        {
            Settlement t = Bridge.NearestSettlement(f, Home.Tile);
            if (t == null || t.ID == leavingTown || !Reachable(t) || Commissions.IssuerTown(t.ID, f) != t || Sickness.Shut(Life(t))) continue;
            bool merchant = paid.Count == 1;
            if (merchant ? f.def.permanentEnemy : !f.HostileTo(Faction.OfPlayer)) continue;
            Pawn p = Captive(f, merchant ? t : null, 30f, other);
            PrisonerRecord r = Prisoners.RecordOf(p);
            Expect(r.homeId == t.ID && r.lw_faith == Faiths.KeyOf(other) && (Figures.Of(p) != null) == merchant, "wrong origin before conversion");
            p.ideo.SetIdeo(ours);
            int favourite = Favourite(p);
            ClearNews(t);
            ransomNews.Add(t.ID, 0);
            float garrison = Life(t).garrison;
            FactionState fs = Comp.StateFor(f);
            float treasury = fs.treasury = Math.Max(fs.treasury, 5000f);
            Expect(Prisoners.TryAcceptRansom(p, 100, r.capturedTick) == OfferResult.Done && TheyRememberCompat.ToldOf(p), "ransom not recognised");
            Leaving(p);
            ToEdge(p);
            WorldParty party = Launched(p, t, HomewardReason.Ransomed);
            paid.Add(new PaidWalk(p.thingIDNumber, party.ID, t.ID, favourite, r.capturedTick, r.lw_faith, merchant, garrison, treasury));
            Expect(Demands.ColonySilver(Home) == silver + 100 * paid.Count, "wrong payment at release");
            CheckPaid(paid.Last(), p, t, arrived: false);
            if (paid.Count == 2) break;
        }
        Expect(paid.Count == 2, "need a merchant and a first-time captive from two open towns");
        paidSilver = silver + 200; // also for the one saved leaving the cell
    }

    private static void CheckPaid(PaidWalk saved, Pawn p, Settlement town, bool arrived)
    {
        Expect(Recognised(p, saved.FavouriteId), $"wrong liberator for {saved.PawnId}");
        Expect(p.Ideo == Faction.OfPlayer.ideos.PrimaryIdeo && Faiths.KeyOf(p.Ideo) != saved.OldFaith, "conversion lost");
        Expect(Prisoners.TryAcceptRansom(p, 100, saved.Captured) == OfferResult.Moot
            && Comp.StateFor(town.Faction).treasury == saved.Treasury - 100f, "ransom still payable or wrong debit");
        CompSettlementLife life = Life(town);
        Expect(Mathf.Abs(life.garrison - saved.Garrison - (arrived ? 10f : 0f)) < 0.01f, "wrong garrison");
        Expect(ransomNews[town.ID] == (arrived ? 1 : 0) && life.captiveNews == (arrived ? CaptiveNews.Ransomed : CaptiveNews.None)
            && life.captiveNewsTick == (arrived ? Find.TickManager.TicksGame : FactionState.Never), "wrong news count or date");
        PreacherRecord preacher = Comp.lw_preachers?.SingleOrDefault(x => x.pawnId == saved.PawnId);
        Expect(arrived ? preacher?.townId == town.ID && preacher.faith == Faiths.KeyOf(p.Ideo) : preacher == null, "wrong faith at home");
        int rows = TownStory.Read(Comp, town.Tile).figures.Count(x => x.pawn == p);
        if (saved.Merchant)
        {
            Figure fig = Comp.figures.Single(x => x.pawn == p);
            Expect(fig.role == FigureRole.Merchant && fig.homeId == town.ID && fig.Available == arrived, "lost merchant or wrong availability");
            if (arrived) Expect(rows == 1, $"merchant has {rows} People rows");
        }
        else Log.Message($"[LivingWorld:test] homeward C46: first-time raider {saved.PawnId}, arrived={arrived}, People rows={rows}");
        if (arrived) return;
        HomewardTrip trip = Homeward.TripOf(p);
        WorldParty party = Homeward.PartyOf(trip);
        Expect(trip.capturedTick == saved.Captured && trip.faith == saved.OldFaith && trip.reason == HomewardReason.Ransomed
            && party.ID == saved.PartyId && party.Destination == town && party.Passengers.Contains(p), "lost capture data or passenger");
    }

    private static void ReloadPaid()
    {
        if (paid.Count != 2 || !TheyRememberCompat.Active) throw new InvalidOperationException("missing paid walkers or They Remember");
        Expect(Demands.ColonySilver(Home) == paidSilver, "ransom balance changed on reload");
        foreach (PaidWalk saved in paid)
        {
            Pawn p = Comp.lw_homeward.Single(x => x.pawn.thingIDNumber == saved.PawnId).pawn;
            mine.Add(p);
            var town = (Settlement)LivingWorldComponent.WorldObjectById(saved.Town);
            CheckPaid(saved, p, town, arrived: false);
            WorldParty party = Homeward.PartyOf(Homeward.TripOf(p));
            Expect(Walk(p) && party.Destroyed && Find.WorldPawns.Contains(p) && Homeward.TripOf(p) == null, "never arrived");
            Homeward.Arrived(party);
            CheckPaid(saved, p, town, arrived: true);
            Expect(Demands.ColonySilver(Home) == paidSilver, "paid again");
        }

        Faction f = Comp.livingStates.Select(s => s.faction).First(x => x != null && x.HasGoodwill && !x.def.permanentEnemy
            && FactionNews.IsLive(Comp, x) && !PlayerDiplomacy.PeaceCapped(x) && Reachable(Bridge.NearestSettlement(x, Home.Tile)));
        var standing = new CommissionChecks.Standing(f);
        try
        {
            standing.Force(FactionRelationKind.Hostile, -100);
            Pawn w = Captive(f, Bridge.NearestSettlement(f, Home.Tile), 30f, role: FigureRole.Warlord);
            int favourite = Favourite(w);
            Hostages.AcceptPeace(w, Prisoners.RecordOf(w).capturedTick);
            Expect(!f.HostileTo(Faction.OfPlayer) && Prisoners.RecordOf(w) == null && TheyRememberCompat.ToldOf(w)
                && Recognised(w, favourite), "peace did not free the hostage with the favourite as liberator");
            Expect(Walk(w) && Find.WorldPawns.Contains(w) && Recognised(w, favourite), "the hostage of the peace did not come home, or forgot who let them go");
            recognised = true;
        }
        finally { standing.Restore(); }
    }
}
