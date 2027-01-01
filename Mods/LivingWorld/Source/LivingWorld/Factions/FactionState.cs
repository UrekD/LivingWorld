using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    public enum RulerGoalKind : byte { Hold, Conquer, Avenge, Prosper, Expand }

    /// <summary>A grudge or debt one faction holds against another (or the player): read by diplomacy, decays.</summary>
    public class Grievance : IExposable
    {
        public int otherFactionId = -1;
        public float amount;
        public string reason;
        public int sinceTicks;

        public void ExposeData()
        {
            Scribe_Values.Look(ref otherFactionId, "other", -1);
            Scribe_Values.Look(ref amount, "amount");
            Scribe_Values.Look(ref reason, "reason");
            Scribe_Values.Look(ref sinceTicks, "since");
        }
    }

    /// <summary>
    /// Simulation state of one NPC faction, keyed by the faction's loadID (resolved after load; survives the faction
    /// being removed). Strength and settlement lists are derived daily from the settlement comps.
    /// </summary>
    public class FactionState : IExposable
    {
        public const int Schema = 1;

        public int factionId = -1;
        internal SplitDisposition splitDisposition;
        internal PlanetTile splitOriginTile = PlanetTile.Invalid;
        public int schemaVersion = Schema;
        public List<FactionTraitDef> traits = new List<FactionTraitDef>();
        public float treasury;
        /// <summary>0..1: tiredness of war; drives peace.</summary>
        public float warWeariness;
        public List<Grievance> grievances = new List<Grievance>();
        /// <summary>Leader at the last daily check (loadID-style pawn id), to chronicle successions.</summary>
        public int lastLeaderThingId = -1;
        public string lastLeaderName;
        // The ruler (vanilla faction.leader) as an actor: temperament and goal, rolled at each accession (Rulers).
        public int rulerThingId = -1;
        /// <summary>The ruling house (a surname) and how many rulers of it in a row.</summary>
        public string house;
        public int houseGenerations;
        /// <summary>Stable ID for this faction's current house episode; -1 means not allocated yet.</summary>
        public int lw_houseId = -1;
        /// <summary>The ruler the house was last decided for; a new house waiting to be chronicled (with the old one).</summary>
        public int houseLeaderId = -1;
        public bool pendingNewHouse;
        public string pendingOldHouse;
        public int pendingOldGenerations;
        /// <summary>The outgoing and incoming rulers of a pending new house (snapshots; null: not known). Consumed by the day's Dynasty record.</summary>
        public string pendingOutgoing, pendingIncoming;
        public List<RulerTraitDef> rulerTraits = new List<RulerTraitDef>();
        public RulerGoalKind goal;
        /// <summary>Faction loadID the goal is about (Conquer, Avenge; the player's faction for vengeance on the colony).</summary>
        public int goalTargetId = -1;
        public int goalSince;
        public int goalProgress;
        /// <summary>Faith at the colony (Faiths.MinorStep): the ideo keys (load ids) the mod added to the faction's minor faiths, the only minors it may take away again.</summary>
        public List<string> addedMinors = new List<string>();
        /// <summary>Keys of those whose share was below the drop share at the faction's last faith step; below it again at the next step, a faith is let go.</summary>
        public List<string> minorDropStreak = new List<string>();
        /// <summary>Keys in <see cref="addedMinors"/> the colony holds (a recruit follows the faith): kept while it does, still counted toward the maximum, let go by the usual rule once it does not.</summary>
        public List<string> colonyHeldMinors = new List<string>();

        /// <summary>When the colony last sent this faction an envoy (one every <see cref="PlayerDiplomacy.CooldownTicks"/>).</summary>
        public int lastPlayerEnvoyTick = Never;
        public int lastPlayerTributeTick = Never;
        public int lastRulerVisitTick = Never;
        /// <summary>Trade pact with the colony (a ruler's audience) until this tick: their merchants come more often.</summary>
        public int tradePactUntil = Never;
        /// <summary>When a colonist of the player last taught this faction (Story/Abroad.cs).</summary>
        public int lw_lastTaughtTick = Never;
        /// <summary>Ages learned beyond the faction's kind (KnowHow), and progress toward the next one.</summary>
        public int techBonus;
        public float techProgress;
        /// <summary>Deep history: the ruler's biological age in days when it was first read (-1: not read yet) and the stamp of that reading (<see cref="Never"/>: none), so a ruler's age in history is this plus the time since.</summary>
        public int rulerAgeDays = -1;
        public int rulerAgeAnchorTick = Never;
        /// <summary>When the ruler's age last faced the yearly chance of death (<see cref="Never"/>: not yet).</summary>
        public int rulerRollTick = Never;
        /// <summary>The in-game year the faction fell (-1: it has not).</summary>
        public int retiredYear = -1;
        /// <summary>A dark age lasts until this tick (<see cref="Never"/>: none): the faction learns slowly.</summary>
        public int darkAgeUntilTick = Never;
        /// <summary>The collapse window: the number of towns when it opened and its stamp; years in a row of poverty (the slow decay); the stamp of the faction's last fallen capital.</summary>
        public int townsAtWindowStart;
        public int windowStartTick = Never;
        public int poorYears;
        public int capitalFellTick = Never;
        /// <summary>Colonists the current ruler has met on a visit (greeted on the next one).</summary>
        public List<int> rulerFriends = new List<int>();
        /// <summary>"Long ago": far enough back for any cooldown, without overflowing a subtraction.</summary>
        public const int Never = int.MinValue / 2;

        /// <summary>Ticks since <paramref name="then"/>, in long: a stamp that is <see cref="Never"/> is "infinitely long ago" (never a wrapped int difference, which turns negative once <c>now</c> is below about -1.07e9).</summary>
        public static long Since(int now, int then) => then == Never ? long.MaxValue / 2 : now - (long)then;

        /// <summary>Whole days since <paramref name="then"/>, never negative and clamped to int range.</summary>
        public static int SinceDays(int now, int then) => (int)System.Math.Min(System.Math.Max(0L, Since(now, then) / GenDate.TicksPerDay), int.MaxValue);

        // Derived daily (not saved).
        [Unsaved] public Faction faction;
        [Unsaved] public readonly List<CompSettlementLife> settlements = new List<CompSettlementLife>();
        [Unsaved] public float strength;
        [Unsaved] public float population;
        /// <summary>The faction's faiths (Ideology): its towns' mixes weighted by population, recomputed at each faith step and when first needed after a load. Null until then (so for a short while after a load the pair drift reads a fresh aggregate instead of the last step's: harmless).</summary>
        [Unsaved] public List<string> faithKeys;
        [Unsaved] public List<float> faithShares;
        /// <summary>Peoples (Biotech, <see cref="Peoples"/>): the seed of the faction's own people (what vanilla would generate for it), the primary ideo's id it was made with (−1: none; MinValue: not made yet), and the aggregate of its towns' mixes with the day it was made.</summary>
        [Unsaved] public List<string> xenoSeedKeys;
        [Unsaved] public List<float> xenoSeedShares;
        [Unsaved] public int xenoSeedIdeo = int.MinValue;
        [Unsaved] public List<string> xenoKeys;
        [Unsaved] public List<float> xenoShares;
        [Unsaved] public int xenoAggregateDay = int.MinValue;

        public string Name => faction?.Name ?? "?";

        /// <summary>Product of one multiplier over the faction's traits and its ruler's.</summary>
        public float TraitFactor(System.Func<TemperamentDef, float> pick)
        {
            float f = 1f;
            foreach (FactionTraitDef t in traits) f *= pick(t);
            foreach (RulerTraitDef t in rulerTraits) f *= pick(t);
            return f;
        }

        /// <summary>The ruler has sworn to conquer or avenge themselves on this faction. An oath is its swearer's: until the day's step gives the heir
        /// a goal, none stands. The histories of known seeds keep their wars.</summary>
        public bool GoalAgainst(Faction other) =>
            other != null && goalTargetId == other.loadID && (goal == RulerGoalKind.Conquer || goal == RulerGoalKind.Avenge)
            && (SimClock.InHistory || faction?.leader?.thingIDNumber == rulerThingId);

        /// <summary>Factions the simulation models: visible, permanent, humanlike NPC factions (pirates included).</summary>
        public static bool IsSimulated(Faction f) =>
            f?.def != null && !f.IsPlayer && !f.Hidden && !f.temporary && f.def.humanlikeFaction && !EmpireCompat.IsForeignFaction(f);

        public void ExposeData()
        {
            Scribe_Values.Look(ref factionId, "factionId", -1);
            Scribe_Values.Look(ref schemaVersion, "schema");
            Scribe_Collections.Look(ref traits, "traits", LookMode.Def);
            Scribe_Values.Look(ref treasury, "treasury");
            Scribe_Values.Look(ref warWeariness, "warWeariness");
            Scribe_Collections.Look(ref grievances, "grievances", LookMode.Deep);
            Scribe_Values.Look(ref lastLeaderThingId, "lastLeader", -1);
            Scribe_Values.Look(ref lastLeaderName, "lastLeaderName");
            Scribe_Values.Look(ref lastPlayerEnvoyTick, "lastPlayerEnvoy", Never);
            Scribe_Values.Look(ref lastPlayerTributeTick, "lastPlayerTribute", Never);
            Scribe_Values.Look(ref lastRulerVisitTick, "lastRulerVisit", Never);
            Scribe_Values.Look(ref tradePactUntil, "tradePactUntil", Never);
            Scribe_Values.Look(ref lw_lastTaughtTick, "lw_lastTaught", Never);
            Scribe_Values.Look(ref techBonus, "techBonus");
            Scribe_Values.Look(ref techProgress, "techProgress");
            Scribe_Collections.Look(ref rulerFriends, "rulerFriends", LookMode.Value);
            Scribe_Values.Look(ref rulerAgeDays, "rulerAgeDays", -1);
            Scribe_Values.Look(ref rulerAgeAnchorTick, "rulerAgeAnchor", Never);
            Scribe_Values.Look(ref rulerRollTick, "rulerRoll", Never);
            Scribe_Values.Look(ref retiredYear, "retiredYear", -1);
            Scribe_Values.Look(ref darkAgeUntilTick, "darkAgeUntil", Never);
            Scribe_Values.Look(ref townsAtWindowStart, "townsAtWindowStart");
            Scribe_Values.Look(ref windowStartTick, "windowStart", Never);
            Scribe_Values.Look(ref poorYears, "poorYears");
            Scribe_Values.Look(ref capitalFellTick, "capitalFell", Never);
            Scribe_Values.Look(ref rulerThingId, "ruler", -1);
            Scribe_Values.Look(ref house, "house");
            Scribe_Values.Look(ref houseGenerations, "houseGenerations");
            Scribe_Values.Look(ref lw_houseId, "lw_houseId", -1);
            Scribe_Values.Look(ref houseLeaderId, "houseLeader", -1);
            Scribe_Values.Look(ref pendingNewHouse, "pendingNewHouse");
            Scribe_Values.Look(ref pendingOldHouse, "pendingOldHouse");
            Scribe_Values.Look(ref pendingOldGenerations, "pendingOldGenerations");
            Scribe_Values.Look(ref pendingOutgoing, "pendingOutgoing");
            Scribe_Values.Look(ref pendingIncoming, "pendingIncoming");
            Scribe_Collections.Look(ref rulerTraits, "rulerTraits", LookMode.Def);
            Scribe_Values.Look(ref goal, "goal");
            Scribe_Values.Look(ref goalTargetId, "goalTarget", -1);
            Scribe_Values.Look(ref goalSince, "goalSince");
            Scribe_Values.Look(ref goalProgress, "goalProgress");
            // Only when there is something to write: a save of a game without the faith part is the same as before.
            if (Scribe.mode != LoadSaveMode.Saving || addedMinors?.Count > 0) Scribe_Collections.Look(ref addedMinors, "addedMinors", LookMode.Value);
            if (Scribe.mode != LoadSaveMode.Saving || minorDropStreak?.Count > 0) Scribe_Collections.Look(ref minorDropStreak, "minorDropStreak", LookMode.Value);
            if (Scribe.mode != LoadSaveMode.Saving || colonyHeldMinors?.Count > 0) Scribe_Collections.Look(ref colonyHeldMinors, "colonyHeldMinors", LookMode.Value);
            Scribe_Values.Look(ref splitDisposition, "lw_splitDisposition", SplitDisposition.None);
            Scribe_Values.Look(ref splitOriginTile, "lw_splitOriginTile", PlanetTile.Invalid);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (splitDisposition > SplitDisposition.Migrants) splitDisposition = SplitDisposition.None;
                if (Find.WorldGrid?.Surface is not { IsRootSurface: true } surface || Territory.LayerOf(splitOriginTile) != surface)
                    splitOriginTile = PlanetTile.Invalid;
                traits ??= new List<FactionTraitDef>();
                traits.RemoveAll(t => t == null);
                grievances ??= new List<Grievance>();
                rulerTraits ??= new List<RulerTraitDef>();
                rulerFriends ??= new List<int>();
                addedMinors ??= new List<string>();
                minorDropStreak ??= new List<string>();
                colonyHeldMinors ??= new List<string>();
                addedMinors.RemoveAll(k => k == null);
                minorDropStreak.RemoveAll(k => k == null);
                colonyHeldMinors.RemoveAll(k => k == null);
                rulerTraits.RemoveAll(t => t == null);
                schemaVersion = Schema;
            }
        }

        /// <summary>Picks traits for a new faction (deterministic per faction).</summary>
        public void RollTraits(Faction f)
        {
            traits.Clear();
            Rand.PushState(f.loadID * 7919 + f.randomKey);
            try
            {
                int want = 2;
                for (int i = 0; i < want; i++)
                {
                    var candidates = new List<FactionTraitDef>();
                    foreach (FactionTraitDef t in DefDatabase<FactionTraitDef>.AllDefsListForReading)
                    {
                        if (traits.Contains(t) || !t.CanApplyTo(f)) continue;
                        bool clash = false;
                        foreach (FactionTraitDef have in traits)
                            if (have.conflictsWith.Contains(t) || t.conflictsWith.Contains(have)) clash = true;
                        if (!clash) candidates.Add(t);
                    }
                    if (candidates.TryRandomElementByWeight(t => t.commonality, out FactionTraitDef pick)) traits.Add(pick);
                }
            }
            finally
            {
                Rand.PopState();
            }
        }
    }
}
