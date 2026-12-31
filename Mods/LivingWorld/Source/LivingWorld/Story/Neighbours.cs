using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Friendly towns near a colony with a good name send more merchants and visitors: fame and friendship mean
    /// traffic, and an arrival runs the normal incident from the town that wants to come.</summary>
    public static class Neighbours
    {
        public const float Range = 20f;
        internal const int MinGapTicks = GenDate.TicksPerDay * 6;
        /// <summary>The best town's score is the chance of a day, up to this; the colony's renown multiplies both.</summary>
        private const float DailyCap = 0.15f;
        /// <summary>How often a town that can send merchants sends them instead of visitors.</summary>
        internal const float TraderShare = 0.6f;
        private static readonly System.Collections.Generic.List<(CompSettlementLife s, float score)> candidates = new System.Collections.Generic.List<(CompSettlementLife, float)>();
        private static readonly System.Collections.Generic.Dictionary<int, bool> able = new System.Collections.Generic.Dictionary<int, bool>();
        public static int StatSent;
        /// <summary>Daily checks the Reeve's gate stood down (specs/storyteller-reeve.md section 4); the A/B's proof the comp owns the rate.</summary>
        internal static int StatGated;
        private static bool checking;
        internal enum SendResult { Refused, Sent, ExecutionFailed }

        public static void DailyCheck(LivingWorldComponent comp, bool force = false)
        {
            if (checking) return;
            checking = true;
            try { Check(comp, force); }
            finally { checking = false; }
        }

        private static void Check(LivingWorldComponent comp, bool force)
        {
            // The Reeve owns the commerce rate under its def: exactly one owner per caravan, so the daily check
            // stands down before any of its rolls (specs/storyteller-reeve.md section 4; the gate is a live read, so
            // switching out restores this on the next daily step with no backfill).
            if (Reeve.OwnsCommerce(comp))
            {
                StatGated++;
                return;
            }
            int now = Find.TickManager.TicksGame;
            if (now - comp.lastNeighbourVisitTick < MinGapTicks) return;
            Map home = Neighbourhood.Home;
            if (home == null || !LivingWorldMod.Settings.worldParties) return;
            // Not on the heels of the storyteller's own visitors or traders: the two never arrive the same week.
            if (!force && (RecentVanilla(home, IncidentDefOf.VisitorGroup, now) || RecentVanilla(home, IncidentDefOf.TraderCaravanArrival, now))) return;
            candidates.Clear();
            able.Clear();
            float bestScore = 0f, range = Neighbourhood.Radius(home.Tile, Range);
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                Faction f = s.Settlement.Faction;
                if (!Eligible(s, home, range, able)) continue;
                // Daily chance: goodwill (neutral towns come now and then, friends often), the colony's name there, the town's
                // trade and how close it is. The expression lives in Reeve.TownScore, shared with the Reeve comp's
                // connectedness so the two can never drift (specs/storyteller-reeve.md section 3).
                float score = Reeve.TownScore(s, comp.StateFor(f), home, range, now);
                candidates.Add((s, score));
                bestScore = Mathf.Max(bestScore, score);
            }
            if (Testing.ReeveCensus.Enabled) Testing.ReeveCensus.Reached(candidates.Count);
            // About one extra arrival every eight weeks from a neutral neighbour, every three to four weeks from friends,
            // every week and a half or two where the colony is famous (the 6-day gap included); a renowned colony draws them more often.
            float renown = Legends.RenownFactor(comp);
            if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "life")
            {
                int inRange = 0, hostile = 0, cold = 0, cannot = 0;
                foreach (CompSettlementLife s in comp.activeSettlements)
                {
                    if (Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile) > range) continue;
                    inRange++;
                    Faction f = s.Settlement.Faction;
                    if (f.HostileTo(Faction.OfPlayer) || f.def.permanentEnemy) hostile++;
                    else if (f.PlayerGoodwill < 0) cold++;
                    else if (able.TryGetValue(f.loadID, out bool can) ? !can : !CanSendAnyone(f, home)) cannot++;
                }
                LWLog.Message($"[neighbours] {candidates.Count} towns can come (range {range:F0}; in range {inRange}: hostile {hostile}, goodwill<0 {cold}, cannot send {cannot}), best daily chance {DailyChance(bestScore, renown):P1}");
            }
            if (candidates.Count == 0 || (!force && !Rand.Chance(DailyChance(bestScore, renown)))) return;
            // Any of the friendly towns may come (the best-disposed most often), so the colony gets to know several.
            CompSettlementLife best = candidates.RandomElementByWeight(c => c.score).s;
            Faction fac = best.Settlement.Faction;
            int gapBefore = comp.lastNeighbourVisitTick;
            // Merchants when they can come (some need a trade permit), visitors otherwise.
            bool trade = CanSendTraders(fac, home) && Rand.Chance(TraderShare);
            var result = SendFrom(comp, best, home, trade, force, now, gapBefore);
            if (Testing.AutoTest.Active) LWLog.Message($"[neighbours] {best.Settlement.Label} ({fac.Name}) dispatch: {result}");
        }

        // ---- What the daily check comes to, for The Reeve, which sends as much in its place -------------------------

        internal static float DailyChance(float bestScore, float renown) => Mathf.Min(bestScore * renown, DailyCap * renown);

        /// <summary>The renown factor of the daily chance; 0 while nobody is sent at all (parties on the world map are off).</summary>
        internal static float Renown(LivingWorldComponent comp) => LivingWorldMod.Settings.worldParties ? Legends.RenownFactor(comp) : 0f;

        /// <summary>
        /// The visits the daily check sends in a year on average, computed and not rolled: after a visit the next chance is on the sixth day, so one comes
        /// every 5 + 1/chance days. <paramref name="open"/> is the share of days it may roll at all: it also waits three days after the storyteller's own
        /// groups (<see cref="RecentVanilla"/>), and 1 leaves that out.
        /// </summary>
        internal static float VisitsPerYear(float bestScore, float renown, float open = 1f)
        {
            float chance = DailyChance(bestScore, renown) * open;
            return chance <= 0f ? 0f : GenDate.DaysPerYear / (MinGapTicks / GenDate.TicksPerDay - 1 + 1f / chance);
        }

        /// <summary>Those visits as merchants and as visitors: a town comes as often as its score weighs, and only some factions have merchants to send.</summary>
        internal static (float Traders, float Visitors) PerYear(Reeve.Ties ties, float open = 1f)
        {
            float visits = VisitsPerYear(ties.bestScore, ties.renown, open);
            float traders = ties.scoreSum > 0f ? visits * TraderShare * ties.tradeScore / ties.scoreSum : 0f;
            return (traders, visits - traders);
        }

        internal static SendResult SendFrom(LivingWorldComponent comp, CompSettlementLife from, Map home, bool trade, bool force,
            int now, int gapBefore)
        {
            Settlement town = from.Settlement;
            Faction fac = town.Faction;
            var result = SendResult.Refused;
            if (trade)
            {
                comp.lastNeighbourVisitTick = now;
                result = Send(IncidentDefOf.TraderCaravanArrival, Bridge.PreferredTradeSource, fac, town.ID, home);
            }
            if (result == SendResult.Refused)
            {
                bool canVisit = Bridge.CanSendVisitors(fac);
                if (canVisit && !force && Invitations.TryGetSlot(from, home, now, out Invitation inv, out Map childHome))
                {
                    var invitation = SendInvitation(inv, from, home, childHome, now, gapBefore, trade ? now : null);
                    if (invitation == InviteSend.Committed) return SendResult.Sent; // CommitDeparture counted it.
                    if (invitation == InviteSend.Unbound) return SendResult.ExecutionFailed;
                }
                if (canVisit || !trade) comp.lastNeighbourVisitTick = now;
                if (canVisit) result = Send(IncidentDefOf.VisitorGroup, Bridge.PreferredVisitSource, fac, town.ID, home);
            }
            if (result == SendResult.Sent) StatSent++;
            return result;
        }

        /// <summary>This town may send visitors or merchants: no enemy faction, goodwill not negative, anyone sendable (cached in
        /// <paramref name="able"/> when given) and within <paramref name="range"/>; the daily check's tests, in order, no RNG.</summary>
        internal static bool Eligible(CompSettlementLife s, Map home, float range, System.Collections.Generic.Dictionary<int, bool> able = null) =>
            Eligible(s, home.Tile, home, range, able);

        /// <summary>The same for a colony at <paramref name="at"/>, a tile that need not have a map: <paramref name="home"/> only answers who can be sent.</summary>
        internal static bool Eligible(CompSettlementLife s, PlanetTile at, Map home, float range, System.Collections.Generic.Dictionary<int, bool> able)
        {
            Faction f = s.Settlement.Faction;
            if (f.HostileTo(Faction.OfPlayer) || f.def.permanentEnemy || f.PlayerGoodwill < 0 || Sickness.Shut(s)) return false;
            bool can;
            if (able == null) can = CanSendAnyone(f, home);
            else if (!able.TryGetValue(f.loadID, out can)) able[f.loadID] = can = CanSendAnyone(f, home);
            if (!can) return false;
            return Find.WorldGrid.ApproxDistanceInTiles(at, s.Settlement.Tile) <= range;
        }

        /// <summary><see cref="Eligible(CompSettlementLife, Map, float, System.Collections.Generic.Dictionary{int, bool})"/> with the daily
        /// check's range for the UI; read without refreshing <see cref="Neighbourhood"/>'s cache (simulation-only).</summary>
        internal static bool Eligible(CompSettlementLife s, Map home) => Eligible(s, home, Neighbourhood.RadiusNoStore(home.Tile, Range));

        /// <summary>The faction has a trader caravan it may send here (vanilla's own check: trader kinds, permits, ideology).</summary>
        public static bool CanSendTraders(Faction f, Map home)
        {
            var def = IncidentDefOf.TraderCaravanArrival;
            if (f.def.caravanTraderKinds.NullOrEmpty() || IncidentWorkers.Read(def) is not IncidentWorker_TraderCaravanArrival worker) return false;
            try { return worker.FactionCanBeGroupSource(f, new IncidentParms { target = home, faction = f }); }
            catch (System.Exception e)
            {
                IncidentWorkers.Warn(def, $"trader source check failed: {e.GetBaseException().Message}");
                return false;
            }
        }

        public static bool CanSendAnyone(Faction f, Map home) => CanSendTraders(f, home)
            || (Bridge.CanSendVisitors(f) && IncidentWorkers.Read(IncidentDefOf.VisitorGroup) != null);

        internal static SendResult Send(IncidentDef def, System.Collections.Generic.Dictionary<int, int> preferred, Faction fac, int townId, Map home,
            bool notifyStoryteller = true)
        {
            var worker = IncidentWorkers.Read(def);
            if (worker == null || def.category == null) return SendResult.Refused;
            var result = SendResult.Refused;
            try
            {
                var parms = StorytellerUtility.DefaultParmsNow(def.category, home);
                parms.faction = fac;
                result = Bridge.WithPreferred(preferred, def, parms, fac, townId, () =>
                {
                    if (!worker.CanFireNow(parms)) return SendResult.Refused;
                    // A worker may publish a group before throwing. Only an explicit refusal permits fallback.
                    result = SendResult.ExecutionFailed;
                    return worker.TryExecute(parms) ? SendResult.Sent : SendResult.Refused;
                });
                if (notifyStoryteller && result == SendResult.Sent) home.StoryState.Notify_IncidentFired(new FiringIncident(def, null, parms));
            }
            catch (System.Exception e)
            {
                IncidentWorkers.Warn(def, $"neighbour dispatch failed: {e.GetBaseException().Message}");
            }
            return result;
        }

        internal static InviteSend SendInvitation(Invitation inv, CompSettlementLife from, Map ordinaryHome, Map childHome,
            int now, int gapBefore, int? traderStamp)
        {
            if (inv == null || from == null || childHome == null || now != Invitations.Now) return InviteSend.Declined;
            IncidentDef def = IncidentDefOf.VisitorGroup;
            IncidentWorker worker = Invitations.ReadWorker(def);
            if (worker == null) return InviteSend.Declined;
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(def.category, childHome);
            parms.faction = from.Settlement.Faction;
            InviteLaunch launch = Bridge.NewInviteLaunch(inv, def, worker, parms, from, ordinaryHome, childHome, gapBefore, traderStamp);
            return Bridge.ExecuteInvitation(launch, request =>
            {
                if (!request.storytellerAttempted)
                {
                    request.storytellerAttempted = true;
                    Invitations.Present(() => request.home.StoryState.Notify_IncidentFired(new FiringIncident(request.def, null, request.parms)));
                }
                if (!request.comingAttempted)
                {
                    request.comingAttempted = true;
                    Invitations.Present(() => Invitations.Coming(request));
                }
            });
        }

        internal static bool RecentVanilla(Map home, IncidentDef def, int now) =>
            def != null && home.StoryState.lastFireTicks.TryGetValue(def, out int t) && now - t < GenDate.TicksPerDay * 3;
    }
}
