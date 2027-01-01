using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>How many visits one pair of factions has had this quarter (arrivals that counted, Chronicle entry written): saved on the component, pruned after two quarters.</summary>
    public class NpcVisitPair : IExposable
    {
        /// <summary>Unordered faction pair (<see cref="Roads.PairKey"/> of the two loadIDs).</summary>
        public long key;
        public int quarter;
        public int arrivals;
        public bool chronicled;

        public void ExposeData()
        {
            Scribe_Values.Look(ref key, "key");
            Scribe_Values.Look(ref quarter, "quarter");
            Scribe_Values.Look(ref arrivals, "arrivals");
            Scribe_Values.Look(ref chronicled, "chronicled");
        }
    }

    /// <summary>
    /// Travellers and pilgrims between friendly towns: small <c>LW_Visitors</c> parties flagged <see cref="WorldParty.lw_npcVisit"/> that walk to a
    /// town of a friendly faction, nudge the goodwill between the two factions a little, carry a little faith, and walk home. Live only: nothing here runs in history.
    /// </summary>
    public static class NpcVisits
    {
        public const float People = 10f;

        /// <summary>The goodwill ceiling is never above this, whatever the tuning says: visits step goodwill by one at most and must never be what makes an alliance.</summary>
        internal const int MaxCeiling = 70;

        public static int StatRejectedNear, StatRejectedFriend, StatRejectedFull, StatRejectedReach, StatRolls, StatNoDestination, StatLaunched, StatArrived, StatLost, StatCounted, StatChronicled, StatChronicleCapped, StatPilgrimFaults;
        public static float StatGoodwillAsked;

        public static void ResetStatics()
        {
            StatRejectedNear = StatRejectedFriend = StatRejectedFull = StatRejectedReach = 0;
            StatRolls = StatNoDestination = StatLaunched = StatArrived = StatLost = 0;
            StatCounted = StatChronicled = StatChronicleCapped = StatPilgrimFaults = 0;
            StatGoodwillAsked = 0f;
            NextStop.ResetStatics();
        }

        /// <summary>Test seam: runs inside the arrival's guarded part, before the faith entry (an injected fault).</summary>
        internal static System.Action<WorldParty> Fault;

        private static readonly List<CompSettlementLife> near = new List<CompSettlementLife>();
        private static readonly List<CompSettlementLife> candidates = new List<CompSettlementLife>();
        private static readonly List<CompSettlementLife> origins = new List<CompSettlementLife>();
        private static readonly List<float> weights = new List<float>();
        private static readonly Dictionary<Faction, int> live = new Dictionary<Faction, int>();

        public static bool Is(WorldParty p) => p != null && p.lw_npcVisit;

        public static int LiveCount()
        {
            int n = 0;
            foreach (WorldParty p in WorldParty.All)
                if (Is(p)) n++;
            return n;
        }

        internal static int Quarter => SimClock.Now / GenDate.TicksPerQuadrum;

        /// <summary>The gates every launch passes first, state only, no random draw (a gate that fails leaves the random sequence as it was).</summary>
        internal static bool GatesOpen()
        {
            LivingWorldSettings s = LivingWorldMod.Settings;
            return !SimClock.InHistory && s.simulateEconomy && s.npcVisitors && PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_Visitors);
        }

        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (!GatesOpen()) return;
            Prune(comp);
            LivingWorldTuningDef t = Tuning.T;
            float traffic = PartyBudget.TrafficFactor();
            float chance = VisitChance(pace, traffic);
            int cap = FactionCap(t.npcVisitorFactionCap, traffic);
            live.Clear();
            foreach (WorldParty p in WorldParty.All)
                if (Is(p) && p.Faction != null) live[p.Faction] = live.TryGetValue(p.Faction, out int n) ? n + 1 : 1;
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || f.IsPlayer || f.def.permanentEnemy || fs.settlements.Count == 0 || Tributaries.IsClient(f)) continue;
                if ((live.TryGetValue(f, out int count) ? count : 0) >= cap) continue;
                if (!PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_Visitors)) return; // the map filled while launching: still no draw
                if (!Rand.Chance(chance)) continue;
                StatRolls++;
                if (!TryPickDeparture(comp, fs, out CompSettlementLife origin, out CompSettlementLife dest))
                {
                    StatNoDestination++;
                    continue;
                }
                Launch(origin, dest);
            }
        }

        /// <summary>
        /// The chance a faction rolls each day to send travellers (the roll DailyStep makes): the tuned chance at Normal, and the level as that many tries (1 - (1 - p)^factor), so it
        /// rises with the level but never reaches 1 (a chance of 1 or more would make Busy and Bustling the same, and no tuning could move them). Exactly the tuned chance at factor 1.
        /// </summary>
        internal static float VisitChance(float pace, float traffic)
        {
            float p = Mathf.Clamp(Tuning.T.npcVisitorChance * pace, 0f, 0.99f);
            return traffic == 1f ? p : 1f - Mathf.Pow(1f - p, traffic);
        }

        /// <summary>
        /// Most live visits one faction may have: the tuning's cap is for Normal, and the level scales it (Busy twice, Bustling three times; Quiet keeps one), so the levels
        /// differ for visits even where the daily roll is already near certain. A cap of 0 stays 0.
        /// </summary>
        internal static int FactionCap(int cap, float factor) => cap <= 0 ? 0 : System.Math.Max(1, (int)System.Math.Round(cap * factor, System.MidpointRounding.AwayFromZero));

        /// <summary>
        /// A town of the faction that has a friendly town in reach, from a few random tries (towns are often a long way from any other: one random town would mostly find none).
        /// </summary>
        private static bool TryPickDeparture(LivingWorldComponent comp, FactionState fs, out CompSettlementLife origin, out CompSettlementLife dest)
        {
            origins.Clear();
            foreach (CompSettlementLife s in fs.settlements)
                if (s.Active && !Sickness.Shut(s)) origins.Add(s);
            for (int i = 0; i < Tuning.T.npcVisitorOriginTries && origins.Count > 0; i++)
            {
                int at = Rand.Range(0, origins.Count);
                origin = origins[at];
                origins[at] = origins[origins.Count - 1];
                origins.RemoveAt(origins.Count - 1);
                if (TryPickDestination(comp, origin, out dest)) return true;
            }
            origin = dest = null;
            return false;
        }

        /// <summary>Whether a visit may go from one faction's town to another's: not hostile or at war, and friendly enough (or the same faction).</summary>
        internal static bool Friendly(LivingWorldComponent comp, Faction f, Faction other) =>
            other != null && !other.defeated && !Roads.Hostile(comp, f, other) && (f == other || f.GoodwillWith(other) >= Tuning.T.npcVisitorMinGoodwill);

        /// <summary>Pairs that already had their visits this quarter are not chosen again: the trip could not change anything.</summary>
        internal static bool PairFull(LivingWorldComponent comp, Faction a, Faction b)
        {
            if (a == b) return false;
            NpcVisitPair pr = PairRecord(comp, Roads.PairKey(a.loadID, b.loadID));
            return pr != null && pr.quarter == Quarter && pr.arrivals >= Tuning.T.npcVisitorPairCap;
        }

        private static bool TryPickDestination(LivingWorldComponent comp, CompSettlementLife origin, out CompSettlementLife dest)
        {
            Faction f = origin.Settlement.Faction;
            PlanetTile tile = origin.Settlement.Tile;
            RoadState st = Roads.Active ? Roads.State : null;
            Ideo mine = null;
            bool faiths = Dlc.Faiths && Faiths.Dominant(origin, out mine, out _);
            return PickDestination(comp, tile,
                to =>
                {
                    if (to == null || to == origin || !to.Active || Sickness.Shut(to))
                    {
                        StatRejectedNear++;
                        return false;
                    }
                    Faction tf = to.Settlement.Faction;
                    if (!Friendly(comp, f, tf))
                    {
                        StatRejectedFriend++;
                        return false;
                    }
                    if (PairFull(comp, f, tf))
                    {
                        StatRejectedFull++;
                        return false;
                    }
                    if (!Find.WorldReachability.CanReach(tile, to.Settlement.Tile))
                    {
                        StatRejectedReach++;
                        return false;
                    }
                    return true;
                },
                to =>
                {
                    float d = Find.WorldGrid.ApproxDistanceInTiles(tile, to.Settlement.Tile);
                    float w = 1f / (d + 4f);
                    RoadRoute r = st?.RouteFor(Roads.PairKey(origin.Settlement.ID, to.Settlement.ID));
                    if (r != null && r.state == RouteState.Finished && !r.decaying) w *= 2f;
                    // A town of another faith is where a faith can spread: pilgrims lean that way.
                    if (faiths && Faiths.Dominant(to, out Ideo theirs, out _) && theirs != mine) w *= 1.5f;
                    return w;
                }, out dest);
        }

        /// <summary>The one weighted picker shared by ordinary visits and an extra stop. The caller supplies eligibility and weight; this method owns the single random draw.</summary>
        internal static bool PickDestination(LivingWorldComponent comp, PlanetTile tile, System.Func<CompSettlementLife, bool> keep,
            System.Func<CompSettlementLife, float> weight, out CompSettlementLife dest)
        {
            dest = null;
            comp.spatial.Near(tile, Tuning.T.npcVisitorRange, near);
            candidates.Clear();
            weights.Clear();
            float total = 0f;
            foreach (CompSettlementLife to in near)
            {
                if (!keep(to)) continue;
                float w = weight(to);
                candidates.Add(to);
                weights.Add(w);
                total += w;
            }
            if (candidates.Count == 0) return false;
            float pick = Rand.Value * total;
            for (int i = 0; i < candidates.Count; i++)
            {
                pick -= weights[i];
                if (pick <= 0f || i == candidates.Count - 1)
                {
                    dest = candidates[i];
                    return true;
                }
            }
            return false;
        }

        /// <summary>Sends travellers from one town to another (the caller has checked the gates). Returns null when the party could not be made.</summary>
        internal static WorldParty Launch(CompSettlementLife origin, CompSettlementLife dest)
        {
            if (Sickness.Shut(origin) || Sickness.Shut(dest)) return null;
            if (!PartyBudget.CanMake(LWPartyDefOf.LW_Visitors)) return null;
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Visitors, origin.Settlement.Faction, origin.Settlement, dest.Settlement, null, q =>
            {
                q.lw_npcVisit = true;
                q.strength = People;
            });
            StatLaunched++;
            return p;
        }

        /// <summary>The party reached the town: it may walk on to one more town, then it always turns home, whatever the effects did.</summary>
        internal static bool Arrived(WorldParty p)
        {
            if (Sickness.Shut((p.Destination as Settlement)?.GetComponent<CompSettlementLife>())) { Lost(p); return false; }
            StatArrived++;
            Settlement at = p.Destination as Settlement;
            try { Effects(p); }
            catch (System.Exception e)
            {
                StatPilgrimFaults++;
                LWLog.Warning($"traveller arrival effects failed: {e.GetBaseException().Message}");
            }
            if (!NextStop.NpcVisit(p) || p.OwnedOrigin == null || !Rand.Chance(NextStop.Chance)
                || !NextStop.TryGo(p, at?.GetComponent<CompSettlementLife>())) p.TurnBack();
            return false;
        }

        /// <summary>The town they were going to is gone or cannot be reached: they go home.</summary>
        internal static void Lost(WorldParty p)
        {
            StatLost++;
            p.TurnBack();
        }

        private static void Effects(WorldParty p)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || LivingWorldMod.Settings is not { npcVisitors: true, worldParties: true, simulateEconomy: true }
                || p.OwnedOrigin == null || p.Destination is not Settlement ts || !ts.Spawned) return;
            Faction a = p.Faction, b = ts.Faction;
            CompSettlementLife to = ts.GetComponent<CompSettlementLife>();
            if (a == null || b == null || to == null || !to.Active || !Friendly(comp, a, b)) return;
            LivingWorldTuningDef t = Tuning.T;
            bool same = a == b;
            NpcVisitPair pr = same ? null : Pair(comp, Roads.PairKey(a.loadID, b.loadID));
            if (pr != null)
            {
                if (pr.arrivals >= t.npcVisitorPairCap) return;
                pr.arrivals++;
            }
            PlagueTravel.Reach(p, to);
            StatCounted++;
            Fault?.Invoke(p);
            // Invariant: a +1 step from below the ceiling cannot cross vanilla's alliance threshold (75), which Diplomacy.PairDay would announce; the ceiling is clamped below it.
            if (!same && a.GoodwillWith(b) < System.Math.Min(t.npcVisitorGoodwillCeiling, MaxCeiling))
            {
                Diplomacy.ApplyDrift(a, b, t.npcVisitorGoodwill);
                StatGoodwillAsked += t.npcVisitorGoodwill;
            }
            if (p.OwnedOrigin is not Settlement source) return;
            Faiths.Notify_Pilgrims(source, to, Mathf.Min(p.strength, People));
            if (pr != null && !pr.chronicled) Chronicle(comp, p, ts, pr);
        }

        /// <summary>One Minor entry per pair of factions per quarter, and a few a quarter world-wide: unthrottled visits would push real history out of the capped Minor list.</summary>
        private static void Chronicle(LivingWorldComponent comp, WorldParty p, Settlement dest, NpcVisitPair pr)
        {
            int quarter = Quarter;
            if (comp.npcVisitChronicleQuarter != quarter)
            {
                comp.npcVisitChronicleQuarter = quarter;
                comp.npcVisitChronicleCount = 0;
            }
            if (comp.npcVisitChronicleCount >= Tuning.T.npcVisitorChronicleCap)
            {
                StatChronicleCapped++;
                return;
            }
            pr.chronicled = true;
            comp.npcVisitChronicleCount++;
            StatChronicled++;
            ChronicleEventDef def = LWChronicleDefOf.LW_NpcVisit;
            comp.chronicle.Record(def, def.text.Formatted(
                (p.originName ?? p.Origin.Label).Named("ORIGIN"), p.Faction.Name.Named("FACTION"), dest.Label.Named("DESTINATION"), dest.Faction.Name.Named("OTHER")).Resolve(),
                p.Faction, dest.Faction, dest);
        }

        internal static NpcVisitPair PairRecord(LivingWorldComponent comp, long key)
        {
            foreach (NpcVisitPair pr in comp.npcVisits)
                if (pr.key == key) return pr;
            return null;
        }

        /// <summary>The pair's record for the current quarter (a new quarter starts it afresh).</summary>
        private static NpcVisitPair Pair(LivingWorldComponent comp, long key)
        {
            int quarter = Quarter;
            NpcVisitPair pr = PairRecord(comp, key);
            if (pr == null) comp.npcVisits.Add(pr = new NpcVisitPair { key = key, quarter = quarter });
            else if (pr.quarter != quarter)
            {
                pr.quarter = quarter;
                pr.arrivals = 0;
                pr.chronicled = false;
            }
            return pr;
        }

        /// <summary>Forgets pairs not visited for two quarters.</summary>
        internal static void Prune(LivingWorldComponent comp)
        {
            int quarter = Quarter;
            comp.npcVisits.RemoveAll(pr => pr == null || quarter - pr.quarter >= 2);
        }

        /// <summary>The worker's inspect line for a flagged party on its way out: where it is going.</summary>
        internal static string InspectLine(WorldParty p) =>
            Is(p) && p.phase == PartyPhase.Outbound && p.Destination is Settlement s ? "LW_Party_Visiting".Translate(s.Label).Resolve() : null;
    }
}
