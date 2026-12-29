using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Where a frontier expedition stands. Additive: a missing value reads as <see cref="ScoutOut"/>.</summary>
    public enum FrontierStatus : byte
    {
        ScoutOut = 0,
        ReportedGood = 1,
        ReportedBad = 2,
        ColumnOut = 3,
    }

    /// <summary>
    /// One frontier attempt: an additive save record on <see cref="LivingWorldComponent"/>, missing = inert, no RNG on load.
    /// The party link (<see cref="partyId"/>) is transient: it is rebound by id after a reload and purged when the party is gone.
    /// </summary>
    public class FrontierExpedition : IExposable
    {
        public int factionId = -1;
        public int senderTownId = -1;
        public int partyId = -1;
        public PlanetTile site = PlanetTile.Invalid;
        public int reportTicks = -1;
        public byte status;
        /// <summary>Outbound column deadline. A legacy column without one gets the remaining trip plus grace.</summary>
        public int deadlineTicks = -1;

        public void ExposeData()
        {
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref senderTownId, "sender", -1);
            Scribe_Values.Look(ref partyId, "party", -1);
            Scribe_Values.Look(ref site, "site", PlanetTile.Invalid);
            Scribe_Values.Look(ref reportTicks, "report", -1);
            Scribe_Values.Look(ref status, "status", (byte)FrontierStatus.ScoutOut);
            Scribe_Values.Look(ref deadlineTicks, "deadline", -1);
        }

        public FrontierStatus Status
        {
            get => (FrontierStatus)status;
            set => status = (byte)value;
        }
    }

    /// <summary>
    /// Frontier expeditions: a scout party and then a settler column on the
    /// existing <c>LW_Settlers</c> kind (mission bytes only), a far-band biome-scored deterministic site choice, and the
    /// party budgets. The world switch gates launches and draws. History never runs expeditions.
    /// </summary>
    public static class Frontier
    {
        // ---- constants (the flood cap and the chance floor come from the census, never reseeded) -------------

        /// <summary>The fixed band: 30-80 tiles from the sender town.</summary>
        public const int MinTiles = 30;
        public const int MaxTiles = 80;
        /// <summary>Neighbour steps the site search floods (cap; measured stepsNeeded=128 on the widest world).</summary>
        public const int FloodSteps = 128;
        /// <summary>Concurrent frontier parties worldwide (scouts + columns together).</summary>
        public const int MaxParties = 4;
        /// <summary>
        /// The daily attempt chance per eligible faction: 0.006 gives at least two founded columns per 120 days on the
        /// census seeds (floors 0.0045 and 0.0057). Never reseeded to pass a test.
        /// </summary>
        public const float ChancePerDay = 0.006f;
        /// <summary>A scout is two people: no cost beyond the trip; they come home with the same two.</summary>
        public const float ScoutPopulation = 2f;

        /// <summary>The <see cref="WorldParty.mission"/> bytes of the two frontier missions on <c>LW_Settlers</c>.</summary>
        public const byte ScoutMission = 1;
        public const byte ColumnMission = 2;

        /// <summary>
        /// Test seam: fires the daily attempt without the roll (no RNG drawn), so a case is deterministic.
        /// False: the ordinary roll.
        /// </summary>
        internal static bool ForceAttempt;

        /// <summary>
        /// Measurement seam (LIVINGWORLD_FRONTIER_CHANCE): the daily chance this run rolls with instead of
        /// <see cref="ChancePerDay"/> (the roll still draws). Negative: the shipped constant. Read once per process;
        /// unset or unparsable keeps the shipped constant, so ordinary runs never see the seam.
        /// </summary>
        internal static float ChanceOverride = ReadChanceOverride();

        private static float ReadChanceOverride()
        {
            string raw = System.Environment.GetEnvironmentVariable("LIVINGWORLD_FRONTIER_CHANCE");
            return float.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value) && value >= 0f
                ? value
                : -1f;
        }

        internal static float Chance => ChanceOverride >= 0f ? ChanceOverride : ChancePerDay;

        /// <summary>the feature plays only in live time and only with the setting on.</summary>
        internal static bool Enabled => !SimClock.InHistory && LivingWorldComponent.Instance is { frontierEnabled: true, preparedForRemoval: false };

        // ---- the daily attempt (Expansion.DailyStep, after the ordinary 2% roll) ------------------------------------

        /// <summary>One faction's frontier attempt: the separate daily roll, the sender, the far-band site and the scout launch.</summary>
        internal static void Attempt(LivingWorldComponent comp, FactionState fs, SplitDisposition policy, float pace)
        {
            if (!Enabled || comp == null || fs?.faction == null) return;
            Faction f = fs.faction;
            if (f.defeated || comp.FactionById(fs.factionId) != f || fs.settlements.Count == 0 || fs.treasury < 600f || Tributaries.IsClient(f)) return;
            if (fs.settlements.Count >= Expansion.Cap(comp, fs) || PartyBudget.CountOf(LWPartyDefOf.LW_Settlers, f) > 0) return;
            if (!PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Settlers) || CountLive() >= MaxParties) return;
            if (comp.lw_frontierExpeditions != null)
                foreach (var report in comp.lw_frontierExpeditions)
                    if (report.factionId == f.loadID && report.Status == FrontierStatus.ReportedGood) return;
            bool hit = ForceAttempt;
            if (!hit)
            {
                float exp = fs.TraitFactor(t => t.expansion);
                float factor = Factor(policy);
                hit = Rand.Chance(Chance * pace * exp * (fs.goal == RulerGoalKind.Expand ? 2f : 1f) * factor);
            }
            if (!hit) return;
            CompSettlementLife origin = Expansion.Sender(fs, policy);
            if (origin == null || !TryFindFrontierSite(fs, origin.Settlement.Tile, out PlanetTile site)) return;
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Settlers, f, origin.Settlement, null, site);
            if (!p.Spawned || p.Destroyed) return;
            p.mission = ScoutMission;
            p.population = ScoutPopulation;
            p.strength = ScoutPopulation;
            origin.population -= ScoutPopulation;
            (comp.lw_frontierExpeditions ??= new List<FrontierExpedition>()).Add(new FrontierExpedition
            {
                factionId = f.loadID,
                senderTownId = origin.Settlement.ID,
                partyId = p.ID,
                site = site,
                status = (byte)FrontierStatus.ScoutOut,
            });
            if (Testing.FrontierYears.Current is { } year) year.scouts++;
            Note($"scout launch faction={f.Name} sender={origin.Settlement.Label} site={site.tileId} d={Find.WorldGrid.ApproxDistanceInTiles(origin.Settlement.Tile, site):F0}");
        }

        /// <summary>
        /// The frontier's own daily pass: every eligible faction in loadID order, after the ordinary roll's loop.
        /// A failed ordinary search or roll no longer skips a faction's frontier attempt, and the order does not
        /// inherit the saved list order. Attempt re-checks every eligibility rule fresh.
        /// </summary>
        internal static void DailyPass(LivingWorldComponent comp, float pace)
        {
            if (!Enabled || comp == null) return;
            List<FactionState> ordered = new List<FactionState>();
            foreach (FactionState fs in comp.factionStates)
                if (fs != null && fs.faction != null) ordered.Add(fs);
            ordered.Sort((a, b) => a.faction.loadID.CompareTo(b.faction.loadID));
            foreach (FactionState fs in ordered)
            {
                SplitDisposition policy = Tuning.Inert ? SplitDisposition.None : fs.splitDisposition;
                Attempt(comp, fs, policy, pace);
            }
        }

        private static float Factor(SplitDisposition policy) => policy switch
        {
            SplitDisposition.Homebound => 0.60f,
            SplitDisposition.Expansionist => 1.65f,
            SplitDisposition.Migrants => 0.90f,
            _ => 1f,
        };

        /// <summary>Launches the columns whose scout reported good (before the faction rolls of the day); purges ended attempts.</summary>
        internal static void StepColumns(LivingWorldComponent comp, bool canLaunch = true)
        {
            if (comp == null || SimClock.InHistory) return;
            if (!Enabled) { ResolveOutstanding(comp); return; } // off: outstanding records end here too, nothing launches
            if (comp.lw_frontierExpeditions is not { Count: > 0 }) return;
            List<FrontierExpedition> snapshot = new List<FrontierExpedition>(comp.lw_frontierExpeditions);
            foreach (FrontierExpedition r in snapshot)
            {
                if (!comp.lw_frontierExpeditions.Contains(r)) continue;
                switch (r.Status)
                {
                    case FrontierStatus.ScoutOut:
                    case FrontierStatus.ColumnOut:
                        if (LivingWorldComponent.WorldObjectById(r.partyId) is not WorldParty p || p.Destroyed
                            || p.phase != PartyPhase.Outbound || p.kind != LWPartyDefOf.LW_Settlers
                            || p.mission != (r.Status == FrontierStatus.ScoutOut ? ScoutMission : ColumnMission)
                            || p.Faction?.loadID != r.factionId || r.senderTownId < 0 || p.originId != r.senderTownId)
                            comp.lw_frontierExpeditions.Remove(r);
                        else if (r.Status == FrontierStatus.ColumnOut && LostColumn(p, r)) p.Disband();
                        break;
                    case FrontierStatus.ReportedGood:
                        if (canLaunch) TryLaunchColumn(comp, r);
                        break;
                    default:
                        comp.lw_frontierExpeditions.Remove(r);
                        break;
                }
            }
        }

        private static int Deadline(WorldParty p) => (int)System.Math.Min(int.MaxValue,
            (long)Find.TickManager.TicksGame + 2L * p.TicksToArrive() + 10L * GenDate.TicksPerDay);

        // Only a verified outbound column can be lost. The arrival worker consumes it on return
        // from the callback. On the daily pass the caller disbands it directly.
        internal static bool LostOnArrival(WorldParty p)
        {
            if (!Enabled || p.phase != PartyPhase.Outbound) return false;
            FrontierExpedition r = FindRecord(p);
            return r?.Status == FrontierStatus.ColumnOut && p.Faction?.loadID == r.factionId
                && r.senderTownId >= 0 && p.originId == r.senderTownId && LostColumn(p, r);
        }

        private static bool LostColumn(WorldParty p, FrontierExpedition r)
        {
            if (!p.Faction.defeated)
            {
                if (r.deadlineTicks < 0)
                {
                    if (Territory.LayerOf(p.destinationTile) != Find.WorldGrid.Surface || Territory.LayerOf(p.Tile) != Find.WorldGrid.Surface) return false;
                    r.deadlineTicks = Deadline(p);
                }
                if (Find.TickManager.TicksGame < r.deadlineTicks) return false;
            }
            RemoveRecord(r);
            if (Testing.FrontierYears.Current is { } year) year.lostColumns++;
            var def = LWChronicleDefOf.LW_ExpeditionLost;
            LivingWorldComponent.Instance.chronicle.RecordIfAvailable(def,
                def.text.Formatted(p.Faction.Name.Named("FACTION"), (p.originName ?? "?").Named("ORIGIN")).Resolve(),
                p.Faction, tile: p.Tile);
            return true;
        }

        internal static bool ReportCurrent(int reported, int now) =>
            reported >= 0 && reported <= now && now - reported < GenDate.TicksPerYear;

        private static void TryLaunchColumn(LivingWorldComponent comp, FrontierExpedition r)
        {
            // A good report whose site did not survive the save is incomplete: end it without charging or launching.
            if (!r.site.Valid || !ReportCurrent(r.reportTicks, Find.TickManager.TicksGame))
            {
                comp.lw_frontierExpeditions.Remove(r);
                return;
            }
            Faction f = comp.FactionById(r.factionId);
            FactionState fs = f == null ? null : comp.StateFor(f);
            if (f == null || f.defeated || fs == null || Tributaries.IsClient(f) || fs.settlements.Count == 0)
            {
                comp.lw_frontierExpeditions.Remove(r);
                return;
            }
            if (!HasRoom(comp, fs) || PartyBudget.CountOf(LWPartyDefOf.LW_Settlers, f) > 0 || CountLive() >= MaxParties) return;
            // Timing note: a scout still out — including one Returning home with its report — counts as the
            // faction's live settler party, so a good report waits for the scout to reach home before the column
            // launches. That is the one-party rule, not a stall.
            Settlement town = LivingWorldComponent.WorldObjectById(r.senderTownId) as Settlement;
            CompSettlementLife life = town?.GetComponent<CompSettlementLife>();
            if (town == null || life == null || Sickness.Shut(life) || !Rebellion.OwnedTown(life, f)
                || !(life.population > life.populationCapacity * 0.45f && life.prosperity > 0.38f && life.famineDays == 0))
            {
                comp.lw_frontierExpeditions.Remove(r); // the sender degraded: the attempt ends
                return;
            }
            if (fs.treasury < 500f || !PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Settlers)) return; // cannot pay or launch yet: retry a later day
            // recheck the reported site before charging or launching: a report can wait days (a returning
            // scout holds the slot, a treasury shortfall), and in that time a town can land on the tile or the
            // colony can reach it. Closed -> the attempt ends, nothing charged.
            if (!SiteStillOpen(f, r.site, town.Tile))
            {
                comp.lw_frontierExpeditions.Remove(r);
                return;
            }
            float people = Mathf.Max(Tuning.T.minPopulation, life.population * 0.12f);
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Settlers, f, town, null, r.site);
            if (!p.Spawned || p.Destroyed) return;
            p.mission = ColumnMission;
            p.population = people;
            p.strength = people;
            life.population -= people;
            fs.treasury -= 500f;
            if (Testing.BalanceCounters.On) Testing.BalanceCounters.Silver("founding", -500f);
            r.partyId = p.ID;
            r.status = (byte)FrontierStatus.ColumnOut;
            r.deadlineTicks = Deadline(p);
            if (Testing.FrontierYears.Current is { } year) year.columns++;
            Note($"column launch faction={f.Name} sender={town.Label} site={r.site.tileId} people={people:0}");
        }

        // ---- the settler worker's frontier missions (the documented off rule) ------------------------------------------

        /// <summary>
        /// The scout reached the pre-chosen site: evaluate it, store the report, turn back. False: the party is not done
        /// (it goes home). With the setting off (or a world that never enabled it) the scout turns back through the
        /// existing settler path and reports nothing; the record ends then and there. A record that does not
        /// belong to this party (faction mismatch) is corrupt and is rejected the same way.
        /// </summary>
        internal static bool OnScoutArrived(WorldParty p)
        {
            FrontierExpedition r = FindRecord(p);
            if (r != null && (r.factionId != p.Faction?.loadID || !SenderMatches(r, p)))
            {
                RemoveRecord(r); // corrupt or mis-addressed: never acts for another faction's or town's scout
                r = null;
            }
            if (!Enabled)
            {
                if (r != null) RemoveRecord(r);
                p.TurnBack();
                return false;
            }
            if (r == null || r.Status != FrontierStatus.ScoutOut || p.phase != PartyPhase.Outbound)
            {
                p.TurnBack();
                return false;
            }
            Faction f = p.Faction;
            if (f == null || f.defeated)
            {
                RemoveRecord(r); // a defeated faction's scout ends its mission without founding
                p.TurnBack();
                return false;
            }
            PlanetTile senderTile = SenderTile(r, p);
            // The scout reports on what it stands on: the recorded site must be the tile it actually reached.
            bool legal = r.site.Valid && p.Tile == r.site && SiteStillOpen(f, r.site, senderTile);
            if (!legal && p.Tile != r.site) RemoveRecord(r); // arrived off-site: the mission is unverified, it ends
            else
            {
                r.status = (byte)(legal ? FrontierStatus.ReportedGood : FrontierStatus.ReportedBad);
                if (legal)
                {
                    r.reportTicks = Find.TickManager.TicksGame;
                    Note($"report good faction={f.Name} site={r.site.tileId}");
                }
            }
            p.TurnBack();
            return false;
        }

        /// <summary>
        /// A column reached its destination: may it found under the ordinary mechanics? Only on its own verified record:
        /// the setting off ends the record now and turns the column back through the existing settler path
        /// (no founding, no settlement); a corrupt, missing or changed record likewise turns it back. True: the column
        /// stands on its own recorded site and settles.
        /// </summary>
        internal static bool OnColumnArrival(WorldParty p)
        {
            FrontierExpedition r = FindRecord(p);
            if (r != null && (r.factionId != p.Faction?.loadID || !SenderMatches(r, p)))
            {
                RemoveRecord(r); // corrupt or mis-addressed: never acts for another faction's or town's column
                r = null;
            }
            if (!Enabled)
            {
                if (r != null) RemoveRecord(r);
                p.TurnBack();
                return false;
            }
            if (r == null || p.Faction == null || p.Faction.defeated || p.phase != PartyPhase.Outbound
                || r.status != (byte)FrontierStatus.ColumnOut || !r.site.Valid || p.Tile != r.site)
            {
                p.TurnBack();
                return false;
            }
            var comp = LivingWorldComponent.Instance;
            if (Tributaries.IsClient(p.Faction) || !HasRoom(comp, comp.ExistingStateFor(p.Faction))
                || !SiteStillOpen(p.Faction, p.Tile, p.OwnedOrigin.Tile))
            {
                Expansion.StatSettleRejected++;
                RemoveRecord(r);
                p.TurnBack();
                return false;
            }
            return true;
        }

        // A capture or split may have changed ownership since the daily faction index was built.
        private static bool HasRoom(LivingWorldComponent comp, FactionState fs)
        {
            if (fs == null) return false;
            float cap = Expansion.Cap(comp, fs);
            int owned = 0;
            foreach (Settlement town in Find.WorldObjects.Settlements)
                if (town.Faction == fs.faction && CompSettlementLife.IsSimulatable(town) && ++owned >= cap) return false;
            return owned > 0;
        }

        /// <summary>
        /// the record's sender must be the party's real, owned origin town — a missing sender (-1) never
        /// matches a missing origin (-1): both must exist and be the same town. A mismatched row is discarded
        /// before the turn back, so it can never report for, charge or settle another town.
        /// </summary>
        private static bool SenderMatches(FrontierExpedition r, WorldParty p)
        {
            Settlement origin = p.OwnedOrigin;
            return r.senderTownId >= 0 && origin != null && r.senderTownId == origin.ID;
        }

        /// <summary>A column settled: its expedition is over.</summary>
        internal static void OnColumnSettled(WorldParty p)
        {
            FrontierExpedition r = FindRecord(p);
            if (r != null) LivingWorldComponent.Instance?.lw_frontierExpeditions.Remove(r);
            Note($"column settled faction={p.Faction?.Name} site={p.Tile.tileId}");
        }

        /// <summary>A frontier party reached its home town: settle the expedition record. A good report survives
        /// for the column only while the feature is enabled; an off world drops every row now.</summary>
        internal static void OnPartyHome(WorldParty p)
        {
            FrontierExpedition r = FindRecord(p);
            if (r == null) return;
            if (!Enabled || r.Status != FrontierStatus.ReportedGood) RemoveRecord(r);
        }

        private static void RemoveRecord(FrontierExpedition r)
        {
            LivingWorldComponent.Instance?.lw_frontierExpeditions?.Remove(r);
        }

        /// <summary>
        /// The documented off rule: with the setting off — or a world that never enabled it, or a save being
        /// prepared for removing the mod — outstanding frontier parties turn back through the existing settler paths
        /// (no founding, no report; their people come home by the ordinary ArrivedHome refund) and every record ends
        /// now. The list is released while off, so the save keeps no key and re-enabling never revives anything.
        /// While on, this does nothing: a party in flight finishes its mission normally.
        /// </summary>
        internal static void ResolveOutstanding(LivingWorldComponent comp)
        {
            if (comp == null || (Enabled && !comp.preparedForRemoval)) return;
            ResolveCore(comp);
        }

        /// <summary>
        /// the live settings-transition hook (the mod-settings dialog). The OFF transition resolves
        /// outstanding expeditions right now, so an immediate save carries no key and re-enabling before any
        /// daily step cannot revive a pre-OFF report; the cleanup never depends on the economy switch. While
        /// ON the rows are live and nothing resolves.
        /// </summary>
        internal static void Notify_SettingChanged(LivingWorldComponent comp)
        {
            // the OFF transition resolves now — an immediate save carries no key, re-enabling before any
            // daily step cannot revive a pre-OFF report, and the cleanup never waits for the economy switch.
            if (comp.frontierEnabled) return; // ON: the rows are live, nothing to resolve
            ResolveOutstanding(comp);
        }

        /// <summary>
        /// Removal preparation: the frontier obligations end here, before the generic party sweep.
        /// The sweep destroys every party right after, so ArrivedHome never refunds them: every prepaid frontier
        /// party — outbound or already turned back (a returning scout, a rejected or OFF-recalled column) — is
        /// credited to its origin now, and the credit consumes the party's population, so an interrupted
        /// preparation whose survivors reach home later can never refund a second time. The record list is
        /// released whatever the setting, so a prepared save keeps no key.
        /// </summary>
        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp == null) return;
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (p.kind == LWPartyDefOf.LW_Settlers && (p.mission == ScoutMission || p.mission == ColumnMission)
                    && !p.Destroyed && p.OwnedOrigin?.GetComponent<CompSettlementLife>() is { } life && life.initialized)
                {
                    life.population += p.population;
                    p.population = 0f; // consumed — ArrivedHome of a survivor then refunds zero, never twice
                }
            ResolveCore(comp);
            comp.lw_frontierExpeditions = null; // no key in a prepared save, whatever the setting
        }

        private static void ResolveCore(LivingWorldComponent comp)
        {
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (p.kind == LWPartyDefOf.LW_Settlers && (p.mission == ScoutMission || p.mission == ColumnMission) && p.phase == PartyPhase.Outbound)
                    p.TurnBack();
            if (comp.lw_frontierExpeditions != null)
            {
                comp.lw_frontierExpeditions.Clear();
                if (!Enabled) comp.lw_frontierExpeditions = null; // absent = inert both ways
            }
        }

        private static PlanetTile SenderTile(FrontierExpedition r, WorldParty p)
        {
            Settlement town = LivingWorldComponent.WorldObjectById(r.senderTownId) as Settlement;
            return town != null ? town.Tile : p.Tile;
        }

        /// <summary>The decision checks of the site search, at report time (the scout evaluates what it was sent to see).</summary>
        private static bool SiteStillOpen(Faction f, PlanetTile t, PlanetTile sender)
        {
            PlanetLayer surface = Find.WorldGrid?.Surface;
            if (surface?.IsRootSurface != true || Territory.LayerOf(sender) != surface || Territory.LayerOf(t) != surface) return Bad("layer");
            float distance = Find.WorldGrid.ApproxDistanceInTiles(sender, t);
            if (distance < MinTiles || distance > MaxTiles) return Bad("distance");
            if (!Territory.CanFound(f, t)) return Bad("canFound");
            DestroyedSettlement ruin = Find.WorldObjects.DestroyedSettlementAt(t);
            if (ruin != null && !ruin.HasMap)
            {
                if (RuinExpeditions.Reserved(ruin) || Expansion.OccupiedByOther(t, ruin)) return Bad("ruinOccupied");
                if (Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)) return Bad("ruinAdjacent");
                if (!Find.WorldReachability.CanReach(sender, t)) return Bad("ruinReach");
                return true;
            }
            if (AnyNonPartyObjectAt(t)) return Bad("objectAt");
            if (Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)) return Bad("adjacent");
            if (!TileValidForFounding(t)) return Bad("validTile");
            return true;
        }

        /// <summary>
        /// The vanilla founding validity (TileFinder.IsValidTileForNewSettlement) minus the parties themselves: a
        /// WorldParty standing on the tile does not block founding there — its def cannot have a map, but the party is
        /// only standing on its own destination (the scout reporting on the site, the column about to found it). Any
        /// other object without a map, a map parent or an existing map still closes the tile, as does vanilla's
        /// peace-talks refusal; a camp keeps vanilla's early accept. The static tile checks (biome, hilliness) ran in
        /// the launch search and do not change.
        /// </summary>
        internal static bool TileValidForFounding(PlanetTile t)
        {
            if (Find.WorldObjects.AnyWorldObjectAt<PeaceTalks>(t)) return false;
            if (Find.WorldObjects.AnyWorldObjectAt<Camp>(t)) return true;
            foreach (WorldObject wo in Find.WorldObjects.ObjectsAt(t))
                if (wo is not WorldParty && !wo.def.canHaveMap) return false;
            return !Find.WorldObjects.AnyMapParentAt(t) && Current.Game.FindMap(t) == null;
        }

        /// <summary>Reports which check closed a site (test-visible: the search passed it at launch; report time
        /// and the launch recheck both call it).</summary>
        private static bool Bad(string why)
        {
            if (Testing.AutoTest.Active) Log.Message($"[LivingWorld:frontier] site closed by {why}");
            return false;
        }

        /// <summary>
        /// The search's vacancy check, minus the arriving party itself: a WorldParty standing on the tile does not block
        /// founding (the scout that reports on the site is the one standing on it).
        /// </summary>
        private static bool AnyNonPartyObjectAt(PlanetTile t)
        {
            foreach (WorldObject wo in Find.WorldObjects.ObjectsAt(t))
                if (wo is not WorldParty) return true;
            return false;
        }

        private static FrontierExpedition FindRecord(WorldParty p)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.lw_frontierExpeditions == null || p == null) return null;
            foreach (FrontierExpedition r in comp.lw_frontierExpeditions)
                if (r.partyId == p.ID) return r;
            return null;
        }

        // ---- the site choice -----------------------------------------------------------------------------------

        // Lazy: the search buffers are allocated on the first search, never by a world that never enabled the feature.
        private static List<PlanetTile> floodBuf;
        private static List<PlanetTile> bandBuf;
        private static Dictionary<int, DestroyedSettlement> ruinBuf;
        private static List<int> passing;

        /// <summary>
        /// The search: flood <see cref="FloodSteps"/> steps from the sender, keep the <see cref="MinTiles"/>-<see cref="MaxTiles"/>
        /// band, shortlist the best 64 in the TryFindAutonomousSite shape (vacant, distance, tile id — nearer first), run the decision
        /// checks, then pick among the passers by the deterministic biome score (ruins first, then score, tile id). No RNG.
        /// </summary>
        internal static bool TryFindFrontierSite(FactionState fs, PlanetTile near, out PlanetTile site)
        {
            site = PlanetTile.Invalid;
            var grid = Find.WorldGrid;
            PlanetLayer surface = grid?.Surface;
            if (fs?.faction == null || surface == null || !surface.IsRootSurface || Territory.LayerOf(near) != surface) return false;
            floodBuf ??= new List<PlanetTile>(8192);
            bandBuf ??= new List<PlanetTile>(4096);
            ruinBuf ??= new Dictionary<int, DestroyedSettlement>();
            passing ??= new List<int>(64);
            Territory.PassableWithin(near, FloodSteps, floodBuf);
            bandBuf.Clear();
            foreach (PlanetTile t in floodBuf)
            {
                float d = grid.ApproxDistanceInTiles(near, t);
                if (d >= MinTiles && d <= MaxTiles) bandBuf.Add(t);
            }
            ruinBuf.Clear();
            foreach (DestroyedSettlement ruin in Find.WorldObjects.DestroyedSettlements)
                if (!ruin.HasMap && Territory.LayerOf(ruin.Tile) == surface) ruinBuf[ruin.Tile.tileId] = ruin;
            return ChooseFromBand(fs, near, surface, bandBuf, ruinBuf, out site);
        }

        /// <summary>
        /// The decision checks and the pick over a prepared band (extracted so a test can feed a custom band):
        /// shortlist, the decision checks, then the biome-score pick. No RNG.
        /// </summary>
        internal static bool ChooseFromBand(FactionState fs, PlanetTile near, PlanetLayer surface, List<PlanetTile> band, Dictionary<int, DestroyedSettlement> ruins, out PlanetTile site)
        {
            site = PlanetTile.Invalid;
            passing ??= new List<int>(64);
            List<(bool vacant, float rank, int id)> shortlist = BuildShortlist(near, band, ruins);
            passing.Clear();
            foreach (var (vacant, _, id) in shortlist)
            {
                PlanetTile t = new PlanetTile(id, surface);
                if (!Territory.CanFound(fs.faction, t)) continue;
                if (vacant)
                {
                    if (Find.WorldObjects.AnyWorldObjectAt(t) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)
                        || !TileFinder.IsValidTileForNewSettlement(t)) continue;
                }
                else if (RuinExpeditions.Reserved(ruins[id]) || Expansion.OccupiedByOther(t, ruins[id]) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)
                    || !Find.WorldReachability.CanReach(near, t)) continue;
                passing.Add(id);
            }
            // among the passers the richest similar-ish land wins; ruins first, the tile id breaks ties.
            int best = -1;
            float bestScore = 0f;
            bool bestRuin = false;
            foreach (int id in passing)
            {
                bool ruin = ruins.ContainsKey(id);
                float score = BiomeScore(new PlanetTile(id, surface), near, surface);
                if (best < 0 || BetterCandidate(ruin, score, id, bestRuin, bestScore, best))
                {
                    best = id;
                    bestScore = score;
                    bestRuin = ruin;
                }
            }
            if (best >= 0) site = new PlanetTile(best, surface);
            return best >= 0;
        }

        /// <summary>
        /// The shortlist fill: the band is split into equal distance rings; each ring contributes its best
        /// tiles by the TryFindAutonomousSite key (ruin first, nearer first, tile id last) up to its quota, so the
        /// shortlist spans the whole band instead of collapsing onto the nearest tiles. The leftover capacity goes
        /// to the outermost rings. Deterministic: no RNG, total keys.
        /// </summary>
        internal static List<(bool vacant, float rank, int id)> BuildShortlist(PlanetTile near, List<PlanetTile> band, Dictionary<int, DestroyedSettlement> ruins)
        {
            const int limit = 64;
            const int ringCount = 5; // the 30-80 band in five 10-tile rings
            var grid = Find.WorldGrid;
            var result = new List<(bool, float, int)>(limit);
            int baseQuota = limit / ringCount;
            int extra = limit % ringCount;
            var buckets = new List<(List<(bool, float, int)> items, int quota)>(ringCount);
            for (int i = 0; i < ringCount; i++)
                buckets.Add((new List<(bool, float, int)>(), baseQuota + (i >= ringCount - extra ? 1 : 0)));
            foreach (PlanetTile t in band)
            {
                float rank = grid.ApproxDistanceInTiles(near, t);
                int ring = Mathf.Clamp((int)((rank - MinTiles) / 10f), 0, ringCount - 1);
                var candidate = (!ruins.ContainsKey(t.tileId), rank, t.tileId);
                var bucket = buckets[ring];
                if (bucket.items.Count == bucket.quota)
                {
                    if (candidate.CompareTo(bucket.items[^1]) >= 0) continue;
                    bucket.items.RemoveAt(bucket.quota - 1);
                }
                // The flood visits each surface tile once, so the complete key is unique.
                bucket.items.Insert(~bucket.items.BinarySearch(candidate), candidate);
            }
            foreach ((List<(bool, float, int)> items, _) in buckets)
                result.AddRange(items);
            return result;
        }

        /// <summary>
        /// the pick among the passers (extracted so a test can oppose the rankings): ruins first; then the
        /// richer similar-ish land wins; the tile id breaks an exact-score tie.
        /// </summary>
        internal static bool BetterCandidate(bool ruinA, float scoreA, int idA, bool ruinB, float scoreB, int idB)
        {
            if (ruinA != ruinB) return ruinA;
            if (!Mathf.Approximately(scoreA, scoreB)) return scoreA > scoreB;
            return idA < idB;
        }

        /// <summary>
        /// The deterministic score: how much the candidate is like the sender's land (temperature and rain), times
        /// how rich it is. The richness signal is the biome's settlementSelectionWeight — vanilla's own suitability
        /// weight for new settlements, the proxy for the "growth or fertility" (world tiles carry no
        /// fertility figure; this is the closest deterministic measure the world layer offers).
        /// </summary>
        private static float BiomeScore(PlanetTile t, PlanetTile sender, PlanetLayer surface)
        {
            Tile tile = surface.Tiles[t.tileId];
            Tile send = surface.Tiles[sender.tileId];
            float tempDelta = Mathf.Abs(Renewal.MinimumTemperature(surface, tile) - Renewal.MinimumTemperature(surface, send));
            float rainDelta = Mathf.Abs(tile.rainfall - send.rainfall);
            float richness = tile.PrimaryBiome != null ? tile.PrimaryBiome.settlementSelectionWeight : 0f;
            return richness / (1f + tempDelta + rainDelta);
        }

        /// <summary>The number of live frontier parties (scouts + columns of every faction).</summary>
        internal static int CountLive()
        {
            int n = 0;
            foreach (WorldParty p in WorldParty.All)
                if (p.kind == LWPartyDefOf.LW_Settlers && (p.mission == ScoutMission || p.mission == ColumnMission)) n++;
            return n;
        }

        private static void Note(string line)
        {
            if (Testing.AutoTest.Active) Log.Message($"[LivingWorld:frontier] {line}");
        }
    }
}