using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

public static partial class CompatChecks
{
    // The yearly pass marks its victims here so the case can check both the pool and the living pawns afterwards.
    private sealed class VeteranPool
    {
        internal readonly List<Pawn> Pool = new(), Victims = new();
        internal bool Accept = true;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool IsPawnAvailableForDispatch(Pawn pawn) => Accept;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool PawnMatchesRequest(Pawn pawn, PawnGenerationRequest request) => Accept;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void ProcessYearlyVeteranAging()
        {
            foreach (Pawn pawn in Pool)
                if (!pawn.Spawned) Victims.Add(pawn);
        }
    }

    private sealed class ChangedPool
    {
        internal bool IsPawnAvailableForDispatch(Thing thing) => true;
        internal bool PawnMatchesRequest(Pawn pawn) => true;
        internal void ProcessYearlyVeteranAging() { }
    }

    private static string VeteranPoolCase()
    {
        const string c = "ep1";
        var harmony = new Harmony("urekd.livingworld.test.veterans");
        var pool = new VeteranPool();
        var comp = LivingWorldComponent.Instance;
        Faction faction = HostileHumanlike().First(f => f.leader is { Dead: false, Spawned: false });
        var made = new List<Pawn>();
        Pawn Make()
        {
            Pawn pawn = TestPeople.New(faction.RandomPawnKind(), faction);
            made.Add(pawn);
            return pawn;
        }
        var courier = new WorldParty { def = LWPartyDefOf.LW_Party };
        var passengers = new ThingOwner<Thing>(courier);
        var trips = comp.lw_homeward;
        try
        {
            WChk(c, EternalPawnsCompat.Active == DwActive(EternalPawnsCompat.PackageId), "adapter and active mods disagree");
            WChk(c, !EternalPawnsCompat.TryPatch(harmony, null) && !EternalPawnsCompat.TryPatch(harmony, typeof(ChangedPool)), "accepted a changed pool");
            WChk(c, Harmony.GetPatchInfo(AccessTools.DeclaredMethod(typeof(ChangedPool), "IsPawnAvailableForDispatch"))?.Owners.Contains(harmony.Id) != true,
                "patched a dispatch method taking any Thing");
            WChk(c, EternalPawnsCompat.TryPatch(harmony, typeof(VeteranPool)), "did not recognize the pool");
            pool.Pool.Add(faction.leader);
            foreach (FigureRole role in new[] { FigureRole.Warlord, FigureRole.Merchant, FigureRole.Traveller })
            {
                Pawn pawn = Make();
                comp.figures.Add(new Figure { pawn = pawn, role = role, id = comp.NextId() });
                pool.Pool.Add(pawn);
            }
            Figures.ResetCache();
            Pawn prisoner = Make(), walker = Make(), collector = Make(), passenger = Make(), other = Make();
            comp.prisoners.Add(new PrisonerRecord { pawn = prisoner });
            (comp.lw_homeward ??= new()).Add(new HomewardTrip { pawn = walker });
            courier.courier = new CourierLoad(courier) { collectorId = collector.thingIDNumber, roster = { collector.thingIDNumber } };
            Couriers.Track(courier);
            WChk(c, passengers.TryAdd(passenger), "could not put a passenger in the party");
            pool.Pool.AddRange(new[] { prisoner, walker, collector, passenger });
            foreach (Pawn pawn in pool.Pool)
            {
                WChk(c, !pool.IsPawnAvailableForDispatch(pawn), $"dispatch accepted {pawn}");
                WChk(c, !pool.PawnMatchesRequest(pawn, default), $"request accepted {pawn}");
            }
            if (EternalPawnsCompat.Active)
            {
                Type type = AccessTools.TypeByName(EternalPawnsCompat.Manager);
                var manager = Find.World.GetComponent(type);
                var match = AccessTools.DeclaredMethod(type, "PawnMatchesRequest", new[] { typeof(Pawn), typeof(PawnGenerationRequest) });
                bool Matches(Pawn pawn) => (bool)match.Invoke(manager, new object[] { pawn, new PawnGenerationRequest(pawn.kindDef, pawn.Faction) });
                WChk(c, !Matches(collector) && Matches(other), "real request filter did not distinguish the courier from a free veteran");
                var year = AccessTools.DeclaredMethod(type, "ProcessYearlyVeteranAging");
                var guard = AccessTools.DeclaredMethod(typeof(EternalPawnsCompat), "SkipYear");
                WChk(c, PatchProcessor.GetCurrentInstructions(year).Count(i => i.Calls(guard)) == 1,
                    "real yearly loop is missing its guard");
            }
            pool.Pool.Add(other);
            pool.ProcessYearlyVeteranAging();
            WChk(c, pool.Victims.SequenceEqual(new[] { other }), $"yearly pass chose {pool.Victims.Count} of {pool.Pool.Count}, expected the ordinary veteran alone");
            WChk(c, pool.IsPawnAvailableForDispatch(other) && pool.PawnMatchesRequest(other, default), "ordinary veteran blocked");
            pool.Accept = false;
            WChk(c, !pool.IsPawnAvailableForDispatch(other) && !pool.PawnMatchesRequest(other, default), "overrode the pool's refusal");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            passengers.Clear();
            Couriers.Untrack(courier);
            comp.lw_homeward?.RemoveAll(t => made.Contains(t.pawn));
            comp.lw_homeward = trips;
            comp.prisoners.RemoveAll(p => made.Contains(p.pawn));
            comp.figures.RemoveAll(f => made.Contains(f.pawn));
            Figures.ResetCache();
            foreach (Pawn pawn in made)
            {
                Find.WorldPawns.PassToWorld(pawn);
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
            }
        }
        return null;
    }
}
