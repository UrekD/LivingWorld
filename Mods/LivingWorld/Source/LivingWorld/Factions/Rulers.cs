using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The ruler (vanilla faction leader) as an actor: each gets a temperament (two RulerTraitDefs) and a goal that biases
    /// diplomacy, war and expansion; goals end in success or are given up, and a contested succession can split a faction.
    /// </summary>
    public static class Rulers
    {
        /// <summary>A goal not reached in this time is given up (and a new one chosen).</summary>
        public const int GoalYears = 2;
        /// <summary>Settlements taken from the target that count as a conquest.</summary>
        public const int ConquestTowns = 2;
        internal static bool AgeDeath;
        internal static Pawn DeathLeader;

        /// <summary>
        /// The ruling house when a ruler is chosen (before vanilla's letter names them) or first seen: usually an heir of
        /// the house follows; sometimes a rival house seizes the rule. A pawn the player knows or one in a quest keeps their name.
        /// </summary>
        public static void Succeed(FactionState fs, Pawn leader, bool succession, bool knownBefore = false, bool? houseRoll = null)
        {
            if (succession && fs.houseLeaderId == leader.thingIDNumber) return; // the same ruler chosen again: no new generation
            int prevLeader = fs.houseLeaderId; // the ruler this succession replaces, before the house follows the new one
            fs.houseLeaderId = leader.thingIDNumber;
            NameTriple nt = leader.Name as NameTriple;
            string own = nt != null && nt.IsValid ? nt.Last : null;
            if (fs.house == null || !succession)
            {
                TakeOwn(fs, own);
                return;
            }
            if (own == fs.house)
            {
                fs.houseGenerations++;
                return;
            }
            if (own != null && !knownBefore && houseRoll == null && Renameable(leader, SimClock.InHistory && !Tuning.Inert)
                && !RememberMeCompat.Returned(leader) && Rand.Chance(0.65f))
            {
                // A nickname that was the old surname follows the new one; a distinct nickname stays.
                string nick = nt.Nick == nt.Last ? fs.house : nt.Nick == nt.First ? null : nt.Nick;
                leader.Name = new NameTriple(nt.First, nick, fs.house);
                fs.houseGenerations++;
                return;
            }
            if (own == null) return; // a single-named ruler: the house is not theirs, but nobody else holds it either
            fs.pendingNewHouse = true;
            fs.pendingOldHouse = fs.house;
            fs.pendingOldGenerations = fs.houseGenerations;
            // The dynasty pair names this succession's own predecessor, and only while the day's last ruler is that same pawn: never a guess at a skipped one.
            if (prevLeader >= 0 && fs.lastLeaderThingId == prevLeader && prevLeader != leader.thingIDNumber)
            {
                fs.pendingOutgoing = LegendRecords.SnapName(fs.lastLeaderName);
                fs.pendingIncoming = LegendRecords.SnapName(leader.Name?.ToStringFull);
            }
            else
            {
                // The predecessor cannot be confirmed: a superseded episode's pair must not survive into this one.
                fs.pendingOutgoing = null;
                fs.pendingIncoming = null;
            }
            TakeOwn(fs, own);
        }

        private static void TakeOwn(FactionState fs, string own)
        {
            string previous = fs.house;
            fs.house = own;
            fs.houseGenerations = own == null ? 0 : 1;
            if (own == null || previous != own) fs.lw_houseId = -1;
        }

        /// <summary>A ruler history or age may kill: a world pawn living quietly off-map that nobody at the colony knows (no kin or figure among them, no quest, not held, not in a caravan).</summary>
        internal static bool Mortal(Pawn p) => Mortal(p, SimClock.InHistory && !Tuning.Inert);

        /// <param name="history">Judged for the history before the landing, where kin who only stand on the map do not count (see <see cref="Knows"/>).</param>
        internal static bool Mortal(Pawn p, bool history) => Mortal(p, history, null);

        /// <summary>The head of a recorded house is not protected as a known figure, and in play not by ties to the colony either: they die of age like any other ruler.</summary>
        internal static bool Mortal(Pawn p, bool history, FactionState fs)
        {
            if (p == null || p.Dead) return false;
            HouseRecord record = fs == null ? null : Houses.For(fs);
            bool houseHead = record != null && record.leaderId == p.thingIDNumber;
            return Renameable(p, history, houseHead) && !p.IsPrisonerOfColony && !p.IsCaravanMember();
        }

        /// <summary>The yearly chance of dying at this age in years: none below <c>rulerDeathMinAge</c>, then Gompertz through the chance at 55 and at 80 (0 there = rulers do not die of age).</summary>
        internal static float DeathHazard(float years)
        {
            LivingWorldTuningDef t = Tuning.T;
            if (t.rulerDeathAt55 <= 0f || t.rulerDeathAt80 <= 0f || years < t.rulerDeathMinAge) return 0f;
            float k = Mathf.Log(t.rulerDeathAt80 / t.rulerDeathAt55) / 25f;
            return Mathf.Clamp01(t.rulerDeathAt55 * Mathf.Exp(k * (years - 55f)));
        }

        /// <summary>The ruler's age in days now: in history, the age read at first sight plus the history that passed since (the pawn itself does not age in history); in play, the pawn's own.</summary>
        internal static int AgeDays(FactionState fs, Pawn leader, int now)
        {
            if (!SimClock.InHistory) return (int)(leader.ageTracker.AgeBiologicalTicks / GenDate.TicksPerDay);
            if (fs.rulerAgeDays < 0 || fs.rulerAgeAnchorTick == FactionState.Never)
            {
                fs.rulerAgeDays = (int)(leader.ageTracker.AgeBiologicalTicks / GenDate.TicksPerDay);
                fs.rulerAgeAnchorTick = now;
            }
            return (int)System.Math.Min(int.MaxValue, fs.rulerAgeDays + FactionState.Since(now, fs.rulerAgeAnchorTick) / GenDate.TicksPerDay);
        }

        /// <summary>Daily: once a year the ruler's age faces the chance of death (history and play alike); the heir comes through vanilla's own pick, and Narrative chronicles the succession.</summary>
        public static void AgeStep(LivingWorldComponent comp, FactionState fs)
        {
            if (Tuning.Inert) return;
            Faction f = fs.faction;
            if (f == null || f.defeated) return; // a fallen people's ruler stays as vanilla keeps it (WorldPawnGC keeps the leader of a defeated faction): no death, no heir, no chronicle
            Pawn leader = f.leader;
            if (leader == null || fs.rulerThingId != leader.thingIDNumber || leader.Dead) return;
            int now = SimClock.Now;
            if (fs.rulerRollTick == FactionState.Never)
            {
                fs.rulerRollTick = now - fs.factionId * 37 % GenDate.DaysPerYear * GenDate.TicksPerDay; // spread over the year
                if (SimClock.InHistory) AgeDays(fs, leader, now); // read the age now, so it counts from here
            }
            if (FactionState.Since(now, fs.rulerRollTick) < GenDate.TicksPerYear) return;
            fs.rulerRollTick = now;
            float hazard = DeathHazard(AgeDays(fs, leader, now) / (float)GenDate.DaysPerYear);
            if (hazard <= 0f || !Rand.Chance(hazard) || !Mortal(leader, SimClock.InHistory && !Tuning.Inert, fs)) return;
            Die(comp, fs, leader);
        }

        internal static void ReplaceLeader(Faction f, Pawn leader)
        {
            Pawn previous = DeathLeader;
            DeathLeader = leader;
            try { f.TryGenerateNewLeader(); }
            finally { DeathLeader = previous; }
        }

        /// <summary>The ruler dies of age: killed at once (a dead pawn cannot be picked again as the heir), replaced through vanilla's pick, chronicled.</summary>
        internal static void Die(LivingWorldComponent comp, FactionState fs, Pawn leader)
        {
            Faction f = fs.faction;
            string name = DisplayName(leader);
            string title = f.LeaderTitle;
            int years = Mathf.FloorToInt(AgeDays(fs, leader, SimClock.Now) / (float)GenDate.DaysPerYear);
            int oldId = leader.thingIDNumber;
            bool tied = !SimClock.InHistory && Tied(leader, history: false); // read while they live
            f.leader = null; // no "leader died" letter
            if (Testing.DeterminismLog.Enabled) Testing.DeterminismLog.Note($"die {f.loadID} before kill");
            leader.Kill(null);
            Houses.Notify_RulerDied(comp, fs, leader);
            if (Testing.DeterminismLog.Enabled) Testing.DeterminismLog.Note($"die {f.loadID} killed");
            Find.WorldPawns.ForcefullyKeptPawns.Remove(leader);
            bool wasAgeDeath = AgeDeath;
            AgeDeath = true;
            try
            {
                ReplaceLeader(f, leader);
            }
            finally
            {
                AgeDeath = wasAgeDeath;
            }
            HistoryPeople.Notify_RulerMade(f);
            if (Testing.DeterminismLog.Enabled) Testing.DeterminismLog.Note($"die {f.loadID} heir {f.leader?.Name?.ToStringFull} pool {Find.WorldPawns.AllPawnsAlive.Count}");
            ChronicleEventDef def = LWChronicleDefOf.LW_RulerDied;
            // The colony hears of a ruler it had ties to in one message; as its own matter the entry brings no follow letter as well.
            ChronicleEntry told = comp.chronicle.Record(def, def.text.Formatted(name.Named("NAME"), title.Named("TITLE"), f.Name.Named("FACTION"), years.Named("AGE"),
                (DisplayName(Wards.CalledHeir(fs) ?? f.leader) ?? "?").Named("HEIR")).Resolve(), f, involvesPlayer: tied, silent: true);
            if (tied) MessageLines.Send(told.text, MessageTypeDefOf.NeutralEvent);
            fs.lastLeaderThingId = oldId;
            fs.lastLeaderName = name;
            fs.rulerAgeDays = -1;
            fs.rulerAgeAnchorTick = FactionState.Never;
            fs.rulerRollTick = FactionState.Never;
            DeepTotals.RulerDeaths++;
        }

        /// <summary>The landing: the age history gave each mortal ruler is written into the pawn (biological age, and the birth moved with it so the chronological age follows), and the world's pawn list is cleaned once (its collection ran only on game ticks). A ruler tied to the colony (kin, a figure, a quest) and one of a fallen people are not aged: history did not let them die, so the years are not theirs.</summary>
        internal static void SettleHistory(LivingWorldComponent comp)
        {
            if (Tuning.Inert) return;
            int now = Find.TickManager.TicksGame;
            foreach (FactionState fs in comp.factionStates)
            {
                Pawn leader = fs.faction?.leader;
                if (leader == null || leader.Dead || fs.rulerAgeDays < 0 || fs.rulerAgeAnchorTick == FactionState.Never) continue;
                if (fs.faction.defeated || !Mortal(leader, history: true, fs: fs)) // the clock is live again, the question is history's
                {
                    fs.rulerAgeDays = -1; // the pawn's own age stays: read again from it when it is next needed
                    fs.rulerAgeAnchorTick = FactionState.Never;
                    continue;
                }
                long days = fs.rulerAgeDays + FactionState.Since(now, fs.rulerAgeAnchorTick) / GenDate.TicksPerDay;
                long ticks = days * GenDate.TicksPerDay;
                long delta = ticks - leader.ageTracker.AgeBiologicalTicks;
                if (delta > 0)
                {
                    leader.ageTracker.AgeBiologicalTicks = ticks;
                    leader.ageTracker.BirthAbsTicks -= delta;
                    DeepTotals.RulersAged++;
                }
                fs.rulerAgeDays = (int)days;
                fs.rulerAgeAnchorTick = now;
            }
            Find.WorldPawns.gc.RunGC();
        }

        /// <summary>A world pawn nobody at the colony knows: not on a map, in no quest, with no family among the colony's people or known figures.</summary>
        /// <param name="houseHead">Asked for the death of the head of a recorded house: a known figure passes, and in play one with ties to the colony.</param>
        internal static bool Renameable(Pawn p, bool history, bool houseHead = false)
        {
            if (p.Spawned || !Find.WorldPawns.Contains(p) || (!houseHead && Figures.Of(p) != null) || Find.QuestManager.IsReservedByAnyQuest(p)) return false;
            return houseHead && !history || !Tied(p, history);
        }

        /// <summary>Once of the colony or its guest, or with a partner or family among its people or the known figures.</summary>
        private static bool Tied(Pawn p, bool history)
        {
            if (PawnUtility.EverBeenColonistOrTameAnimal(p) || PawnUtility.EverBeenQuestLodger(p)) return true;
            if (p.relations == null) return false;
            // Partners too (FamilyByBlood leaves out a colonist's spouse or lover).
            foreach (DirectPawnRelation r in p.relations.DirectRelations)
                if (r.otherPawn != null && Knows(r.otherPawn, history)) return true;
            foreach (Pawn kin in p.relations.FamilyByBlood)
                // Not everSeenByPlayer: vanilla sets it on every faction leader, and heirs are often kin of former ones.
                if (kin != null && Knows(kin, history)) return true;
            return false;
        }

        /// <summary>
        /// This relative ties a ruler to the colony: a colonist, a prisoner, a known figure, and in play anyone on a map. Not in history: who stands on the map before the landing
        /// (an ancient in a casket, a wanderer) differs from run to run of one seed, and would decide which rulers may die.
        /// </summary>
        private static bool Knows(Pawn kin, bool history) => kin.IsColonist || kin.IsPrisonerOfColony || (kin.Spawned && !history) || Figures.Of(kin) != null;

        internal static string DisplayName(Pawn leader) => leader?.Name?.ToStringFull ?? leader?.LabelShort;

        /// <summary>", of House Vane (3rd of the line)"; the founder is "founder of House Vane". Empty for one who only holds the seat for the heir.</summary>
        public static string HouseLabel(FactionState fs) => fs.house == null || fs.faction?.leader?.Name is not NameTriple { IsValid: true }
            || Wards.CalledHeir(fs) != null ? ""
            : ", " + (fs.houseGenerations >= 2 ? "LW_Ruler_House".Translate(fs.house, Find.ActiveLanguageWorker.OrdinalNumber(fs.houseGenerations)) : "LW_Ruler_HouseFounder".Translate(fs.house)).Resolve();

        /// <summary>Faction leader changed (or seen for the first time): roll the newcomer's temperament and goal.</summary>
        public static void Notify_Leader(LivingWorldComponent comp, FactionState fs, Pawn leader, bool succession, bool newHouse = false)
        {
            if (leader == null || fs.rulerThingId == leader.thingIDNumber) return;
            fs.rulerThingId = leader.thingIDNumber;
            fs.rulerAgeDays = -1; // a new ruler's age is read at first sight
            fs.rulerAgeAnchorTick = FactionState.Never;
            fs.rulerRollTick = FactionState.Never;
            fs.rulerFriends.Clear(); // a new ruler knows nobody at the colony
            if (Testing.DeterminismLog.Probe) Log.Message($"[LivingWorld:detroll] fid={fs.factionId} seed={TraitSeed(fs, leader)} now={SimClock.Now} t={Find.TickManager.TicksGame} off={SimClock.Offset}");
            RollTraits(fs, leader);
            fs.goal = RulerGoalKind.Hold; // the successor's choice is not dampened by the predecessor's goal
            ChooseGoal(comp, fs, out WhyDraft why);
            // First seen (old save, new faction): only a vow against the colony is worth telling.
            if (!succession && !InvolvesPlayer(fs)) return;
            Faction f = fs.faction;
            ChronicleEventDef def = LWChronicleDefOf.LW_RulerVow;
            why.Commit(comp.chronicle.Record(def, def.text.Formatted(DisplayName(leader).Named("NAME"), f.LeaderTitle.Named("TITLE"), f.Name.Named("FACTION"),
                TraitsLabel(fs).Named("TRAITS"), GoalLabel(comp, fs).Named("GOAL")).Resolve(), f, comp.FactionById(fs.goalTargetId), silent: !InvolvesPlayer(fs)));
            if (succession) TrySuccessionWar(comp, fs, newHouse);
        }

        /// <summary>A faction that has just come into being (rebels, newcomers): its ruler's temperament and goal now.</summary>
        public static void InitNewFaction(LivingWorldComponent comp, Faction f)
        {
            FactionState fs = comp.StateFor(f);
            if (fs == null || f.leader == null) return;
            fs.lastLeaderThingId = f.leader.thingIDNumber;
            fs.lastLeaderName = DisplayName(f.leader);
            Succeed(fs, f.leader, succession: false);
            Notify_Leader(comp, fs, f.leader, succession: false);
        }

        /// <summary>
        /// After a load: a faction whose ruler is gone from the save (their pawn was destroyed, so the reference was saved as none) gets one
        /// through vanilla's pick. Nothing happened in the world: no letter, no succession, no new house to tell. Only a faction that had a
        /// ruler here: one that never had may be another mod's, without a leader on purpose.
        /// </summary>
        internal static void RepairMissingLeaders(LivingWorldComponent comp)
        {
            if (!LivingWorldStartup.SimulationReady || SimClock.InHistory || !comp.historyDone || comp.historyFailed) return;
            for (int i = 0; i < comp.factionStates.Count; i++) // by index: making a pawn may add a state
            {
                FactionState fs = comp.factionStates[i];
                Faction f = fs?.faction;
                if (f == null || f.leader != null || f.defeated || fs.rulerThingId < 0 || !FactionState.IsSimulated(f)) continue;
                string house = fs.house;
                int houseId = fs.lw_houseId;
                fs.house = null; // keeps Patch_Faction_TryGenerateNewLeader_Houses out: it would make this a succession
                // Seeded: the same save gives the same leader, and the load leaves the shared stream where it was.
                Rand.PushState(Gen.HashCombineInt(f.loadID * 7919 + f.randomKey, Gen.HashCombineInt(fs.rulerThingId, Find.TickManager.TicksGame)));
                try
                {
                    f.TryGenerateNewLeader();
                }
                catch (System.Exception e)
                {
                    LWLog.Warning($"no new leader for {f.Name}: {e}");
                }
                finally
                {
                    Rand.PopState();
                }
                if (f.leader == null)
                {
                    fs.house = house;
                    LWLog.Message($"{f.Name} has no leader in this save, and none could be made");
                    continue;
                }
                // The daily check takes the newcomer for a ruler seen for the first time: a temperament and a goal, no succession entry.
                fs.lastLeaderThingId = f.leader.thingIDNumber;
                fs.lastLeaderName = DisplayName(f.leader);
                fs.pendingNewHouse = false;
                fs.pendingOldHouse = null;
                fs.pendingOldGenerations = 0;
                fs.pendingOutgoing = fs.pendingIncoming = null;
                Succeed(fs, f.leader, succession: false);
                if (house != null && fs.house == house) fs.lw_houseId = houseId;
                LWLog.Message($"{f.Name} had no leader in this save: {fs.lastLeaderName ?? f.leader.LabelShort} leads it now");
            }
        }

        private static bool InvolvesPlayer(FactionState fs) => fs.goalTargetId == Faction.OfPlayer.loadID;

        /// <summary>
        /// The seed of a ruler's temperament: the faction (as in FactionState.RollTraits), the accession tick and the ruler's
        /// name. Not the thingIDNumber: that counter is shared with every thing the game makes, so the same ruler got other
        /// traits, hence another goal, in another run of the same seed.
        /// </summary>
        internal static int TraitSeed(FactionState fs, Pawn leader)
        {
            int faction = fs.factionId * 7919 + (fs.faction?.randomKey ?? 0);
            int name = GenText.StableStringHash(leader.Name?.ToStringFull ?? "");
            return Gen.HashCombineInt(Gen.HashCombineInt(faction, SimClock.Now), name ^ 0x4C575254);
        }

        private static void RollTraits(FactionState fs, Pawn leader)
        {
            fs.rulerTraits.Clear();
            Rand.PushState(TraitSeed(fs, leader));
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    var candidates = new List<RulerTraitDef>();
                    foreach (RulerTraitDef t in DefDatabase<RulerTraitDef>.AllDefsListForReading)
                    {
                        if (fs.rulerTraits.Contains(t)) continue;
                        bool clash = false;
                        foreach (RulerTraitDef have in fs.rulerTraits)
                            if (have.conflictsWith.Contains(t) || t.conflictsWith.Contains(have)) clash = true;
                        if (!clash) candidates.Add(t);
                    }
                    if (candidates.TryRandomElementByWeight(t => t.commonality, out RulerTraitDef pick)) fs.rulerTraits.Add(pick);
                }
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static float GoalWeight(FactionState fs, System.Func<RulerTraitDef, float> pick)
        {
            float w = 1f;
            foreach (RulerTraitDef t in fs.rulerTraits) w *= pick(t);
            return w;
        }

        /// <summary>How many times stronger a ruler is than the prey before a weaker one tempts no more.</summary>
        private const float PreyRatioCap = 2.5f;

        /// <summary>The other rulers who mean to conquer this people or to avenge themselves on it.</summary>
        internal static int Hunters(LivingWorldComponent comp, FactionState besides, Faction prey)
        {
            int n = 0;
            foreach (FactionState x in comp.factionStates)
                if (x != besides && x.faction is { defeated: false } && x.GoalAgainst(prey)) n++;
            return n;
        }

        /// <summary>What the ruler sets out to do, from temperament and situation.</summary>
        public static void ChooseGoal(LivingWorldComponent comp, FactionState fs) => ChooseGoal(comp, fs, out _);

        /// <summary>As above, and the Why? of the pick (Story/Why.cs): the input behind the pick, then the temperament that weighed it; the inputs that were not picked are no reason and are left out. The caller commits it with the entry that tells of the goal, or drops it when nothing is told.</summary>
        /// <param name="givenUp">The goal the ruler still has was just given up: the same one is not the next.</param>
        internal static void ChooseGoal(LivingWorldComponent comp, FactionState fs, out WhyDraft why, bool givenUp = false)
        {
            RulerGoalKind previous = fs.goal;
            int previousTarget = fs.goalTargetId;
            fs.goalSince = SimClock.Now;
            fs.goalProgress = 0;
            fs.goalTargetId = -1;
            Faction f = fs.faction;
            // Candidates: the faction with the worst grudge (vengeance), a weaker hostile neighbour (conquest).
            Faction grudgeTarget = null;
            Grievance worstGrievance = null;
            float worst = 15f;
            foreach (Grievance g in fs.grievances)
                if (g.amount > worst && comp.FactionById(g.otherFactionId) is Faction o && !o.defeated && (o.IsPlayer || comp.StateFor(o)?.settlements.Count > 0))
                {
                    worst = g.amount;
                    grudgeTarget = o;
                    worstGrievance = g;
                }
            Faction prey = null;
            float bestRatio = 0f, bestShare = 0f;
            foreach (FactionState o in comp.factionStates)
            {
                if (o == fs || o.faction == null || o.faction.defeated || o.settlements.Count == 0 || !f.HostileTo(o.faction)) continue;
                float ratio = (fs.strength + 1f) / (o.strength + 1f);
                if (ratio <= 1.2f) continue;
                // Every ruler who is already after them leaves less of the prize: not all go for the one weakest people. Beyond PreyRatioCap weaker is no more
                // tempting (a hamlet would outweigh any crowd); it only decides between two that are equal.
                float share = Mathf.Min(PreyRatioCap, ratio) / (1 + Hunters(comp, fs, o.faction));
                if (share > bestShare || share == bestShare && ratio > bestRatio)
                {
                    bestShare = share;
                    bestRatio = ratio;
                    prey = o.faction;
                }
            }
            // The reason travels with its option: a weak enemy that holds a claimed town stands here twice, and the Why? is that of the one drawn.
            var options = new List<(RulerGoalKind kind, Faction target, float w, WhyKind reason)>
            {
                (RulerGoalKind.Hold, null, 0.6f, WhyKind.None),
                (RulerGoalKind.Prosper, null, 1f * GoalWeight(fs, t => t.prosperWeight) * (f.def.permanentEnemy ? 0.2f : 1f), WhyKind.None),
                // Expanding needs room to found towns (Expansion's cap).
                (RulerGoalKind.Expand, null, 0.8f * GoalWeight(fs, t => t.expandWeight) * (fs.settlements.Count >= Expansion.Cap(comp, fs) - 0.5f ? 0.15f : 1f), WhyKind.None),
            };
            if (grudgeTarget != null) options.Add((RulerGoalKind.Avenge, grudgeTarget, 1.2f * GoalWeight(fs, t => t.avengeWeight) * Mathf.Min(3f, worst / 30f), WhyKind.Grudge));
            if (prey != null) options.Add((RulerGoalKind.Conquer, prey, 1f * GoalWeight(fs, t => t.conquerWeight) * (Mathf.Min(PreyRatioCap, bestRatio) - 0.5f), WhyKind.Prey));
            Faction holder = Claims.StrongestHolder(comp, fs, out int claimed);
            if (holder != null) options.Add((RulerGoalKind.Conquer, holder, Tuning.T.reclaimGoalWeight * GoalWeight(fs, t => t.conquerWeight) * Mathf.Min(2f, claimed), WhyKind.Claim));
            // A ruler who just finished (or gave up) a goal rarely takes up the same one again at once.
            float Weight((RulerGoalKind kind, Faction target, float w, WhyKind reason) o) => o.kind == previous && previous != RulerGoalKind.Hold ? o.w * 0.3f : o.w;
            if (!options.TryRandomElementByWeight(Weight, out var pick)) pick = options[0];
            // Drawn again only then: every other choice stays what it was.
            if (givenUp && GivenUp(pick))
            {
                options.RemoveAll(GivenUp);
                if (!options.TryRandomElementByWeight(Weight, out pick)) pick = options[0];
            }
            bool GivenUp((RulerGoalKind kind, Faction target, float w, WhyKind reason) o) => o.kind == previous && (o.target?.loadID ?? -1) == previousTarget;
            fs.goal = pick.kind;
            fs.goalTargetId = pick.target?.loadID ?? -1;
            if (holder != null && pick.kind == RulerGoalKind.Conquer && pick.target == holder) Claims.StatGoals++;
            // The Why?: written after the draw, from the inputs above; the fact behind the pick, then the temperament. Reads only.
            WhyDraft draft = Why.Begin();
            if (pick.reason == WhyKind.Grudge) draft.Add(WhyKind.Grudge, grudgeTarget.loadID, worstGrievance.sinceTicks, worst, worstGrievance.reason);
            else if (pick.reason == WhyKind.Claim) draft.Add(WhyKind.Claim, holder.loadID, v: claimed);
            else if (pick.reason == WhyKind.Prey) draft.Add(WhyKind.Prey, prey.loadID, v: bestRatio);
            if (fs.rulerTraits.Count > 0) draft.Add(WhyKind.Temperament, name: TraitsLabel(fs));
            why = draft;
        }

        /// <summary>Daily: goals are reached, become moot, or are given up after a while.</summary>
        public static void DailyCheck(LivingWorldComponent comp, FactionState fs)
        {
            if (fs.faction?.leader == null) return;
            if (fs.goal == RulerGoalKind.Hold)
            {
                // A ruler content to hold looks around again every half year (new grudges, weaker neighbours).
                if ((long)SimClock.Now - fs.goalSince > GenDate.TicksPerYear / 2) NewGoal(comp, fs);
                return;
            }
            Faction target = comp.FactionById(fs.goalTargetId);
            bool targeted = fs.goal == RulerGoalKind.Conquer || fs.goal == RulerGoalKind.Avenge;
            if (targeted && (target == null || target.defeated))
            {
                Finish(comp, fs, achieved: target != null && fs.goalProgress > 0);
                return;
            }
            if (fs.goal == RulerGoalKind.Conquer && fs.goalProgress >= ConquestTowns)
            {
                Finish(comp, fs, achieved: true);
                return;
            }
            // Vengeance on the colony: now and then the ruler sends warriors (through the storyteller's queue, capped).
            if (fs.goal == RulerGoalKind.Avenge && target != null && target.IsPlayer && !SimClock.InHistory && fs.faction.HostileTo(Faction.OfPlayer)
                && Neighbourhood.Home is Map home && Rand.Chance(1f / 30f) && Bridge.NearestSettlement(fs.faction, home.Tile) is Settlement from)
            {
                if (Revenge.Schedule(fs.faction, from.ID, -1))
                {
                    fs.goalProgress++;
                    Revenge.MarkVow(fs.goalSince, DisplayName(fs.faction.leader)); // the Why? of the raid: the vow it serves, as it stands now
                }
            }
                        if ((long)SimClock.Now - fs.goalSince > GenDate.TicksPerYear * GoalYears) Finish(comp, fs, achieved: fs.goal == RulerGoalKind.Prosper && fs.treasury > 2000f && AverageProsperity(fs) > 0.55f
                                                                                                      || fs.goal == RulerGoalKind.Expand && fs.goalProgress > 0
                                                                                                      || fs.goal == RulerGoalKind.Avenge && fs.goalProgress >= ConquestTowns);
        }

        private static float AverageProsperity(FactionState fs)
        {
            float sum = 0f;
            foreach (CompSettlementLife s in fs.settlements) sum += s.prosperity;
            return fs.settlements.Count == 0 ? 0f : sum / fs.settlements.Count;
        }

        private static void Finish(LivingWorldComponent comp, FactionState fs, bool achieved)
        {
            Faction f = fs.faction;
            Pawn leader = f.leader;
            Faction target = comp.FactionById(fs.goalTargetId);
            ChronicleEventDef def = achieved ? LWChronicleDefOf.LW_RulerGoalDone : LWChronicleDefOf.LW_RulerGoalAbandoned;
            comp.chronicle.Record(def, def.text.Formatted(DisplayName(leader).Named("NAME"), f.LeaderTitle.Named("TITLE"), f.Name.Named("FACTION"),
                GoalLabel(comp, fs).Named("GOAL")).Resolve(), f, target, silent: !InvolvesPlayer(fs));
            if (achieved) fs.warWeariness = Mathf.Clamp01(fs.warWeariness - 0.15f);
            NewGoal(comp, fs, givenUp: !achieved);
        }

        /// <summary>A sitting ruler picks a new goal; a real one (not "hold") is told in the chronicle.</summary>
        private static void NewGoal(LivingWorldComponent comp, FactionState fs, bool givenUp = false)
        {
            ChooseGoal(comp, fs, out WhyDraft why, givenUp);
            if (fs.goal == RulerGoalKind.Hold) return;
            Faction f = fs.faction;
            ChronicleEventDef def = LWChronicleDefOf.LW_RulerNewGoal;
            why.Commit(comp.chronicle.Record(def, def.text.Formatted(DisplayName(f.leader).Named("NAME"), f.LeaderTitle.Named("TITLE"), f.Name.Named("FACTION"),
                GoalLabel(comp, fs).Named("GOAL")).Resolve(), f, comp.FactionById(fs.goalTargetId), silent: !InvolvesPlayer(fs) && !NearColony(fs)));
        }

        /// <summary>The faction has a town within the colony's neighbourhood: its rulers' aims matter to the player.</summary>
        private static bool NearColony(FactionState fs)
        {
            if (SimClock.InHistory || Neighbourhood.Home is not Map home) return false;
            float r = Neighbourhood.Radius(home.Tile, Neighbours.Range);
            foreach (CompSettlementLife s in fs.settlements)
                if (s.Active && Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile) <= r) return true;
            return false;
        }

        /// <summary>A settlement changed hands: progress for a conqueror sworn against the loser.</summary>
        public static void Notify_Captured(LivingWorldComponent comp, Faction conqueror, Faction loser)
        {
            FactionState fs = comp?.StateFor(conqueror);
            if (fs != null && loser != null && fs.GoalAgainst(loser)) fs.goalProgress++;
        }

        /// <summary>Settlers founded a town: progress for an expanding ruler.</summary>
        public static void Notify_Founded(LivingWorldComponent comp, Faction f)
        {
            FactionState fs = comp?.StateFor(f);
            if (fs != null && fs.goal == RulerGoalKind.Expand) fs.goalProgress++;
        }

        /// <summary>A big, restless faction may not accept the new ruler: a rival claimant takes a town and splits off.</summary>
        private static void TrySuccessionWar(LivingWorldComponent comp, FactionState fs, bool newHouse)
        {
            if (!LivingWorldMod.Settings.allowConquest) return;
            int towns = Rebellion.OwnedTownCount(fs);
            if (towns < 6 || !Rebellion.CanSplit(fs.faction.def) || !Rebellion.CanRise(comp)) return;
            CompSettlementLife restless = null;
            float unrest = 0f;
            Settlement capital = SettlementOps.CapitalOf(fs.faction);
            foreach (CompSettlementLife s in fs.settlements)
            {
                if (!Rebellion.OwnedTown(s, fs.faction) || s.Settlement == capital || SettlementOps.Protected(s.Settlement) || !SettlementOps.CanFall(s.Settlement)) continue;
                unrest += s.unrest;
                if (restless == null || s.unrest > restless.unrest) restless = s;
            }
            unrest /= towns;
            // A new house on the throne finds fewer towns willing to accept it.
            if (restless == null || !Rand.Chance(Mathf.Clamp01((unrest - 0.15f) * 1.5f * (newHouse ? 2f : 1f)))) return;
            if (newHouse && fs.pendingOldHouse != null)
                Rebellion.Secede(comp, restless, fs.faction, "LW_WarCause_Usurper".Translate(fs.pendingOldHouse, fs.house).Resolve(), fs.pendingOldHouse, fs.pendingOldGenerations);
            else Rebellion.Secede(comp, restless, fs.faction, "LW_WarCause_Succession".Translate().Resolve());
        }

        public static string TraitsLabel(FactionState fs)
        {
            var labels = new List<string>();
            foreach (RulerTraitDef t in fs.rulerTraits) labels.Add(t.label);
            return labels.Count == 0 ? "?" : string.Join(", ", labels);
        }

        public static string GoalLabel(LivingWorldComponent comp, FactionState fs)
        {
            Faction target = comp.FactionById(fs.goalTargetId);
            string name = target == null ? "?" : target.IsPlayer ? (string)"LW_Ruler_TheColony".Translate(target.Name) : target.Name;
            bool reclaim = fs.goal == RulerGoalKind.Conquer && target != null && !target.IsPlayer && Claims.CountNow(comp, fs.faction, target) > 0;
            return (reclaim ? "LW_RulerGoal_Reclaim" : "LW_RulerGoal_" + fs.goal).Translate(name).Resolve();
        }

        /// <summary>"Queen: Name, of House X, was raised with you — ambitious, cruel; wants to conquer Y" (null without a leader); a ruler not yet rolled has only title and name.</summary>
        public static string Line(LivingWorldComponent comp, FactionState fs)
        {
            Faction f = fs.faction;
            if (f?.leader == null) return null;
            string raised = Oaths.RaisedRuler(comp, fs) ? ", " + "LW_Ruler_Raised".Translate().Resolve() : "";
            return fs.rulerTraits.Count > 0
                ? "LW_Ruler_Line".Translate(f.LeaderTitle.CapitalizeFirst().Named("TITLE"), (DisplayName(f.leader) + HouseLabel(fs) + raised).Named("NAME"), TraitsLabel(fs).Named("TRAITS"),
                    GoalLabel(comp, fs).Named("GOAL")).Resolve()
                : $"{f.LeaderTitle.CapitalizeFirst()}: {DisplayName(f.leader)}{raised}";
        }
    }

    /// <summary>The ruling house is decided when vanilla picks a new leader, so its letter already names the heir rightly.</summary>
    [HarmonyLib.HarmonyPatch(typeof(Faction), nameof(Faction.TryGenerateNewLeader))]
    public static class Patch_Faction_TryGenerateNewLeader_Houses
    {
        /// <summary>The faction's world pawns the player had seen before vanilla marks its new leader as seen (a reused pawn is known).</summary>
        public static void Prefix(Faction __instance, out HashSet<Pawn> __state)
        {
            __state = null;
            if (LivingWorldComponent.Instance?.ExistingStateFor(__instance) is not { house: not null }) return;
            __state = new HashSet<Pawn>();
            foreach (Pawn p in Find.WorldPawns.AllPawnsAlive)
                if (p.Faction == __instance && p.relations != null && p.relations.everSeenByPlayer) __state.Add(p);
        }

        public static void Postfix(Faction __instance, bool __result, HashSet<Pawn> __state)
        {
            if (__state == null || (!__result && Rulers.DeathLeader == null) || __instance == null
                || LivingWorldComponent.Instance?.ExistingStateFor(__instance) is not FactionState fs || fs.house == null) return;
            try
            {
                if (Wards.HoldSeat(fs)) return;
                bool knownBefore = __instance.leader != null && __state.Contains(__instance.leader);
                bool? houseRoll = Houses.PreferHeir(__instance, fs, knownBefore);
                if (__instance.leader != null)
                    Rulers.Succeed(fs, __instance.leader, succession: true, knownBefore: knownBefore, houseRoll: houseRoll);
            }
            catch (System.Exception e)
            {
                LWLog.Error("ruling house: " + e);
            }
        }
    }

    [HarmonyLib.HarmonyPatch]
    public static class Patch_Faction_LeaderReplacement_Houses
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
        [
            HarmonyLib.AccessTools.DeclaredMethod(typeof(Faction), nameof(Faction.Notify_LeaderDied)),
            HarmonyLib.AccessTools.DeclaredMethod(typeof(Faction), nameof(Faction.Notify_LeaderLost))
        ];

        public static void Prefix(Faction __instance, out Pawn __state)
        {
            __state = Rulers.DeathLeader;
            Rulers.DeathLeader = __instance.leader;
        }

        public static System.Exception Finalizer(Pawn __state, System.Exception __exception)
        {
            Rulers.DeathLeader = __state;
            return __exception;
        }
    }
}
