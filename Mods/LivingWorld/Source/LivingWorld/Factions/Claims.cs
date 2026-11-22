using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// A faction that lost towns it founded has a claim on them against whoever holds them now (specs/reclaim.md). Derived from saved state
    /// (<see cref="CompSettlementLife.originalFactionId"/> and the tributary records), nothing is saved here; the setting <c>reclaimWars</c> gates all of it.
    /// A claim has no clock: it ends when the town goes back to its claimant, the claimant is defeated, a rising makes the town the rebels' own, the hold ends or the town is destroyed.
    /// Everything here is pure (no <see cref="Rand"/>); only the diplomacy step rebuilds the pair cache, and only <see cref="Diplomacy"/> reads it.
    /// </summary>
    public static class Claims
    {
        public static bool Active => LivingWorldMod.Settings.reclaimWars;

        /// <summary>Reports and tests (never saved, restarted with the world): wars declared for a claim, those against a free town the colony holds, towns taken back, goals sworn through the claim option, bands sent at a claimed town.</summary>
        public static int StatReclaimWars, StatClientWars, StatReclaimed, StatGoals, StatBands;
        /// <summary>The tick of the last <see cref="Rebuild"/> while the setting was on, and how many there were since the statics were reset.</summary>
        internal static int RebuiltTick = int.MinValue;
        internal static int Rebuilds;

        // The day's cache, per directed pair (claimant, holder): claimed towns and the town the claim is named for.
        private static readonly Dictionary<long, int> counts = new Dictionary<long, int>();
        private static readonly Dictionary<long, CompSettlementLife> causes = new Dictionary<long, CompSettlementLife>();

        private static long Key(int claimant, int holder) => ((long)claimant << 32) | (uint)holder;

        /// <summary>The loadID of the faction that wants this town back from its owner, or -1.</summary>
        public static int ClaimantOf(CompSettlementLife town)
        {
            if (!Active) return -1;
            if (town == null || !town.Active) return -1;
            Faction owner = town.Settlement.Faction;
            int candidate;
            TributaryRecord held = Tributaries.HeldFor(town.Settlement);
            // A town the colony holds is its old masters' claim (A5), whatever its origin says (the client's): the record is the only claim it has.
            if (held != null && held.clientFactionId == owner.loadID) candidate = held.oldFactionId;
            else if (!town.Occupied) return -1;
            else candidate = town.originalFactionId;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction f = comp?.FactionById(candidate);
            return f != null && ValidClaimant(comp, f, owner) ? candidate : -1;
        }

        internal static bool ValidClaimant(LivingWorldComponent comp, Faction f, Faction owner) =>
            f != null && f != owner && !f.defeated && !f.IsPlayer && FactionState.IsSimulated(f) && !f.def.permanentEnemy && !Tributaries.IsClient(f);

        /// <summary>Daily, at the start of the diplomacy step: the pair cache from the day's list of towns. Cleared (and not filled) with the setting off.</summary>
        internal static void Rebuild(LivingWorldComponent comp)
        {
            counts.Clear();
            causes.Clear();
            if (!Active) return;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                int claimant = ClaimantOf(s);
                if (claimant < 0) continue;
                long key = Key(claimant, s.Settlement.Faction.loadID);
                counts.TryGetValue(key, out int n);
                counts[key] = n + 1;
                if (!causes.TryGetValue(key, out CompSettlementLife best) || s.population > best.population || (s.population == best.population && s.Settlement.ID < best.Settlement.ID)) causes[key] = s;
            }
            RebuiltTick = SimClock.Now;
            Rebuilds++;
        }

        /// <summary>The towns of <paramref name="holder"/> that <paramref name="claimant"/> claims, as of the last rebuild (0 with the setting off).</summary>
        public static int Count(Faction claimant, Faction holder)
        {
            if (!Active || claimant == null || holder == null) return 0;
            return counts.TryGetValue(Key(claimant.loadID, holder.loadID), out int n) ? n : 0;
        }

        internal static bool Against(FactionState x, Faction holder) => Active && x?.faction != null && Count(x.faction, holder) > 0;

        /// <summary>The most populous town of the pair's claim (ties: the lowest id), null when none or off.</summary>
        internal static Settlement CauseTown(Faction claimant, Faction holder)
        {
            if (!Active || claimant == null || holder == null) return null;
            return causes.TryGetValue(Key(claimant.loadID, holder.loadID), out CompSettlementLife town) ? town.Settlement : null;
        }

        /// <summary>"the return of {town}", or "the return of {town} and {n} more of their towns", for the pair's claim; null without one.</summary>
        internal static string CauseLabel(Faction claimant, Faction holder)
        {
            Settlement town = CauseTown(claimant, holder);
            if (town == null) return null;
            int n = Count(claimant, holder);
            return n <= 1 ? "LW_WarCause_Reclaim".Translate(town.Label).Resolve() : "LW_WarCause_ReclaimMany".Translate(town.Label, n - 1).Resolve();
        }

        /// <summary>A scan of the day's list (not the cache): the towns <paramref name="holder"/> owns now that <paramref name="claimant"/> claims.</summary>
        internal static int CountNow(LivingWorldComponent comp, Faction claimant, Faction holder)
        {
            if (!Active || claimant == null || holder == null) return 0;
            int n = 0;
            foreach (CompSettlementLife s in comp.activeSettlements)
                if (s.Settlement.Faction == holder && ClaimantOf(s) == claimant.loadID) n++;
            return n;
        }

        /// <summary>
        /// The owner holding the most towns <paramref name="fs"/> claims (ties: the lowest loadID), by a scan of the day's list; allies, defeated and the player's are skipped.
        /// Null with the setting off or when there is none.
        /// </summary>
        internal static Faction StrongestHolder(LivingWorldComponent comp, FactionState fs, out int towns)
        {
            towns = 0;
            if (!Active || fs?.faction == null) return null;
            var tally = new Dictionary<int, int>();
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                if (ClaimantOf(s) != fs.factionId) continue;
                int owner = s.Settlement.Faction.loadID;
                tally.TryGetValue(owner, out int n);
                tally[owner] = n + 1;
            }
            Faction best = null;
            foreach (KeyValuePair<int, int> kv in tally)
            {
                Faction owner = comp.FactionById(kv.Key);
                if (owner == null || owner.defeated || owner.IsPlayer || fs.faction.RelationKindWith(owner) == FactionRelationKind.Ally) continue;
                if (best == null || kv.Value > towns || (kv.Value == towns && owner.loadID < best.loadID))
                {
                    best = owner;
                    towns = kv.Value;
                }
            }
            return best;
        }

        /// <summary>A town is about to be taken back by its claimant's army: the old masters of a held town own it as its founders from now on (as after A5's liberation).</summary>
        internal static void Notify_Reclaimed(CompSettlementLife town, Faction by)
        {
            if (town.originalFactionId != by.loadID) town.originalFactionId = by.loadID;
            StatReclaimed++;
        }

        /// <summary>A scan of the day's list: distinct (claimant, holder) pairs, claimed towns, and those that are held towns' claims.</summary>
        private static void Scan(LivingWorldComponent comp, out int pairs, out int towns, out int held)
        {
            var seen = new HashSet<long>();
            towns = held = 0;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                int claimant = ClaimantOf(s);
                if (claimant < 0) continue;
                Faction owner = s.Settlement.Faction;
                towns++;
                seen.Add(Key(claimant, owner.loadID));
                if (Tributaries.HeldFor(s.Settlement)?.clientFactionId == owner.loadID) held++;
            }
            pairs = seen.Count;
        }

        /// <summary>The yearly history line (a direct scan: no cache, no draw); null with the setting off.</summary>
        internal static string YearLine(LivingWorldComponent comp, int year)
        {
            if (!Active) return null;
            Scan(comp, out int pairs, out int towns, out int held);
            return $"[LivingWorld:history] reclaim year={year} claimPairs={pairs} claimedTowns={towns} heldClaims={held} wars={StatReclaimWars} clientWars={StatClientWars} " +
                   $"reclaimed={StatReclaimed} goals={StatGoals} bands={StatBands}";
        }

        internal static string TotalsLine(LivingWorldComponent comp)
        {
            if (!Active) return null;
            Scan(comp, out _, out int towns, out _);
            return $"[LivingWorld:history] reclaim totals wars={StatReclaimWars} clientWars={StatClientWars} reclaimed={StatReclaimed} goals={StatGoals} bands={StatBands} claimedTowns={towns}";
        }

        /// <summary>The daily metrics line, without the tag (AutoTest adds it); null with the setting off.</summary>
        public static string MetricsLine(LivingWorldComponent comp)
        {
            if (!Active) return null;
            Scan(comp, out int pairs, out int towns, out int held);
            return $"reclaim pairs={pairs} towns={towns} held={held} wars={StatReclaimWars} clientWars={StatClientWars} reclaimed={StatReclaimed} goals={StatGoals} bands={StatBands} " +
                   $"rebuilt={RebuiltTick} rebuilds={Rebuilds}";
        }

        public static void ResetStatics()
        {
            counts.Clear();
            causes.Clear();
            StatReclaimWars = StatClientWars = StatReclaimed = StatGoals = StatBands = 0;
            RebuiltTick = int.MinValue;
            Rebuilds = 0;
        }
    }
}
