using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// v0.4 4.7 Part E1 (specs/v04-plan.md §9, specs/followups.md row E01): visitors remember a credited return.
    /// E01 drives a real credited return (WarDead.Return at the visitor's town), registers a matching core visitor
    /// with a real party context (plus a supported invited Hospitality guest on its profile) and checks the lazy
    /// mention: exact date/name, urgent famine preserved, rewards unchanged, the lazy first read after reload and
    /// the rejection list (nested same-faction trade lord inside Visit scope, wrong-kind contexts, duplicate
    /// context, unowned pawn, nearest fallback, old town, wrong faction, later credit, exact expiry with the G1
    /// 30-days-minus-one-tick boundary, conquest, removal, lord exit, two visit lords on one party, figure home
    /// guess). The census gate P0.2.4/5 stays out of this plan. While the API is red the mention resolves through
    /// reflection (absent result = failure); once implemented the real call is used.
    /// </summary>
    internal static partial class FollowupChecks
    {
        // ---- The E1 fixture -----------------------------------------------------------------------------------------

        private static LivingWorldComponent ecomp;
        private static Map emap;
        private static Faction efaction, efactionOther;
        private static CompSettlementLife etown, etown2;
        private static Pawn evisitor, evictim;
        private static int evisitorId = -1; // v0.4 N28: the fixture pawn's id, so the variant teardown can resolve the RELOADED pawn by id
        private static Lord elord;
        private static IncidentContext eactx;
        private static WorldParty edparty;
        private static ChronicleEntry ecredit;
        private static Caravan ecaravan;
        private static int earrivalAbs, elordLoadId, ecreditId, eactxId, etownId, etown2Id, efactionLoadId, eotherLoadId, efigId;
        private static string eexpected;
        private static bool ewasFigures, ewasWarDead, ewasArmed, esettingsTaken;

        // Red-phase adapter: VisitorStories.ReturnMention may not exist on unchanged production; an absent result is a failure.
        private static readonly MethodInfo eMentionMethod = typeof(VisitorStories).GetMethod("ReturnMention", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        private static string EMention(LivingWorldComponent comp, Pawn p, int nowAbs) =>
            eMentionMethod == null ? null : (string)eMentionMethod.Invoke(null, new object[] { comp, p, nowAbs });

        private sealed class ESkip : Exception
        {
            internal ESkip(string why) : base(why) { }
        }

        internal static void RunE1()
        {
            try { EBuild(); }
            catch (ESkip ex) { SkipNote($"E01: SKIP ({ex.Message})"); return; }
            catch (Exception e) { problems.Add($"E01: fixture threw {e.GetType().Name}: {e.Message}"); Log.Message($"{T}E01: threw {e}"); return; }

            ECase("E01a", EPositive);
            ECase("E01b", EUrgentFamine);
            ECase("E01c", ERewardsUnchanged);
            ECase("E01d", ENestedTradeLord);
            ECase("E01e", EWrongKindContexts);
            ECase("E01f", EDuplicateContext);
            ECase("E01g", EUnownedPawn);
            ECase("E01h", ENearestFallback);
            ECase("E01i", EOldTownOnly);
            ECase("E01j", EWrongFactionAccount);
            ECase("E01k", ELaterCredit);
            ECase("E01l", EExactExpiry);
            ECase("E01m", EConquest);
            ECase("E01n", ERemoval);
            ECase("E01o", ELordExit);
            ECase("E01p", ETwoLordsSameParty);
            ECase("E01q", EFigureHomeGuess);
            ECase("E01r", EHospGuest);
            ECase("E01s", EDisplayGate); // v0.4 X: OFF hides the mention, ON shows it
            ECase("E01t", EGoodDeeds);
            ECase("E01u", ESiegeDeed);
            ECase("E01v", EThanks);
            // v0.4 N1 (review 09): both hooks are registered in every variant. EMark re-arms before the save (before the
            // variant's preparation, which is registered last), so the fixture's lord, contexts and figure are still live
            // after the reload and must be put back. Only the reload READS are variant-gated: the preparation cleared the
            // state they read, so EVariantTeardown keeps the teardown and skips them loudly.
            AutoTest.BeforeSave.Add(EMark);
            if (RemovalVariant) AutoTest.AfterReload.Add(EVariantTeardown);
            else AutoTest.AfterReload.Add(EAfterReload);
        }

        // v0.4 review 26: the E01 constituents are witnessed individually; the aggregate below fails on any that did
        // not execute clean, so a skipped or absent constituent can never report success. v0.4 X adds E01s (the display gate).
        internal static readonly string[] e1Constituents =
            System.Linq.Enumerable.Range(0, 22).Select(i => "E01" + (char)('a' + i)).ToArray(); // E01a–E01v
        internal static readonly HashSet<string> e1Executed = new HashSet<string>();
        internal static readonly HashSet<string> e1Skipped = new HashSet<string>();
        internal static readonly HashSet<string> e1Failed = new HashSet<string>();

        private static void ECase(string id, Func<List<string>> body)
        {
            cases++;
            e1Executed.Add(id);
            int before = problems.Count;
            ecomp.chronicle.Revision++; // bust the mention cache: every case resolves fresh
            ChronicleLog.State snap = ecomp.chronicle.Snapshot();
            try
            {
                body();
                int added = problems.Count - before; // Expect persists immediately, so the delta is this case's own failures
                if (added == 0) Log.Message($"{T}{id}: ok");
                else { e1Failed.Add(id); Log.Message($"{T}{id}: FAILED ({added} new problem(s))"); }
            }
            catch (ESkip ex)
            {
                e1Skipped.Add(id);
                SkipNote($"{id}: SKIP ({ex.Message})");
            }
            catch (Exception e)
            {
                e1Failed.Add(id); // v0.4 item 26: a thrown case is a failed constituent, not an unwitnessed one
                problems.Add($"{id}: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{T}{id}: threw {e}");
            }
            finally
            {
                try { ecomp.chronicle.Restore(snap); }
                catch (Exception e) { problems.Add($"{id}: the clean-up threw {e.GetType().Name}: {e.Message}"); }
            }
        }

        private static List<string> Bad() => new List<string>();

        private static void Expect(List<string> bad, string id, bool ok, string message)
        {
            // v0.4 review 26: persist immediately — a late ESkip can no longer lose the failures collected before it.
            // The passed list is vestigial; the shared problems list is the record.
            if (!ok) problems.Add($"{id}: {message}");
        }

        // ---- Building the fixture ------------------------------------------------------------------------------------

        private static void EBuild()
        {
            ecomp = LivingWorldComponent.Instance;
            emap = Neighbourhood.Home;
            if (ecomp == null || emap == null) throw new ESkip("no component or no home map");
            foreach (Faction cand in Find.FactionManager.AllFactionsListForReading)
            {
                if (!FactionState.IsSimulated(cand) || cand.defeated || cand.def.permanentEnemy) continue;
                FactionState fs = ecomp.StateFor(cand);
                if (fs == null) continue;
                List<CompSettlementLife> ts = fs.settlements.Where(s => s != null && s.Active && s.Settlement != null && s.Settlement.Spawned && s.Settlement.Faction == cand).ToList();
                if (ts.Count < 2) continue;
                Settlement capital = SettlementOps.CapitalOf(cand);
                etown = ts.FirstOrDefault(s => s.Settlement.ID != capital?.ID) ?? ts[0];
                etown2 = ts.First(s => s != etown);
                efaction = cand;
                break;
            }
            if (efaction == null) throw new ESkip("no simulated faction with two spawned towns");
            efactionOther = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f != efaction && !f.IsPlayer);
            if (efactionOther == null) throw new ESkip("no other faction to blame an account on");
            efactionLoadId = efaction.loadID;
            eotherLoadId = efactionOther.loadID;
            etownId = etown.Settlement.ID;
            etown2Id = etown2.Settlement.ID;

            ewasFigures = LivingWorldMod.Stored.figures;
            ewasWarDead = LivingWorldMod.Stored.warDead;
            ewasArmed = WarDead.Armed;
            esettingsTaken = true;
            LivingWorldMod.Stored.figures = true;
            LivingWorldMod.Stored.warDead = true;
            WarDead.Armed = true;

            // The credited return: a colonist kills a traveller of the town, the body goes into a caravan standing at
            // the town and is returned there personally.
            Pawn colonist = EFreshColonist();
            evictim = EFreshPawn(efaction);
            Find.WorldPawns.PassToWorld(evictim, PawnDiscardDecideMode.KeepForever);
            var fig = new Figure
            {
                id = ecomp.NextId(), pawn = evictim, role = FigureRole.Traveller, status = FigureStatus.Active,
                factionId = efaction.loadID, homeId = etown.Settlement.ID, homeName = etown.Settlement.Label, name = evictim.Name.ToStringFull, sinceTicks = SimClock.Now,
            };
            ecomp.figures.Add(fig);
            efigId = fig.id;
            Figures.ResetCache();
            GenSpawn.Spawn(evictim, ECell(), emap);
            ecomp.revenge.Clear();
            evictim.Kill(new DamageInfo(DamageDefOf.Cut, 999f, instigator: colonist));
            WarDeadRecord r = WarDead.For(evictim);
            if (r == null) throw new ESkip("the kill made no request");
            ecaravan = RoadChecks.MakeCaravan(etown.Settlement.Tile, EFreshColonist());
            ECarry(r, ecaravan);
            if (!WarDead.Return(r.id, ecaravan, etown.Settlement)) throw new ESkip("the credited return was refused");
            RoadChecks.DisposeCaravan(ecaravan);
            ecaravan = null;
            ecredit = ecomp.chronicle.entries.LastOrDefault(e => e.defName == LWChronicleDefOf.LW_WarDeadReturned.defName);
            if (ecredit == null) throw new ESkip("the return recorded no account");
            ecreditId = ecredit.id;

            EArmVisitor();
            if (ecredit.ticksAbs > earrivalAbs || ecredit.id >= eactx.id) throw new ESkip("the credit does not predate the group's registration");
        }

        /// <summary>The visitor: a real party context registered through the visit-scope path, a lord on the home map.</summary>
        private static void EArmVisitor()
        {
            edparty = WorldParty.Launch(LWPartyDefOf.LW_Visitors, efaction, etown.Settlement, emap.Parent);
            evisitor = EFreshPawn(efaction);
            GenSpawn.Spawn(evisitor, ECell(), emap);
            Bridge.Scope = EVisitTemplate();
            elord = LordMaker.MakeNewLord(efaction, new LordJob_VisitColony(efaction, ECell()), emap, new List<Pawn> { evisitor });
            Bridge.Scope = null;
            edparty.Destroy(); // bookkeeping only: no party may arrive under the fixture's claim
            evisitorId = evisitor.thingIDNumber; // v0.4 N28: track the arm so the variant teardown finds the pawn that crossed the save
            eactx = Bridge.ContextOf(elord);
            if (eactx == null || eactx.kind != ContextKind.Visit || eactx.partyId < 0 || eactx.originId != etown.Settlement.ID || eactx.factionId != efaction.loadID)
                throw new ESkip("the visit lord got no matching context");
            eactxId = eactx.id;
            elordLoadId = elord.loadID;
            earrivalAbs = SimClock.TicksAbs - (Find.TickManager.TicksGame - eactx.createdTicks);
            eexpected = MentionText(evisitor, ecredit);
        }

        private static string MentionText(Pawn visitor, ChronicleEntry credit) =>
            "LW_Followup_ReturnMention".Translate(visitor.Named("VISITOR"), credit.DateString.Named("DATE"), credit.text.Named("ACCOUNT")).Resolve();

        private static IncidentContext EVisitTemplate(int? partyId = null, ContextKind kind = ContextKind.Visit) =>
            new IncidentContext
            {
                kind = kind, originId = etown.Settlement.ID, originName = etown.Settlement.Label, factionId = efaction.loadID,
                partyId = partyId ?? edparty.ID, createdTicks = Find.TickManager.TicksGame, mapLabel = emap.Parent?.Label,
            };

        private static Pawn EFreshPawn(Faction f) => PawnGenerator.GeneratePawn(new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));

        private static Pawn EFreshColonist() => PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));

        private static IntVec3 ECell() => CellFinder.TryFindRandomCellNear(emap.Center, emap, 12, c => c.Standable(emap), out IntVec3 cell) ? cell : emap.Center;

        private static void ECarry(WarDeadRecord r, Caravan car)
        {
            Corpse corpse = WarDead.BodyOf(r);
            if (corpse.Spawned) corpse.DeSpawn();
            else corpse.holdingOwner?.Remove(corpse);
            CaravanInventoryUtility.GiveThing(car, corpse);
        }

        private static void EDropPawn(Pawn p)
        {
            if (p == null || p.Discarded) return;
            if (p.Spawned) p.DeSpawn();
            if (!Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.Discard);
        }

        private static void ERemoveLord(Lord l)
        {
            if (l == null) return;
            if (emap.lordManager.lords.Contains(l)) emap.lordManager.RemoveLord(l);
            else emap.lordManager.lords.Remove(l);
            ecomp.contexts.RemoveAll(c => c.lordId == l.loadID);
        }

        private static void ERestoreSettings()
        {
            if (!esettingsTaken) return;
            esettingsTaken = false;
            LivingWorldMod.Stored.figures = ewasFigures;
            LivingWorldMod.Stored.warDead = ewasWarDead;
            WarDead.Armed = ewasArmed;
        }

        /// <summary>v0.4 N1: the removal variant's after-reload hook. The preparation cleared what the E1 reload reads
        /// assert, so the reads are skipped loudly; the teardown (contexts, figures, lord, settings) runs exactly as in
        /// the default run, by id only — the pre-reload pawn objects belong to the discarded world.</summary>
        private static void EVariantTeardown()
        {
            SkipNote("E01 afterreload: SKIP (the removal variant prepared before the save; the mention reads have nothing to read)");
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp != null)
            {
                comp.contexts.RemoveAll(c => c.lordId == elordLoadId);
                comp.figures.RemoveAll(f => f.id == efigId);
                Figures.ResetCache();
            }
            // v0.4 N28: removing the lord releases ownership but leaves the pawn spawned — resolve the fixture pawn
            // by its tracked id in the loaded world and drop it exactly as the default teardown does.
            if (evisitorId >= 0)
                foreach (Map m in Find.Maps)
                    foreach (Pawn p in m.mapPawns.AllPawnsSpawned.ToArray())
                        if (p.thingIDNumber == evisitorId) { EDropPawn(p); evisitorId = -1; }
            foreach (Map m in Find.Maps)
                foreach (Lord l in m.lordManager.lords.ToArray())
                    if (l.loadID == elordLoadId) m.lordManager.RemoveLord(l);
            ERestoreSettings();
        }

        // ---- The cases ------------------------------------------------------------------------------------------------

        private static List<string> EPositive()
        {
            var bad = Bad();
            // v0.4 25: ReturnMention is an RNG-free read - bracketed cold (first call fills the cache) then warm (cache hit).
            Rand.PushState(0x61117); float mR1 = Rand.Value; Rand.PopState();
            Rand.PushState(0x61117);
            string m = EMention(ecomp, evisitor, SimClock.TicksAbs);
            string mCached = EMention(ecomp, evisitor, SimClock.TicksAbs);
            float mR2 = Rand.Value;
            Rand.PopState();
            Expect(bad, "E01a", mR1.Equals(mR2), $"ReturnMention consumed RNG ({mR1} -> {mR2})");
            Expect(bad, "E01a", m == eexpected, $"the mention is not the keyed line: {m ?? "(null)"}");
            Expect(bad, "E01a", m != null && m.Contains(ecredit.text), "the mention does not carry the entire saved account");
            Expect(bad, "E01a", m != null && m.Contains(ecredit.DateString), "the mention does not carry the account's date");
            Expect(bad, "E01a", m != null && (m.Contains(evisitor.Name.ToStringShort) || m.Contains(evisitor.Name.ToStringFull)), "the mention does not name the visitor");
            Expect(bad, "E01a", mCached == m, "the cached mention differs");
            return bad;
        }

        private static List<string> EUrgentFamine()
        {
            var bad = Bad();
            CompSettlementLife life = etown;
            int wasFamine = life.famineDays;
            CaptiveNews wasNews = life.captiveNews;
            try
            {
                life.captiveNews = CaptiveNews.None;
                life.famineDays = 1;
                string lines = PawnInspect.ExtraLines(evisitor);
                Expect(bad, "E01b", lines != null && lines.Contains(eexpected), "the urgent famine did not preserve the mention");
                string starving = "LW_Inspect_Story_Starving".Translate().Resolve();
                Expect(bad, "E01b", lines != null && lines.Contains(starving), "the urgent famine story is missing");
            }
            finally { life.famineDays = wasFamine; life.captiveNews = wasNews; }
            return bad;
        }

        private static List<string> ERewardsUnchanged()
        {
            var bad = Bad();
            float goodwill = efaction.HasGoodwill ? efaction.PlayerGoodwill : 0f;
            float grudge = Diplomacy.GrudgeAgainst(ecomp.StateFor(efaction), Faction.OfPlayer);
            int letters = Find.LetterStack.LettersListForReading.Count;
            int stat = WarDead.StatReturned;
            for (int i = 0; i < 5; i++) EMention(ecomp, evisitor, SimClock.TicksAbs);
            PawnInspect.ExtraLines(evisitor);
            Expect(bad, "E01c", Math.Abs((efaction.HasGoodwill ? efaction.PlayerGoodwill : 0f) - goodwill) < 1e-4f, "the mention changed the goodwill");
            Expect(bad, "E01c", Math.Abs(Diplomacy.GrudgeAgainst(ecomp.StateFor(efaction), Faction.OfPlayer) - grudge) < 1e-4f, "the mention changed the grudge");
            Expect(bad, "E01c", Find.LetterStack.LettersListForReading.Count == letters, "the mention sent letters");
            Expect(bad, "E01c", WarDead.StatReturned == stat, "the mention returned a body");
            return bad;
        }

        private static List<string> ENestedTradeLord()
        {
            var bad = Bad();
            Pawn trader = EFreshPawn(efaction);
            GenSpawn.Spawn(trader, ECell(), emap);
            Bridge.Scope = EVisitTemplate();
            Lord tradeLord = LordMaker.MakeNewLord(efaction, new LordJob_TradeWithColony(efaction, ECell()), emap, new List<Pawn> { trader });
            Bridge.Scope = null;
            Expect(bad, "E01d", EMention(ecomp, trader, SimClock.TicksAbs) == null, "a nested trade lord inside Visit scope was not rejected");
            ERemoveLord(tradeLord);
            EDropPawn(trader);
            return bad;
        }

        private static List<string> EWrongKindContexts()
        {
            var bad = Bad();
            foreach (ContextKind kind in new[] { ContextKind.Trade, ContextKind.Aid, ContextKind.Raid })
            {
                Pawn p = EFreshPawn(efaction);
                GenSpawn.Spawn(p, ECell(), emap);
                Bridge.Scope = EVisitTemplate(kind: kind);
                Lord l = LordMaker.MakeNewLord(efaction, new LordJob_VisitColony(efaction, ECell()), emap, new List<Pawn> { p });
                Bridge.Scope = null;
                Expect(bad, "E01e", EMention(ecomp, p, SimClock.TicksAbs) == null, $"a {kind} context was not rejected");
                ERemoveLord(l);
                EDropPawn(p);
            }
            return bad;
        }

        private static List<string> EDuplicateContext()
        {
            var bad = Bad();
            var dup = new IncidentContext
            {
                id = ecomp.NextId(), kind = ContextKind.Visit, originId = etown.Settlement.ID, originName = etown.Settlement.Label,
                factionId = efaction.loadID, lordId = elord.loadID, partyId = eactx.partyId, createdTicks = eactx.createdTicks,
            };
            ecomp.contexts.Add(dup);
            Expect(bad, "E01f", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "a duplicate context was not rejected");
            ecomp.contexts.Remove(dup);
            Expect(bad, "E01f", EMention(ecomp, evisitor, SimClock.TicksAbs) == eexpected, "the mention did not return after the duplicate was removed");
            return bad;
        }

        private static List<string> EUnownedPawn()
        {
            var bad = Bad();
            elord.ownedPawns.Remove(evisitor);
            Expect(bad, "E01g", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "an unowned pawn was not rejected");
            elord.ownedPawns.Add(evisitor);
            Expect(bad, "E01g", EMention(ecomp, evisitor, SimClock.TicksAbs) == eexpected, "the mention did not return after re-ownership");
            return bad;
        }

        private static List<string> ENearestFallback()
        {
            var bad = Bad();
            ecomp.chronicle.entries.Remove(ecredit); // only the fallback credit may exist
            Pawn victim2 = EFreshPawn(efaction);
            Find.WorldPawns.PassToWorld(victim2, PawnDiscardDecideMode.KeepForever);
            var fig = new Figure
            {
                id = ecomp.NextId(), pawn = victim2, role = FigureRole.Traveller, status = FigureStatus.Active,
                factionId = efaction.loadID, homeId = etown.Settlement.ID, homeName = etown.Settlement.Label, name = victim2.Name.ToStringFull, sinceTicks = SimClock.Now,
            };
            ecomp.figures.Add(fig);
            Figures.ResetCache();
            GenSpawn.Spawn(victim2, ECell(), emap);
            ecomp.revenge.Clear();
            Pawn carrier = EFreshColonist();
            victim2.Kill(new DamageInfo(DamageDefOf.Cut, 999f, instigator: carrier));
            WarDeadRecord r = WarDead.For(victim2);
            if (r == null) throw new ESkip("the second kill made no request");
            Caravan car = RoadChecks.MakeCaravan(etown2.Settlement.Tile, EFreshColonist());
            ECarry(r, car);
            Settlement townObj = etown.Settlement;
            townObj.SetFaction(efactionOther); // the home is no longer theirs: the return falls back to another town
            try
            {
                Expect(bad, "E01h", WarDead.Return(r.id, car, etown2.Settlement), "the fallback return was refused");
                ChronicleEntry fb = ecomp.chronicle.entries.LastOrDefault(e => e.defName == LWChronicleDefOf.LW_WarDeadReturned.defName);
                Expect(bad, "E01h", fb != null && fb.worldObjectId == etown2Id && fb.factionB == efaction.loadID, "the fallback credit is not at the recipient town");
                Expect(bad, "E01h", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "a fallback credit at another town was not rejected");
            }
            finally
            {
                townObj.SetFaction(efaction);
                RoadChecks.DisposeCaravan(car);
                EDropPawn(victim2);
                EDropPawn(carrier);
                ecomp.figures.Remove(fig);
                Figures.ResetCache();
            }
            return bad;
        }

        private static List<string> EOldTownOnly()
        {
            var bad = Bad();
            ecomp.chronicle.entries.Remove(ecredit);
            ecomp.chronicle.entries.Add(new ChronicleEntry
            {
                id = eactx.id - 1, ticksAbs = earrivalAbs - GenDate.TicksPerDay / 2, defName = LWChronicleDefOf.LW_WarDeadReturned.defName,
                text = "An old town's account.", factionA = Faction.OfPlayer.loadID, factionB = efaction.loadID, worldObjectId = etown2Id, involvesPlayer = true,
            });
            Expect(bad, "E01i", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "an old town's account was not rejected");
            return bad;
        }

        private static List<string> EWrongFactionAccount()
        {
            var bad = Bad();
            ecomp.chronicle.entries.Remove(ecredit);
            ecomp.chronicle.entries.Add(new ChronicleEntry
            {
                id = eactx.id - 1, ticksAbs = earrivalAbs - GenDate.TicksPerDay / 2, defName = LWChronicleDefOf.LW_WarDeadReturned.defName,
                text = "Another faction's account.", factionA = Faction.OfPlayer.loadID, factionB = eotherLoadId, worldObjectId = etownId, involvesPlayer = true,
            });
            Expect(bad, "E01j", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "a wrong-faction account was not rejected");
            return bad;
        }

        private static List<string> ELaterCredit()
        {
            var bad = Bad();
            ecomp.chronicle.entries.Remove(ecredit);
            ecomp.chronicle.entries.Add(new ChronicleEntry
            {
                id = eactx.id - 1, ticksAbs = earrivalAbs + 10, defName = LWChronicleDefOf.LW_WarDeadReturned.defName,
                text = "A later account.", factionA = Faction.OfPlayer.loadID, factionB = efaction.loadID, worldObjectId = etownId, involvesPlayer = true,
            });
            Expect(bad, "E01k", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "a later credit was not rejected");
            return bad;
        }

        private static List<string> EExactExpiry()
        {
            var bad = Bad();
            int was = ecredit.ticksAbs;
            try
            {
                ecredit.ticksAbs = earrivalAbs - GenDate.TicksPerDay * 30; // exactly 30 days: outside the window
                ecomp.chronicle.Revision++; // the direct mutation stands in for a world change
                Expect(bad, "E01l", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "exactly 30 days was not rejected");
                ecredit.ticksAbs = earrivalAbs - (GenDate.TicksPerDay * 30 - 1); // 30 days minus one tick: inside
                ecomp.chronicle.Revision++;
                string want = MentionText(evisitor, ecredit); // the account's date rides on the mutated ticksAbs
                Expect(bad, "E01l", EMention(ecomp, evisitor, SimClock.TicksAbs) == want, "30 days minus one tick was not accepted");
            }
            finally { ecredit.ticksAbs = was; }
            return bad;
        }

        private static List<string> EConquest()
        {
            var bad = Bad();
            Settlement townObj = etown.Settlement;
            townObj.SetFaction(efactionOther);
            try
            {
                Expect(bad, "E01m", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "a conquered origin was not rejected");
            }
            finally { townObj.SetFaction(efaction); }
            return bad;
        }

        private static List<string> ERemoval()
        {
            var bad = Bad();
            ecomp.preparedForRemoval = true;
            try
            {
                Expect(bad, "E01n", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "a prepared save was not rejected");
            }
            finally { ecomp.preparedForRemoval = false; }
            return bad;
        }

        private static List<string> ELordExit()
        {
            var bad = Bad();
            emap.lordManager.lords.Remove(elord);
            Expect(bad, "E01o", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "a lord that exited the map was not rejected");
            emap.lordManager.lords.Add(elord);
            Expect(bad, "E01o", EMention(ecomp, evisitor, SimClock.TicksAbs) == eexpected, "the mention did not return after the lord rejoined");
            return bad;
        }

        private static List<string> ETwoLordsSameParty()
        {
            var bad = Bad();
            Pawn second = EFreshPawn(efaction);
            GenSpawn.Spawn(second, ECell(), emap);
            Bridge.Scope = EVisitTemplate();
            Lord l2 = LordMaker.MakeNewLord(efaction, new LordJob_VisitColony(efaction, ECell()), emap, new List<Pawn> { second });
            Bridge.Scope = null;
            Expect(bad, "E01p", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "two visit lords claiming one party were not rejected");
            ERemoveLord(l2);
            EDropPawn(second);
            Expect(bad, "E01p", EMention(ecomp, evisitor, SimClock.TicksAbs) == eexpected, "the mention did not return after the second lord was removed");
            return bad;
        }

        private static List<string> EFigureHomeGuess()
        {
            var bad = Bad();
            var fig = new Figure
            {
                id = ecomp.NextId(), pawn = evisitor, role = FigureRole.Merchant, status = FigureStatus.Active,
                factionId = efaction.loadID, homeId = etown2Id, homeName = etown2.Settlement.Label, name = evisitor.Name.ToStringFull, sinceTicks = SimClock.Now,
            };
            ecomp.figures.Add(fig);
            Figures.ResetCache();
            try
            {
                ecomp.chronicle.entries.Remove(ecredit);
                ecomp.chronicle.entries.Add(new ChronicleEntry
                {
                    id = eactx.id - 1, ticksAbs = earrivalAbs - GenDate.TicksPerDay / 2, defName = LWChronicleDefOf.LW_WarDeadReturned.defName,
                    text = "A guessed home's account.", factionA = Faction.OfPlayer.loadID, factionB = efaction.loadID, worldObjectId = etown2Id, involvesPlayer = true,
                });
                Expect(bad, "E01q", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "a figure home guess was not rejected");
            }
            finally
            {
                ecomp.figures.Remove(fig);
                Figures.ResetCache();
            }
            return bad;
        }

        private static List<string> EHospGuest()
        {
            var bad = Bad();
            // v0.4 item 26: a Hospitality skip must not return normally — ECase would count the case as executed clean
            // and the aggregate would report success. Throw ESkip so the constituent is witnessed as skipped.
            if (!HospitalityCompat.Active) throw new ESkip("Hospitality is not active in this run");
            Type guest = HospitalityCompat.VisitorWorkerType?.Assembly?.GetType("Hospitality.LordJob_VisitColony");
            if (guest == null) throw new ESkip("the Hospitality guest job type was not found");
            Pawn gp = EFreshPawn(efaction);
            GenSpawn.Spawn(gp, ECell(), emap);
            object job = Activator.CreateInstance(guest);
            guest.GetField("faction")?.SetValue(job, efaction);
            guest.GetField("chillSpot")?.SetValue(job, ECell());
            guest.GetField("stayDuration")?.SetValue(job, 60000);
            guest.GetField("getUpsetWhenLost")?.SetValue(job, false);
            Bridge.Scope = EVisitTemplate(partyId: ecomp.NextId()); // its own party: the fixture's group must not read as a second claimant
            Lord gl = LordMaker.MakeNewLord(efaction, (LordJob)job, emap, new List<Pawn> { gp });
            Bridge.Scope = null;
            string want = MentionText(gp, ecredit);
            try
            {
                Expect(bad, "E01r", EMention(ecomp, gp, SimClock.TicksAbs) == want, $"the supported Hospitality guest was not credited: {EMention(ecomp, gp, SimClock.TicksAbs) ?? "(null)"}");
            }
            finally
            {
                ERemoveLord(gl);
                EDropPawn(gp);
            }
            return bad;
        }

        private static List<string> EGoodDeeds()
        {
            var bad = Bad();
            ecomp.chronicle.entries.Remove(ecredit);
            foreach (ChronicleEventDef def in new[]
            {
                LWChronicleDefOf.LW_AidDelivered, LWRoadContractDefOf.LW_RoadContractDone, LWChronicleDefOf.LW_PrisonerReleased
            })
            {
                var entry = new ChronicleEntry
                {
                    id = eactx.id - 1, ticksAbs = earrivalAbs - 100, defName = def.defName, text = "Account " + def.defName,
                    factionA = Faction.OfPlayer.loadID, factionB = eotherLoadId, worldObjectId = etownId, involvesPlayer = true,
                };
                ecomp.chronicle.entries.Add(entry);
                ecomp.chronicle.Revision++;
                Expect(bad, "E01t", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, def.defName + ": wrong faction was credited");
                entry.factionB = efaction.loadID;
                ecomp.chronicle.Revision++;
                Expect(bad, "E01t", EMention(ecomp, evisitor, SimClock.TicksAbs) == MentionText(evisitor, entry), def.defName + ": matching deed was not credited");
                ecomp.chronicle.entries.Remove(entry);
                ecomp.chronicle.Revision++;
            }
            return bad;
        }

        private static List<string> ESiegeDeed()
        {
            var bad = Bad();
            ecomp.chronicle.entries.Remove(ecredit);
            var siege = new ChronicleEntry
            {
                id = eactx.id - 1, ticksAbs = earrivalAbs - 100, defName = LWChronicleDefOf.LW_ColonyBrokeSiege.defName,
                text = "Siege account", factionA = Faction.OfPlayer.loadID, factionB = eotherLoadId, worldObjectId = etown2Id, involvesPlayer = true,
            };
            ecomp.chronicle.entries.Add(siege);
            ecomp.chronicle.Revision++;
            Expect(bad, "E01u", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "a siege account at another town was credited");
            siege.worldObjectId = etownId;
            ecomp.chronicle.Revision++;
            Expect(bad, "E01u", EMention(ecomp, evisitor, SimClock.TicksAbs) == MentionText(evisitor, siege), "siege relief at the visitor's town was not credited");
            siege.factionB = efaction.loadID;
            ecomp.chronicle.Revision++;
            Expect(bad, "E01u", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "the besieger thanked the colony for breaking the siege");
            siege.factionB = eotherLoadId;
            ecomp.chronicle.Revision++;
            var aid = new ChronicleEntry
            {
                id = eactx.id - 2, ticksAbs = earrivalAbs - 50, defName = LWChronicleDefOf.LW_AidDelivered.defName,
                text = "Aid account", factionA = Faction.OfPlayer.loadID, factionB = efaction.loadID, worldObjectId = etownId, involvesPlayer = true,
            };
            ecomp.chronicle.entries.Add(aid);
            ecomp.chronicle.Revision++;
            string latest = EMention(ecomp, evisitor, SimClock.TicksAbs);
            Expect(bad, "E01u", latest == MentionText(evisitor, aid) && !latest.Contains(siege.text), "more than one deed was thanked or the latest was not chosen");
            return bad;
        }

        /// <summary>The first group from the town that arrives after a good deed thanks the colony for that very deed, in place of its news, without a letter; the
        /// next one brings the news. What visitors tell follows the last deed, good or bad, and hunger at home comes before it. A raid by the colony or a change of
        /// hands after the deed ends the thanks; one before it does not. The same news is told once, and newer news again.</summary>
        private static List<string> EThanks()
        {
            var bad = Bad();
            const string id = "E01v", news = "Thanks test: the wells of the town ran dry.";
            bool wasRecalls = LivingWorldMod.Stored.showVisitorRecalls, wasFigures = LivingWorldMod.Stored.figures;
            var was = (etown.captiveNews, etown.captiveNewsTick, etown.famineDays, etown.hunger, etown.hooked);
            Settlement home = etown.Settlement;
            var asked = new List<AidRequest>();

            ChronicleEntry Deed(string def, int other, string text = "Thanks test: a deed.", int daysAgo = 0)
            {
                bool theirs = def is "LW_Famine" or "LW_SettlementCaptured" or "LW_SettlementReclaimed";
                var e = new ChronicleEntry
                {
                    id = ecomp.NextId(), ticksAbs = SimClock.TicksAbs - daysAgo * GenDate.TicksPerDay, defName = def, text = text, tile = home.Tile,
                    factionA = theirs ? efaction.loadID : Faction.OfPlayer.loadID, factionB = other, worldObjectId = etownId, involvesPlayer = !theirs,
                };
                ecomp.chronicle.entries.Add(e);
                ecomp.chronicle.Revision++;
                return e;
            }

            (List<string> told, string teller, bool glad, IncidentContext ctx) Arrive()
            {
                Messages.Clear(); // the game takes no message whose words still stand on the screen
                var before = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
                Pawn p = EFreshPawn(efaction);
                GenSpawn.Spawn(p, ECell(), emap);
                Bridge.Scope = EVisitTemplate(partyId: ecomp.NextId());
                Lord lord = null;
                try
                {
                    lord = LordMaker.MakeNewLord(efaction, new LordJob_VisitColony(efaction, ECell()), emap, new List<Pawn> { p });
                    List<IArchivable> came = Find.Archive.ArchivablesListForReading.Where(a => !before.Contains(a)).ToList();
                    Expect(bad, id, !came.OfType<Letter>().Any(), "the group's arrival sent a letter");
                    bool glad = p.needs?.mood?.thoughts.memories.Memories.Any(m => m.def.defName == "LW_Visitor_ColonyHelped") == true;
                    return (came.OfType<Message>().Select(m => m.text).ToList(), p.LabelShort, glad, Bridge.ContextOf(lord));
                }
                finally
                {
                    Bridge.Scope = null;
                    ERemoveLord(lord);
                    EDropPawn(p);
                }
            }

            try
            {
                LivingWorldMod.Stored.showVisitorRecalls = true;
                LivingWorldMod.Stored.figures = false; // no known person takes the visitor's place
                (etown.captiveNews, etown.famineDays, etown.hunger, etown.hooked) = (CaptiveNews.None, 0, 0f, 0f);
                foreach ((string def, string key, CommodityDef good) in new (string, string, CommodityDef)[]
                {
                    ("LW_ColonyBrokeSiege", "LW_Thanks_Siege", null), ("LW_ColonySavedTown", "LW_Thanks_Threat", null), ("LW_AidDelivered", "LW_Thanks_Goods", LWDefOf.LW_Food), ("LW_AidDelivered", "LW_Thanks_Goods", LWDefOf.LW_Medicine),
                    ("LW_AidDelivered", "LW_Thanks_Help", null), ("LW_PrisonerReleased", "LW_Thanks_Freed", null), ("LW_WarDeadReturned", "LW_Thanks_Dead", null),
                    ("LW_RoadContractDone", "LW_Thanks_Road", null), ("LW_PatientHome", "LW_Thanks_Patient", null),
                })
                {
                    string what = def + (good == null ? "" : " " + good.label);
                    ecomp.aidRequests.RemoveAll(asked.Contains);
                    asked.Clear();
                    ecomp.chronicle.entries.RemoveAll(e => e.worldObjectId == etownId);
                    if (good != null)
                    {
                        asked.Add(new AidRequest { id = ecomp.NextId(), settlementId = etownId, issuerFactionId = efaction.loadID, settlementName = home.Label, commodity = good, wanted = 300f, delivered = 300f, done = true });
                        ecomp.aidRequests.AddRange(asked);
                    }
                    Deed("LW_Famine", -1, news);
                    Deed(def, def == "LW_ColonyBrokeSiege" ? eotherLoadId : efaction.loadID);
                    string Thanks(string teller) => key.Translate(teller.Named("TELLER"), home.Label.Named("HOME"), (good?.label ?? "?").Named("GOOD")).Resolve();
                    Expect(bad, id, VisitorStories.StoryOf(ecomp, home).ToString() == "ColonyHelped", $"{what}: visitors tell of {VisitorStories.StoryOf(ecomp, home)}");
                    var first = Arrive();
                    Expect(bad, id, first.told.Count(t => t == Thanks(first.teller)) == 1, $"{what}: want once \"{Thanks(first.teller)}\", got " + string.Join(" | ", first.told));
                    Expect(bad, id, !first.told.Any(t => t.Contains(news)), $"{what}: the news was told on top of the thanks");
                    Expect(bad, id, first.glad, $"{what}: the visitor is not glad of it");
                    InteractionDef reward = VisitorStories.NewsInteraction(first.ctx);
                    Expect(bad, id, reward?.recipientThought?.defName == "LW_HeardThanks", $"{what}: no thanks for the first listener");
                    byte story = first.ctx.story;
                    first.ctx.story = (byte)HomeStory.None;
                    Expect(bad, id, VisitorStories.NewsInteraction(first.ctx) == reward, $"{what}: no personal thanks without general news");
                    first.ctx.story = story;
                    LivingWorldMod.Stored.showVisitorRecalls = false;
                    Expect(bad, id, VisitorStories.NewsInteraction(first.ctx) == null, $"{what}: thanks after switching recollections off");
                    LivingWorldMod.Stored.showVisitorRecalls = true;
                    first.ctx.newsTold++;
                    Expect(bad, id, VisitorStories.NewsInteraction(first.ctx) == InteractionDefOf.Chitchat, $"{what}: second listener gets thanks");
                    var second = Arrive();
                    Expect(bad, id, VisitorStories.NewsInteraction(second.ctx) == InteractionDefOf.Chitchat, $"{what}: next group gives thanks again");
                    Expect(bad, id, !second.told.Contains(Thanks(second.teller)) && !second.told.Any(t => t.Contains(news)), $"{what}: the next group thanks again, or announces news of the world: " + string.Join(" | ", second.told));
                }

                Deed("LW_ColonyRaidedTown", efaction.loadID);
                Expect(bad, id, VisitorStories.StoryOf(ecomp, home) == HomeStory.ColonyRaided, "a raid after the help is not what they tell of");
                Deed("LW_WarDeadReturned", efaction.loadID);
                Expect(bad, id, VisitorStories.StoryOf(ecomp, home).ToString() == "ColonyHelped", "help after a raid is not what they tell of");
                LivingWorldMod.Stored.showVisitorRecalls = false;
                var silent = Arrive();
                Expect(bad, id, !silent.glad && VisitorStories.NewsInteraction(silent.ctx) == null, "help was recalled with recollections off");
                Expect(bad, id, !silent.told.Contains("LW_Thanks_Dead".Translate(silent.teller.Named("TELLER"), home.Label.Named("HOME")).Resolve()), "thanks were said with the setting off");
                LivingWorldMod.Stored.showVisitorRecalls = true;
                etown.famineDays = 1;
                Expect(bad, id, VisitorStories.StoryOf(ecomp, home) == HomeStory.Starving, "thanks hide the hunger at home");
                var hungry = Arrive();
                Expect(bad, id, hungry.told.Contains("LW_Thanks_Dead".Translate(hungry.teller.Named("TELLER"), home.Label.Named("HOME")).Resolve()), "hungry visitors forgot their thanks: " + string.Join(" | ", hungry.told));
                etown.famineDays = 0;

                void After(string what, string key, bool thanked)
                {
                    var group = Arrive();
                    string thanks = key.Translate(group.teller.Named("TELLER"), home.Label.Named("HOME"), "?".Named("GOOD")).Resolve();
                    Expect(bad, id, group.told.Contains(thanks) == thanked, $"{what}: {(thanked ? "no thanks" : "thanks")}: " + string.Join(" | ", group.told));
                    ecomp.chronicle.entries.RemoveAll(e => e.worldObjectId == etownId);
                }

                ecomp.chronicle.entries.RemoveAll(e => e.worldObjectId == etownId);
                Deed("LW_AidDelivered", efaction.loadID, daysAgo: 25);
                Deed("LW_ColonyRaidedTown", efaction.loadID, daysAgo: 20);
                After("help 25 days ago, a raid 20 days ago", "LW_Thanks_Help", thanked: false);
                (etown.captiveNews, etown.captiveNewsTick) = (CaptiveNews.Released, Find.TickManager.TicksGame);
                Deed("LW_PrisonerReleased", efaction.loadID);
                var freed = Arrive();
                Expect(bad, id, VisitorStories.NewsInteraction(freed.ctx) == LWInteractionDefOf.LW_VisitorNewsKinReleased
                    && VisitorStories.NewsInteraction(Arrive().ctx) == InteractionDefOf.Chitchat, "release thanks did not end after one group");
                Deed("LW_PrisonerReleased", efaction.loadID);
                Deed("LW_ColonyRaidedTown", efaction.loadID);
                After("a prisoner freed, then a raid", "LW_Thanks_Freed", thanked: false);
                etown.captiveNews = CaptiveNews.None;
                foreach (string taken in new[] { "LW_SettlementCaptured", "LW_SettlementReclaimed" })
                {
                    Deed("LW_ColonyBrokeSiege", eotherLoadId);
                    Deed(taken, eotherLoadId);
                    After("a siege broken, then " + taken, "LW_Thanks_Siege", thanked: false);
                    Deed(taken, eotherLoadId);
                    Deed("LW_ColonyBrokeSiege", eotherLoadId);
                    After(taken + ", then a siege broken", "LW_Thanks_Siege", thanked: true);
                }
                Deed("LW_ColonyRaidedTown", efaction.loadID);
                Deed("LW_AidDelivered", efaction.loadID);
                After("a raid, then help", "LW_Thanks_Help", thanked: true);
            }
            finally
            {
                LivingWorldMod.Stored.showVisitorRecalls = wasRecalls;
                LivingWorldMod.Stored.figures = wasFigures;
                (etown.captiveNews, etown.captiveNewsTick, etown.famineDays, etown.hunger, etown.hooked) = was;
                ecomp.aidRequests.RemoveAll(asked.Contains);
            }
            return bad;
        }

        /// <summary>The display gate hides the mention on request; the WarDead subsystem switch does not hide saved accounts.</summary>
        private static List<string> EDisplayGate()
        {
            var bad = Bad();
            bool was = LivingWorldMod.Stored.showVisitorRecalls;
            bool wasFigures = LivingWorldMod.Stored.figures, wasWarDead = LivingWorldMod.Stored.warDead;
            try
            {
                LivingWorldMod.Stored.showVisitorRecalls = false;
                Expect(bad, "E01s", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "the mention is still shown with the setting off");
                string off = PawnInspect.ExtraLines(evisitor);
                Expect(bad, "E01s", off == null || !off.Contains(eexpected), "the inspect pane carries the mention with the setting off");
                LivingWorldMod.Stored.showVisitorRecalls = true;
                Expect(bad, "E01s", EMention(ecomp, evisitor, SimClock.TicksAbs) == eexpected, "the mention is not shown with the setting on");
                string on = PawnInspect.ExtraLines(evisitor);
                Expect(bad, "E01s", on != null && on.Contains(eexpected), "the inspect pane does not carry the mention with the setting on");
                LivingWorldMod.Stored.figures = false;
                LivingWorldMod.Stored.warDead = false;
                Expect(bad, "E01s", EMention(ecomp, evisitor, SimClock.TicksAbs) == eexpected, "the WarDead subsystem switch hid an existing mention");
            }
            finally
            {
                LivingWorldMod.Stored.showVisitorRecalls = was;
                LivingWorldMod.Stored.figures = wasFigures;
                LivingWorldMod.Stored.warDead = wasWarDead;
            }
            return bad;
        }

        // ---- Before the halfway save ---------------------------------------------------------------------------------

        /// <summary>
        /// Re-arm right before the save: the fixture's original visit lord leaves within a day of game time, so the
        /// save would otherwise capture a world without the group. A fresh visitor under a fresh visit lord is saved
        /// instead; the credited account itself is chronicle state and survives on its own.
        /// </summary>
        private static void EMark()
        {
            if (ecomp == null || evisitor == null || ecredit == null) return;
            try
            {
                if (ecaravan != null) { RoadChecks.DisposeCaravan(ecaravan); ecaravan = null; }
                Lord old = elord;
                Pawn oldVisitor = evisitor;
                ERemoveLord(old);
                EDropPawn(oldVisitor);
                if (oldVisitor != null)
                {
                    ecomp.figures.RemoveAll(f => f.pawn == oldVisitor); // the arrival may have registered one
                    Figures.ResetCache();
                }
                EArmVisitor();
            }
            catch (Exception e)
            {
                problems.Add($"E01 mark: threw {e.GetType().Name}: {e.Message}");
            }
        }

        // ---- After the halfway reload -------------------------------------------------------------------------------

        private static void EAfterReload()
        {
            if (ecomp == null || evisitor == null) { ERestoreSettings(); return; }
            ecomp = LivingWorldComponent.Instance;
            emap = Neighbourhood.Home;
            elord = null;
            foreach (Map m in Find.Maps)
                foreach (Lord l in m.lordManager.lords)
                    if (l.loadID == elordLoadId) { elord = l; emap = m; }
            evisitor = elord == null ? null : elord.ownedPawns.FirstOrDefault(p => p.Faction != null && p.Faction.loadID == efactionLoadId) ?? elord.ownedPawns.FirstOrDefault();
            eactx = ecomp?.contexts.FirstOrDefault(c => c.id == eactxId && c.lordId == elordLoadId);
            ecredit = ecomp?.chronicle.entries.FirstOrDefault(e => e.id == ecreditId);
            if (elord == null || evisitor == null || eactx == null || ecredit == null)
            {
                problems.Add("E01 afterreload: the fixture did not survive the reload");
                ERestoreSettings();
                return;
            }
            eexpected = MentionText(evisitor, ecredit);
            var bad = Bad();
            Expect(bad, "E01 afterreload", EMention(ecomp, evisitor, SimClock.TicksAbs) == eexpected, "the lazy first read after reload differs");
            elord.ownedPawns.Remove(evisitor);
            Expect(bad, "E01 afterreload", EMention(ecomp, evisitor, SimClock.TicksAbs) == null, "the unowned pawn was not rejected after reload");
            elord.ownedPawns.Add(evisitor);
            Expect(bad, "E01 afterreload", EMention(ecomp, evisitor, SimClock.TicksAbs) == eexpected, "the mention did not return after re-ownership");
            foreach (string s in bad) problems.Add(s);
            if (bad.Count == 0) Log.Message($"{T}E01 afterreload: ok");
            // Teardown: the fixture must not outlive the run.
            ecomp.contexts.RemoveAll(c => c.lordId == elordLoadId);
            if (emap.lordManager.lords.Contains(elord)) emap.lordManager.RemoveLord(elord);
            ecomp.figures.RemoveAll(f => f.id == efigId || f.pawn == evisitor);
            Figures.ResetCache();
            ERestoreSettings();
            EDropPawn(evisitor);
        }
    }
}