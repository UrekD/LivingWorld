using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Friendly towns near a colony with a good name send more merchants and visitors: fame and friendship mean
    /// traffic. The arrival runs the normal incident (so it travels as a world party) from the town that wants to come.
    /// </summary>
    public static class Neighbours
    {
        public const float Range = 20f;
        internal const int MinGapTicks = GenDate.TicksPerDay * 6;
        private static readonly System.Collections.Generic.List<(CompSettlementLife s, float score)> candidates = new System.Collections.Generic.List<(CompSettlementLife, float)>();
        private static readonly System.Collections.Generic.Dictionary<int, bool> able = new System.Collections.Generic.Dictionary<int, bool>();
        public static int StatSent;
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
                float d = Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile);
                // Daily chance: goodwill (neutral towns come now and then, friends often), the colony's name there, the town's
                // trade and how close it is.
                float score = 0.12f * ((f.PlayerGoodwill + 50f) / 125f) * (0.5f + Mathf.Max(0f, s.fame)) * s.Tier.tradeFactor * Mathf.Clamp01(1.3f - d / range) * (s.FairOn ? 2f : 1f)
                              * (comp.StateFor(f)?.tradePactUntil > now ? 1.5f : 1f) // a trade pact brings their merchants more often
                              * Roads.NeighbourFactor(home, s.Settlement); // so does a road joining the town to the colony
                candidates.Add((s, score));
                bestScore = Mathf.Max(bestScore, score);
            }
            // About one extra arrival every eight weeks from a neutral neighbour, every three to four weeks from friends,
            // every week and a half or two where the colony is famous (the 6-day gap included);
            // a colony renowned across the world draws them more often.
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
                LWLog.Message($"[neighbours] {candidates.Count} towns can come (range {range:F0}; in range {inRange}: hostile {hostile}, goodwill<0 {cold}, cannot send {cannot}), best daily chance {Mathf.Min(bestScore * renown, 0.15f * renown):P1}");
            }
            if (candidates.Count == 0 || (!force && !Rand.Chance(Mathf.Min(bestScore * renown, 0.15f * renown)))) return;
            // Any of the friendly towns may come (the best-disposed most often), so the colony gets to know several.
            CompSettlementLife best = candidates.RandomElementByWeight(c => c.score).s;
            Faction fac = best.Settlement.Faction;
            int gapBefore = comp.lastNeighbourVisitTick;
            // Merchants when they can come (some need a trade permit), visitors otherwise.
            bool trade = CanSendTraders(fac, home) && Rand.Chance(0.6f);
            var result = SendFrom(comp, best, home, trade, force, now, gapBefore);
            if (Testing.AutoTest.Active) LWLog.Message($"[neighbours] {best.Settlement.Label} ({fac.Name}) dispatch: {result}");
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

        /// <summary>
        /// This town may send visitors or merchants to the colony: its faction is no enemy, its goodwill is not negative, it can send anyone (answers cached in <paramref name="able"/> by faction
        /// when given) and it lies within <paramref name="range"/>. The daily check's own tests, in its order. Live only, no random numbers.
        /// </summary>
        internal static bool Eligible(CompSettlementLife s, Map home, float range, System.Collections.Generic.Dictionary<int, bool> able = null)
        {
            Faction f = s.Settlement.Faction;
            if (f.HostileTo(Faction.OfPlayer) || f.def.permanentEnemy || f.PlayerGoodwill < 0) return false;
            bool can;
            if (able == null) can = CanSendAnyone(f, home);
            else if (!able.TryGetValue(f.loadID, out can)) able[f.loadID] = can = CanSendAnyone(f, home);
            if (!can) return false;
            return Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile) <= range;
        }

        /// <summary>
        /// <see cref="Eligible(CompSettlementLife, Map, float, System.Collections.Generic.Dictionary{int, bool})"/> with the daily check's range for this colony, for the UI: the
        /// range is read without refreshing <see cref="Neighbourhood"/>'s cache, which only the simulation may write.
        /// </summary>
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
