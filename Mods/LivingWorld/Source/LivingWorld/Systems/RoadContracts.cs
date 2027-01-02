using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Where a road contract stands. Saved as a byte: append only. Out of range on load reads as <see cref="Void"/>.</summary>
    public enum RoadContractPhase : byte { Open, Done, Declined, Lapsed, Void, Withdrawn }

    /// <summary>Why the NPC planner would not build a candidate pair's road (its own rules, in its order: <c>Roads.PlanNew</c>).</summary>
    public enum ContractBlock : byte { None, Record, Plan, Cap, Treasury }

    [DefOf]
    public static class LWRoadContractDefOf
    {
        public static LetterDef LW_RoadContract;
        public static ChronicleEventDef LW_RoadContractDone;
        public static HistoryEventDef LW_BuiltOurRoad;

        static LWRoadContractDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWRoadContractDefOf));
    }

    /// <summary>
    /// A town's offer of silver for a road joining two towns that it cannot build itself: who pays, which towns, the price, and how it ended. Refers
    /// to everything by id (names snapshotted). Open from the moment it is made; the road is judged by the world's links, not by a job, so any
    /// builder counts. <see cref="edges"/> are the links the player's jobs made out of nothing while it was open.
    /// </summary>
    public class RoadContract : IExposable
    {
        public const int Schema = 1;

        public int schemaVersion = Schema;
        public int id = -1;
        public int payerTownId = -1, otherTownId = -1;
        /// <summary>The towns' factions (loadID) at the offer: a town that changed hands voids the contract.</summary>
        public int payerFactionId = -1, otherFactionId = -1;
        public string payerTownName, otherTownName, payerName;
        public int amount;
        /// <summary>The road the price was computed for (letter text only), and the links without any road it counted.</summary>
        public string def;
        public int gapEdges;
        public int offeredTick = -1, deadlineTick = -1, endedTick = -1;
        public RoadContractPhase phase;
        /// <summary>Set before anything is paid: the payout runs at most once.</summary>
        public bool paid;
        /// <summary>Keys of the links the player's jobs made out of nothing while the contract was open, and the caravan (ID) that made each (-1: unknown).</summary>
        public List<long> edges = new List<long>();
        public List<int> edgeCaravans = new List<int>();

        public long PairKey => Roads.PairKey(payerTownId, otherTownId);

        public bool Open => phase == RoadContractPhase.Open;

        public void ExposeData()
        {
            byte ph = (byte)phase;
            Scribe_Values.Look(ref schemaVersion, "rc_schema", Schema);
            Scribe_Values.Look(ref id, "rc_id", -1);
            Scribe_Values.Look(ref payerTownId, "rc_payerTown", -1);
            Scribe_Values.Look(ref otherTownId, "rc_otherTown", -1);
            Scribe_Values.Look(ref payerFactionId, "rc_payer", -1);
            Scribe_Values.Look(ref otherFactionId, "rc_otherFaction", -1);
            Scribe_Values.Look(ref payerTownName, "rc_payerTownName");
            Scribe_Values.Look(ref otherTownName, "rc_otherTownName");
            Scribe_Values.Look(ref payerName, "rc_payerName");
            Scribe_Values.Look(ref amount, "rc_amount");
            Scribe_Values.Look(ref def, "rc_def");
            Scribe_Values.Look(ref gapEdges, "rc_gapEdges");
            Scribe_Values.Look(ref offeredTick, "rc_offered", -1);
            Scribe_Values.Look(ref deadlineTick, "rc_deadline", -1);
            Scribe_Values.Look(ref endedTick, "rc_ended", -1);
            Scribe_Values.Look(ref ph, "rc_phase");
            Scribe_Values.Look(ref paid, "rc_paid");
            Scribe_Collections.Look(ref edges, "rc_edges", LookMode.Value);
            Scribe_Collections.Look(ref edgeCaravans, "rc_edgeCaravans", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.LoadingVars) phase = RoadContracts.ReadPhase(ph);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                edges ??= new List<long>();
                edgeCaravans ??= new List<int>();
            }
        }
    }

    /// <summary>
    /// Road contracts. A busy pair of towns near the colony that the NPC planner would not build a road for (a cap is full, its builder is
    /// poor, the plan failed or an old route record sits on the pair) may offer the colony silver for joining them by road. At most one offer is
    /// open at a time, at least <see cref="LivingWorldTuningDef.roadContractIntervalDays"/> apart. The towns count as joined when the road
    /// graph says so, whoever built it: the colony is paid when its own new links were necessary (see <see cref="Judge"/>), by drop pod, out of
    /// the payer's treasury at that moment. Live only: nothing here runs in history, draws random numbers in its decisions or touches the NPC
    /// planner. Main thread only.
    /// </summary>
    public static class RoadContracts
    {
        /// <summary>Ended contracts kept for the record, at most (the oldest go first).</summary>
        public const int KeepEnded = 10;

        public static int StatOffered, StatPaid, StatVoid, StatLapsed, StatDeclined, StatWithdrawn;
        public static int StatCandidates, StatPoor, StatPlanFailures, StatMaxAttempts, StatJoinedChecks;
        /// <summary>Candidates of the last search by <see cref="ContractBlock"/> (diagnostics for how often an offer can come).</summary>
        public static readonly int[] StatBlocks = new int[5];

        /// <summary>Tests: replaces the whole search radius (1000 = the whole surface).</summary>
        internal static float? TestRange;
        /// <summary>Tests and the UI tour: only this pair can be a candidate.</summary>
        internal static long? TestOnlyPair;

        private static bool pending, phaseWarned;
        private static readonly List<KeyValuePair<long, float>> busy = new List<KeyValuePair<long, float>>();
        private static readonly List<KeyValuePair<long, ContractBlock>> found = new List<KeyValuePair<long, ContractBlock>>();
        private static readonly List<long> skipBuf = new List<long>();
        private static readonly List<int> planTiles = new List<int>();
        private static readonly List<Pawn> workersTmp = new List<Pawn>();

        /// <summary>Contracts are on: needs the roads and the economy (traffic is what makes a pair a candidate) as well as its own switch.</summary>
        public static bool Active => LivingWorldStartup.SimulationReady && LivingWorldComponent.Instance != null && Roads.Active && LivingWorldMod.Settings.roadContracts && LivingWorldMod.Settings.simulateEconomy;

        /// <summary>The player's links were recorded since the last judgement (unsaved: a reload loses it, the next daily check judges from the saved edges).</summary>
        internal static bool Pending => pending;

        internal static RoadContractPhase ReadPhase(byte raw)
        {
            if (raw <= (byte)RoadContractPhase.Withdrawn) return (RoadContractPhase)raw;
            if (!phaseWarned) LWLog.Warning($"road contract with unknown phase {raw}: read as void");
            phaseWarned = true;
            return RoadContractPhase.Void;
        }

        /// <summary>A new world: nothing from the previous one may leak through statics.</summary>
        internal static void Reset()
        {
            pending = phaseWarned = false;
            StatOffered = StatPaid = StatVoid = StatLapsed = StatDeclined = StatWithdrawn = 0;
            StatCandidates = StatPoor = StatPlanFailures = StatMaxAttempts = StatJoinedChecks = 0;
            System.Array.Clear(StatBlocks, 0, StatBlocks.Length);
            TestRange = null;
            TestOnlyPair = null;
        }

        // ---- Lookups ----

        /// <summary>The open contract (there is at most one), null if none.</summary>
        public static RoadContract OpenContract()
        {
            RoadState st = Roads.State;
            if (st == null) return null;
            foreach (RoadContract c in st.contracts)
                if (c.Open) return c;
            return null;
        }

        /// <summary>The contract with this id, null when there is none (pruned).</summary>
        internal static RoadContract ById(int id)
        {
            RoadState st = Roads.State;
            if (st == null || id < 0) return null;
            foreach (RoadContract c in st.contracts)
                if (c.id == id) return c;
            return null;
        }

        private static float Treasury(LivingWorldComponent comp, CompSettlementLife town) => comp.ExistingStateFor(town.Settlement.Faction)?.treasury ?? 0f;

        private static int TileOf(CompSettlementLife town) => Roads.SurfaceId(Roads.Surface(), town.Settlement.Tile);

        // ---- Candidates ----

        /// <summary>
        /// A busy pair near the colony that the NPC planner will not build now, and that is not joined by road yet (the tests run in
        /// the same order). Reads only: no writes, no random numbers. <paramref name="block"/> is why the planner would not build it, set only when this is true.
        /// </summary>
        internal static bool IsCandidate(LivingWorldComponent comp, RoadState st, long pair, Map home, float range, int now, out ContractBlock block)
        {
            block = ContractBlock.None;
            LivingWorldTuningDef t = Tuning.T;
            if (TestOnlyPair.HasValue && TestOnlyPair.Value != pair) return false;
            if (!st.traffic.TryGetValue(pair, out float traffic) || traffic < t.roadTrafficThreshold) return false;
            if (st.contractSkip.TryGetValue(pair, out int skipUntil) && skipUntil > now) return false;
            if (st.RouteFor(pair) is RoadRoute building && building.Building) return false;
            Roads.SplitKey(pair, out int ida, out int idb);
            CompSettlementLife a = Roads.ActiveTown(ida), b = Roads.ActiveTown(idb);
            if (a == null || b == null) return false;
            // A client of the colony should not pay its master for a road, and its treasury is the tribute base.
            if (Tributaries.HeldFor(a.Settlement) != null || Tributaries.HeldFor(b.Settlement) != null) return false;
            if (home == null) return false;
            WorldGrid grid = Find.WorldGrid;
            if (grid.ApproxDistanceInTiles(home.Tile, a.Settlement.Tile) > range || grid.ApproxDistanceInTiles(home.Tile, b.Settlement.Tile) > range) return false;
            Faction fa = a.Settlement.Faction, fb = b.Settlement.Faction;
            if (Roads.Hostile(comp, fa, fb) || Roads.Hostile(comp, fa, Faction.OfPlayer) || Roads.Hostile(comp, fb, Faction.OfPlayer)) return false;
            // What stopped the NPC planner (RoadsNpc.PlanNew, in its order); a pair it merely did not reach for want of attempts is not blocked.
            float ta = Treasury(comp, a), tb = Treasury(comp, b);
            CompSettlementLife builder = ta >= tb ? a : b, other = builder == a ? b : a;
            bool capBuilder = st.OpenCount(builder.Settlement.Faction.loadID) >= t.roadOpenPerFaction;
            bool capOther = st.OpenCount(other.Settlement.Faction.loadID) >= t.roadOpenPerFaction;
            bool world = st.OpenCount() >= t.roadOpenWorldwide;
            bool capBlocked = world || (capBuilder && (fa == fb || capOther));
            if (capBuilder && !capBlocked) builder = other;
            ContractBlock why;
            if (st.RouteFor(pair) != null) why = ContractBlock.Record;
            else if (st.backoff.TryGetValue(pair, out int until) && until > now) why = ContractBlock.Plan;
            else if (capBlocked) why = ContractBlock.Cap;
            else if (Treasury(comp, builder) < t.roadTreasuryReserve) why = ContractBlock.Treasury;
            else return false;
            // The only graph search, so last.
            StatJoinedChecks++;
            if (Roads.Joined(TileOf(a), TileOf(b), null)) return false;
            block = why;
            return true;
        }

        /// <summary>Every candidate, the busiest pair first (the pair key breaks ties, as the NPC planner does). Sets the search's statistics.</summary>
        private static void Candidates(LivingWorldComponent comp, RoadState st, Map home, float range, int now)
        {
            busy.Clear();
            found.Clear();
            System.Array.Clear(StatBlocks, 0, StatBlocks.Length);
            foreach (KeyValuePair<long, float> kv in st.traffic)
                if (kv.Value >= Tuning.T.roadTrafficThreshold) busy.Add(kv);
            busy.Sort((x, y) => x.Value != y.Value ? y.Value.CompareTo(x.Value) : x.Key.CompareTo(y.Key));
            foreach (KeyValuePair<long, float> kv in busy)
            {
                if (!IsCandidate(comp, st, kv.Key, home, range, now, out ContractBlock block)) continue;
                found.Add(new KeyValuePair<long, ContractBlock>(kv.Key, block));
                StatBlocks[(int)block]++;
            }
            StatCandidates = found.Count;
        }

        private static float RangeFor(Map home) => TestRange ?? Neighbourhood.Radius(home.Tile, Tuning.T.roadContractRange);

        // ---- Price ----

        /// <summary>
        /// About what the NPC builder would spend on the links of the route that have no road yet, at this road's tier (a link with any road counts
        /// for completion, so it is not paid for), rounded to ten and at least the minimum. <paramref name="gapEdges"/> is the number of links priced.
        /// </summary>
        internal static int Price(RoadDef def, List<int> tiles, out int gapEdges)
        {
            float sum = 0f;
            gapEdges = 0;
            for (int i = 0; i + 1 < tiles.Count; i++)
            {
                if (Roads.RoadBetween(tiles[i], tiles[i + 1]) != null) continue;
                sum += Roads.NpcCost(def, tiles[i], tiles[i + 1]);
                gapEdges++;
            }
            LivingWorldTuningDef t = Tuning.T;
            return Mathf.Max(t.roadContractMinPay, Mathf.RoundToInt(t.roadContractPayFactor * sum / 10f) * 10);
        }

        // ---- The offer ----

        /// <summary>
        /// One offer search: the candidates in order, at most <see cref="LivingWorldTuningDef.roadContractPlanAttempts"/> path searches. The first
        /// search after a new game (or a save from before contracts) only sets the grace. <paramref name="force"/> ignores the interval and the grace.
        /// </summary>
        internal static RoadContract TryOffer(LivingWorldComponent comp, int now, bool force = false)
        {
            RoadState st = comp.roadState;
            if (st == null || !Active || OpenContract() != null) return null;
            Map home = Neighbourhood.Home;
            if (home == null) return null;
            LivingWorldTuningDef t = Tuning.T;
            if (!force && st.nextContractTick == FactionState.Never)
            {
                st.nextContractTick = now + t.roadCheckDays * GenDate.TicksPerDay;
                return null;
            }
            if (!force && (now < st.nextContractTick || Neighbourhood.InFirstDays(now))) return null;
            Candidates(comp, st, home, RangeFor(home), now);
            int attempts = 0;
            RoadContract made = null;
            foreach (KeyValuePair<long, ContractBlock> c in found)
            {
                if (attempts >= t.roadContractPlanAttempts) break;
                made = TryPair(comp, st, c.Key, now, ref attempts);
                if (made != null) break;
            }
            if (made == null) st.nextContractTick = now + t.roadCheckDays * GenDate.TicksPerDay;
            StatMaxAttempts = Mathf.Max(StatMaxAttempts, attempts);
            return made;
        }

        /// <summary>Tests and the UI tour: the offer step for this one pair (candidate, affordability, plan and price gates), no interval and no grace, no offer while one is open.</summary>
        internal static RoadContract Offer(LivingWorldComponent comp, long pair, int now)
        {
            RoadState st = comp.roadState;
            if (st == null || !Active || OpenContract() != null) return null;
            Map home = Neighbourhood.Home;
            if (home == null || !IsCandidate(comp, st, pair, home, RangeFor(home), now, out ContractBlock _)) return null;
            int attempts = 0;
            return TryPair(comp, st, pair, now, ref attempts);
        }

        /// <summary>The richer faction's town pays (the lower id on a tie, the NPC builder's rule): the road is planned from it, priced, and offered if the payer keeps its reserve.</summary>
        private static RoadContract TryPair(LivingWorldComponent comp, RoadState st, long pair, int now, ref int attempts)
        {
            LivingWorldTuningDef t = Tuning.T;
            Roads.SplitKey(pair, out int ida, out int idb);
            CompSettlementLife a = Roads.ActiveTown(ida), b = Roads.ActiveTown(idb);
            if (a == null || b == null) return null;
            float ta = Treasury(comp, a), tb = Treasury(comp, b);
            CompSettlementLife payer = ta >= tb ? a : b, other = payer == a ? b : a;
            float treasury = Mathf.Max(ta, tb);
            Faction fp = payer.Settlement.Faction;
            RoadDef def = KnowHow.Effective(fp) <= TechLevel.Neolithic ? LWRoadDefOf.DirtRoad : LWRoadDefOf.StoneRoad;
            // A payer that cannot spare even the least offer: no search for it, and no skip (its treasury may recover tomorrow).
            if (treasury - t.roadContractMinPay < t.roadContractReserve)
            {
                StatPoor++;
                return null;
            }
            attempts++;
            if (!Roads.PlanRoute(payer.Settlement.Tile, other.Settlement.Tile, t.roadPlayerMaxEdges, planTiles, out RouteReject _))
            {
                StatPlanFailures++;
                st.contractSkip[pair] = now + t.roadContractSkipDays * GenDate.TicksPerDay;
                return null;
            }
            int amount = Price(def, planTiles, out int gap);
            if (gap == 0)
            {
                st.contractSkip[pair] = now + t.roadContractSkipDays * GenDate.TicksPerDay;
                return null;
            }
            if (treasury - amount < t.roadContractReserve)
            {
                StatPoor++;
                st.contractSkip[pair] = now + t.roadContractPoorSkipDays * GenDate.TicksPerDay;
                return null;
            }
            var c = new RoadContract
            {
                id = comp.NextId(),
                payerTownId = payer.Settlement.ID,
                otherTownId = other.Settlement.ID,
                payerFactionId = fp.loadID,
                otherFactionId = other.Settlement.Faction.loadID,
                payerTownName = payer.Settlement.Label,
                otherTownName = other.Settlement.Label,
                payerName = fp.Name,
                amount = amount,
                def = def.defName,
                gapEdges = gap,
                offeredTick = now,
                deadlineTick = now + t.roadContractDays * GenDate.TicksPerDay,
            };
            st.contracts.Add(c);
            SendOffer(c, payer.Settlement, other.Settlement, fp);
            st.nextContractTick = now + t.roadContractIntervalDays * GenDate.TicksPerDay;
            StatOffered++;
            return c;
        }

        private static void SendOffer(RoadContract c, Settlement payerTown, Settlement otherTown, Faction payer)
        {
            var letter = (ChoiceLetter_RoadContract)LetterMaker.MakeLetter(LWRoadContractDefOf.LW_RoadContract);
            letter.Label = "LW_RoadContract_OfferLabel".Translate(c.payerTownName.Named("A"), c.otherTownName.Named("B"));
            letter.Text = "LW_RoadContract_OfferText".Translate(c.payerTownName.Named("A"), c.otherTownName.Named("B"), c.payerName.Named("PAYER"), c.amount.Named("SILVER"),
                Tuning.T.roadContractDays.Named("DAYS"), CountLabel.Of("LW_RoadContract_Gap", c.gapEdges).Named("GAP"));
            letter.lookTargets = new LookTargets(new GlobalTargetInfo(payerTown), new GlobalTargetInfo(otherTown));
            letter.relatedFaction = payer;
            letter.contractId = c.id;
            letter.StartTimeout(Tuning.T.roadContractDays * GenDate.TicksPerDay);
            Find.LetterStack.ReceiveLetter(letter);
        }

        // ---- The component's hooks ----

        /// <summary>Once per live day: a withdrawal (switched off), the open contract judged, an offer when due, then the housekeeping.</summary>
        public static void DailyCheck(LivingWorldComponent comp)
        {
            RoadState st = comp.roadState;
            if (st == null) return;
            int now = Find.TickManager.TicksGame;
            RoadContract open = OpenContract();
            if (!Active)
            {
                if (open != null) Withdraw(open, now, message: true);
                return;
            }
            if (open != null) Judge(comp, open, now);
            TryOffer(comp, now);
            skipBuf.Clear();
            foreach (KeyValuePair<long, int> kv in st.contractSkip)
                if (kv.Value <= now) skipBuf.Add(kv.Key);
            foreach (long key in skipBuf) st.contractSkip.Remove(key);
            Prune(st);
        }

        /// <summary>Every tick: a link of the player's was recorded since the last time, so the open contract is judged (one search of the road graph).</summary>
        public static void TickCheck(LivingWorldComponent comp)
        {
            if (!pending) return;
            pending = false;
            if (SimClock.InHistory || !Active) return;
            RoadContract c = OpenContract();
            if (c != null) Judge(comp, c, Find.TickManager.TicksGame);
        }

        /// <summary>
        /// The player's job made a link out of nothing (every one anywhere is recorded while a contract is open: links off the path do not change
        /// the join and cannot take the deed). Gated like everything here, so nothing is recorded while contracts are off or in history.
        /// </summary>
        internal static void Notify_PlayerNewEdge(Caravan builder, long edgeKey)
        {
            if (!Active || SimClock.InHistory) return;
            RoadContract c = OpenContract();
            if (c == null) return;
            if (!c.edges.Contains(edgeKey))
            {
                c.edges.Add(edgeKey);
                c.edgeCaravans.Add(builder?.ID ?? -1);
            }
            pending = true;
        }

        // ---- Judging ----

        /// <summary>
        /// The open contract, in order: void when a town is gone, changed hands or the payer or the other town turned on the colony; then the join
        /// (void when the towns are joined even without the links the player made out of nothing, paid otherwise); then the deadline. The colony
        /// is paid when its new links are necessary for the join, not when it made the last one.
        /// </summary>
        internal static void Judge(LivingWorldComponent comp, RoadContract c, int now)
        {
            if (c == null || !c.Open) return;
            CompSettlementLife payer = Roads.ActiveTown(c.payerTownId), other = Roads.ActiveTown(c.otherTownId);
            Faction fp = comp.FactionById(c.payerFactionId);
            if (payer == null || other == null || fp == null || fp.defeated)
            {
                Void(c, "LW_RoadContract_Void_Gone", now, payer == null || fp == null || fp.defeated ? c.payerTownName : c.otherTownName, null, payer?.Settlement);
                return;
            }
            Faction fo = other.Settlement.Faction;
            if (payer.Settlement.Faction.loadID != c.payerFactionId)
            {
                Void(c, "LW_RoadContract_Void_Hands", now, c.payerTownName, null, payer.Settlement);
                return;
            }
            if (fo.loadID != c.otherFactionId)
            {
                Void(c, "LW_RoadContract_Void_Hands", now, c.otherTownName, null, payer.Settlement);
                return;
            }
            if (Roads.Hostile(comp, fp, Faction.OfPlayer) || Roads.Hostile(comp, fo, Faction.OfPlayer))
            {
                Void(c, "LW_RoadContract_Void_Hostile", now, null, Roads.Hostile(comp, fp, Faction.OfPlayer) ? fp : fo, payer.Settlement);
                return;
            }
            int tileA = TileOf(payer), tileB = TileOf(other);
            if (Roads.Joined(tileA, tileB, null))
            {
                if (Roads.Joined(tileA, tileB, new HashSet<long>(c.edges)))
                    Void(c, "LW_RoadContract_Void_Joined", now, null, null, payer.Settlement);
                else Complete(comp, c, payer, other, fp, now);
                return;
            }
            if (now >= c.deadlineTick) Lapse(c, now, payer.Settlement);
        }

        private static void End(RoadContract c, RoadContractPhase to, int now)
        {
            c.phase = to;
            c.endedTick = now;
            pending = false;
            RemoveOfferLetter(c);
        }

        /// <summary>No stale offer waits on the stack until its timeout: every end takes its letters off it (archived copies stay and offer Close only).</summary>
        private static void RemoveOfferLetter(RoadContract c)
        {
            if (Current.ProgramState != ProgramState.Playing) return;
            foreach (Letter l in Find.LetterStack.LettersListForReading.ToArray())
                if (l is ChoiceLetter_RoadContract rc && rc.contractId == c.id) Find.LetterStack.RemoveLetter(l);
        }

        private static void Void(RoadContract c, string reasonKey, int now, string town, Faction faction, Settlement look)
        {
            End(c, RoadContractPhase.Void, now);
            StatVoid++;
            MessageLines.Send(reasonKey.Translate(c.payerTownName.Named("A"), c.otherTownName.Named("B"), (town ?? c.payerTownName).Named("TOWN"),
                (faction?.NameColored ?? (TaggedString)c.payerName).Named("FACTION")), Look(look), MessageTypeDefOf.NegativeEvent);
        }

        private static void Lapse(RoadContract c, int now, Settlement look)
        {
            End(c, RoadContractPhase.Lapsed, now);
            StatLapsed++;
            Roads.State.contractSkip[c.PairKey] = now + Tuning.T.roadContractSkipDays * GenDate.TicksPerDay;
            MessageLines.Send("LW_RoadContract_Lapsed".Translate(c.payerTownName.Named("A"), c.otherTownName.Named("B")), Look(look), MessageTypeDefOf.NeutralEvent);
        }

        private static LookTargets Look(WorldObject o) => o != null && !o.Destroyed && o.Spawned ? new LookTargets(o) : LookTargets.Invalid;

        // ---- Payment ----

        /// <summary>
        /// The road is built: paid exactly once, the record changed before any side effect. The payer pays the price at this moment, or
        /// what its treasury still has, and the silver comes by pod to the colony nearest the payer, captured once so the letter and the pod agree; with
        /// no colony on the surface it is forfeited. Both towns think better of the colony, and its builder gets a deed.
        /// </summary>
        private static void Complete(LivingWorldComponent comp, RoadContract c, CompSettlementLife payerTown, CompSettlementLife otherTown, Faction payer, int now)
        {
            if (c.paid) return;
            c.paid = true;
            c.phase = RoadContractPhase.Done;
            c.endedTick = now;
            pending = false; // not through End: the record changes before any side effect, but a paid contract is as ended as any
            StatPaid++;
            RemoveOfferLetter(c);
            Map map = Tributaries.ColonyFor(payerTown.Settlement).map;
            string colony = map?.Parent?.Label ?? Faction.OfPlayer.Name;
            int paid = c.amount;
            if (map != null)
            {
                if (comp.StateFor(payer) is { } fs)
                {
                    paid = Mathf.Min(c.amount, Mathf.FloorToInt(Mathf.Max(0f, fs.treasury)));
                    fs.treasury -= paid;
                }
                if (paid > 0) HiredBands.DropSilverByPod(map, paid, payer);
            }
            LivingWorldTuningDef t = Tuning.T;
            payerTown.fame = Mathf.Clamp(payerTown.fame + t.roadContractFame, -1f, 1f);
            otherTown.fame = Mathf.Clamp(otherTown.fame + t.roadContractFame, -1f, 1f);
            Faction fo = otherTown.Settlement.Faction;
            Reward(payer);
            if (fo != payer) Reward(fo);
            ChronicleEventDef def = LWRoadContractDefOf.LW_RoadContractDone;
            NamedArgument[] names = { colony.Named("COLONY"), c.payerTownName.Named("A"), c.otherTownName.Named("B"), c.payerName.Named("PAYER") };
            bool came = map != null && paid > 0;
            comp.chronicle.Record(def, (came ? def.text.Formatted(names) : (map != null ? "LW_RoadContract_DoneBrokeRecord" : "LW_RoadContract_DoneLostRecord").Translate(names)).Resolve(),
                Faction.OfPlayer, payer, wo: payerTown.Settlement, involvesPlayer: true, silent: true);
            Deed(c, TileOf(payerTown), TileOf(otherTown));
            TaggedString text = (came ? "LW_RoadContract_DoneText" : map != null ? "LW_RoadContract_DoneBrokeText" : "LW_RoadContract_DoneLostText").Translate(c.payerTownName.Named("A"), c.otherTownName.Named("B"),
                c.payerName.Named("PAYER"), paid.Named("SILVER"), c.amount.Named("PRICE"), colony.Named("COLONY"));
            Find.LetterStack.ReceiveLetter((came ? "LW_RoadContract_DoneLabel" : "LW_RoadContract_DoneLostLabel").Translate(c.payerTownName.Named("A"), c.otherTownName.Named("B")), text, LetterDefOf.PositiveEvent,
                new LookTargets(new GlobalTargetInfo(payerTown.Settlement), new GlobalTargetInfo(otherTown.Settlement)), payer);
        }

        private static void Reward(Faction f) =>
            f.TryAffectGoodwillWith(Faction.OfPlayer, Tuning.T.roadContractGoodwill, canSendMessage: false, canSendHostilityLetter: false, reason: LWRoadContractDefOf.LW_BuiltOurRoad);

        /// <summary>
        /// The deed goes to the best builder of the caravan that made the newest link that is necessary on its own (the towns would not be joined without
        /// it): a spur or an unrelated caravan's link cannot take it. No such link, no caravan or no worker: no deed.
        /// </summary>
        private static void Deed(RoadContract c, int tileA, int tileB)
        {
            var only = new HashSet<long>();
            for (int i = c.edges.Count - 1; i >= 0; i--)
            {
                only.Clear();
                only.Add(c.edges[i]);
                if (Roads.Joined(tileA, tileB, only)) continue;
                Caravan car = null;
                foreach (Caravan v in Find.WorldObjects.Caravans)
                    if (i < c.edgeCaravans.Count && c.edgeCaravans[i] >= 0 && v.ID == c.edgeCaravans[i]) car = v;
                if (car == null) { NoDeed(c, "no caravan is known for it"); return; }
                CompRoadBuilder.Workers(car, workersTmp);
                Pawn leader = null;
                foreach (Pawn p in workersTmp)
                    if (leader == null || p.skills.GetSkill(SkillDefOf.Construction).Level > leader.skills.GetSkill(SkillDefOf.Construction).Level) leader = p;
                if (leader != null) Legends.Add(leader, "LW_RoadContract_Deed".Translate(c.payerTownName, c.otherTownName));
                else NoDeed(c, "no worker in its caravan");
                return;
            }
            NoDeed(c, "no necessary link");
        }

        private static void NoDeed(RoadContract c, string why)
        {
            if (Testing.AutoTest.Active) Log.Message("[LivingWorld:roads] road contract " + c.id + ": no deed (" + why + ")");
        }

        // ---- Declining, withdrawing ----

        /// <summary>The player turned the offer down: ended, and the pair is left alone for a while.</summary>
        public static void Decline(int contractId)
        {
            RoadContract c = ById(contractId);
            if (c == null || !c.Open) return;
            int now = Find.TickManager.TicksGame;
            End(c, RoadContractPhase.Declined, now);
            StatDeclined++;
            Roads.State.contractSkip[c.PairKey] = now + Tuning.T.roadContractSkipDays * GenDate.TicksPerDay;
        }

        private static void Withdraw(RoadContract c, int now, bool message)
        {
            End(c, RoadContractPhase.Withdrawn, now);
            StatWithdrawn++;
            if (message) MessageLines.Send("LW_RoadContract_Withdrawn".Translate(c.payerTownName.Named("A"), c.otherTownName.Named("B")), MessageTypeDefOf.NeutralEvent, historical: false);
        }

        /// <summary>The settings window turned contracts (or roads, or the economy) off: the open offer is withdrawn at once.</summary>
        public static void Notify_SwitchedOff()
        {
            RoadContract c = OpenContract();
            if (c != null) Withdraw(c, Find.TickManager.TicksGame, message: true);
        }

        /// <summary>Nothing was set aside at the offer, so there is nothing to give back: the open contract ends, silently.</summary>
        public static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            RoadContract c = OpenContract();
            if (c != null) Withdraw(c, Find.TickManager.TicksGame, message: false);
            pending = false;
        }

        /// <summary>The ended contracts the record keeps: the newest <see cref="KeepEnded"/> by end tick (then id); an open one is never dropped.</summary>
        internal static void Prune(RoadState st)
        {
            int ended = 0;
            foreach (RoadContract c in st.contracts)
                if (!c.Open) ended++;
            while (ended > KeepEnded)
            {
                RoadContract oldest = null;
                foreach (RoadContract c in st.contracts)
                    if (!c.Open && (oldest == null || c.endedTick < oldest.endedTick || (c.endedTick == oldest.endedTick && c.id < oldest.id))) oldest = c;
                st.contracts.Remove(oldest);
                ended--;
            }
        }

        // ---- Lines ----

        /// <summary>The settlement tab's line while this town is one end of the open contract, null otherwise.</summary>
        public static string TabLine(Settlement s)
        {
            RoadContract c = Active ? OpenContract() : null;
            if (c == null || s == null || (s.ID != c.payerTownId && s.ID != c.otherTownId)) return null;
            return "LW_Tab_RoadContract".Translate(c.payerName.Named("PAYER"), c.amount.Named("SILVER"), c.payerTownName.Named("A"), c.otherTownName.Named("B"),
                Mathf.Max(0, c.deadlineTick - Find.TickManager.TicksGame).ToStringTicksToPeriod().Named("LEFT")).Resolve();
        }

        /// <summary>One line for logs and metrics.</summary>
        public static string Summary()
        {
            if (!Active) return "roadContracts off";
            RoadContract open = OpenContract();
            return $"roadContracts open={(open == null ? "-" : open.id.ToString())} offered={StatOffered} paid={StatPaid} void={StatVoid} lapsed={StatLapsed} declined={StatDeclined} withdrawn={StatWithdrawn} " +
                   $"candidates={StatCandidates} (record/plan/cap/treasury={StatBlocks[(int)ContractBlock.Record]}/{StatBlocks[(int)ContractBlock.Plan]}/{StatBlocks[(int)ContractBlock.Cap]}/" +
                   $"{StatBlocks[(int)ContractBlock.Treasury]}) poor={StatPoor} planFailures={StatPlanFailures} maxAttempts={StatMaxAttempts} joinedChecks={StatJoinedChecks}";
        }
    }

    /// <summary>
    /// The offer. Agreeing archives the letter and nothing else: the offer is open from the moment it is made, and an ignored letter strands nothing.
    /// Turning it down ends the contract. Removing the letter (dismissed, timed out, swept on removal of the mod) has no side effect.
    /// </summary>
    public class ChoiceLetter_RoadContract : ChoiceLetter
    {
        public int contractId = -1;

        public override bool CanDismissWithRightClick => false;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                RoadContract c = RoadContracts.ById(contractId);
                if (ArchivedOnly || c == null || !c.Open)
                {
                    yield return Option_Close;
                    yield break;
                }
                yield return new DiaOption("LW_RoadContract_Agree".Translate())
                {
                    action = () => Find.LetterStack.RemoveLetter(this),
                    resolveTree = true,
                };
                yield return new DiaOption("LW_RoadContract_Decline".Translate())
                {
                    action = () =>
                    {
                        RoadContracts.Decline(contractId);
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return Option_Postpone;
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref contractId, "contract", -1);
        }
    }
}
