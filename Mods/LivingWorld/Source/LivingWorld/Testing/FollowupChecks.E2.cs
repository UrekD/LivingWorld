using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// v0.4 4.7 C2/E2 provisional (specs/v04-plan.md §9 C2/E2 paragraph, specs/followups.md row E02): the credited
    /// courier completion. E02 drives the real production chain (Arrive -> HandOver -> WarDead.Deliver ->
    /// CommitReturn) for the paid (LW_Merchants, mode Courier) and kin (LW_KinCollection, mode Kin) completions and
    /// checks the credited Chronicle account: the LW_WarDeadReturned entry carries the PaidChronicle/KinChronicle
    /// line rendered from the staged receipt arguments (name, carrier, town, colony, requester), attributed to the
    /// colony, the requester faction and the credited town, with zero goodwill gain when the colony did the killing
    /// (byColony skips the goodwill step; the account is still recorded — "reuse E1 even for credited zero gain").
    /// A later visitor from the actual credited town then remembers it through the landed E1 mention, while the same
    /// faction's other town does not match. The controls exclude the other handover shapes: expired credit (the
    /// deadline passes, CheckCredit closes it and the handover runs uncredited), robbery (the carrier is lost on the
    /// road, Couriers.Lost ends the request) and a failed handover (a caravan that carries nothing is refused). None
    /// of them records an account, ends the request without credit or leaves a mention of its own behind.
    /// Settlement and
    /// dispatch are untouched; the C2 map-marks version stays deferred (§10).
    /// </summary>
    internal static partial class FollowupChecks
    {
        private sealed class E2Staged
        {
            internal WarDeadRecord record;
            internal Corpse body;
            internal WorldParty party;
            internal CourierLoad load;
            internal Faction carrier;
            internal Settlement town;
            internal Figure figure;
            internal Pawn victim, colonist;
            internal Caravan caravan;
        }

        private sealed class E2Visitor
        {
            internal Pawn pawn;
            internal Lord lord;
        }

        internal static void E02Addendum()
        {
            // v0.4 review 27: the E02 row stays provisional — specs/followups.md (C2 and E2) requires the independent
            // courier gate, merged production code and a reviewed addendum before this part starts, and the gate
            // stands failed (specs/roadmap-2027.md:67). The case bodies now exercise the real diversion/robbery
            // paths with recipient and reward assertions; they run on the rerun after both land.
            throw new Skip("E02 is provisional: the independent courier gate (specs/roadmap-2027.md:67) stands failed and no reviewed addendum on merged production exists; rerun after the gate and the addendum");
        }

        private static void E2Case(string id, Func<List<string>> body)
        {
            cases++;
            int before = problems.Count;
            ecomp.chronicle.Revision++; // bust the mention cache: every case resolves fresh
            ChronicleLog.State snap = ecomp.chronicle.Snapshot();
            try
            {
                body();
                int added = problems.Count - before; // Expect persists immediately, so the delta is this case's own failures
                if (added == 0) Log.Message($"{T}{id}: ok");
                else Log.Message($"{T}{id}: FAILED ({added} new problem(s))");
            }
            catch (ESkip ex)
            {
                SkipNote($"{id}: SKIP ({ex.Message})");
            }
            catch (Exception e)
            {
                problems.Add($"{id}: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{T}{id}: threw {e}");
            }
            finally
            {
                try { ecomp.chronicle.Restore(snap); }
                catch (Exception e) { problems.Add($"{id}: the clean-up threw {e.GetType().Name}: {e.Message}"); }
            }
        }

        // ---- Staging ---------------------------------------------------------------------------------------------

        /// <summary>The carrier: a simulated faction peaceful with the colony (CheckCredit's Relations guard) and,
        /// for a paid courier, with the requester town. The requester faction itself is the fallback.</summary>
        private static Faction E2Carrier()
        {
            foreach (Faction cand in Find.FactionManager.AllFactionsListForReading)
            {
                if (cand == null || cand == Faction.OfPlayer || cand == efaction || cand.defeated || cand.def.permanentEnemy) continue;
                if (!FactionState.IsSimulated(cand) || cand.HostileTo(Faction.OfPlayer) || Faction.OfPlayer.HostileTo(cand)) continue;
                if (!cand.HostileTo(efaction) && !efaction.HostileTo(cand)) return cand;
            }
            if (efaction.HostileTo(Faction.OfPlayer) || Faction.OfPlayer.HostileTo(efaction)) throw new ESkip("the requester faction is not at peace with the colony");
            return efaction;
        }

        /// <summary>A real request on the E1 fixture's home map: a colonist's blow on a traveller of <paramref name="life"/>
        /// (byColony, so the credit carries zero goodwill gain), the figure registered as E1 registers one.</summary>
        private static E2Staged E2Request(CompSettlementLife life)
        {
            Pawn colonist = EFreshColonist();
            Pawn victim = EFreshPawn(efaction);
            Find.WorldPawns.PassToWorld(victim, PawnDiscardDecideMode.KeepForever);
            Figure fig = new Figure
            {
                id = ecomp.NextId(), pawn = victim, role = FigureRole.Traveller, status = FigureStatus.Active,
                factionId = efaction.loadID, homeId = life.Settlement.ID, homeName = life.Settlement.Label, name = victim.Name.ToStringFull, sinceTicks = SimClock.Now,
            };
            ecomp.figures.Add(fig);
            Figures.ResetCache();
            GenSpawn.Spawn(victim, ECell(), emap);
            ecomp.revenge.Clear();
            victim.Kill(new DamageInfo(DamageDefOf.Cut, 999f, instigator: colonist));
            WarDeadRecord r = WarDead.For(victim);
            if (r == null) throw new ESkip("the staged kill made no request");
            r.asked = true; // the daily ask would have sent the letter; Eligible only reads the flag
            E2Staged s = new E2Staged { record = r, body = WarDead.BodyOf(r), town = life.Settlement, figure = fig, victim = victim, colonist = colonist };
            if (s.body == null) throw new ESkip("the request has no body");
            return s;
        }

        /// <summary>A booked courier already on the road: the party stands on the credited town's tile, Delivering,
        /// carrying the body in its cargo. This is the shape the booking path leaves behind at departure.</summary>
        private static E2Staged E2Stage(CompSettlementLife life, ReturnMode mode)
        {
            Faction carrier = E2Carrier();
            PartyKindDef kind = mode == ReturnMode.Kin ? LWPartyDefOf.LW_KinCollection : LWPartyDefOf.LW_Merchants;
            Settlement town = life.Settlement;
            Settlement origin = life == etown ? etown2.Settlement : etown.Settlement; // a different tile: the finish-home check must see a trip
            E2Staged s = E2Request(life);
            s.carrier = carrier;
            s.party = WorldParty.Launch(kind, carrier, origin, town, null, p =>
            {
                p.courier = new CourierLoad(p)
                {
                    mode = mode, stage = TripStage.Delivering,
                    corpseId = s.body.thingIDNumber, pawnId = s.record.pawn.thingIDNumber, diedTick = s.record.diedTick, deadlineTick = s.record.deadlineTick,
                    requesterId = s.record.factionId, originalHomeId = s.record.homeId, townId = town.ID, carrierFactionId = carrier.loadID,
                    carrierName = carrier.Name, traderName = mode == ReturnMode.Courier ? carrier.Name : null,
                    name = s.record.name, townName = town.Label, requesterName = town.Faction.Name, mapName = emap.Parent.Label, paid = mode == ReturnMode.Courier,
                };
                p.recordId = s.record.id;
                p.phase = PartyPhase.Outbound;
            });
            s.load = s.party.courier;
            s.party.Tile = town.Tile;
            if (s.body.Spawned) s.body.DeSpawn();
            else s.body.holdingOwner?.Remove(s.body);
            s.load.contents.TryAdd(s.body, false);
            return s;
        }

        /// <summary>The test-side expectation of the credited receipt: the same keyed line and the same staged
        /// arguments the production Receipt call passes. If the def names, placeholders or arguments ever drift,
        /// the recorded account stops matching this.</summary>
        private static string E2Receipt(bool kin, bool chronicle, E2Staged s) =>
            // The keys as verified against production's Receipt (UI/CourierOffers.cs): paid -> Paid*, kin -> Kin*.
            ("LW_Courier_" + (kin ? "Kin" : "Paid") + (chronicle ? "Chronicle" : "Return")).Translate(
                s.record.name.Named("NAME"), s.carrier.Name.Named("CARRIER"), s.town.Label.Named("TOWN"),
                Faction.OfPlayer.Name.Named("COLONY"), s.town.Faction.Name.Named("FACTION")).Resolve();

        private static IncidentContext E2Template(CompSettlementLife origin) =>
            new IncidentContext
            {
                kind = ContextKind.Visit, originId = origin.Settlement.ID, originName = origin.Settlement.Label,
                factionId = efaction.loadID, partyId = ecomp.NextId(), createdTicks = Find.TickManager.TicksGame, mapLabel = emap.Parent?.Label,
            };

        /// <summary>A later visitor under a fresh visit lord, registered after the case's events (so any credit they
        /// may read strictly predates the group's registration, as the E1 mention requires).</summary>
        private static E2Visitor E2ArmVisitor(CompSettlementLife origin)
        {
            E2Visitor v = new E2Visitor();
            v.pawn = EFreshPawn(efaction);
            GenSpawn.Spawn(v.pawn, ECell(), emap);
            Bridge.Scope = E2Template(origin);
            v.lord = LordMaker.MakeNewLord(efaction, new LordJob_VisitColony(efaction, ECell()), emap, new List<Pawn> { v.pawn });
            Bridge.Scope = null;
            if (Bridge.ContextOf(v.lord) == null) throw new ESkip("the visit lord got no context");
            return v;
        }

        private static int E2Credits() => ecomp.chronicle.entries.Count(e => e.defName == LWChronicleDefOf.LW_WarDeadReturned.defName);

        private static void E2Teardown(E2Staged s, List<Letter> lettersBefore, float wasFame, List<E2Visitor> armed)
        {
            try
            {
                foreach (E2Visitor v in armed) { ERemoveLord(v.lord); EDropPawn(v.pawn); }
                if (s.party != null && !s.party.Destroyed) s.party.Destroy();
                if (s.caravan != null) { RoadChecks.DisposeCaravan(s.caravan); s.caravan = null; }
                if (s.record != null && ecomp.warDead.Contains(s.record)) WarDead.End(s.record, WarDeadEnd.Off);
                if (s.figure != null) { ecomp.figures.Remove(s.figure); Figures.ResetCache(); }
                if (s.body != null && !s.body.Destroyed)
                {
                    if (s.body.Spawned) s.body.DeSpawn();
                    s.body.Destroy();
                }
                EDropPawn(s.victim);
                EDropPawn(s.colonist);
                etown.fame = wasFame;
                foreach (Letter l in Find.LetterStack.LettersListForReading.ToArray())
                    if (!lettersBefore.Contains(l)) Find.LetterStack.RemoveLetter(l);
            }
            catch (Exception ex) { problems.Add($"E02 teardown: {ex.GetType().Name}: {ex.Message}"); }
        }

        // ---- The cases -------------------------------------------------------------------------------------------

        /// <summary>E02a: the paid completion. Arrive at the credited town finishes the handover through the real
        /// Deliver/CommitReturn chain; the account is the PaidChronicle line, the request ends, the body is consumed,
        /// the zero goodwill gain stays silent, and a later visitor from the credited town remembers it through E1
        /// while the faction's other town does not.</summary>
        private static List<string> E2PaidCredit()
        {
            var bad = Bad();
            E2Staged s = E2Stage(etown, ReturnMode.Courier);
            List<Letter> letters = new List<Letter>(Find.LetterStack.LettersListForReading);
            float wasGoodwill = efaction.HasGoodwill ? efaction.PlayerGoodwill : 0f;
            float wasFame = etown.fame;
            int wasReturned = WarDead.StatReturned;
            int creditsBefore = E2Credits();
            var armed = new List<E2Visitor>();
            try
            {
                bool arrived = Couriers.Arrive(s.party);
                ChronicleEntry e = ecomp.chronicle.entries.LastOrDefault(x => x.defName == LWChronicleDefOf.LW_WarDeadReturned.defName);
                Expect(bad, "E02a", arrived, "the credited delivery did not finish the party");
                Expect(bad, "E02a", e != null && E2Credits() == creditsBefore + 1, "the paid completion recorded no new account");
                if (e != null)
                {
                    string want = E2Receipt(kin: false, chronicle: true, s);
                    Expect(bad, "E02a", e.text == want, $"the paid account is not the PaidChronicle line: {e.text}");
                    Expect(bad, "E02a", !e.text.Contains("{"), "the paid account left an unresolved placeholder");
                    Expect(bad, "E02a", e.factionA == Faction.OfPlayer.loadID && e.factionB == efaction.loadID && e.worldObjectId == etownId,
                        "the paid account is not attributed to the colony, the requester and the credited town");
                }
                Expect(bad, "E02a", !ecomp.warDead.Contains(s.record), "the request survived the credited return");
                Expect(bad, "E02a", s.body.Destroyed, "the body was not consumed");
                Expect(bad, "E02a", s.load.creditClosed && s.load.resultSent, "the credit stayed open or the result letter was not sent");
                Expect(bad, "E02a", WarDead.StatReturned == wasReturned + 1, "the return stat did not advance");
                Expect(bad, "E02a", Math.Abs((efaction.HasGoodwill ? efaction.PlayerGoodwill : 0f) - wasGoodwill) < 1e-4f,
                    "the byColony credit moved the goodwill (the zero-gain path must stay silent)");
                Expect(bad, "E02a", Find.LetterStack.LettersListForReading.Count > letters.Count, "the credited completion sent no letter");
                E2Visitor home = E2ArmVisitor(etown); armed.Add(home);
                E2Visitor other = E2ArmVisitor(etown2); armed.Add(other);
                string wantMention = e == null ? null : MentionText(home.pawn, e);
                Expect(bad, "E02a", e != null && EMention(ecomp, home.pawn, SimClock.TicksAbs) == wantMention,
                    "a later visitor from the credited town did not remember the paid credit");
                Expect(bad, "E02a", EMention(ecomp, other.pawn, SimClock.TicksAbs) == null, "a visitor from the non-credited town matched the paid credit");
            }
            finally { E2Teardown(s, letters, wasFame, armed); }
            return bad;
        }

        /// <summary>E02b: the kin completion. The same chain with the kin collection party; the account is the
        /// KinChronicle line; the zero goodwill gain stays silent; the credited-town-only match holds.</summary>
        private static List<string> E2KinCredit()
        {
            var bad = Bad();
            E2Staged s = E2Stage(etown, ReturnMode.Kin);
            List<Letter> letters = new List<Letter>(Find.LetterStack.LettersListForReading);
            float wasGoodwill = efaction.HasGoodwill ? efaction.PlayerGoodwill : 0f;
            float wasFame = etown.fame;
            int wasReturned = WarDead.StatReturned;
            int creditsBefore = E2Credits();
            var armed = new List<E2Visitor>();
            try
            {
                Couriers.Arrive(s.party); // the kin party may head Homeward instead of retiring; the credit is what matters
                ChronicleEntry e = ecomp.chronicle.entries.LastOrDefault(x => x.defName == LWChronicleDefOf.LW_WarDeadReturned.defName);
                Expect(bad, "E02b", e != null && E2Credits() == creditsBefore + 1, "the kin completion recorded no new account");
                if (e != null)
                {
                    string want = E2Receipt(kin: true, chronicle: true, s);
                    Expect(bad, "E02b", e.text == want, $"the kin account is not the KinChronicle line: {e.text}");
                    Expect(bad, "E02b", !e.text.Contains("{"), "the kin account left an unresolved placeholder");
                    Expect(bad, "E02b", e.factionA == Faction.OfPlayer.loadID && e.factionB == efaction.loadID && e.worldObjectId == etownId,
                        "the kin account is not attributed to the colony, the requester and the credited town");
                }
                Expect(bad, "E02b", !ecomp.warDead.Contains(s.record), "the request survived the credited return");
                Expect(bad, "E02b", s.body.Destroyed, "the body was not consumed");
                Expect(bad, "E02b", s.load.creditClosed && s.load.resultSent, "the credit stayed open or the result letter was not sent");
                Expect(bad, "E02b", WarDead.StatReturned == wasReturned + 1, "the return stat did not advance");
                Expect(bad, "E02b", Math.Abs((efaction.HasGoodwill ? efaction.PlayerGoodwill : 0f) - wasGoodwill) < 1e-4f,
                    "the byColony credit moved the goodwill (the zero-gain path must stay silent)");
                E2Visitor home = E2ArmVisitor(etown); armed.Add(home);
                E2Visitor other = E2ArmVisitor(etown2); armed.Add(other);
                string wantMention = e == null ? null : MentionText(home.pawn, e);
                Expect(bad, "E02b", e != null && EMention(ecomp, home.pawn, SimClock.TicksAbs) == wantMention,
                    "a later visitor from the credited town did not remember the kin credit");
                Expect(bad, "E02b", EMention(ecomp, other.pawn, SimClock.TicksAbs) == null, "a visitor from the non-credited town matched the kin credit");
            }
            finally { E2Teardown(s, letters, wasFame, armed); }
            return bad;
        }

        /// <summary>E02c: the expired credit. The deadline passes before arrival: CheckCredit closes the credit on
        /// the way in and the handover runs uncredited — the body goes home, the request ends, and no account
        /// exists; the only thing a later visitor can remember is the fixture's own older credit.</summary>
        private static List<string> E2ExpiredUncredited()
        {
            var bad = Bad();
            E2Staged s = E2Stage(etown, ReturnMode.Courier);
            s.record.deadlineTick = Find.TickManager.TicksGame + 60;
            s.load.deadlineTick = s.record.deadlineTick;
            List<Letter> letters = new List<Letter>(Find.LetterStack.LettersListForReading);
            float wasFame = etown.fame;
            int wasReturned = WarDead.StatReturned;
            int creditsBefore = E2Credits();
            var armed = new List<E2Visitor>();
            bool arrived = false;
            try
            {
                Advance(61, () => arrived = Couriers.Arrive(s.party));
                ChronicleEntry e = ecomp.chronicle.entries.LastOrDefault(x => x.defName == LWChronicleDefOf.LW_WarDeadReturned.defName);
                Expect(bad, "E02c", arrived, "the expired handover did not finish the party");
                Expect(bad, "E02c", E2Credits() == creditsBefore, "the expired handover recorded an account");
                Expect(bad, "E02c", e != null && e.id == ecreditId, "a new account appeared under the expired handover");
                Expect(bad, "E02c", !ecomp.warDead.Contains(s.record), "the request survived the expired handover");
                Expect(bad, "E02c", s.load.creditClosed && s.load.reasonKey == "Late", "the expired credit was not closed as late");
                Expect(bad, "E02c", s.body.Destroyed, "the body was not consumed by the uncredited handover");
                Expect(bad, "E02c", s.load.resultSent, "the uncredited handover sent no result letter");
                Expect(bad, "E02c", WarDead.StatReturned == wasReturned, "the expired handover counted as a return");
                E2Visitor v = E2ArmVisitor(etown); armed.Add(v);
                // The fixture's own E1 credit is the only account at etown: the visitor must still read exactly
                // that, with nothing from this handover.
                string old = MentionText(v.pawn, ecredit);
                Expect(bad, "E02c", EMention(ecomp, v.pawn, SimClock.TicksAbs) == old, "the expired, uncredited handover left a mention of its own");
            }
            finally { E2Teardown(s, letters, wasFame, armed); }
            return bad;
        }

        /// <summary>E02d: the robbery — v0.4 review 27: the actual production path (a camp set up on the courier's
        /// tile and the ambush roll through TryAmbush), not a direct Couriers.Lost call. The loss must close with the
        /// production "Robbery" reason, no credit, the body gone, rewards unchanged and no mention of its own.
        /// When the production victim rule does not select this courier, that is a measured provisional SKIP, never a
        /// fabricated loss.</summary>
        private static List<string> E2Robbed()
        {
            var bad = Bad();
            E2Staged s = E2Stage(etown, ReturnMode.Courier);
            List<Letter> letters = new List<Letter>(Find.LetterStack.LettersListForReading);
            float wasFame = etown.fame;
            float wasGoodwill = efaction.HasGoodwill ? efaction.PlayerGoodwill : 0f;
            int wasReturned = WarDead.StatReturned;
            int creditsBefore = E2Credits();
            var armed = new List<E2Visitor>();
            WorldParty camp = null;
            try
            {
                // The real path: a pirate camp on the courier's tile and the forced ambush roll.
                Faction bandits = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != null && x.def.permanentEnemy && !x.defeated);
                if (bandits == null) throw new ESkip("no undefeated permanent-enemy faction to camp the real robbery");
                if (!Camps.Enabled) throw new ESkip("camps are off: the real robbery path is unavailable");
                camp = WorldParty.Launch(LWPartyDefOf.LW_WarBand, bandits, etown2.Settlement, null, s.party.Tile);
                camp.mission = Camps.Camp;
                camp.strength = 100f;
                camp.strengthPaid = 100f;
                camp.Tile = s.party.Tile;
                // v0.4 N13: the camp is set up WITHOUT Camps.Begin. Begin rolls in AmbushAll before the case can force a
                // roll, so a courier standing on the tile would be robbed or turned back there and the case's own
                // TryAmbush would then find nothing to stop; Live/Camped() read campUntilTick, so this is the same camp.
                camp.deferredParms = null;
                camp.campUntilTick = Find.TickManager.TicksGame + Tuning.T.banditCampDaysMin * GenDate.TicksPerDay;
                camp.campEngagedTick = -1;
                camp.campSeenTick = Find.TickManager.TicksGame;
                if (!camp.Camping) throw new ESkip("the camp on the courier's tile did not set up");
                // v0.4 N13: without Begin nothing repicks the tile, and the assertion proves the camp stands where the
                // courier is — a camp elsewhere would rob through another path than the one under test.
                if (camp.Tile != s.party.Tile)
                    throw new ESkip($"the camp stands on tile {camp.Tile.tileId}, not the courier's {s.party.Tile.tileId}");
                float? wasRoll = Camps.TestRoll;
                bool robbed;
                Camps.TestRoll = 0f;
                try { robbed = Camps.TryAmbush(s.party); }
                finally { Camps.TestRoll = wasRoll; }
                if (!robbed)
                    throw new ESkip($"the real ambush did not stop the courier (victim rule: cargo {s.party.CargoValue:F1} + fee {s.load.fee:F1} vs floor {Tuning.T.banditMinLoot:F1}, phase {s.party.phase})");
                ChronicleEntry e = ecomp.chronicle.entries.LastOrDefault(x => x.defName == LWChronicleDefOf.LW_WarDeadReturned.defName);
                Expect(bad, "E02d", E2Credits() == creditsBefore, "the robbed handover recorded an account");
                Expect(bad, "E02d", e != null && e.id == ecreditId, "a new account appeared under the robbery");
                Expect(bad, "E02d", !ecomp.warDead.Contains(s.record), "the request survived the robbery");
                Expect(bad, "E02d", s.load.creditClosed && s.load.reasonKey == "Robbery", $"the robbery did not close the credit as Robbery (got {s.load.reasonKey})");
                Expect(bad, "E02d", s.body.Destroyed, "the robbed body was not consumed");
                Expect(bad, "E02d", WarDead.StatReturned == wasReturned, "the robbery counted as a return");
                Expect(bad, "E02d", etown.fame == wasFame && (efaction.HasGoodwill ? efaction.PlayerGoodwill : 0f) == wasGoodwill,
                    "the robbery changed the town's fame or the faction's goodwill");
                Expect(bad, "E02d", !s.load.resultSent, "the robbery sent a result letter");
                E2Visitor v = E2ArmVisitor(etown); armed.Add(v);
                string old = MentionText(v.pawn, ecredit);
                Expect(bad, "E02d", EMention(ecomp, v.pawn, SimClock.TicksAbs) == old, "the robbery left a mention of its own");
            }
            finally
            {
                if (camp != null && !camp.Destroyed) camp.Destroy();
                E2Teardown(s, letters, wasFame, armed);
            }
            return bad;
        }

        /// <summary>E02e: the failed handover. A caravan that carries nothing is refused at the town: the request
        /// stands, the body is untouched, no account exists, and a later visitor remembers only the fixture's
        /// older credit.</summary>
        private static List<string> E2FailedHandover()
        {
            var bad = Bad();
            E2Staged s = E2Request(etown);
            List<Letter> letters = new List<Letter>(Find.LetterStack.LettersListForReading);
            float wasFame = etown.fame;
            int wasReturned = WarDead.StatReturned;
            int creditsBefore = E2Credits();
            var armed = new List<E2Visitor>();
            try
            {
                s.caravan = RoadChecks.MakeCaravan(etown2.Settlement.Tile, EFreshColonist()); // arrives empty: nothing handed over
                bool ok = WarDead.Return(s.record.id, s.caravan, etown.Settlement);
                Expect(bad, "E02e", !ok, "the empty caravan was accepted for the handover");
                Expect(bad, "E02e", WarDead.WhyNot(s.record, etown.Settlement, s.caravan) == "LW_WarDead_NotCarried".Translate().Resolve(),
                    "the refusal was not the not-carried reason");
                Expect(bad, "E02e", ecomp.warDead.Contains(s.record), "the failed handover ended the request");
                Expect(bad, "E02e", !s.body.Destroyed, "the failed handover consumed the body");
                Expect(bad, "E02e", E2Credits() == creditsBefore, "the failed handover recorded an account");
                Expect(bad, "E02e", WarDead.StatReturned == wasReturned, "the failed handover counted as a return");
                E2Visitor v = E2ArmVisitor(etown); armed.Add(v);
                string old = MentionText(v.pawn, ecredit);
                Expect(bad, "E02e", EMention(ecomp, v.pawn, SimClock.TicksAbs) == old, "the failed handover left a mention of its own");
            }
            finally { E2Teardown(s, letters, wasFame, armed); }
            return bad;
        }
    }
}