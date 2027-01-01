using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>
    /// Bandit camps: a pirate town with men to spare sends a band to camp on a tile near a colony or a road. The band stays six to ten days, stops a travelling merchant
    /// party that enters its tile (or turns it back), can be attacked by a caravan of the colony (the interception's encounter map, with the band's loot lying there to take), and is
    /// cleared by a neighbouring town now and then. A band is a <c>LW_WarBand</c> party whose <see cref="WorldParty.mission"/> is <see cref="Camp"/> (camping while
    /// <see cref="WorldParty.campUntilTick"/> is set) or <see cref="ClearCamp"/> (a town's band sent against one). What the colony may read is what it saw and when, never the exact tile or count.
    /// Live game time only: history makes no parties, and nothing here draws a number outside <see cref="Rand.PushState(int)"/> scopes of its own.
    /// </summary>
    public static class Camps
    {
        /// <summary><see cref="WorldParty.mission"/> of a war band that camps (a bandit camp), and of one a town sent against a camp. No other war band has a mission (the envoy and tribute kinds use the byte differently).</summary>
        public const byte Camp = 100, ClearCamp = 101;

        /// <summary>Test counters, never reset.</summary>
        public static int StatSpawned, StatPity, StatAmbushed, StatRobbed, StatEscaped, StatSettlersTurned, StatAttacks, StatBroken, StatHeld, StatClearedByNpc, StatClearHeld,
                          StatCalledOff, StatMessages, StatRepicked, StatNoTile, StatReleased, StatEngagedTimeouts, StatChronicled, StatRoams, StatRobbedVisitors, StatRobberyMessages, StatPursed, StatTrafficPicks, StatTrafficNoted;

        /// <summary>Tests: the fixed value of the next ambush or clearing roll (no draw is made while set).</summary>
        internal static float? TestRoll;
        /// <summary>Tests: as if no colony stood (the world after the colony is wiped).</summary>
        internal static bool TestNoColony;
        /// <summary>Tests: the colony's age in days, whatever the clock says.</summary>
        internal static int? TestColonyDays;
        /// <summary>Tests: tiles <see cref="TileOk"/> refuses besides its own rules.</summary>
        internal static readonly HashSet<int> TestRefusedTiles = new HashSet<int>();

        private const int SpawnSeed = 0x4c570ba1, AmbushSeed = 0x4c570ba2, DwellSeed = 0x4c570ba3, ClearSeed = 0x4c570ba4, RoamSeed = 0x4c570ba5, NpcSeed = 0x4c570ba6;
        private const int NoCampDays = 3, MessageGapDays = 30, CandidateMax = 24, RoamRadius = 12;

        /// <summary>A scope seed mixed with the world's seed text, so the same day rolls differently in each game and the same in every load of one save. Reads no random number.</summary>
        internal static int Salted(int seed) => Gen.HashCombineInt(seed, GenText.StableStringHash(Find.World?.info?.seedString ?? ""));

        public static bool Enabled => LivingWorldMod.Settings.BanditCampFrequency > 0f && Tuning.T != null && LWPartyDefOf.LW_WarBand != null && LWPartyDefOf.LW_Merchants != null;

        public static bool IsCamp(WorldParty p) => p != null && p.mission == Camp && p.kind == LWPartyDefOf.LW_WarBand;

        public static bool IsClearing(WorldParty p) => p != null && p.mission == ClearCamp && p.kind == LWPartyDefOf.LW_WarBand;

        // ---- Live camps ------------------------------------------------------------------------------------------

        private static int liveTick = -1, liveCount;

        /// <summary>
        /// How many bands are camped now, read from the parties themselves (nothing is stored, so a loaded game has it at once). Counted once a tick; a camp set up or ended
        /// invalidates it. The ambush returns on 0 before doing anything else.
        /// </summary>
        internal static int Live
        {
            get
            {
                int now = Find.TickManager?.TicksGame ?? -2;
                if (liveTick != now)
                {
                    liveTick = now;
                    liveCount = 0;
                    List<WorldParty> all = WorldParty.All;
                    for (int i = 0; i < all.Count; i++)
                        if (all[i].campUntilTick >= 0 && !all[i].Destroyed) liveCount++;
                }
                return liveCount;
            }
        }

        private static void InvalidateLive() => liveTick = -1;

        internal static void CampGone(WorldParty band)
        {
            InvalidateLive();
            band.emptyLoads = null;
            TollWarnings.ForgetCamp(band.ID);
        }

        /// <summary>Every camp-mission band of the world (marching, camped or going home) counts against the world cap.</summary>
        internal static int CountBands()
        {
            int n = 0;
            foreach (WorldParty p in WorldParty.All)
                if (!p.Destroyed && IsCamp(p)) n++;
            return n;
        }

        internal static IEnumerable<WorldParty> Camped()
        {
            List<WorldParty> all = WorldParty.All;
            for (int i = 0; i < all.Count; i++)
                if (all[i].campUntilTick >= 0 && !all[i].Destroyed) yield return all[i];
        }

        /// <summary>Where the band is or is going to camp.</summary>
        private static PlanetTile Location(WorldParty band) => band.Camping || band.phase != PartyPhase.Outbound ? band.Tile : band.destinationTile;

        // ---- Who sends bands -------------------------------------------------------------------------------------

        /// <summary>The def rule of <see cref="Eligible"/>: a permanent enemy, humanlike, not hidden, and the pirates or a faction of at least medieval tech. A test lists which loaded defs qualify.</summary>
        internal static bool QualifiesDef(FactionDef d) => d != null && d.permanentEnemy && d.humanlikeFaction && !d.hidden && (d == FactionDefOf.Pirate || d.techLevel >= TechLevel.Medieval);

        /// <summary>Bandits: a pirate-like faction (permanent enemy, humanlike, not hidden, and not a tribe), simulated, with a town.</summary>
        public static bool Eligible(Faction f)
        {
            if (f == null || f.defeated || f.IsPlayer || f.Hidden) return false;
            if (!QualifiesDef(f.def)) return false;
            return FactionState.IsSimulated(f) && LivingWorldComponent.Instance?.StateFor(f)?.settlements.Count > 0;
        }

        private static List<Map> Colonies()
        {
            var list = new List<Map>();
            foreach (Map m in Find.Maps)
                if (m.IsPlayerHome && m.Tile.Valid) list.Add(m);
            return list;
        }

        /// <summary>Tiles from the tile to the nearest colony (same layer); a large number when there is none.</summary>
        internal static float DistanceToColony(PlanetTile tile)
        {
            float best = float.MaxValue;
            if (TestNoColony) return best;
            foreach (Map m in Find.Maps)
                if (m.IsPlayerHome && m.Tile.Valid && m.Tile.Layer == tile.Layer)
                    best = Mathf.Min(best, Find.WorldGrid.ApproxDistanceInTiles(m.Tile, tile));
            return best;
        }

        internal static bool NearColony(PlanetTile tile) => tile.Valid && DistanceToColony(tile) <= Tuning.T.banditNearRadius;

        /// <summary>The camp is close to a colony or to a town the colony follows: the colony may be told of it (reads only).</summary>
        public static bool Relevant(WorldParty band)
        {
            if (band == null || band.Destroyed || SimClock.InHistory || Tuning.T == null || !IsCamp(band) || !band.Camping) return false;
            PlanetTile at = band.Tile;
            if (NearColony(at)) return true;
            List<FollowKey> followed = LivingWorldComponent.Instance?.followed;
            if (followed == null) return false;
            for (int i = 0; i < followed.Count; i++)
            {
                if (followed[i]?.kind != FollowKind.Town || LivingWorldComponent.WorldObjectById(followed[i].id) is not Settlement town || !town.Spawned) continue;
                if (town.Tile.Layer == at.Layer && Find.WorldGrid.ApproxDistanceInTiles(town.Tile, at) <= Tuning.T.banditNearRadius) return true;
            }
            return false;
        }

        // ---- The daily step --------------------------------------------------------------------------------------

        /// <summary>
        /// The last call of the component's daily step (game time only). Returns first in history, with the setting at 0 or without tuning. The clock of the pity camp and of the
        /// first days starts at the first live day this version ran on the save.
        /// </summary>
        internal static void DailyStep(LivingWorldComponent comp)
        {
            if (SimClock.InHistory || !Enabled || comp == null || !comp.CanAllocate) return;
            int now = Find.TickManager.TicksGame;
            if (comp.campClockStartTick < 0) comp.campClockStartTick = now;
            System.Diagnostics.Stopwatch watch = Testing.AutoTest.Active ? System.Diagnostics.Stopwatch.StartNew() : null;
            PruneTraffic(now);
            SpawnStep(comp, now, TestColonyDays ?? (now - comp.campClockStartTick) / GenDate.TicksPerDay);
            ClearStep(comp, now);
            if (watch != null && watch.Elapsed.TotalMilliseconds > 5.0) LWLog.Message($"[camps] daily step {watch.Elapsed.TotalMilliseconds:F1} ms");
        }

        private sealed class Source
        {
            internal CompSettlementLife life;
            internal FactionState fs;
            internal float colonyDistance;
        }

        /// <summary>Pirate towns with men to spare and no band of theirs out camping, in the world's own order.</summary>
        private static List<Source> Sources(LivingWorldComponent comp)
        {
            var list = new List<Source>();
            foreach (FactionState fs in comp.factionStates)
            {
                if (fs.faction == null || !Eligible(fs.faction)) continue;
                foreach (CompSettlementLife s in fs.settlements)
                {
                    Settlement town = s.Settlement;
                    if (!s.Active || town == null || !town.Spawned || town.Faction != fs.faction || !Military.HasSurplus(s, fs) || HasBandFrom(town.ID)) continue;
                    list.Add(new Source { life = s, fs = fs, colonyDistance = DistanceToColony(town.Tile) });
                }
            }
            return list;
        }

        private static bool HasBandFrom(int townId)
        {
            foreach (WorldParty p in WorldParty.All)
                if (!p.Destroyed && IsCamp(p) && p.originId == townId) return true;
            return false;
        }

        /// <summary>Only new admissions use this limit. The tooltip shows the same configured count.</summary>
        internal static int ScaledCampCap(int baseCap, float frequency)
        {
            if (baseCap <= 0 || frequency <= 0f) return 0;
            if (frequency == 1f) return baseCap;
            return (int)System.Math.Min(int.MaxValue, System.Math.Ceiling(baseCap * (double)frequency));
        }

        private static int ScaledPityDay(int baseDay, float frequency)
        {
            if (frequency == 1f) return baseDay;
            double day = System.Math.Ceiling(baseDay / (double)frequency);
            return (int)System.Math.Clamp(day, NoCampDays, int.MaxValue);
        }

        private static float LaunchChance(float chance, float frequency) =>
            frequency == 1f ? chance : Mathf.Clamp01(chance * frequency);

        private static void SpawnStep(LivingWorldComponent comp, int now, int days)
        {
            LivingWorldTuningDef t = Tuning.T;
            float m = LivingWorldMod.Settings.BanditCampFrequency;
            int worldCap = ScaledCampCap(t.banditMaxWorld, m);
            int nearCap = ScaledCampCap(t.banditMaxCamps, m);
            if (days < NoCampDays || CountBands() >= worldCap || !PartyBudget.CanLaunchPlayer(LWPartyDefOf.LW_WarBand)
                || WorldParty.All.Count >= LivingWorldMod.Settings.maxParties) return;
            // Traders and visitors step first and can take every peaceful slot. Only the first
            // overdue near camp may use the last overall slot. Keep the cheap exit on ordinary days.
            bool pity = !comp.campEver && days >= ScaledPityDay(t.banditPityDay, m);
            bool room = PartyBudget.CanLaunchPeaceful();
            if (!room && !pity) return;
            List<Source> sources = Sources(comp);
            if (sources.Count == 0) return;
            int nearCamps = CountNear();
            List<Source> nearSources = sources.Where(x => x.colonyDistance <= t.banditNearRadius).OrderBy(x => x.colonyDistance).ThenBy(x => x.life.Settlement.ID).ToList();
            Rand.PushState(Gen.HashCombineInt(now, Salted(SpawnSeed)));
            try
            {
                // The pity camp: the nearest pirate town that can launch. When none can, the normal rolls below still run (a pending pity never blocks a far camp).
                if (pity)
                    foreach (Source s in nearSources)
                        if (TryLaunch(comp, s, near: true, pity: true, nearCap)) return;
                if (!room) return;
                // Near a colony: one roll a day per colony, whatever the number of pirate towns (the rate does not grow with the world's size); the nearest town with men to spare launches.
                if (nearSources.Count > 0 && nearCamps < nearCap)
                    for (int i = 0, rolls = Mathf.Max(1, Colonies().Count); i < rolls; i++)
                    {
                        if (!Rand.Chance(LaunchChance(t.banditSpawnChanceNear, m))) continue;
                        foreach (Source s in nearSources)
                            if (TryLaunch(comp, s, near: true, pity: false, nearCap)) return;
                        break;
                    }
                foreach (Source s in sources)
                {
                    if (s.colonyDistance <= t.banditNearRadius || !Rand.Chance(LaunchChance(t.banditSpawnChanceFar, m))) continue;
                    if (TryLaunch(comp, s, near: false, pity: false, nearCap)) return;
                }
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>Camp-mission bands at or bound for a tile near a colony.</summary>
        internal static int CountNear()
        {
            int n = 0;
            foreach (WorldParty p in WorldParty.All)
                if (!p.Destroyed && IsCamp(p) && p.phase == PartyPhase.Outbound && NearColony(Location(p))) n++;
            return n;
        }

        private static bool TryLaunch(LivingWorldComponent comp, Source s, bool near, bool pity, int nearCap)
        {
            LivingWorldTuningDef t = Tuning.T;
            Settlement town = s.life.Settlement;
            if (!PickTile(town.Tile, PlanetTile.Invalid, s.fs.faction, near, CountNear() < nearCap, out PlanetTile tile, mustNear: near)) return false; // no tile: nothing spent past the town pick
            float strength = Mathf.Min(s.life.garrison * 0.5f, Mathf.Clamp(s.life.garrison * Rand.Range(0.3f, 0.5f), t.banditStrengthMin, t.banditStrengthMax));
            s.life.garrison -= strength;
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_WarBand, s.fs.faction, town, null, tile);
            p.mission = Camp;
            p.strength = strength;
            p.strengthPaid = strength;
            Riders.Assign(p, town); // the town's warlord rides along when free
            SeedPurse(p, s.life);
            StatSpawned++;
            if (pity && NearColony(tile)) StatPity++;
            if (NearColony(tile)) comp.campEver = true;
            if (Testing.AutoTest.Active) LWLog.Message($"[camps] {s.fs.faction.Name} band of {strength:F0} leaves {town.Label} for tile {tile.tileId} ({(near ? "near" : "far")}{(pity ? ", pity" : "")})");
            return true;
        }

        // ---- Where a band camps ----------------------------------------------------------------------------------

        /// <summary>A tile a camp may stand on: passable land that can hold an encounter map, with no site, settlement, map parent or player object on it or a site within two tiles, and no other camp.</summary>
        public static bool TileOk(PlanetTile tile, WorldParty self = null)
        {
            if (!tile.Valid || tile.Layer == null || TestRefusedTiles.Contains(tile.tileId) || !Sieges.CampOk(tile, tile.Layer)) return false;
            foreach (WorldObject o in Find.WorldObjects.ObjectsAt(tile))
                if (o is Site || o is Settlement || o is MapParent || o.Faction == Faction.OfPlayer) return false;
            foreach (Site site in Find.WorldObjects.Sites)
                if (site.Tile.Layer == tile.Layer && Find.WorldGrid.ApproxDistanceInTiles(site.Tile, tile) <= 2f) return false;
            foreach (WorldParty p in WorldParty.All)
                if (p != self && !p.Destroyed && IsCamp(p) && p.phase == PartyPhase.Outbound && Location(p) == tile) return false;
            return true;
        }

        private static readonly List<PlanetTile> pool = new List<PlanetTile>();
        private static readonly List<PlanetTile> candidates = new List<PlanetTile>();
        private static readonly List<CompSettlementLife> townBuffer = new List<CompSettlementLife>();

        // ---- Observed traffic ------------------------------------------------------------------------------------

        private sealed class Seen
        {
            internal PlanetTile tile;
            internal int tick, count;
        }

        /// <summary>Where parties a camp could stop have stepped lately (tile id to the last step and the steps counted since the window began). Not saved: after a load it rebuilds over the window (banditTrafficDays), so picks differ from an uninterrupted run until then. Reads draw no number.</summary>
        private static readonly Dictionary<int, Seen> trafficSeen = new Dictionary<int, Seen>();
        private const int TrafficTilesMax = 6000;

        /// <summary>A party stepped onto a tile (from <see cref="WorldParty.TickInterval"/>): the tile counts as travelled when the party is one a camp could stop. Returns at once with no camps, in history, with the setting off.</summary>
        internal static void NoteStep(WorldParty p)
        {
            if (SimClock.InHistory || !Enabled || (p.kind != LWPartyDefOf.LW_Merchants && p.kind != LWPartyDefOf.LW_Visitors && p.kind != LWPartyDefOf.LW_Settlers) || !IsVictim(p, null)) return;
            int now = Find.TickManager.TicksGame, window = Tuning.T.banditTrafficDays * GenDate.TicksPerDay;
            PlanetTile tile = p.Tile;
            if (!trafficSeen.TryGetValue(tile.tileId, out Seen seen))
            {
                if (trafficSeen.Count >= TrafficTilesMax) return;
                trafficSeen[tile.tileId] = seen = new Seen { tile = tile, count = 0 };
            }
            if (seen.tile != tile || now - seen.tick > window) (seen.tile, seen.count) = (tile, 0); // keyed by tile id alone: another layer's tile with the same id starts afresh
            seen.tick = now;
            seen.count++;
            StatTrafficNoted++;
        }

        /// <summary>Forgets tiles nobody has crossed for the window (called from the daily step).</summary>
        private static void PruneTraffic(int now)
        {
            if (trafficSeen.Count == 0) return;
            int window = Tuning.T.banditTrafficDays * GenDate.TicksPerDay;
            List<int> old = null;
            foreach (KeyValuePair<int, Seen> kv in trafficSeen)
                if (now - kv.Value.tick > window) (old ??= new List<int>()).Add(kv.Key);
            if (old != null)
                foreach (int id in old) trafficSeen.Remove(id);
        }

        /// <summary>Recent steps on the tile (0 when none within the window). Reads only.</summary>
        internal static int TrafficAt(PlanetTile tile) =>
            trafficSeen.TryGetValue(tile.tileId, out Seen seen) && seen.tile == tile && Find.TickManager.TicksGame - seen.tick <= Tuning.T.banditTrafficDays * GenDate.TicksPerDay ? seen.count : 0;

        /// <summary>Tests: how many tiles are remembered as travelled.</summary>
        internal static int TrafficTiles => trafficSeen.Count;

        /// <summary>Tests: forget what was seen / take a step as seen.</summary>
        internal static void ClearTraffic() => trafficSeen.Clear();

        /// <summary>
        /// The tile a band from <paramref name="from"/> camps on, of this faction. Candidates: tiles of observed traffic within <see cref="LivingWorldTuningDef.banditTrafficReach"/> tiles (a near camp wants those
        /// within the colony's radius when there are any), and up to 24 tiles within 12 tiles of the line toward the nearest colony (else the nearest town of another faction), nearest the colony first.
        /// Scored (traffic seen there, a road tile, a tile a victim's path still crosses, near a colony, between two towns), best score first, ties by colony distance then tile id. A tile near a colony is
        /// refused when <paramref name="allowNear"/> is false (the cap of camps near a colony); with <paramref name="mustNear"/> only tiles near a colony are kept (none: no tile). No random numbers.
        /// </summary>
        internal static bool PickTile(PlanetTile from, PlanetTile exclude, Faction faction, bool wantNear, bool allowNear, out PlanetTile tile, bool mustNear = false)
        {
            tile = PlanetTile.Invalid;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            PlanetTile toward = PlanetTile.Invalid;
            float bestTo = float.MaxValue;
            foreach (Map m in Find.Maps)
            {
                if (TestNoColony || !m.IsPlayerHome || !m.Tile.Valid || m.Tile.Layer != from.Layer) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(from, m.Tile);
                if (d < bestTo) (bestTo, toward) = (d, m.Tile);
            }
            if (!toward.Valid)
                foreach (Settlement s in Find.WorldObjects.Settlements)
                {
                    if (s.Destroyed || !s.Spawned || s.Tile.Layer != from.Layer || s.Tile == from || EmpireCompat.IsForeignManagedColony(s)) continue;
                    float d = Find.WorldGrid.ApproxDistanceInTiles(from, s.Tile);
                    if (d < bestTo || (d == bestTo && s.Tile.tileId < toward.tileId)) (bestTo, toward) = (d, s.Tile);
                }
            if (!toward.Valid || comp == null) return false;
            candidates.Clear();
            AddTrafficCandidates(from, exclude, wantNear, allowNear);
            float lineLength = Find.WorldGrid.ApproxDistanceInTiles(from, toward);
            Territory.PassableWithin(from, 16, pool);
            var ordered = new List<(float toColony, int id, PlanetTile tile)>();
            foreach (PlanetTile c in pool)
            {
                if (c == from || c == exclude) continue;
                float fromD = Find.WorldGrid.ApproxDistanceInTiles(from, c);
                if (fromD < 3f || fromD > RoamRadius) continue;
                float toD = Find.WorldGrid.ApproxDistanceInTiles(c, toward);
                if (fromD + toD - lineLength > RoamRadius) continue; // off the line by more than 12 tiles
                ordered.Add((toD, c.tileId, c));
            }
            ordered.Sort((a, b) => a.toColony != b.toColony ? a.toColony.CompareTo(b.toColony) : a.id.CompareTo(b.id));
            int corridor = 0;
            foreach ((float _, int _, PlanetTile c) in ordered)
            {
                if (corridor >= CandidateMax) break;
                if ((!allowNear && NearColony(c)) || candidates.Contains(c)) continue;
                if (TileOk(c) && Find.WorldReachability.CanReach(from, c))
                {
                    candidates.Add(c);
                    corridor++;
                }
            }
            if (mustNear) candidates.RemoveAll(c => !NearColony(c)); // a launch meant to be near never camps outside the colony's radius
            int best = -1;
            float bestDistance = float.MaxValue;
            foreach (PlanetTile c in candidates)
            {
                int score = Score(comp, c, faction);
                float toColony = DistanceToColony(c);
                if (score > best || (score == best && (toColony < bestDistance || (toColony == bestDistance && c.tileId < tile.tileId))))
                {
                    best = score;
                    bestDistance = toColony;
                    tile = c;
                }
            }
            if (tile.Valid && TrafficAt(tile) > 0) StatTrafficPicks++;
            return tile.Valid;
        }

        /// <summary>The observed-traffic candidates: the most travelled tiles within reach of the town (a near camp's only those near the colony, when any), up to 24.</summary>
        private static void AddTrafficCandidates(PlanetTile from, PlanetTile exclude, bool wantNear, bool allowNear)
        {
            if (trafficSeen.Count == 0) return;
            int now = Find.TickManager.TicksGame, window = Tuning.T.banditTrafficDays * GenDate.TicksPerDay;
            float reach = Tuning.T.banditTrafficReach;
            var seen = new List<Seen>();
            foreach (Seen s in trafficSeen.Values)
            {
                if (now - s.tick > window || s.tile.Layer != from.Layer || s.tile == from || s.tile == exclude) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(from, s.tile);
                if (d < 3f || d > reach || (!allowNear && NearColony(s.tile))) continue;
                seen.Add(s);
            }
            if (wantNear && seen.Exists(s => NearColony(s.tile))) seen.RemoveAll(s => !NearColony(s.tile));
            seen.Sort((a, b) => a.count != b.count ? b.count.CompareTo(a.count) : a.tile.tileId.CompareTo(b.tile.tileId));
            int added = 0;
            foreach (Seen s in seen)
            {
                if (added >= CandidateMax) break;
                if (TileOk(s.tile) && Find.WorldReachability.CanReach(from, s.tile))
                {
                    candidates.Add(s.tile);
                    added++;
                }
            }
        }

        private static int Score(LivingWorldComponent comp, PlanetTile c, Faction faction)
        {
            int score = Mathf.Min(TrafficAt(c), 5) * 2; // parties have walked here lately: the strongest sign
            List<SurfaceTile.RoadLink> roads = (c.Tile as SurfaceTile)?.Roads;
            bool onPath = false;
            foreach (WorldParty p in WorldParty.All)
                if (IsVictim(p, faction) && p.PathAheadHas(c))
                {
                    onPath = true;
                    break;
                }
            if ((roads != null && roads.Count > 0) || onPath) score += 2;
            if (NearColony(c)) score++;
            comp.spatial.Near(c, 8f, townBuffer);
            if (townBuffer.Count >= 2) score++;
            return score;
        }

        // ---- Camping ---------------------------------------------------------------------------------------------

        /// <summary>The band reached its tile (the arrival code calls this before its call-off of a destination that is no town): it sets up. Always false: the party stays.</summary>
        internal static bool Begin(WorldParty band)
        {
            if (!Enabled || SimClock.InHistory || band.Faction is { defeated: true })
            {
                CallOff(band);
                return false;
            }
            int now = Find.TickManager.TicksGame;
            if (!TileOk(band.Tile, band))
            {
                PlanetTile moved = Repick(band.Tile, band);
                if (!moved.Valid)
                {
                    StatNoTile++;
                    CallOff(band);
                    return false;
                }
                band.Tile = moved;
                StatRepicked++;
            }
            LivingWorldTuningDef t = Tuning.T;
            Rand.PushState(Gen.HashCombineInt(Gen.HashCombineInt(band.ID, now), Salted(DwellSeed)));
            int days;
            try
            {
                days = Rand.RangeInclusive(t.banditCampDaysMin, t.banditCampDaysMax);
            }
            finally
            {
                Rand.PopState();
            }
            band.deferredParms = null;
            band.campUntilTick = now + days * GenDate.TicksPerDay;
            band.campEngagedTick = -1;
            band.campSeenTick = now;
            InvalidateLive();
            Tolls.CampSetUp(band);
            Announce(band, now);
            AmbushAll(band);
            return false;
        }

        /// <summary>The nearest neighbour of a tile a camp may stand on (lowest tile id), or invalid.</summary>
        private static PlanetTile Repick(PlanetTile around, WorldParty self)
        {
            PlanetLayer layer = around.Layer;
            var neighbours = new List<PlanetTile>();
            layer.GetTileNeighbors(around, neighbours);
            int best = -1;
            foreach (PlanetTile n in neighbours)
            {
                var c = new PlanetTile(n.tileId, layer);
                if ((best < 0 || c.tileId < best) && TileOk(c, self)) best = c.tileId;
            }
            return best >= 0 ? new PlanetTile(best, layer) : PlanetTile.Invalid;
        }

        /// <summary>Goes home without camping: the strength it took comes back with it.</summary>
        private static void CallOff(WorldParty band)
        {
            StatCalledOff++;
            band.campUntilTick = band.campEngagedTick = -1;
            if (band.strengthPaid > 0f) band.strength = Mathf.Max(band.strength, band.strengthPaid);
            CampGone(band);
            band.TurnBack();
        }

        /// <summary>A camp's tick (from <see cref="WorldParty.TickInterval"/> while it is camped).</summary>
        internal static void Step(WorldParty band, int now)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (band.phase != PartyPhase.Outbound)
            {
                band.campUntilTick = band.campEngagedTick = -1; // something outside turned the band back: it walks home
                CampGone(band);
                return;
            }
            // A fight that is open ends through its own lord (the survivors then go home), also with the setting off: the band is not turned back under it.
            if (band.campEngagedTick >= 0 && Tuning.T != null)
            {
                if (HasContext(comp, band) || now - band.campEngagedTick < Tuning.T.siegeEngagedTimeoutTicks) return;
                band.campEngagedTick = -1; // the long event or the lord never came
                StatEngagedTimeouts++;
            }
            if (!Enabled || Tuning.T == null)
            {
                Release(band);
                return;
            }
            if (now < band.campUntilTick)
            {
                Tolls.Step(band);
                return;
            }
            EndDwell(band, now);
        }

        /// <summary>The setting went off with this camp live: the band goes home with everything it has (or is removed, when it has no home to go to); none vanishes unaccounted.</summary>
        private static void Release(WorldParty band)
        {
            StatReleased++;
            band.campUntilTick = band.campEngagedTick = -1;
            CampGone(band);
            band.TurnBack();
        }

        private static void EndDwell(WorldParty band, int now)
        {
            band.campUntilTick = -1;
            CampGone(band);
            bool roam;
            Rand.PushState(Gen.HashCombineInt(Gen.HashCombineInt(band.ID, now), Salted(RoamSeed)));
            try
            {
                roam = Rand.Chance(0.4f);
            }
            finally
            {
                Rand.PopState();
            }
            bool here = NearColony(band.Tile);
            if (roam && band.Faction is { defeated: false } && band.strength >= Tuning.T.banditStrengthMin * 0.5f
                && PickTile(band.Tile, band.Tile, band.Faction, here,
                    here || CountNear() < ScaledCampCap(Tuning.T.banditMaxCamps, LivingWorldMod.Settings.BanditCampFrequency), out PlanetTile next))
            {
                band.RetargetTile(next);
                StatRoams++;
                return;
            }
            band.TurnBack();
        }

        private static bool HasContext(LivingWorldComponent comp, WorldParty band)
        {
            List<IncidentContext> list = comp?.contexts;
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
                if (list[i]?.campPartyId == band.ID) return true;
            return false;
        }

        // ---- Telling the colony ----------------------------------------------------------------------------------

        internal static void Announce(WorldParty band, int now)
        {
            if (!Relevant(band)) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            string place = Place(band.Tile);
            if ((band.campMsgTick < 0 || now - band.campMsgTick >= MessageGapDays * GenDate.TicksPerDay) && Sieges.TakeCampMessageSlot(now / GenDate.TicksPerDay))
            {
                band.campMsgTick = now;
                StatMessages++;
                LastMessage = "LW_Camp_Message".Translate(band.Faction.Name.Named("FACTION"), place.Named("PLACE"), BandSize.Word(band.strength).Named("STRENGTH")).Resolve();
                if (TollWarnings.Line(band) is string toll) LastMessage += " " + toll;
                MessageLines.Send(LastMessage, new LookTargets(band), MessageTypeDefOf.ThreatSmall);
            }
            ChronicleEventDef def = LWChronicleDefOf.LW_BanditCamp;
            if (def == null || comp.chronicle.entries.Exists(e => e.def == def)) return;
            comp.chronicle.Record(def, def.text.Formatted(band.Faction.Name.Named("FACTION"), place.Named("PLACE")).Resolve(), band.Faction, null, tile: band.Tile, silent: true);
            StatChronicled++;
        }

        /// <summary>Tests: the text of the last camp message.</summary>
        internal static string LastMessage;

        /// <summary>A strength as the colony judges it (whom a camp stops, Tolls): about, to the nearest ten. Texts say it in words (<see cref="BandSize"/>).</summary>
        internal static int Approx(float strength) => Mathf.Max(10, Mathf.RoundToInt(strength / 10f) * 10);

        internal static string LabelOf(WorldParty band) => (band.Camping ? "LW_Camp_Label" : "LW_Camp_LabelRoaming").Translate().Resolve();

        internal static Color TintOf(Color faction) => Color.Lerp(faction, new Color(0.95f, 0.6f, 0.2f), 0.4f);

        /// <summary>The inspect line of a camp band: what the colony saw and when, and about how many (never a tile or an exact count). A standing camp's second line says whom it stops and what that costs.</summary>
        internal static string InspectLine(WorldParty band)
        {
            string faction = band.Faction?.Name ?? "?";
            if (band.phase == PartyPhase.Returning) return "LW_Camp_InspectHome".Translate(faction.Named("FACTION"), BandSize.Word(band.strength).Named("STRENGTH")).Resolve();
            if (!band.Camping) return "LW_Camp_InspectRoaming".Translate(faction.Named("FACTION"), BandSize.Word(band.strength).Named("STRENGTH")).Resolve();
            string seen = "LW_Camp_Inspect".Translate(Place(band.Tile).Named("PLACE"), DateOf(band.campSeenTick).Named("DATE"), BandSize.Word(band.strength).Named("STRENGTH")).Resolve();
            return TollWarnings.DrawnLine(band) is string toll ? seen + "\n" + toll : seen;
        }

        /// <summary>The date of a game tick as the rest of the mod shows one ("5th of Aprimay, 5500").</summary>
        internal static string DateOf(int tick) => GenDate.DateFullStringAt(GenTicks.TicksAbs - Find.TickManager.TicksGame + Mathf.Max(0, tick), Vector2.zero);

        /// <summary>Where a camp lies in words: "north-east of {town}" for the nearest town within 25 tiles, else "far from any town". Reads only.</summary>
        public static string Place(PlanetTile tile)
        {
            Settlement best = null;
            float bestD = 25f;
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                if (s.Destroyed || !s.Spawned || s.Tile.Layer != tile.Layer || EmpireCompat.IsForeignManagedColony(s)) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(s.Tile, tile);
                if (d < bestD || (d == bestD && best != null && s.ID < best.ID))
                {
                    best = s;
                    bestD = d;
                }
            }
            if (best == null) return "LW_Camp_PlaceFar".Translate().Resolve();
            if (best.Tile == tile) return "LW_Camp_PlaceAt".Translate(best.Label.Named("TOWN")).Resolve();
            string dir = Find.WorldGrid.GetDirection8WayFromTo(best.Tile, tile) switch
            {
                Direction8Way.North => "LW_Dir_North".Translate().Resolve(),
                Direction8Way.NorthEast => "LW_Dir_NorthEast".Translate().Resolve(),
                Direction8Way.East => "LW_Dir_East".Translate().Resolve(),
                Direction8Way.SouthEast => "LW_Dir_SouthEast".Translate().Resolve(),
                Direction8Way.South => "LW_Dir_South".Translate().Resolve(),
                Direction8Way.SouthWest => "LW_Dir_SouthWest".Translate().Resolve(),
                Direction8Way.West => "LW_Dir_West".Translate().Resolve(),
                _ => "LW_Dir_NorthWest".Translate().Resolve(),
            };
            return "LW_Camp_Place".Translate(dir.Named("DIR"), best.Label.Named("TOWN")).Resolve();
        }

        // ---- Region page -----------------------------------------------------------------------------------------

        /// <summary>The camps the colony has reason to know of (near a colony or a followed town), in the parties' order. Reads only.</summary>
        internal static IEnumerable<WorldParty> RelevantCamps()
        {
            foreach (WorldParty band in Camped())
                if (Relevant(band)) yield return band;
        }

        // ---- The ambush ------------------------------------------------------------------------------------------

        /// <summary>
        /// A party stepped onto a tile (called right after the interception): a travelling merchant party (or a settler party) on a camp's tile is stopped. True when the party was turned back,
        /// removed or otherwise changed its leg, so the caller returns at once like for the interception. Returns first when no camp is live (one compare), in history, with the setting off.
        /// </summary>
        internal static bool TryAmbush(WorldParty mover)
        {
            if (Live == 0 || SimClock.InHistory || !Enabled || mover.kind != LWPartyDefOf.LW_Merchants && mover.kind != LWPartyDefOf.LW_Settlers && !(mover.kind == LWPartyDefOf.LW_Visitors && NpcVisits.Is(mover))) return false;
            foreach (WorldParty camp in Camped())
                if (camp.Tile == mover.Tile && Victim(mover, camp)) return Ambush(mover, camp);
            return false;
        }

        /// <summary>The parties already on the tile of a camp that has just set up.</summary>
        private static void AmbushAll(WorldParty camp)
        {
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (p.Tile == camp.Tile && Victim(p, camp)) Ambush(p, camp);
        }

        /// <summary>
        /// Who a camp stops: NPC merchant parties (carrying at least <see cref="LivingWorldTuningDef.banditMinLoot"/>) bound for another town or on their way home, settlers on their way out, and travellers
        /// between two towns (<see cref="NpcVisits"/>) on their way out; never a party of the camp's own faction, of a faction that is itself an enemy of everyone, or of the colony, nor one bound for
        /// the colony (deferred incident), waiting at its door, besieging or camped, nor a party that works for a record, carries a figure or has a colonist abroad, nor a tribute convoy, envoy or war band.
        /// </summary>
        internal static bool Victim(WorldParty p, WorldParty camp) => p != camp && camp.Faction != null && camp.campEngagedTick < 0 && IsVictim(p, camp.Faction);

        /// <summary>The victim rule without a camp: a party a camp of this faction could stop (null faction: of any camp). The score of a tile and the traffic it has seen use the same rule.</summary>
        internal static bool IsVictim(WorldParty p, Faction campFaction)
        {
            if (p.Destroyed || !p.Spawned || p.kind?.UsableWorker != true || p.Faction == null) return false;
            if (p.Faction == campFaction || p.Faction.IsPlayer || p.Faction.def.permanentEnemy) return false;
            if (p.deferredParms != null || p.Holding || p.Besieging || p.Camping || p.recordId >= 0 && p.courier == null || p.lw_figureId >= 0 || p.lw_abroadSince >= 0 || p.lw_abroadSkill != null) return false;
            if (p.courier is CourierLoad c)
            {
                if (c.Kin || p.kind != LWPartyDefOf.LW_Merchants || !Enabled || SimClock.InHistory) return false;
                if (c.OnRoad) return p.phase == PartyPhase.Outbound && Couriers.Cargo(c) != null && p.CargoValue + c.fee >= Tuning.T.banditMinLoot;
                if (c.stage != TripStage.Homeward) return false;
            }
            if (p.kind == LWPartyDefOf.LW_Settlers) return p.phase == PartyPhase.Outbound;
            if (p.kind == LWPartyDefOf.LW_Visitors) return NpcVisits.Is(p) && p.phase == PartyPhase.Outbound && p.Destination is Settlement { } stop && stop.Faction != Faction.OfPlayer;
            if (p.kind != LWPartyDefOf.LW_Merchants || p.CargoValue < Tuning.T.banditMinLoot) return false;
            return p.phase == PartyPhase.Returning || p.Destination is Settlement { } town && town.Faction != Faction.OfPlayer;
        }

        /// <summary>The roll against a victim: the camp's strength against its escort (at least the floor), one draw. Robbed below the chance.</summary>
        internal static float RobChance(WorldParty victim, WorldParty camp)
        {
            LivingWorldTuningDef t = Tuning.T;
            float defence = Mathf.Max(victim.strength, t.banditEscortFloor) * t.banditEscortWeight;
            return Mathf.Clamp(camp.strength / (camp.strength + defence), 0.15f, 0.90f);
        }

        internal static float Roll(int a, int b, int seed)
        {
            if (TestRoll is float fixedRoll) return fixedRoll;
            Rand.PushState(Gen.HashCombineInt(Gen.HashCombineInt(Gen.HashCombineInt(a, b), Find.TickManager.TicksGame), Salted(seed)));
            try
            {
                return Rand.Value;
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static bool Ambush(WorldParty victim, WorldParty camp)
        {
            StatAmbushed++;
            bool outbound = victim.phase == PartyPhase.Outbound;
            if (victim.kind == LWPartyDefOf.LW_Visitors)
            {
                // Travellers carry nothing the world counts: robbed, the trip is over (they turn home, no goodwill, no faith); through, they walk on.
                if (Roll(victim.ID, camp.ID, AmbushSeed) >= RobChance(victim, camp))
                {
                    StatEscaped++;
                    return false;
                }
                StatRobbed++;
                StatRobbedVisitors++;
                AnnounceRobbery(victim, camp);
                victim.kind.Worker.DestinationLost(victim);
                return true;
            }
            if (victim.kind == LWPartyDefOf.LW_Settlers)
            {
                // Nothing to take: the settlers turn back.
                StatSettlersTurned++;
                StatEscaped++;
                victim.kind.Worker.DestinationLost(victim);
                return true;
            }
            bool robbed = Roll(victim.ID, camp.ID, AmbushSeed) < RobChance(victim, camp);
            if (victim.courier is { OnRoad: true } load)
            {
                if (robbed)
                {
                    Couriers.MarkLost(victim,"Robbery");
                    StatRobbed++;
                    Rob(victim,camp);
                    Couriers.Lost(victim,"Robbery");
                    return true;
                }
                StatEscaped++;
                if (load.stage == TripStage.BringingBack) return false;
                Couriers.BringBack(victim);
                return true;
            }
            if (robbed)
            {
                Rob(victim, camp);
                StatRobbed++;
                AnnounceRobbery(victim, camp);
                if (!outbound) return false; // on its way home it walks on, empty-handed
                victim.deferredParms = null;
                if (victim.NpcVisitStop) victim.TurnBack(); else victim.Disband();
                return true;
            }
            StatEscaped++;
            if (!outbound) return false; // walks on with its cargo
            victim.kind.Worker.DestinationLost(victim); // turned back by the camp, cargo intact
            return true;
        }

        /// <summary>The camp takes the party's silver and goods into its own (the band's purse is its ledger: <see cref="PartyWorker_WarBand.ArrivedHome"/> credits it to the town). Its strength does not grow: nothing paid for it.</summary>
        private static void Rob(WorldParty victim, WorldParty camp)
        {
            camp.silver += victim.silver;
            for (int i = 0; i < victim.cargo.Length && i < camp.cargo.Length; i++) camp.cargo[i] += victim.cargo[i];
            victim.silver = 0f;
            Array.Clear(victim.cargo, 0, victim.cargo.Length);
        }

        /// <summary>
        /// A robbery within <see cref="LivingWorldTuningDef.banditNearRadius"/> tiles of a colony is told once, from the shared daily cap of camp and siege messages. It says what happened and to whom they were
        /// going, never a route or a claim about trade.
        /// </summary>
        internal static void AnnounceRobbery(WorldParty victim, WorldParty camp)
        {
            if (SimClock.InHistory || !NearColony(camp.Tile)) return;
            Follows.NoteRobbery(victim, SimClock.TicksAbs); // the followed town remembers it even when the day's message cap is spent
            int now = Find.TickManager.TicksGame;
            if (!Sieges.TakeCampMessageSlot(now / GenDate.TicksPerDay)) return;
            string origin = victim.originName ?? victim.Origin?.Label ?? "?";
            StatMessages++;
            StatRobberyMessages++;
            LastMessage = "LW_Camp_Robbed".Translate(origin.Named("ORIGIN"), NearestColonyLabel(camp.Tile).Named("COLONY")).Resolve();
            MessageLines.Send(LastMessage, new LookTargets(camp), MessageTypeDefOf.NegativeEvent);
        }

        private static string NearestColonyLabel(PlanetTile tile)
        {
            string label = null;
            float best = float.MaxValue;
            foreach (Map m in Find.Maps)
            {
                if (!m.IsPlayerHome || !m.Tile.Valid || m.Tile.Layer != tile.Layer) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(m.Tile, tile);
                if (d < best) (best, label) = (d, m.Parent?.Label ?? m.Tile.tileId.ToString());
            }
            return label ?? "?";
        }

        /// <summary>
        /// What a new camp takes along from its town: goods from the town's stock (the stock paths the traders use), worth at most <see cref="LivingWorldTuningDef.banditPurseValue"/>, at most a tenth of any one
        /// stock, from the two or three best stocked. They are the band's cargo, so breaking the camp always pays something, and what comes home is credited back to the stock (<see cref="PartyWorker_WarBand.ArrivedHome"/>). No silver is made.
        /// </summary>
        internal static void SeedPurse(WorldParty band, CompSettlementLife town)
        {
            float budget = Tuning.T.banditPurseValue;
            if (budget <= 0f || town == null || !town.initialized) return;
            var order = new List<CommodityDef>(Commodities.All);
            order.RemoveAll(c => c.index >= town.stock.Length || c.index >= band.cargo.Length || c.silverPerUnit <= 0f);
            order.Sort((a, b) =>
            {
                float va = town.stock[a.index] * a.silverPerUnit, vb = town.stock[b.index] * b.silverPerUnit;
                return va != vb ? vb.CompareTo(va) : a.index.CompareTo(b.index);
            });
            int taken = 0;
            foreach (CommodityDef c in order)
            {
                if (taken >= 3 || budget < 5f) break;
                float units = Mathf.Min(town.stock[c.index] * 0.1f, budget / c.silverPerUnit);
                if (units * c.silverPerUnit < 5f) continue;
                town.stock[c.index] -= units;
                band.cargo[c.index] += units;
                budget -= units * c.silverPerUnit;
                taken++;
            }
            if (taken > 0) StatPursed++;
        }

        // ---- Towns clearing camps --------------------------------------------------------------------------------

        /// <summary>
        /// Called inside <see cref="DailyStep"/> after the spawn: a town of a non-pirate faction with men to spare, at peace and within <see cref="LivingWorldTuningDef.banditClearRadius"/> tiles of a camp,
        /// may send a band to clear it (a chance a day under the clearing seed). No draw when no camp has a town in reach.
        /// </summary>
        private static void ClearStep(LivingWorldComponent comp, int now)
        {
            if (Live == 0 || !PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_WarBand)) return;
            LivingWorldTuningDef t = Tuning.T;
            Rand.PushState(Gen.HashCombineInt(now, Salted(ClearSeed)));
            try
            {
                foreach (WorldParty camp in Camped().ToList())
                {
                    if (camp.campEngagedTick >= 0 || Targeted(camp.Tile)) continue;
                    Source from = ClearSource(comp, camp.Tile);
                    if (from == null || !Rand.Chance(t.banditClearChance)) continue;
                    float strength = from.life.garrison * Rand.Range(0.4f, 0.6f);
                    from.life.garrison -= strength;
                    WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_WarBand, from.fs.faction, from.life.Settlement, null, camp.Tile);
                    p.mission = ClearCamp;
                    p.strength = strength;
                    p.strengthPaid = strength;
                    if (Testing.AutoTest.Active) LWLog.Message($"[camps] {from.fs.faction.Name} band of {strength:F0} leaves {from.life.Settlement.Label} to clear the camp on tile {camp.Tile.tileId}");
                    return;
                }
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static bool Targeted(PlanetTile campTile)
        {
            foreach (WorldParty p in WorldParty.All)
                if (!p.Destroyed && IsClearing(p) && p.phase == PartyPhase.Outbound && p.destinationTile == campTile) return true;
            return false;
        }

        private static Source ClearSource(LivingWorldComponent comp, PlanetTile campTile)
        {
            Source best = null;
            float bestD = float.MaxValue;
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || f.IsPlayer || f.def.permanentEnemy || Eligible(f) || !FactionState.IsSimulated(f) || comp.AtWar(fs) || Tributaries.IsClient(f)) continue;
                if (PartyBudget.CountOf(LWPartyDefOf.LW_WarBand, f) - PartyBudget.CountOf(LWPartyDefOf.LW_WarBand, f, Camp) >= 3) continue;
                foreach (CompSettlementLife s in fs.settlements)
                {
                    Settlement town = s.Settlement;
                    if (!s.Active || town == null || !town.Spawned || town.Faction != f || town.Tile.Layer != campTile.Layer || !Military.HasSurplus(s, fs)) continue;
                    float d = Find.WorldGrid.ApproxDistanceInTiles(town.Tile, campTile);
                    if (d > Tuning.T.banditClearRadius || d > bestD || (d == bestD && town.ID > best.life.Settlement.ID) || !Find.WorldReachability.CanReach(town.Tile, campTile)) continue;
                    best = new Source { life = s, fs = fs };
                    bestD = d;
                }
            }
            return best;
        }

        private static WorldParty CampOn(PlanetTile tile)
        {
            foreach (WorldParty camp in Camped())
                if (camp.Tile == tile) return camp;
            return null;
        }

        /// <summary>A town's band reached the tile it was sent to (see <see cref="PartyWorker_WarBand"/>): no camp there (moved, gone, broken) calls it off; else the two fight with own maths.</summary>
        internal static bool ResolveNpc(WorldParty p)
        {
            WorldParty camp = Enabled ? CampOn(p.Tile) : null;
            p.deferredParms = null;
            if (camp == null || camp.campEngagedTick >= 0)
            {
                StatCalledOff++;
                if (p.strengthPaid > 0f) p.strength = p.strengthPaid;
                p.TurnBack();
                return false;
            }
            float s = p.strength, before = camp.strength;
            float chance = Mathf.Clamp(s / (s + before), 0.2f, 0.85f);
            Rand.PushState(Gen.HashCombineInt(Gen.HashCombineInt(Gen.HashCombineInt(p.ID, camp.ID), Find.TickManager.TicksGame), Salted(NpcSeed)));
            bool won;
            try
            {
                won = (TestRoll ?? Rand.Value) < chance;
                float loss = Rand.Range(0.4f, 0.6f);
                if (won) camp.strength = before * (1f - loss);
                else p.strength = s * (1f - loss);
            }
            finally
            {
                Rand.PopState();
            }
            p.strengthPaid = Mathf.Min(p.strengthPaid, p.strength); // a later call-off must not bring the dead back
            camp.strengthPaid = Mathf.Min(camp.strengthPaid, camp.strength); // nor the camp's
            if (won && Sieges.Broken(before, camp.strength, routed: false))
            {
                StatClearedByNpc++;
                p.silver += camp.silver; // the camp's purse and goods go home with the town's band
                for (int i = 0; i < camp.cargo.Length && i < p.cargo.Length; i++) p.cargo[i] += camp.cargo[i];
                camp.silver = 0f;
                camp.tollSilver = 0f;
                camp.tollCargo = null;
                Array.Clear(camp.cargo, 0, camp.cargo.Length);
                WriteBrokenChronicle(camp, p.Faction, involvesPlayer: false);
                EndCamp(camp);
            }
            else if (won) StatClearHeld++;
            if (p.strength < 5f) return true;
            p.TurnBack();
            return false;
        }

        /// <summary>The camp is over after a defeat: the survivors go home (or the band is gone with the last of them).</summary>
        private static void EndCamp(WorldParty camp)
        {
            camp.campUntilTick = camp.campEngagedTick = -1;
            CampGone(camp);
            if (camp.strength < 5f) camp.Disband();
            else if (camp.phase == PartyPhase.Outbound) camp.TurnBack(); // one already walking home (the setting went off mid-fight) is not turned back again: that would remove it
        }

        private static void WriteBrokenChronicle(WorldParty camp, Faction breaker, bool involvesPlayer)
        {
            ChronicleEventDef def = LWChronicleDefOf.LW_BanditCampBroken;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (def == null || comp == null || !comp.CanAllocate) return;
            string breakerName = (involvesPlayer ? Faction.OfPlayer : breaker)?.Name ?? "?";
            comp.chronicle.Record(def, def.text.Formatted(breakerName.Named("BREAKER"), (camp.Faction?.Name ?? "?").Named("FACTION"), Place(camp.Tile).Named("PLACE")).Resolve(),
                involvesPlayer ? Faction.OfPlayer : breaker, camp.Faction, tile: camp.Tile, involvesPlayer: involvesPlayer, silent: true);
        }

        // ---- The colony attacks a camp ---------------------------------------------------------------------------

        /// <summary>A hostile camp on the caravan's tile or next to it, on its layer.</summary>
        internal static bool NearCamp(Caravan caravan, WorldParty band)
        {
            if (!band.Camping || band.Destroyed || !band.Spawned || band.Faction?.HostileTo(Faction.OfPlayer) != true) return false;
            PlanetLayer layer = caravan.Tile.Layer;
            return layer != null && layer == band.Tile.Layer && layer.IsNeighborOrSame(caravan.Tile, band.Tile);
        }

        /// <summary>Some camp near the caravan has a fight open (the siege commands are disabled while it lasts: one fight per tile).</summary>
        internal static bool EngagedNear(Caravan caravan)
        {
            foreach (WorldParty band in Camped())
                if (band.campEngagedTick >= 0 && NearCamp(caravan, band)) return true;
            return false;
        }

        private static bool SiegeEngagedNear(Caravan caravan)
        {
            foreach (WorldParty band in WorldParty.All)
                if (band.Besieging && !band.Destroyed && band.siegeEngagedTick >= 0 && Sieges.Near(caravan, band)) return true;
            return false;
        }

        private static List<WorldParty> NearCamps(Caravan caravan)
        {
            var list = new List<WorldParty>();
            foreach (WorldParty band in Camped())
                if (NearCamp(caravan, band)) list.Add(band);
            return list;
        }

        internal static IEnumerable<Gizmo> AttackGizmos(Caravan caravan)
        {
            if (!Enabled || caravan == null || !caravan.IsPlayerControlled || !caravan.Spawned) yield break;
            List<WorldParty> camps = NearCamps(caravan);
            foreach (WorldParty band in camps)
            {
                WorldParty b = band;
                string place = Place(band.Tile);
                var cmd = new Command_Action
                {
                    defaultLabel = camps.Count == 1 ? "LW_Camp_Gizmo".Translate().Resolve() : "LW_Camp_GizmoOf".Translate(place.Named("PLACE")).Resolve(),
                    defaultDesc = "LW_Camp_GizmoDesc".Translate(band.Faction.Name.Named("FACTION"), place.Named("PLACE"), BandSize.Word(band.strength).Named("STRENGTH"), DateOf(band.campSeenTick).Named("DATE"),
                        BandSize.Share(Sieges.BrokenLine(band.strength), band.strength).Named("LINE")).Resolve() + LootLine(PlanLoot(band).Any),
                    icon = Settlement.AttackCommand,
                    groupable = false,
                    action = () => StartAttack(caravan, b),
                };
                string why = CannotAttack(caravan, band);
                if (why != null) cmd.Disable(why);
                yield return cmd;
            }
        }

        /// <summary>What an attack is told of the loot, as a paragraph of its own; empty for a camp that has none.</summary>
        internal static string LootLine(bool any) => any ? "\n\n" + "LW_Camp_Loot".Translate().Resolve() : "";

        /// <summary>Why this caravan cannot attack the camp now (null: it can).</summary>
        internal static string CannotAttack(Caravan caravan, WorldParty band)
        {
            if (Sieges.ReliefBlocked) return "LW_Camp_Busy".Translate().Resolve();
            if (band.campEngagedTick >= 0 || SiegeEngagedNear(caravan)) return "LW_Camp_Engaged".Translate().Resolve();
            if (!CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(caravan.Tile)) return "LW_Camp_NoField".Translate(Place(band.Tile).Named("PLACE")).Resolve();
            List<Pawn> pawns = caravan.PawnsListForReading;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                // Slaves count towards toll deterrence, but an owner must be able to lead the attack.
                if (caravan.IsOwner(p) && Tolls.FitToFight(p)) return null;
            }
            return "LW_Camp_NoFighters".Translate().Resolve();
        }

        /// <summary>The colony's caravan falls on the camp (the interception's encounter, with the band left standing). False: refused or nobody to meet.</summary>
        internal static bool StartAttack(Caravan caravan, WorldParty band)
        {
            if (!Enabled || caravan == null || band == null || band.Destroyed || !band.Camping || !caravan.Spawned || !NearCamp(caravan, band))
            {
                if (Testing.AutoTest.Active) LWLog.Message($"[camps] attack refused: enabled {Enabled}, caravan {caravan != null && caravan.Spawned}, camp {band?.Label} camped {band?.Camping}");
                return false;
            }
            string why = CannotAttack(caravan, band);
            if (why != null)
            {
                MessageLines.Send(why, MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            var attackers = new List<Pawn>(caravan.PawnsListForReading); // the caravan can be gone once the map is made
            if (Interception.Encounter(band, caravan, null, camp: true))
            {
                band.tollPasses?.Remove(caravan.ID);
                Tolls.EndPasses(band, attackers);
                return true;
            }
            if (Testing.AutoTest.Active) LWLog.Message($"[camps] attack on {band.Label}: no group could be made to meet the caravan");
            MessageLines.Send("LW_Camp_NoBattle".Translate(Place(band.Tile).Named("PLACE")), MessageTypeDefOf.RejectInput, historical: false);
            return false;
        }

        // ---- The fight -------------------------------------------------------------------------------------------

        /// <summary>The encounter map exists (called from the long event): the camp's loot lies on the bandits' side and the colony is told what it fell on.</summary>
        internal static void Notify_AttackMapMade(WorldParty band, Map map, List<Pawn> enemies, Caravan caravan, int strength)
        {
            Pawn near = enemies.FirstOrDefault(e => e.Spawned);
            bool loot = MoveLootToMap(band, map, near?.Position ?? map.Center).Count > 0;
            Faction f = band.Faction;
            Find.LetterStack.ReceiveLetter("LW_Camp_AttackLabel".Translate(), "LW_Camp_AttackText".Translate(caravan.Label.Named("CARAVAN"), f.Name.Named("FACTION"), Place(band.Tile).Named("PLACE"),
                BandSize.Word(strength).Named("STRENGTH"), BandSize.Share(Sieges.BrokenLine(strength), strength).Named("LINE")) + LootLine(loot), LetterDefOf.ThreatBig, enemies, f);
        }

        /// <summary>Debit only what reached the map, including merges. Return only newly spawned stacks so cleanup never destroys a stack that was already there.</summary>
        internal static List<Thing> MoveLootToMap(WorldParty band, Map map, IntVec3 near)
        {
            var placed = new List<Thing>();
            int Place(Thing t)
            {
                int count = 0;
                GenPlace.TryPlaceThing(t, near, map, ThingPlaceMode.Near, (_, n) => count += n);
                if (t.Spawned) placed.Add(t);
                else if (!t.Destroyed && t.stackCount > 0 && t.holdingOwner == null) t.Destroy();
                return count;
            }
            LootPlan plan = PlanLoot(band);
            if (!plan.Any) return placed;
            LootPlan moved = PlaceLoot(plan, band.Faction, Place);
            band.silver = Mathf.Max(0f, band.silver - moved.silver);
            band.tollSilver = Mathf.Max(0f, band.tollSilver - moved.silver);
            for (int i = 0; i < band.cargo.Length; i++)
            {
                band.cargo[i] = Mathf.Max(0f, band.cargo[i] - moved.units[i]);
                if (band.tollCargo != null) band.tollCargo[i] = Mathf.Max(0f, band.tollCargo[i] - moved.units[i]);
            }
            if (Testing.AutoTest.Active) LWLog.Message($"[camps] attack on {band.Label}: {moved.value:F0} in loot on the map, {band.silver:F0} silver and {band.cargo.Sum():F0} goods left in the ledger");
            return placed;
        }

        /// <summary>The tolls in full, plus the band's other loot up to <see cref="LivingWorldTuningDef.banditLootMax"/>. The ledger changes in <see cref="MoveLootToMap"/>.</summary>
        internal struct LootPlan
        {
            internal int silver;
            internal float[] units;
            internal float value;
            internal bool Any => value > 0.5f;
        }

        internal static LootPlan PlanLoot(WorldParty band)
        {
            float other = band.silver - band.tollSilver;
            for (int i = 0; i < band.cargo.Length && i < Commodities.Count; i++)
                other += (band.cargo[i] - (band.tollCargo?[i] ?? 0f)) * Commodities.All[i].silverPerUnit;
            float scale = other <= Tuning.T.banditLootMax ? 1f : Tuning.T.banditLootMax / other;
            float Share(float total, float paid) => paid + (total - paid) * scale;
            var plan = new LootPlan { silver = Mathf.FloorToInt(Share(band.silver, band.tollSilver)), units = new float[band.cargo.Length] };
            plan.value = plan.silver;
            for (int i = 0; i < band.cargo.Length && i < Commodities.Count; i++)
            {
                plan.units[i] = Share(band.cargo[i], band.tollCargo?[i] ?? 0f);
                plan.value += plan.units[i] * Commodities.All[i].silverPerUnit;
            }
            return plan;
        }

        /// <summary>
        /// The plan's silver and goods as things (the existing cargo-to-things path of tribute goods, at the band's faction's tech). Goods come in whole pieces: what is left of their worth lies there as
        /// silver, so nothing the colony paid is lost when it wins it back.
        /// </summary>
        internal static LootPlan PlaceLoot(LootPlan plan, Faction faction, Func<Thing, int> place)
        {
            var moved = new LootPlan { units = new float[plan.units.Length] };
            var change = new float[plan.units.Length];
            float rest = 0f;
            TechLevel tech = faction != null ? KnowHow.Effective(faction) : TechLevel.Industrial;
            foreach (CommodityDef c in Commodities.All)
            {
                if (c.index >= plan.units.Length || plan.units[c.index] <= 0.0001f) continue;
                float worth = plan.units[c.index] * c.silverPerUnit;
                TributeGoods.GoodsPlan goods = TributeGoods.Plan(c, worth, tech);
                if (goods.Any)
                {
                    int count = 0;
                    foreach (Thing t in TributeGoods.Make(goods)) count += place(t);
                    float value = count * (goods.madeValue / goods.count);
                    moved.units[c.index] = value / c.silverPerUnit;
                    moved.value += value;
                }
                change[c.index] = Mathf.Max(0f, worth - goods.madeValue);
                rest += change[c.index];
            }
            int silver = 0;
            for (int left = plan.silver + Mathf.FloorToInt(rest + 0.001f); left > 0;)
            {
                Thing coins = ThingMaker.MakeThing(ThingDefOf.Silver);
                coins.stackCount = Mathf.Min(left, coins.def.stackLimit);
                left -= coins.stackCount;
                silver += place(coins);
            }
            moved.value += silver;
            moved.silver = Mathf.Min(plan.silver, silver);
            // Silver beyond the purse came from fractions of goods. Charge those fractions only as far as the coins fit.
            float extra = silver - moved.silver;
            for (int i = 0; i < change.Length && extra > 0f; i++)
            {
                if (change[i] <= 0f) continue;
                float used = Mathf.Min(extra, change[i]);
                moved.units[i] += used / Commodities.All[i].silverPerUnit;
                extra -= used;
            }
            return moved;
        }

        /// <summary>The attack's lord is gone (called from <see cref="Bridge.Notify_LordRemoved"/>, once: the context is removed first).</summary>
        internal static void Notify_AttackEnded(IncidentContext ctx, Lord lord)
        {
            try
            {
                WorldParty band = null;
                for (int i = 0; i < WorldParty.All.Count; i++)
                    if (WorldParty.All[i].ID == ctx.campPartyId)
                    {
                        band = WorldParty.All[i];
                        break;
                    }
                float held = 0f;
                foreach (Pawn p in lord.ownedPawns)
                    if (!p.Dead) held += p.kindDef?.combatPower ?? 40f; // the pawns standing when the map closed
                bool routed = lord.CurLordToil is LordToil_PanicFlee;
                Map map = lord.Map;
                var colonists = new List<Pawn>();
                if (map != null) colonists.AddRange(map.mapPawns.FreeColonistsSpawned);
                if (colonists.Count == 0 && map != null && map.Tile.Valid)
                    foreach (Caravan c in Find.WorldObjects.Caravans)
                    {
                        if (!c.IsPlayerControlled || c.Tile != map.Tile) continue;
                        foreach (Pawn p in c.PawnsListForReading)
                            if (p.IsFreeColonist) colonists.Add(p);
                    }
                EndAttack(band, ctx, held, colonists, routed);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("camp attack end: " + e, 0x4c570b05);
            }
        }

        /// <summary>
        /// What is left of the camp after the colony's attack: broken (fewer left than the line, or in flight), the band's loot lay on the map and leaves its ledger, a deed and a chronicle line
        /// are written and the survivors go home; held, the camp goes on with the survivors and its loot.
        /// </summary>
        internal static void EndAttack(WorldParty band, IncidentContext ctx, float heldPower, List<Pawn> colonists, bool routed)
        {
            if (band == null || band.Destroyed)
            {
                if (Testing.AutoTest.Active) LWLog.Message($"[camps] attack ended with no band (party {ctx?.campPartyId})");
                return;
            }
            int now = Find.TickManager.TicksGame;
            band.campEngagedTick = -1;
            float before = band.strength, gen = ctx.generatedPower;
            if (gen <= 0f)
            {
                if (Testing.AutoTest.Active) LWLog.Message($"[camps] attack on {band.Label}: the group's power was not measured, the camp goes on");
                return;
            }
            float remaining = before * Mathf.Clamp01((ctx.exitedPower + heldPower) / gen);
            band.strength = remaining;
            band.strengthPaid = Mathf.Min(band.strengthPaid, remaining); // a later call-off must not bring the dead back
            band.silver += Mathf.Max(0f, ctx.exitedSilver - ctx.silverAtStart); // the silver raiders carried off the map (the loot they picked up) is the band's again, once
            if (!Sieges.Broken(before, remaining, routed))
            {
                if (!band.Camping)
                {
                    if (Testing.AutoTest.Active) LWLog.Message($"[camps] attack on {band.Label}: the band left the camp during the fight, nothing held");
                    return;
                }
                band.campUntilTick = Mathf.Max(band.campUntilTick, now + Mathf.RoundToInt(Tuning.T.siegeResumeHours * GenDate.TicksPerHour));
                StatHeld++;
                MessageLines.Send("LW_Camp_Holds".Translate(Place(band.Tile).Named("PLACE"), BandSize.Share(remaining, before).Named("REMAINING")), new LookTargets(band), MessageTypeDefOf.NeutralEvent);
                return;
            }
            StatBroken++;
            string place = Place(band.Tile);
            PlayerDeeds.Notify_BanditCampBroken(band, place, colonists);
            Find.LetterStack.ReceiveLetter("LW_CampBroken_Label".Translate(), "LW_CampBroken_Text".Translate(band.Faction.Name.Named("FACTION"), place.Named("PLACE"), BandSize.Share(remaining, before).Named("REMAINING")), LetterDefOf.PositiveEvent, new LookTargets(band), band.Faction);
            EndCamp(band);
        }

        // ---- Lifecycle -------------------------------------------------------------------------------------------

        /// <summary>Camp bands are parties and are destroyed by the caller: only the statics are left.</summary>
        public static void ResetStatics()
        {
            liveTick = -1;
            liveCount = 0;
            LastMessage = null;
            TestRoll = null;
            TestNoColony = false;
            TestColonyDays = null;
            TestRefusedTiles.Clear();
            pool.Clear();
            candidates.Clear();
            townBuffer.Clear();
            trafficSeen.Clear();
            Tolls.ResetStatics();
        }

        public static void Notify_PreparedForRemoval(LivingWorldComponent comp) => ResetStatics();

        /// <summary>The daily metrics line (the tuning acceptance run reads it).</summary>
        public static string MetricsLine() =>
            $"camps live={Live} near={CountNear()} bands={CountBands()} spawned={StatSpawned} pity={StatPity} ambushed={StatAmbushed} robbed={StatRobbed} escaped={StatEscaped} cleared={StatClearedByNpc} robbedVisitors={StatRobbedVisitors} robberyMsgs={StatRobberyMessages} msgs={StatMessages} pursed={StatPursed} trafficTiles={trafficSeen.Count} trafficPicks={StatTrafficPicks} {Tolls.Metrics()}";
    }
}
