using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "life" (Peaceful difficulty, nothing forced): a month of colony life, to see the colony-side systems happen on
    /// their own: neighbours' visits, recurring figures, merchants' orders, visitors' pleas, ruler audiences, kin.
    /// </summary>
    public static class LifeChecks
    {
        public static void Register()
        {
            // v0.4 P0.1: the followup censuses run the colony-side world for real days; they get the fed-and-steady
            // hourly block below only — no life metrics, no life checks (specs/followups.md P0.1).
            bool census = AutoTest.Plan is "followups-census" or "followups-visits";
            if (AutoTest.Plan != "life" && !census) return;
            // v0.5 5.5 FL (diplomacy-next §3): the follow-filter census observes the life plan only; production
            // Follows/FollowKey stay untouched until the bar passes and the user approves the format change.
            if (AutoTest.Plan == "life") InstallFollowCensus();
            if (!census)
                AutoTest.DailyMetrics.Add(() =>
                    $"life visits={Bridge.StatVisitsArrived} trades={Bridge.StatTradesArrived} raids={Bridge.StatRaidsArrived} neighbours={Neighbours.StatSent} figures={LivingWorldComponent.Instance.figures.Count} " +
                    $"returning={LivingWorldComponent.Instance.figures.Count(f => f.visits >= 2)} orders={Commissions.StatOffers}/{Commissions.StatDelivered} unfunded={Commissions.StatUnfunded} pleas={VisitorPleas.StatPleas} " +
                    $"contracts={Mercenaries.StatContracts} rulerVisits={Figures.StatRulerVisits} kin={Kin.StatCreated} colonists={Find.AnyPlayerHomeMap?.mapPawns.FreeColonistsSpawnedCount ?? 0} " +
                    $"abroad trips={Abroad.StatTrips} threatsRooted={Abroad.StatThreatsRooted} calls={Abroad.StatCalls} tooFarMarch={Abroad.StatCallsTooFarMarch} tooFarCamp={Abroad.StatCallsTooFarCamp} " +
                    $"bounties assigned={Riders.StatAssigned} swapped={Riders.StatSwapped} posted={Bounties.StatPosted} paid={Bounties.StatPaid} handedOver={Bounties.StatHandedOver} ended={Bounties.StatEnded} " +
                    $"wardead recorded={WarDead.StatRecorded} asked={WarDead.StatAsked} returned={WarDead.StatReturned} ended={WarDead.StatEnded}");
            // Nobody manages the colony in a headless test: keep the colonists fed and steady so it lives the month (it starved
            // by day 14, then broke down and fought itself to death by day 12).
            AutoTest.Hourly.Add(() =>
            {
                if (Find.AnyPlayerHomeMap is Map map)
                    foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                    {
                        if (p.needs?.food != null) p.needs.food.CurLevelPercentage = 1f;
                        if (p.needs?.mood != null) p.needs.mood.CurLevel = Mathf.Max(p.needs.mood.CurLevel, 0.7f);
                    }
            });
            if (!census) AutoTest.Checks.Add(Checks);
        }

        private static IEnumerable<string> Checks()
        {
            LogFollowCensusVerdict();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Log.Message($"[LivingWorld:test] life: {Bridge.StatVisitsArrived} visits, {Bridge.StatTradesArrived} caravans, {Neighbours.StatSent} neighbourly arrivals, " +
                        $"{comp.figures.Count} figures ({comp.figures.Count(f => f.visits >= 2)} returning), orders {Commissions.StatOffers} offered / {Commissions.StatDelivered} delivered / {Commissions.StatUnfunded} unfunded, " +
                        $"{VisitorPleas.StatPleas} pleas, {Mercenaries.StatContracts} contracts, {Figures.StatRulerVisits} ruler visits, {Kin.StatCreated} kin");
            Log.Message($"[LivingWorld:test] life: abroad {Abroad.StatTrips} trips, {Abroad.StatThreatsRooted} threats on a rooted colonist's home, {Abroad.StatCalls} calls, " +
                        $"{Abroad.StatCallsTooFarMarch} too far at the march, {Abroad.StatCallsTooFarCamp} too far at the camp");
            Log.Message($"[LivingWorld:test] life: bounties {Riders.StatAssigned} riders assigned, {Riders.StatSwapped} swapped into a fight, {Bounties.StatPosted} posted, {Bounties.StatPaid} paid, " +
                        $"{Bounties.StatHandedOver} handed over, {Bounties.StatEnded} ended without payment");
            Log.Message($"[LivingWorld:test] life: war dead {WarDead.StatRecorded} requests, {WarDead.StatAsked} asked, {WarDead.StatReturned} returned, {WarDead.StatEnded} ended without a return");
            // How often a merchant's town has something to order (a shortage of goods the colony could make).
            int towns = comp.activeSettlements.Count, needing = comp.activeSettlements.Count(s => Commissions.PickGood(s) != null);
            Log.Message($"[LivingWorld:test] life: {needing} of {towns} towns short of something the colony could make");
            if (Bridge.StatVisitsArrived + Bridge.StatTradesArrived == 0) yield return "life: a month passed without a single visit or caravan arriving from a town";
            if (comp.figures.Count == 0) yield return "life: no notable people met in a month";
            // An unmanaged colony may still die of vanilla hazards (disease, heat): logged, not a failure of the world.
            if ((Find.AnyPlayerHomeMap?.mapPawns.FreeColonistsSpawnedCount ?? 0) == 0) Log.Message("[LivingWorld:test] life: the colony did not live the whole month");
        }

        // ---- v0.5 5.5 FL census (test-only observer; specs/diplomacy-next.md §3) ----
        // One line per Notable+ entry FollowTick would look at, sampled before FollowTick clears the queues;
        // end of run: totals per faction of war versus other entries and the days the 3-letters-per-day cap held.

        private static readonly HashSet<int> followLogged = new();
        private static readonly Dictionary<int, int> followWar = new(), followOther = new();
        /// <summary>Delivery day (log.followDay) → letters delivered that day: within a day the counter is monotone
        /// (it resets only on the first match of a new day), so the latest value overwrites; a quiet day adds no key
        /// (fix R8).</summary>
        private static readonly Dictionary<int, int> followDayLetters = new();
        /// <summary>Faction → its ordered candidate entries (sampled day, entry id, war), for the delivery-difference
        /// replay (fix R2).</summary>
        private static readonly Dictionary<int, List<(int day, int id, bool war)>> followFactionCandidates = new();
        private static int followEntries, followLetters, followCapDays;

        private static void InstallFollowCensus()
        {
            var observers = new Harmony("urekd.livingworld.life.followcensus");
            observers.Patch(AccessTools.Method(typeof(ChronicleLog), nameof(ChronicleLog.FollowTick)),
                prefix: new HarmonyMethod(typeof(LifeChecks), nameof(FollowTickSample)),
                postfix: new HarmonyMethod(typeof(LifeChecks), nameof(FollowTickLetters)));
        }

        private static void FollowTickSample(ChronicleLog __instance)
        {
            try
            {
                ChronicleLog log = __instance;
                int day = GenDate.DaysPassed;
                List<int> pending = log.PendingDigest, candidates = log.FollowCandidates;
                foreach (ChronicleEntry e in log.entries)
                {
                    if (e.id <= log.followScannedId || e.def.importance < ChronicleImportance.Notable) continue;
                    bool queued = pending.Contains(e.id), silent = candidates.Contains(e.id);
                    if ((!queued && !silent) || !followLogged.Add(e.id)) continue;
                    bool townPinnable = e.worldObjectId >= 0 && LivingWorldComponent.WorldObjectById(e.worldObjectId) is Settlement;
                    Log.Message($"[LivingWorld:census] follow day={day} id={e.id} def={e.defName} category={e.def.category} fa={e.factionA} fb={e.factionB} {(queued ? "queued" : "silent")} townPinnable={townPinnable}");
                    followEntries++;
                    bool war = e.def.category == ChronicleCategory.War;
                    // Fix R1: one entry contributes one count per distinct faction — both towns can share an owner
                    // (Systems/RoadsNpc.cs) and Story/Follows.cs matches the entry once.
                    foreach (int fid in e.factionA == e.factionB ? new[] { e.factionA } : new[] { e.factionA, e.factionB })
                        if (fid >= 0)
                        {
                            if (war) followWar[fid] = followWar.GetValueOrDefault(fid) + 1;
                            else followOther[fid] = followOther.GetValueOrDefault(fid) + 1;
                            if (!followFactionCandidates.TryGetValue(fid, out var mine))
                                followFactionCandidates[fid] = mine = new List<(int, int, bool)>();
                            mine.Add((day, e.id, war));
                        }
                }
            }
            catch (System.Exception ex) { Log.Warning("[LivingWorld:census] follow sample failed: " + ex.Message); }
        }

        private static void FollowTickLetters(ChronicleLog __instance)
        {
            try
            {
                ChronicleLog log = __instance;
                // Fix R8: track by the delivery day (log.followDay, set on the first match of a day): a quiet day
                // keeps the stale counter and a new day's first letters reset it — neither may leak into the totals.
                if (log.followDay >= 0)
                    followDayLetters[log.followDay] = System.Math.Max(followDayLetters.GetValueOrDefault(log.followDay), log.followLettersToday);
                int cap = Tuning.T?.followLettersPerDay ?? 3;
                followLetters = 0;
                followCapDays = 0;
                foreach (int delivered in followDayLetters.Values)
                {
                    followLetters += delivered;
                    if (delivered >= cap) followCapDays++; // each capped delivery day counted once
                }
            }
            catch (System.Exception ex) { Log.Warning("[LivingWorld:census] follow letter count failed: " + ex.Message); }
        }

        /// <summary>Fix R2: replays ordered candidates under the daily cap — the ids each mode would deliver.
        /// warOnly skips non-war entries (they consume no cap); the cap and the day reset are the same in both
        /// modes, so any difference in the delivered ids is the filter's own.</summary>
        internal static List<int> ReplayDelivered(List<(int day, int id, bool war)> candidates, int cap, bool warOnly)
        {
            var delivered = new List<int>();
            int day = int.MinValue, count = 0;
            foreach ((int d, int id, bool war) in candidates)
            {
                if (d != day) { day = d; count = 0; }
                if (warOnly && !war) continue;
                if (count < cap) { delivered.Add(id); count++; }
            }
            return delivered;
        }

        /// <summary>Fix R2: the verdict — counts alone never pass: a day at the cap cannot establish that filtering
        /// changes a letter. PASS needs the counts and a real delivery difference (specs/roadmap-2027.md:83);
        /// counts without a difference stay PENDING.</summary>
        internal static string VerdictBar(bool counts, bool deliveryDifference) =>
            !counts ? "FAIL" : deliveryDifference ? "PASS" : "PENDING";

        private static void LogFollowCensusVerdict()
        {
            try
            {
                string seed = System.Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") is { Length: > 0 } env ? env : "livingworld";
                var totals = followWar.Keys.Union(followOther.Keys).OrderBy(k => k)
                    .Select(k => $"{k}:{followWar.GetValueOrDefault(k)}w/{followOther.GetValueOrDefault(k)}o");
                Log.Message($"[LivingWorld:census] follow totals entries={followEntries} letters={followLetters} capDays={followCapDays} perFaction(id:war/other) {string.Join(" ", totals)}");
                Map home = Neighbourhood.Home;
                var nearest = new List<(int id, string name, float dist)>();
                if (home != null)
                    foreach (var group in Find.WorldObjects.Settlements
                                 .Where(t => t.Spawned && t.Faction != null && !t.Faction.defeated && !t.Faction.IsPlayer && t.Tile.Layer == home.Tile.Layer)
                                 .GroupBy(t => t.Faction.loadID))
                        nearest.Add((group.Key, LivingWorldComponent.Instance.FactionById(group.Key)?.Name ?? ("#" + group.Key),
                            group.Min(t => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.Tile))));
                var three = nearest.OrderBy(x => x.dist).Take(3).ToList();
                bool counts = false;
                var rows = new List<string>();
                var differences = new List<string>();
                int cap = Tuning.T?.followLettersPerDay ?? 3;
                foreach (var (id, name, dist) in three)
                {
                    int war = followWar.GetValueOrDefault(id), other = followOther.GetValueOrDefault(id);
                    rows.Add($"{name}#{id} d={dist:F0} war={war} other={other}");
                    if (other >= 2 && war >= 1)
                    {
                        counts = true;
                        // Fix R2: replay this qualifying faction's ordered candidates under the cap, both modes.
                        if (followFactionCandidates.TryGetValue(id, out var mine))
                        {
                            var allMode = ReplayDelivered(mine, cap, false);
                            var warMode = ReplayDelivered(mine, cap, true);
                            if (!allMode.SequenceEqual(warMode))
                                differences.Add($"{name}#{id} all=[{string.Join(",", allMode)}] war=[{string.Join(",", warMode)}]");
                        }
                    }
                }
                bool difference = differences.Count > 0;
                string bar = VerdictBar(counts, difference);
                Log.Message($"[LivingWorld:census] follow verdict seed={seed} nearest=[{string.Join("; ", rows)}] counts={(counts ? 1 : 0)} capDifference={(followCapDays > 0 ? 1 : 0)} deliveryDifference={(difference ? 1 : 0)} bar={bar} differences=[{string.Join(" | ", differences)}]");
            }
            catch (System.Exception ex) { Log.Warning("[LivingWorld:census] follow verdict failed: " + ex.Message); }
        }
    }
}