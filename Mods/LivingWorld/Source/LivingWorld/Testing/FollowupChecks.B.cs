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

        /// <summary>A free, valid founding site 4 to 11 tiles from <paramref name="near"/> by the generic rule's own checks;
        /// never a ruin, never <paramref name="avoid"/>. Deterministic (tile id order), no RNG.</summary>
        private static PlanetTile FreeSite(Faction fac, PlanetTile near, PlanetTile avoid)
        {
            var tiles = new List<PlanetTile>();
            Territory.PassableWithin(near, 16, tiles);
            tiles.RemoveAll(t => t == avoid || Find.WorldObjects.DestroyedSettlementAt(t) != null);
            tiles.RemoveAll(t => { float d = Find.WorldGrid.ApproxDistanceInTiles(near, t); return d < 4f || d > 11f; });
            tiles.SortBy(t => t.tileId);
            foreach (PlanetTile t in tiles)
                if (TileFinder.IsValidTileForNewSettlement(t) && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)
                    && !Find.WorldObjects.AnyWorldObjectAt(t) && Territory.CanFound(fac, t))
                    return t;
            return PlanetTile.Invalid;
        }

        /// <summary>An ordinary settler party launched from <paramref name="home"/> to <paramref name="tile">, staged as arrived there.</summary>
        private static WorldParty ArrivingMarch(F f, CompSettlementLife home, PlanetTile tile)
        {
            WorldParty march = WorldParty.Launch(LWPartyDefOf.LW_Settlers, home.Settlement.Faction, home.Settlement, null, tile);
            f.made.Add(march);
            march.population = 30f;
            march.Tile = tile;
            return march;
        }

        private static int Towns() => Find.WorldObjects.Settlements.Count(s => !s.Destroyed);

        /// <summary>B02: an arriving ordinary settler party founds at its free site — the party standing on the tile must not
        /// block its own founding. A site taken meanwhile by a town refuses and counts; a ruin is resettled; a caravan, a
        /// second settler party or peace talks on the tile behave as Frontier.TileValidForFounding says (the party-tolerant
        /// check tolerates parties, closes on peace talks; a caravan's def can have a map, so it does not close the tile).</summary>
        private static void SettlerArrival(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 2);
            if (tiles.Count < 2) throw new Skip("need two passable tiles within the camp radius");
            CompSettlementLife home = Town(f, f.facA, tiles[0], "B02 home");
            Town(f, f.facB, tiles[1], "B02 foreign");
            PlanetTile near = home.Settlement.Tile;
            int settled0 = Expansion.StatSettled, rejected0 = Expansion.StatSettleRejected;
            try
            {
                // (a) a free valid site: the ordinary party arrives and founds there.
                PlanetTile site = FreeSite(f.facA, near, PlanetTile.Invalid);
                if (!site.Valid) throw new Skip("no free valid site within 4-11 tiles of the sender");
                WorldParty march = ArrivingMarch(f, home, site);
                int towns0 = Towns();
                bool arrived = new PartyWorker_Settlers().ArrivedAtDestination(march);
                Settlement made = Find.WorldObjects.SettlementBaseAt(site);
                Expect("B02a", arrived && made != null && made.Faction == f.facA && Towns() == towns0 + 1
                    && Expansion.StatSettled == settled0 + 1,
                    $"the ordinary arrival did not found at its free site (arrived {arrived}, settled {Expansion.StatSettled - settled0}, towns +{Towns() - towns0})");
                if (made != null)
                {
                    CompSettlementLife life = made.GetComponent<CompSettlementLife>();
                    if (life != null) f.towns.Add(life); // the clean-up gives the town back
                }

                // (b) the site was taken by a town meanwhile: refused, counted, the party turns back.
                PlanetTile taken = FreeSite(f.facA, near, site);
                if (!taken.Valid) throw new Skip("no second free site for the town-taken case");
                Town(f, f.facB, taken, "B02 blocker");
                WorldParty m2 = ArrivingMarch(f, home, taken);
                int rej = Expansion.StatSettleRejected, towns1 = Towns();
                bool a2 = new PartyWorker_Settlers().ArrivedAtDestination(m2);
                Expect("B02b", !a2 && Expansion.StatSettleRejected == rej + 1 && Towns() == towns1
                    && (m2.Destroyed || m2.phase == PartyPhase.Returning),
                    $"the arrival at a town-taken site did not turn back and count as rejected (arrived {a2}, rejected {Expansion.StatSettleRejected - rej})");

                // (c) a ruin stands on the site meanwhile: the settlers resettle it (the ruin is destroyed, a town takes its tile).
                PlanetTile ruinSite = FreeSite(f.facA, near, taken);
                if (!ruinSite.Valid) throw new Skip("no third free site for the ruin case");
                var ruin = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(ruinSite.LayerDef.DestroyedSettlementWorldObjectDef);
                ruin.Tile = ruinSite;
                ruin.SetFaction(f.facA);
                Find.WorldObjects.Add(ruin);
                WorldParty m3 = ArrivingMarch(f, home, ruinSite);
                int towns2 = Towns();
                bool a3 = new PartyWorker_Settlers().ArrivedAtDestination(m3);
                Settlement made3 = Find.WorldObjects.SettlementBaseAt(ruinSite);
                Expect("B02c", a3 && ruin.Destroyed && made3 != null && made3.Faction == f.facA && Towns() == towns2 + 1
                    && Expansion.StatSettled == settled0 + 2,
                    $"the arrival did not resettle the ruin (arrived {a3}, ruin destroyed {ruin.Destroyed}, settled {Expansion.StatSettled - settled0})");
                if (made3 != null)
                {
                    CompSettlementLife life3 = made3.GetComponent<CompSettlementLife>();
                    if (life3 != null) f.towns.Add(life3);
                }

                // (d) a player caravan stands on the site: TileValidForFounding does not close on a caravan (its def can
                // have a map), so the arrival founds anyway — exactly as the frontier check says.
                PlanetTile withCaravan = FreeSite(f.facA, near, ruinSite);
                if (!withCaravan.Valid) throw new Skip("no fourth free site for the caravan case");
                Caravan caravan = CaravanMaker.MakeCaravan(new Pawn[0], Faction.OfPlayer, withCaravan, true);
                try
                {
                    WorldParty m4 = ArrivingMarch(f, home, withCaravan);
                    int towns3 = Towns();
                    bool a4 = new PartyWorker_Settlers().ArrivedAtDestination(m4);
                    Settlement made4 = Find.WorldObjects.SettlementBaseAt(withCaravan);
                    Expect("B02d", a4 && made4 != null && Towns() == towns3 + 1 && caravan.Spawned,
                        $"the arrival at a caravan tile did not found as the tile check says (arrived {a4}, towns +{Towns() - towns3})");
                    if (made4 != null)
                    {
                        CompSettlementLife life4 = made4.GetComponent<CompSettlementLife>();
                        if (life4 != null) f.towns.Add(life4);
                    }
                }
                finally
                {
                    if (caravan.Spawned && !caravan.Destroyed) caravan.Destroy();
                }

                // (e) a second settler party stands on the site: TileValidForFounding tolerates parties, so the arrival founds.
                PlanetTile withParty = FreeSite(f.facA, near, withCaravan);
                if (!withParty.Valid) throw new Skip("no fifth free site for the second-party case");
                WorldParty other = WorldParty.Launch(LWPartyDefOf.LW_Settlers, f.facB, home.Settlement, null, withParty);
                f.made.Add(other);
                other.Tile = withParty;
                WorldParty m5 = ArrivingMarch(f, home, withParty);
                int towns4 = Towns();
                bool a5 = new PartyWorker_Settlers().ArrivedAtDestination(m5);
                Settlement made5 = Find.WorldObjects.SettlementBaseAt(withParty);
                Expect("B02e", a5 && made5 != null && Towns() == towns4 + 1,
                    $"the arrival at a second-party tile did not found as the tile check says (arrived {a5}, towns +{Towns() - towns4})");
                if (made5 != null)
                {
                    CompSettlementLife life5 = made5.GetComponent<CompSettlementLife>();
                    if (life5 != null) f.towns.Add(life5);
                }

                // (f) peace talks stand on the site: the party-tolerant check closes on them, and the refusal counts.
                PlanetTile withTalks = FreeSite(f.facA, near, withParty);
                if (!withTalks.Valid) throw new Skip("no sixth free site for the peace-talks case");
                WorldObjectDef talksDef = DefDatabase<WorldObjectDef>.GetNamed("PeaceTalks", false);
                if (talksDef == null) throw new Skip("the PeaceTalks world object def is missing");
                var talks = (PeaceTalks)WorldObjectMaker.MakeWorldObject(talksDef);
                talks.Tile = withTalks;
                Find.WorldObjects.Add(talks);
                try
                {
                    WorldParty m6 = ArrivingMarch(f, home, withTalks);
                    int rej2 = Expansion.StatSettleRejected, towns5 = Towns();
                    bool a6 = new PartyWorker_Settlers().ArrivedAtDestination(m6);
                    Expect("B02f", !a6 && Expansion.StatSettleRejected == rej2 + 1 && Towns() == towns5,
                        $"the peace-talks refusal did not turn back and count as rejected (arrived {a6}, rejected {Expansion.StatSettleRejected - rej2})");
                }
                finally
                {
                    if (talks.Spawned && !talks.Destroyed) talks.Destroy();
                }
            }
            finally
            {
                Expansion.StatSettled = settled0;
                Expansion.StatSettleRejected = rejected0;
            }
        }
    }
}