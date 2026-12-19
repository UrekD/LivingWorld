using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "followups", specs/v04-plan.md §11 lane A: B01 the breakaway legacy on the production side — the disposition
    /// bands of the autonomous site search, the immediate founding (the non-travel branch of the daily step) and a failed
    /// march turned back at a taken site. The display side (LegacyLine, birthplaces, captures, culls, reload) is the
    /// splits plan's B01Legacy (SplitChecks), cross-referenced from the case log.
    /// </summary>
    internal static partial class FollowupChecks
    {
        /// <summary>B01: each disposition searches its own band around the sender's birthplace; a None faction falls
        /// back to the generic site rule; a settlement founded through the immediate path counts once; a march whose
        /// site was taken turns back and is counted as rejected, not settled.</summary>
        private static void SplitProduction(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 3);
            if (tiles.Count < 2) throw new Skip("need two passable tiles within the camp radius");
            CompSettlementLife home = Town(f, f.facA, tiles[0], "B01 home");
            CompSettlementLife foreign = Town(f, f.facB, tiles[1], "B01 foreign");
            FactionState fs = f.comp.StateFor(f.facA);
            if (fs == null) throw new Skip("facA has no faction state");
            PlanetTile near = home.Settlement.Tile;
            var savedPolicy = fs.splitDisposition;
            var savedOrigin = fs.splitOriginTile;
            int settled0 = Expansion.StatSettled, rejected0 = Expansion.StatSettleRejected;
            int towns0 = fs.settlements.Count;
            try
            {
                fs.splitOriginTile = near; // the birthplace anchor: every band is measured from here
                // Positive first: each disposition finds a legal site inside its own band.
                var bands = new (SplitDisposition policy, float min, float max)[]
                {
                    (SplitDisposition.Homebound, 3f, 7f),
                    (SplitDisposition.Expansionist, 8f, 16f),
                    (SplitDisposition.Migrants, 4f, 12f),
                };
                foreach ((SplitDisposition policy, float min, float max) in bands)
                {
                    fs.splitDisposition = policy;
                    if (!Expansion.TryFindAutonomousSite(fs, near, out PlanetTile site) || !site.Valid)
                        throw new Skip($"no legal {policy} site within the band — the frontier around the colony is exhausted");
                    float d = Find.WorldGrid.ApproxDistanceInTiles(near, site);
                    Expect("B01", d >= min - 0.01f && d <= max + 0.01f && Territory.CanFound(f.facA, site),
                        $"the {policy} site is {d:0.#} tiles out, want [{min}, {max}]");
                }
                // None falls back to the generic rule (a ruin nearby, or a vacant tile 4 to 11 out).
                fs.splitDisposition = SplitDisposition.None;
                Expect("B01", Expansion.TryFindSite(f.facA, near, out PlanetTile generic) && generic.Valid
                    && Find.WorldGrid.ApproxDistanceInTiles(near, generic) <= 12.01f && Territory.CanFound(f.facA, generic),
                    "the None disposition found no legal generic site");
                // The immediate founding: the daily step's non-travel branch settles at once and counts it once.
                fs.splitDisposition = SplitDisposition.Expansionist;
                Expect("B01", Expansion.TryFindAutonomousSite(fs, near, out PlanetTile freeSite), "no Expansionist site for the immediate founding");
                Settlement founded = null;
                if (Find.WorldObjects.DestroyedSettlementAt(freeSite) == null) // never raze a ruin inside the test
                {
                    founded = Expansion.Settle(f.comp, f.facA, home.Settlement, freeSite, 30f);
                    // fs.settlements reindexes on the daily step, so the town is not in the list yet: check the world side.
                    Expect("B01", founded != null && founded.Faction == f.facA && Expansion.StatSettled == settled0 + 1,
                        $"the immediate founding did not settle once (settled {Expansion.StatSettled - settled0})");
                    if (founded != null)
                    {
                        CompSettlementLife life = founded.GetComponent<CompSettlementLife>();
                        if (life != null) f.towns.Add(life); // the clean-up gives the town back
                    }
                }
                else
                {
                    SkipNote("B01 immediate founding: SKIP (the only site in the band sits on a ruin)");
                }
                // The failed march: the site was taken, so the workers turn back and nothing is settled.
                WorldParty march = WorldParty.Launch(LWPartyDefOf.LW_Settlers, f.facA, home.Settlement, null, foreign.Settlement.Tile);
                f.made.Add(march);
                march.population = 30f;
                march.Tile = foreign.Settlement.Tile;
                int rejected = Expansion.StatSettleRejected;
                bool arrived = new PartyWorker_Settlers().ArrivedAtDestination(march);
                Expect("B01", !arrived && Expansion.StatSettleRejected == rejected + 1 && fs.settlements.Count == towns0,
                    $"the march into the taken site did not turn back and count as rejected (arrived {arrived}, rejected {Expansion.StatSettleRejected - rejected})");
                Expect("B01", march.Destroyed || march.phase == PartyPhase.Returning, "the turned-back march neither returned nor disbanded");
            }
            finally
            {
                fs.splitDisposition = savedPolicy;
                fs.splitOriginTile = savedOrigin;
                Expansion.StatSettled = settled0;
                Expansion.StatSettleRejected = rejected0;
            }
            Log.Message($"{T}B01: the display side (LegacyLine, birthplaces, captures, culls, reload) is covered by the splits plan's B01Legacy (SplitChecks)");
        }
    }
}