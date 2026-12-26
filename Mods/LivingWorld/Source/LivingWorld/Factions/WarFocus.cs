using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>One retained event of a focused war: the chronicle entry that records it and where it happened. The
    /// target is resolved when the player clicks it (never cached), so a despawned object or a pruned record can
    /// never be jumped to on stale evidence.</summary>
    internal readonly record struct FocusEvent(int chronicleId, int ticksAbs, string defName, string text, string placeName, int worldObjectId, PlanetTile tile);

    /// <summary>A uniquely attributable arms deal and its later attack counts.</summary>
    internal readonly record struct ArmsChain(ChronicleEntry deal, int held, int plundered, int captured);

    /// <summary>
    /// What the world retains about one war (<see cref="War"/>), read off the records that exist and nothing else. Pure
    /// read: no RNG, no ids, no component mutation, no save keys. The timeline holds exactly this war's own records —
    /// its declaration by id, and the entries that name it as their cause and belong to its own two peoples inside its
    /// window; the pair order never names a declarer, and an ending is shown only for a war that ended.
    /// </summary>
    internal sealed class WarFocus
    {
        /// <summary>The events of this war in order, by (tick, id): the entries that name it as their cause and belong
        /// to its own pair inside its window, plus its own declaration record by exact id.</summary>
        internal readonly List<FocusEvent> Timeline = new();

        /// <summary>Recorded side-armament deals that fit exactly one war, with later attacks on the same town.</summary>
        internal readonly List<ArmsChain> ArmsChains = new();

        /// <summary>Towns attacked more than once while this war ran, counted per entry, with the last tile the
        /// records place the town on (invalid when no record places it).</summary>
        internal readonly List<(int townId, string placeName, int count, PlanetTile tile)> RepeatedAttacks = new();

        /// <summary>Whether each <see cref="RepeatedAttacks"/> town is still a live object (read on every build):
        /// a gone town's row is labelled a historical location and jumps to its recorded tile only.</summary>
        internal readonly List<bool> RepeatedLive = new();

        /// <summary>The colony's own siege-breaking deeds (LW_ColonyBrokeSiege) that are positively this war's
        /// (they name this war's cause record, their attacker is one of this war's two peoples, their tick falls
        /// inside its window); a deed several surviving wars sharing the cause could claim is suppressed for all.</summary>
        internal readonly List<FocusEvent> ReliefDeeds = new();

        /// <summary>The town the war's own cause record names, -1 when that record places no town. A first attack is
        /// never a cause: the recorded cause is the only source.</summary>
        internal int CauseTownId = -1;

        /// <summary>Who wants the cause town back (<see cref="Claims.ClaimantOf"/>), -1 when no documented dispute
        /// exists. Read live on every build: toggling reclaim wars changes it at once.</summary>
        internal int ClaimantId = -1;

        /// <summary>Who holds the cause town now, authoritative (-1 when the town is gone), read live and separately
        /// from the claim: the claim beside it is never the owner.</summary>
        internal int OwnerId = -1;

        /// <summary>Sieges the colony is credited for breaking in this war: one row per ledger entry, a resumed
        /// siege stands on its own because the ledger counts credits, not continuations. Keyed by war id, so an ally
        /// sharing the cause never inherits them.</summary>
        internal readonly List<int> Reliefs = new();

        /// <summary>The battles the war record counts, and the settlement attacks the retained timeline shows: the gap
        /// line describes the difference between the two counters, never an absence.</summary>
        internal int WarBattles, RecordedAttacks;

        /// <summary>Whether an end account (a peace or an end entry at the war's close) survived. Only meaningful for
        /// a war that ended.</summary>
        internal bool HasEndAccount;

        /// <summary>The towns the war's own records date a change of hands on, the cause town excluded:
        /// their live holder is read by the captured town's id beside the claim block.</summary>
        internal readonly List<int> DatedTownIds = new();

        /// <summary>Each <see cref="DatedTownIds"/> town with its live holder (-1 when the town is gone) and the
        /// place the live object bears now; rebuilt on every build, never cached.</summary>
        internal readonly List<(int townId, int ownerId, string place)> DatedOwners = new();

        private static readonly Page_Wars endings = new();

        // Cache: one war at a time. The retained data is keyed by the war's identity and by the source and revision of
        // the log and the credit ledger (an in-place count change moves the ledger's total even at the same length);
        // the live inputs are never cached (see RefreshLive).
        private static readonly System.WeakReference<LivingWorldComponent> cachedComp = new(null);
        private static readonly System.WeakReference<ChronicleLog> cachedLog = new(null);
        private static readonly System.WeakReference<List<SiegeCredit>> cachedCredits = new(null);
        private static int cachedWarId = -1, cachedBattles = -1, cachedCause = -2, cachedStart = -1, cachedEnd = -1;
        private static bool cachedEnded;
        private static int cachedLogRevision = -1, cachedCreditSum = -1, cachedCauseShare = -1;
        private static int cachedWarShape;
        private static WarFocus cached;
        // The live cause-town lookup, cached by world revision and world identity (a strong World reference would
        // root the last world across saves): a raze does not move RemovalRevision (SettlementOps.Raze), so a cached
        // target can be a destroyed settlement — that is a miss, and the scan re-reads the world.
        private static int cachedLiveTownId = -2, cachedLiveRevision = -1;
        private static readonly System.WeakReference<World> cachedLiveWorld = new(null);
        private static bool cachedLiveMiss;
        private static System.WeakReference<WorldObject> cachedLiveTown = new(null);

        /// <summary>Forgets the one cached war (the feature checks read the same records twice on purpose).</summary>
        internal static void ResetCacheForTests()
        {
            cachedComp.SetTarget(null);
            cachedLog.SetTarget(null);
            cachedCredits.SetTarget(null);
            cachedWarId = -1;
            cachedBattles = -1;
            cachedCause = -2;
            cachedStart = -1;
            cachedEnd = -1;
            cachedEnded = false;
            cachedLogRevision = -1;
            cachedCreditSum = -1;
            cachedCauseShare = -1;
            cachedWarShape = 0;
            cachedLiveTownId = -2;
            cachedLiveRevision = -1;
            cachedLiveWorld.SetTarget(null);
            cachedLiveMiss = false;
            cachedLiveTown.SetTarget(null);
            cached = null;
        }

        /// <summary>The focus of one war, built from the records alone; the live inputs are refreshed on every call,
        /// cached or not.</summary>
        internal static WarFocus Build(LivingWorldComponent comp, War w)
        {
            if (comp?.wars == null || w == null) return null;
            ChronicleLog log = comp.chronicle;
            List<SiegeCredit> credits = comp.siegeCredits;
            int creditSum = 0;
            if (credits != null)
                foreach (SiegeCredit c in credits)
                    if (c != null) creditSum += c.count;
            int revision = log?.Revision ?? -1;
            int causeShare = 0;
            int warShape = w.id * 31 + w.chronicleId * 17 + w.factionA * 7 + w.factionB;
            foreach (War other in comp.wars)
            {
                if (other != null && other.chronicleId == w.chronicleId) causeShare++;
                if (other == null) warShape = warShape * 31 + 1;
                else
                {
                    warShape = warShape * 31 + other.id;
                    warShape = warShape * 31 + other.chronicleId;
                    warShape = warShape * 31 + other.factionA;
                    warShape = warShape * 31 + other.factionB;
                    warShape = warShape * 31 + other.startTicks;
                    warShape = warShape * 31 + other.endTicks;
                    warShape = warShape * 31 + (other.ended ? 1 : 0);
                }
            }
            bool hit = w.id >= 0 && cached != null && cachedComp.TryGetTarget(out LivingWorldComponent cachedRef) && ReferenceEquals(cachedRef, comp)
                && cachedWarId == w.id && cachedBattles == w.battles && cachedCause == w.chronicleId
                && cachedStart == w.startTicks && cachedEnd == w.endTicks && cachedEnded == w.ended
                && cachedLogRevision == revision && cachedWarShape == warShape
                && cachedLog.TryGetTarget(out ChronicleLog cl) && ReferenceEquals(cl, log)
                && cachedCredits.TryGetTarget(out List<SiegeCredit> cr) && ReferenceEquals(cr, credits)
                && cachedCreditSum == creditSum && cachedCauseShare == causeShare;
            WarFocus focus;
            if (hit) focus = cached;
            else
            {
                focus = BuildFresh(comp, w, log, credits);
                cachedComp.SetTarget(comp);
                cachedLog.SetTarget(log);
                cachedCredits.SetTarget(credits);
                cachedWarId = w.id;
                cachedBattles = w.battles;
                cachedCause = w.chronicleId;
                cachedStart = w.startTicks;
                cachedEnd = w.endTicks;
                cachedEnded = w.ended;
                cachedLogRevision = revision;
                cachedCreditSum = creditSum;
                cachedCauseShare = causeShare;
                cachedWarShape = warShape;
                cached = focus;
            }
            focus.RefreshLive(comp);
            return focus;
        }

        private static WarFocus BuildFresh(LivingWorldComponent comp, War w, ChronicleLog log, List<SiegeCredit> credits)
        {
            var focus = new WarFocus { WarBattles = w.battles };
            bool joined = FactionProfile.IsJoinWar(comp, w);
            (long from, long to) = Window(w);
            int successorId = SuccessorWarId(comp, w);
            var seen = new HashSet<int>();
            void Add(ChronicleEntry e)
            {
                if (e == null || !seen.Add(e.id)) return;
                focus.Timeline.Add(new FocusEvent(e.id, e.ticksAbs, e.defName, e.text, e.placeName, e.worldObjectId, e.tile));
            }
            if (log?.entries is { } entries)
                foreach (ChronicleEntry e in entries)
                    if (IsOwnRecord(e, w, joined, from, to, successorId)) Add(e);
            focus.Timeline.Sort((a, b) => a.ticksAbs != b.ticksAbs ? a.ticksAbs.CompareTo(b.ticksAbs) : a.chronicleId.CompareTo(b.chronicleId));
            foreach (FocusEvent e in focus.Timeline)
                if (IsAttack(e.defName)) focus.RecordedAttacks++;

            // Repeated attacks at one town, counted per entry; the town is the place the war's own events name.
            var attacks = new Dictionary<int, (string place, int count)>();
            var lastTiles = new Dictionary<int, PlanetTile>();
            foreach (FocusEvent e in focus.Timeline)
            {
                if (!IsAttack(e.defName) || e.worldObjectId < 0) continue;
                var (place, count) = attacks.TryGetValue(e.worldObjectId, out var known) ? known : (e.placeName, 0);
                attacks[e.worldObjectId] = (place.NullOrEmpty() ? e.placeName : place, count + 1);
                // The last tile the records place the town on: when the town object is gone the row still has a
                // recorded place to show (place-only evidence after a raze or a rebuild), never an invented one.
                if (e.tile.Valid) lastTiles[e.worldObjectId] = e.tile;
            }
            foreach ((int townId, var known) in attacks)
                if (known.count >= 2) focus.RepeatedAttacks.Add((townId, known.place, known.count,
                    lastTiles.TryGetValue(townId, out PlanetTile t) ? t : PlanetTile.Invalid));
            focus.RepeatedAttacks.Sort((a, b) => b.count != a.count ? b.count.CompareTo(a.count) : a.townId.CompareTo(b.townId));
            for (int i = 0; i < focus.RepeatedAttacks.Count; i++) focus.RepeatedLive.Add(false);

            // The cause town is what the war's own cause record names, by exact id: never the first attack.
            if (w.chronicleId >= 0 && log?.Get(w.chronicleId) is { } cause && cause.worldObjectId >= 0)
                focus.CauseTownId = cause.worldObjectId;

            // The towns the records date a change of hands on: the cause town keeps the claim-and-owner block,
            // every other dated town gets its live holder by the captured town's id.
            var dated = new HashSet<int>();
            foreach (FocusEvent e in focus.Timeline)
                if (ChangesHands(e.defName) && e.worldObjectId >= 0) dated.Add(e.worldObjectId);
            foreach (int townId in dated)
                if (townId != focus.CauseTownId) focus.DatedTownIds.Add(townId);
            focus.DatedTownIds.Sort();

            // Credited relief: the ledger's own entries for this war, one row each, keyed by war id.
            if (credits != null)
                foreach (SiegeCredit credit in credits)
                    if (credit != null && credit.warId == w.id && credit.count > 0) focus.Reliefs.Add(credit.count);

            // The colony's siege-breaking deeds naming this cause: a deed is this war's row only with positive
            // evidence (attacker one of this war's two peoples, tick inside the window), never when another
            // surviving war sharing the cause matches it the same way (pruning a partner would hand its deed over).
            if (w.chronicleId >= 0 && log?.entries is { } deedEntries)
                foreach (ChronicleEntry e in deedEntries)
                    if (e != null && e.defName == "LW_ColonyBrokeSiege" && e.causeId == w.chronicleId
                        && DeedIsOwnEvidence(comp, w, e, from, to))
                        focus.ReliefDeeds.Add(new FocusEvent(e.id, e.ticksAbs, e.defName, e.text, e.placeName, e.worldObjectId, e.tile));
            focus.ReliefDeeds.Sort((a, b) => a.ticksAbs != b.ticksAbs ? a.ticksAbs.CompareTo(b.ticksAbs) : a.chronicleId.CompareTo(b.chronicleId));

            if (w.id >= 0) BuildArmsChains(comp, w, log, focus);
            focus.HasEndAccount = w.ended && endings.ReadEnding(w).account != null;
            return focus;
        }

        /// <summary>The war's own window in absolute ticks: from its start to its end (or now, while it runs).</summary>
        internal static (long from, long to) Window(War w)
        {
            long offset = (long)SimClock.TicksAbs - SimClock.Now;
            return (w.startTicks + offset, (w.ended ? w.endTicks : SimClock.Now) + offset);
        }

        /// <summary>Whether this entry belongs to this war and no other: it names the war as its cause and belongs to
        /// the war's own pair inside the window, or it is the war's own record by exact id. At a shared boundary the
        /// split is by entry id, never by tick alone: an opening-tick entry predates this war, a closing-tick entry
        /// may be the successor's (<see cref="SuccessorWarId"/>), so a rematch neither inherits nor loses its own.</summary>
        internal static bool IsOwnRecord(ChronicleEntry e, War w, bool joined, long from, long to, int successorId = -1)
        {
            if (e == null || w.chronicleId < 0 || e.ticksAbs < from || e.ticksAbs > to) return false;
            if (e.causeId == w.chronicleId)
            {
                if (e.ticksAbs == from && e.id < w.id) return false;
                if (successorId > 0 && e.ticksAbs == to && e.id > successorId) return false;
                return PairMatches(e, w);
            }
            // The war's own record by exact id. A joined war never takes it, whatever its pair: the declaration is
            // the record of the war it joined.
            return e.id == w.chronicleId && !joined;
        }

        /// <summary>Whether an earlier war of this war's own pair closed on this war's opening tick under the same
        /// cause — a rematch, or a reconquest that reuses one cause record. Resolved by war id: the earlier war owns
        /// that tick, so this war reads strictly after it and never takes the closure as its own record.</summary>
        internal static bool BoundaryClosedByEarlierWar(LivingWorldComponent comp, War w)
        {
            if (comp?.wars == null || w == null || w.chronicleId < 0) return false;
            foreach (War other in comp.wars)
                if (other != null && other != w && other.id < w.id && other.ended && other.endTicks == w.startTicks
                    && other.chronicleId == w.chronicleId && w.Between(other.factionA, other.factionB))
                    return true;
            return false;
        }

        /// <summary>The id of the war opening exactly where this war closes under the same cause and pair (the
        /// successor of a shared boundary), -1 when none survives. The closing war gives up the entries recorded
        /// after it; unlike <see cref="BoundaryClosedByEarlierWar"/> it reads forward, by the successor's own id,
        /// so the split holds even after the earlier war is pruned.</summary>
        internal static int SuccessorWarId(LivingWorldComponent comp, War w)
        {
            if (comp?.wars == null || w == null || !w.ended || w.chronicleId < 0) return -1;
            int best = -1;
            foreach (War other in comp.wars)
                if (other != null && other != w && other.id > w.id && other.startTicks == w.endTicks
                    && other.chronicleId == w.chronicleId && w.Between(other.factionA, other.factionB)
                    && (best < 0 || other.id < best)) best = other.id;
            return best;
        }

        private static bool PairMatches(ChronicleEntry e, War w) =>
            e.factionA >= 0 && e.factionB >= 0 && w.Between(e.factionA, e.factionB);

        /// <summary>Whether a colony siege-breaking deed is this war's: it names the war's cause, its attacker is one of the war's
        /// peoples, its tick is inside the war's window, and no other surviving war or join with a pruned war shares it.</summary>
        private static bool DeedIsOwnEvidence(LivingWorldComponent comp, War w, ChronicleEntry e, long from, long to)
        {
            int attacker = DeedAttacker(e);
            if (attacker < 0 || !w.Involves(attacker) || e.ticksAbs < from || e.ticksAbs > to) return false;
            foreach (War other in comp.wars)
                if (other != null && other != w && other.chronicleId == w.chronicleId)
                {
                    (long oFrom, long oTo) = Window(other);
                    if (other.Involves(attacker) && e.ticksAbs >= oFrom && e.ticksAbs <= oTo) return false;
                }
            // C6: a join entry keeps its cause shared after the joined war's record is pruned. The entry names the
            // joined pair without a window (Diplomacy.DeclareWar records StartWar(ally, aggressor) under the main
            // declaration), and the deed stores player + attacker only (Sieges.Credit), so once that war is gone a
            // deed whose attacker is one of the pair matches the survivor alone yet was never attributable to it —
            // the cause stays shared while the entry exists and the deed stays suppressed (display only).
            if (comp.chronicle?.entries != null)
                foreach (ChronicleEntry j in comp.chronicle.entries)
                    if (j != null && j.defName == "LW_JoinedWar" && j.causeId == w.chronicleId
                        && (attacker == j.factionA || attacker == j.factionB) && JoinedWarPruned(comp, j))
                        return false;
            return true;
        }

        /// <summary>C6: whether no surviving war carries the join entry's pair — the joined war's record was pruned
        /// (Chronicle.Prune protects player deeds, not the join entry) and the entry is the only evidence left that
        /// the war existed.</summary>
        private static bool JoinedWarPruned(LivingWorldComponent comp, ChronicleEntry join)
        {
            if (comp.wars == null) return true;
            foreach (War o in comp.wars)
                if (o != null && o.chronicleId == join.causeId && o.Between(join.factionA, join.factionB)) return false;
            return true;
        }

        /// <summary>The attacker a colony deed names: the deed records the player and the attacker
        /// (Sieges.Credit), so it is the entry's faction that is neither the player nor absent. -1 when the deed
        /// names no single attacker — never positive evidence for a war.</summary>
        private static int DeedAttacker(ChronicleEntry e)
        {
            int player = Faction.OfPlayer != null ? Faction.OfPlayer.loadID : -1;
            int a = e.factionA >= 0 && e.factionA != player ? e.factionA : -1;
            int b = e.factionB >= 0 && e.factionB != player ? e.factionB : -1;
            return a >= 0 && b < 0 ? a : b >= 0 && a < 0 ? b : -1;
        }

        /// <summary>The live inputs, read fresh on every build: the owner straight from the settlement (independently
        /// of claim eligibility) and the documented claimant beside it, the live holder of every dated change-of-hands
        /// town by the captured town's id, and whether each repeated town is still live. The cause-town scan is cached
        /// by world revision; the rest never rebuilds the world-object index.</summary>
        private void RefreshLive(LivingWorldComponent comp)
        {
            ClaimantId = -1;
            OwnerId = -1;
            DatedOwners.Clear();
            for (int i = 0; i < RepeatedAttacks.Count; i++)
                RepeatedLive[i] = WarFocus.FindLiveObject(RepeatedAttacks[i].townId) is { Spawned: true };
            if (CauseTownId >= 0 && LiveCauseTown() is Settlement town)
            {
                OwnerId = town.Faction?.loadID ?? -1;
                if (town.GetComponent<CompSettlementLife>() is { Active: true } life) ClaimantId = Claims.ClaimantOf(life);
            }
            foreach (int townId in DatedTownIds)
                if (FindLiveObject(townId) is Settlement dated && dated.Faction != null)
                    DatedOwners.Add((townId, dated.Faction.loadID, dated.Label));
        }

        /// <summary>The live cause town, cached by world revision and world identity: a miss is cached too, so a razed
        /// town costs one scan per removal revision, not one per GUI event. A hit must be a spawned, undestroyed,
        /// matching town — a destroyed settlement is never returned, however the cache was filled.</summary>
        private Settlement LiveCauseTown()
        {
            if (CauseTownId < 0) return null;
            if (cachedLiveRevision == LivingWorldMod.RemovalRevision && cachedLiveWorld.TryGetTarget(out World liveWorld)
                && ReferenceEquals(liveWorld, Find.World) && cachedLiveTownId == CauseTownId)
            {
                if (cachedLiveMiss) return null;
                if (cachedLiveTown.TryGetTarget(out WorldObject known)
                    && known is Settlement town && town.ID == CauseTownId && town.Spawned && !town.Destroyed)
                    return town;
            }
            WorldObject found = FindLiveObject(CauseTownId);
            Settlement live = found is Settlement candidate && candidate.ID == CauseTownId
                && candidate.Spawned && !candidate.Destroyed ? candidate : null;
            cachedLiveRevision = LivingWorldMod.RemovalRevision;
            cachedLiveWorld.SetTarget(Find.World);
            cachedLiveTownId = CauseTownId;
            cachedLiveMiss = live == null;
            cachedLiveTown.SetTarget(live);
            return live;
        }

        /// <summary>The live world object with this id, by scan: unlike <see cref="LivingWorldComponent.WorldObjectById"/>
        /// it never rebuilds the index on a miss, so a dead id costs a scan and nothing else.</summary>
        internal static WorldObject FindLiveObject(int id)
        {
            if (id < 0 || Find.World == null) return null;
            foreach (WorldObject wo in Find.WorldObjects.AllWorldObjects)
                if (wo.ID == id && !wo.Destroyed) return wo;
            return null;
        }

        /// <summary>The jump target of a retained entry, resolved at click time: the live object while it is
        /// still there and layered, else the entry's historical tile while that tile is still layered. False when the
        /// entry would jump nowhere — plain text gets no action at all.</summary>
        internal static bool TryJumpTarget(int worldObjectId, PlanetTile tile, out GlobalTargetInfo target)
        {
            target = default;
            if (worldObjectId >= 0)
            {
                WorldObject wo = FindLiveObject(worldObjectId);
                if (wo != null && wo.Spawned && Territory.LayerOf(wo.Tile) != null)
                {
                    target = new GlobalTargetInfo(wo);
                    return true;
                }
            }
            if (Territory.LayerOf(tile) != null)
            {
                target = new GlobalTargetInfo(tile);
                return true;
            }
            return false;
        }

        /// <summary>A side-armament entry is one deal record; the both-sides entry is once per war, not a deal.</summary>
        internal static bool IsArmsDeal(string defName) => defName == "LW_ColonyArmedSide";

        private static bool IsArmsDeal(ChronicleEntry e) =>
            e != null && IsArmsDeal(e.defName) && e.involvesPlayer && e.id >= 0 && e.causeId >= 0
            && e.worldObjectId >= 0 && !e.placeName.NullOrEmpty()
            && e.factionA >= 0 && e.factionB >= 0 && e.factionA != e.factionB;

        private static bool IsLaterAttack(string defName) =>
            defName is "LW_AttackRepelled" or "LW_SettlementPlundered" or "LW_SettlementCaptured";

        private static bool IsLaterAttack(ChronicleEntry e) =>
            e != null && IsLaterAttack(e.defName) && e.id >= 0 && e.causeId >= 0 && e.worldObjectId >= 0
            && e.factionA >= 0 && e.factionB >= 0 && e.factionA != e.factionB;

        private static bool ArmsDealFits(ChronicleEntry e, (War war, long from, long to, int successorId) context) =>
            IsArmsDeal(e) && e.causeId == context.war.chronicleId
            && IsOwnRecord(e, context.war, false, context.from, context.to, context.successorId);

        private static bool SameFactions(ChronicleEntry a, ChronicleEntry b) =>
            (a.factionA == b.factionA && a.factionB == b.factionB)
            || (a.factionA == b.factionB && a.factionB == b.factionA);

        private static bool IsLater(ChronicleEntry deal, ChronicleEntry e) =>
            e.ticksAbs > deal.ticksAbs || e.ticksAbs == deal.ticksAbs && e.id > deal.id;

        /// <summary>Builds only deals with one exact war match; later counts use the war's own timeline and exact ids.</summary>
        private static void BuildArmsChains(LivingWorldComponent comp, War w, ChronicleLog log, WarFocus focus)
        {
            if (log?.entries == null || w.chronicleId < 0) return;
            bool hasDeal = false;
            foreach (FocusEvent e in focus.Timeline)
                if (IsArmsDeal(e.defName)) { hasDeal = true; break; }
            if (!hasDeal) return;
            var records = new Dictionary<int, ChronicleEntry>();
            foreach (ChronicleEntry e in log.entries)
                if (e != null && !records.ContainsKey(e.id)) records.Add(e.id, e);

            var contexts = new List<(War war, long from, long to, int successorId)>();
            foreach (War other in comp.wars)
            {
                if (other == null || other.chronicleId < 0) continue;
                (long from, long to) = Window(other);
                contexts.Add((other, from, to, SuccessorWarId(comp, other)));
            }

            var laterByTown = new Dictionary<int, List<ChronicleEntry>>();
            foreach (FocusEvent own in focus.Timeline)
            {
                if (!IsLaterAttack(own.defName) || own.worldObjectId < 0) continue;
                if (!records.TryGetValue(own.chronicleId, out ChronicleEntry e)) continue;
                if (e.defName != own.defName || !IsLaterAttack(e) || e.causeId != w.chronicleId
                    || e.worldObjectId != own.worldObjectId || !w.Between(e.factionA, e.factionB)) continue;
                if (!laterByTown.TryGetValue(own.worldObjectId, out List<ChronicleEntry> later))
                    laterByTown[own.worldObjectId] = later = new List<ChronicleEntry>();
                later.Add(e);
            }

            foreach (FocusEvent own in focus.Timeline)
            {
                if (!IsArmsDeal(own.defName)) continue;
                if (!records.TryGetValue(own.chronicleId, out ChronicleEntry deal)) continue;
                if (deal.defName != own.defName || !IsArmsDeal(deal)) continue;
                int matches = 0;
                War matched = null;
                foreach (var context in contexts)
                    if (ArmsDealFits(deal, context))
                    {
                        matches++;
                        matched = context.war;
                    }
                if (matches != 1 || matched != w) continue;

                int held = 0, plundered = 0, captured = 0;
                if (laterByTown.TryGetValue(deal.worldObjectId, out List<ChronicleEntry> later))
                    foreach (ChronicleEntry e in later)
                    {
                        if (e.causeId != deal.causeId || !SameFactions(e, deal) || !IsLater(deal, e)) continue;
                        if (e.defName == "LW_AttackRepelled") held++;
                        else if (e.defName == "LW_SettlementPlundered") plundered++;
                        else if (e.defName == "LW_SettlementCaptured") captured++;
                    }
                focus.ArmsChains.Add(new ArmsChain(deal, held, plundered, captured));
            }
            focus.ArmsChains.Sort((a, b) => a.deal.ticksAbs != b.deal.ticksAbs
                ? a.deal.ticksAbs.CompareTo(b.deal.ticksAbs) : a.deal.id.CompareTo(b.deal.id));
        }

        internal static bool IsAttack(string defName) =>
            defName is "LW_SettlementPlundered" or "LW_SettlementCaptured" or "LW_SettlementReclaimed"
                or "LW_SettlementRazed" or "LW_AttackRepelled";

        /// <summary>A recorded change of hands: the defNames the war panel dates as such.</summary>
        internal static bool ChangesHands(string defName) =>
            defName is "LW_SettlementCaptured" or "LW_SettlementReclaimed";
    }
}