using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "diplomacy": the colony's envoys. Answers are forced (yes) so the effects can be checked: peace ends the
    /// hostility and keeps the gift, tribute comes home as silver, an ally answers a call to arms. One envoy walks the
    /// whole way there and back. It also holds the hired war bands (PLAN §4, step A2): offers and their reasons, the contract in every
    /// phase, both branches of a result, every call-off, the refund, and the contracts across the halfway save.
    /// </summary>
    public static partial class DiplomacyChecks
    {
        private static readonly List<string> problems = new List<string>();
        // By id, not reference: after the halfway save/reload the envoy is a new object.
        private static int walkerId = -1, walkerFaction = -1, answersBefore;
        private static bool walkerHome;

        public static void Register()
        {
            AutoTest.DailyMetrics.Add(HireMetrics);
            AutoTest.DailyMetrics.Add(SiegeMetrics);
            AutoTest.DailyMetrics.Add(ReclaimMetrics);
            AutoTest.Checks.Add(NoHireLeaks);
            if (AutoTest.Plan == "relief")
            {
                ReliefRegister();
                return;
            }
            if (AutoTest.Plan is "commshub" or "news") RegisterFactionNews();
            RegisterPeaceConversation();
            if (AutoTest.Plan == "commshub") RegisterRulerGoals();
            if (AutoTest.Plan != "diplomacy") return;
            AutoTest.BeforeSave.Add(() => hireSnapshot = HireSnapshot());
            AutoTest.AfterReload.Add(AfterReloadHires);
            AutoTest.Checks.Add(HireFinal);
            AutoTest.BeforeSave.Add(ArmsBeforeSave);
            AutoTest.AfterReload.Add(ArmsAfterReload);
            AutoTest.Checks.Add(ArmsFinal);
            AutoTest.BeforeSave.Add(SiegeBeforeSave);
            AutoTest.AfterReload.Add(SiegeAfterReload);
            AutoTest.Checks.Add(SiegeFinal);
            AutoTest.AfterReload.Add(ReclaimAfterReload);
            AutoTest.Checks.Add(ReclaimFinal);
            AutoTest.OnBegin.Add(Begin);
            AutoTest.Hourly.Add(() =>
            {
                if (walkerId >= 0 && !walkerHome && !WorldParty.All.Any(p => p.ID == walkerId))
                {
                    walkerHome = true;
                    Log.Message($"[LivingWorld:test] diplomacy: walking envoy done, answers {PlayerDiplomacy.StatPeaceAnswers - answersBefore}");
                }
            });
            AutoTest.Checks.Add(Checks);
            AutoTest.Checks.Add(WarEndRecords);
            AutoTest.Checks.Add(WarEndSentence);
            AutoTest.Checks.Add(StalemateWars);
            AutoTest.Checks.Add(StalematePirates);
            AutoTest.Checks.Add(StalemateMarch);
            AutoTest.Checks.Add(RedeclarePaths);
            AutoTest.Checks.Add(SweepExclusions);
            AutoTest.Checks.Add(AncientWarEnds);
            AutoTest.Checks.Add(DuplicateRecords);
            AutoTest.Checks.Add(StalematePlayerCall);
            AutoTest.Checks.Add(AncientWarEndEras);
            AutoTest.Checks.Add(OrdinaryWarEndEras);
            AutoTest.Checks.Add(StalemateLastId);
            AutoTest.Checks.Add(WarEndFixtureFinal);
            AutoTest.Checks.Add(LeaderReplaced);
            AutoTest.Checks.Add(LeaderFightsOn);
            AutoTest.Checks.Add(VisitorListFollows);
            AutoTest.Checks.Add(LostLeaderCounts);
            AutoTest.Checks.Add(LostLeader);
            AutoTest.Checks.Add(DeadRulersOath);
            RegisterCoherence();
        }

        static partial void RegisterFactionNews();
        static partial void RegisterPeaceConversation();

        /// <summary>Successive new leaders of one faction: each is of the ruling house (renamed heir) or founds a new one.</summary>
        private static void Houses(LivingWorldComponent comp)
        {
            foreach (string method in new[] { nameof(Faction.Notify_LeaderDied), nameof(Faction.Notify_LeaderLost) })
            {
                var hooks = Harmony.GetPatchInfo(AccessTools.DeclaredMethod(typeof(Faction), method));
                if (hooks?.Prefixes.Count(p => p.PatchMethod.DeclaringType == typeof(Patch_Faction_LeaderReplacement_Houses)) != 1
                    || hooks.Finalizers.Count(p => p.PatchMethod.DeclaringType == typeof(Patch_Faction_LeaderReplacement_Houses)) != 1)
                    problems.Add($"houses: missing or duplicate succession hooks on {method}");
            }
            FactionState fs = comp.factionStates.FirstOrDefault(x => x.faction != null && !x.faction.defeated && x.faction.leader?.Name is NameTriple && x.faction.def.humanlikeFaction);
            if (fs == null)
            {
                problems.Add("houses: no faction with a named leader");
                return;
            }
            Faction f = fs.faction;
            if (fs.house == null) Rulers.Succeed(fs, f.leader, succession: false);
            int renamed = 0, founded = 0;
            for (int i = 0; i < 8; i++)
            {
                string house = fs.house;
                fs.pendingNewHouse = false; // the daily chronicle would have taken the last one
                if (!f.TryGenerateNewLeader()) continue;
                var nt = (NameTriple)f.leader.Name;
                if (fs.houseLeaderId != f.leader.thingIDNumber) problems.Add("houses: the new leader's house was not decided");
                if (nt.Last != fs.house) problems.Add($"houses: leader {nt} is not of house {fs.house}");
                if (fs.house == house) renamed++;
                else founded++;
                if (fs.pendingNewHouse != (fs.house != house)) problems.Add("houses: a new house is not pending for the chronicle");
            }
            Log.Message($"[LivingWorld:test] houses: {f.Name} now {f.leader.Name.ToStringFull}{Rulers.HouseLabel(fs)}; same house {renamed}, new houses {founded}");
            if (renamed + founded == 0) problems.Add("houses: no new leader could be made");
        }

        // Simulate a split that leaves the silver on the ground. It must neither be destroyed nor credited.
        private static bool KeepSilver(Thing __instance, ref Thing __result)
        {
            if (__instance.def != ThingDefOf.Silver) return true;
            __result = __instance;
            return false;
        }

        internal static void BlockSilverSplit(Action action)
        {
            var harmony = new Harmony("LivingWorld.Testing.Silver");
            var target = AccessTools.Method(ThingDefOf.Silver.thingClass, nameof(Thing.SplitOff));
            var block = AccessTools.Method(typeof(DiplomacyChecks), nameof(KeepSilver));
            try
            {
                harmony.Patch(target, prefix: new HarmonyMethod(block));
                action();
            }
            finally { harmony.Unpatch(target, block); }
        }

        private static void Begin()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            comp.RebuildIndexes(seedMissing: true);
            StageEveryPairWarEnd(comp);
            Houses(comp);
            Map map = Neighbourhood.Home;
            PlayerDiplomacy.TestOutcome = true;
            var talkers = Find.FactionManager.AllFactionsListForReading
                .Where(f => FactionState.IsSimulated(f) && f.HasGoodwill && !f.def.permanentEnemy && PlayerDiplomacy.Destination(f, map) != null)
                .OrderBy(f => Find.WorldGrid.ApproxDistanceInTiles(map.Tile, PlayerDiplomacy.Destination(f, map).Tile)).ToList();
            if (talkers.Count < 3)
            {
                problems.Add("fewer than 3 factions to talk to");
                return;
            }
            Faction foe = talkers[0], weak = talkers[1], ally = talkers[2];
            // Peace: make them enemies first, then send a gift and answer at once.
            foe.TryAffectGoodwillWith(Faction.OfPlayer, -100 - foe.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
            Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = 3000;
            GenPlace.TryPlaceThing(silver, map.Center, map, ThingPlaceMode.Near);
            RejectedPeace(comp, map, foe, false);
            RejectedPeace(comp, map, weak, true);
            int had = Demands.ColonySilver(map), gift = PlayerDiplomacy.SuggestedGift();
            string cannot = PlayerDiplomacy.CannotSend(foe);
            int last = comp.StateFor(foe).lastPlayerEnvoyTick;
            BlockSilverSplit(() =>
            {
                if (PlayerDiplomacy.Send(foe, EnvoyMission.PlayerPeace, gift) != null || Demands.ColonySilver(map) != had
                    || comp.StateFor(foe).lastPlayerEnvoyTick != last) problems.Add("an uncollected gift cost silver or sent an envoy");
            });
            WorldParty peace = PlayerDiplomacy.Send(foe, EnvoyMission.PlayerPeace, gift);
            if (peace == null)
            {
                problems.Add("peace envoy not sent: " + cannot);
                return;
            }
            if (Demands.ColonySilver(map) != had - gift) problems.Add("peace gift not taken from the colony");
            if (peace.Faction != Faction.OfPlayer || peace.silver != gift) problems.Add("peace envoy: wrong faction or gift");
            if (PlayerDiplomacy.Send(foe, EnvoyMission.PlayerPeace) != null) problems.Add("a second envoy to the same faction was allowed");
            PlayerDiplomacy.Answer(peace);
            Log.Message($"[LivingWorld:test] diplomacy: peace with {foe.Name}: hostile={foe.HostileTo(Faction.OfPlayer)} goodwill={foe.PlayerGoodwill} envoy silver={peace.silver}");
            if (foe.HostileTo(Faction.OfPlayer)) problems.Add("peace accepted but still hostile");
            if (peace.silver > 0f) problems.Add("peace accepted but the envoy still carries the gift");
            peace.Disband();
            // Tribute from a weak neighbour: the silver comes home with the envoy.
            FactionState ws = comp.StateFor(weak);
            ws.treasury = 2000f;
            foreach (CompSettlementLife s in ws.settlements) s.garrison = 1f;
            comp.RebuildIndexes(seedMissing: false);
            ws.treasury = 49f;
            if (PlayerDiplomacy.CanDemandTribute(weak) || PlayerDiplomacy.TributeAmount(weak) != 0) problems.Add("unfunded tribute");
            ws.treasury = 2000f;
            if (!PlayerDiplomacy.CanDemandTribute(weak)) problems.Add($"cannot demand tribute from a weak faction (strength {ws.strength:F0})");
            else
            {
                WorldParty tribute = PlayerDiplomacy.Send(weak, EnvoyMission.PlayerTribute);
                ws.treasury = 99f;
                int amount = PlayerDiplomacy.TributeAmount(weak);
                PlayerDiplomacy.Answer(tribute);
                if (amount != 50 || ws.treasury != 49f || tribute.silver != 50f) problems.Add("tribute exceeded the treasury at arrival");
                int before = Demands.ColonySilver(map);
                PlayerDiplomacy.Notify_Home(tribute);
                Log.Message($"[LivingWorld:test] diplomacy: tribute {amount} from {weak.Name}, colony silver {before}->{Demands.ColonySilver(map)}");
                if (Demands.ColonySilver(map) != before + amount) problems.Add("tribute did not arrive at the colony");
                tribute.Disband();
            }
            // Call to arms: an ally against an enemy of the colony.
            ally.TryAffectGoodwillWith(Faction.OfPlayer, 100 - ally.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
            Faction enemy = PlayerDiplomacy.CallToArmsTargets(ally).FirstOrDefault();
            if (ally.PlayerRelationKind != FactionRelationKind.Ally) problems.Add("could not make an ally");
            else if (enemy == null) Log.Message("[LivingWorld:test] diplomacy: no enemy to call the ally against (skipped)");
            else
            {
                int bands = WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_WarBand && p.Faction == ally);
                WorldParty call = PlayerDiplomacy.Send(ally, EnvoyMission.PlayerCallToArms, enemy: enemy);
                PlayerDiplomacy.Answer(call);
                int after = WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_WarBand && p.Faction == ally);
                Log.Message($"[LivingWorld:test] diplomacy: {ally.Name} called against {enemy.Name}: hostile={ally.HostileTo(enemy)} war bands {bands}->{after}");
                if (!ally.HostileTo(enemy)) problems.Add("call to arms accepted but the ally is not at war");
                call.Disband();
                // Made peace with that enemy meanwhile: the call is no longer valid on arrival.
                enemy.TryAffectGoodwillWith(Faction.OfPlayer, 10 - enemy.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
                if (!enemy.HostileTo(Faction.OfPlayer) && PlayerDiplomacy.CallToArmsValid(ally, enemy)) problems.Add("call to arms still valid against a faction at peace with the colony");
            }
            // A ruler's audience, each proposal accepted: its effect must follow.
            AudienceChecks(comp, map, talkers);
            // The colony hires war bands (the walking envoy below is a faction of its own: the contracts left for the save use others).
            HireChecks(comp, map, talkers, foe);
            // One envoy walks there and back for real: peace with the nearest faction again.
            foe.TryAffectGoodwillWith(Faction.OfPlayer, -100 - foe.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
            comp.StateFor(foe).lastPlayerEnvoyTick = FactionState.Never;
            answersBefore = PlayerDiplomacy.StatPeaceAnswers;
            WorldParty walker = PlayerDiplomacy.Send(foe, EnvoyMission.PlayerPeace);
            walkerId = walker?.ID ?? -1;
            walkerFaction = foe.loadID;
            Log.Message($"[LivingWorld:test] diplomacy: walking envoy to {walker?.Destination?.Label}, ETA {walker?.TicksToArrive().ToStringTicksToPeriod()}");
            string status = PlayerDiplomacy.CannotSend(foe);
            Log.Message($"[LivingWorld:test] diplomacy: while walking: {status}");
            if (walker != null && (status == null || PlayerDiplomacy.EnvoyTo(foe) != walker)) problems.Add("an envoy on the way is not shown for its faction");
        }

        private static void AudienceChecks(LivingWorldComponent comp, Map map, List<Faction> talkers)
        {
            Faction host = talkers.FirstOrDefault(f => !f.HostileTo(Faction.OfPlayer) && f.leader != null);
            FactionState fs = host == null ? null : comp.StateFor(host);
            if (fs == null)
            {
                Log.Message("[LivingWorld:test] diplomacy: no friendly faction with a ruler for the audience (skipped)");
                return;
            }
            // An enemy with a town the colony could reach (within the neighbourhood), so "march with us" is possible.
            float range = Neighbourhood.Radius(map.Tile, Demands.Range);
            Faction enemy = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f != host && FactionState.IsSimulated(f) && !f.IsPlayer
                && comp.StateFor(f)?.settlements.Any(t => t.Active && SettlementOps.CanFall(t.Settlement) && Find.WorldGrid.ApproxDistanceInTiles(map.Tile, t.Settlement.Tile) <= range) == true);
            foreach (RulerGoalKind goal in new[] { RulerGoalKind.Prosper, RulerGoalKind.Conquer, RulerGoalKind.Expand, RulerGoalKind.Hold })
            {
                fs.goal = goal;
                fs.goalTargetId = goal == RulerGoalKind.Conquer ? enemy?.loadID ?? -1 : -1;
                // A colonist from the enemy's people: they should object to marching on their home.
                Pawn objector = null;
                if (goal == RulerGoalKind.Conquer && enemy != null && map.mapPawns.FreeColonists.FirstOrDefault() is Pawn c)
                {
                    objector = c;
                    comp.roots.RemoveAll(r => r.pawn == c);
                    var home = comp.StateFor(enemy).settlements.First(t => t.Active).Settlement;
                    comp.roots.Add(new PawnRoot { pawn = c, settlementId = home.ID, settlementName = home.Label, factionId = enemy.loadID });
                }
                int requests = comp.warRequests.Count, towns = fs.settlements.Count, silver = Demands.ColonySilver(map);
                RulerAudience.Open(host.leader, host, fs.settlements[0].Settlement);
                ChoiceLetter_RulerAudience l = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_RulerAudience>().LastOrDefault();
                if (l == null)
                {
                    problems.Add($"audience ({goal}): no letter");
                    continue;
                }
                l.Choices.First().action();
                comp.RebuildIndexes(seedMissing: false);
                bool ok = l.proposal switch
                {
                    AudienceProposal.TradePact => fs.tradePactUntil > Find.TickManager.TicksGame,
                    AudienceProposal.MarchWithUs => comp.warRequests.Count > requests && comp.warRequests[comp.warRequests.Count - 1].promised,
                    AudienceProposal.SettleNearby => fs.settlements.Count > towns,
                    _ => Demands.ColonySilver(map) == silver + l.giftSilver, // exactly the promised gift
                };
                Log.Message($"[LivingWorld:test] diplomacy: audience of {host.Name} with goal {goal}: {l.proposal} -> {(ok ? "ok" : "FAILED")}");
                if (objector != null && l.proposal == AudienceProposal.MarchWithUs)
                {
                    bool spoke = l.objectors.Contains(objector.thingIDNumber), hurt = objector.needs?.mood?.thoughts.memories.GetFirstMemoryOfDef(LWThoughtDefOf.LW_BetrayedHome) != null;
                    Log.Message($"[LivingWorld:test] diplomacy: {objector.LabelShort} objected={spoke}, betrayed thought={hurt}");
                    if (!spoke || !hurt) problems.Add("audience: a colonist from the target's people did not object or did not mind");
                }
                if (goal == RulerGoalKind.Conquer && enemy != null && l.proposal != AudienceProposal.MarchWithUs) problems.Add("audience: a conquering ruler with a reachable enemy town did not ask to march");
                if (!ok) problems.Add($"audience {l.proposal}: accepting had no effect");
            }
            // A declined march with two objectors: one colony deed naming both, not one per objector.
            if (enemy != null && map.mapPawns.FreeColonists.Count >= 2)
            {
                Settlement home = comp.StateFor(enemy).settlements.FirstOrDefault(t => t.Active)?.Settlement;
                var spoke = new List<Pawn>();
                foreach (Pawn c in map.mapPawns.FreeColonists.Take(2))
                {
                    comp.roots.RemoveAll(r => r.pawn == c);
                    if (home != null) comp.roots.Add(new PawnRoot { pawn = c, settlementId = home.ID, settlementName = home.Label, factionId = enemy.loadID });
                    spoke.Add(c);
                }
                int deedsBefore = comp.deeds.Count;
                var dl = new ChoiceLetter_RulerAudience { proposal = AudienceProposal.MarchWithUs };
                dl.objectors.Add(spoke[0].thingIDNumber);
                dl.objectors.Add(spoke[1].thingIDNumber);
                RulerAudience.Decline(dl);
                Deed d = comp.deeds.Count == deedsBefore + 1 ? comp.deeds[deedsBefore] : null;
                if (d == null) problems.Add($"audience decline: 2 objectors made {comp.deeds.Count - deedsBefore} deeds, expected 1");
                else
                {
                    if (d.pawn != null || d.name != Legends.ColonyDeedName) problems.Add($"audience decline: the deed hangs on {d.pawn?.LabelShort ?? "no pawn"} (name {d.name}), expected a colony deed");
                    foreach (Pawn c in spoke)
                    {
                        if (!d.text.Contains(c.Name?.ToStringShort ?? c.LabelShort)) problems.Add($"audience decline: the deed does not name {c.LabelShort}: \"{d.text}\"");
                        if (!Legends.Of(comp, c).Contains(d)) problems.Add($"audience decline: the deed is missing from {c.LabelShort}'s record");
                        if (!Legends.Of(comp, null, c.Name?.ToStringShort ?? c.LabelShort).Contains(d)) problems.Add($"audience decline: the deed is missing from {c.LabelShort}'s pawnless record");
                        if (c.needs?.mood?.thoughts.memories.GetFirstMemoryOfDef(LWThoughtDefOf.LW_StoodUpForHome) == null) problems.Add($"audience decline: {c.LabelShort} has no stood-up-for-home thought");
                    }
                }
                foreach (Pawn c in spoke) comp.roots.RemoveAll(r => r.pawn == c);
            }
        }

        private static IEnumerable<string> Checks()
        {
            foreach (string p in problems) yield return p;
            if (walkerId < 0) yield break;
            if (PlayerDiplomacy.StatPeaceAnswers <= answersBefore) yield return "walking envoy never got an answer";
            else if (!walkerHome)
            {
                // Where it stood when the run ended, so the line says what kept it out instead of only that it was out.
                WorldParty w = WorldParty.All.FirstOrDefault(p => p.ID == walkerId);
                yield return $"walking envoy never came home ({(w == null ? "the party is gone from the world" : $"still out: {w.Faction?.Name}, {w.kind?.label}, phase {w.phase}, tile {w.Tile}, to {w.Destination?.Label} {w.Destination?.Tile}, from {w.Origin?.Label}, mission {w.mission}, strength {w.strength:F0}, silver {w.silver:F0}, held until {w.holdUntilTick - Find.TickManager.TicksGame} by {w.holdBlockerId}, abroad to {w.lw_abroadUntil - Find.TickManager.TicksGame}")})";
            }
            Faction foe = LivingWorldComponent.Instance.FactionById(walkerFaction);
            if (foe != null && foe.HostileTo(Faction.OfPlayer) && PlayerDiplomacy.StatPeaceAnswers > answersBefore) yield return "walking envoy: peace accepted but still hostile";
        }

        // ---- Hired war bands (agency, step A2) ------------------------------------------------------------------

        // The scenario: one enemy of the colony that fights every hirer, the hirers (not the colony's enemies), a target town of the enemy.
        // Every case starts from HireReset (relations, garrisons, treasuries, the envoy cooldown). Contracts are checked through the real
        // path: the offer, HiredBands.Send, the envoy's answer (PlayerDiplomacy.Answer), the band's arrival (the party worker), the call-off.
        // The answers are forced (TestOutcome); where a fight is in question the target's garrison decides it (0: the band wins; a million: it
        // loses) and Battle.TestNoFall / TestFall decide whether a won fight takes or razes the town. Nothing is restored in the world: the
        // game is disposable (only the in-memory switches are put back).
        private static LivingWorldComponent hComp;
        private static Map hMap;
        private static Faction hEnemy, hFoe;
        private static readonly List<Faction> hHirers = new List<Faction>();
        private static Settlement hTarget;
        private static string hireSnapshot;
        private static int hireCases;
        private static int hireSkips; // v0.4 N29: cases skipped on a missing precondition, counted and reported (never silent)

        /// <summary>v0.4 N29: a dry check of the refund precondition - can the colony place <paramref name="amount"/> of
        /// silver back at the trade drop spot the refund (WorldParty.TryPlaceSilver) uses? It keys off the same
        /// DropCellFinder.TradeDropSpot and sums each cell's ACTUAL spare silver capacity (GridsUtility's
        /// GetItemStackSpaceLeftFor: merge room into the existing silver stacks plus the cell's free item slots), so a
        /// nearly full stack contributes only its remaining room and never a full free slot. Places nothing.</summary>
        private static bool ColonyCanTakeSilver(Map map, int amount)
        {
            if (map == null) return false;
            if (amount <= 0) return true;
            // v0.4 N29: the refund places every stack at one DropCellFinder.TradeDropSpot through GenPlace Near mode;
            // use the same drop spot and sum the real spare capacity instead of counting candidate cells as free slots.
            IntVec3 drop = DropCellFinder.TradeDropSpot(map);
            if (!drop.InBounds(map)) return false;
            Thing probe = ThingMaker.MakeThing(ThingDefOf.Silver); // the haul-destination acceptance predicate reads a thing, not a def
            long spare = 0;
            foreach (IntVec3 cell in GenRadial.RadialCellsAround(drop, 13, true))
            {
                if (spare >= amount) return true;
                if (!cell.InBounds(map)) continue;
                if (!GenSpawn.CanSpawnAt(ThingDefOf.Silver, cell, map, Rot4.North)) continue;
                if (cell.GetEdifice(map) is IHaulDestination hd && !hd.Accepts(probe)) continue;
                if (!Commissions.PayCell(cell, map)) continue;
                spare += cell.GetItemStackSpaceLeftFor(map, ThingDefOf.Silver);
            }
            return spare >= amount;
        }

        private static (bool hire, bool diplomacy, bool parties, bool warfare, int maxParties) hSet;

        private static void HExpect(string c, bool ok, string what)
        {
            if (!ok) problems.Add($"hire {c}: {what}");
        }

        private static void RestoreSettings()
        {
            LivingWorldSettings st = LivingWorldMod.Stored;
            st.hireWarBands = hSet.hire;
            st.simulateDiplomacy = hSet.diplomacy;
            st.worldParties = hSet.parties;
            st.simulateWarfare = hSet.warfare;
            st.maxParties = hSet.maxParties;
        }

        private static void HCase(string name, Action body)
        {
            int before = problems.Count;
            try
            {
                body();
            }
            catch (Exception e)
            {
                problems.Add($"hire {name}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                RestoreSettings();
                Battle.TestNoFall = true;
                Battle.TestFall = null;
                HiredBands.TestNoColony = false;
                PlayerDiplomacy.TestOutcome = true;
            }
            hireCases++;
            Log.Message($"[LivingWorld:test] hire: case '{name}' done, {problems.Count - before} problems");
        }

        /// <summary>Makes a pair hostile or at peace through vanilla's own goodwill (a few tries: vanilla pulls a change toward natural goodwill); false when the pair is still not in the wanted state.</summary>
        private static bool Relation(Faction a, Faction b, bool hostile)
        {
            for (int i = 0; i < 5 && a.HostileTo(b) != hostile; i++)
                a.TryAffectGoodwillWith(b, hostile ? a.GoodwillToMakeHostile(b) : 20 - a.GoodwillWith(b), canSendMessage: false, canSendHostilityLetter: false);
            return a.HostileTo(b) == hostile;
        }

        /// <summary>
        /// What vanilla's own rule (Faction.CanChangeGoodwillFor) refuses on for this pair, and where their goodwill and kind stand: the reason a goodwill flip
        /// did not take. Every condition of that rule is asked here, so the line names the one that refused.
        /// </summary>
        private static string RelationWhy(Faction a, Faction b, bool hostile)
        {
            if (a == null || b == null) return "a faction of the pair is gone";
            List<string> why = new List<string>();
            if (!a.HasGoodwill || !b.HasGoodwill) why.Add("one side has no goodwill to change");
            if (a.defeated) why.Add($"{a.Name} is defeated");
            if (b.defeated) why.Add($"{b.Name} is defeated");
            if (QuestUtility.IsGoodwillLockedByQuest(a, b)) why.Add("an ongoing quest locks their goodwill");
            if (a.def.permanentEnemy || b.def.permanentEnemy) why.Add($"a permanent-enemy def ({(a.def.permanentEnemy ? a.Name : b.Name)})");
            if (a.def.permanentEnemyToEveryoneExceptPlayer && !b.IsPlayer) why.Add($"{a.Name}'s def hates everyone but the colony");
            if (b.def.permanentEnemyToEveryoneExceptPlayer && !a.IsPlayer) why.Add($"{b.Name}'s def hates everyone but the colony");
            if (a.def.permanentEnemyToEveryoneExcept != null && !a.def.permanentEnemyToEveryoneExcept.Contains(b.def))
                why.Add($"{a.Name}'s def hates everyone but {string.Join("/", a.def.permanentEnemyToEveryoneExcept.Select(d => d.label))}");
            if (b.def.permanentEnemyToEveryoneExcept != null && !b.def.permanentEnemyToEveryoneExcept.Contains(a.def))
                why.Add($"{b.Name}'s def hates everyone but {string.Join("/", b.def.permanentEnemyToEveryoneExcept.Select(d => d.label))}");
            int want = hostile ? a.GoodwillToMakeHostile(b) : 20 - a.GoodwillWith(b);
            if (!a.CanChangeGoodwillFor(b, want)) why.Add($"vanilla's own rule refuses the call (change {want})");
            if (why.Count == 0)
                why.Add($"nothing in the rule refuses it, so the goodwill itself kept them {(a.HostileTo(b) ? "hostile" : "at peace")} ({a.Name} to {b.Name}: goodwill {a.GoodwillWith(b)}, base {a.BaseGoodwillWith(b)}, kind {a.RelationWith(b).kind})");
            return string.Join("; ", why);
        }

        /// <summary>
        /// The relation a case turns on, put and proved: vanilla's goodwill first, and when its own rule refuses that call (a permanent-enemy def, a quest lock, a
        /// defeated side) both sides' relation set directly, as the fixture found them and as every other check puts one. Loud either way: the direct route is
        /// named, and a pair neither route can move leaves the case to skip its part instead of judging a state it did not make.
        /// </summary>
        private static bool PairRelation(Faction a, Faction b, bool hostile, string note)
        {
            if (Relation(a, b, hostile)) return true;
            string why = RelationWhy(a, b, hostile);
            PutPair(a, b, hostile ? -100 : 20, hostile ? FactionRelationKind.Hostile : FactionRelationKind.Neutral);
            if (a.HostileTo(b) == hostile)
            {
                Log.Message($"[LivingWorld:test] {note}: {a.Name} and {b.Name} put {(hostile ? "at war" : "at peace")} directly (vanilla's goodwill would not take it: {why})");
                return true;
            }
            Log.Message($"[LivingWorld:test] {note}: skipped: {a.Name} and {b.Name} are still {(hostile ? "not hostile" : "hostile")} after both routes — {RelationWhy(a, b, hostile)}");
            return false;
        }

        private static void EnsureSilver(int amount)
        {
            int need = amount - Demands.ColonySilver(hMap);
            if (need <= 0) return;
            // Each stack on its own item-free cell: a stack placed "near" is topped into any silver lying short of full, and the start silver the pods
            // dropped (800, forbidden) does, so the colony would hold that much less than asked.
            foreach (IntVec3 cell in GenRadial.RadialCellsAround(hMap.Center, 20, true))
            {
                if (need <= 0) return;
                if (!cell.InBounds(hMap) || !cell.Standable(hMap) || cell.Fogged(hMap) || cell.GetFirstItem(hMap) != null) continue;
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = Mathf.Min(need, silver.def.stackLimit);
                need -= silver.stackCount;
                GenSpawn.Spawn(silver, cell, hMap);
            }
        }

        private static int ForbiddenSilver() => hMap.listerThings.ThingsOfDef(ThingDefOf.Silver).Where(t => !t.Spawned || t.IsForbidden(Faction.OfPlayer)).Sum(t => t.stackCount);

        private static CompSettlementLife LifeOf(Settlement s) => s.GetComponent<CompSettlementLife>();

        /// <summary>The towns of the enemy the colony could march on, nearest the colony first (the target first).</summary>
        private static List<Settlement> EnemyTowns() =>
            hComp.StateFor(hEnemy).settlements.Where(t => t.Active && t.Settlement.Faction == hEnemy && !SettlementOps.Protected(t.Settlement))
                .Select(t => t.Settlement).OrderBy(t => t == hTarget ? 0 : 1).ThenBy(t => Find.WorldGrid.ApproxDistanceInTiles(hMap.Tile, t.Tile)).ToList();

        private static void ResetProblem(string message)
        {
            if (!problems.Contains(message)) problems.Add(message);
        }

        /// <summary>The colony's silver as the last HireReset left it (a fixture that moves silver puts it back).</summary>
        private static int hResetSilver;

        private static void HireReset()
        {
            // A contract an earlier case left active would block every later offer from its hirer (the per-hirer cap), so one broken case
            // would poison the rest of the suite: tear the leftovers down here, loudly. The contracts kept for the save are made after the
            // last reset (KeepCases), so they are not touched.
            foreach (HireContract leaked in hComp.hires.Where(k => k.Active).ToList())
            {
                PartyById(leaked.envoyId)?.Disband();
                PartyById(leaked.bandId)?.Disband();
                leaked.phase = HirePhase.Void;
                leaked.endedTick = SimClock.Now;
                leaked.outcome = "fixture reset";
                Log.Message($"[LivingWorld:test] hire: the reset tore down a contract an earlier case left active ({leaked.id}, {leaked.hirerName} against {leaked.targetName})");
            }
            foreach (Faction h in hHirers)
            {
                Relation(h, Faction.OfPlayer, hostile: false);
                if (h.PlayerGoodwill < 10) h.TryAffectGoodwillWith(Faction.OfPlayer, 20 - h.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
                Relation(h, hEnemy, hostile: true);
                FactionState fs = hComp.StateFor(h);
                fs.lastPlayerEnvoyTick = FactionState.Never;
                fs.treasury = 5000f;
                foreach (CompSettlementLife s in fs.settlements)
                    if (s.Active && s.Settlement.Faction == h) s.garrison = 400f;
            }
            Relation(hEnemy, Faction.OfPlayer, hostile: true);
            foreach (Faction h in hHirers)
                if (h.HostileTo(Faction.OfPlayer) || !h.HostileTo(hEnemy)) ResetProblem($"hire: {h.Name} could not be put back at peace with the colony and at war with {hEnemy.Name}; the cases after this one are not reliable");
            if (!hEnemy.HostileTo(Faction.OfPlayer)) ResetProblem($"hire: {hEnemy.Name} could not be put back at war with the colony; the cases after this one are not reliable");
            LifeOf(hTarget).garrison = 0f;
            EnsureSilver(20000);
            if (Demands.ColonySilver(hMap) < 20000) ResetProblem($"hire: the colony holds {Demands.ColonySilver(hMap)} silver, not the 20000 the cases count on ({ForbiddenSilver()} more is forbidden or not on the ground)");
            hResetSilver = Demands.ColonySilver(hMap);
            PlayerDiplomacy.TestOutcome = true;
            Battle.TestNoFall = true;
            Battle.TestFall = null;
        }

        private static HireOffer OfferAgainst(Faction h, Settlement town) => HiredBands.Offers(h, town).FirstOrDefault();

        private static int LetterCount(string label) => Find.LetterStack.LettersListForReading.Count(l => l.Label.Resolve() == label.CapitalizeFirst());

        private static int HireChronicle() => hComp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_PlayerHiredBand);

        private static float EnemyGrudge() => Diplomacy.GrudgeAgainst(hComp.StateFor(hEnemy), Faction.OfPlayer);

        private static WorldParty PartyById(int id) => id < 0 ? null : WorldParty.All.FirstOrDefault(p => p.ID == id && !p.Destroyed);

        /// <summary>The offer sent for real: its contract and the envoy that carries it (null for either: a problem was added).</summary>
        private static HireContract SendHire(string c, Faction h, Settlement town, out WorldParty envoy)
        {
            envoy = null;
            HireOffer o = OfferAgainst(h, town);
            if (o.hirer == null || o.cannot != null)
            {
                problems.Add($"hire {c}: no offer from {h.Name} against {town?.Label}: {o.cannot}");
                return null;
            }
            HireContract k = HiredBands.Send(o);
            envoy = k == null ? null : PartyById(k.envoyId);
            if (k == null || envoy == null) problems.Add($"hire {c}: the offer from {h.Name} was not sent (contract {k?.id}, envoy {envoy != null})");
            return k;
        }

        /// <summary>A hire that was answered yes: the contract marches, its band is on the map, the envoy has gone home.</summary>
        private static HireContract MarchingHire(string c, Faction h, Settlement town, out WorldParty band)
        {
            band = null;
            HireContract k = SendHire(c, h, town, out WorldParty envoy);
            if (k == null) return null;
            PlayerDiplomacy.Answer(envoy);
            if (!envoy.Destroyed) envoy.Disband();
            band = PartyById(k.bandId);
            if (k.phase != HirePhase.Marching || band == null)
            {
                problems.Add($"hire {c}: the hire was not answered yes (phase {k.phase}, band {band != null})");
                return null;
            }
            return k;
        }

        private static void HireChecks(LivingWorldComponent comp, Map map, List<Faction> talkers, Faction foe)
        {
            hComp = comp;
            hMap = map;
            hFoe = foe;
            LivingWorldSettings st = LivingWorldMod.Stored;
            hSet = (st.hireWarBands, st.simulateDiplomacy, st.worldParties, st.simulateWarfare, st.maxParties);
            HiredBands.TestRange = 500f;
            try
            {
                HCase("win chance", WinChanceCase);
                HCase("outcome of an unknown byte", () => HExpect("phase byte", HiredBands.ReadPhase(200) == HirePhase.Void && HiredBands.ReadPhase((byte)HirePhase.Done) == HirePhase.Done, "an unknown phase must read as void, a known one as itself"));
                HCase("prune", PruneCase);
                if (!HireFixture(talkers)) return;
                HCase("offers", OffersCase);
                HCase("offer reasons", ReasonsCase);
                HCase("send, caps, refusal, a yes, the result", FlowCase);
                HCase("partial acceptance", PartialCase);
                HCase("not enough silver", NoSilverCase);
                HCase("moot at the answer", MootCases);
                HCase("envoy that never answered", EnvoyEndCases);
                HCase("call-offs", CallOffCases);
                HCase("hirer turns hostile", HostileCase);
                HCase("results, both branches", OutcomeCases);
                HCase("gizmo and dialog", UiCases);
                HCase("legacy mercenary", MercenaryCase);
                ArmsChecks();
                SiegeChecks();
                ReclaimChecks();
                HCase("prepare for removal", PrepareCase);
                HCase("contracts for the save", KeepCases);
            }
            finally
            {
                HiredBands.TestRange = null;
                HiredBands.TestNoColony = false;
                Battle.TestNoFall = false;
                Battle.TestFall = null;
                PlayerDiplomacy.TestOutcome = true;
            }
        }

        // ---- Pure --------------------------------------------------------------------------------------------

        private static ulong mcState;

        private static double McNext()
        {
            mcState ^= mcState >> 12;
            mcState ^= mcState << 25;
            mcState ^= mcState >> 27;
            return ((mcState * 2685821657736338717UL) >> 11) * (1.0 / 9007199254740992.0);
        }

        private static void WinChanceCase()
        {
            foreach (float r in new[] { 0.6f, 1f, 1.4f, 2f })
            {
                mcState = 20261028UL;
                int wins = 0;
                const int n = 20000;
                for (int i = 0; i < n; i++)
                {
                    double u1 = 0.75 + 0.5 * McNext(), u2 = 0.75 + 0.5 * McNext();
                    if (u1 * r > u2) wins++;
                }
                float mc = wins / (float)n, exact = Battle.WinChance(r);
                HExpect("win chance", Mathf.Abs(mc - exact) <= 0.01f, $"ratio {r}: closed form {exact:F4}, Monte Carlo {mc:F4}");
                HExpect("win chance", Mathf.Abs(Battle.WinChance(r) + Battle.WinChance(1f / r) - 1f) < 0.0001f, $"ratio {r}: the chances of both sides do not add up to 1");
            }
            HExpect("win chance", Battle.WinChance(0.5f) == 0f && Battle.WinChance(0f) == 0f && Battle.WinChance(1.7f) == 1f && Battle.WinChance(1000f) == 1f, "outside 0.6..1.667 the chance must be 0 or 1");
            float last = -1f;
            for (float r = 0.5f; r <= 1.8f; r += 0.01f)
            {
                float w = Battle.WinChance(r);
                HExpect("win chance", w >= last - 0.00001f && w >= 0f && w <= 1f, $"not monotonic or out of range at {r}");
                last = w;
            }
        }

        private static void PruneCase()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            List<HireContract> saved = comp.hires;
            int now = SimClock.Now;
            comp.hires = new List<HireContract>();
            try
            {
                // 24 ended a day apart, one over a year old, one still under way.
                for (int i = 0; i < 24; i++) comp.hires.Add(new HireContract { id = 1000 + i, phase = HirePhase.Done, endedTick = now - GenDate.TicksPerDay * (i + 1) - 7 });
                comp.hires.Add(new HireContract { id = 2000, phase = HirePhase.Void, endedTick = now - GenDate.TicksPerYear - 7 });
                comp.hires.Add(new HireContract { id = 2001, phase = HirePhase.Marching, createdTick = now - GenDate.TicksPerYear * 2 });
                HiredBands.Prune(comp);
                int ended = comp.hires.Count(h => !h.Active);
                HExpect("prune", ended == 20, $"{ended} ended contracts kept, expected 20");
                HExpect("prune", comp.hires.All(h => h.id != 2000), "a contract that ended over a year ago was kept");
                HExpect("prune", comp.hires.Any(h => h.id == 2001), "a contract under way was pruned");
                HExpect("prune", comp.hires.Where(h => !h.Active).All(h => h.id <= 1019), "the oldest ended contracts were not the ones dropped");
            }
            finally
            {
                comp.hires = saved;
            }
        }

        // ---- The scenario ----------------------------------------------------------------------------------------

        private static bool HireFixture(List<Faction> talkers)
        {
            var pool = talkers.Where(f => !f.defeated && hComp.StateFor(f)?.settlements.Any(s => s.Active) == true).ToList();
            hEnemy = pool.OrderByDescending(f => hComp.StateFor(f).settlements.Count(s => s.Active)).FirstOrDefault();
            hHirers.Clear();
            if (hEnemy != null) hHirers.AddRange(pool.Where(f => f != hEnemy).OrderBy(f => f == hFoe ? 1 : 0).ThenBy(f => f.loadID).Take(3));
            hComp.RebuildIndexes(seedMissing: false);
            if (hEnemy == null || hHirers.Count < 2)
            {
                problems.Add($"hire: not enough factions for the scenario (enemy {hEnemy?.Name}, hirers {hHirers.Count})");
                return false;
            }
            hTarget = hComp.StateFor(hEnemy).settlements.Where(t => t.Active && !SettlementOps.Protected(t.Settlement))
                .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(hMap.Tile, t.Settlement.Tile)).FirstOrDefault()?.Settlement;
            if (hTarget == null)
            {
                problems.Add("hire: the enemy has no town to march on");
                return false;
            }
            HireReset();
            foreach (Faction h in hHirers.ToArray())
            {
                HireOffer o = OfferAgainst(h, hTarget);
                if (!h.HostileTo(Faction.OfPlayer) && h.HostileTo(hEnemy) && o.cannot == null) continue;
                Log.Message($"[LivingWorld:test] hire: {h.Name} cannot be a hirer in this world: {o.cannot} (hostile to colony {h.HostileTo(Faction.OfPlayer)}, to the enemy {h.HostileTo(hEnemy)})");
                hHirers.Remove(h);
            }
            if (!hEnemy.HostileTo(Faction.OfPlayer) || hHirers.Count < 2)
            {
                problems.Add($"hire: the scenario could not be set up (enemy hostile to the colony: {hEnemy.HostileTo(Faction.OfPlayer)}, hirers: {hHirers.Count})");
                return false;
            }
            Log.Message($"[LivingWorld:test] hire: enemy {hEnemy.Name}, target {hTarget.Label} ({EnemyTowns().Count} towns to march on), hirers {string.Join(", ", hHirers.Select(h => h.Name))}");
            return true;
        }

        // ---- Offers --------------------------------------------------------------------------------------------

        private static void OffersCase()
        {
            const string c = "offers";
            HireReset();
            Faction h = hHirers[0];
            HireOffer o = OfferAgainst(h, hTarget);
            HireOffer plain = HiredBands.Offers(h).FirstOrDefault(x => x.enemy == hEnemy);
            HExpect(c, o.hirer == h && o.cannot == null, $"no offer from {h.Name}: {o.cannot}");
            HExpect(c, plain.hirer == h && plain.cannot == null && plain.target != null, $"the plain offers list has no offer against {hEnemy.Name}: {plain.cannot}");
            if (o.cannot != null) return;
            CompSettlementLife source = LifeOf(o.source), target = LifeOf(o.target);
            HExpect(c, o.source.Faction == h && o.target.Faction == hEnemy && o.target == hTarget, "the offer's towns do not belong to the hirer and the enemy");
            HExpect(c, source.garrison >= 120f && Mathf.Abs(o.strength - Tuning.T.hireShare * source.garrison) < 0.01f, $"strength {o.strength:F1} is not {Tuning.T.hireShare} of the source's garrison {source.garrison:F1}");
            HExpect(c, o.price % 50 == 0 && o.price >= Tuning.T.hireMinPrice, $"price {o.price}");
            string told = HiredBands.Describe(o);
            HExpect(c, told.Contains(BandSize.Word(o.strength)) && !told.Contains("strength"), $"the hire does not tell the band's strength ({o.strength:F0}) in words: '{told}'");
            HExpect(c, o.acceptChance >= 0.2f && o.acceptChance <= 0.95f && o.etaTicks > 0, $"acceptance {o.acceptChance:F2}, eta {o.etaTicks}");
            FactionState hs = hComp.StateFor(h);
            float att = o.strength * hs.TraitFactor(t => t.militarization) * KnowHow.BattleFactor(h);
            float hills = o.target.Tile.Tile?.hilliness >= Hilliness.LargeHills ? 1.2f : 1f;
            float def = (target.garrison + 10f) * target.Tier.fortification * hills * KnowHow.BattleFactor(hEnemy);
            HExpect(c, Mathf.Abs(o.odds - Battle.WinChance(att / def)) < 0.0001f, $"odds {o.odds:F3} against {Battle.WinChance(att / def):F3} worked out here");
            // A full garrison against a quoted half: the odds are not a certainty.
            target.garrison = 4000f;
            HExpect(c, HiredBands.Offers(h, hTarget).First().odds < 0.05f, "odds against a strong garrison were not low");
            Log.Message($"[LivingWorld:test] hire: offer {h.Name} {o.strength:F0} from {o.source.Label} against {o.target.Label} for {o.price} silver, odds {o.odds:P0}, accept {o.acceptChance:P0}, eta {o.etaTicks.ToStringTicksToPeriod()}");
            HireReset();
        }

        private static void ExpectCannot(string c, Faction h, Action mutate, string expected)
        {
            try
            {
                mutate();
                HireOffer o = HiredBands.Offers(h, hTarget).FirstOrDefault();
                HExpect(c, o.hirer == h && o.cannot == expected, $"cannot was '{o.cannot}', expected '{expected}'");
            }
            finally
            {
                RestoreSettings();
                if (hTarget.questTags != null) hTarget.questTags.Remove("lwtest");
                HireReset();
            }
        }

        private static void ReasonsCase()
        {
            Faction h = hHirers[0];
            ExpectCannot("reason: hostile hirer", h, () => Relation(h, Faction.OfPlayer, hostile: true), "LW_Hire_Hostile".Translate(h.Name));
            Relation(h, Faction.OfPlayer, hostile: true);
            HExpect("reason: hostile hirer", HiredBands.Offers(h).Count == 0, "a hostile faction still has offers in the plain list");
            HireReset();
            h.TryAffectGoodwillWith(Faction.OfPlayer, -5 - h.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
            if (h.PlayerGoodwill < Tuning.T.hireMinGoodwill && !h.HostileTo(Faction.OfPlayer))
                HExpect("reason: little goodwill", OfferAgainst(h, hTarget).cannot == (string)"LW_Hire_Goodwill".Translate(h.Name, Tuning.T.hireMinGoodwill), "wrong reason for a faction that thinks too little of the colony");
            else Log.Message($"[LivingWorld:test] hire: goodwill {h.PlayerGoodwill} is not a case of little goodwill (skipped)");
            HireReset();
            ExpectCannot("reason: enemy at peace with the colony", h, () => Relation(hEnemy, Faction.OfPlayer, hostile: false), "LW_Hire_EnemyNotHostile".Translate(hEnemy.Name));
            Relation(hEnemy, Faction.OfPlayer, hostile: false);
            HExpect("reason: enemy at peace with the colony", HiredBands.Offers(h).All(x => x.enemy != hEnemy), "the plain list offers a war against a faction at peace with the colony");
            HireReset();
            ExpectCannot("reason: no war", h, () => Relation(h, hEnemy, hostile: false), "LW_Hire_NotAtWar".Translate(h.Name, hEnemy.Name));
            Relation(h, hEnemy, hostile: false);
            HExpect("reason: no war", HiredBands.Offers(h).All(x => x.enemy != hEnemy), "the plain list offers a war the hirer is not fighting");
            HireReset();
            ExpectCannot("reason: no men to spare", h, () =>
            {
                foreach (CompSettlementLife s in hComp.StateFor(h).settlements) s.garrison = 100f;
            }, "LW_Hire_NoSource".Translate(h.Name, hTarget.Label, Mathf.RoundToInt(HiredBands.Range)));
            ExpectCannot("reason: protected by a quest", h, () =>
            {
                hTarget.questTags ??= new List<string>();
                hTarget.questTags.Add("lwtest");
            }, "LW_Hire_TargetProtected".Translate(hTarget.Label));
            ExpectCannot("reason: setting off", h, () => LivingWorldMod.Stored.hireWarBands = false, "LW_Hire_Off_Setting".Translate());
            ExpectCannot("reason: diplomacy off", h, () => LivingWorldMod.Stored.simulateDiplomacy = false, "LW_Hire_Off_Diplomacy".Translate());
            ExpectCannot("reason: parties off", h, () => LivingWorldMod.Stored.worldParties = false, "LW_Hire_Off_Parties".Translate());
            ExpectCannot("reason: warfare off", h, () => LivingWorldMod.Stored.simulateWarfare = false, "LW_Hire_Off_Warfare".Translate());
            // Off: nothing is sent, and no slot is taken.
            HireOffer fresh = OfferAgainst(h, hTarget);
            int contracts = hComp.hires.Count;
            var target = LifeOf(hTarget);
            var prior = (target.sickKind, target.sickSince);
            int silver = Demands.ColonySilver(hMap), last = hComp.StateFor(h).lastPlayerEnvoyTick;
            try
            {
                (target.sickKind, target.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
                HExpect("shut target", OfferAgainst(h, hTarget).cannot == "LW_Sick_Inspect".Translate().Resolve()
                    && HiredBands.Send(fresh) == null && hComp.hires.Count == contracts
                    && Demands.ColonySilver(hMap) == silver && hComp.StateFor(h).lastPlayerEnvoyTick == last,
                    "a shut target allowed an offer or charged for an envoy");
            }
            finally { (target.sickKind, target.sickSince) = prior; }
            LivingWorldMod.Stored.hireWarBands = false;
            HExpect("reason: setting off", !HiredBands.Enabled && HiredBands.Send(fresh) == null && hComp.hires.Count == contracts, "an offer was sent with the setting off");
            HExpect("reason: setting off", HiredBands.Offers(h).Count == 0, "the plain list (the diplomacy dialog) offers hires with the setting off");
            LivingWorldMod.Stored.hireWarBands = hSet.hire;
            // A quest-tied target: the plain list picks another town of the enemy (or none), never the tied one.
            hTarget.questTags ??= new List<string>();
            hTarget.questTags.Add("lwtest");
            HireOffer other = HiredBands.Offers(h).FirstOrDefault(x => x.enemy == hEnemy);
            HExpect("reason: protected by a quest", other.target != hTarget, "the plain list chose a town a quest holds");
            hTarget.questTags.Remove("lwtest");
            HireReset();
        }

        // ---- The flow ----------------------------------------------------------------------------------------------

        private static void FlowCase()
        {
            const string c = "flow";
            HireReset();
            Faction h1 = hHirers[0], h2 = hHirers[1];
            int silver0 = Demands.ColonySilver(hMap);
            HireOffer o1 = OfferAgainst(h1, hTarget);
            HireContract c1 = SendHire(c, h1, hTarget, out WorldParty e1);
            if (c1 == null) return;
            HExpect(c, Demands.ColonySilver(hMap) == silver0 - o1.price, $"silver {silver0} -> {Demands.ColonySilver(hMap)}, price {o1.price}");
            HExpect(c, c1.phase == HirePhase.EnvoyOut && c1.quotedPrice == o1.price && Mathf.Abs(c1.quotedStrength - o1.strength) < 0.01f && c1.envoyId == e1.ID, "the contract does not hold what was quoted");
            HExpect(c, e1.recordId == c1.id && e1.mission == (byte)EnvoyMission.PlayerHireBand && Mathf.RoundToInt(e1.silver) == o1.price && e1.Destination == o1.source && e1.Faction == Faction.OfPlayer, "the envoy does not carry the contract");
            HExpect(c, HiredBands.ActiveCount(hComp) == 1 && HiredBands.ActiveCount(hComp, h1.loadID) == 1, "the contract does not hold a slot");
            string line = e1.kind.Worker.InspectExtra(e1);
            HExpect(c, !line.NullOrEmpty() && line.Contains(hEnemy.Name), $"the envoy's inspect line does not name the enemy: '{line}'");
            // A second hire from the same faction is refused, and the refusal costs nothing.
            int contracts = hComp.hires.Count, silver1 = Demands.ColonySilver(hMap);
            HExpect(c, HiredBands.Send(o1) == null && hComp.hires.Count == contracts && Demands.ColonySilver(hMap) == silver1, "a second hire from the same faction was allowed");
            HExpect(c, OfferAgainst(h1, hTarget).cannot == (string)"LW_Hire_CapHirer".Translate(h1.Name), "the second offer does not say why it cannot be made");
            // Another faction: allowed. A third: the cap of contracts under way.
            HireContract c2 = SendHire(c, h2, hTarget, out WorldParty e2);
            if (c2 == null) return;
            HExpect(c, HiredBands.ActiveCount(hComp) == 2, "two hirers should hold two slots");
            if (hHirers.Count > 2)
            {
                Faction h3 = hHirers[2];
                HireOffer o3 = OfferAgainst(h3, hTarget);
                HExpect(c, o3.cannot == (string)"LW_Hire_CapTotal".Translate(Tuning.T.hireMaxActive), $"the third hire's reason was '{o3.cannot}'");
                int silver3 = Demands.ColonySilver(hMap);
                HExpect(c, HiredBands.Send(o3) == null && hComp.hires.Count == contracts + 1 && Demands.ColonySilver(hMap) == silver3, "a third hire was allowed past the cap");
            }
            else Log.Message("[LivingWorld:test] hire: only two hirers: the cap of contracts under way is not tried with a third");
            // The second hirer says no: the silver walks home with the envoy, the slot is free.
            PlayerDiplomacy.TestOutcome = false;
            PlayerDiplomacy.Answer(e2);
            PlayerDiplomacy.TestOutcome = true;
            HExpect(c, c2.phase == HirePhase.Refused && c2.endedTick >= 0, $"a refusal left the contract {c2.phase}");
            HExpect(c, Mathf.RoundToInt(e2.silver) == c2.quotedPrice && PartyById(c2.bandId) == null, "a refusal kept the silver or sent a band");
            HExpect(c, HiredBands.ActiveCount(hComp) == 1, "a refused contract still holds a slot");
            PlayerDiplomacy.Notify_Home(e2);
            HExpect(c, Demands.ColonySilver(hMap) == silver0 - o1.price, $"the refused silver did not come home: {Demands.ColonySilver(hMap)} against {silver0 - o1.price}");
            e2.Disband();
            HExpect(c, c2.phase == HirePhase.Refused, "the envoy coming home changed an ended contract");
            // The first says yes with its full strength.
            FactionState fs1 = hComp.StateFor(h1);
            CompSettlementLife source = LifeOf(o1.source);
            float treasury = fs1.treasury, garrison = source.garrison;
            PlayerDiplomacy.Answer(e1);
            HExpect(c, c1.phase == HirePhase.Marching && c1.netFee == c1.quotedPrice && Mathf.Abs(c1.sentStrength - c1.quotedStrength) < 0.01f, $"a yes: phase {c1.phase}, net fee {c1.netFee} of {c1.quotedPrice}, sent {c1.sentStrength:F1} of {c1.quotedStrength:F1}");
            HExpect(c, e1.silver < 0.5f, "the envoy still carries silver the hirer took");
            HExpect(c, Mathf.Abs(fs1.treasury - (treasury + c1.netFee)) < 0.01f && Mathf.Abs(source.garrison - (garrison - c1.sentStrength)) < 0.01f, "the fee did not reach the hirer's treasury, or the band's men did not leave the garrison");
            WorldParty band = PartyById(c1.bandId);
            if (band == null)
            {
                problems.Add("hire flow: a yes sent no band");
                return;
            }
            HExpect(c, band.recordId == c1.id && band.Faction == h1 && band.kind == LWPartyDefOf.LW_WarBand && band.Destination == hTarget && band.Origin == o1.source && Mathf.Abs(band.strength - c1.sentStrength) < 0.01f, "the band does not carry the contract");
            HExpect(c, HiredBands.ContractOf(band) == c1, "the band's contract is not found from the band");
            string bandLine = band.kind.Worker.InspectExtra(band);
            HExpect(c, !bandLine.NullOrEmpty() && bandLine.Contains(hTarget.Label), $"the band's inspect line does not say who paid for what: '{bandLine}'");
            // The envoy coming home after a yes leaves the marching contract alone.
            e1.Disband();
            HExpect(c, c1.phase == HirePhase.Marching && c1.bandId == band.ID && HiredBands.ActiveCount(hComp) == 1, "the envoy coming home changed the marching contract");
            // The band arrives and wins: the result is told and remembered exactly once.
            int results = HiredBands.StatResults, chronicle = HireChronicle();
            float grudge = EnemyGrudge();
            int goodwill = h1.PlayerGoodwill;
            string label = "LW_Hire_ResultLabel_Plundered".Translate(c1.targetName).Resolve();
            int letters = LetterCount(label);
            band.kind.Worker.ArrivedAtDestination(band);
            HExpect(c, c1.phase == HirePhase.Done && c1.completed && c1.outcome == "Plundered" && c1.endedTick >= 0 && !c1.refunded, $"a won fight: phase {c1.phase}, outcome {c1.outcome}");
            HExpect(c, HiredBands.StatResults == results + 1 && HireChronicle() == chronicle + 1 && LetterCount(label) == letters + 1, "the result was not told once");
            HExpect(c, Mathf.Abs(EnemyGrudge() - (grudge + 15f)) < 0.01f, $"the enemy's grudge against the colony went {grudge:F1} -> {EnemyGrudge():F1}, expected +15");
            HExpect(c, h1.PlayerGoodwill >= goodwill, "the hirer thinks less of the colony after a fight it was paid for");
            HExpect(c, band.recordId == -1 && HiredBands.ActiveCount(hComp) == 0, "the contract still marks the band or holds a slot");
            HiredBands.Complete(c1, hTarget, new BattleResult { attackerWon = true, plunder = new float[Commodities.Count] });
            HExpect(c, HiredBands.StatResults == results + 1 && HireChronicle() == chronicle + 1 && LetterCount(label) == letters + 1 && Mathf.Abs(EnemyGrudge() - (grudge + 15f)) < 0.01f, "a second Complete did something");
            if (!band.Destroyed) band.Disband();
            HireReset();
        }

        private static void PartialCase()
        {
            const string c = "partial";
            HireReset();
            Faction h = hHirers[0];
            int silver0 = Demands.ColonySilver(hMap);
            HireContract k = SendHire(c, h, hTarget, out WorldParty envoy);
            if (k == null) return;
            // Between the offer and the answer the source lost men: the hirer sends less (0.6 of what it has) and keeps a share of the fee.
            CompSettlementLife source = LifeOf(hComp.StateFor(h).settlements.First(s => s.Settlement.ID == k.sourceId).Settlement);
            source.garrison = 300f;
            PlayerDiplomacy.Answer(envoy);
            float sent = 180f;
            int net = Mathf.RoundToInt(k.quotedPrice * sent / k.quotedStrength);
            HExpect(c, k.phase == HirePhase.Marching && Mathf.Abs(k.sentStrength - sent) < 0.01f && k.netFee == net && net < k.quotedPrice, $"partial: phase {k.phase}, sent {k.sentStrength:F1}, net fee {k.netFee} (expected {net} of {k.quotedPrice})");
            HExpect(c, Mathf.RoundToInt(envoy.silver) == k.quotedPrice - k.netFee, $"the envoy carries {envoy.silver} instead of the difference {k.quotedPrice - k.netFee}");
            WorldParty band = PartyById(k.bandId);
            HExpect(c, band != null && band.recordId == k.id && Mathf.Abs(band.strength - sent) < 0.01f, "the band is not the smaller one");
            PlayerDiplomacy.Notify_Home(envoy);
            HExpect(c, Demands.ColonySilver(hMap) == silver0 - k.netFee, $"the difference did not come home: silver {Demands.ColonySilver(hMap)} against {silver0 - k.netFee}");
            envoy.Disband();
            // The band is destroyed marching (nothing of it left): the contract is void and holds no slot.
            band?.Disband();
            HExpect(c, k.phase == HirePhase.Void && HiredBands.ActiveCount(hComp) == 0, $"a band destroyed on the road left the contract {k.phase}");
            // The same with no room for a band: the result letter says why some silver comes home.
            HireReset();
            k = SendHire(c, h, hTarget, out envoy);
            if (k == null) return;
            LifeOf(hComp.StateFor(h).settlements.First(s => s.Settlement.ID == k.sourceId).Settlement).garrison = 300f;
            LivingWorldMod.Stored.maxParties = 0;
            PlayerDiplomacy.Answer(envoy);
            LivingWorldMod.Stored.maxParties = hSet.maxParties;
            string back = "LW_Hire_YesPartial".Translate((k.quotedPrice - k.netFee).Named("BACK")).Resolve();
            HExpect(c, k.phase == HirePhase.Done && k.netFee < k.quotedPrice, $"instant partial: phase {k.phase}, net fee {k.netFee} of {k.quotedPrice}");
            HExpect(c, Find.LetterStack.LettersListForReading.Any(l => l is ChoiceLetter cl && cl.Text.Resolve().Contains(back)), "the result letter of a smaller band does not tell of the silver that comes home");
            envoy.Disband();
            HireReset();
        }

        private static void NoSilverCase()
        {
            const string c = "no silver";
            HireReset();
            Faction h = hHirers[0];
            HireOffer o = OfferAgainst(h, hTarget);
            int have = Demands.ColonySilver(hMap), contracts = hComp.hires.Count;
            Demands.TakeColonySilver(hMap, have);
            try
            {
                HExpect(c, HiredBands.Send(o) == null && hComp.hires.Count == contracts && HiredBands.ActiveCount(hComp) == 0, "a hire was sent with no silver, or left a contract behind");
            }
            finally
            {
                EnsureSilver(20000);
            }
        }

        private static void MootCases()
        {
            Moot("quest", () =>
            {
                hTarget.questTags ??= new List<string>();
                hTarget.questTags.Add("lwtest");
            }, () => hTarget.questTags.Remove("lwtest"), "LW_Hire_Why_TargetProtected");
            Moot("enemy at peace with the colony", () => Relation(hEnemy, Faction.OfPlayer, hostile: false), () => { }, "LW_Hire_Why_EnemyPeace");
            Moot("no war between hirer and enemy", () => Relation(hHirers[0], hEnemy, hostile: false), () => { }, "LW_Hire_Why_Peace");
            Moot("hirer hostile to the colony", () => Relation(hHirers[0], Faction.OfPlayer, hostile: true), () => { }, "LW_Hire_Why_HirerHostile");
            Moot("source short of men", () => hComp.StateFor(hHirers[0]).settlements.ForEach(s => s.garrison = 50f), () => { }, "LW_Hire_Why_SourceShort");
            Moot("town changed hands", () => hTarget.SetFaction(hHirers[1]), () => hTarget.SetFaction(hEnemy), "LW_Hire_Why_TargetHands");
            Moot("setting off", () => LivingWorldMod.Stored.hireWarBands = false, () => { }, "LW_Hire_Why_Disabled");
            // A map on the target: a town with a map is not the world's to march on.
            HireReset();
            HireContract k = SendHire("moot: map", hHirers[0], hTarget, out WorldParty envoy);
            if (k == null) return;
            Map generated = GetOrGenerateMapUtility.GetOrGenerateMap(hTarget.Tile, new IntVec3(150, 1, 150), null);
            DrainLongEvents();
            try
            {
                PlayerDiplomacy.Answer(envoy);
            }
            finally
            {
                if (Current.Game.Maps.Contains(generated)) Current.Game.DeinitAndRemoveMap(generated, false);
            }
            HExpect("moot: map", k.phase == HirePhase.Moot && k.outcome == "LW_Hire_Why_TargetProtected" && PartyById(k.bandId) == null, $"a town with a map: phase {k.phase}, outcome {k.outcome}");
            envoy.Disband();
            HireReset();
        }

        private static void Moot(string name, Action mutate, Action undo, string whyKey)
        {
            string c = "moot: " + name;
            HireReset();
            int silver0 = Demands.ColonySilver(hMap);
            HireContract k = SendHire(c, hHirers[0], hTarget, out WorldParty envoy);
            if (k == null) return;
            int letters = LetterCount("LW_Hire_MootLabel".Translate(k.hirerName).Resolve());
            try
            {
                mutate();
                PlayerDiplomacy.Answer(envoy);
            }
            finally
            {
                undo();
                RestoreSettings();
            }
            HExpect(c, k.phase == HirePhase.Moot && k.outcome == whyKey, $"phase {k.phase}, outcome '{k.outcome}', expected moot because '{whyKey}'");
            HExpect(c, PartyById(k.bandId) == null && k.bandId < 0 && HiredBands.ActiveCount(hComp) == 0, "a moot hire sent a band or holds a slot");
            HExpect(c, Mathf.RoundToInt(envoy.silver) == k.quotedPrice && LetterCount("LW_Hire_MootLabel".Translate(k.hirerName).Resolve()) == letters + 1, "the silver did not stay on the envoy, or the colony was not told once");
            PlayerDiplomacy.Notify_Home(envoy);
            HExpect(c, Demands.ColonySilver(hMap) == silver0, "the silver did not come home");
            envoy.Disband();
            HireReset();
        }

        private static void EnvoyEndCases()
        {
            const string c = "envoy end";
            HireReset();
            int silver0 = Demands.ColonySilver(hMap);
            // Disband before the answer voids the contract and returns the unspent price once.
            HireContract k = SendHire(c, hHirers[0], hTarget, out WorldParty envoy);
            if (k == null) return;
            // v0.4 N29: the refund precondition is asserted on its own BEFORE the disband - the colony must be able to
            // take the envoy's silver back (a free cell near the trade drop spot, mirroring GenPlace's Near-mode limits).
            // Only a world that cannot take it is a precondition this case lacks: SKIP loudly, counted in the hire tally.
            // Whenever the precondition holds the full assertion runs, so a PayBalance/TryPlaceSilver regression fails here.
            bool canRefund = ColonyCanTakeSilver(hMap, Mathf.RoundToInt(envoy.silver));
            envoy.Disband();
            int refunded = Demands.ColonySilver(hMap);
            envoy.Disband();
            if (!canRefund)
            {
                hireSkips++;
                Log.Message($"[LivingWorld:test] hire {c} SKIP (#{hireSkips}): the colony cannot take silver back at the trade drop spot {DropCellFinder.TradeDropSpot(hMap)} of {hMap}; the refund precondition is absent in this world, the refund is not judged");
            }
            else
                HExpect(c, k.phase == HirePhase.Void && HiredBands.ActiveCount(hComp) == 0 && envoy.Destroyed && envoy.silver == 0
                    && refunded == silver0 && Demands.ColonySilver(hMap) == silver0,
                    $"an envoy disbanded on the road: phase {k.phase}, slots {HiredBands.ActiveCount(hComp)}, silver {silver0} -> {refunded} -> {Demands.ColonySilver(hMap)}");
            HireReset();
            // Turned back with nobody to answer (its faction gone): moot at once, so the slot is free while the envoy walks home.
            silver0 = Demands.ColonySilver(hMap);
            k = SendHire(c, hHirers[0], hTarget, out envoy);
            if (k == null) return;
            string mootLabel = "LW_Hire_MootLabel".Translate(k.hirerName).Resolve();
            int mootLetters = LetterCount(mootLabel);
            var prior = Find.LetterStack.LettersListForReading.ToArray();
            envoy.targetFactionId = -1;
            PlayerDiplomacy.Answer(envoy);
            const string why = "LW_Hire_Why_HirerGone";
            HExpect(c, k.outcome == why, $"missing hirer recorded as '{k.outcome}', expected {why}");
            HExpect(c, LetterCount(mootLabel) == mootLetters + 1 && Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Any(l =>
                !prior.Contains(l) && l.Label.Resolve() == mootLabel.CapitalizeFirst() && l.Text.ToString().Contains(HiredBands.Why(k, why), StringComparison.OrdinalIgnoreCase)),
                "expected one new moot letter naming the lost hirer");
            HExpect(c, envoy.phase == PartyPhase.Returning && envoy.silver == k.quotedPrice && k.phase == HirePhase.Moot && HiredBands.ActiveCount(hComp) == 0,
                $"missing hirer left envoy {envoy.phase} with {envoy.silver} silver and contract {k.phase}");
            PlayerDiplomacy.Notify_Home(envoy);
            envoy.Disband();
            HExpect(c, k.phase == HirePhase.Moot && Demands.ColonySilver(hMap) == silver0, "the silver of an envoy that turned back was lost");
            HExpect(c, LetterCount(mootLabel) == mootLetters + 1, "the return repeated the moot letter");
            HireReset();
            // Home with no answer (the backstop when the envoy leaves the world coming back): moot.
            k = SendHire(c, hHirers[0], hTarget, out envoy);
            if (k == null) return;
            envoy.TurnBack();
            HExpect(c, k.phase == HirePhase.EnvoyOut, "turning back alone changed the contract");
            mootLetters = LetterCount(mootLabel);
            envoy.Disband();
            HExpect(c, k.phase == HirePhase.Moot && HiredBands.ActiveCount(hComp) == 0, $"an envoy home without an answer left the contract {k.phase}");
            HExpect(c, LetterCount(mootLabel) == mootLetters + 1, "the colony was not told once that the hire was moot (envoy home without an answer)");
            HireReset();
        }

        // ---- Call-offs -----------------------------------------------------------------------------------------------

        private static void CallOffRow(string name, Action mutate, Action undo, string whyKey, bool destinationLost = false, Action extra = null)
        {
            string c = "call-off: " + name;
            HireReset();
            Faction h = hHirers[0];
            HireContract k = MarchingHire(c, h, hTarget, out WorldParty band);
            if (k == null) return;
            FactionState hs = hComp.StateFor(h);
            hs.treasury = 5000f;
            int refunds = HiredBands.StatRefunds, results = HiredBands.StatResults, chronicle = HireChronicle();
            mutate();
            try
            {
                if (destinationLost) band.kind.Worker.DestinationLost(band);
                else band.kind.Worker.ArrivedAtDestination(band);
            }
            finally
            {
                undo();
            }
            int expect = Mathf.RoundToInt(Tuning.T.hireRefundShare * k.netFee);
            HExpect(c, k.phase == HirePhase.CalledOff && k.refunded && k.outcome == whyKey, $"phase {k.phase}, refunded {k.refunded}, outcome '{k.outcome}'");
            HExpect(c, HiredBands.StatRefunds == refunds + 1 && Mathf.Abs(hs.treasury - (5000f - expect)) < 0.01f, $"refund: {HiredBands.StatRefunds - refunds} paid, hirer's treasury {hs.treasury:F0} (expected {5000 - expect})");
            HExpect(c, HiredBands.StatResults == results && HireChronicle() == chronicle && HiredBands.ActiveCount(hComp) == 0, "a called-off band was counted as a result, or still holds a slot");
            HExpect(c, band.Destroyed || band.phase == PartyPhase.Returning, "the band did not turn back");
            extra?.Invoke();
            // Calling it off a second time changes nothing (the refund runs once).
            k.phase = HirePhase.Marching;
            HiredBands.CallOff(k, "LW_Hire_Why_NoRoute", refund: true);
            HExpect(c, HiredBands.StatRefunds == refunds + 1 && Mathf.Abs(hs.treasury - (5000f - expect)) < 0.01f && k.refunded, "a second call-off paid the refund again");
            if (!band.Destroyed) band.Disband();
            HireReset();
        }

        private static void CallOffCases()
        {
            Faction third = hHirers[1];
            var target = LifeOf(hTarget);
            var prior = (target.sickKind, target.sickSince);
            CallOffRow("shut gate", () => (target.sickKind, target.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay),
                () => (target.sickKind, target.sickSince) = prior, "LW_Hire_Why_TargetShut");
            CallOffRow("town changed hands", () => hTarget.SetFaction(third), () => hTarget.SetFaction(hEnemy), "LW_Hire_Why_TargetHands");
            // A band never reinforces: the town now belongs to the hirer itself.
            float garrison = 0f;
            CallOffRow("town taken by the hirer: no reinforcement", () =>
            {
                garrison = LifeOf(hTarget).garrison;
                hTarget.SetFaction(hHirers[0]);
            }, () => hTarget.SetFaction(hEnemy), "LW_Hire_Why_TargetHands", extra: () => HExpect("call-off: reinforcement", Mathf.Abs(LifeOf(hTarget).garrison - garrison) < 0.01f, "a hired band reinforced a town of its hirer"));
            CallOffRow("quest", () =>
            {
                hTarget.questTags ??= new List<string>();
                hTarget.questTags.Add("lwtest");
            }, () => hTarget.questTags.Remove("lwtest"), "LW_Hire_Why_TargetProtected");
            Map generated = null;
            CallOffRow("map generated", () =>
            {
                generated = GetOrGenerateMapUtility.GetOrGenerateMap(hTarget.Tile, new IntVec3(150, 1, 150), null);
                DrainLongEvents();
            }, () =>
            {
                if (generated != null && Current.Game.Maps.Contains(generated)) Current.Game.DeinitAndRemoveMap(generated, false);
            }, "LW_Hire_Why_TargetProtected");
            CallOffRow("hirer and enemy at peace", () => Relation(hHirers[0], hEnemy, hostile: false), () => { }, "LW_Hire_Why_Peace");
            CallOffRow("enemy at peace with the colony", () => Relation(hEnemy, Faction.OfPlayer, hostile: false), () => { }, "LW_Hire_Why_EnemyPeace");
            CallOffRow("destination lost", () => { }, () => { }, "LW_Hire_Why_NoRoute", destinationLost: true);
            // No colony on the surface to refund to: forfeited, the called-off letter says so, the hirer keeps the silver, and it is still only once.
            string c = "call-off: no colony";
            HireReset();
            HireContract k = MarchingHire(c, hHirers[0], hTarget, out WorldParty band);
            if (k == null) return;
            FactionState hs = hComp.StateFor(hHirers[0]);
            hs.treasury = 5000f;
            int refunds = HiredBands.StatRefunds;
            string label = "LW_Hire_CalledOffLabel".Translate(k.targetName).Resolve();
            string lost = $"owed you {Mathf.RoundToInt(Tuning.T.hireRefundShare * k.netFee)} silver for it, but there is no way to send it";
            int LostTold() => Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Count(l => l.Label.Resolve() == label.CapitalizeFirst() && l.Text.Resolve().StripTags().Contains(lost));
            int letters = LetterCount(label), told = LostTold();
            HiredBands.TestNoColony = true;
            hTarget.SetFaction(third);
            try
            {
                band.kind.Worker.ArrivedAtDestination(band);
            }
            finally
            {
                hTarget.SetFaction(hEnemy);
                HiredBands.TestNoColony = false;
            }
            HExpect(c, k.phase == HirePhase.CalledOff && k.refunded && HiredBands.StatRefunds == refunds && Mathf.Abs(hs.treasury - 5000f) < 0.01f, $"no colony: phase {k.phase}, refunds {HiredBands.StatRefunds - refunds}, treasury {hs.treasury:F0}");
            HExpect(c, LetterCount(label) == letters + 1 && LostTold() == told + 1, "the forfeited refund was not told once, in the letter that calls the band off");
            if (!band.Destroyed) band.Disband();
            HireReset();
        }

        private static void HostileCase()
        {
            // On arrival, and when the band is called off on the way (the way is lost; the target is gone): void in every case, never a refund.
            HostileRow("hirer turns hostile", band => band.kind.Worker.ArrivedAtDestination(band));
            HostileRow("hirer turns hostile, destination lost", band => band.kind.Worker.DestinationLost(band));
            HostileRow("hirer turns hostile, target gone", band =>
            {
                band.destinationId = -1;
                band.kind.Worker.ArrivedAtDestination(band);
            });
        }

        private static void HostileRow(string c, Action<WorldParty> trigger)
        {
            HireReset();
            Faction h = hHirers[0];
            HireContract k = MarchingHire(c, h, hTarget, out WorldParty band);
            if (k == null) return;
            FactionState hs = hComp.StateFor(h);
            hs.treasury = 5000f;
            int silver0 = Demands.ColonySilver(hMap);
            int refunds = HiredBands.StatRefunds, results = HiredBands.StatResults, chronicle = HireChronicle();
            string voidLabel = "LW_Hire_VoidLabel".Translate(k.hirerName).Resolve();
            int letters = LetterCount(voidLabel);
            Relation(h, Faction.OfPlayer, hostile: true);
            if (!h.HostileTo(Faction.OfPlayer))
            {
                problems.Add($"hire {c}: {h.Name} could not be made hostile to the colony");
                if (!band.Destroyed) band.Disband();
                HireReset();
                return;
            }
            trigger(band);
            HExpect(c, k.phase == HirePhase.Void && !k.completed && !k.refunded && k.outcome == "LW_Hire_Void_Hostile", $"phase {k.phase}, completed {k.completed}, refunded {k.refunded}, outcome '{k.outcome}'");
            HExpect(c, band.recordId == -1 && HiredBands.ContractOf(band) == null, "the band still carries the contract");
            HExpect(c, HiredBands.StatRefunds == refunds && HiredBands.StatResults == results && HireChronicle() == chronicle && Mathf.Abs(hs.treasury - 5000f) < 0.01f, "a voided contract paid a refund or counted a result");
            HExpect(c, Demands.ColonySilver(hMap) == silver0, "a voided contract sent silver to the colony");
            HExpect(c, HiredBands.ActiveCount(hComp) == 0, "a voided contract holds a slot");
            HExpect(c, LetterCount(voidLabel) == letters + 1, "the colony was not told once that the hire was void");
            if (!band.Destroyed) band.Disband();
            HireReset();
        }

        // ---- Results, both branches -------------------------------------------------------------------------------------

        private sealed class Obs
        {
            public HirePhase phase;
            public string outcome;
            public bool completed, refunded;
            public int results, chronicle, letters;
            public float grudge;
            public bool band;
        }

        /// <summary>One hire carried through to its result, by the band's arrival (a party) or at once (the party budget full), and what it left behind.</summary>
        private static Obs RunOutcome(string c, bool instant, string outcome, Settlement town)
        {
            HireReset();
            Battle.TestNoFall = outcome == "Plundered" || outcome == "Repelled";
            Battle.TestFall = outcome == "Razed" ? 1 : outcome == "Captured" ? 2 : (int?)null;
            LifeOf(town).garrison = outcome == "Repelled" ? 1000000f : 0f;
            Faction h = hHirers[0];
            HireContract k = SendHire(c, h, town, out WorldParty envoy);
            if (k == null) return null;
            CompSettlementLife source = LifeOf(hComp.StateFor(h).settlements.First(s => s.Settlement.ID == k.sourceId).Settlement);
            float garrison = source.garrison;
            string label = ("LW_Hire_ResultLabel_" + outcome).Translate(k.targetName).Resolve();
            int results = HiredBands.StatResults, chronicle = HireChronicle(), letters = LetterCount(label);
            float grudge = EnemyGrudge();
            WorldParty band = null;
            if (instant)
            {
                // No room on the map for a band: the fight is at once, inside the answer.
                LivingWorldMod.Stored.maxParties = 0;
                PlayerDiplomacy.Answer(envoy);
                LivingWorldMod.Stored.maxParties = hSet.maxParties;
                HExpect(c, k.bandId < 0 && WorldParty.All.All(p => p.recordId != k.id || p == envoy), "an instant fight left a band on the map");
                HExpect(c, source.garrison > garrison - k.sentStrength - 0.01f, "the survivors did not go back to the garrison");
            }
            else
            {
                PlayerDiplomacy.Answer(envoy);
                band = PartyById(k.bandId);
                if (band == null)
                {
                    problems.Add($"hire {c}: no band marched");
                    return null;
                }
                band.kind.Worker.ArrivedAtDestination(band);
            }
            var obs = new Obs
            {
                phase = k.phase, outcome = k.outcome, completed = k.completed, refunded = k.refunded, results = HiredBands.StatResults - results,
                chronicle = HireChronicle() - chronicle, letters = LetterCount(label) - letters, grudge = EnemyGrudge() - grudge, band = band != null,
            };
            HExpect(c, k.phase == HirePhase.Done && k.outcome == outcome && k.completed && !k.refunded, $"phase {k.phase}, outcome '{k.outcome}', expected '{outcome}'");
            HExpect(c, obs.results == 1 && obs.chronicle == 1 && obs.letters == 1, $"the result was told {obs.results} times (chronicle {obs.chronicle}, letters {obs.letters})");
            HExpect(c, Mathf.Abs(obs.grudge - 15f) < 0.01f, $"the enemy's grudge grew by {obs.grudge:F1}, expected 15");
            HExpect(c, HiredBands.ActiveCount(hComp) == 0, "a finished contract still holds a slot");
            if (outcome == "Captured") HExpect(c, town.Faction == h, $"the town belongs to {town.Faction?.Name} after it was taken for {h.Name}");
            if (outcome == "Razed") HExpect(c, town.Destroyed, "a razed town still stands");
            if (!envoy.Destroyed) envoy.Disband();
            if (band != null && !band.Destroyed) band.Disband();
            if (outcome == "Captured") town.SetFaction(hEnemy);
            return obs;
        }

        private static void OutcomeCases()
        {
            List<Settlement> spare = EnemyTowns().Where(t => t != hTarget).ToList();
            foreach (string outcome in new[] { "Plundered", "Repelled", "Captured", "Razed" })
            {
                bool falls = outcome == "Captured" || outcome == "Razed";
                // A town that falls is one the enemy can lose (it keeps another), and a razed one is gone for the next case.
                Settlement a = falls ? spare.FirstOrDefault() : hTarget, b = falls ? spare.Skip(outcome == "Razed" ? 1 : 0).FirstOrDefault() : hTarget;
                int towns = SettlementOps.SettlementCount(hEnemy);
                if (a == null || (outcome == "Razed" && (b == null || towns < 3)) || (outcome == "Captured" && towns < 2))
                {
                    Log.Message($"[LivingWorld:test] hire: no spare towns of {hEnemy.Name} for the forced '{outcome}' (skipped)");
                    continue;
                }
                Obs party = RunOutcome("outcome " + outcome + " by party", instant: false, outcome, outcome == "Razed" ? b : a);
                Obs instant = RunOutcome("outcome " + outcome + " at once", instant: true, outcome, a);
                if (party != null && instant != null)
                    HExpect("outcome " + outcome, party.phase == instant.phase && party.outcome == instant.outcome && party.completed == instant.completed && party.results == instant.results
                        && party.chronicle == instant.chronicle && party.letters == instant.letters && Mathf.Abs(party.grudge - instant.grudge) < 0.01f && party.refunded == instant.refunded,
                        "the party branch and the instant branch told and remembered the result differently");
                if (outcome == "Razed") spare.Remove(b);
                if (outcome == "Razed") spare.Remove(a);
            }
        }

        // ---- The player's side -------------------------------------------------------------------------------------------

        private static void UiCases()
        {
            const string c = "ui";
            HireReset();
            // Establish or skip loudly: the gizmos and the dialog assert on a hire the colony can actually send against hTarget, from a
            // desk the world can preview. A world that will not give that (the target gone or not the enemy's, the desk cannot preview the
            // hirer, no sendable offer even after putting the relations back) skips the case instead of judging a state it did not make.
            CompSettlementLife tl = LifeOf(hTarget);
            if (tl == null || !tl.Active || hTarget.Faction != hEnemy)
            {
                Log.Message($"[LivingWorld:test] hire {c} SKIP: the target {hTarget?.Label} is gone or lies with {hTarget?.Faction?.Name}, not {hEnemy?.Name}");
                return;
            }
            Map desk = PlayerDiplomacy.DeskHome();
            int? cap = PlayerDiplomacy.PreviewGoodwillCap(hHirers[0]);
            if (desk == null || !cap.HasValue)
            {
                Log.Message($"[LivingWorld:test] hire {c} SKIP: the diplomacy desk cannot preview {hHirers[0].Name} (home {(desk == null ? "gone" : "there")}, goodwill cap {(cap.HasValue ? cap.Value.ToString() : "none")}); the dialog lists no hire in this world");
                return;
            }
            // The dialog offers hires at min(cap, goodwill), not at the cap alone: probe with the same standing or the guard reads a
            // sendable hire the dialog will not list.
            int standing = Math.Min(cap.Value, hHirers[0].RelationWith(Faction.OfPlayer).baseGoodwill);
            bool menuReady = hHirers.All(h => OfferAgainst(h, hTarget).cannot == null);
            bool dialogReady = HiredBands.Offers(hHirers[0], standing, desk, null).Any(o => o.cannot == null && o.target == hTarget);
            if (!menuReady || !dialogReady)
            {
                // one establishment attempt: put the relations back (vanilla goodwill first, the direct route when it refuses) and re-read
                foreach (Faction h in hHirers)
                {
                    PairRelation(h, hEnemy, hostile: true, $"hire {c}: establishment");
                    PairRelation(h, Faction.OfPlayer, hostile: false, $"hire {c}: establishment");
                }
                standing = Math.Min(cap.Value, hHirers[0].RelationWith(Faction.OfPlayer).baseGoodwill);
                menuReady = hHirers.All(h => OfferAgainst(h, hTarget).cannot == null);
                dialogReady = HiredBands.Offers(hHirers[0], standing, desk, null).Any(o => o.cannot == null && o.target == hTarget);
            }
            if (!menuReady || !dialogReady)
            {
                List<HireOffer> seen = HiredBands.Offers(hHirers[0], standing, desk, null);
                Log.Message($"[LivingWorld:test] hire {c} SKIP: the world gives no sendable hire against {hTarget.Label} (menu {(menuReady ? "ready" : "blocked")}, dialog {(dialogReady ? "ready" : "blocked")}; standing {standing}; dialog offers: {string.Join(", ", seen.Select(o => $"{o.enemy?.Name}→{o.target?.Label}:{o.cannot ?? "ok"}"))})");
                return;
            }
            List<Gizmo> gizmos = HiredBands.Gizmos(tl).ToList();
            HExpect(c, gizmos.Count == 1 && gizmos[0] is Command_Action ca && !ca.Disabled, "an enemy town does not offer the hire gizmo");
            LivingWorldMod.Stored.simulateWarfare = false;
            gizmos = HiredBands.Gizmos(tl).ToList();
            HExpect(c, gizmos.Count == 1 && gizmos[0].Disabled && gizmos[0].disabledReason == HiredBands.WhyOff(), "the gizmo is not disabled with the reason when warfare is off");
            LivingWorldMod.Stored.simulateWarfare = hSet.warfare;
            LivingWorldMod.Stored.hireWarBands = false;
            HExpect(c, HiredBands.Gizmos(tl).Count() == 0, "the gizmo shows with the setting off");
            LivingWorldMod.Stored.hireWarBands = hSet.hire;
            CompSettlementLife friendly = hComp.StateFor(hHirers[0]).settlements.FirstOrDefault(s => s.Active && s.Settlement.Faction == hHirers[0]);
            HExpect(c, friendly == null || !HiredBands.Gizmos(friendly).Any(), "a town of a friend offers the hire gizmo");
            LivingWorldMod.Stored.hireWarBands = false;
            HExpect(c, !(LifeOf(hTarget).GetGizmos().OfType<Command_Action>().Any(g => (string)g.defaultLabel == (string)"LW_Hire_Gizmo".Translate())), "the settlement comp offers the hire gizmo with the setting off");
            LivingWorldMod.Stored.hireWarBands = hSet.hire;
            HExpect(c, LifeOf(hTarget).GetGizmos().OfType<Command_Action>().Any(g => (string)g.defaultLabel == (string)"LW_Hire_Gizmo".Translate()), "the settlement comp does not offer the hire gizmo");
            // The menu's offers: every hirer fighting the town's people, each with its reason when it cannot.
            List<HireOffer> against = HiredBands.OffersAgainst(hTarget);
            foreach (Faction h in hHirers)
                HExpect(c, against.Any(o => o.hirer == h && o.cannot == null), $"{h.Name} is missing from the menu of offers against {hTarget.Label}");
            // The diplomacy dialog lists the hire for a faction that fights the enemy.
            var dialog = new Dialog_Diplomacy(hHirers[0]);
            Find.WindowStack.Add(dialog);
            var options = CommsHubChecks.Field<System.Collections.IList>(dialog, "options");
            bool listed = false, sendable = false;
            foreach (object option in options)
            {
                Traverse t = Traverse.Create(option);
                string label = t.Field("label").GetValue<string>();
                if (label == null || !label.Contains(hEnemy.Name) || !label.Contains(hTarget.Label)) continue;
                listed = true;
                sendable = t.Field("disabled").GetValue<string>() == null && t.Field("send").GetValue<Action>() != null;
            }
            HExpect(c, listed && sendable, $"the diplomacy dialog for {hHirers[0].Name} does not list a hire against {hTarget.Label} that can be sent (listed {listed})");
            if (!listed || !sendable)
                Log.Message($"[LivingWorld:test] hire {c}: the dialog listed nothing sendable — options: {string.Join(" | ", options.Cast<object>().Select(o => Traverse.Create(o).Field("label").GetValue<string>() ?? "?"))}; hirer goodwill {hHirers[0].RelationWith(Faction.OfPlayer).baseGoodwill}, standing {standing}, defeated {hHirers[0].defeated}, historyDone {LivingWorldComponent.Instance.historyDone}, prepared {LivingWorldMod.PreparingForRemoval}, state ok {LivingWorldComponent.Instance.ExistingStateFor(hHirers[0])?.faction == hHirers[0]}, identity ok {LivingWorldComponent.Instance.FactionById(hHirers[0].loadID) == hHirers[0]}");
            dialog.Close(doCloseSound: false);
            var kind = LWPartyDefOf.LW_WarBand;
            int previousGoodwill = hHirers[0].BaseGoodwillWith(Faction.OfPlayer);
            var previousRelation = hHirers[0].PlayerRelationKind;
            try
            {
                // The hirer still has a qualifying enemy and source. Opening the panel must
                // leave the ordinary call-to-arms action available without estimating a band's ETA.
                Faction ally = hHirers[0];
                ally.TryAffectGoodwillWith(Faction.OfPlayer, 200, canSendMessage: false, canSendHostilityLetter: false);
                // Establish or skip: the ordinary row must exist for this ally independently of the hire feature; a world where making
                // the hirer an ally leaves nothing to call against cannot show that nulling the kind keeps the row.
                bool callable = PlayerDiplomacy.CallToArmsTargets(ally, preview: true).Contains(hEnemy);
                LWPartyDefOf.LW_WarBand = null;
                dialog = new Dialog_Diplomacy(ally);
                Find.WindowStack.Add(dialog);
                if (!callable)
                {
                    Log.Message($"[LivingWorld:test] hire {c}: the war-band-kind part SKIPs: making {ally.Name} an ally leaves no call-to-arms against {hEnemy.Name} in this world (targets: {string.Join(", ", PlayerDiplomacy.CallToArmsTargets(ally, preview: true).Select(e => e.Name))})");
                }
                else
                {
                    var rows = CommsHubChecks.Field<System.Collections.IList>(dialog, "options");
                    string call = "LW_Dipl_Call".Translate(hEnemy.Name).Resolve();
                    object row = rows.Cast<object>().FirstOrDefault(r => Traverse.Create(r).Field("label").GetValue<string>() == call);
                    HExpect(c, row != null && HiredBands.Offers(ally).Count == 0, "missing war-band kind broke the remaining envoy options");
                    if (row == null)
                        Log.Message($"[LivingWorld:test] hire {c}: the call-to-arms row is missing with the kind nulled — options: {string.Join(" | ", rows.Cast<object>().Select(o => Traverse.Create(o).Field("label").GetValue<string>() ?? "?"))}; ally {ally.Name}, kind {ally.PlayerRelationKind}, defeated {ally.defeated}, state ok {LivingWorldComponent.Instance.ExistingStateFor(ally)?.faction == ally}, historyDone {LivingWorldComponent.Instance.historyDone}");
                    if (row != null)
                    {
                        var before = new HashSet<WorldParty>(WorldParty.All);
                        Traverse.Create(row).Field("send").GetValue<Action>()();
                        var envoy = WorldParty.All.FirstOrDefault(p => !before.Contains(p) && p.kind == LWPartyDefOf.LW_Envoy);
                        HExpect(c, envoy != null, "the unrelated call-to-arms option did not dispatch its envoy");
                        envoy?.Disband();
                    }
                }
            }
            finally
            {
                dialog.Close(doCloseSound: false);
                LWPartyDefOf.LW_WarBand = kind;
                var ally = hHirers[0];
                ally.ChangeGoodwill_Debug(Faction.OfPlayer, previousGoodwill - ally.BaseGoodwillWith(Faction.OfPlayer));
                ally.RelationWith(Faction.OfPlayer).kind = Faction.OfPlayer.RelationWith(ally).kind = previousRelation;
                HireReset();
            }
        }

        private static void MercenaryCase()
        {
            const string c = "legacy mercenary";
            HireReset();
            Pawn fighter = Mercenaries.BestFighter(hMap);
            if (fighter == null)
            {
                problems.Add("hire: need a spare fighter for the legacy contract");
                return;
            }
            Faction employer = hHirers[0];
            Settlement town = hComp.StateFor(employer).settlements.First(s => s.Active && s.Settlement.Faction == employer).Settlement;
            // A hire is under way for the same faction: a mercenary on contract is not its envoy, and its pay is its own.
            HireContract k = SendHire(c, employer, hTarget, out WorldParty hireEnvoy);
            if (k == null) return;
            WorldParty m = Mercenaries.Hire(fighter, employer, town, 100);
            HExpect(c, m != null && m.recordId == -1 && m.pay == 100 && m.mission == (byte)EnvoyMission.PlayerMercenary && m.Passengers.Contains(fighter), "the mercenary party was changed by the contract field");
            HExpect(c, PlayerDiplomacy.EnvoyTo(employer) == hireEnvoy, "a mercenary on contract is taken for the hire's envoy");
            if (m == null) return;
            int balance = Demands.ColonySilver(hMap);
            Mercenaries.TestOutcome = 0;
            try
            {
                PlayerDiplomacy.Answer(m);
            }
            finally
            {
                Mercenaries.TestOutcome = -1;
            }
            HExpect(c, m.pay == 100 && k.phase == HirePhase.EnvoyOut && k.envoyId == hireEnvoy.ID, "the mercenary's answer changed its pay or the hire contract");
            float total = m.silver;
            HExpect(c, total >= 200 && total <= 500 && total % 10 == 0, $"100 plus plunder was {total}");
            PlayerDiplomacy.Notify_Home(m);
            HExpect(c, m.silver == 0 && Demands.ColonySilver(hMap) == balance + total, $"missing pay or plunder of {total}");
            HExpect(c, fighter.Spawned && !fighter.Dead, "the mercenary did not walk back in");
            m.Disband();
            HExpect(c, k.phase == HirePhase.EnvoyOut, "a mercenary party coming home changed the hire contract");
            hireEnvoy.Disband();
            HExpect(c, k.phase == HirePhase.Void, "the hire's envoy was destroyed and its contract stayed open");
            HireReset();
        }

        private static void PrepareCase()
        {
            const string c = "prepare for removal";
            HireReset();
            HireContract out1 = SendHire(c, hHirers[0], hTarget, out WorldParty envoy);
            if (out1 == null) return;
            HireContract march = MarchingHire(c, hHirers[1], hTarget, out WorldParty marchBand);
            if (march == null) return;
            HExpect(c, HiredBands.ActiveCount(hComp) == 2, "the contracts under way are not both held");
            HiredBands.Notify_PreparedForRemoval(hComp);
            HExpect(c, out1.phase == HirePhase.Void && march.phase == HirePhase.Void && HiredBands.ActiveCount(hComp) == 0, "contracts under way were not voided");
            // The parties are destroyed after the contracts end (as PrepareForRemoval does): the reason stays the removal, not a band or envoy lost on the road.
            envoy.Disband();
            marchBand.Disband();
            HExpect(c, out1.phase == HirePhase.Void && march.phase == HirePhase.Void && out1.outcome == "prepared for removal" && march.outcome == "prepared for removal", $"removing the parties changed a voided contract ('{out1.outcome}', '{march.outcome}')");
            HireReset();
        }

        /// <summary>The contracts left for the halfway save: an envoy out for real and a band marching for real (the rest are in their ended states).</summary>
        private static void KeepCases()
        {
            const string c = "kept";
            HireReset();
            // The walking envoy below is the nearest faction's: keep the envoy of a hirer that is not it, and the band of another.
            Faction other = hHirers.FirstOrDefault(h => h != hFoe);
            Faction marching = hHirers.FirstOrDefault(h => h != other);
            if (other != null && SendHire(c, other, hTarget, out WorldParty envoy) != null)
                HExpect(c, envoy != null && HiredBands.ActiveCount(hComp) == 1, "the kept envoy is not out");
            else Log.Message("[LivingWorld:test] hire: no envoy kept for the save");
            if (marching != null)
            {
                HireContract k = MarchingHire(c, marching, hTarget, out WorldParty band);
                if (k != null) HExpect(c, band != null && HiredBands.ActiveCount(hComp) >= 1, "the kept band is not marching");
            }
            else Log.Message("[LivingWorld:test] hire: no band kept for the save");
        }

        // ---- Arms to the front (specs/arms.md) ------------------------------------------------------------------------

        // The scenario: B and N, two hirers with a trader town each (T, T2) that fight each other and hEnemy (hostile to the colony; B and N are not), the
        // colony's silver, a negotiator, and every sale made through the real deal (TradeDeal.TryExecute, through the patched prefix and postfix) with an
        // ArmsTrader per town and faction. Every case starts from ArmsReset (the hire scenario, B against N, no supply on any town, no ledger on any war).
        // The game is disposable: the fixture puts back the relations, grudges and goodwill it moved, but not the ledger of the war B-N (the save keeps it).
        private const int ArmsExpected = 18;
        private static int armsCases;
        private static bool armsReady;
        private static (bool arms, bool markets) aSet;
        private static Faction aB, aN;
        private static CompSettlementLife aT, aT2;
        private static War aWarBN, aWarBE;
        private static Pawn aNegotiator;
        /// <summary>The negotiator was made for the cases (no colonist could trade): gone again when they are over.</summary>
        private static bool aNegotiatorMade;
        private static TraderKindDef aKind;
        private static List<ThingDef> aWeapons, aMeds;
        private static bool aBNHostile;
        private static readonly List<War> aCreated = new List<War>();
        private static readonly List<(War war, int chronicleId)> aChronicle = new List<(War, int)>();
        private static readonly List<ArmsSnap> aSnap = new List<ArmsSnap>();
        private static readonly List<Thing> aThings = new List<Thing>();
        private static readonly Dictionary<(CompSettlementLife, Faction), ArmsTrader> aTraders = new Dictionary<(CompSettlementLife, Faction), ArmsTrader>();
        // What the halfway save is checked against (ids: the objects are new after the reload).
        private static ArmsSave aSave;

        /// <summary>A faction's standing with the colony as the fixture found it.</summary>
        private sealed class ArmsSnap
        {
            public Faction faction;
            public int goodwill;
            public FactionRelationKind kind;
            public List<(float amount, string reason, int since)> grievances;
        }

        private sealed class ArmsSave
        {
            public int bId, nId, tId, t2Id, bnId, beId;
            public readonly Dictionary<int, (float supplied, int faction)> towns = new Dictionary<int, (float, int)>();
            public readonly Dictionary<int, (float a, float b, int notedA, int notedB, bool both)> wars = new Dictionary<int, (float, float, int, int, bool)>();
            public int sides, boths, deeds;
        }

        /// <summary>The deal's result: what the prefix counts (market value of what moved, by commodity and direction) and whether the deal went through.</summary>
        private sealed class ArmsDealResult
        {
            public bool ok, traded;
            public float soldW, boughtW, soldM, boughtM;
            public float Counted => Mathf.Max(0f, soldW - boughtW) + 0.5f * Mathf.Max(0f, soldM - boughtM);
        }

        /// <summary>The colony's side of a sale at one town: the things a case spawned near the negotiator, its silver, and what the trader holds (silver and the case's goods).</summary>
        private sealed class ArmsTrader : ITrader
        {
            public TraderKindDef kind;
            public Faction faction;
            public Map map;
            public readonly List<Thing> goods = new List<Thing>();
            public readonly List<Thing> colony = new List<Thing>();
            public TraderKindDef TraderKind => kind;
            public IEnumerable<Thing> Goods => goods;
            public int RandomPriceFactorSeed => 1;
            public string TraderName => "arms test";
            public bool CanTradeNow => true;
            public float TradePriceImprovementOffsetForPlayer => 0.02f;
            public Faction Faction => faction;
            public TradeCurrency TradeCurrency { get; set; } = TradeCurrency.Silver;

            public IEnumerable<Thing> ColonyThingsWillingToBuy(Pawn playerNegotiator)
            {
                foreach (Thing t in colony)
                    if (t.Spawned && !t.Destroyed) yield return t;
                // The colony's silver, so a deal that buys can be paid.
                foreach (Thing t in map.listerThings.ThingsOfDef(ThingDefOf.Silver).ToArray())
                    if (t.Spawned && !t.IsForbidden(Faction.OfPlayer)) yield return t;
            }

            public void GiveSoldThingToTrader(Thing toGive, int countToGive, Pawn playerNegotiator) { }
            public void GiveSoldThingToPlayer(Thing toGive, int countToGive, Pawn playerNegotiator) { }
        }

        private static void AExpect(string c, bool ok, string what)
        {
            if (!ok) problems.Add($"arms {c}: {what}");
        }

        private static bool ANear(float a, float b, float rel = 1e-5f) => Mathf.Abs(a - b) <= rel * Mathf.Max(1f, Mathf.Abs(b));

        private static float AGrudge(Faction f) => Diplomacy.GrudgeAgainst(hComp.StateFor(f), Faction.OfPlayer);

        private static int AEvents(Faction f) => Find.HistoryEventsManager.GetRecentCountWithinTicks(LWHistoryDefOf.LW_ArmedOurEnemy, GenDate.TicksPerDay, f);

        private static float SumGrudges() => hComp.factionStates.Sum(fs => fs.faction == null ? 0f : Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer));

        /// <summary>The goodwill of every faction diplomacy runs for, except up to two (the trader's own rises with any trade).</summary>
        private static int SumGoodwill(Faction except1, Faction except2 = null) =>
            hComp.factionStates.Where(fs => fs.faction != null && Diplomacy.Diplomatic(fs.faction) && fs.faction != except1 && fs.faction != except2).Sum(fs => fs.faction.PlayerGoodwill);

        private static int ChronicleMark() => hComp.chronicle.entries.Count == 0 ? -1 : hComp.chronicle.entries[hComp.chronicle.entries.Count - 1].id;

        private static List<ChronicleEntry> EntriesSince(int mark, ChronicleEventDef def) => hComp.chronicle.entries.Where(e => e.id > mark && e.def == def).ToList();

        private static float Side(War w, Faction f) => w.factionA == f.loadID ? w.armsA : w.armsB;

        private static int Noted(War w, Faction f) => w.factionA == f.loadID ? w.armsNotedA : w.armsNotedB;

        private static void SetSide(War w, Faction f, float total, int noted)
        {
            if (w.factionA == f.loadID)
            {
                w.armsA = total;
                w.armsNotedA = noted;
            }
            else
            {
                w.armsB = total;
                w.armsNotedB = noted;
            }
        }

        private static void ZeroArms(War w)
        {
            w.armsA = w.armsB = 0f;
            w.armsNotedA = w.armsNotedB = 0;
            w.armsBoth = false;
        }

        private static bool AnyArms() =>
            hComp.wars.Any(w => w.armsA != 0f || w.armsB != 0f || w.armsNotedA != 0 || w.armsNotedB != 0 || w.armsBoth)
            || Find.WorldObjects.Settlements.Any(s => s.GetComponent<CompSettlementLife>() is { } l && (l.armsSupplied != 0f || l.armsFactionId != -1));

        private static List<(CommodityDef, float, float)> Moves(float weapons, float medicine = 0f)
        {
            var moves = new List<(CommodityDef, float, float)> { (LWDefOf.LW_Weapons, weapons, 0f) };
            if (medicine > 0f) moves.Add((LWDefOf.LW_Medicine, medicine, 0f));
            return moves;
        }

        private static CompSettlementLife TraderTown(Faction f, CompSettlementLife not) =>
            hComp.StateFor(f)?.settlements.FirstOrDefault(s => s.Active && s.Settlement.Faction == f && s.Settlement.TraderKind != null && s != not);

        private static List<ThingDef> ArmsDefs(CommodityDef c, TraderKindDef kind, float minValue, float maxValue, bool singles) =>
            DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.category == ThingCategory.Item && TradeUtility.EverPlayerSellable(d) && !d.IsCorpse && !d.MadeFromStuff
                                                                   && d.BaseMarketValue >= minValue && d.BaseMarketValue <= maxValue && (d.stackLimit == 1) == singles
                                                                   && Commodities.Of(d) == c && kind.WillTrade(d)).OrderBy(d => d.defName).ToList();

        // ---- The fixture -----------------------------------------------------------------------------------------

        private static bool ArmsFixture()
        {
            HireReset();
            armsReady = false;
            aB = aN = null;
            aT = aT2 = null;
            aWarBN = aWarBE = null;
            aCreated.Clear();
            aChronicle.Clear();
            aSnap.Clear();
            aNegotiator = null;
            aNegotiatorMade = false;
            // The hirers are ordered with the faction the walking envoy goes to last: B and N are the first two with a trader town.
            foreach (Faction h in hHirers)
            {
                CompSettlementLife town = TraderTown(h, null);
                if (town == null) continue;
                if (aB == null)
                {
                    aB = h;
                    aT = town;
                }
                else
                {
                    aN = h;
                    aT2 = town;
                    break;
                }
            }
            if (aN == null)
            {
                problems.Add($"arms: no two hirers with trader towns ({string.Join(", ", hHirers.Select(h => h.Name))})");
                return false;
            }
            aNegotiator = AgencyChecks.Negotiator(hMap);
            aNegotiatorMade = !aNegotiator.Spawned;
            aKind = aT.Settlement.TraderKind;
            aWeapons = ArmsDefs(LWDefOf.LW_Weapons, aKind, 40f, 300f, singles: true);
            aMeds = ArmsDefs(LWDefOf.LW_Medicine, aKind, 5f, 200f, singles: false);
            if (aWeapons.Count < 2 || aMeds.Count < 1)
            {
                foreach (TraderKindDef k in DefDatabase<TraderKindDef>.AllDefsListForReading)
                {
                    List<ThingDef> w = ArmsDefs(LWDefOf.LW_Weapons, k, 40f, 300f, singles: true), m = ArmsDefs(LWDefOf.LW_Medicine, k, 5f, 200f, singles: false);
                    if (w.Count < 2 || m.Count < 1) continue;
                    Log.Message($"[LivingWorld:test] arms: {aKind.defName} does not trade two weapons and a medicine, {k.defName} stands in");
                    aKind = k;
                    aWeapons = w;
                    aMeds = m;
                    break;
                }
            }
            if (aWeapons.Count < 2 || aMeds.Count < 1)
            {
                problems.Add($"arms: no trader kind trades two weapons and a medicine ({aWeapons.Count} weapons, {aMeds.Count} medicines)");
                return false;
            }
            // What the teardown puts back: standing with the colony (goodwill, kind, grievances), the chronicle ids of the wars, the relation B-N.
            foreach (Faction f in new[] { aB, aN, hEnemy })
            {
                FactionRelation rel = f.RelationWith(Faction.OfPlayer);
                aSnap.Add(new ArmsSnap
                {
                    faction = f, goodwill = rel.baseGoodwill, kind = rel.kind,
                    grievances = hComp.StateFor(f).grievances.Where(g => g.otherFactionId == Faction.OfPlayer.loadID).Select(g => (g.amount, g.reason, g.sinceTicks)).ToList(),
                });
            }
            aBNHostile = aB.HostileTo(aN);
            Relation(aB, aN, hostile: true);
            aWarBN = FixtureWar(aB, aN);
            aWarBE = FixtureWar(aB, hEnemy);
            // A war with no chronicle entry (worldgen's) gets one, so a cause check is not a check of -1 against -1.
            foreach (War w in hComp.wars)
            {
                if (!w.Active || !(w.Involves(aB.loadID) || w.Involves(aN.loadID))) continue;
                aChronicle.Add((w, w.chronicleId));
                if (w.chronicleId == -1 && hComp.chronicle.entries.Count > 0) w.chronicleId = hComp.chronicle.entries[hComp.chronicle.entries.Count - 1].id;
            }
            Log.Message($"[LivingWorld:test] arms: B {aB.Name} T {aT.Settlement.Label}, N {aN.Name} T2 {aT2.Settlement.Label}, enemy {hEnemy.Name}, trader kind {aKind.defName}, wars created {aCreated.Count}, B-N hostile before {aBNHostile}");
            if (!aB.HostileTo(aN) || aB.HostileTo(Faction.OfPlayer) || aN.HostileTo(Faction.OfPlayer) || !hEnemy.HostileTo(Faction.OfPlayer))
            {
                problems.Add("arms: the fixture's relations could not be set (B-N hostile, B and N at peace with the colony, the enemy hostile to it)");
                return false;
            }
            armsReady = true;
            return true;
        }

        private static War FixtureWar(Faction a, Faction b)
        {
            War w = Diplomacy.ActiveWar(hComp, a, b);
            if (w != null) return w;
            w = Diplomacy.StartWar(hComp, a, b, "arms test", ancient: false, announce: false);
            aCreated.Add(w);
            return w;
        }

        private static void ArmsReset()
        {
            HireReset();
            Relation(aB, aN, hostile: true);
            if (!aB.HostileTo(aN)) ResetProblem($"arms: {aB.Name} and {aN.Name} could not be put back at war; the cases after this one are not reliable");
            if (!aWarBN.Active || !aWarBE.Active) ResetProblem("arms: a fixture war is no longer active; the cases after this one are not reliable");
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                CompSettlementLife l = s.GetComponent<CompSettlementLife>();
                if (l == null) continue;
                l.armsSupplied = 0f;
                l.armsFactionId = -1;
            }
            foreach (War w in hComp.wars) ZeroArms(w);
        }

        /// <summary>
        /// A faction's standing with the colony set directly, as the tour puts a relation back: both sides' goodwill and kind, each side told of its kind
        /// changing, no letter. (Vanilla only turns a hostile faction neutral at goodwill 0 and up.)
        /// </summary>
        private static void PutRelation(Faction f, int goodwill, FactionRelationKind kind)
        {
            Faction player = Faction.OfPlayer;
            FactionRelation ab = f.RelationWith(player), ba = player.RelationWith(f);
            FactionRelationKind wasA = ab.kind, wasB = ba.kind;
            ab.baseGoodwill = ba.baseGoodwill = goodwill;
            ab.kind = ba.kind = kind;
            if (wasA != kind) f.Notify_RelationKindChanged(player, wasA, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
            if (wasB != kind) player.Notify_RelationKindChanged(f, wasB, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
        }

        private static void ArmsTeardown()
        {
            if (aSnap.Count == 0) return;
            try
            {
                foreach (War w in aCreated) Diplomacy.EndWar(w, null);
                if (!aBNHostile) Relation(aB, aN, hostile: false);
                Faction player = Faction.OfPlayer;
                foreach (ArmsSnap s in aSnap)
                {
                    List<Grievance> list = hComp.StateFor(s.faction).grievances;
                    list.RemoveAll(g => g.otherFactionId == player.loadID);
                    foreach ((float amount, string reason, int since) in s.grievances)
                        list.Add(new Grievance { otherFactionId = player.loadID, amount = amount, reason = reason, sinceTicks = since });
                    PutRelation(s.faction, s.goodwill, s.kind);
                }
                foreach ((War w, int id) in aChronicle) w.chronicleId = id;
            }
            catch (Exception e)
            {
                problems.Add($"arms: the fixture could not be taken down: {e.GetType().Name}: {e.Message}");
            }
        }

        // ---- Sales through the real deal --------------------------------------------------------------------------------

        private static ArmsTrader NewTrader(CompSettlementLife town, Faction faction)
        {
            if (!aTraders.TryGetValue((town, faction), out ArmsTrader tr)) aTraders[(town, faction)] = tr = new ArmsTrader();
            tr.kind = aKind;
            tr.faction = faction;
            tr.map = hMap;
            tr.goods.Clear();
            tr.colony.Clear();
            Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = 20000;
            tr.goods.Add(silver);
            MarketTrade.TestOrigins[tr] = town;
            return tr;
        }

        /// <summary>
        /// Things of the def worth about this much, on the colony's side: each spawned on its own item-free cell near the negotiator, or near any
        /// colonist or the map's middle when the negotiator was made for the cases (a stackable placed
        /// "near" is taken into any stack lying there, and then it is not for sale). False, with a problem, when one could not be placed.
        /// </summary>
        private static bool GiveColony(ArmsTrader tr, ThingDef def, float value)
        {
            bool ok = true;
            Pawn near = aNegotiatorMade ? hMap.mapPawns.FreeColonistsSpawned.FirstOrDefault() : aNegotiator;
            IntVec3 middle = near?.Position ?? hMap.Center;
            foreach (Thing t in MakeThings(def, value))
            {
                IntVec3 cell = GenRadial.RadialCellsAround(middle, 12, true)
                    .FirstOrDefault(x => x.InBounds(hMap) && x.Standable(hMap) && !x.Fogged(hMap) && x.GetFirstItem(hMap) == null);
                if (!cell.IsValid)
                {
                    problems.Add($"arms: no free cell near {middle} for {def.defName}");
                    ok = false;
                    continue;
                }
                GenSpawn.Spawn(t, cell, hMap);
                aThings.Add(t);
                tr.colony.Add(t);
            }
            return ok;
        }

        private static void GiveTrader(ArmsTrader tr, ThingDef def, float value) => tr.goods.AddRange(MakeThings(def, value));

        /// <summary>
        /// Things of the def worth at least this much, all of normal quality (the same market value, so what the deal counts is a whole number of things
        /// whatever the tradeables group by).
        /// </summary>
        private static List<Thing> MakeThings(ThingDef def, float value)
        {
            var things = new List<Thing>();
            if (def.stackLimit == 1)
            {
                Thing probe = NormalThing(def);
                int n = Mathf.Max(1, Mathf.CeilToInt(value / Mathf.Max(1f, probe.MarketValue)));
                things.Add(probe);
                for (int i = 1; i < n; i++) things.Add(NormalThing(def));
                return things;
            }
            int left = Mathf.Max(1, Mathf.CeilToInt(value / def.BaseMarketValue));
            while (left > 0)
            {
                Thing t = NormalThing(def);
                t.stackCount = Mathf.Min(left, def.stackLimit);
                left -= t.stackCount;
                things.Add(t);
            }
            return things;
        }

        private static Thing NormalThing(ThingDef def)
        {
            Thing t = ThingMaker.MakeThing(def);
            t.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
            return t;
        }

        /// <summary>
        /// A deal for real: the session opens, everything the colony holds of the case's things is sold (or given), everything the trader holds is bought
        /// when <paramref name="buy"/>, the deal executes and the session closes. <paramref name="pre"/> runs with what the prefix will count, before the deal.
        /// </summary>
        private static ArmsDealResult RunDeal(ArmsTrader tr, bool gift, bool buy, Action<ArmsDealResult> pre = null)
        {
            var r = new ArmsDealResult();
            TradeSession.SetupWith(tr, aNegotiator, gift);
            try
            {
                foreach (Tradeable t in TradeSession.deal.AllTradeables)
                {
                    if (t.IsCurrency) continue;
                    int colony = t.CountHeldBy(Transactor.Colony), trader = t.CountHeldBy(Transactor.Trader);
                    if (colony > 0) t.AdjustTo(gift ? colony : -colony);
                    else if (buy && !gift && trader > 0) t.AdjustTo(trader);
                }
                foreach (Tradeable t in TradeSession.deal.AllTradeables)
                {
                    if (t.IsCurrency || t.CountToTransfer == 0) continue;
                    CommodityDef c = Commodities.Of(t.ThingDef);
                    float value = t.AnyThing.MarketValue * Mathf.Abs(t.CountToTransfer); // what the prefix counts
                    bool sells = t.ActionToDo == TradeAction.PlayerSells;
                    if (c == LWDefOf.LW_Weapons)
                    {
                        if (sells) r.soldW += value;
                        else r.boughtW += value;
                    }
                    else if (c == LWDefOf.LW_Medicine)
                    {
                        if (sells) r.soldM += value;
                        else r.boughtM += value;
                    }
                }
                pre?.Invoke(r);
                r.ok = TradeSession.deal.TryExecute(out r.traded);
            }
            finally
            {
                TradeSession.Close();
            }
            return r;
        }

        /// <summary>A sale (or gift) at a town to its faction's trader: the colony's things worth about this much of weapons and medicine, a trader holding weapons worth about <paramref name="buyW"/> to buy.</summary>
        private static ArmsDealResult Sale(string c, CompSettlementLife town, Faction faction, float sellW = 0f, float sellM = 0f, float buyW = 0f, bool gift = false, Action<ArmsDealResult> pre = null)
        {
            ArmsTrader tr = NewTrader(town, faction);
            // A fixture that failed (its problem is added) makes no deal: the case does not count.
            bool placed = sellW <= 0f || GiveColony(tr, aWeapons[0], sellW);
            placed &= sellM <= 0f || GiveColony(tr, aMeds[0], sellM);
            if (!placed) return new ArmsDealResult();
            if (buyW > 0f) GiveTrader(tr, aWeapons[1], buyW);
            ArmsDealResult r = RunDeal(tr, gift, buyW > 0f, pre);
            AExpect(c, r.ok, "the deal was refused");
            return r;
        }

        private static bool ACase(string name, Func<bool> body)
        {
            int before = problems.Count;
            bool done = false;
            try
            {
                done = body();
                if (done) AExpect(name, Demands.ColonySilver(hMap) == hResetSilver, $"the case left the colony {Demands.ColonySilver(hMap)} silver, it found {hResetSilver}");
            }
            catch (Exception e)
            {
                problems.Add($"arms {name}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                LivingWorldSettings st = LivingWorldMod.Stored;
                st.armsTrade = aSet.arms;
                st.marketPrices = aSet.markets;
                RestoreSettings();
                if (TradeSession.Active) TradeSession.Close();
                foreach (ArmsTrader t in aTraders.Values) MarketTrade.TestOrigins.Remove(t);
                foreach (Thing t in aThings)
                    if (!t.Destroyed) t.Destroy();
                aThings.Clear();
                Battle.TestNoFall = true;
            }
            if (done) armsCases++;
            else problems.Add($"arms {name}: the case did not run to its end");
            Log.Message($"[LivingWorld:test] arms: case '{name}' done, {problems.Count - before} problems");
            return done;
        }

        private static void ArmsChecks()
        {
            armsCases = 0;
            LivingWorldSettings st = LivingWorldMod.Stored;
            aSet = (st.armsTrade, st.marketPrices);
            try
            {
                if (!ArmsFixture()) return;
                ACase("a1 sale at war", ASale);
                ACase("a2 medicine and netting", AMedicine);
                ACase("a3 peace control", APeace);
                ACase("a4 setting off", ASettingOff);
                ACase("a5 markets off", AMarketsOff);
                ACase("a6 resolve", AResolve);
                ACase("a7 owner changed", AOwner);
                ACase("a8 decay", ADecay);
                ACase("a9 thresholds", AThresholds);
                ACase("a11 tooltip", ATooltip);
                ACase("a12 hire odds", AOdds);
                ACase("a13 store cap", AStoreCap);
                ACase("a15 displaced trader", ADisplaced);
                ACase("a16 goodwill cap", AGoodwillCap);
                ACase("a17 gifts and no-ops", AGifts);
                ACase("a18 no state made", ANoState);
                ACase("a10 both sides", ABothSides); // last: its war ledger is what the save keeps
            }
            catch (Exception e)
            {
                problems.Add($"arms: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                ArmsTeardown();
                // Discarded, not only dropped: the deed of a10 then keeps the name alone over the save.
                if (aNegotiatorMade)
                {
                    if (!aNegotiator.Destroyed) aNegotiator.Destroy();
                    if (!aNegotiator.Discarded) aNegotiator.Discard(silentlyRemoveReferences: true);
                }
            }
        }

        // ---- The cases -----------------------------------------------------------------------------------------------

        private static bool ASale()
        {
            const string c = "a1";
            ArmsReset();
            float grudgeN = AGrudge(aN), grudgeE = AGrudge(hEnemy);
            int goodwillN = aN.PlayerGoodwill, goodwillE = hEnemy.PlayerGoodwill, eventsN = AEvents(aN), eventsE = AEvents(hEnemy);
            int mark = ChronicleMark();
            int expected = 0;
            ArmsDealResult d = Sale(c, aT, aB, sellW: 2000f, pre: r =>
            {
                // What vanilla will take off N: the request, stepped down while the loss would pass the cap, and the loss that results.
                int req = Mathf.Clamp(Mathf.RoundToInt(r.Counted / Tuning.T.armsGoodwillPerSilver), 1, Tuning.T.armsGoodwillMax);
                while (req > 1 && -aN.CalculateAdjustedGoodwillChange(Faction.OfPlayer, -req) > Tuning.T.armsGoodwillMax) req--;
                expected = -aN.CalculateAdjustedGoodwillChange(Faction.OfPlayer, -req);
            });
            if (!d.ok) return false;
            float w = d.Counted;
            AExpect(c, w >= 2000f && w < 2400f, $"the sale counted {w:F1} silver, expected about 2000");
            AExpect(c, ANear(aT.armsSupplied, w, 0.5f / w) && aT.armsFactionId == aB.loadID, $"the town holds {aT.armsSupplied:F1} for faction {aT.armsFactionId}, expected {w:F1} for {aB.loadID}");
            AExpect(c, ANear(Side(aWarBN, aB), w, 0.5f / w), $"the ledger of the war against {aN.Name} reads {Side(aWarBN, aB):F1}, expected {w:F1}");
            AExpect(c, ANear(Side(aWarBE, aB), w, 0.5f / w), $"the ledger of the war against {hEnemy.Name} reads {Side(aWarBE, aB):F1}, expected {w:F1}");
            AExpect(c, Mathf.Abs(AGrudge(aN) - grudgeN - Mathf.Min(Tuning.T.armsGrudgeMax, 0.01f * w)) <= 0.01f, $"{aN.Name}'s grudge rose by {AGrudge(aN) - grudgeN:F2}, expected {Mathf.Min(Tuning.T.armsGrudgeMax, 0.01f * w):F2}");
            AExpect(c, expected >= 1 && expected <= Tuning.T.armsGoodwillMax, $"the loss worked out here is {expected}, outside 1..{Tuning.T.armsGoodwillMax}");
            AExpect(c, goodwillN - aN.PlayerGoodwill == expected, $"{aN.Name}'s goodwill fell by {goodwillN - aN.PlayerGoodwill}, expected {expected}");
            AExpect(c, AEvents(aN) == eventsN + 1, $"{aN.Name} has {AEvents(aN) - eventsN} new 'armed our enemies' events, expected 1");
            AExpect(c, AGrudge(hEnemy) == grudgeE && hEnemy.PlayerGoodwill == goodwillE && AEvents(hEnemy) == eventsE, $"{hEnemy.Name}, hostile to the colony already, was grudged, lost goodwill or was told");
            List<ChronicleEntry> sides = EntriesSince(mark, LWChronicleDefOf.LW_ColonyArmedSide);
            AExpect(c, sides.Count == 1, $"{sides.Count} 'colony armed a side' entries, expected one for the deal");
            if (sides.Count == 1)
            {
                ChronicleEntry e = sides[0];
                War first = hComp.wars.FirstOrDefault(x => x.Active && x.Involves(aB.loadID) && hComp.FactionById(x.Other(aB.loadID)) is { } en && Diplomacy.Diplomatic(en) && aB.HostileTo(en));
                AExpect(c, e.text.Contains(aN.Name) && e.text.Contains(hEnemy.Name), $"the entry does not name both enemies: {e.text}");
                AExpect(c, !e.text.Contains("sold"), $"the entry calls it a sale, gifts count too: {e.text}");
                AExpect(c, e.factionA == aB.loadID && e.involvesPlayer, "the entry is not about the buyer and the colony");
                AExpect(c, e.causeId != -1 && first != null && e.causeId == first.chronicleId, $"the entry's cause is {e.causeId}, the first war's chronicle id is {first?.chronicleId}");
                var candidates = Traverse.Create(hComp.chronicle).Field<List<int>>("followCandidates").Value;
                AExpect(c, candidates != null && !candidates.Contains(e.id), "the colony's own entry is a candidate for a follow letter");
            }
            return true;
        }

        private static bool AMedicine()
        {
            const string c = "a2";
            ArmsReset();
            ArmsDealResult m = Sale(c, aT, aB, sellM: 300f);
            if (!m.ok) return false;
            AExpect(c, m.soldM >= 200f && m.soldW == 0f, $"the medicine sale moved {m.soldM:F1} of medicine and {m.soldW:F1} of weapons");
            AExpect(c, ANear(aT.armsSupplied, 0.5f * m.soldM, 1e-4f), $"medicine worth {m.soldM:F1} supplied {aT.armsSupplied:F1}, expected {0.5f * m.soldM:F1}");
            float before = aT.armsSupplied;
            ArmsDealResult n = Sale(c, aT, aB, sellW: 1000f, buyW: 400f);
            if (!n.ok) return false;
            AExpect(c, n.boughtW > 0f && n.boughtW < n.soldW, $"the netting deal sold {n.soldW:F1} and bought {n.boughtW:F1} of weapons");
            AExpect(c, ANear(aT.armsSupplied - before, n.soldW - n.boughtW, 1e-4f), $"selling {n.soldW:F1} and buying {n.boughtW:F1} of weapons supplied {aT.armsSupplied - before:F1}, expected {n.soldW - n.boughtW:F1}");
            return true;
        }

        /// <summary>A town of a faction at peace (no war, not hostile to the colony), or B's own town with its wars suspended; the wars to give back.</summary>
        private static (CompSettlementLife town, Faction faction, List<War> suspended) PeaceFixture()
        {
            // An enemy by birth has no war on record and is an enemy all the same: such a people is never at peace.
            bool NeverAtPeace(Faction q) => hComp.factionStates.Any(o => o.faction != null && !o.faction.defeated && Diplomacy.Diplomatic(o.faction)
                && Diplomacy.BornEnemy(q, o.faction) && q.HostileTo(o.faction));
            foreach (FactionState fs in hComp.factionStates)
            {
                Faction q = fs.faction;
                if (q == null || NeverAtPeace(q) || q == aB || q == aN || q == hEnemy || !Diplomacy.Diplomatic(q) || q.HostileTo(Faction.OfPlayer) || hComp.wars.Any(w => w.Active && w.Involves(q.loadID))) continue;
                CompSettlementLife town = TraderTown(q, null);
                if (town == null) continue;
                Log.Message($"[LivingWorld:test] arms: peace fixture Q {q.Name}");
                return (town, q, new List<War>());
            }
            // Nobody is at peace: a people without a born enemy, with its wars suspended.
            (CompSettlementLife at, Faction of) = (aT, aB);
            if (NeverAtPeace(aB))
                foreach (FactionState fs in hComp.factionStates)
                    if (fs.faction is { } q && q != aN && q != hEnemy && Diplomacy.Diplomatic(q) && !q.HostileTo(Faction.OfPlayer) && !NeverAtPeace(q) && TraderTown(q, null) is { } other)
                    {
                        (at, of) = (other, q);
                        break;
                    }
            List<War> suspended = hComp.wars.Where(w => w.Active && w.Involves(of.loadID)).ToList();
            foreach (War w in suspended) w.ended = true;
            Log.Message($"[LivingWorld:test] arms: peace fixture: {of.Name} with {suspended.Count} wars suspended, born enemy {NeverAtPeace(of)}");
            return (at, of, suspended);
        }

        private static bool APeace()
        {
            const string c = "a3";
            ArmsReset();
            (CompSettlementLife town, Faction q, List<War> suspended) = PeaceFixture();
            try
            {
                int idx = LWDefOf.LW_Weapons.index;
                float stock = town.stock[idx], grudges = SumGrudges();
                int goodwill = SumGoodwill(q), sides = ChronicleMark();
                ArmsDealResult d = Sale(c, town, q, sellW: 2000f);
                if (!d.ok) return false;
                AExpect(c, !AnyArms(), "a sale at peace left supply or a ledger");
                AExpect(c, SumGrudges() == grudges && SumGoodwill(q) == goodwill, "a sale at peace grudged or cost goodwill");
                AExpect(c, EntriesSince(sides, LWChronicleDefOf.LW_ColonyArmedSide).Count == 0 && EntriesSince(sides, LWChronicleDefOf.LW_ColonyArmedBothSides).Count == 0, "a sale at peace made an entry");
                AExpect(c, town.stock[idx] > stock + 1f, $"the market stock of {town.Settlement.Label} did not move ({stock:F1} -> {town.stock[idx]:F1})");
                // A buyer that is hostile to the colony is nobody's customer.
                grudges = SumGrudges();
                goodwill = SumGoodwill(null);
                ArmsTrade.Notify_Deal(LifeOf(hTarget), hEnemy, Moves(2000f), aNegotiator);
                AExpect(c, !AnyArms() && SumGrudges() == grudges && SumGoodwill(null) == goodwill, "a deal with a faction hostile to the colony counted");
                AExpect(c, EntriesSince(sides, LWChronicleDefOf.LW_ColonyArmedSide).Count == 0, "a deal with a faction hostile to the colony made an entry");
                return true;
            }
            finally
            {
                foreach (War w in suspended) w.ended = false;
            }
        }

        private static bool ASettingOff()
        {
            const string c = "a4";
            ArmsReset();
            LivingWorldMod.Stored.armsTrade = false;
            int idx = LWDefOf.LW_Weapons.index;
            float stock = aT.stock[idx], grudge = AGrudge(aN);
            int goodwill = aN.PlayerGoodwill, mark = ChronicleMark();
            ArmsDealResult d = Sale(c, aT, aB, sellW: 2000f);
            if (!d.ok) return false;
            AExpect(c, !AnyArms(), "a sale with the setting off left supply or a ledger");
            AExpect(c, AGrudge(aN) == grudge && aN.PlayerGoodwill == goodwill, "a sale with the setting off grudged or cost goodwill");
            AExpect(c, EntriesSince(mark, LWChronicleDefOf.LW_ColonyArmedSide).Count == 0, "a sale with the setting off made an entry");
            AExpect(c, aT.stock[idx] > stock + 1f, "the market stock did not move with the setting off");
            aT.armsSupplied = 500f;
            aT.armsFactionId = aB.loadID;
            AExpect(c, ArmsTrade.DefenceFactor(aT) == 1f, "the defence factor is not 1 with the setting off");
            AExpect(c, ArmsTrade.UseInBattle(aT) == 1f && aT.armsSupplied == 500f, $"a battle with the setting off used up the supply ({aT.armsSupplied})");
            AExpect(c, ArmsTrade.TooltipLines(aT, aB, LWDefOf.LW_Weapons) == null, "the tooltip warns with the setting off");
            AExpect(c, ArmsTrade.TabLine(aT) == null, "the tab shows arms with the setting off");
            ArmsTrade.DailyStep(hComp, 1f);
            AExpect(c, aT.armsSupplied == 500f, $"the daily step changed a frozen supply ({aT.armsSupplied})");
            return true;
        }

        private static bool AMarketsOff()
        {
            const string c = "a5";
            ArmsReset();
            LivingWorldMod.Stored.marketPrices = false;
            float[] stock = (float[])aT.stock.Clone();
            ArmsDealResult d = Sale(c, aT, aB, sellW: 2000f);
            if (!d.ok) return false;
            float w = d.Counted;
            AExpect(c, ANear(aT.armsSupplied, w, 0.5f / w) && ANear(Side(aWarBN, aB), w, 0.5f / w), $"with market prices off the sale supplied {aT.armsSupplied:F1} and the ledger reads {Side(aWarBN, aB):F1}, expected {w:F1}");
            AExpect(c, aT.stock.SequenceEqual(stock), "with market prices off the market stock moved");
            return true;
        }

        /// <summary>One attack on T by hEnemy with strength 1 (always repelled), the same dice every time; the defence the battle used. What the battle changes in the war and the factions is put back.</summary>
        private static float ResolveRun(string c, War warBE)
        {
            FactionState fb = hComp.StateFor(aB), fe = hComp.StateFor(hEnemy);
            float garrison = aT.garrison, score = warBE.score, bw = fb.warWeariness, ew = fe.warWeariness;
            int battles = warBE.battles;
            Rand.PushState(20261115);
            try
            {
                BattleResult r = AuditFChecks.HostileBattle(hEnemy, hTarget, aT, 1f);
                AExpect(c, !r.attackerWon, "an attack of strength 1 won");
            }
            finally
            {
                Rand.PopState();
                aT.garrison = garrison;
                warBE.score = score;
                warBE.battles = battles;
                fb.warWeariness = bw;
                fe.warWeariness = ew;
            }
            return Battle.LastDefence;
        }

        private static bool AResolve()
        {
            const string c = "a6";
            ArmsReset();
            Battle.TestNoFall = true;
            float k = Tuning.T.armsSilverPerPoint, g = aT.garrison;
            float def0 = ResolveRun(c, aWarBE);
            AExpect(c, def0 > 0f, "no defence was recorded");
            // Run 2: a tenth of the way to the cap.
            float x = 0.1f * (g + 10f) * k;
            aT.armsSupplied = x;
            aT.armsFactionId = aB.loadID;
            float def2 = ResolveRun(c, aWarBE);
            AExpect(c, ANear(def2, def0 * (1f + x / ((g + 10f) * k)), 1e-5f), $"with a supply of {x:F0} the defence was {def2:F3}, expected {def0 * (1f + x / ((g + 10f) * k)):F3} (unsupplied {def0:F3})");
            AExpect(c, ANear(aT.armsSupplied, x * 0.65f, 1e-5f), $"after the battle {aT.armsSupplied:F3} of {x:F0} is left, expected {x * 0.65f:F3}");
            // Run 3: far past the cap.
            aT.armsSupplied = 1e6f;
            aT.armsFactionId = aB.loadID;
            float def3 = ResolveRun(c, aWarBE);
            AExpect(c, def3 == def0 * (1f + Tuning.T.armsDefenceCap), $"with a huge supply the defence was {def3:F3}, expected {def0 * (1f + Tuning.T.armsDefenceCap):F3}");
            // Run 4: the setting off, a supply in the town: no effect, and the supply is not used up.
            LivingWorldMod.Stored.armsTrade = false;
            aT.armsSupplied = x;
            aT.armsFactionId = aB.loadID;
            float def4 = ResolveRun(c, aWarBE);
            AExpect(c, def4 == def0, $"with the setting off the defence was {def4:F3}, unsupplied {def0:F3}");
            AExpect(c, aT.armsSupplied == x, $"a battle with the setting off used up the supply ({aT.armsSupplied} of {x})");
            // Run 5: nothing supplied, the setting on (what history sees).
            LivingWorldMod.Stored.armsTrade = true;
            aT.armsSupplied = 0f;
            aT.armsFactionId = -1;
            float def5 = ResolveRun(c, aWarBE);
            AExpect(c, def5 == def0, $"with no supply the defence was {def5:F3}, expected {def0:F3} exactly");
            return true;
        }

        private static bool AOwner()
        {
            const string c = "a7";
            ArmsReset();
            aT.armsSupplied = 500f;
            aT.armsFactionId = aN.loadID; // the town is B's
            AExpect(c, ArmsTrade.DefenceFactor(aT) == 1f, "a supply for another owner gave a defence factor");
            ArmsTrade.DailyStep(hComp, 1f);
            AExpect(c, aT.armsSupplied == 0f && aT.armsFactionId == -1, $"a supply for another owner stayed after the daily step ({aT.armsSupplied} for {aT.armsFactionId})");
            return true;
        }

        private static bool ADecay()
        {
            const string c = "a8";
            ArmsReset();
            const float pace = 2f;
            aT.armsSupplied = 1000f;
            aT.armsFactionId = aB.loadID;
            ArmsTrade.DailyStep(hComp, pace);
            float war = 1000f * Mathf.Pow(Tuning.T.armsDecayWar, pace);
            AExpect(c, ANear(aT.armsSupplied, war, 1e-5f) && aT.armsFactionId == aB.loadID, $"at war 1000 became {aT.armsSupplied:F2}, expected {war:F2}");
            (CompSettlementLife town, Faction q, List<War> suspended) = PeaceFixture();
            try
            {
                town.armsSupplied = 1000f;
                town.armsFactionId = q.loadID;
                ArmsTrade.DailyStep(hComp, pace);
                float peace = 1000f * Mathf.Pow(Tuning.T.armsDecayPeace, pace);
                AExpect(c, ANear(town.armsSupplied, peace, 1e-5f), $"at peace 1000 became {town.armsSupplied:F2}, expected {peace:F2}");
                town.armsSupplied = 0f;
                town.armsFactionId = -1;
            }
            finally
            {
                foreach (War w in suspended) w.ended = false;
            }
            aT.armsSupplied = 5f;
            aT.armsFactionId = aB.loadID;
            ArmsTrade.DailyStep(hComp, 1f);
            AExpect(c, aT.armsSupplied == 0f && aT.armsFactionId == -1, $"a supply of 5 is still {aT.armsSupplied} (the floor is {Tuning.T.armsFloor})");
            return true;
        }

        private static bool AThresholds()
        {
            const string c = "a9";
            ArmsReset();
            int mark = ChronicleMark();
            SetSide(aWarBN, aB, 900f, 0);
            SetSide(aWarBE, aB, 900f, 0);
            ArmsTrade.Notify_Deal(aT, aB, Moves(200f), aNegotiator);
            List<ChronicleEntry> sides = EntriesSince(mark, LWChronicleDefOf.LW_ColonyArmedSide);
            AExpect(c, sides.Count == 1, $"crossing 1,000 in two wars made {sides.Count} entries, expected one");
            if (sides.Count == 1) AExpect(c, sides[0].text.Contains(aN.Name) && sides[0].text.Contains(hEnemy.Name), $"the entry does not name both enemies: {sides[0].text}");
            AExpect(c, Noted(aWarBN, aB) == 1 && Noted(aWarBE, aB) == 1, $"noted thresholds are {Noted(aWarBN, aB)} and {Noted(aWarBE, aB)}, expected 1 and 1");
            ArmsTrade.Notify_Deal(aT, aB, Moves(200f), aNegotiator);
            AExpect(c, EntriesSince(mark, LWChronicleDefOf.LW_ColonyArmedSide).Count == 1, "a further sale under the next threshold made another entry");
            mark = ChronicleMark();
            SetSide(aWarBN, aB, 4900f, 1);
            SetSide(aWarBE, aB, 900f, 0);
            ArmsTrade.Notify_Deal(aT, aB, Moves(10500f), aNegotiator);
            sides = EntriesSince(mark, LWChronicleDefOf.LW_ColonyArmedSide);
            AExpect(c, sides.Count == 1, $"crossing 15,000 and 5,000 made {sides.Count} entries, expected one");
            if (sides.Count == 1) AExpect(c, sides[0].text.Contains("at least 5000 silver"), $"the entry does not say 5000 (the smaller of the two): {sides[0].text}");
            AExpect(c, Noted(aWarBN, aB) == 3 && Noted(aWarBE, aB) == 2, $"noted thresholds are {Noted(aWarBN, aB)} and {Noted(aWarBE, aB)}, expected 3 and 2");
            return true;
        }

        private static Tradeable TradeableOf(ThingDef def) => TradeSession.deal.AllTradeables.First(t => t.ThingDef == def);

        /// <summary>The tooltip says nothing about arms: it reads the same with the setting off.</summary>
        private static bool NoArmsText(Tradeable t, TradeAction action)
        {
            string on = t.GetPriceTooltip(action);
            bool was = LivingWorldMod.Stored.armsTrade;
            LivingWorldMod.Stored.armsTrade = false;
            string off = t.GetPriceTooltip(action);
            LivingWorldMod.Stored.armsTrade = was;
            return on == off;
        }

        private static bool ATooltip()
        {
            const string c = "a11";
            ArmsReset();
            string town = aT.Settlement.Label;
            var all = new List<string>();
            var grudged = new List<string>();
            foreach (War w in hComp.wars)
            {
                if (!w.Active || !w.Involves(aB.loadID)) continue;
                Faction e = hComp.FactionById(w.Other(aB.loadID));
                if (e == null || !Diplomacy.Diplomatic(e) || !aB.HostileTo(e)) continue;
                all.Add(e.Name);
                if (!e.HostileTo(Faction.OfPlayer)) grudged.Add(e.Name);
            }
            // Enemies by birth fight without a war record and follow the wars.
            foreach (Faction e in hComp.factionStates.Select(s => s.faction))
            {
                if (e == null || e == aB || !Diplomacy.Diplomatic(e) || !FactionState.IsSimulated(e) || !Diplomacy.BornEnemy(aB, e) || !aB.HostileTo(e) || Diplomacy.ActiveWar(hComp, aB, e) != null) continue;
                all.Add(e.Name);
                if (!e.HostileTo(Faction.OfPlayer)) grudged.Add(e.Name);
            }
            AExpect(c, grudged.Contains(aN.Name) && !grudged.Contains(hEnemy.Name), $"the enemies to grudge are {string.Join(", ", grudged)}, expected {aN.Name} and not {hEnemy.Name}");
            string warLine = "LW_Arms_TooltipWar".Translate(town, all.ToCommaList(useAnd: true));
            string grudgeLine = "LW_Arms_TooltipGrudge".Translate(grudged.ToCommaList(useAnd: true));
            float cap = 2f * 0.2f * (aT.garrison + 10f) * 20f;
            string roomLine = "LW_Arms_TooltipRoom".Translate(town, Mathf.RoundToInt(cap / 10f) * 10);
            string fullLine = "LW_Arms_TooltipFull".Translate(town);
            ThingDef weapon = aWeapons[0], medicine = aMeds[0];
            ArmsTrader tr = NewTrader(aT, aB);
            GiveTrader(tr, weapon, 100f);
            GiveTrader(tr, medicine, 100f);
            GiveTrader(tr, ThingDefOf.Cloth, 100f);
            TradeSession.SetupWith(tr, aNegotiator, giftMode: false);
            try
            {
                string tip = TradeableOf(weapon).GetPriceTooltip(TradeAction.PlayerSells);
                AExpect(c, tip.Contains(warLine) && tip.Contains(grudgeLine), $"the weapon's sell tooltip lacks the war or the grudge line:\n{tip}");
                AExpect(c, tip.Contains(roomLine) && !tip.Contains(fullLine), $"the weapon's sell tooltip lacks the room line ({roomLine}):\n{tip}");
                AExpect(c, tip.Contains($"A deal counts from {Mathf.CeilToInt(Tuning.T.armsMinValue)} silver"), $"the weapon's sell tooltip does not say from what a deal counts:\n{tip}");
                AExpect(c, NoArmsText(TradeableOf(weapon), TradeAction.PlayerBuys), "the buy tooltip warns");
                AExpect(c, NoArmsText(TradeableOf(ThingDefOf.Cloth), TradeAction.PlayerSells), "a textile's tooltip warns");
                string med = TradeableOf(medicine).GetPriceTooltip(TradeAction.PlayerSells);
                AExpect(c, med.Contains(warLine) && med.Contains("LW_Arms_TooltipMedicine".Translate()), $"the medicine's tooltip lacks the war line or the half-value line:\n{med}");
                LivingWorldMod.Stored.marketPrices = false;
                AExpect(c, TradeableOf(weapon).GetPriceTooltip(TradeAction.PlayerSells).Contains(warLine), "with market prices off the arms line is gone");
                LivingWorldMod.Stored.marketPrices = aSet.markets;
                aT.armsFactionId = aB.loadID;
                aT.armsSupplied = ArmsTrade.StoreCap(aT);
                tip = TradeableOf(weapon).GetPriceTooltip(TradeAction.PlayerSells);
                AExpect(c, tip.Contains(fullLine) && !tip.Contains(roomLine), $"at its store cap the tooltip lacks the full line:\n{tip}");
            }
            finally
            {
                TradeSession.Close();
            }
            // At peace: no line.
            (CompSettlementLife qTown, Faction q, List<War> suspended) = PeaceFixture();
            try
            {
                ArmsTrader peace = NewTrader(qTown, q);
                GiveTrader(peace, weapon, 100f);
                TradeSession.SetupWith(peace, aNegotiator, giftMode: false);
                try
                {
                    AExpect(c, NoArmsText(TradeableOf(weapon), TradeAction.PlayerSells), "a town at peace warns");
                    AExpect(c, ArmsTrade.TooltipLines(qTown, q, LWDefOf.LW_Weapons) == null, "a town at peace has tooltip lines");
                }
                finally
                {
                    TradeSession.Close();
                }
            }
            finally
            {
                foreach (War w in suspended) w.ended = false;
            }
            return true;
        }

        private static bool AOdds()
        {
            const string c = "a12";
            ArmsReset();
            Faction h = hHirers[0];
            HireOffer o = OfferAgainst(h, hTarget);
            if (o.cannot != null)
            {
                problems.Add($"arms {c}: no offer from {h.Name}: {o.cannot}");
                return false;
            }
            CompSettlementLife target = LifeOf(hTarget);
            FactionState hs = hComp.StateFor(h);
            float att = o.strength * hs.TraitFactor(t => t.militarization) * KnowHow.BattleFactor(h);
            float hills = hTarget.Tile.Tile?.hilliness >= Hilliness.LargeHills ? 1.2f : 1f;
            float terms = target.Tier.fortification * hills * KnowHow.BattleFactor(hEnemy);
            float garrison = att / terms - 10f;
            if (garrison < 0f)
            {
                problems.Add($"arms {c}: the band's strength {att:F1} is below the town's base defence, no even match can be made");
                return false;
            }
            try
            {
                target.garrison = garrison;
                float o0 = HiredBands.Offers(h, hTarget).First().odds;
                AExpect(c, Mathf.Abs(o0 - 0.5f) < 0.01f, $"the unsupplied odds are {o0:F3}, expected an even match");
                target.armsFactionId = hEnemy.loadID;
                target.armsSupplied = 0.15f * (garrison + 10f) * 20f;
                float o1 = HiredBands.Offers(h, hTarget).First().odds;
                float def = (garrison + 10f) * terms;
                float expected = Battle.WinChance(att / (def * 1.15f));
                AExpect(c, Mathf.Abs(o1 - expected) < 1e-4f, $"the supplied odds are {o1:F4}, expected {expected:F4}");
                AExpect(c, o1 < o0 - 0.2f, $"arms lowered the odds from {o0:F3} to {o1:F3}, expected a drop of more than 0.2");
            }
            finally
            {
                target.armsSupplied = 0f;
                target.armsFactionId = -1;
                HireReset();
            }
            return true;
        }

        private static bool AStoreCap()
        {
            const string c = "a13";
            ArmsReset();
            if (Tuning.T.armsSilverPerPoint != 20f || Tuning.T.armsDefenceCap != 0.2f || Tuning.T.armsStoreFactor != 2f)
            {
                problems.Add($"arms {c}: the tuning is not the default (silver per point {Tuning.T.armsSilverPerPoint}, cap {Tuning.T.armsDefenceCap}, store {Tuning.T.armsStoreFactor}), the literal below does not apply");
                return false;
            }
            aT.garrison = 400f;
            ArmsTrade.Notify_Deal(aT, aB, Moves(1000f), aNegotiator);
            AExpect(c, aT.armsSupplied == 1000f, $"a sale of 1000 supplied {aT.armsSupplied}");
            ArmsTrade.Notify_Deal(aT, aB, Moves(100000f), aNegotiator);
            AExpect(c, Mathf.Abs(aT.armsSupplied - 3280f) <= 0.01f, $"a dump of 100000 left {aT.armsSupplied}, expected the cap 3280 (2 x 0.2 x 410 x 20)");
            AExpect(c, Side(aWarBN, aB) == 101000f, $"the ledger reads {Side(aWarBN, aB)}, expected 101000 (the cap holds for the town only)");
            // After a sack the garrison and so the cap fall: a sale caps only what it adds, and never cuts what the town already holds.
            float held = aT.armsSupplied;
            aT.garrison = 50f; // cap 2 x 0.2 x 60 x 20 = 480, under the 3,280 held
            try
            {
                ArmsTrade.Notify_Deal(aT, aB, Moves(100f), aNegotiator);
                AExpect(c, aT.armsSupplied == held, $"a sale of 100 at a town holding {held} over its cap 480 left {aT.armsSupplied}, expected the supply untouched");
                aT.armsSupplied = 400f;
                ArmsTrade.Notify_Deal(aT, aB, Moves(1000f), aNegotiator);
                AExpect(c, Mathf.Abs(aT.armsSupplied - 480f) <= 0.01f, $"a sale of 1000 at a town holding 400 under the cap 480 left {aT.armsSupplied}, expected the cap 480");
            }
            finally
            {
                aT.garrison = 400f;
            }
            return true;
        }

        private static bool ADisplaced()
        {
            const string c = "a15";
            ArmsReset();
            int idx = LWDefOf.LW_Weapons.index;
            float stock = aT.stock[idx], grudges = SumGrudges();
            int goodwill = SumGoodwill(aN), mark = ChronicleMark();
            // N's merchant, whose home town T was taken by B (the trader is registered to T as the incident context of a merchant party would be).
            ArmsDealResult d = Sale(c, aT, aN, sellW: 2000f);
            if (!d.ok) return false;
            AExpect(c, !AnyArms(), "a displaced merchant's sale left supply or a ledger");
            AExpect(c, SumGrudges() == grudges && SumGoodwill(aN) == goodwill, "a displaced merchant's sale grudged or cost goodwill");
            AExpect(c, EntriesSince(mark, LWChronicleDefOf.LW_ColonyArmedSide).Count == 0, "a displaced merchant's sale made an entry");
            AExpect(c, aT.stock[idx] > stock + 1f, "a displaced merchant's sale did not move the stock of the town it stands in");
            ArmsTrader tr = NewTrader(aT, aN);
            GiveTrader(tr, aWeapons[0], 100f);
            TradeSession.SetupWith(tr, aNegotiator, giftMode: false);
            try
            {
                AExpect(c, NoArmsText(TradeableOf(aWeapons[0]), TradeAction.PlayerSells) && ArmsTrade.TooltipLines(aT, aN, LWDefOf.LW_Weapons) == null, "a displaced merchant's tooltip warns");
            }
            finally
            {
                TradeSession.Close();
            }
            return true;
        }

        private static void SetGoodwill(Faction f, int target)
        {
            for (int i = 0; i < 5 && f.PlayerGoodwill != target; i++)
                f.TryAffectGoodwillWith(Faction.OfPlayer, target - f.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
        }

        private static bool AGoodwillCap()
        {
            const string c = "a16";
            // (a) Above natural goodwill vanilla adds a quarter to a loss: -5 becomes -6, and the deal must still cost exactly 5.
            ArmsReset();
            int target = Mathf.Clamp(aN.NaturalGoodwill + 20, -60, 95);
            SetGoodwill(aN, target);
            // A faction whose natural goodwill is far below zero (a Core-only tribe) turns hostile on the way down, and a hostile faction turns neutral only at 0:
            // the deal does not grudge one that is already the colony's enemy, so put the relation itself at the target, neutral.
            if (aN.HostileTo(Faction.OfPlayer)) PutRelation(aN, target, target >= 75 ? FactionRelationKind.Ally : FactionRelationKind.Neutral);
            if (aN.HostileTo(Faction.OfPlayer) || !aN.HostileTo(aB) || !aN.CanChangeGoodwillFor(Faction.OfPlayer, -5))
            {
                problems.Add($"arms {c}: {aN.Name} is not a buyer's enemy that can lose goodwill (hostile to the colony {aN.HostileTo(Faction.OfPlayer)}, at war with {aB.Name} {aN.HostileTo(aB)}, goodwill {aN.PlayerGoodwill}, changeable {aN.CanChangeGoodwillFor(Faction.OfPlayer, -5)})");
                return false;
            }
            int adjusted = -aN.CalculateAdjustedGoodwillChange(Faction.OfPlayer, -5);
            if (adjusted != 6)
            {
                problems.Add($"arms {c}: with goodwill {aN.PlayerGoodwill} (natural {aN.NaturalGoodwill}) a loss of 5 costs {adjusted}, not 6: the case cannot show the cap");
                return false;
            }
            int before = aN.PlayerGoodwill;
            ArmsDealResult d = Sale(c, aT, aB, sellW: 3000f);
            if (!d.ok) return false;
            AExpect(c, before - aN.PlayerGoodwill == 5, $"{aN.Name}'s goodwill fell by {before - aN.PlayerGoodwill}, expected exactly 5");
            // (b) Near hostility: the loss stays within the cap and the flip to hostile is vanilla's.
            ArmsReset();
            SetGoodwill(aN, -72);
            // Vanilla's first big loss from the reset goodwill overshoots below -75 and turns N hostile, and a hostile faction turns neutral only at 0:
            // put the relation itself at -72, neutral.
            if (aN.HostileTo(Faction.OfPlayer)) PutRelation(aN, -72, FactionRelationKind.Neutral);
            if (aN.HostileTo(Faction.OfPlayer) || aN.PlayerGoodwill > -70 || aN.PlayerGoodwill < -74)
            {
                problems.Add($"arms {c}: {aN.Name} could not be put at goodwill -72 and neutral (it is {aN.PlayerGoodwill}, hostile {aN.HostileTo(Faction.OfPlayer)})");
                return false;
            }
            before = aN.PlayerGoodwill;
            d = Sale(c, aT, aB, sellW: 3000f);
            if (!d.ok) return false;
            AExpect(c, before - aN.PlayerGoodwill >= 1 && before - aN.PlayerGoodwill <= Tuning.T.armsGoodwillMax, $"{aN.Name}'s goodwill fell by {before - aN.PlayerGoodwill}, expected 1..{Tuning.T.armsGoodwillMax}");
            AExpect(c, aN.HostileTo(Faction.OfPlayer), $"{aN.Name} did not turn hostile from {before} (now {aN.PlayerGoodwill})");
            Relation(aN, Faction.OfPlayer, hostile: false);
            HireReset();
            AExpect(c, !aN.HostileTo(Faction.OfPlayer) && aN.PlayerGoodwill >= 10, $"{aN.Name} could not be brought back (goodwill {aN.PlayerGoodwill})");
            return true;
        }

        /// <summary>A faction's state taken out of the component (as if it had none): the state and its place in the list.</summary>
        private static (FactionState state, int index) DropState(Faction f)
        {
            FactionState fs = hComp.ExistingStateFor(f);
            int index = hComp.factionStates.IndexOf(fs);
            hComp.factionStates.RemoveAt(index);
            Traverse.Create(hComp).Field<Dictionary<int, FactionState>>("stateById").Value.Remove(f.loadID);
            return (fs, index);
        }

        /// <summary>Puts a dropped state back where it was, and removes any state that was made in its place.</summary>
        private static void RestoreState((FactionState state, int index) dropped)
        {
            hComp.factionStates.RemoveAll(x => x.factionId == dropped.state.factionId);
            hComp.factionStates.Insert(dropped.index, dropped.state);
            Traverse.Create(hComp).Field<Dictionary<int, FactionState>>("stateById").Value[dropped.state.factionId] = dropped.state;
        }

        private static bool ANoState()
        {
            const string c = "a18";
            ArmsReset();
            // (a) A deal grudges the buyer's enemy through the state it has: with none, nothing makes one (a made state rolls traits, which draws RNG).
            var dropped = DropState(aN);
            try
            {
                int states = hComp.factionStates.Count;
                ArmsTrade.Notify_Deal(aT, aB, Moves(2000f), aNegotiator);
                AExpect(c, hComp.ExistingStateFor(aN) == null && hComp.factionStates.Count == states, $"a deal made a state for {aN.Name} (the list went from {states} to {hComp.factionStates.Count})");
                AExpect(c, aT.armsSupplied > 0f, "the deal supplied nothing, the case did not reach the grudge");
            }
            finally
            {
                RestoreState(dropped);
            }
            // (b) The daily step reads the owner's war state through the state it has: with none, no state is made and the supply still fades.
            ArmsReset();
            aT.armsFactionId = aB.loadID;
            aT.armsSupplied = 1000f;
            dropped = DropState(aB);
            try
            {
                int states = hComp.factionStates.Count;
                ArmsTrade.DailyStep(hComp, 1f);
                AExpect(c, hComp.ExistingStateFor(aB) == null && hComp.factionStates.Count == states, $"the daily step made a state for {aB.Name} (the list went from {states} to {hComp.factionStates.Count})");
                // The owner's wars and enemies by birth are known without its state.
                var fights = new List<War>();
                ArmsTrade.QualifyingWars(hComp, aB, fights);
                float expected = 1000f * (fights.Count > 0 ? Tuning.T.armsDecayWar : Tuning.T.armsDecayPeace);
                AExpect(c, ANear(aT.armsSupplied, expected, 1e-4f), $"a supply of 1000 under an owner with no state is {aT.armsSupplied:F2} after a day, expected {expected:F2} ({fights.Count} wars)");
            }
            finally
            {
                RestoreState(dropped);
            }
            return true;
        }

        private static bool AGifts()
        {
            const string c = "a17";
            // (a) A real gift.
            ArmsReset();
            ArmsDealResult d = Sale(c, aT, aB, sellW: 1000f, gift: true);
            if (!d.ok) return false;
            float v = d.soldW;
            AExpect(c, v >= 1000f && ANear(aT.armsSupplied, v, 0.5f / v) && ANear(Side(aWarBN, aB), v, 0.5f / v), $"a gift of {v:F1} supplied {aT.armsSupplied:F1} and the ledger reads {Side(aWarBN, aB):F1}");
            // (b) A gift that bought no goodwill: vanilla's actuallyTraded is false, the things were handed over all the same.
            ArmsReset();
            float[] stock = (float[])aT.stock.Clone();
            ArmsTrader tr = NewTrader(aT, aB);
            TradeSession.SetupWith(tr, aNegotiator, giftMode: true);
            try
            {
                Patch_TradeDeal_TryExecute.Prefix(TradeSession.deal, out var snapshot);
                var rows = snapshot with { Moves = Moves(600f) };
                tr.TradeCurrency = TradeCurrency.Favor;
                try
                {
                    AExpect(c, MarketTrade.CurrentOrigin() == null && MarketTrade.PlayerPriceFactor(ThingDefOf.Gold, out _, out _) == 1f,
                        "I3 favor prices changed by an active market");
                    Patch_TradeDeal_TryExecute.Finalizer(true, rows, true, true, null);
                    AExpect(c, aT.armsSupplied == 0f && aT.stock.SequenceEqual(stock), "I3 favor trade credited a silver market");
                }
                finally { tr.TradeCurrency = TradeCurrency.Silver; }
                Patch_TradeDeal_TryExecute.Finalizer(true, rows with { OwnerId = Faction.OfPlayer.loadID }, true, true, null);
                AExpect(c, aT.armsSupplied == 0f && aT.stock.SequenceEqual(stock), "I4 changed owner received supply");
                Patch_TradeDeal_TryExecute.Finalizer(false, rows, false, false, null);
                AExpect(c, aT.armsSupplied == 0f, "I1 veto granted supply");
                ArmsReset();
                Patch_TradeDeal_TryExecute.Finalizer(true, rows, false, true, null);
                AExpect(c, aT.armsSupplied == 0f && aT.stock.SequenceEqual(stock), "I1 skipped successful trade posted");
                ArmsReset();
                Patch_TradeDeal_TryExecute.Finalizer(false, rows, true, true, null);
            }
            finally
            {
                TradeSession.Close();
            }
            AExpect(c, aT.armsSupplied == 600f, $"a gift that bought no goodwill supplied {aT.armsSupplied}, expected 600");
            AExpect(c, aT.stock.SequenceEqual(stock), "a gift that bought no goodwill moved the market stock");
            // (c) The same call in a sale that did not go through.
            ArmsReset();
            TradeSession.SetupWith(NewTrader(aT, aB), aNegotiator, giftMode: false);
            try
            {
                Patch_TradeDeal_TryExecute.Finalizer(actuallyTraded: false, new(Moves(600f)), __runOriginal: false, __result: false, __exception: null);
            }
            finally
            {
                TradeSession.Close();
            }
            AExpect(c, !AnyArms(), "a sale that did not go through counted");
            // (d) A deal with nothing adjusted.
            ArmsTrader empty = NewTrader(aT, aB);
            TradeSession.SetupWith(empty, aNegotiator, giftMode: false);
            bool traded, ok;
            try
            {
                ok = TradeSession.deal.TryExecute(out traded);
            }
            finally
            {
                TradeSession.Close();
            }
            AExpect(c, ok && !traded && !AnyArms(), $"a deal with nothing adjusted: went through {ok}, traded {traded}, arms left {AnyArms()}");
            return true;
        }

        private static bool ABothSides()
        {
            const string c = "a10";
            ArmsReset();
            int bothMark = ChronicleMark(), deeds = hComp.deeds.Count;
            ArmsDealResult db = Sale(c, aT, aB, sellW: 1200f);
            if (!db.ok) return false;
            AExpect(c, !aWarBN.armsBoth && EntriesSince(bothMark, LWChronicleDefOf.LW_ColonyArmedBothSides).Count == 0, "arming one side made 'both sides'");
            ArmsDealResult dn = Sale(c, aT2, aN, sellW: 5200f);
            if (!dn.ok) return false;
            AExpect(c, aWarBN.armsBoth, $"after {Side(aWarBN, aB):F0} and {Side(aWarBN, aN):F0} the war is not marked as armed on both sides");
            List<ChronicleEntry> both = EntriesSince(bothMark, LWChronicleDefOf.LW_ColonyArmedBothSides);
            AExpect(c, both.Count == 1, $"{both.Count} 'armed both sides' entries, expected one");
            AExpect(c, hComp.deeds.Count == deeds + 1, $"{hComp.deeds.Count - deeds} new deeds, expected one");
            Deed deed = hComp.deeds.LastOrDefault();
            AExpect(c, deed != null && deed.text.Contains(aB.Name) && deed.text.Contains(aN.Name) && deed.pawn == aNegotiator, $"the deed does not name both sides or the negotiator: {deed?.text}");
            AExpect(c, Noted(aWarBN, aB) == 1 && Noted(aWarBN, aN) == 2, $"noted thresholds are {Noted(aWarBN, aB)} (B) and {Noted(aWarBN, aN)} (N), expected 1 and 2");
            Sale(c, aT, aB, sellW: 600f);
            AExpect(c, EntriesSince(bothMark, LWChronicleDefOf.LW_ColonyArmedBothSides).Count == 1 && hComp.deeds.Count == deeds + 1, "a third sale made another 'both sides' entry or deed");
            return true;
        }

        // ---- The save -------------------------------------------------------------------------------------------------

        private static CompSettlementLife OwnTown(Faction f, CompSettlementLife not) =>
            hComp.StateFor(f)?.settlements.FirstOrDefault(s => s.Active && s.Settlement.Faction == f && s != not);

        /// <summary>Right before the halfway save: distinct non-default values on two towns and a war, the war B-N as the cases left it, everything else at the defaults.</summary>
        private static void ArmsBeforeSave()
        {
            aSave = null;
            if (!armsReady) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            // Days have passed since the cases: the towns must still be B's and N's.
            CompSettlementLife t = aT.Active && aT.Settlement.Faction == aB ? aT : OwnTown(aB, aT2), t2 = aT2.Active && aT2.Settlement.Faction == aN ? aT2 : OwnTown(aN, t);
            if (t == null || t2 == null)
            {
                problems.Add($"arms save: {aB.Name} or {aN.Name} has no town left to seed");
                return;
            }
            Relation(aB, hEnemy, hostile: true);
            Relation(aB, Faction.OfPlayer, hostile: false);
            War warBE = Diplomacy.ActiveWar(comp, aB, hEnemy) ?? Diplomacy.StartWar(comp, aB, hEnemy, "arms test", ancient: false, announce: false);
            // The teardown ended the war B-N when the fixture made it: N's deal after the reload counts only if N has some war of its own with an enemy
            // that diplomacy runs for. Its fields are zeroed with the others' (the default check after the reload runs before that deal).
            Relation(aN, Faction.OfPlayer, hostile: false);
            Relation(aN, hEnemy, hostile: true);
            if (Diplomacy.ActiveWar(comp, aN, hEnemy) == null) Diplomacy.StartWar(comp, aN, hEnemy, "arms test", ancient: false, announce: false);
            var nWars = new List<War>();
            ArmsTrade.QualifyingWars(comp, aN, nWars);
            if (nWars.Count == 0)
            {
                problems.Add($"arms save: {aN.Name} has no war that counts at save time (hostile to the colony {aN.HostileTo(Faction.OfPlayer)}), the deal of case a14 would count nothing");
                return;
            }
            foreach (War w in comp.wars)
                if (w != aWarBN && w != warBE) ZeroArms(w);
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                CompSettlementLife l = s.GetComponent<CompSettlementLife>();
                if (l == null || l == t || l == t2) continue;
                l.armsSupplied = 0f;
                l.armsFactionId = -1;
            }
            t.armsSupplied = 1234.5f;
            t.armsFactionId = aB.loadID;
            t2.armsSupplied = 432.25f;
            t2.armsFactionId = aN.loadID;
            SetSide(warBE, aB, 1500.75f, 1);
            SetSide(warBE, hEnemy, 5300.5f, 2);
            warBE.armsBoth = true;
            var save = new ArmsSave { bId = aB.loadID, nId = aN.loadID, tId = t.Settlement.ID, t2Id = t2.Settlement.ID, bnId = aWarBN.id, beId = warBE.id };
            foreach (CompSettlementLife l in new[] { t, t2 }) save.towns[l.Settlement.ID] = (l.armsSupplied, l.armsFactionId);
            foreach (War w in new[] { aWarBN, warBE }) save.wars[w.id] = (w.armsA, w.armsB, w.armsNotedA, w.armsNotedB, w.armsBoth);
            save.sides = comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyArmedSide);
            save.boths = comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyArmedBothSides);
            save.deeds = comp.deeds.Count;
            aSave = save;
            Log.Message($"[LivingWorld:test] arms: seeded {t.Settlement.Label} {t.armsSupplied}, {t2.Settlement.Label} {t2.armsSupplied}, war {warBE.id} for the save");
        }

        /// <summary>After the reload, before any tick: the seeded values are back, everything else is at its default, and deals go on from them exactly (case a14).</summary>
        private static void ArmsAfterReload()
        {
            if (aSave == null) return;
            const string c = "a14";
            int before = problems.Count;
            bool done = false;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            try
            {
                hComp = comp;
                ArmsSave s = aSave;
                Faction b = comp.FactionById(s.bId), n = comp.FactionById(s.nId);
                CompSettlementLife t = ((Settlement)LivingWorldComponent.WorldObjectById(s.tId))?.GetComponent<CompSettlementLife>();
                CompSettlementLife t2 = ((Settlement)LivingWorldComponent.WorldObjectById(s.t2Id))?.GetComponent<CompSettlementLife>();
                War warBN = comp.wars.FirstOrDefault(w => w.id == s.bnId), warBE = comp.wars.FirstOrDefault(w => w.id == s.beId);
                if (b == null || n == null || t == null || t2 == null || warBN == null || warBE == null)
                {
                    problems.Add($"arms {c}: something seeded is gone after the reload (B {b != null}, N {n != null}, T {t != null}, T2 {t2 != null}, war B-N {warBN != null}, war B-E {warBE != null})");
                    return;
                }
                foreach (CompSettlementLife l in new[] { t, t2 })
                {
                    (float supplied, int faction) = s.towns[l.Settlement.ID];
                    AExpect(c, ANear(l.armsSupplied, supplied, 1e-5f) && l.armsFactionId == faction, $"{l.Settlement.Label} reads {l.armsSupplied} for {l.armsFactionId} after the reload, was {supplied} for {faction}");
                }
                foreach (War w in new[] { warBN, warBE })
                {
                    (float a, float bb, int na, int nb, bool both) = s.wars[w.id];
                    AExpect(c, Mathf.Abs(w.armsA - a) <= 0.001f && Mathf.Abs(w.armsB - bb) <= 0.001f && w.armsNotedA == na && w.armsNotedB == nb && w.armsBoth == both,
                        $"war {w.id} reads {w.armsA}/{w.armsB} noted {w.armsNotedA}/{w.armsNotedB} both {w.armsBoth} after the reload, was {a}/{bb} noted {na}/{nb} both {both}");
                }
                foreach (Settlement st in Find.WorldObjects.Settlements)
                {
                    CompSettlementLife l = st.GetComponent<CompSettlementLife>();
                    if (l == null || l == t || l == t2) continue;
                    AExpect(c, l.armsSupplied == 0f && l.armsFactionId == -1, $"{st.Label} reads {l.armsSupplied} for {l.armsFactionId} after the reload, expected 0 / -1");
                }
                foreach (War w in comp.wars)
                    if (w != warBN && w != warBE) AExpect(c, w.armsA == 0f && w.armsB == 0f && w.armsNotedA == 0 && w.armsNotedB == 0 && !w.armsBoth, $"war {w.id} has arms values after the reload");
                int sides = comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyArmedSide), boths = comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyArmedBothSides);
                AExpect(c, sides == s.sides && boths == s.boths && comp.deeds.Count == s.deeds, "the entries or deeds changed across the save");
                // Deals go on from the loaded values: exact sums, and nothing recorded again.
                Pawn negotiator = Find.AnyPlayerHomeMap?.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                (float beA, float beB, int beNA, int beNB, bool beBoth) = (warBE.armsA, warBE.armsB, warBE.armsNotedA, warBE.armsNotedB, warBE.armsBoth);
                float bSide = Side(warBE, b), eSide = Side(warBE, comp.FactionById(warBE.Other(b.loadID)));
                ArmsTrade.Notify_Deal(t, b, Moves(100f), negotiator);
                AExpect(c, Mathf.Abs(Side(warBE, b) - (bSide + 100f)) <= 0.001f && Mathf.Abs(Side(warBE, b) - 1600.75f) <= 0.001f, $"after a deal of 100 the war's side reads {Side(warBE, b)}, expected 1600.75");
                AExpect(c, Mathf.Abs(Side(warBE, comp.FactionById(warBE.Other(b.loadID))) - eSide) <= 0.001f && warBE.armsBoth == beBoth, "a deal changed the other side or 'both'");
                AExpect(c, Noted(warBE, b) == (warBE.factionA == b.loadID ? beNA : beNB), "a deal changed a noted threshold it did not cross");
                float capT = 2f * 0.2f * (t.garrison + 10f) * 20f;
                AExpect(c, ANear(t.armsSupplied, Mathf.Min(1334.5f, capT), 1e-5f), $"{t.Settlement.Label} reads {t.armsSupplied} after a deal of 100, expected {Mathf.Min(1334.5f, capT)}");
                AExpect(c, comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyArmedSide) == sides && comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyArmedBothSides) == boths
                    && comp.deeds.Count == s.deeds, "a deal of 100 after the reload recorded an entry or a deed again");
                (float anA, float anB, int nNA, int nNB, bool nBoth) = (warBN.armsA, warBN.armsB, warBN.armsNotedA, warBN.armsNotedB, warBN.armsBoth);
                float nSide = Side(warBN, n);
                ArmsTrade.Notify_Deal(t2, n, Moves(100f), negotiator);
                if (!warBN.Active) AExpect(c, warBN.armsA == anA && warBN.armsB == anB && warBN.armsNotedA == nNA && warBN.armsNotedB == nNB && warBN.armsBoth == nBoth, "a deal changed the ledger of an ended war");
                else
                {
                    AExpect(c, Mathf.Abs(Side(warBN, n) - (nSide + 100f)) <= 0.001f, $"after a deal of 100 the war B-N's side of N reads {Side(warBN, n)}, expected {nSide + 100f}");
                    AExpect(c, warBN.armsNotedA == nNA && warBN.armsNotedB == nNB && warBN.armsBoth == nBoth, "a deal changed the thresholds of the war B-N");
                }
                float capT2 = 2f * 0.2f * (t2.garrison + 10f) * 20f;
                AExpect(c, ANear(t2.armsSupplied, Mathf.Min(532.25f, capT2), 1e-5f), $"{t2.Settlement.Label} reads {t2.armsSupplied} after a deal of 100, expected {Mathf.Min(532.25f, capT2)}");
                AExpect(c, comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyArmedSide) == sides && comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyArmedBothSides) == boths
                    && comp.deeds.Count == s.deeds, "a deal of 100 for N after the reload recorded an entry or a deed again");
                // A save prepared for removal counts nothing and applies nothing.
                bool prepared = comp.preparedForRemoval;
                comp.preparedForRemoval = true;
                try
                {
                    float supplied = t.armsSupplied, ledger = Side(warBE, b);
                    AExpect(c, ArmsTrade.DefenceFactor(t) == 1f, "a prepared save still applies a defence factor");
                    ArmsTrade.Notify_Deal(t, b, Moves(2000f), negotiator);
                    AExpect(c, t.armsSupplied == supplied && Side(warBE, b) == ledger, "a prepared save counted a deal");
                }
                finally
                {
                    comp.preparedForRemoval = prepared;
                }
                done = true;
            }
            catch (Exception e)
            {
                problems.Add($"arms {c}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                if (done) armsCases++;
                Log.Message($"[LivingWorld:test] arms: case '{c} save and reload' done, {problems.Count - before} problems");
            }
        }

        private static IEnumerable<string> ArmsFinal()
        {
            Log.Message($"[LivingWorld:arms] cases={armsCases}/{ArmsExpected}");
            if (armsCases != ArmsExpected) yield return $"arms: {armsCases} cases ran to their end, expected {ArmsExpected}";
        }

        // ---- Sieges and relief (specs/wars.md) ---------------------------------------------------------------------------

        // The scenario: E (hEnemy: hostile to the colony) sends bands from FROM (its town, hTarget) against T, a town of B (a hirer: at peace with the colony and
        // at war with E, with a tile next to it a band can camp on). B2 is another hirer. Every case starts from SiegeReset (T as the fixture found it, a village,
        // food 1000; B's goodwill 50 and Neutral; E and B at war). Bands are made through the real launch (Military.LaunchBand) and arrive through the real party
        // worker; Step takes an explicit time so a day need not pass. Cases run in order; the last one keeps bands for the halfway save.
        private const int SiegeExpected = 25;
        private static int siegeCases;
        private static bool siegeReady;
        private static Faction sB, sB2;
        private static CompSettlementLife sT, sFrom;
        private static War sWar;
        private static bool sWarMade;
        private static int sWarChronicle = -2, sWarBattles;
        private static float sWarScore;
        private static War sWarOrig;
        /// <summary>Every war a siege case had to start (ended silently when the cases are over), by id (the halfway save's reload makes new objects).</summary>
        private static readonly HashSet<int> sWarsMade = new HashSet<int>();
        private static bool sDevMode;
        private static (int lastEntry, int deeds, HashSet<Letter> letters) sBefore;
        private static (bool sieges, bool parties, int maxParties) sSet;
        private static bool sB2BWas, sEB2Was;
        private static readonly List<WorldParty> sBands = new List<WorldParty>();
        private static readonly List<Caravan> sCaravans = new List<Caravan>();
        private static readonly List<IncidentContext> sContexts = new List<IncidentContext>();
        private static readonly Dictionary<System.Reflection.FieldInfo, object> sTuningOrig = new Dictionary<System.Reflection.FieldInfo, object>();
        private static readonly Dictionary<System.Reflection.FieldInfo, object> sTuningCase = new Dictionary<System.Reflection.FieldInfo, object>();
        private static readonly (Faction f, int goodwill, FactionRelationKind kind)[] sRelations = new (Faction, int, FactionRelationKind)[2];
        private static TownSnap sTSnap;
        private static SiegeRewards sRewardsBefore;

        private sealed class TownSnap
        {
            public float population, garrison, prosperity, unrest, fame, arms;
            public int armsFaction;
            public float[] stock;
            public Faction faction;
        }

        private static TownSnap SnapTown(CompSettlementLife l) => new TownSnap
        {
            population = l.population, garrison = l.garrison, prosperity = l.prosperity, unrest = l.unrest, fame = l.fame, arms = l.armsSupplied, armsFaction = l.armsFactionId,
            stock = (float[])l.stock.Clone(), faction = l.Settlement.Faction,
        };

        private static void RestoreTown(CompSettlementLife l, TownSnap s)
        {
            if (l.Settlement.Faction != s.faction) l.Settlement.SetFaction(s.faction);
            l.population = s.population;
            l.garrison = s.garrison;
            l.prosperity = s.prosperity;
            l.unrest = s.unrest;
            l.fame = s.fame;
            l.armsSupplied = s.arms;
            l.armsFactionId = s.armsFaction;
            Array.Copy(s.stock, l.stock, Math.Min(s.stock.Length, l.stock.Length));
        }

        private static void SExpect(string c, bool ok, string what)
        {
            if (!ok) problems.Add($"siege {c}: {what}");
        }

        private static IEnumerable<System.Reflection.FieldInfo> SiegeTuningFields() =>
            typeof(LivingWorldTuningDef).GetFields().Where(f => f.Name.StartsWith("siege") || f.Name.StartsWith("caravanEta"));

        private static void SnapTuning(Dictionary<System.Reflection.FieldInfo, object> into)
        {
            into.Clear();
            foreach (System.Reflection.FieldInfo f in SiegeTuningFields()) into[f] = f.GetValue(Tuning.T);
        }

        private static void PutTuning(Dictionary<System.Reflection.FieldInfo, object> from)
        {
            foreach (KeyValuePair<System.Reflection.FieldInfo, object> kv in from) kv.Key.SetValue(Tuning.T, kv.Value);
        }

        private static int Entries(ChronicleEventDef def) => hComp.chronicle.entries.Count(e => e.def == def);

        /// <summary>The battle entries about T (a plunder, a repulse, a capture, a razing).</summary>
        private static int Outcomes() => hComp.chronicle.entries.Count(e => e.worldObjectId == sT.Settlement.ID && (e.def == LWChronicleDefOf.LW_SettlementPlundered
            || e.def == LWChronicleDefOf.LW_AttackRepelled || e.def == LWChronicleDefOf.LW_SettlementCaptured || e.def == LWChronicleDefOf.LW_SettlementReclaimed || e.def == LWChronicleDefOf.LW_SettlementRazed));

        private static int Battles() => HistoryTotals.Battles;

        private static BandLaunch Launch(float strength, CompSettlementLife target, Faction faction = null, CompSettlementLife from = null)
        {
            faction ??= hEnemy;
            from ??= sFrom;
            from.garrison = 5000f;
            return Military.LaunchBand(hComp, hComp.StateFor(faction), from, target, strength);
        }

        /// <summary>A band of E against the target, as the game launches one (it stays out until the case ends). `from` defaults to the fixture's FROM town.</summary>
        private static WorldParty Band(float strength, CompSettlementLife target, CompSettlementLife from = null)
        {
            WorldParty p = Launch(strength, target, null, from).party;
            if (p == null) throw new InvalidOperationException($"no band could be launched against {target.Settlement.Label} ({LaunchWhy(from ?? sFrom, target, hEnemy)})");
            sBands.Add(p);
            return p;
        }

        /// <summary>A band of this faction's town nearest the target.</summary>
        private static WorldParty BandOf(Faction f, float strength, CompSettlementLife target)
        {
            CompSettlementLife from = hComp.StateFor(f).settlements.Where(s => s.Active && s.Settlement.Faction == f && s != target)
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, target.Settlement.Tile)).FirstOrDefault();
            if (from == null) throw new InvalidOperationException($"{f.Name} has no town to send a band from");
            WorldParty p = Launch(strength, target, f, from).party;
            if (p == null) throw new InvalidOperationException($"no band of {f.Name} could be launched against {target.Settlement.Label}");
            sBands.Add(p);
            return p;
        }

        /// <summary>The band reaches its town (the party worker, as the tick does); true when the arrival is over and the band is to go.</summary>
        private static bool ArriveAt(WorldParty b)
        {
            b.Tile = ((Settlement)b.Destination).Tile;
            bool done = b.kind.Worker.ArrivedAtDestination(b);
            if (done) b.Disband();
            return done;
        }

        private static WorldParty Camped(float strength, CompSettlementLife target = null, CompSettlementLife from = null)
        {
            target ??= sT;
            // The world goes on around the test: a town that was plundered down to a hamlet is stormed at once, nobody camps before it.
            if (Sieges.WindowTicks(target) == 0) target.population = Mathf.Max(target.population, 100f);
            WorldParty b = Band(strength, target, from);
            bool done = ArriveAt(b);
            if (done || !b.Besieging) throw new InvalidOperationException($"a band of {strength} did not camp before {target.Settlement.Label} (arrival done {done}, tier {target.Tier.order}, window {Sieges.WindowTicks(target)})");
            return b;
        }

        /// <summary>Why the game would refuse this launch (the same predicates Military.CanLaunchBand/CanAttack ask), or "" when it would take it.</summary>
        private static string LaunchWhy(CompSettlementLife from, CompSettlementLife target, Faction attacker)
        {
            List<string> why = new List<string>();
            if (from == null || target == null || attacker == null) why.Add("a side of the launch is gone");
            else
            {
                Settlement t = target.Settlement, f = from.Settlement;
                if (!WorldParty.Owned(f, attacker)) why.Add($"{f.Label} is not a town of {attacker.Name} the world owns (active {from.Active}, spawned {t != null && f.Spawned}, destroyed {f.Destroyed}, owner {f.Faction?.Name})");
                if (!WorldParty.Owned(t, t.Faction)) why.Add($"{t.Label} is not a town of its own owner the world owns (active {target.Active}, spawned {t.Spawned}, destroyed {t.Destroyed}, owner {t.Faction?.Name})");
                if (t.Faction == attacker) why.Add($"{attacker.Name} owns {t.Label} itself");
                if (!attacker.HostileTo(t.Faction)) why.Add($"{attacker.Name} is not hostile to {t.Label}'s owner {t.Faction?.Name} ({RelationWhy(attacker, t.Faction, hostile: false)})");
                if (attacker.defeated) why.Add($"{attacker.Name} is defeated");
                if (!FactionState.IsSimulated(attacker)) why.Add($"{attacker.Name} is not simulated");
            }
            LivingWorldSettings st = LivingWorldMod.Settings;
            if (!PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_WarBand))
                why.Add($"the party budget will not send one (history {SimClock.InHistory}, world parties {st.worldParties}, {WorldParty.All.Count} live of {st.maxParties} minus the player's {PartyBudget.ReservedForPlayer})");
            return string.Join("; ", why);
        }

        /// <summary>
        /// The siege staging a case asserts on, put and proved at the moment the case needs it: the target town back to the owner the cases
        /// assert on, E at war with it, and the town of E the world will send from (the fixture's FROM, or the nearest one that will).
        /// Null, with a loud line and no failure, when the world will not take the staging, so the case skips instead of judging a state it
        /// did not make.
        /// </summary>
        private static CompSettlementLife SiegeStage(string note)
        {
            if (sT.Settlement.Faction != sB) sT.Settlement.SetFaction(sB);
            PairRelation(hEnemy, sB, hostile: true, $"{note}: staging");
            CompSettlementLife from = sFrom;
            string why = LaunchWhy(from, sT, hEnemy);
            if (why != "")
            {
                from = hComp.StateFor(hEnemy).settlements.Where(s => s.Active && s.Settlement.Faction == hEnemy && s != sT)
                    .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, sT.Settlement.Tile)).FirstOrDefault(x => LaunchWhy(x, sT, hEnemy) == "");
                why = from == null ? $"{why}; and no other town of {hEnemy.Name} will send one" : "";
            }
            if (from == null)
            {
                Log.Message($"[LivingWorld:test] {note}: skipped: no band of {hEnemy.Name} could be staged against {sT.Settlement.Label} — {why}");
                return null;
            }
            return from;
        }

        private static WorldParty StagedCamped(float strength, string note)
        {
            CompSettlementLife from = SiegeStage(note);
            if (from == null) return null;
            WorldParty b = Camped(strength, sT, from);
            sBands.Remove(b); // the caller keeps it (as the save's kept bands are kept), not the clean-up
            return b;
        }

        /// <summary>
        /// Whether the staging a case asserts on still holds at the moment the case reads it: the town with the owner the cases assert on and
        /// E at war with it, and (with a band) that band alive and camped against that owner. The world may move under a case even after the
        /// case staged its own precondition (a long event the case's own actions surface can take the town over mid-case). False, with a loud
        /// line and no failure, when the staging moved: the case skips the part that needs it instead of judging a state it did not make.
        /// </summary>
        private static bool SiegeHeld(string note, WorldParty b = null)
        {
            string why = null;
            if (sT == null || sT.Settlement == null) why = "the target town is gone";
            else if (!sT.Active) why = $"{sT.Settlement.Label} is no longer active";
            else if (sT.Settlement.Faction != sB) why = $"{sT.Settlement.Label} lies with {sT.Settlement.Faction?.Name}, not {sB.Name}";
            else if (!hEnemy.HostileTo(sB)) why = $"{hEnemy.Name} is no longer at war with {sB.Name}";
            else if (b != null && (b.Destroyed || !b.Besieging)) why = $"the band is gone from the camp (destroyed {b.Destroyed}, camped {b.Besieging})";
            else if (b != null && b.siegeFactionId != sB.loadID) why = $"the band camps against {b.siegeFactionId}, not {sB.Name}";
            if (why == null) return true;
            Log.Message($"[LivingWorld:test] {note}: skipped: the staging the case asserts on moved under it — {why}");
            return false;
        }

        /// <summary>
        /// Whether a staged band is still camped where the case staged it, when the case itself flipped the town's owner between stages
        /// (so the owner check above would judge the case's own doing): false, with a loud line and no failure, when the world moved the band.
        /// </summary>
        private static bool SiegeCamped(string note, WorldParty b)
        {
            if (b != null && !b.Destroyed && b.Besieging && b.Destination is Settlement) return true;
            Log.Message($"[LivingWorld:test] {note}: skipped: the camp moved under the case (destroyed {b?.Destroyed ?? true}, camped {b?.Besieging})");
            return false;
        }

        private static IncidentContext ReliefCtx(WorldParty b, float gen, float exited)
        {
            var ctx = new IncidentContext
            {
                id = hComp.NextId(), kind = ContextKind.Raid, partyId = b.ID, defendedTownId = sT.Settlement.ID, points = b.strength, generatedPower = gen, exitedPower = exited,
                lordId = -9, createdTicks = Find.TickManager.TicksGame,
            };
            return ctx;
        }

        private static IncidentContext KeepCtx(IncidentContext ctx)
        {
            hComp.contexts.Add(ctx);
            sContexts.Add(ctx);
            return ctx;
        }

        private static Pawn FighterColonist()
        {
            Pawn first = null;
            for (int i = 0; i < 10; i++)
            {
                Pawn p = RoadChecks.TempColonist();
                if (p == null) continue;
                first ??= p;
                if (!p.WorkTagIsDisabled(WorkTags.Violent)) return p;
            }
            return first ?? throw new InvalidOperationException("no temporary colonist could be made");
        }

        private static Caravan CaravanAt(PlanetTile tile)
        {
            Caravan car = RoadChecks.MakeCaravan(tile, FighterColonist());
            sCaravans.Add(car);
            return car;
        }

        private static List<Gizmo> Reliefs(Caravan car) => car.GetComponent<CompSiegeRelief>()?.GetGizmos().ToList() ?? new List<Gizmo>();

        private static List<PlanetTile> TileNeighbours(PlanetTile t)
        {
            var list = new List<PlanetTile>();
            t.Layer.GetTileNeighbors(t, list);
            return list.Select(n => new PlanetTile(n.tileId, t.Layer)).ToList();
        }

        private static bool SiegeIsFieldTile(PlanetTile t) => CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(t);

        private static string TextPrefix(string key, params NamedArgument[] args)
        {
            string text = key.Translate(args).Resolve();
            int at = text.IndexOf('\u0001');
            return at < 0 ? text : text.Substring(0, at);
        }

        /// <summary>The war of E and B: the active one, or a new one (remembered, so the cases' end takes it down again).</summary>
        private static War SiegeWar(LivingWorldComponent comp)
        {
            War w = Diplomacy.ActiveWar(comp, hEnemy, sB);
            if (w != null) return w;
            w = Diplomacy.StartWar(comp, hEnemy, sB, "siege test", ancient: false, announce: false);
            sWarsMade.Add(w.id);
            return w;
        }

        /// <summary>What the cases write into the world beyond their own state: the war's score, battles and chronicle id, entries, deeds and letters. Put back when the cases are over.</summary>
        private static (int lastEntry, int deeds, HashSet<Letter> letters) SnapSiegeWorld(LivingWorldComponent comp) =>
            (comp.chronicle.entries.Count == 0 ? 0 : comp.chronicle.entries[comp.chronicle.entries.Count - 1].id, comp.deeds.Count, new HashSet<Letter>(Find.LetterStack.LettersListForReading));

        private static void RestoreSiegeWorld(LivingWorldComponent comp, (int lastEntry, int deeds, HashSet<Letter> letters) was)
        {
            comp.chronicle.RollbackAfter(was.lastEntry);
            if (comp.deeds.Count > was.deeds) comp.deeds.RemoveRange(was.deeds, comp.deeds.Count - was.deeds);
            foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => !was.letters.Contains(l)).ToList()) Find.LetterStack.RemoveLetter(l);
        }

        /// <summary>What a credited relief writes to the reward side besides the ledger: B's standing with the colony (goodwill and kind), the town's fame, and B's remembered <c>LW_BrokeOurSiege</c> events.</summary>
        private sealed class SiegeRewards
        {
            public Faction faction;
            public CompSettlementLife town;
            public int goodwill;
            public FactionRelationKind kind;
            public float fame;
            public List<int> ticks, goodwills;
        }

        /// <summary>The two lists of vanilla's record of <c>LW_BrokeOurSiege</c> events that affected a faction (both null when none was ever recorded), the live ones.</summary>
        private static (List<int> ticks, List<int> goodwills) BrokeSiegeEvents(Faction f)
        {
            if (!(Traverse.Create(Find.HistoryEventsManager).Field("eventsAffectingFaction").GetValue() is System.Collections.IDictionary byFaction))
                throw new InvalidOperationException("the history events manager has no 'eventsAffectingFaction' dictionary (the game changed?)");
            object map = byFaction[f];
            if (map == null) return (null, null);
            object records = map.GetType().GetProperty("Item", new[] { typeof(HistoryEventDef) })?.GetValue(map, new object[] { LWHistoryDefOf.LW_BrokeOurSiege })
                ?? throw new InvalidOperationException("the history events record has no indexer by def (the game changed?)");
            return ((List<int>)records.GetType().GetField("ticksGame").GetValue(records), (List<int>)records.GetType().GetField("customGoodwill").GetValue(records));
        }

        private static SiegeRewards SnapSiegeRewards(Faction b, CompSettlementLife town)
        {
            FactionRelation rel = b.RelationWith(Faction.OfPlayer);
            (List<int> ticks, List<int> goodwills) = BrokeSiegeEvents(b);
            return new SiegeRewards
            {
                faction = b, town = town, goodwill = rel.baseGoodwill, kind = rel.kind, fame = town.fame,
                ticks = ticks == null ? null : new List<int>(ticks), goodwills = goodwills == null ? null : new List<int>(goodwills),
            };
        }

        /// <summary>Puts the snapshot back (standing, fame, the events' lists as they were: only what the fixture added goes, and what vanilla evicted for it comes back), then compares a fresh snapshot with it.</summary>
        private static void RestoreSiegeRewards(SiegeRewards was, string c)
        {
            (List<int> ticks, List<int> goodwills) = BrokeSiegeEvents(was.faction);
            int removed = (ticks?.Count ?? 0) - (was.ticks?.Count ?? 0);
            PutRelation(was.faction, was.goodwill, was.kind);
            was.town.fame = was.fame;
            if (ticks != null)
            {
                ticks.Clear();
                if (was.ticks != null) ticks.AddRange(was.ticks);
            }
            if (goodwills != null)
            {
                goodwills.Clear();
                if (was.goodwills != null) goodwills.AddRange(was.goodwills);
            }
            SiegeRewards now = SnapSiegeRewards(was.faction, was.town);
            SExpect(c, now.goodwill == was.goodwill && now.kind == was.kind && Mathf.Approximately(now.fame, was.fame)
                && (now.ticks ?? new List<int>()).SequenceEqual(was.ticks ?? new List<int>()) && (now.goodwills ?? new List<int>()).SequenceEqual(was.goodwills ?? new List<int>()),
                $"the reward state is not as before the cases after the teardown: {was.faction.Name} goodwill {now.goodwill} ({was.goodwill} before), kind {now.kind} ({was.kind}), {now.town.Settlement.Label} fame {now.fame:F3} ({was.fame:F3}), "
                + $"'broke our siege' events {now.ticks?.Count ?? 0} ({was.ticks?.Count ?? 0} before)");
            Log.Message($"[LivingWorld:test] siege: {c} reward state put back ({removed} 'broke our siege' events removed, goodwill {was.goodwill}, kind {was.kind}, fame {was.fame:F3})");
        }

        private static void SiegeReset()
        {
            LivingWorldSettings st = LivingWorldMod.Stored;
            st.sieges = true;
            st.worldParties = true;
            st.maxParties = 120;
            Battle.TestNoFall = true;
            Battle.TestFall = null;
            Sieges.TestBusyTownId = -1;
            Sieges.TestEventPending = false;
            Interception.TestEmptyDraws = 0;
            Interception.TestNoMap = false;
            PutTuning(sTuningCase);
            RestoreTown(sT, sTSnap);
            sT.population = 100f;
            sT.armsSupplied = 0f;
            sT.armsFactionId = -1;
            sT.stock[LWDefOf.LW_Food.index] = 1000f;
            PutRelation(sB, 50, FactionRelationKind.Neutral);
            Relation(hEnemy, Faction.OfPlayer, hostile: true);
            Relation(hEnemy, sB, hostile: true);
            PairRelation(hEnemy, sB2, sEB2Was, "siege reset");
            PairRelation(sB2, sB, sB2BWas, "siege reset");
            if (sWar == null || !sWar.Active) sWar = SiegeWar(hComp);
            hComp.siegeCredits.Clear();
            Sieges.ResetStatics();
            if (hEnemy.HostileTo(sB) == false || !hEnemy.HostileTo(Faction.OfPlayer) || sB.HostileTo(Faction.OfPlayer))
                ResetProblem($"siege: the relations could not be put back (E-B hostile {hEnemy.HostileTo(sB)}, E-colony hostile {hEnemy.HostileTo(Faction.OfPlayer)}, B-colony hostile {sB.HostileTo(Faction.OfPlayer)}); the cases after this one are not reliable");
            // Every relation a case flips is verified here too: B2's two are what the fixture found, so a case whose flip survived into the next one says so.
            if (hEnemy.HostileTo(sB2) != sEB2Was || sB2.HostileTo(sB) != sB2BWas)
                ResetProblem($"siege: B2's relations were not put back (E-B2 hostile {hEnemy.HostileTo(sB2)}, was {sEB2Was}: {RelationWhy(hEnemy, sB2, sEB2Was)}; B2-B hostile {sB2.HostileTo(sB)}, was {sB2BWas}: {RelationWhy(sB2, sB, sB2BWas)}); the cases after this one are not reliable");
        }

        private static void SCase(string name, Action body, bool count = true)
        {
            int before = problems.Count;
            bool done = false;
            try
            {
                SiegeReset();
                body();
                done = true;
            }
            catch (Exception e)
            {
                problems.Add($"siege {name}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                try
                {
                    SiegeCleanUp();
                }
                catch (Exception e)
                {
                    problems.Add($"siege {name}: clean-up: {e.GetType().Name}: {e.Message}");
                }
            }
            if (done && count) siegeCases++;
            Log.Message($"[LivingWorld:test] siege: case '{name}' done, {problems.Count - before} problems");
        }

        /// <summary>What every case puts back: the switches, tuning, T and its owner, the two hirers' standing, follows, its bands, contexts and caravans.</summary>
        private static void SiegeCleanUp()
        {
            LivingWorldSettings st = LivingWorldMod.Stored;
            st.sieges = true;
            st.worldParties = true;
            st.maxParties = 120;
            Battle.TestNoFall = true;
            Battle.TestFall = null;
            Sieges.TestBusyTownId = -1;
            Sieges.TestEventPending = false;
            Interception.TestEmptyDraws = 0;
            Interception.TestNoMap = false;
            Prefs.DevMode = sDevMode;
            PutTuning(sTuningCase);
            foreach (WorldParty b in sBands)
                if (!b.Destroyed) b.Disband();
            sBands.Clear();
            foreach (IncidentContext ctx in sContexts) hComp.contexts.Remove(ctx);
            sContexts.Clear();
            foreach (Caravan c in sCaravans) RoadChecks.DisposeCaravan(c);
            sCaravans.Clear();
            RestoreTown(sT, sTSnap);
            foreach ((Faction f, int goodwill, FactionRelationKind kind) in sRelations) PutRelation(f, goodwill, kind);
            PairRelation(sB2, sB, sB2BWas, "siege clean-up");
            PairRelation(hEnemy, sB2, sEB2Was, "siege clean-up");
            if (Follows.Is(FollowKind.Town, sT.Settlement.ID)) Follows.Toggle(FollowKind.Town, sT.Settlement.ID, sT.Settlement.Label);
            if (Follows.Is(FollowKind.Faction, sB.loadID)) Follows.Toggle(FollowKind.Faction, sB.loadID, sB.Name);
            hComp.siegeCredits.Clear();
            Sieges.ResetStatics();
        }

        /// <summary>
        /// Runs any queued long events to completion, bounded (the shared pump: Testing/LongEventDrain.cs). The whole
        /// check suite runs inside one frame, so an event queued by it (HugsLib queues a Map.FinalizeInit "OnMapLoaded"
        /// event for every map generated synchronously here) cannot drain until the next frame and every later check in
        /// the burst sees the world as busy (v0.4 s13 diagnosis, .work/evidence-v04-s13). A real game drains between
        /// frames; the fixture has no frames.
        /// </summary>
        private static void DrainLongEvents() => LongEventDrain.Drain("diplomacy");

        private static void SiegeChecks()
        {
            siegeCases = 0;
            siegeReady = false;
            LivingWorldSettings st = LivingWorldMod.Stored;
            sSet = (st.sieges, st.worldParties, st.maxParties);
            sDevMode = Prefs.DevMode;
            sWarsMade.Clear();
            sWarOrig = null;
            sBefore = SnapSiegeWorld(LivingWorldComponent.Instance);
            sRewardsBefore = null;
            SnapTuning(sTuningOrig);
            try
            {
                if (!SiegeFixture()) return;
                DrainLongEvents();
                SCase("s1 alerts", SiegeAlerts);
                SCase("s2 begin", SiegeBegin);
                SCase("s3 tiers", SiegeTiers);
                SCase("s4 drain", SiegeDrain);
                SCase("s5 storm equals an arrival", SiegeStorm);
                SCase("s6 busy town", SiegeBusy);
                SCase("s7 setting off while camped", SiegeOff);
                SCase("s8 owner changed", SiegeOwner);
                SCase("s9 peace", SiegePeace);
                SCase("s10 target gone, phase guard, dev gizmo", SiegeGone);
                SCase("s11 outcomes", SiegeOutcomes);
                SCase("s12 engaged and self-heal", SiegeEngaged);
                SCase("s13 gizmo", SiegeGizmos);
                SCase("s14 ledger prune", SiegePrune);
                SCase("s15 party budget", SiegeBudget);
                SCase("s16 hooks", SiegeHooks);
                SCase("s17 prepare and off", SiegePrepare);
                SCase("s19 off while waiting", SiegeOffDrain);
                SCase("s20 empty draws", SiegeDraws);
                SCase("s21 state words agree", SiegeStateWords);
                SCase("s22 the camp's tile is named", SiegeCampPlace);
                SCase("s23 alerts with a caravan estimate", SiegeCaravanAlerts);
                SCase("s24 open matters: sieges", SiegeMatters);
                SCase("s25 the town changed owner", SiegeOwnerWords);
                SCase("kept for the save", SiegeKeep, count: false); // last: its bands and contexts are what the save keeps
            }
            catch (Exception e)
            {
                problems.Add($"siege: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                try
                {
                    SiegeTakeDown(LivingWorldComponent.Instance);
                }
                catch (Exception e)
                {
                    problems.Add($"siege: the fixture could not be taken down: {e.GetType().Name}: {e.Message}");
                }
                PutTuning(sTuningOrig);
                Prefs.DevMode = sDevMode;
                st.sieges = sSet.sieges;
                st.worldParties = sSet.parties;
                st.maxParties = sSet.maxParties;
                Battle.TestNoFall = false;
                Sieges.TestBusyTownId = -1;
                Sieges.TestEventPending = false;
                Interception.TestEmptyDraws = 0;
                Interception.TestNoMap = false;
                Sieges.ResetStatics();
            }
        }

        /// <summary>The cases are over: the war the fixture found has its score, battles and chronicle id back, a war it made is over, and the entries, deeds and letters the cases wrote are gone.</summary>
        private static void SiegeTakeDown(LivingWorldComponent comp)
        {
            if (sWarOrig != null)
            {
                sWarOrig.chronicleId = sWarChronicle;
                sWarOrig.score = sWarScore;
                sWarOrig.battles = sWarBattles;
            }
            foreach (War w in comp.wars)
                if (sWarsMade.Contains(w.id)) Diplomacy.EndWar(w, null);
            try
            {
                if (sRewardsBefore != null) RestoreSiegeRewards(sRewardsBefore, "siege teardown");
            }
            finally
            {
                RestoreSiegeWorld(comp, sBefore);
            }
        }

        private static bool SiegeFixture()
        {
            HireReset();
            sB = hHirers[0];
            sB2 = hHirers[1];
            sFrom = LifeOf(hTarget);
            sT = null;
            foreach (CompSettlementLife s in hComp.StateFor(sB).settlements.Where(t => t.Active && t.Settlement.Faction == sB && !SettlementOps.Protected(t.Settlement))
                .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(hMap.Tile, t.Settlement.Tile)))
                if (Sieges.CampTile(s.Settlement, PlanetTile.Invalid) != s.Settlement.Tile)
                {
                    sT = s;
                    break;
                }
            if (sT == null)
            {
                problems.Add("siege: no town of B with a camp tile");
                return false;
            }
            sTSnap = SnapTown(sT);
            sRewardsBefore = SnapSiegeRewards(sB, sT);
            Faction player = Faction.OfPlayer;
            sRelations[0] = (sB, sB.RelationWith(player).baseGoodwill, sB.RelationWith(player).kind);
            sRelations[1] = (sB2, sB2.RelationWith(player).baseGoodwill, sB2.RelationWith(player).kind);
            sB2BWas = sB2.HostileTo(sB);
            sEB2Was = hEnemy.HostileTo(sB2);
            sWar = Diplomacy.ActiveWar(hComp, hEnemy, sB);
            sWarMade = sWar == null;
            sWar ??= SiegeWar(hComp);
            if (!sWarMade) (sWarOrig, sWarChronicle, sWarScore, sWarBattles) = (sWar, sWar.chronicleId, sWar.score, sWar.battles);
            // A war with no chronicle entry (worldgen's) gets one, so a cause check is not a check of -1 against -1.
            if (sWar.chronicleId == -1 && hComp.chronicle.entries.Count > 0) sWar.chronicleId = hComp.chronicle.entries[hComp.chronicle.entries.Count - 1].id;
            LivingWorldSettings st = LivingWorldMod.Stored;
            st.worldParties = true;
            st.maxParties = 120;
            st.sieges = true;
            Tuning.T.siegeAlertRange = 1000f;
            Tuning.T.caravanEtaTicksPerTile = 1f; // the fixture's towns are far: a caravan is always in time, so the cases' alerts stay in full form
            SnapTuning(sTuningCase);
            siegeReady = true;
            Log.Message($"[LivingWorld:test] siege: E {hEnemy.Name} FROM {sFrom.Settlement.Label} B {sB.Name} T {sT.Settlement.Label} camp {Sieges.CampTile(sT.Settlement, PlanetTile.Invalid)} war {sWar.id} made {sWarMade}");
            return true;
        }

        // ---- The cases -----------------------------------------------------------------------------------------------

        private static void SiegeAlerts()
        {
            const string c = "s1";
            Settlement town = sT.Settlement;
            int alerts = Sieges.StatAlerts, suppressed = Sieges.StatAlertsSuppressed;
            WorldParty first = Band(200f, sT);
            SExpect(c, Sieges.StatAlerts == alerts + 1, $"a band of a faction hostile to the colony marching on a friend's town made {Sieges.StatAlerts - alerts} alerts, expected 1");
            string text = Sieges.LastAlertText ?? "";
            string window = "LW_SiegeAlert_Window".Translate((Sieges.WindowTicks(sT) / GenDate.TicksPerHour).Named("HOURS")).Resolve();
            SExpect(c, text.Contains(town.Label) && text.Contains(BandSize.Word(200f)) && text.Contains("LW_SiegeAlert_Friend".Translate(sB.Name.Named("DEFENDER")).Resolve())
                && text.Contains(first.TicksToArrive().ToStringTicksToPeriod()) && text.Contains(window), $"the alert reads '{text}': it must name the town, '{BandSize.Word(200f)}', the friend ('{sB.Name}'), the ETA and '{window}'");
            CaravanEta.Estimate eta = CaravanEta.FromHome(town.Tile);
            string clause = "LW_SiegeAlert_Caravan".Translate(eta.home.Parent.Label.Named("COLONY"), eta.ticks.ToStringTicksToPeriod(allowSeconds: false).Named("CARAVAN")).Resolve();
            SExpect(c, eta.Valid && eta.reachable && text.Contains(clause) && !Sieges.LastAlertShort, $"the alert reads '{text}': it must carry the caravan clause '{clause}' (home {eta.home != null}, reachable {eta.reachable})");
            Band(200f, sT);
            SExpect(c, Sieges.StatAlerts == alerts + 1 && Sieges.StatAlertsSuppressed == suppressed + 1, "a second band within a day made another alert, or was not counted as suppressed");
            // Not a friend: goodwill 10.
            Sieges.ResetStatics();
            SetGoodwill(sB, 10);
            SExpect(c, sB.PlayerGoodwill == 10 && sB.PlayerRelationKind != FactionRelationKind.Ally, $"the case could not put {sB.Name}'s goodwill at 10 ({sB.PlayerGoodwill})");
            alerts = Sieges.StatAlerts;
            Band(200f, sT);
            SExpect(c, Sieges.StatAlerts == alerts, "a band against the town of a faction that is not a friend was announced");
            // Followed: no range or goodwill needed.
            Sieges.ResetStatics();
            if (Follows.Toggle(FollowKind.Town, town.ID, town.Label))
            {
                Band(200f, sT);
                SExpect(c, Sieges.StatAlerts == alerts + 1 && (Sieges.LastAlertText ?? "").Contains("LW_SiegeAlert_Followed".Translate().Resolve()), $"a followed town's alert: '{Sieges.LastAlertText}'");
                Follows.Toggle(FollowKind.Town, town.ID, town.Label);
            }
            else problems.Add("siege s1: the case could not follow the town (the list is full)");
            // A friend, but far from the colony.
            SetGoodwill(sB, 50);
            Tuning.T.siegeAlertRange = 1f;
            Sieges.ResetStatics();
            alerts = Sieges.StatAlerts;
            Band(200f, sT);
            SExpect(c, Sieges.StatAlerts == alerts, "a friend's town beyond the alert range was announced");
            Tuning.T.siegeAlertRange = 1000f;
            // A band of a faction that is not hostile to the colony (it fights B, so it comes to T): never announced.
            Relation(sB2, sB, hostile: true);
            SExpect(c, !sB2.HostileTo(Faction.OfPlayer), $"{sB2.Name} is hostile to the colony: the case cannot show a band that is not");
            Sieges.ResetStatics();
            alerts = Sieges.StatAlerts;
            BandOf(sB2, 200f, sT);
            SExpect(c, Sieges.StatAlerts == alerts && Sieges.AlertReason(town, sB2) == null, "a band of a faction at peace with the colony was announced");
            SExpect(c, Sieges.AlertReason(town, hEnemy) == "LW_SiegeAlert_Friend", $"the reason for E's band is '{Sieges.AlertReason(town, hEnemy)}'");
            // Off.
            LivingWorldMod.Stored.sieges = false;
            Sieges.ResetStatics();
            Band(200f, sT);
            SExpect(c, Sieges.StatAlerts == alerts && Sieges.AlertReason(town, hEnemy) == null, "an alert came with the setting off");
        }

        private static void SiegeBegin()
        {
            const string c = "s2";
            Settlement town = sT.Settlement;
            int cameStat = Sieges.StatBegun, camps = Sieges.StatCampMessages;
            WorldParty b = Band(200f, sT);
            PlanetTile cameFrom = b.CameFrom;
            int now = Find.TickManager.TicksGame, battles = Battles(), outcomes = Outcomes(), captured = Captures();
            float garrison = sT.garrison;
            bool done = ArriveAt(b);
            SExpect(c, !done && !b.Destroyed, $"the arrival was over ({done}) or the band gone: it must camp");
            SExpect(c, b.siegeUntilTick == now + Sieges.WindowTicks(sT), $"it storms at {b.siegeUntilTick}, expected {now + Sieges.WindowTicks(sT)}");
            SExpect(c, b.siegeFactionId == sB.loadID && b.siegeDrainTick == now && b.siegeEngagedTick == -1, $"faction {b.siegeFactionId} drain {b.siegeDrainTick} engaged {b.siegeEngagedTick}");
            PlanetTile camp = Sieges.CampTile(town, cameFrom);
            SExpect(c, b.Tile == camp && town.Tile.Layer.IsNeighbor(b.Tile, town.Tile) && SiegeIsFieldTile(b.Tile), $"the band stands on {b.Tile}, expected the camp tile {camp} next to the town");
            SExpect(c, b.phase == PartyPhase.Outbound && b.Destination == town, "the camped band changed its phase or destination");
            SExpect(c, Battles() == battles && Mathf.Approximately(sT.garrison, garrison) && Outcomes() == outcomes && Captures() == captured, "a battle was fought at the arrival");
            SExpect(c, Sieges.StatBegun == cameStat + 1 && Sieges.StatCampMessages == camps + 1, "the camp was not counted or announced");
            // A second camp before the town within a day: no second message.
            WorldParty b2 = Band(120f, sT);
            int suppressed = Sieges.StatAlertsSuppressed;
            ArriveAt(b2);
            SExpect(c, b2.Besieging && Sieges.StatCampMessages == camps + 1 && Sieges.StatAlertsSuppressed == suppressed + 1, "a second camp within a day was announced again, or not counted as suppressed");
            // What the player reads.
            string inspect = b.GetInspectString();
            SExpect(c, inspect.Contains(TextPrefix("LW_Siege_Inspect", town.Label, "\u0001")) && !inspect.Contains(TextPrefix("LW_Party_ETA", "\u0001")), $"the band's inspect string '{inspect}' has no siege line, or still the ETA");
            // Two camps are two lines; the pane holds a few rows only, so a long name can leave the second camp to the settlement tab.
            string[] camped = (Sieges.TownLine(sT) ?? "").Split('\n');
            string pane = sT.CompInspectStringExtra();
            List<string> rows = sT.InspectLines().Select(l => l.text).ToList();
            SExpect(c, camped.Count(l => l.Contains(hEnemy.Name)) >= 2 && camped.All(rows.Contains) && pane.Split('\n').Contains(camped[0]),
                $"the town's inspect string does not name its besieger: camps '{string.Join(" / ", camped)}', pane '{pane.Replace("\n", " / ")}'");
            if (!pane.Contains(camped[^1])) Log.Message($"[LivingWorld:test] siege: s2 the second camp is left to the tab: pane '{pane.Replace("\n", " / ")}', camps '{string.Join(" / ", camped)}'");
            // Only Step ends a siege.
            (int until, int fac, int drain, int eng) = (b.siegeUntilTick, b.siegeFactionId, b.siegeDrainTick, b.siegeEngagedTick);
            battles = Battles();
            bool again = b.kind.Worker.ArrivedAtDestination(b);
            SExpect(c, !again && b.Besieging && b.siegeUntilTick == until && b.siegeFactionId == fac && b.siegeDrainTick == drain && b.siegeEngagedTick == eng && Battles() == battles, "a second arrival of a camped band fought or changed the siege");
        }

        private static void SiegeTiers()
        {
            const string c = "s3";
            LivingWorldTuningDef t = Tuning.T;
            foreach ((float pop, int order) in new[] { (20f, 0), (100f, 1), (200f, 2), (500f, 3) })
            {
                sT.population = pop;
                SExpect(c, sT.Tier.order == order, $"population {pop} is tier {sT.Tier.order}, expected {order}: the case cannot show the window");
                int expected = order < t.siegeMinTier ? 0 : Mathf.RoundToInt((t.siegeBaseHours + t.siegeHoursPerTier * (order - t.siegeMinTier)) * GenDate.TicksPerHour);
                SExpect(c, Sieges.WindowTicks(sT) == expected, $"tier {order}: window {Sieges.WindowTicks(sT)}, expected {expected}");
            }
            // Below the smallest tier the band fights at once.
            sT.population = 20f;
            WorldParty hamlet = Band(200f, sT);
            int battles = Battles();
            ArriveAt(hamlet);
            SExpect(c, Battles() == battles + 1 && !hamlet.Besieging, "a band at a hamlet camped instead of fighting at once");
            // A band the colony hired never camps (its contract's arrival is its own path).
            sT.population = 100f;
            HireReset();
            HireContract k = MarchingHire("s3", sB, hTarget, out WorldParty hired);
            if (k == null || hired == null) return;
            sBands.Add(hired);
            SExpect(c, Sieges.WindowTicks(hired, sT) == 0 && Sieges.WindowTicks(sT) > 0, $"a hired band's window is {Sieges.WindowTicks(hired, sT)} (an ordinary band's {Sieges.WindowTicks(sT)}): it must be 0");
            hired.Disband();
            HireReset();
        }

        private static void SiegeDrain()
        {
            const string c = "s4";
            float d = Tuning.T.siegeFoodDrainPerDay;
            int food = LWDefOf.LW_Food.index;
            WorldParty b = Camped(200f);
            int start = b.siegeDrainTick;
            Sieges.Step(b, start + 30000);
            SExpect(c, ANear(sT.stock[food], 1000f * Mathf.Pow(1f - d, 0.5f), 1e-4f), $"half a day of siege left {sT.stock[food]:F2} food, expected {1000f * Mathf.Pow(1f - d, 0.5f):F2}");
            float after = sT.stock[food];
            Sieges.Step(b, start + 30000);
            SExpect(c, sT.stock[food] == after, "the same moment drained the food again");
            Sieges.Step(b, start + 32000);
            SExpect(c, sT.stock[food] == after, "less than an hour later drained the food");
            Sieges.Step(b, start + 59999);
            SExpect(c, ANear(sT.stock[food], 1000f * Mathf.Pow(1f - d, 59999f / 60000f), 1e-4f), $"the food reads {sT.stock[food]:F2}, expected {1000f * Mathf.Pow(1f - d, 59999f / 60000f):F2}");
            SExpect(c, b.Besieging && b.siegeUntilTick > start + 59999, "the band stormed inside its window");
        }

        private static void SiegeStorm()
        {
            const string c = "s5";
            Battle.TestNoFall = true;
            WorldParty b = Camped(200f);
            TownSnap snap = SnapTown(sT);
            int battles = Battles(), outcomes = Outcomes(), resolved = Sieges.StatResolved;
            Rand.PushState(4242);
            float d1, g1;
            try
            {
                Sieges.Step(b, b.siegeUntilTick - 1);
                SExpect(c, Battles() == battles, "the band stormed before its window ended");
                Sieges.Step(b, b.siegeUntilTick);
                SExpect(c, Battles() == battles + 1 && Outcomes() == outcomes + 1, $"the storm made {Battles() - battles} battles and {Outcomes() - outcomes} entries, expected 1 and 1");
                SExpect(c, (b.Destroyed || b.phase == PartyPhase.Returning) && !b.Besieging && Sieges.StatResolved == resolved + 1, "the band is still camped after its storm");
                d1 = Battle.LastDefence;
                g1 = sT.garrison;
            }
            finally
            {
                Rand.PopState();
            }
            // The same town, the same dice, an arrival with no window: the same battle.
            RestoreTown(sT, snap);
            LivingWorldMod.Stored.sieges = false;
            WorldParty direct = Band(200f, sT);
            Rand.PushState(4242);
            float d2, g2;
            try
            {
                ArriveAt(direct);
                d2 = Battle.LastDefence;
                g2 = sT.garrison;
            }
            finally
            {
                Rand.PopState();
            }
            SExpect(c, d1 == d2 && g1 == g2, $"the storm after the window (defence {d1}, garrison {g1}) is not the arrival's battle (defence {d2}, garrison {g2})");
        }

        private static void SiegeBusy()
        {
            const string c = "s6";
            Sieges.TestBusyTownId = sT.Settlement.ID;
            int battles = Battles();
            int wait = Mathf.RoundToInt(Tuning.T.siegeMaxWaitHours * GenDate.TicksPerHour);
            // (a) The map is open: the band waits, and gives up long after its window.
            WorldParty b = Camped(200f);
            Sieges.Step(b, b.siegeUntilTick + 1);
            SExpect(c, Battles() == battles && b.Besieging, "(a) a band stormed a town that had a map");
            SExpect(c, Has(b.GetInspectString(), Sieges.StatePhrase(b, Find.TickManager.TicksGame)) && Sieges.StateOf(b, Find.TickManager.TicksGame) == SiegeState.Waiting,
                "(a) the band's inspect string does not say it is waiting (Step moves no clock: the real time is before the deadline)");
            int abandoned = Sieges.StatAbandoned;
            Sieges.Step(b, b.siegeUntilTick + wait);
            SExpect(c, Battles() == battles && b.phase == PartyPhase.Returning && !b.Besieging && Mathf.Approximately(b.strength, 200f) && Sieges.StatAbandoned == abandoned + 1, "(a) the band did not give up and go home with its strength");
            // (b) The setting is off while the map stands: still no storm.
            WorldParty b2 = Camped(200f);
            LivingWorldMod.Stored.sieges = false;
            Sieges.Step(b2, b2.siegeUntilTick + 1);
            SExpect(c, Battles() == battles && b2.Besieging, "(b) a band stormed a town that had a map because the setting was off");
            Sieges.Step(b2, b2.siegeUntilTick + wait);
            SExpect(c, Battles() == battles && b2.phase == PartyPhase.Returning && Mathf.Approximately(b2.strength, 200f), "(b) the band did not give up");
            // (c) The town changed hands to another enemy of the band, and is a hamlet: no window, but not while the map stands.
            LivingWorldMod.Stored.sieges = true;
            Sieges.TestBusyTownId = sT.Settlement.ID;
            WorldParty b3 = Camped(200f);
            Relation(hEnemy, sB2, hostile: true);
            sT.Settlement.SetFaction(sB2);
            sT.population = 20f;
            int now1 = b3.siegeUntilTick + 1;
            Sieges.Step(b3, now1);
            SExpect(c, Battles() == battles && b3.Besieging, "(c) a band stormed a town that had a map after an owner change");
            Sieges.TestBusyTownId = -1;
            Sieges.Step(b3, now1 + 1);
            SExpect(c, Battles() == battles + 1 && !b3.Besieging, "(c) a hamlet that changed hands was not stormed at once when its map was gone");
        }

        private static void SiegeOff()
        {
            const string c = "s7";
            WorldParty b = Camped(200f), engaged = Camped(150f), missingTuning = Camped(150f), missingFood = Camped(160f);
            int battles = Battles();
            int now = Find.TickManager.TicksGame;
            LivingWorldMod.Stored.sieges = false;
            Sieges.Step(b, now);
            SExpect(c, Battles() == battles + 1 && !b.Besieging, "with the setting off a camped band did not storm at once");
            engaged.siegeEngagedTick = now;
            IncidentContext ctx = KeepCtx(ReliefCtx(engaged, 100f, 0f));
            battles = Battles();
            Sieges.Step(engaged, now);
            SExpect(c, Battles() == battles && engaged.Besieging, "an engaged band stormed while the colony fought it");
            hComp.contexts.Remove(ctx);
            Sieges.Step(engaged, now + Tuning.T.siegeEngagedTimeoutTicks);
            SExpect(c, Battles() == battles + 1 && !engaged.Besieging, "with the setting off the band did not storm once the fight was over");
            float returningStrength = missingTuning.strength;
            missingTuning.siegeEngagedTick = now;
            var tuning = LWDefOf.LW_Tuning;
            try
            {
                LWDefOf.LW_Tuning = null;
                Sieges.Step(missingTuning, now);
                SExpect(c, !missingTuning.Besieging && missingTuning.phase == PartyPhase.Returning
                    && missingTuning.strength == returningStrength, "a saved engaged band lost strength or stayed camped without tuning");
            }
            finally { LWDefOf.LW_Tuning = tuning; }
            LivingWorldMod.Stored.sieges = true;
            var food = LWDefOf.LW_Food;
            try
            {
                LWDefOf.LW_Food = null;
                battles = Battles();
                Sieges.Step(missingFood, now + GenDate.TicksPerHour);
                SExpect(c, !missingFood.Besieging && missingFood.phase == PartyPhase.Returning && missingFood.strength == 160f
                    && Battles() == battles, "camp missing its food def failed to return intact");
            }
            finally { LWDefOf.LW_Food = food; }
        }

        private static void SiegeOwner()
        {
            const string c = "s8";
            Faction owner = sT.Settlement.Faction;
            // (a) Taken by the band's own faction: it reinforces the town.
            WorldParty a = Camped(200f);
            sT.Settlement.SetFaction(hEnemy);
            float garrison = sT.garrison;
            int battles = Battles();
            Sieges.Step(a, Find.TickManager.TicksGame);
            SExpect(c, a.Destroyed && Battles() == battles && Mathf.Abs(sT.garrison - (garrison + 200f)) < 0.01f, $"(a) the band of the new owner did not reinforce: garrison {sT.garrison:F1}, expected {garrison + 200f:F1}");
            sT.Settlement.SetFaction(owner);
            // (b) Taken by a faction that is no enemy of the band: it goes home with what it paid. The peace has to be vanilla's own and proved before the step:
            // a band that camps a town of a faction at peace with it is the product's failure, a pair vanilla will not put at peace is not the case's to judge.
            if (PairRelation(hEnemy, sB2, hostile: false, $"siege {c}: (b)"))
            {
                WorldParty b = Camped(200f);
                sT.Settlement.SetFaction(sB2);
                Sieges.Step(b, Find.TickManager.TicksGame);
                SExpect(c, b.phase == PartyPhase.Returning && !b.Besieging && b.strength == b.strengthPaid && Battles() == battles, $"(b) the band did not turn back with its strength after the town changed to a faction it is at peace with ({sB2.Name} hostile to {hEnemy.Name} {hEnemy.HostileTo(sB2)}, goodwill {hEnemy.GoodwillWith(sB2)}, kind {hEnemy.RelationWith(sB2).kind})");
                sT.Settlement.SetFaction(owner);
            }
            // (c) Taken by another enemy of the band: a fresh siege against the new owner.
            if (PairRelation(hEnemy, sB2, hostile: true, $"siege {c}: (c)"))
            {
                WorldParty d = Camped(200f);
                sT.Settlement.SetFaction(sB2);
                Sieges.Step(d, Find.TickManager.TicksGame);
                SExpect(c, d.Besieging && d.siegeFactionId == sB2.loadID && d.siegeUntilTick == Find.TickManager.TicksGame + Sieges.WindowTicks(sT) && Battles() == battles, $"(c) the band did not begin a fresh siege against the new owner (camped {d.Besieging}, faction {d.siegeFactionId}, until {d.siegeUntilTick})");
            }
        }

        private static void SiegePeace()
        {
            const string c = "s9";
            WorldParty b = Camped(200f);
            int battles = Battles();
            Relation(hEnemy, sB, hostile: false);
            Sieges.Step(b, Find.TickManager.TicksGame);
            SExpect(c, b.phase == PartyPhase.Returning && !b.Besieging && b.strength == b.strengthPaid && Battles() == battles, "a camped band stormed or kept its siege after the peace");
        }

        private static void SiegeGone()
        {
            const string c = "s10";
            int battles = Battles();
            WorldParty b = Camped(200f);
            b.destinationId = -1;
            Sieges.Step(b, Find.TickManager.TicksGame);
            SExpect(c, b.phase == PartyPhase.Returning && b.strength == b.strengthPaid && !b.Besieging && Battles() == battles, "a band whose town was gone did not go home with its strength");
            // Something outside turned the band back: it goes home, it does not storm.
            WorldParty p = Camped(200f);
            p.TurnBack();
            Sieges.Step(p, Find.TickManager.TicksGame);
            SExpect(c, p.siegeUntilTick == -1 && p.siegeFactionId == -1 && p.siegeDrainTick == -1 && p.siegeEngagedTick == -1 && p.phase == PartyPhase.Returning && Battles() == battles, "the siege fields stayed set on a band that was turned back, or it fought");
            // The dev gizmo on a camped band makes it storm at its next step instead of moving it.
            WorldParty g = Camped(200f);
            PlanetTile camp = g.Tile;
            bool devMode = Prefs.DevMode;
            Prefs.DevMode = true;
            try
            {
                Command_Action arrive = g.GetGizmos().OfType<Command_Action>().FirstOrDefault(x => x.defaultLabel == "DEV: Arrive now");
                SExpect(c, arrive != null, "no dev gizmo on the band");
                arrive?.action();
            }
            finally
            {
                Prefs.DevMode = devMode;
            }
            SExpect(c, g.Besieging && g.siegeUntilTick == Find.TickManager.TicksGame && g.Tile == camp && Battles() == battles, $"the dev gizmo moved or stormed a camped band (camped {g.Besieging}, until {g.siegeUntilTick}, tile {g.Tile}, camp {camp})");
        }

        private sealed class ReliefSnap
        {
            public int goodwill, events, entries, deeds, letters, credits, battles, brokenStat, noCredit;
            public float score, fame;
        }

        private static ReliefSnap SnapRelief(WorldParty b)
        {
            Settlement town = sT.Settlement;
            return new ReliefSnap
            {
                goodwill = sB.PlayerGoodwill, events = Find.HistoryEventsManager.GetRecentCountWithinTicks(LWHistoryDefOf.LW_BrokeOurSiege, GenDate.TicksPerDay, sB),
                entries = Entries(LWChronicleDefOf.LW_ColonyBrokeSiege), deeds = hComp.deeds.Count,
                letters = LetterCount("LW_SiegeBroken_Label".Translate(town.Label.Named("TOWN")).Resolve()),
                credits = hComp.siegeCredits.Sum(x => x.count), battles = sWar?.battles ?? 0, brokenStat = Sieges.StatBroken, noCredit = Sieges.StatNoCredit,
                score = sWar?.ScoreFor(sB.loadID) ?? 0f, fame = sT.fame,
            };
        }

        private static bool Unchanged(ReliefSnap a, ReliefSnap b) =>
            a.goodwill == b.goodwill && a.events == b.events && a.entries == b.entries && a.deeds == b.deeds && a.letters == b.letters && a.credits == b.credits
            && a.battles == b.battles && Mathf.Approximately(a.score, b.score) && Mathf.Approximately(a.fame, b.fame);

        /// <summary>A camped band that the colony fought: its strength, what the group was made with, what left the map, what stood when it closed.</summary>
        private static WorldParty Fought(float strength)
        {
            WorldParty b = Camped(strength);
            b.strength = b.strengthPaid = strength;
            return b;
        }

        private static void SiegeOutcomes()
        {
            const string c = "s11";
            Pawn colonist = hMap.mapPawns.FreeColonistsSpawned.First();
            int expGw = sB.CalculateAdjustedGoodwillChange(Faction.OfPlayer, Tuning.T.siegeReliefGoodwill);
            // (a) Broken and credited.
            WorldParty a = Fought(300f);
            ReliefSnap s0 = SnapRelief(a);
            Sieges.EndRelief(a, ReliefCtx(a, 320f, 40f), 0f, new List<Pawn> { colonist }, routed: false);
            ReliefSnap s1 = SnapRelief(a);
            SExpect(c, Mathf.Abs(a.strength - 37.5f) <= 1e-3f && Mathf.Abs(a.strengthPaid - 37.5f) <= 1e-3f && a.phase == PartyPhase.Returning && !a.Besieging, $"(a) strength {a.strength}, paid {a.strengthPaid}, phase {a.phase}, camped {a.Besieging}; expected 37.5, 37.5, Returning, not camped");
            SExpect(c, s1.goodwill - s0.goodwill == expGw && s1.events == s0.events + 1, $"(a) goodwill rose by {s1.goodwill - s0.goodwill} (expected {expGw}), events {s1.events - s0.events} (expected 1)");
            SExpect(c, Mathf.Abs(s1.score - (s0.score + (300f - 37.5f + Tuning.T.siegeReliefScoreBonus))) <= 1e-3f && s1.battles == s0.battles + 1, $"(a) the war score rose by {s1.score - s0.score}, expected {300f - 37.5f + Tuning.T.siegeReliefScoreBonus}; battles {s1.battles - s0.battles}");
            SExpect(c, Mathf.Abs(s1.fame - Mathf.Min(1f, s0.fame + Tuning.T.siegeReliefFame)) <= 1e-4f, $"(a) the town's fame is {s1.fame}, expected {Mathf.Min(1f, s0.fame + Tuning.T.siegeReliefFame)}");
            SExpect(c, s1.entries == s0.entries + 1, $"(a) {s1.entries - s0.entries} 'colony broke a siege' entries, expected 1");
            ChronicleEntry e = hComp.chronicle.entries.LastOrDefault(x => x.def == LWChronicleDefOf.LW_ColonyBrokeSiege);
            if (e != null)
            {
                SExpect(c, e.involvesPlayer && e.factionA == Faction.OfPlayer.loadID && e.factionB == hEnemy.loadID && e.worldObjectId == sT.Settlement.ID && e.causeId == sWar.chronicleId, $"(a) the entry is wrong: player {e.involvesPlayer}, A {e.factionA}, B {e.factionB}, town {e.worldObjectId}, cause {e.causeId} (war {sWar.chronicleId})");
                var candidates = Traverse.Create(hComp.chronicle).Field<List<int>>("followCandidates").Value;
                SExpect(c, candidates != null && !candidates.Contains(e.id), "(a) the colony's own entry is a candidate for a follow letter");
            }
            SExpect(c, s1.deeds == s0.deeds + 1 && hComp.deeds.Last().pawn == colonist && hComp.deeds.Last().text.Contains(sT.Settlement.Label), "(a) the deed of the colonist was not written, or does not name the town");
            SExpect(c, s1.letters == s0.letters + 1, $"(a) {s1.letters - s0.letters} 'siege broken' letters, expected 1");
            SiegeCredit credit = hComp.siegeCredits.FirstOrDefault(x => x.warId == sWar.id);
            SExpect(c, hComp.siegeCredits.Count == 1 && credit != null && credit.count == 1, $"(a) the ledger has {hComp.siegeCredits.Count} entries, the war's with count {credit?.count}; expected one with count 1");
            // (b) The cap: two credited reliefs in a war, no third.
            SetGoodwill(sB, 50);
            WorldParty second = Fought(300f);
            Sieges.EndRelief(second, ReliefCtx(second, 320f, 40f), 0f, new List<Pawn> { colonist }, routed: false);
            SExpect(c, credit != null && credit.count == 2, $"(b) the second relief was not credited (count {credit?.count})");
            SetGoodwill(sB, 50);
            WorldParty third = Fought(300f);
            ReliefSnap before = SnapRelief(third);
            Sieges.EndRelief(third, ReliefCtx(third, 320f, 40f), 0f, new List<Pawn> { colonist }, routed: false);
            ReliefSnap after = SnapRelief(third);
            SExpect(c, Unchanged(before, after) && after.noCredit == before.noCredit + 1 && credit != null && credit.count == 2, $"(b) the third relief earned something (count {credit?.count}), or was not counted as refused");
            SExpect(c, (third.Destroyed || third.phase == PartyPhase.Returning) && !third.Besieging, "(b) the band of a relief that earned nothing did not go home");
            hComp.siegeCredits.Clear();
            // (c) Held: the siege goes on with the survivors, and the dead stay dead.
            SetGoodwill(sB, 50);
            WorldParty h = Fought(300f);
            h.siegeUntilTick = Find.TickManager.TicksGame + 100;
            h.siegeEngagedTick = Find.TickManager.TicksGame - 50;
            ReliefSnap hBefore = SnapRelief(h);
            int heldStat = Sieges.StatHeld, oldUntil = h.siegeUntilTick;
            Sieges.EndRelief(h, ReliefCtx(h, 320f, 0f), 300f, new List<Pawn> { colonist }, routed: false);
            int resume = Mathf.RoundToInt(Tuning.T.siegeResumeHours * GenDate.TicksPerHour);
            SExpect(c, Mathf.Abs(h.strength - 281.25f) <= 1e-3f && Mathf.Abs(h.strengthPaid - 281.25f) <= 1e-3f && h.Besieging && h.siegeEngagedTick == -1, $"(c) strength {h.strength}, paid {h.strengthPaid}, camped {h.Besieging}, engaged {h.siegeEngagedTick}; expected 281.25, 281.25, camped, -1");
            SExpect(c, h.siegeUntilTick == Math.Max(oldUntil, Find.TickManager.TicksGame + resume) && Sieges.StatHeld == heldStat + 1 && Unchanged(hBefore, SnapRelief(h)), $"(c) the storm is at {h.siegeUntilTick}, expected {Math.Max(oldUntil, Find.TickManager.TicksGame + resume)}; a held siege was credited or not counted");
            Relation(hEnemy, sB, hostile: false);
            Sieges.Step(h, Find.TickManager.TicksGame);
            SExpect(c, h.phase == PartyPhase.Returning && Mathf.Abs(h.strength - 281.25f) <= 1e-3f, $"(c) after the peace the band went home with {h.strength}, expected the 281.25 that were left");
            Relation(hEnemy, sB, hostile: true);
            // (d) The line.
            SExpect(c, !Sieges.Broken(100f, 60f, false) && Sieges.Broken(100f, 59.99f, false), "(d) the line at a strength of 100 is not 60");
            SExpect(c, !Sieges.Broken(40f, 30f, false) && Sieges.Broken(40f, 29.99f, false), "(d) the line at a strength of 40 is not the minimum of 30");
            SExpect(c, Sieges.Broken(100f, 90f, true) && !Sieges.Broken(100f, 90f, false), "(d) a rout does not break a band, or a band that is not routed is broken at 90 of 100");
            // (e) A town that is hostile to the colony earns nothing.
            SetGoodwill(sB, 50);
            Relation(sB, Faction.OfPlayer, hostile: true);
            WorldParty q = Fought(300f);
            ReliefSnap qBefore = SnapRelief(q);
            Sieges.EndRelief(q, ReliefCtx(q, 320f, 40f), 0f, new List<Pawn> { colonist }, routed: false);
            SExpect(c, Unchanged(qBefore, SnapRelief(q)) && Sieges.StatBroken == qBefore.brokenStat + 1 && (q.Destroyed || q.phase == PartyPhase.Returning) && !q.Besieging, "(e) breaking the camp before a hostile town earned something, or the band did not go home");
            PutRelation(sB, 50, FactionRelationKind.Neutral);
            // (f) An orphan: the band is gone.
            WorldParty gone = Fought(300f);
            IncidentContext orphan = ReliefCtx(gone, 320f, 40f);
            gone.Disband();
            ReliefSnap gBefore = SnapRelief(gone);
            Sieges.EndRelief(null, orphan, 0f, null, routed: false);
            Sieges.EndRelief(gone, orphan, 0f, null, routed: false);
            SExpect(c, Unchanged(gBefore, SnapRelief(gone)) && Sieges.StatBroken == gBefore.brokenStat && Sieges.StatNoCredit == gBefore.noCredit, "(f) a relief with no band changed something");
            // (g) Unmeasured: the siege goes on as it was.
            WorldParty u = Fought(300f);
            u.siegeEngagedTick = Find.TickManager.TicksGame - 10;
            ReliefSnap uBefore = SnapRelief(u);
            Sieges.EndRelief(u, ReliefCtx(u, 0f, 0f), 0f, new List<Pawn> { colonist }, routed: false);
            SExpect(c, u.Besieging && u.strength == 300f && u.siegeEngagedTick == -1 && Unchanged(uBefore, SnapRelief(u)), "(g) a relief whose group was not measured changed the band or credited the colony");
            // (j) The band left the camp while the fight was open (something outside turned it back): a held fight counts and says nothing.
            WorldParty left = Fought(300f);
            Sieges.ClearSiege(left);
            left.TurnBack();
            heldStat = Sieges.StatHeld;
            ReliefSnap lBefore = SnapRelief(left);
            Sieges.EndRelief(left, ReliefCtx(left, 320f, 0f), 300f, new List<Pawn> { colonist }, routed: false);
            SExpect(c, Sieges.StatHeld == heldStat && !left.Besieging && left.phase == PartyPhase.Returning && Unchanged(lBefore, SnapRelief(left)), $"(j) a held fight on a band that had left counted {Sieges.StatHeld - heldStat} holds, or put it back in camp (phase {left.phase})");
            // (h) A permanent enemy has no war record: the ledger is keyed by the pair.
            Faction pirate = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.def.permanentEnemy && !f.defeated && FactionState.IsSimulated(f)
                && hComp.StateFor(f)?.settlements.Any(s => s.Active && s.Settlement.Faction == f) == true && f.HostileTo(sB));
            if (pirate == null) Log.Message("[LivingWorld:test] siege: s11 (h) SKIP no permanent enemy with a town in this world");
            else
            {
                SetGoodwill(sB, 50);
                hComp.siegeCredits.Clear();
                var made = new List<WorldParty>();
                for (int i = 0; i < 3; i++)
                {
                    WorldParty p = BandOf(pirate, 300f, sT);
                    ArriveAt(p);
                    if (!p.Besieging)
                    {
                        problems.Add($"siege s11 (h): the band of {pirate.Name} did not camp");
                        break;
                    }
                    p.strength = p.strengthPaid = 300f;
                    made.Add(p);
                }
                if (made.Count == 3)
                {
                    int noCredit = Sieges.StatNoCredit, goodwill = sB.PlayerGoodwill;
                    for (int i = 0; i < 3; i++) Sieges.EndRelief(made[i], ReliefCtx(made[i], 320f, 40f), 0f, new List<Pawn> { colonist }, routed: false);
                    SiegeCredit key = hComp.siegeCredits.FirstOrDefault(x => x.warId < 0 && x.attackerId == pirate.loadID && x.defenderId == sB.loadID);
                    SExpect(c, key != null && key.count == Tuning.T.siegeCreditsPerWar && hComp.siegeCredits.Count == 1, $"(h) the pair's ledger entry reads {key?.count} ({hComp.siegeCredits.Count} entries), expected {Tuning.T.siegeCreditsPerWar}");
                    SExpect(c, Sieges.StatNoCredit == noCredit + 1, $"(h) {Sieges.StatNoCredit - noCredit} refused credits, expected 1");
                }
            }
            // (i) A rout breaks the band whatever is left of it.
            Relation(hEnemy, sB, hostile: true);
            SetGoodwill(sB, 50);
            WorldParty r = Fought(300f);
            int broken = Sieges.StatBroken;
            Sieges.EndRelief(r, ReliefCtx(r, 320f, 0f), 288f, new List<Pawn>(), routed: true);
            SExpect(c, (r.Destroyed || r.phase == PartyPhase.Returning) && !r.Besieging && Sieges.StatBroken == broken + 1 && Mathf.Abs(r.strength - 270f) <= 1e-3f, $"(i) a routed band: camped {r.Besieging}, broken counted {Sieges.StatBroken - broken}, strength {r.strength}; expected broken with 270");
        }

        private static void SiegeEngaged()
        {
            const string c = "s12";
            int food = LWDefOf.LW_Food.index;
            float d = Tuning.T.siegeFoodDrainPerDay;
            // (a) An open fight holds the siege; a fight with no lord lets go after the timeout.
            WorldParty a = Camped(200f);
            int e0 = a.siegeUntilTick - 100;
            a.siegeEngagedTick = e0;
            a.siegeDrainTick = e0;
            IncidentContext ctx = KeepCtx(ReliefCtx(a, 100f, 0f));
            int battles = Battles();
            Sieges.Step(a, a.siegeUntilTick + 1);
            SExpect(c, Battles() == battles && sT.stock[food] == 1000f && a.siegeEngagedTick == e0, "(a) a band stormed or drained the town while the colony fought it");
            hComp.contexts.Remove(ctx);
            Sieges.Step(a, e0 + Tuning.T.siegeEngagedTimeoutTicks - 1);
            SExpect(c, a.siegeEngagedTick == e0 && Battles() == battles, "(a) the band let go of a fight before the timeout");
            Sieges.Step(a, e0 + Tuning.T.siegeEngagedTimeoutTicks);
            SExpect(c, a.siegeEngagedTick == -1 && Battles() == battles + 1 && !a.Besieging, "(a) the band did not let go after the timeout and storm in the same step");
            // (b) The drain pauses during a fight, and is not charged afterwards.
            sT.population = 200f;
            sT.stock[food] = 1000f;
            WorldParty b = Camped(200f);
            int dr = b.siegeDrainTick;
            Sieges.Step(b, dr + 10000);
            float food1 = sT.stock[food];
            SExpect(c, ANear(food1, 1000f * Mathf.Pow(1f - d, 10000f / 60000f), 1e-4f) && b.siegeDrainTick == dr + 10000, $"(b) the food reads {food1:F2} (drain clock {b.siegeDrainTick - dr}), expected {1000f * Mathf.Pow(1f - d, 10000f / 60000f):F2} (10000)");
            b.siegeEngagedTick = dr + 10000;
            ctx = KeepCtx(ReliefCtx(b, 100f, 0f));
            Sieges.Step(b, dr + 40000);
            SExpect(c, sT.stock[food] == food1, "(b) the town was drained while the colony fought");
            hComp.contexts.Remove(ctx);
            Sieges.Step(b, dr + 50000);
            SExpect(c, b.siegeEngagedTick == -1 && b.siegeDrainTick == dr + 50000 && sT.stock[food] == food1, $"(b) after the fight the drain clock reads {b.siegeDrainTick - dr} (expected 50000) and the food {sT.stock[food]:F2} (expected {food1:F2}): the fight's time was charged");
            if (dr + 80000 < b.siegeUntilTick)
            {
                Sieges.Step(b, dr + 80000);
                SExpect(c, ANear(sT.stock[food], food1 * Mathf.Pow(1f - d, 0.5f), 1e-4f), $"(b) the food reads {sT.stock[food]:F2}, expected {food1 * Mathf.Pow(1f - d, 0.5f):F2} (half a day on)");
            }
            else Log.Message($"[LivingWorld:test] siege: s12 (b) last probe skipped, the window ({Sieges.WindowTicks(sT)}) is shorter than 80000");
            // The end of a relief moves the clock past the fight on the real clock.
            // (At the start of a run the game clock is young: the intervals shrink so no tick before the start is needed.)
            WorldParty r = Camped(200f);
            int now = Find.TickManager.TicksGame;
            int span = Math.Min(30000, now / 2);
            if (span < 3) Log.Message($"[LivingWorld:test] siege: s12 the game clock ({now}) is too young for the end-of-relief probe (skipped)");
            else
            {
                r.siegeEngagedTick = now - span;
                r.siegeDrainTick = now - span - span / 3;
                Sieges.EndRelief(r, ReliefCtx(r, 100f, 0f), 100f, new List<Pawn>(), routed: false);
                SExpect(c, r.siegeDrainTick == now - span / 3 && r.siegeEngagedTick == -1, $"(b) the end of a relief left the drain clock at {r.siegeDrainTick - now} (expected {-(span / 3)}) and engaged {r.siegeEngagedTick}");
            }
        }

        /// <summary>The setting is off while a camp waits on the town's map: that time is not food drain when sieges come back (the off setting must not postpone its penalty).</summary>
        private static void SiegeOffDrain()
        {
            const string c = "s19";
            float d = Tuning.T.siegeFoodDrainPerDay;
            int food = LWDefOf.LW_Food.index;
            Sieges.TestBusyTownId = sT.Settlement.ID;
            WorldParty b = Camped(200f);
            int t0 = b.siegeDrainTick, day = GenDate.TicksPerDay;
            LivingWorldMod.Stored.sieges = false;
            Sieges.Step(b, t0 + day / 2);
            Sieges.Step(b, t0 + day);
            SExpect(c, b.Besieging && sT.stock[food] == 1000f, $"with the setting off the camp drained the town ({sT.stock[food]:F2}) or left");
            LivingWorldMod.Stored.sieges = true;
            Sieges.Step(b, t0 + day);
            SExpect(c, b.Besieging && sT.stock[food] == 1000f, $"re-enabling the setting charged the disabled day: the food reads {sT.stock[food]:F2}, expected 1000");
            Sieges.Step(b, t0 + day + 30000);
            float expected = 1000f * Mathf.Pow(1f - d, 0.5f);
            SExpect(c, ANear(sT.stock[food], expected, 1e-4f), $"half an enabled day after the switch-on the food reads {sT.stock[food]:F2}, expected {expected:F2} (that half day only)");
        }

        /// <summary>An encounter draws its group again when a draw comes up empty: up to five draws, and nothing of the encounter happens before it has pawns.</summary>
        private static void SiegeDraws()
        {
            const string c = "s20";
            Log.Message(HugsProbe.Dump("s20 start"));
            Settlement town = sT.Settlement;
            WorldParty camp = Camped(200f);
            Caravan car = CaravanAt(camp.Tile);
            Interception.TestNoMap = true;
            string noBattle = "LW_Siege_NoBattle".Translate(town.Label).Resolve();
            bool NoBattleSent() => Traverse.Create(typeof(Messages)).Field<List<Message>>("liveMessages").Value.Any(m => m.text == noBattle);
            // A relief: two empty draws, then a group.
            int now = Find.TickManager.TicksGame, reliefs = Sieges.StatReliefs, encounters = Interception.StatEncounters;
            Interception.TestEmptyDraws = 2;
            bool started = Sieges.StartRelief(car, camp);
            SExpect(c, started && Interception.LastDraws == 3 && Interception.TestEmptyDraws == 0, $"(a) two empty draws: started {started} after {Interception.LastDraws} draws (expected true after 3)");
            SExpect(c, camp.siegeEngagedTick == now && Sieges.StatReliefs == reliefs + 1 && Interception.StatEncounters == encounters && camp.Besieging && !camp.Destroyed, $"(a) the relief left engaged {camp.siegeEngagedTick} (expected {now}), reliefs {Sieges.StatReliefs - reliefs} (expected 1), camped {camp.Besieging}");
            camp.siegeEngagedTick = -1;
            // Five empty draws: no group, no relief, the refusal is said.
            reliefs = Sieges.StatReliefs;
            Interception.TestEmptyDraws = 5;
            started = Sieges.StartRelief(car, camp);
            SExpect(c, !started && Interception.LastDraws == 5 && Interception.TestEmptyDraws == 0, $"(b) five empty draws: started {started} after {Interception.LastDraws} draws (expected false after 5)");
            SExpect(c, camp.siegeEngagedTick == -1 && Sieges.StatReliefs == reliefs && camp.Besieging && NoBattleSent(), $"(b) the failed relief left engaged {camp.siegeEngagedTick}, reliefs {Sieges.StatReliefs - reliefs} (expected 0), or did not say '{noBattle}'");
            // An interception: two empty draws, then the band is disbanded once; five, and it is left alone.
            WorldParty p = Band(150f, sT);
            p.deferredParms = null;
            Interception.TestEmptyDraws = 5;
            encounters = Interception.StatEncounters;
            bool met = Interception.Encounter(p, car);
            SExpect(c, !met && !p.Destroyed && Interception.StatEncounters == encounters && Interception.LastDraws == 5, $"(c) five empty draws: met {met}, band gone {p.Destroyed}, encounters {Interception.StatEncounters - encounters} (expected false, kept, 0)");
            Interception.TestEmptyDraws = 2;
            met = Interception.Encounter(p, car);
            SExpect(c, met && p.Destroyed && Interception.StatEncounters == encounters + 1 && Interception.LastDraws == 3, $"(d) two empty draws: met {met}, band gone {p.Destroyed}, encounters {Interception.StatEncounters - encounters} after {Interception.LastDraws} draws (expected true, gone, 1, 3)");
            // The map cannot be made: every drawn fighter is let go, and the faction's leader among them is kept.
            Interception.TestNoMap = false;
            Faction f = camp.Faction;
            Pawn ruler = f.leader, drawn = null;
            List<Pawn> group = null;
            try
            {
                Interception.TestBeforeMap = enemies =>
                {
                    group = enemies.ToList();
                    drawn = enemies.First(x => x.RaceProps.Humanlike);
                    f.leader = drawn; // as when vanilla draws the leader for the band's chief
                    throw new InvalidOperationException("test: no encounter map");
                };
                Interception.Encounter(camp, car, relieved: town);
                int stray = group?.Count(x => !x.Spawned && !x.Discarded && !Find.WorldPawns.Contains(x)) ?? -1;
                SExpect(c, stray == 0, $"(e) the map failed: {stray} of {group?.Count ?? 0} drawn fighters are in no list (expected 0)");
                SExpect(c, drawn != null && !drawn.Destroyed && Find.WorldPawns.Contains(drawn), "(e) the map failed: the drawn leader is not in the world");
            }
            finally
            {
                Interception.TestBeforeMap = null;
                f.leader = ruler;
                camp.siegeEngagedTick = -1;
                if (group != null)
                    foreach (Pawn x in group)
                        if (Find.WorldPawns.Contains(x) && x != ruler) Find.WorldPawns.RemoveAndDiscardPawnViaGC(x);
            }
        }

        private static void SiegeGizmos()
        {
            const string c = "s13";
            Log.Message(HugsProbe.Dump("s13 start"));
            Settlement town = sT.Settlement;
            WorldParty a = Camped(200f);
            PlanetTile camp = a.Tile;
            string label = "LW_Siege_Gizmo".Translate(town.Label).Resolve();
            Caravan atCamp = CaravanAt(camp);
            SExpect(c, atCamp.GetComponent<CompSiegeRelief>() != null, "a caravan has no relief comp");
            List<Gizmo> gizmos = Reliefs(atCamp);
            SExpect(c, gizmos.Count == 1 && !gizmos[0].Disabled && gizmos[0] is Command_Action ca && ca.Label == label && !ca.groupable, $"at the camp: {gizmos.Count} commands" + (gizmos.Count == 1 ? $", disabled {gizmos[0].Disabled} ({gizmos[0].disabledReason}), label '{(gizmos[0] as Command)?.Label}' (expected '{label}')" : ""));
            // Next to the town, not on the camp.
            PlanetTile free = TileNeighbours(town.Tile).FirstOrDefault(t => t != camp && SiegeIsFieldTile(t));
            if (free.Valid)
            {
                List<Gizmo> beside = Reliefs(CaravanAt(free));
                SExpect(c, beside.Count == 1 && !beside[0].Disabled, $"next to the town: {beside.Count} commands" + (beside.Count == 1 ? $", disabled with '{beside[0].disabledReason}'" : ""));
            }
            else Log.Message("[LivingWorld:test] siege: s13 no free neighbour of the town to stand on (skipped)");
            // Inside the town's tile: shown, and disabled with the reason.
            List<Gizmo> inside = Reliefs(CaravanAt(town.Tile));
            SExpect(c, inside.Count == 1 && inside[0].Disabled && inside[0].disabledReason == "LW_Siege_InsideWalls".Translate(Sieges.CampPlace(a)).Resolve(), $"inside the town: {inside.Count} commands" + (inside.Count == 1 ? $", reason '{inside[0].disabledReason}'" : ""));
            // Two tiles from the camp and the town: none.
            PlanetLayer layer = town.Tile.Layer;
            PlanetTile far = PlanetTile.Invalid;
            foreach (PlanetTile n in TileNeighbours(town.Tile))
                foreach (PlanetTile m in TileNeighbours(n))
                    if (!far.Valid && m != town.Tile && !layer.IsNeighborOrSame(m, camp) && !layer.IsNeighborOrSame(m, town.Tile)) far = m;
            if (far.Valid) SExpect(c, Reliefs(CaravanAt(far)).Count == 0, "a caravan two tiles from the camp and the town was offered the attack");
            else Log.Message("[LivingWorld:test] siege: s13 no tile two edges from the town (skipped)");
            // Engaged.
            a.siegeEngagedTick = Find.TickManager.TicksGame;
            gizmos = Reliefs(atCamp);
            SExpect(c, gizmos.Count == 1 && gizmos[0].Disabled && gizmos[0].disabledReason == "LW_Siege_Engaged".Translate().Resolve(), "a camp that is being fought is not shown disabled as engaged");
            a.siegeEngagedTick = -1;
            // Two camps before the town: one command each, never grouped.
            WorldParty a2 = Camped(120f);
            gizmos = Reliefs(atCamp);
            if (a2.Tile != camp) Log.Message($"[LivingWorld:test] siege: s13 the second camp is on {a2.Tile}, not {camp}");
            SExpect(c, gizmos.Count == 2 && gizmos.All(g => g is Command_Action x && !x.groupable), $"two camps: {gizmos.Count} commands, all ungroupable: {gizmos.All(g => g is Command_Action x && !x.groupable)}");
            if (gizmos.Count == 2)
            {
                var cmd1 = (Command)gizmos[0];
                var cmd2 = (Command)gizmos[1];
                SExpect(c, cmd1.Label == "LW_Siege_GizmoOf".Translate(town.Label, hEnemy.Name, BandSize.Word(200f)).Resolve() && cmd2.Label == "LW_Siege_GizmoOf".Translate(town.Label, hEnemy.Name, BandSize.Word(120f)).Resolve(), $"the labels of two camps are '{cmd1.Label}' and '{cmd2.Label}'");
                SExpect(c, !cmd1.GroupsWith(cmd2) && !cmd2.GroupsWith(cmd1), "two relief commands group together");
            }
            // The relief guard: one queued encounter blocks the next.
            Sieges.TestEventPending = true;
            gizmos = Reliefs(atCamp);
            string busy = "LW_Siege_Busy".Translate().Resolve();
            SExpect(c, gizmos.Count == 2 && gizmos.All(g => g.Disabled && g.disabledReason == busy), "with an encounter queued the commands are not disabled as busy");
            int engagedBefore = a.siegeEngagedTick, reliefs = Sieges.StatReliefs, encounters = Interception.StatEncounters;
            bool started = Sieges.StartRelief(atCamp, a);
            SExpect(c, !started && a.siegeEngagedTick == engagedBefore && Sieges.StatReliefs == reliefs && Interception.StatEncounters == encounters, "an attack started while another encounter was queued");
            Sieges.TestEventPending = false;
            // A band that is not an enemy of the colony: no command for it.
            Relation(sB2, hEnemy, hostile: true);
            WorldParty friendly = BandOf(sB2, 150f, sFrom);
            ArriveAt(friendly);
            if (friendly.Besieging)
            {
                SExpect(c, !friendly.Faction.HostileTo(Faction.OfPlayer), $"{sB2.Name} is hostile to the colony");
                SExpect(c, Reliefs(CaravanAt(friendly.Tile)).Count == 0, "a camp of a faction at peace with the colony was offered for attack");
            }
            else Log.Message($"[LivingWorld:test] siege: s13 the band of {sB2.Name} did not camp before {sFrom.Settlement.Label} (tier {sFrom.Tier.order}): no friendly camp to check");
            // Off.
            LivingWorldMod.Stored.sieges = false;
            SExpect(c, Reliefs(atCamp).Count == 0, "the attack was offered with the setting off");
            LivingWorldMod.Stored.sieges = true;
            // The credit used up: the description says so.
            hComp.siegeCredits.Add(new SiegeCredit { warId = sWar.id, attackerId = hEnemy.loadID, defenderId = sB.loadID, count = Tuning.T.siegeCreditsPerWar, lastTick = Find.TickManager.TicksGame });
            gizmos = Reliefs(atCamp);
            string noCredit = "LW_Siege_GizmoNoCredit".Translate(sB.Name.Named("DEFENDER")).Resolve();
            SExpect(c, gizmos.Count >= 1 && gizmos.All(g => ((Command)g).defaultDesc.Contains(noCredit)), "the description does not say that the credit is used up");
            hComp.siegeCredits.Clear();
            gizmos = Reliefs(atCamp);
            SExpect(c, gizmos.Count >= 1 && gizmos.All(g => !((Command)g).defaultDesc.Contains(noCredit)), "the description says the credit is used up when it is not");
            // The thanks are promised only where they are given.
            string thanks = "LW_Siege_GizmoCredit".Translate(sB.Name.Named("DEFENDER")).Resolve();
            bool Promised() => Reliefs(atCamp).Any(g => ((Command)g).defaultDesc.Contains("will thank the colony"));
            SExpect(c, gizmos.All(g => ((Command)g).defaultDesc.Contains(thanks)), "the description does not promise the thanks");
            SExpect(c, gizmos.All(g => ((Command)g).defaultDesc.Contains("Cut their fighting strength below")), "the description counts heads where the strength decides");
            hComp.siegeCredits.Add(new SiegeCredit { warId = sWar.id, attackerId = hEnemy.loadID, defenderId = sB.loadID, count = Tuning.T.siegeCreditsPerWar, lastTick = Find.TickManager.TicksGame });
            SExpect(c, !Promised(), "thanks are promised with the credit used up");
            hComp.siegeCredits.Clear();
            FactionRelation relation = sB.RelationWith(Faction.OfPlayer);
            FactionRelationKind stood = relation.kind;
            try
            {
                relation.kind = FactionRelationKind.Hostile;
                SExpect(c, Reliefs(atCamp).Count >= 1 && !Promised(), "thanks are promised for the town of an enemy");
            }
            finally { relation.kind = stood; }
        }

        private static void SiegePrune()
        {
            const string c = "s14";
            int now = Find.TickManager.TicksGame;
            var ended = new War { id = hComp.NextId(), factionA = hEnemy.loadID, factionB = sB2.loadID, ended = true };
            hComp.wars.Add(ended);
            try
            {
                var active = new SiegeCredit { warId = sWar.id, attackerId = hEnemy.loadID, defenderId = sB.loadID, count = 1, lastTick = now };
                var dead = new SiegeCredit { warId = ended.id, attackerId = hEnemy.loadID, defenderId = sB2.loadID, count = 1, lastTick = now };
                int window = Tuning.T.siegeCreditWindowDays * GenDate.TicksPerDay;
                var old = new SiegeCredit { warId = -1, attackerId = hEnemy.loadID, defenderId = sB.loadID, count = 1, lastTick = now - window - GenDate.TicksPerDay };
                var recent = new SiegeCredit { warId = -1, attackerId = sB2.loadID, defenderId = sB.loadID, count = 1, lastTick = now - 10 * GenDate.TicksPerDay };
                hComp.siegeCredits.AddRange(new[] { active, dead, old, recent });
                Sieges.PruneCredits(hComp, now);
                SExpect(c, hComp.siegeCredits.Count == 2 && hComp.siegeCredits.Contains(active) && hComp.siegeCredits.Contains(recent), $"the ledger kept {hComp.siegeCredits.Count} entries (active war {hComp.siegeCredits.Contains(active)}, ended war {hComp.siegeCredits.Contains(dead)}, old pair {hComp.siegeCredits.Contains(old)}, recent pair {hComp.siegeCredits.Contains(recent)}); expected the active war's and the recent pair's");
            }
            finally
            {
                hComp.wars.Remove(ended);
            }
        }

        private static void SiegeBudget()
        {
            const string c = "s15";
            LivingWorldSettings st = LivingWorldMod.Stored;
            // No room for a party: the battle is fought at once, as before.
            foreach ((string what, Action set) in new (string, Action)[] { ("maxParties 0", () => st.maxParties = 0), ("world parties off", () => st.worldParties = false) })
            {
                st.maxParties = 120;
                st.worldParties = true;
                set();
                int battles = Battles(), instant = Military.StatLiveInstant, alerts = Sieges.StatAlerts, camped = WorldParty.All.Count(p => p.Besieging);
                BandLaunch l = Launch(200f, sT);
                SExpect(c, l.instant && l.party == null && Battles() == battles + 1 && Military.StatLiveInstant == instant + 1 && Sieges.StatAlerts == alerts && WorldParty.All.Count(p => p.Besieging) == camped, $"{what}: instant {l.instant}, battles {Battles() - battles}, counted {Military.StatLiveInstant - instant}, alerts {Sieges.StatAlerts - alerts}");
            }
            st.worldParties = true;
            st.maxParties = WorldParty.All.Count + PartyBudget.ReservedForPlayer + 1;
            var kind = LWPartyDefOf.LW_WarBand;
            var partyDef = LWPartyDefOf.LW_Party;
            try
            {
                foreach (bool missingKind in new[] { true, false })
                {
                    LWPartyDefOf.LW_WarBand = missingKind ? null : kind;
                    LWPartyDefOf.LW_Party = missingKind ? partyDef : null;
                    int before = Battles(), count = WorldParty.All.Count;
                    BandLaunch result = Launch(200f, sT);
                    SExpect(c, result.instant && result.party == null && Battles() == before + 1 && WorldParty.All.Count == count
                        && Mathf.Abs(sFrom.garrison - (4800f + result.result.attackerSurvivors)) < 0.01f,
                        "missing party def lost the garrison or skipped the instant battle");
                }
            }
            finally
            {
                LWPartyDefOf.LW_WarBand = kind;
                LWPartyDefOf.LW_Party = partyDef;
            }
            // The boundary: the last party that fits, and one more.
            st.worldParties = true;
            st.maxParties = WorldParty.All.Count + PartyBudget.ReservedForPlayer;
            int inst = Military.StatLiveInstant, parties = Military.StatLiveParties;
            BandLaunch full = Launch(200f, sT);
            SExpect(c, full.instant && Military.StatLiveInstant == inst + 1, "at the boundary the battle was not fought at once");
            st.maxParties = WorldParty.All.Count + PartyBudget.ReservedForPlayer + 1;
            BandLaunch fits = Launch(200f, sT);
            if (fits.party != null) sBands.Add(fits.party);
            SExpect(c, !fits.instant && fits.party != null && Military.StatLiveParties == parties + 1, "one party more than the boundary did not fit");
        }

        private static bool SiegeCalls(System.Reflection.MethodBase caller, Type type, string name)
        {
            if (caller == null) return false;
            foreach (KeyValuePair<System.Reflection.Emit.OpCode, object> instruction in HarmonyLib.PatchProcessor.ReadMethodBody(caller))
                if (instruction.Value is System.Reflection.MethodBase called && called.DeclaringType == type && called.Name == name) return true;
            return false;
        }

        private static void SiegeHooks()
        {
            const string c = "s16";
            void Hook(string what, System.Reflection.MethodBase caller, Type type, string name) =>
                SExpect(c, SiegeCalls(caller, type, name), $"{what} does not call {type.Name}.{name}");
            System.Reflection.MethodBase arrive = AccessTools.Method(typeof(PartyWorker_WarBand), nameof(PartyWorker_WarBand.ArrivedAtDestination));
            Hook("PartyWorker_WarBand.ArrivedAtDestination", arrive, typeof(Sieges), nameof(Sieges.TryBegin));
            Hook("PartyWorker_WarBand.ArrivedAtDestination", arrive, typeof(WorldParty), "get_Besieging");
            Hook("Military.LaunchBand", AccessTools.Method(typeof(Military), nameof(Military.LaunchBand)), typeof(Sieges), nameof(Sieges.Notify_Marching));
            Hook("WorldParty.TickBody", AccessTools.Method(typeof(WorldParty), "TickBody"), typeof(Sieges), nameof(Sieges.Step));
            // Relief belongs to the camped band even without a linked home. Exercise the whole removal path.
            WorldParty band = Fought(300f);
            band.siegeEngagedTick = Find.TickManager.TicksGame;
            IncidentContext ctx = KeepCtx(ReliefCtx(band, 400f, 300f));
            var lord = new Lord { loadID = ctx.lordId, faction = band.Faction, lordManager = hMap.lordManager };
            int held = Sieges.StatHeld;
            Bridge.Notify_LordRemoved(lord);
            SExpect(c, Bridge.ContextOf(lord) == null && band.Besieging && band.siegeEngagedTick == -1
                && band.strength == 225f && band.strengthPaid == 225f && Sieges.StatHeld == held + 1,
                $"removing the relief lord left engaged={band.siegeEngagedTick}, strength={band.strength}, paid={band.strengthPaid}, held={Sieges.StatHeld - held}");
            Hook("Tributaries.Marching", AccessTools.Method(typeof(Tributaries), "Marching"), typeof(Sieges), nameof(Sieges.WindowTicks));
            Hook("LivingWorldMod.PrepareForRemoval", AccessTools.Method(typeof(LivingWorldMod), nameof(LivingWorldMod.PrepareForRemoval)), typeof(Sieges), nameof(Sieges.Notify_PreparedForRemoval));
            Hook("Interception.MakeEncounterLord", AccessTools.Method(typeof(Interception), nameof(Interception.MakeEncounterLord)), typeof(Bridge), nameof(Bridge.ContextOf));
            // The encounter's long-event lambda is a method of a closure class: it must make its lord through the helper.
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
            bool lambda = false;
            foreach (Type nested in typeof(Interception).GetNestedTypes(System.Reflection.BindingFlags.NonPublic))
                foreach (System.Reflection.MethodInfo m in nested.GetMethods(all))
                    if (SiegeCalls(m, typeof(Interception), nameof(Interception.MakeEncounterLord))) lambda = true;
            SExpect(c, lambda, "no method of Interception's closure classes calls Interception.MakeEncounterLord");
        }

        private static void SiegePrepare()
        {
            const string c = "s17";
            var off = (LivingWorldSettings)AccessTools.Field(typeof(LivingWorldMod), "Off").GetValue(null);
            SExpect(c, off != null && !off.sieges, "the all-off settings of a prepared save have the siege setting on");
            Settlement town = sT.Settlement;
            WorldParty b = Band(200f, sT);
            SExpect(c, Sieges.LastAlertText != null, "the case made no alert to clear");
            Caravan car = CaravanAt(Sieges.CampTile(town, PlanetTile.Invalid));
            bool prepared = hComp.preparedForRemoval;
            hComp.preparedForRemoval = true;
            try
            {
                SExpect(c, !LivingWorldMod.Settings.sieges, "a prepared save runs with the siege setting on");
                SExpect(c, Sieges.AlertReason(town, hEnemy) == null && Reliefs(car).Count == 0, "a prepared save announced a march or offered an attack");
                int battles = Battles();
                bool done = ArriveAt(b);
                SExpect(c, Battles() == battles + 1 && !b.Besieging, "in a prepared save a band camped instead of fighting at once");
            }
            finally
            {
                hComp.preparedForRemoval = prepared;
            }
            Sieges.Notify_PreparedForRemoval(hComp);
            SExpect(c, Sieges.LastAlertText == null, "preparing the save did not clear the last alert");
            int alerts = Sieges.StatAlerts;
            Band(200f, sT);
            SExpect(c, Sieges.StatAlerts == alerts + 1, "preparing the save did not reset the alert limits");
        }

        // ---- The save ------------------------------------------------------------------------------------------------

        private sealed class SiegeSave
        {
            public int tId, eId, bId, fromId, warId;
            public readonly Dictionary<int, (PlanetTile tile, int until, int faction, int drain, int engaged, float strength, float paid, PartyPhase phase)> parties =
                new Dictionary<int, (PlanetTile, int, int, int, int, float, float, PartyPhase)>();
            public readonly Dictionary<int, (int party, int defended, float gen, float exited, int lord)> contexts = new Dictionary<int, (int, int, float, float, int)>();
            public readonly List<(int war, int attacker, int defender, int count, int last)> ledger = new List<(int, int, int, int, int)>();
            public int k0 = -1, k1 = -1, k2 = -1, control = -1;
        }

        private static SiegeSave sSave;
        private static int sK0 = -1, sK1 = -1, sK2 = -1;

        /// <summary>Two camps and a band still marching, left for the halfway save (the case is not counted: s18 is).</summary>
        private static void SiegeKeep()
        {
            WorldParty k1 = Camped(200f), k2 = Camped(200f);
            WorldParty k0 = Band(150f, sT);
            int ahead = Find.TickManager.TicksGame + 10 * GenDate.TicksPerDay;
            k1.siegeUntilTick = ahead;
            k2.siegeUntilTick = ahead;
            (sK0, sK1, sK2) = (k0.ID, k1.ID, k2.ID);
            sBands.Remove(k0);
            sBands.Remove(k1);
            sBands.Remove(k2);
        }

        /// <summary>Right before the halfway save: distinct non-default values on two camps, an open fight with its context, a control context at the defaults, and a ledger.</summary>
        private static void SiegeBeforeSave()
        {
            sSave = null;
            if (!siegeReady) return;
            try
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                int now = Find.TickManager.TicksGame;
                // Days have passed since the case: put back what it relies on.
                if (sT.Settlement.Faction != sB) sT.Settlement.SetFaction(sB);
                PutRelation(sB, 50, FactionRelationKind.Neutral);
                Relation(hEnemy, sB, hostile: true);
                War war = SiegeWar(comp);
                WorldParty k1 = Kept(sK1), k2 = Kept(sK2);
                if (k1 == null || k2 == null)
                {
                    problems.Add($"siege save: a kept camp is gone before the save (K1 {k1 != null}, K2 {k2 != null})");
                    return;
                }
                // K1: a camp with every field set.
                k1.siegeUntilTick = now + 700000;
                k1.siegeFactionId = sB.loadID;
                k1.siegeDrainTick = now - 1234;
                k1.siegeEngagedTick = -1;
                k1.strength = 321.5f;
                k1.strengthPaid = 400f;
                // K2: a camp whose fight is open, with its context.
                k2.siegeEngagedTick = now - 10;
                k2.siegeUntilTick = now + 650000;
                comp.contexts.Add(new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, partyId = k2.ID, defendedTownId = sT.Settlement.ID, generatedPower = 210.5f, exitedPower = 33.25f, lordId = -7, createdTicks = now });
                // A context at the defaults: the keys are absent in the file.
                var control = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, partyId = -1, lordId = -8, createdTicks = now };
                comp.contexts.Add(control);
                comp.siegeCredits.Clear();
                comp.siegeCredits.Add(new SiegeCredit { warId = war.id, attackerId = hEnemy.loadID, defenderId = sB.loadID, count = 1, lastTick = now });
                comp.siegeCredits.Add(new SiegeCredit { warId = -1, attackerId = hEnemy.loadID, defenderId = sB.loadID, count = 2, lastTick = now - 5000 });
                var save = new SiegeSave { tId = sT.Settlement.ID, eId = hEnemy.loadID, bId = sB.loadID, fromId = sFrom.Settlement.ID, warId = war.id, k0 = sK0, k1 = k1.ID, k2 = k2.ID, control = control.id };
                foreach (WorldParty p in WorldParty.All)
                    save.parties[p.ID] = (p.Tile, p.siegeUntilTick, p.siegeFactionId, p.siegeDrainTick, p.siegeEngagedTick, p.strength, p.strengthPaid, p.phase);
                foreach (IncidentContext x in comp.contexts) save.contexts[x.id] = (x.partyId, x.defendedTownId, x.generatedPower, x.exitedPower, x.lordId);
                foreach (SiegeCredit x in comp.siegeCredits) save.ledger.Add((x.warId, x.attackerId, x.defenderId, x.count, x.lastTick));
                sSave = save;
                Log.Message($"[LivingWorld:test] siege: kept {save.parties.Count} parties, {save.contexts.Count} contexts and {save.ledger.Count} ledger entries for the save");
            }
            catch (Exception e)
            {
                problems.Add($"siege save: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
        }

        /// <summary>A band kept for the save that is still camped; one that was called off meanwhile (a peace, a changed owner) is made again.</summary>
        private static WorldParty Kept(int id)
        {
            WorldParty p = PartyById(id);
            // v0.4 s13 round3 (temporary diagnosis): force the replacement branch even for a camped band, so the HugsLib
            // staging path (fresh band via Launch, which stages the FROM town's garrison) is reproducible without the rare world drift.
            if (p != null && p.Besieging && System.Environment.GetEnvironmentVariable("LIVINGWORLD_DIP3_FORCE_REPLACE") != "1") return p;
            Log.Message($"[LivingWorld:test] siege: kept band {id} is no longer camped ({(p == null ? "gone" : p.phase.ToString())}): a fresh one stands in");
            p?.Disband();
            WorldParty fresh = Camped(200f);
            sBands.Remove(fresh);
            return fresh;
        }

        /// <summary>After the reload, before any tick: every party, context and ledger entry is as it was saved, and the cap holds across the save.</summary>
        private static void SiegeAfterReload()
        {
            if (sSave == null) return;
            const string c = "s18";
            int before = problems.Count;
            bool done = false;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            LivingWorldSettings st = LivingWorldMod.Stored;
            (bool sieges, bool parties, int max) set = (st.sieges, st.worldParties, st.maxParties);
            float population = float.NaN;
            (Faction f, int goodwill, FactionRelationKind kind) eWas = (null, 0, FactionRelationKind.Neutral);
            (int lastEntry, int deeds, HashSet<Letter> letters) worldWas = SnapSiegeWorld(comp);
            SiegeRewards rewardsWas = null; // taken once B and T are the reloaded objects, before the first credit
            War warBack = null;
            (float score, int battles) warWas = (0f, 0);
            try
            {
                SiegeSave s = sSave;
                hComp = comp;
                hMap = Neighbourhood.Home;
                hEnemy = comp.FactionById(s.eId);
                sB = comp.FactionById(s.bId);
                sT = LifeOf((Settlement)LivingWorldComponent.WorldObjectById(s.tId));
                sFrom = LifeOf((Settlement)LivingWorldComponent.WorldObjectById(s.fromId));
                War war = comp.wars.FirstOrDefault(w => w.id == s.warId);
                if (war != null) (warBack, warWas) = (war, (war.score, war.battles));
                if (hEnemy == null || sB == null || sT == null || sFrom == null || war == null)
                {
                    problems.Add($"siege {c}: something kept is gone after the reload (E {hEnemy != null}, B {sB != null}, T {sT != null}, FROM {sFrom != null}, war {war != null})");
                    return;
                }
                rewardsWas = SnapSiegeRewards(sB, sT);
                foreach (KeyValuePair<int, (PlanetTile tile, int until, int faction, int drain, int engaged, float strength, float paid, PartyPhase phase)> kv in s.parties)
                {
                    WorldParty p = PartyById(kv.Key);
                    if (p == null)
                    {
                        problems.Add($"siege {c}: party {kv.Key} is gone after the reload");
                        continue;
                    }
                    var v = kv.Value;
                    SExpect(c, p.Tile == v.tile && p.siegeUntilTick == v.until && p.siegeFactionId == v.faction && p.siegeDrainTick == v.drain && p.siegeEngagedTick == v.engaged
                        && Mathf.Abs(p.strength - v.strength) <= 0.001f && Mathf.Abs(p.strengthPaid - v.paid) <= 0.001f && p.phase == v.phase,
                        $"party {p.ID} reads tile {p.Tile} until {p.siegeUntilTick} faction {p.siegeFactionId} drain {p.siegeDrainTick} engaged {p.siegeEngagedTick} strength {p.strength} paid {p.strengthPaid} {p.phase} after the reload, was tile {v.tile} until {v.until} faction {v.faction} drain {v.drain} engaged {v.engaged} strength {v.strength} paid {v.paid} {v.phase}");
                }
                WorldParty k1 = PartyById(s.k1), k2 = PartyById(s.k2);
                SExpect(c, k1 != null && k2 != null && k1.Besieging && k2.Besieging && k1.siegeUntilTick == s.parties[s.k1].until && k1.siegeDrainTick == s.parties[s.k1].drain, "a kept camp is not camped as it was saved");
                foreach (KeyValuePair<int, (int party, int defended, float gen, float exited, int lord)> kv in s.contexts)
                {
                    IncidentContext x = comp.contexts.FirstOrDefault(y => y.id == kv.Key);
                    if (x == null)
                    {
                        problems.Add($"siege {c}: context {kv.Key} is gone after the reload");
                        continue;
                    }
                    var v = kv.Value;
                    SExpect(c, x.partyId == v.party && x.defendedTownId == v.defended && Mathf.Abs(x.generatedPower - v.gen) <= 0.001f && Mathf.Abs(x.exitedPower - v.exited) <= 0.001f && x.lordId == v.lord,
                        $"context {x.id} reads party {x.partyId} town {x.defendedTownId} generated {x.generatedPower} exited {x.exitedPower} lord {x.lordId} after the reload, was party {v.party} town {v.defended} generated {v.gen} exited {v.exited} lord {v.lord}");
                }
                IncidentContext control = comp.contexts.FirstOrDefault(y => y.id == s.control);
                SExpect(c, control != null && control.defendedTownId == -1 && control.generatedPower == 0f, "a context with no siege data does not read -1 and 0 after the reload");
                SExpect(c, comp.siegeCredits.Count == s.ledger.Count && s.ledger.All(e => comp.siegeCredits.Any(x => x.warId == e.war && x.attackerId == e.attacker && x.defenderId == e.defender && x.count == e.count && x.lastTick == e.last)),
                    $"the ledger has {comp.siegeCredits.Count} entries after the reload, saved {s.ledger.Count}, or one of them changed");
                // A fight that is open stays open: nothing drains, nothing storms.
                if (k2 != null)
                {
                    float food = sT.stock[LWDefOf.LW_Food.index];
                    int drain = k2.siegeDrainTick;
                    Sieges.Step(k2, Find.TickManager.TicksGame);
                    SExpect(c, k2.siegeEngagedTick >= 0 && k2.Besieging && k2.siegeDrainTick == drain && sT.stock[LWDefOf.LW_Food.index] == food, "the open fight did not hold the siege after the reload");
                }
                // Sieges switched off after the reload while the camp waits on a busy town: the switched-off time is not drain.
                if (k1 != null)
                {
                    int kept = k1.siegeDrainTick, t0 = Find.TickManager.TicksGame + 2 * GenDate.TicksPerDay;
                    int food = LWDefOf.LW_Food.index;
                    float stock = sT.stock[food];
                    Sieges.TestBusyTownId = sT.Settlement.ID;
                    try
                    {
                        st.sieges = false;
                        Sieges.Step(k1, t0);
                        SExpect(c, k1.Besieging && sT.stock[food] == stock && k1.siegeDrainTick == t0, $"a camp kept across the save drained ({sT.stock[food]:F2} of {stock:F2}) or kept its old clock ({k1.siegeDrainTick - t0}) with sieges off");
                        st.sieges = true;
                        Sieges.Step(k1, t0);
                        SExpect(c, sT.stock[food] == stock, $"switching sieges on after the reload charged the switched-off time ({sT.stock[food]:F2} of {stock:F2})");
                    }
                    finally
                    {
                        Sieges.TestBusyTownId = -1;
                        sT.stock[food] = stock;
                        k1.siegeDrainTick = kept;
                    }
                }
                // The cap holds across the save: the war's entry reads 1 before, credited once more, and the next relief earns nothing.
                st.worldParties = true;
                st.maxParties = 120;
                st.sieges = true;
                Battle.TestNoFall = true;
                population = sT.population;
                sT.population = 100f;
                sWar = war;
                // E is hostile to the colony for the cap test (credit needs it); the walking envoy's peace stands again afterwards.
                FactionRelation rel = hEnemy.RelationWith(Faction.OfPlayer);
                eWas = (hEnemy, rel.baseGoodwill, rel.kind);
                Relation(hEnemy, Faction.OfPlayer, hostile: true);
                if (!war.Active || !hEnemy.HostileTo(Faction.OfPlayer) || sB.HostileTo(Faction.OfPlayer) || !hEnemy.HostileTo(sB)) problems.Add($"siege {c}: the relations or the war were not as saved (war active {war.Active}), the persisted cap cannot be shown");
                else if (k1 != null)
                {
                    SiegeCredit entry = comp.siegeCredits.FirstOrDefault(x => x.warId == war.id);
                    int noCredit = Sieges.StatNoCredit;
                    Sieges.EndRelief(k1, ReliefCtx(k1, 400f, 0f), 0f, new List<Pawn>(), routed: false);
                    SExpect(c, entry != null && entry.count == 2 && Sieges.StatNoCredit == noCredit, $"a relief after the reload was not credited: the war's entry reads {entry?.count}, expected 2");
                    // A day of NPC warfare ran between the save and this reload, so the target and the sender are staged back before the third relief needs a band.
                    WorldParty k3 = StagedCamped(200f, $"siege {c}: (third relief)");
                    if (k3 != null)
                    {
                        Sieges.EndRelief(k3, ReliefCtx(k3, 400f, 0f), 0f, new List<Pawn>(), routed: false);
                        SExpect(c, entry != null && entry.count == 2 && Sieges.StatNoCredit == noCredit + 1, $"a third relief after the reload was credited (count {entry?.count}) or not counted as refused");
                        if (!k3.Destroyed) k3.Disband();
                    }
                }
                done = true;
            }
            catch (Exception e)
            {
                problems.Add($"siege {c}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                try
                {
                    foreach (int id in new[] { sSave.k0, sSave.k1, sSave.k2 })
                        if (PartyById(id) is WorldParty p) p.Disband();
                    comp.contexts.RemoveAll(x => x.lordId == -7 || x.lordId == -8);
                    comp.siegeCredits.Clear();
                    if (warBack != null)
                    {
                        warBack.score = warWas.score;
                        warBack.battles = warWas.battles;
                        if (sWarsMade.Contains(warBack.id)) Diplomacy.EndWar(warBack, null);
                    }
                    RestoreSiegeWorld(comp, worldWas);
                    if (!float.IsNaN(population)) sT.population = population;
                    if (eWas.f != null) PutRelation(eWas.f, eWas.goodwill, eWas.kind);
                    if (rewardsWas != null) RestoreSiegeRewards(rewardsWas, c);
                }
                catch (Exception e)
                {
                    problems.Add($"siege {c}: clean-up: {e.GetType().Name}: {e.Message}");
                }
                st.sieges = set.sieges;
                st.worldParties = set.parties;
                st.maxParties = set.max;
                Battle.TestNoFall = false;
                if (done) siegeCases++;
                Log.Message($"[LivingWorld:test] siege: case '{c} save and reload' done, {problems.Count - before} problems");
            }
        }

        private static IEnumerable<string> SiegeFinal()
        {
            Log.Message($"[LivingWorld:siege] cases={siegeCases}/{SiegeExpected}");
            if (siegeCases != SiegeExpected) yield return $"siege: {siegeCases} cases ran to their end, expected {SiegeExpected}";
        }

        private static string SiegeMetrics() =>
            $"sieges begun={Sieges.StatBegun} resolved={Sieges.StatResolved} abandoned={Sieges.StatAbandoned} active={WorldParty.All.Count(p => p.Besieging)} reliefs={Sieges.StatReliefs} broken={Sieges.StatBroken} "
            + $"held={Sieges.StatHeld} alerts={Sieges.StatAlerts} suppressed={Sieges.StatAlertsSuppressed} camps={Sieges.StatCampMessages} "
            + $"launches party={Military.StatLiveParties} instant={Military.StatLiveInstant} factionCap={Military.StatFactionCapSkips}";

        // ---- The save, the metric, the invariants ---------------------------------------------------------------------------

        private static string HireSnapshot() =>
            string.Join("|", LivingWorldComponent.Instance.hires.Select(h => $"{h.id}:{(int)h.phase}:{h.refunded}:{h.completed}:{h.netFee}:{h.quotedPrice}:{h.envoyId}:{h.bandId}:{h.endedTick}:{h.hirerId}:{h.sourceId}:{h.targetId}"));

        private static void AfterReloadHires()
        {
            string after = HireSnapshot();
            if (hireSnapshot == null) return;
            Log.Message($"[LivingWorld:test] hire: {LivingWorldComponent.Instance.hires.Count} contracts across the save");
            if (after != hireSnapshot) problems.Add($"hire: the contracts changed across the save:\nbefore {hireSnapshot}\nafter  {after}");
            foreach (HireContract h in LivingWorldComponent.Instance.hires)
                if (h.Active && !HireHasParty(h)) problems.Add($"hire: contract {h.id} ({h.phase}) lost its party across the save");
        }

        private static bool HireHasParty(HireContract h) =>
            h.phase == HirePhase.EnvoyOut ? PartyById(h.envoyId) is { } e && e.recordId == h.id : PartyById(h.bandId) is { } b && b.recordId == h.id;

        private static string HireMetrics()
        {
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || c.hires.Count == 0) return null;
            return $"hires active={c.hires.Count(h => h.Active)} done={c.hires.Count(h => h.phase == HirePhase.Done)} calledOff={c.hires.Count(h => h.phase == HirePhase.CalledOff)} "
                + $"other={c.hires.Count(h => !h.Active && h.phase != HirePhase.Done && h.phase != HirePhase.CalledOff)} sent={HiredBands.StatHires} results={HiredBands.StatResults} refunds={HiredBands.StatRefunds}";
        }

        /// <summary>Without the colony ever hiring, nothing of this step exists in the world.</summary>
        private static IEnumerable<string> NoHireLeaks()
        {
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || AutoTest.Plan == "diplomacy" || AutoTest.Plan == "agencycampaign") yield break; // the campaign hires on purpose, to measure the price
            if (c.hires.Count > 0 || HiredBands.StatHires > 0 || HiredBands.StatResults > 0 || HiredBands.StatRefunds > 0) yield return $"hire contracts without a hire: {c.hires.Count}";
        }

        private static IEnumerable<string> HireFinal()
        {
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (hireSkips > 0) Log.Message($"[LivingWorld:test] hire: {hireSkips} case(s) skipped on a missing precondition (counted, not judged)");
            if (hireCases == 0) yield return "hire: no case ran";
            if (c == null) yield break;
            foreach (HireContract h in c.hires)
            {
                if (h.Active && !HireHasParty(h)) yield return $"hire: contract {h.id} is {h.phase} but has no party";
                if (h.completed && h.phase != HirePhase.Done) yield return $"hire: contract {h.id} is {h.phase} but was completed";
                if (h.refunded && h.phase != HirePhase.CalledOff) yield return $"hire: contract {h.id} is {h.phase} but was refunded";
            }
            if (HiredBands.ActiveCount(c) > Tuning.T.hireMaxActive) yield return $"hire: {HiredBands.ActiveCount(c)} contracts under way, more than the {Tuning.T.hireMaxActive} allowed";
            if (HiredBands.StatResults < c.hires.Count(h => h.completed)) yield return "hire: fewer results counted than contracts completed";
            if (hireSnapshot == null) yield return "hire: the contracts were never compared across the save";
        }

        // ---- Plan "relief" (windowed): attacking a camp on a real encounter map ------------------------------------------------

        // r1 breaks a camp (and clicks two camps in one frame), r2 falls back with the enemies standing, r3 keeps a fight open across the halfway save and ends it
        // after the reload. Everything is kept by id (party, town, faction, lord): the save makes new objects. Encounter maps die headless, so this runs windowed,
        // by hand (RW_TIMEOUT=5400 RW_WINDOWED=1 tools/autotest.sh 3 relief: a windowed day takes 12-17 min, the default timeout of 1800 s ends the run before its result,
        // and fewer than 3 days cannot show r2's camp storming by itself); a boot that hangs or a fight that never starts is not a pass.
        private const int ReliefMinDays = 3;
        private enum ReliefStep { Fixture, R1Map, R2Start, R2Map, R2Wait, R3Start, R3Map, R3Saved, Done }

        private static ReliefStep rStep = ReliefStep.Fixture;
        private static int rCases, rEId = -1, rDId = -1, rTId = -1, rFromId = -1, rBandId = -1, rBand2Id = -1, rLordId = -1, rCtxId = -1, rFixtureTries, rResolved0, rR2Band = -1;
        private static PlanetTile rTile = PlanetTile.Invalid;
        /// <summary>w1 (specs/bounties.md): the figure that rides with r1's camped band, and whether the case made it (a temp warlord of the band's origin).</summary>
        private static int rRiderId = -1;
        private static bool rRiderTemp;

        private sealed class ReliefSnapshot
        {
            public int goodwill, expected, entries, deeds, returns, raidEnded, creditCount, broken, held, noCredit, intercepted, colonists;
            public float score, generated, exited, strength, before;
            public bool routed;
            public int until, engaged;
            public PlanetTile tile;
        }

        private static void ReliefRegister()
        {
            AutoTest.Hourly.Add(ReliefHourly);
            AutoTest.BeforeSave.Add(ReliefBeforeSave);
            AutoTest.AfterReload.Add(ReliefAfterReload);
            AutoTest.Checks.Add(ReliefFinal);
        }

        private static void ReliefProblem(string what) => problems.Add($"relief {what}");

        private static ReliefSnapshot ReliefTake(WorldParty band, IncidentContext ctx, Lord lord, Settlement town)
        {
            Faction d = hComp.FactionById(rDId);
            War war = Diplomacy.ActiveWar(hComp, hEnemy, d);
            SiegeCredit credit = Sieges.CreditFor(hComp, hEnemy, d, war, create: false);
            return new ReliefSnapshot
            {
                goodwill = d.PlayerGoodwill, expected = d.CalculateAdjustedGoodwillChange(Faction.OfPlayer, Tuning.T.siegeReliefGoodwill),
                entries = Entries(LWChronicleDefOf.LW_ColonyBrokeSiege), deeds = hComp.deeds.Count, returns = Bridge.StatReturns, raidEnded = Entries(LWChronicleDefOf.LW_RaidEnded),
                creditCount = credit?.count ?? 0, broken = Sieges.StatBroken, held = Sieges.StatHeld, noCredit = Sieges.StatNoCredit, intercepted = Entries(LWChronicleDefOf.LW_WarBandIntercepted),
                score = war?.ScoreFor(d.loadID) ?? 0f, generated = ctx?.generatedPower ?? 0f, exited = ctx?.exitedPower ?? 0f, strength = band?.strength ?? 0f, before = band?.strength ?? 0f,
                routed = lord?.CurLordToil is LordToil_PanicFlee, until = band?.siegeUntilTick ?? -1, engaged = band?.siegeEngagedTick ?? -1, tile = band?.Tile ?? PlanetTile.Invalid,
                colonists = lord?.Map?.mapPawns.FreeColonistsSpawned.Count ?? 0,
            };
        }

        private static void ReliefBind()
        {
            hComp = LivingWorldComponent.Instance;
            hMap = Neighbourhood.Home;
            hEnemy = hComp.FactionById(rEId);
            sB = hComp.FactionById(rDId);
            sT = LifeOf((Settlement)LivingWorldComponent.WorldObjectById(rTId));
            sFrom = LifeOf((Settlement)LivingWorldComponent.WorldObjectById(rFromId));
        }

        private static Lord ReliefLord(Map map, int partyId)
        {
            if (map == null) return null;
            foreach (Lord l in map.lordManager.lords)
                if (Bridge.ContextOf(l) is IncidentContext x && x.defendedTownId == rTId && x.partyId == partyId) return l;
            return null;
        }

        private static Map ReliefMapAt(PlanetTile tile) => Current.Game.Maps.FirstOrDefault(m => m.Tile == tile && !m.IsPlayerHome);

        private static Caravan ReliefCaravan(PlanetTile at, int colonists)
        {
            foreach (Caravan old in Find.WorldObjects.Caravans.Where(x => x.IsPlayerControlled && x.Tile == at).ToList()) RoadChecks.DisposeCaravan(old);
            var pawns = new List<Pawn>();
            for (int i = 0; i < colonists; i++) pawns.Add(FighterColonist());
            return RoadChecks.MakeCaravan(at, pawns.ToArray());
        }

        /// <summary>The attack command of the caravan against this band (by label), or null.</summary>
        private static Command_Action ReliefCommand(Caravan car, WorldParty band, Settlement town)
        {
            List<Gizmo> all = Reliefs(car);
            string one = "LW_Siege_Gizmo".Translate(town.Label).Resolve(), of = "LW_Siege_GizmoOf".Translate(town.Label, band.Faction.Name, BandSize.Word(band.strength)).Resolve();
            return all.OfType<Command_Action>().FirstOrDefault(x => x.Label == of) ?? (all.Count == 1 ? all.OfType<Command_Action>().FirstOrDefault(x => x.Label == one) : null);
        }

        /// <summary>Why a click on the attack command did nothing: the refusal's reason and the state it was judged on.</summary>
        private static string ReliefWhyNot(Caravan car, WorldParty band) =>
            $"refusal '{Sieges.CannotRelieve(car, band)}', long event {LongEventHandler.AnyEventNowOrWaiting}, test event {Sieges.TestEventPending}, caravan spawned {car.Spawned} at {car.Tile}, " +
            $"band at {band.Tile} camped {band.Besieging} destroyed {band.Destroyed} strength {band.strength} faction hostile {band.Faction?.HostileTo(Faction.OfPlayer)}, " +
            $"field tile {CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(car.Tile)}, maps {Find.Maps.Count}";

        private static void ReliefHourly()
        {
            try
            {
                switch (rStep)
                {
                    case ReliefStep.Fixture: ReliefFixture(); break;
                    case ReliefStep.R1Map: ReliefR1(); break;
                    case ReliefStep.R2Start: ReliefR2Start(); break;
                    case ReliefStep.R2Map: ReliefR2(); break;
                    case ReliefStep.R2Wait: ReliefR3Start(); break;
                    case ReliefStep.R3Start: ReliefR3Start(); break;
                    case ReliefStep.R3Map: ReliefR3Map(); break;
                }
            }
            catch (Exception e)
            {
                ReliefProblem($"{rStep}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
                rStep = ReliefStep.Done;
            }
        }

        /// <summary>E (hostile to the colony) with a town, D (not hostile, at war with E) with a town a band can camp next to; then r1's setup and the click.</summary>
        private static void ReliefFixture()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Neighbourhood.Home;
            if (comp == null || home == null || comp.activeSettlements.Count == 0)
            {
                if (++rFixtureTries > 30)
                {
                    ReliefProblem("no world to set up in after 30 hours");
                    rStep = ReliefStep.Done;
                }
                return;
            }
            hComp = comp;
            hMap = home;
            comp.RebuildIndexes(seedMissing: false);
            Faction e = null;
            CompSettlementLife from = null;
            foreach (CompSettlementLife s in comp.activeSettlements.OrderBy(x => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Settlement.Tile)))
            {
                Faction f = s.Settlement.Faction;
                if (f == null || f.IsPlayer || !f.HostileTo(Faction.OfPlayer) || !FactionState.IsSimulated(f) || SettlementOps.Protected(s.Settlement)) continue;
                e = f;
                from = s;
                break;
            }
            Faction d = null;
            CompSettlementLife t = null;
            foreach (CompSettlementLife s in comp.activeSettlements.OrderBy(x => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Settlement.Tile)))
            {
                Faction f = s.Settlement.Faction;
                if (f == null || f == e || !Diplomacy.Diplomatic(f) || f.HostileTo(Faction.OfPlayer) || SettlementOps.Protected(s.Settlement)) continue;
                if (Sieges.CampTile(s.Settlement, PlanetTile.Invalid) == s.Settlement.Tile) continue;
                d = f;
                t = s;
                break;
            }
            if (e == null || d == null)
            {
                ReliefProblem($"no scenario: an enemy with a town ({e?.Name}) and a friend with a town to besiege ({d?.Name})");
                rStep = ReliefStep.Done;
                return;
            }
            (rEId, rDId, rTId, rFromId) = (e.loadID, d.loadID, t.Settlement.ID, from.Settlement.ID);
            ReliefBind();
            LivingWorldSettings st = LivingWorldMod.Stored;
            st.worldParties = true;
            st.maxParties = 120;
            st.sieges = true;
            Battle.TestNoFall = true;
            if (Diplomacy.Diplomatic(e))
            {
                Relation(e, d, hostile: true);
                War war = Diplomacy.ActiveWar(comp, e, d) ?? Diplomacy.StartWar(comp, e, d, "relief test", ancient: false, announce: false);
                if (war.chronicleId == -1 && comp.chronicle.entries.Count > 0) war.chronicleId = comp.chronicle.entries[comp.chronicle.entries.Count - 1].id;
            }
            PutRelation(d, 50, FactionRelationKind.Neutral);
            if (sT.population < 100f) sT.population = 100f;
            Log.Message($"[LivingWorld:test] relief: E {e.Name} from {from.Settlement.Label}, D {d.Name} town {t.Settlement.Label}, camp {Sieges.CampTile(t.Settlement, PlanetTile.Invalid)}");
            ReliefR1Start();
        }

        private static void ReliefR1Start()
        {
            Settlement town = sT.Settlement;
            int alerts = Sieges.StatAlerts;
            WorldParty a = Launch(150f, sT).party;
            if (a == null) throw new InvalidOperationException("no band could be launched");
            Log.Message($"[LivingWorld:test] relief: r1 alert made {Sieges.StatAlerts - alerts} (friend {Sieges.AlertReason(town, hEnemy)})");
            ArriveAt(a);
            WorldParty a2 = Launch(60f, sT).party;
            if (a2 == null) throw new InvalidOperationException("no second band could be launched");
            ArriveAt(a2);
            if (!a.Besieging || !a2.Besieging)
            {
                ReliefProblem($"r1: the bands did not camp (A {a.Besieging}, A2 {a2.Besieging})");
                rStep = ReliefStep.Done;
                return;
            }
            rBandId = a.ID;
            rBand2Id = a2.ID;
            rTile = a.Tile;
            Caravan car = ReliefCaravan(a.Tile, 3);
            Command_Action ca = ReliefCommand(car, a, town), ca2 = ReliefCommand(car, a2, town);
            if (ca == null || ca2 == null || ca.Disabled || ca2.Disabled)
            {
                ReliefProblem($"r1: the two attack commands are not both there and enabled (A {ca != null && !ca.Disabled}, A2 {ca2 != null && !ca2.Disabled}: {ca?.disabledReason} / {ca2?.disabledReason})");
                rStep = ReliefStep.Done;
                return;
            }
            if (ca.groupable || ca2.groupable) ReliefProblem("r1: a relief command is groupable");
            ReliefRider(a);
            int reliefs = Sieges.StatReliefs, encounters = Interception.StatEncounters;
            int now = Find.TickManager.TicksGame;
            ca.action();
            ca2.action(); // the same frame: the encounter is queued, so this one must be refused
            if (a.siegeEngagedTick != now || a2.siegeEngagedTick != -1 || Sieges.StatReliefs != reliefs + 1 || Interception.StatEncounters != encounters)
                ReliefProblem($"r1: after two clicks in one frame A engaged {a.siegeEngagedTick} (expected {now}), A2 engaged {a2.siegeEngagedTick} (expected -1), reliefs {Sieges.StatReliefs - reliefs} (expected 1), encounters {Interception.StatEncounters - encounters} (expected 0)");
            ReliefFreezeAfterMap(rTile, rBandId); // a fight left running kidnaps and kills colonists: the deeds' headcount below would depend on it
            rStep = ReliefStep.R1Map;
        }

        /// <summary>w1: the camped band carries its origin's free warlord (else a temp one registered there) into the fight; with neither, the case is skipped (logged).</summary>
        private static void ReliefRider(WorldParty a)
        {
            rRiderId = -1;
            rRiderTemp = false;
            Settlement origin = a.Origin;
            if (origin == null || !Riders.Active)
            {
                Log.Message("[LivingWorld:test] relief: w1 SKIP (no origin town, or riders off)");
                return;
            }
            Figure rider = Figures.FindFor(origin.ID, FigureRole.Warlord);
            if (rider == null)
            {
                Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(origin.Faction.RandomPawnKind(), origin.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                    fixedBiologicalAge: 40f, fixedChronologicalAge: 40f));
                Find.WorldPawns.PassToWorld(p);
                rider = Figures.Register(p, FigureRole.Warlord, origin);
                rRiderTemp = rider != null;
                if (rider == null) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
            }
            if (rider == null || !rider.Available || rider.FeudOpen || Riders.Riding(rider))
            {
                Log.Message($"[LivingWorld:test] relief: w1 SKIP (no warlord of {origin.Label} to ride with the band)");
                if (rRiderTemp && rider != null) ReliefDropRider();
                return;
            }
            a.strength = a.strengthPaid = Mathf.Max(a.strength, Tuning.T.warlordMinPoints); // below the bar he would not be there
            a.lw_figureId = rider.id;
            rRiderId = rider.id;
        }

        /// <summary>The temp warlord the case made goes (the figure and their pawn).</summary>
        private static void ReliefDropRider()
        {
            if (!rRiderTemp) return;
            Figure t = Figures.ById(rRiderId) ?? hComp.figures.LastOrDefault(f => f.role == FigureRole.Warlord && f.homeId == rFromId);
            rRiderTemp = false;
            rRiderId = -1;
            if (t == null) return;
            hComp.figures.Remove(t);
            if (t.pawn != null && Find.WorldPawns.Contains(t.pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(t.pawn);
            Figures.ResetCache();
        }

        private static void ReliefR1()
        {
            ReliefBind();
            Settlement town = sT.Settlement;
            WorldParty a = PartyById(rBandId);
            Map map = ReliefMapAt(rTile);
            if (a == null || map == null)
            {
                ReliefProblem($"r1: no fight an hour after the click (band {a != null}, map {map != null})");
                rStep = ReliefStep.Done;
                return;
            }
            Lord lord = ReliefLord(map, a.ID);
            IncidentContext ctx = Bridge.ContextOf(lord);
            if (lord == null || ctx == null || ctx.generatedPower <= 0f)
            {
                ReliefProblem($"r1: no lord of the relief on the map, or its group was not measured (lord {lord != null}, power {ctx?.generatedPower})");
                rStep = ReliefStep.Done;
                return;
            }
            // w1: the band's rider is spawned in the relief lord.
            if (rRiderId >= 0)
            {
                Figure rider = Figures.ById(rRiderId);
                if (rider?.pawn == null || !rider.pawn.Spawned || rider.pawn.GetLord() != lord) ReliefProblem($"w1: the band's rider {rider?.name} was not spawned in the relief lord (spawned {rider?.pawn?.Spawned}, lord {rider?.pawn?.GetLord() == lord})");
            }
            ReliefSnapshot before = ReliefTake(a, ctx, lord, town);
            float remaining = a.strength * Mathf.Clamp01(ctx.exitedPower / ctx.generatedPower);
            foreach (Pawn p in lord.ownedPawns.ToList())
                if (!p.Dead) p.Kill(null);
            ReliefSnapshot after = ReliefTake(PartyById(rBandId), null, null, town);
            bool gone = PartyById(rBandId) == null;
            WorldParty now = PartyById(rBandId);
            const string c = "r1";
            if (!(gone || (now.phase == PartyPhase.Returning && !now.Besieging))) ReliefProblem($"{c}: the broken band is still camped");
            if (after.broken != before.broken + 1) ReliefProblem($"{c}: {after.broken - before.broken} broken counted, expected 1");
            if (after.goodwill - before.goodwill != before.expected) ReliefProblem($"{c}: goodwill rose by {after.goodwill - before.goodwill}, expected {before.expected}");
            Faction d = hComp.FactionById(rDId);
            if (Diplomacy.ActiveWar(hComp, hEnemy, d) != null && Mathf.Abs(after.score - (before.score + before.before - remaining + Tuning.T.siegeReliefScoreBonus)) > 0.01f)
                ReliefProblem($"{c}: the war score rose by {after.score - before.score}, expected {before.before - remaining + Tuning.T.siegeReliefScoreBonus}");
            if (after.entries != before.entries + 1) ReliefProblem($"{c}: {after.entries - before.entries} 'colony broke a siege' entries, expected 1");
            if (after.deeds != before.deeds + (before.colonists > 0 ? 1 : 0)) ReliefProblem($"{c}: {after.deeds - before.deeds} deeds for {before.colonists} colonists, expected one per event");
            if (after.returns != before.returns || after.raidEnded != before.raidEnded) ReliefProblem($"{c}: a relief sent a return party or wrote a raid entry");
            if (after.intercepted != before.intercepted) ReliefProblem($"{c}: an attack on a camp was written down as an interception");
            Current.Game.DeinitAndRemoveMap(map, false);
            ReliefDropRider();
            if (PartyById(rBand2Id) is WorldParty a2) a2.Disband();
            rCases++;
            Log.Message($"[LivingWorld:test] relief: case 'r1 break the camp' done ({problems.Count(p => p.StartsWith("relief r1"))} problems)");
            rStep = ReliefStep.R2Start;
        }

        private static void ReliefR2Start()
        {
            ReliefBind();
            Settlement town = sT.Settlement;
            foreach (Caravan old in Find.WorldObjects.Caravans.Where(x => x.IsPlayerControlled && x.Tile == rTile).ToList()) RoadChecks.DisposeCaravan(old);
            WorldParty b = Launch(200f, sT).party;
            if (b == null) throw new InvalidOperationException("no band could be launched");
            ArriveAt(b);
            if (!b.Besieging)
            {
                ReliefProblem("r2: the band did not camp");
                rStep = ReliefStep.R3Start;
                return;
            }
            rR2Band = b.ID;
            rTile = b.Tile;
            rResolved0 = Sieges.StatResolved;
            Caravan car = ReliefCaravan(b.Tile, 3);
            Command_Action cmd = ReliefCommand(car, b, town);
            if (cmd == null || cmd.Disabled)
            {
                ReliefProblem($"r2: no enabled attack command ({cmd?.disabledReason})");
                rStep = ReliefStep.R3Start;
                return;
            }
            cmd.action();
            if (b.siegeEngagedTick < 0) ReliefProblem($"r2: the attack did not start ({ReliefWhyNot(car, b)})");
            ReliefFreezeAfterMap(rTile, rR2Band); // the fight stands still from the first frame: the enemies are standing when the colony falls back
            rStep = ReliefStep.R2Map;
        }

        private static void ReliefR2()
        {
            ReliefBind();
            Settlement town = sT.Settlement;
            WorldParty b = PartyById(rR2Band);
            Map map = ReliefMapAt(rTile);
            if (b == null || map == null)
            {
                ReliefProblem($"r2: no fight an hour after the click (band {b != null}, map {map != null})");
                rStep = ReliefStep.R3Start;
                return;
            }
            Lord lord = ReliefLord(map, b.ID);
            IncidentContext ctx = Bridge.ContextOf(lord);
            if (lord == null || ctx == null || ctx.generatedPower <= 0f)
            {
                ReliefProblem($"r2: no lord of the relief on the map, or its group was not measured (lord {lord != null}, power {ctx?.generatedPower})");
                rStep = ReliefStep.R3Start;
                return;
            }
            ReliefSnapshot before = ReliefTake(b, ctx, lord, town);
            float held = 0f;
            foreach (Pawn p in lord.ownedPawns)
                if (!p.Dead) held += p.kindDef?.combatPower ?? 40f;
            // The colony falls back: the map is removed with the enemies standing (pawns pass to the world, then the lords are removed).
            Current.Game.DeinitAndRemoveMap(map, false);
            WorldParty now = PartyById(rR2Band);
            ReliefSnapshot after = ReliefTake(now, null, null, town);
            const string c = "r2";
            float expected = before.before * Mathf.Clamp01((before.exited + held) / before.generated);
            if (before.routed)
            {
                Log.Message("[LivingWorld:test] relief: r2 the group was in panic flight when the map closed: the band is broken");
                if (after.broken != before.broken + 1) ReliefProblem($"{c}: a routed band was not broken");
            }
            else
            {
                if (now == null || !now.Besieging || now.siegeEngagedTick != -1) ReliefProblem($"{c}: the band is not camped again after the fall-back (engaged {now?.siegeEngagedTick})");
                else
                {
                    if (Mathf.Abs(now.strength - expected) > 0.5f) ReliefProblem($"{c}: the band has {now.strength} left, expected {expected} (generated {before.generated}, exited {before.exited}, held {held})");
                    if (now.siegeUntilTick < Find.TickManager.TicksGame + Mathf.RoundToInt(Tuning.T.siegeResumeHours * GenDate.TicksPerHour)) ReliefProblem($"{c}: the camp storms at {now.siegeUntilTick}, sooner than the resume time");
                }
                if (after.held != before.held + 1) ReliefProblem($"{c}: {after.held - before.held} held counted, expected 1");
                if (after.goodwill != before.goodwill || after.entries != before.entries || after.deeds != before.deeds || after.creditCount != before.creditCount || Mathf.Abs(after.score - before.score) > 0.001f)
                    ReliefProblem($"{c}: falling back earned something (goodwill {after.goodwill - before.goodwill}, entries {after.entries - before.entries}, deeds {after.deeds - before.deeds}, ledger {after.creditCount - before.creditCount})");
            }
            if (after.returns != before.returns) ReliefProblem($"{c}: falling back made a return party");
            rCases++;
            Log.Message($"[LivingWorld:test] relief: case 'r2 fall back' done ({problems.Count(p => p.StartsWith("relief r2"))} problems)");
            rStep = ReliefStep.R2Wait;
        }

        /// <summary>r3 begins two hours of game time (three hours in the plan's own clock, to be safe) before the halfway save, which is keyed to the run's own start (not to when the fixture found a world).</summary>
        private static void ReliefR3Start()
        {
            if (Find.TickManager.TicksGame - AutoTest.StartTick < AutoTest.Days * GenDate.TicksPerDay / 2 - 3 * GenDate.TicksPerHour) return;
            ReliefBind();
            Settlement town = sT.Settlement;
            foreach (Caravan old in Find.WorldObjects.Caravans.Where(x => x.IsPlayerControlled).ToList()) RoadChecks.DisposeCaravan(old);
            WorldParty b = Launch(150f, sT).party;
            if (b == null) throw new InvalidOperationException("no band could be launched");
            ArriveAt(b);
            if (!b.Besieging)
            {
                ReliefProblem("r3: the band did not camp");
                rStep = ReliefStep.Done;
                return;
            }
            rBandId = b.ID;
            rTile = b.Tile;
            Caravan car = ReliefCaravan(b.Tile, 3);
            Command_Action cmd = ReliefCommand(car, b, town);
            if (cmd == null || cmd.Disabled)
            {
                ReliefProblem($"r3: no enabled attack command ({cmd?.disabledReason})");
                rStep = ReliefStep.Done;
                return;
            }
            cmd.action();
            if (b.siegeEngagedTick < 0) ReliefProblem($"r3: the attack did not start ({ReliefWhyNot(car, b)})");
            ReliefFreezeAfterMap(rTile, rBandId);
            rStep = ReliefStep.R3Map;
        }

        /// <summary>
        /// Queues the freeze behind the encounter's own long event (queued by the click): <c>ExecuteWhenFinished</c> would run it at once, because the queued event
        /// is not the current one yet, and there is no map to freeze then.
        /// </summary>
        private static void ReliefFreezeAfterMap(PlanetTile tile, int partyId) => LongEventHandler.QueueLongEvent(() => ReliefFreeze(tile, partyId), "GeneratingMapForNewEncounter", doAsynchronously: false, null);

        /// <summary>Makes the fight stand still (until after a reload, for r3): every enemy stunned, every colonist drafted and holding fire. Runs when the encounter's map has been made.</summary>
        private static void ReliefFreeze(PlanetTile tile, int partyId)
        {
            try
            {
                Map map = ReliefMapAt(tile);
                Lord lord = ReliefLord(map, partyId);
                if (lord == null)
                {
                    ReliefProblem($"the fight on {tile} could not be frozen: no map or lord");
                    return;
                }
                foreach (Pawn p in lord.ownedPawns) p.stances.stunner.StunFor(15000, null);
                foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                {
                    p.drafter.Drafted = true;
                    p.drafter.FireAtWill = false;
                }
                Log.Message($"[LivingWorld:test] relief: the fight on {tile} is frozen ({lord.ownedPawns.Count} enemies stunned, {map.mapPawns.FreeColonistsSpawned.Count} colonists holding fire)");
            }
            catch (Exception e)
            {
                ReliefProblem($"freezing the fight: {e.GetType().Name}: {e.Message}");
            }
        }

        private static void ReliefR3Map()
        {
            ReliefBind();
            WorldParty b = PartyById(rBandId);
            Map map = ReliefMapAt(rTile);
            Lord lord = ReliefLord(map, rBandId);
            IncidentContext ctx = Bridge.ContextOf(lord);
            if (b == null || map == null || lord == null || ctx == null)
            {
                ReliefProblem($"r3: no fight an hour after the click (band {b != null}, map {map != null}, lord {lord != null})");
                rStep = ReliefStep.Done;
                return;
            }
            rLordId = lord.loadID;
            rCtxId = ctx.id;
            rStep = ReliefStep.R3Saved;
        }

        private sealed class ReliefKept
        {
            public ReliefSnapshot snap;
            public int ledger;
        }

        private static ReliefKept rKept;

        private static void ReliefBeforeSave()
        {
            rKept = null;
            if (rStep != ReliefStep.R3Saved) return;
            ReliefBind();
            WorldParty b = PartyById(rBandId);
            Lord lord = null;
            foreach (Map m in Find.Maps)
                foreach (Lord l in m.lordManager.lords)
                    if (l.loadID == rLordId) lord = l;
            IncidentContext ctx = hComp.contexts.FirstOrDefault(x => x.id == rCtxId);
            if (b == null || lord == null || ctx == null)
            {
                ReliefProblem($"r3: the fight ended before the save (band {b != null}, lord {lord != null}, context {ctx != null})");
                rStep = ReliefStep.Done;
                return;
            }
            ctx.exitedPower += 25f; // as if one pawn had left: a non-zero exit through the save
            ReliefSnapshot snap = ReliefTake(b, ctx, lord, sT.Settlement);
            rKept = new ReliefKept { snap = snap, ledger = snap.creditCount };
        }

        private static void ReliefAfterReload()
        {
            if (rKept == null) return;
            const string c = "r3";
            try
            {
                ReliefBind();
                ReliefSnapshot s = rKept.snap;
                Lord lord = null;
                Map map = null;
                foreach (Map m in Find.Maps)
                    foreach (Lord l in m.lordManager.lords)
                        if (l.loadID == rLordId)
                        {
                            lord = l;
                            map = m;
                        }
                IncidentContext ctx = Bridge.ContextOf(lord);
                WorldParty b = PartyById(rBandId);
                if (lord == null || ctx == null || b == null)
                {
                    ReliefProblem($"{c}: after the reload the lord, its context or the band is gone (lord {lord != null}, context {ctx != null}, band {b != null})");
                    return;
                }
                if (ctx.defendedTownId != rTId || Mathf.Abs(ctx.generatedPower - s.generated) > 0.001f || Mathf.Abs(ctx.exitedPower - (s.exited)) > 0.001f)
                    ReliefProblem($"{c}: the context reads town {ctx.defendedTownId} generated {ctx.generatedPower} exited {ctx.exitedPower} after the reload, was town {rTId} generated {s.generated} exited {s.exited}");
                if (!b.Besieging || b.siegeEngagedTick != s.engaged || b.Tile != s.tile) ReliefProblem($"{c}: the band is not camped, engaged and in place after the reload (engaged {b.siegeEngagedTick}, was {s.engaged})");
                Sieges.Step(b, Find.TickManager.TicksGame);
                if (b.siegeEngagedTick != s.engaged || b.siegeUntilTick != s.until) ReliefProblem($"{c}: the open fight did not hold the siege after the reload");
                float before = b.strength, generated = ctx.generatedPower, exited = ctx.exitedPower;
                ReliefSnapshot pre = ReliefTake(b, ctx, lord, sT.Settlement);
                int colonists = map.mapPawns.FreeColonistsSpawned.Count;
                foreach (Pawn p in lord.ownedPawns.ToList())
                    if (!p.Dead) p.Kill(null);
                ReliefSnapshot post = ReliefTake(PartyById(rBandId), null, null, sT.Settlement);
                WorldParty now = PartyById(rBandId);
                Faction d = hComp.FactionById(rDId);
                float remaining = before * Mathf.Clamp01(exited / generated);
                if (post.broken != pre.broken + 1) ReliefProblem($"{c}: {post.broken - pre.broken} broken counted, expected exactly 1");
                if (now != null && Mathf.Abs(now.strength - remaining) > 0.5f) ReliefProblem($"{c}: the band has {now.strength} left, expected {remaining}");
                if (post.goodwill - pre.goodwill != pre.expected) ReliefProblem($"{c}: goodwill rose by {post.goodwill - pre.goodwill}, expected {pre.expected} once");
                if (Diplomacy.ActiveWar(hComp, hEnemy, d) != null && Mathf.Abs(post.score - (pre.score + before - remaining + Tuning.T.siegeReliefScoreBonus)) > 0.01f) ReliefProblem($"{c}: the war score rose by {post.score - pre.score}, expected {before - remaining + Tuning.T.siegeReliefScoreBonus} once");
                if (post.entries != pre.entries + 1) ReliefProblem($"{c}: {post.entries - pre.entries} 'colony broke a siege' entries, expected exactly 1");
                if (post.deeds != pre.deeds + (colonists > 0 ? 1 : 0)) ReliefProblem($"{c}: {post.deeds - pre.deeds} deeds for {colonists} colonists, expected one per event");
                if (post.creditCount != pre.creditCount + 1) ReliefProblem($"{c}: the ledger rose by {post.creditCount - pre.creditCount}, expected 1");
                // The same removal notification again: nothing changes.
                Bridge.Notify_LordRemoved(lord);
                ReliefSnapshot twice = ReliefTake(PartyById(rBandId), null, null, sT.Settlement);
                if (twice.broken != post.broken || twice.goodwill != post.goodwill || twice.entries != post.entries || twice.deeds != post.deeds || twice.creditCount != post.creditCount || Mathf.Abs(twice.score - post.score) > 0.001f)
                    ReliefProblem($"{c}: a second removal notification changed the outcome");
                Current.Game.DeinitAndRemoveMap(map, false);
                rCases++;
                rStep = ReliefStep.Done;
            }
            catch (Exception e)
            {
                ReliefProblem($"{c}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                Log.Message($"[LivingWorld:test] relief: case 'r3 across the save' done ({problems.Count(p => p.StartsWith("relief r3"))} problems)");
            }
        }

        private static IEnumerable<string> ReliefFinal()
        {
            Log.Message($"[LivingWorld:siege] relief cases={rCases}/3");
            if (rCases != 3) yield return $"relief: {rCases} cases ran to their end, expected 3";
            if (AutoTest.Days < ReliefMinDays) yield return $"relief: a run of {AutoTest.Days} days cannot show r2's camp storming by itself (and r3's save): run at least {ReliefMinDays} days, with RW_TIMEOUT=5400";
            // r2's band stormed by itself before the end: gone, or on its way home.
            if (rR2Band >= 0)
            {
                WorldParty b = PartyById(rR2Band);
                if (b != null && b.phase != PartyPhase.Returning) yield return $"relief r2: the band that held is still {(b.Besieging ? "camped" : b.phase.ToString())} at the end";
                if (Sieges.StatResolved <= rResolved0) yield return "relief r2: the band never stormed by itself";
            }
            foreach (string p in problems.Where(x => x.StartsWith("relief"))) yield return p;
        }

        // ---- War endings are written down (the cases bring their own pair) ------------------------------------------

        private static int warEndFixtureRan, warEndFixtureSkipped;

        /// <summary>The world as a war-end case found it: <see cref="RestoreWarEndFixture"/> puts all of it back and proves it
        /// against <see cref="stamp"/>.</summary>
        private sealed class WarEndAside
        {
            public LivingWorldComponent comp;
            public Faction a, b;
            public List<string> stamp;
            public List<(War war, bool ended, int endTicks)> wars;
            public List<(Faction x, Faction y, int goodwill, FactionRelationKind kind)> relations;
            public List<(FactionState state, float weariness, List<(Grievance grudge, float amount, string reason)> grudges)> states;
            public List<(WorldParty party, int destinationId, int siegeFactionId)> bands;
            public List<HireContract> hires;
            public List<Bounty> bounties;
            public List<LegendRecord> legends;
            public int nextLegendId;
            public ChronicleLog.State chronicle;
        }

        private static bool HoldsTown(LivingWorldComponent comp, Faction f)
        {
            FactionState fs = comp.StateFor(f);
            if (fs == null) return false;
            foreach (CompSettlementLife s in fs.settlements)
                if (s.Active && s.Settlement.Spawned && !s.Settlement.Destroyed) return true;
            return false;
        }

        private static bool CampsAgainst(WorldParty p, Faction a, Faction b) => p.Besieging && (p.siegeFactionId == a.loadID || p.siegeFactionId == b.loadID);

        private static bool MarchesBetween(WorldParty p, Faction a, Faction b) =>
            p.kind == LWPartyDefOf.LW_WarBand && p.phase == PartyPhase.Outbound && p.Faction != null && p.Destination is Settlement t
            && ((p.Faction == a && t.Faction == b) || (p.Faction == b && t.Faction == a));

        private static bool ActiveWarBetween(LivingWorldComponent comp, Faction a, Faction b)
        {
            foreach (War w in comp.wars)
                if (w.Active && w.Between(a.loadID, b.loadID)) return true;
            return false;
        }

        private static bool GrievedWith(LivingWorldComponent comp, Faction x, Faction y)
        {
            FactionState fs = comp.StateFor(x);
            if (fs == null) return false;
            foreach (Grievance g in fs.grievances)
                if (g.otherFactionId == y.loadID) return true;
            return false;
        }

        /// <summary>A pair the world itself left in peace: no war, hostility or grudge between them, no camp or marching band touching them.</summary>
        private static bool CalmPair(LivingWorldComponent comp, Faction a, Faction b)
        {
            if (a.HostileTo(b) || ActiveWarBetween(comp, a, b) || GrievedWith(comp, a, b) || GrievedWith(comp, b, a)) return false;
            foreach (WorldParty p in WorldParty.All)
                if (!p.Destroyed && (CampsAgainst(p, a, b) || MarchesBetween(p, a, b))) return false;
            return true;
        }

        /// <summary>The pair for a war-end case, picked without touching anything: calm pairs first, else the one with the fewest wars to put
        /// aside. Fails only when the world has no two diplomatic factions whose goodwill vanilla lets change.</summary>
        private static bool PickWarEndPair(LivingWorldComponent comp, bool townsBothSides, out Faction a, out Faction b, out string why)
        {
            a = null;
            b = null;
            why = null;
            var pool = new List<Faction>();
            foreach (FactionState fs in comp.livingStates)
            {
                Faction f = fs.faction;
                // The sweep leaves a former client's war alone as well: such a pair would hide what the cases look for.
                if (f == null || !Diplomacy.Diplomatic(f) || Tributaries.IsClient(f) || Tributaries.WasClient(f)) continue;
                if (townsBothSides && !HoldsTown(comp, f)) continue;
                if (!pool.Contains(f)) pool.Add(f);
            }
            if (pool.Count < 2)
            {
                why = $"only {pool.Count} diplomatic faction(s){(townsBothSides ? " hold a town" : "")}, the case needs two";
                return false;
            }
            var pairs = new List<(Faction x, Faction y)>();
            for (int i = 0; i < pool.Count; i++)
                for (int j = i + 1; j < pool.Count; j++)
                    if (pool[i].RelationWith(pool[j], allowNull: true) != null && pool[i].CanChangeGoodwillFor(pool[j], 1) && pool[j].CanChangeGoodwillFor(pool[i], 1))
                        pairs.Add((pool[i], pool[j]));
            if (pairs.Count == 0)
            {
                why = $"vanilla lets no pair of the {pool.Count} diplomatic factions change its goodwill (quest lock?)";
                return false;
            }
            // Changing relations restarts the jobs of a group on the map; several changes in one tick log vanilla errors, which
            // fail the run: this ranks above a calm pair. An ally's group counts, a declaration can draw the ally in.
            bool OnMap(Faction f) => Find.Maps.Any(m => m.lordManager.lords.Any(l => l.faction == f));
            bool Grouped(Faction f)
            {
                if (OnMap(f)) return true;
                foreach (FactionState fs in comp.factionStates)
                    if (fs.faction != null && fs.faction != f && fs.faction.RelationWith(f, allowNull: true)?.kind == FactionRelationKind.Ally && OnMap(fs.faction)) return true;
                return false;
            }
            (a, b) = pairs.OrderBy(p => Grouped(p.x) || Grouped(p.y))
                .ThenBy(p => !CalmPair(comp, p.x, p.y))
                .ThenBy(p => comp.wars.Count(w => w.Active && (w.Involves(p.x.loadID) || w.Involves(p.y.loadID))))
                .First();
            return true;
        }

        /// <summary>Every pair whose relation a war-end case can move: the diplomatic factions, allies of the pair included.</summary>
        private static List<(Faction x, Faction y)> DiplomaticPairs(LivingWorldComponent comp)
        {
            List<Faction> facs = comp.factionStates.Select(fs => fs.faction).Where(f => Diplomacy.Diplomatic(f)).Distinct().ToList();
            var pairs = new List<(Faction x, Faction y)>();
            for (int i = 0; i < facs.Count; i++)
                for (int j = i + 1; j < facs.Count; j++)
                    if (facs[i].RelationWith(facs[j], allowNull: true) != null) pairs.Add((facs[i], facs[j]));
            return pairs;
        }

        /// <summary>What a war-end case may not leave changed, one line per fact: wars in order with every field, relations, weariness and
        /// grudges, bands, contracts, chronicle and legends.</summary>
        private static List<string> StampWarEndWorld(LivingWorldComponent comp)
        {
            var lines = new List<string>();
            for (int i = 0; i < comp.wars.Count; i++)
            {
                War w = comp.wars[i];
                lines.Add($"war #{i}: id {w.id}, {w.factionA} {w.nameA} / {w.factionB} {w.nameB}, start {w.startTicks}, ended {w.ended} {w.endTicks}, score {w.score}, battles {w.battles}, "
                    + $"cause {w.cause}, ancient {w.ancient}, entry {w.chronicleId}, arms {w.armsA} {w.armsB} {w.armsNotedA} {w.armsNotedB} {w.armsBoth}");
            }
            foreach ((Faction x, Faction y) in DiplomaticPairs(comp))
                lines.Add($"relation {x.Name}/{y.Name}: {x.GoodwillWith(y)} {x.RelationKindWith(y)}, back {y.GoodwillWith(x)} {y.RelationKindWith(x)}");
            for (int i = 0; i < comp.factionStates.Count; i++)
            {
                FactionState fs = comp.factionStates[i];
                lines.Add($"state #{i} {fs.factionId}: weariness {fs.warWeariness}, grudges {string.Join("; ", fs.grievances.Select(g => $"{g.otherFactionId} {g.amount} {g.reason} {g.sinceTicks}"))}");
            }
            foreach (WorldParty p in WorldParty.All)
                if (!p.Destroyed) lines.Add($"party {p.ID}: to {p.destinationId}, {p.phase}, camp {p.siegeFactionId} until {p.siegeUntilTick}");
            for (int i = 0; i < comp.hires.Count; i++) lines.Add($"hire #{i}: id {comp.hires[i].id}, active {comp.hires[i].Active}");
            for (int i = 0; i < comp.bounties.Count; i++) lines.Add($"bounty #{i}: id {comp.bounties[i].id}");
            lines.Add($"clients: {string.Join(" ", comp.clientFactionIds)}, {comp.tributaries.Count} tributaries");
            lines.Add($"chronicle: {comp.chronicle.entries.Count} entries, last {ChronicleMark()}, id sum {comp.chronicle.entries.Sum(e => (long)e.id)}");
            lines.Add($"legends: {comp.legends.Count} records, next {comp.nextLegendId}, id sum {comp.legends.Sum(r => (long)r.id)}");
            return lines;
        }

        private static WarEndAside SnapWarEndFixture(LivingWorldComponent comp, Faction a, Faction b) => new WarEndAside
        {
            comp = comp,
            a = a,
            b = b,
            stamp = StampWarEndWorld(comp),
            wars = comp.wars.Select(w => (w, w.ended, w.endTicks)).ToList(),
            relations = DiplomaticPairs(comp).Select(p => (p.x, p.y, p.x.GoodwillWith(p.y), p.x.RelationKindWith(p.y))).ToList(),
            states = comp.factionStates.Select(fs => (fs, fs.warWeariness, fs.grievances.Select(g => (g, g.amount, g.reason)).ToList())).ToList(),
            bands = WorldParty.All.Select(p => (p, p.destinationId, p.siegeFactionId)).ToList(),
            hires = comp.hires.ToList(),
            bounties = comp.bounties.ToList(),
            legends = comp.legends.ToList(),
            nextLegendId = comp.nextLegendId,
            chronicle = comp.chronicle.Snapshot(),
        };

        /// <summary>Goodwill and kind together: vanilla's kind only turns at -75, 0 and 75 and holds in between, so a new kind goes by its threshold.</summary>
        private static void PutRelation(Faction x, Faction y, int goodwill, FactionRelationKind kind)
        {
            void To(int value) => x.TryAffectGoodwillWith(y, value - x.GoodwillWith(y), canSendMessage: false, canSendHostilityLetter: false);
            if (x.RelationKindWith(y) != kind) To(kind == FactionRelationKind.Hostile ? -100 : kind == FactionRelationKind.Ally ? 100 : 0);
            To(goodwill);
        }

        /// <summary>Puts the pair at peace with nothing in its way: wars, bands, camps and contracts leave the world until the restore. A case
        /// that runs the reconciliation keeps the wars of hostile pairs, which it would otherwise declare anew.</summary>
        private static string StageWarEndFixture(WarEndAside aside, bool reconciles)
        {
            LivingWorldComponent comp = aside.comp;
            Faction a = aside.a, b = aside.b;
            bool Fought(War w)
            {
                Faction x = comp.FactionById(w.factionA), y = comp.FactionById(w.factionB);
                return x != null && y != null && !x.defeated && !y.defeated && x.HostileTo(y);
            }
            // The pair's past ends go too: the redeclare window must only see the case's own war.
            int wars = comp.wars.RemoveAll(w => w.Between(a.loadID, b.loadID) || (w.Active && !(reconciles && Fought(w)))
                || (!w.Active && (w.Involves(a.loadID) || w.Involves(b.loadID)))); // nor a people's rest after a faded-out war
            int camps = 0, marches = 0;
            foreach (WorldParty p in WorldParty.All)
            {
                if (CampsAgainst(p, a, b)) { p.siegeFactionId = -1; camps++; }
                if (MarchesBetween(p, a, b)) { p.destinationId = -1; marches++; }
            }
            int contracts = comp.hires.RemoveAll(c => (c.hirerId == a.loadID && c.enemyId == b.loadID) || (c.hirerId == b.loadID && c.enemyId == a.loadID))
                + comp.bounties.RemoveAll(c => (c.posterId == a.loadID && c.factionId == b.loadID) || (c.posterId == b.loadID && c.factionId == a.loadID));
            PutRelation(a, b, 5, FactionRelationKind.Neutral);
            comp.StateFor(a).warWeariness = 0f; // a worn-out side never declares
            comp.StateFor(b).warWeariness = 0f;
            return $"{wars} war(s), {camps} camp(s), {marches} marching band(s), {contracts} contract(s) aside";
        }

        /// <summary>Gives the world back as the case found it and proves it: every line of the stamp that changed is a problem of its own.</summary>
        private static List<string> RestoreWarEndFixture(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            foreach ((Faction x, Faction y, int goodwill, FactionRelationKind kind) in aside.relations)
                if (x.GoodwillWith(y) != goodwill || x.RelationKindWith(y) != kind) PutRelation(x, y, goodwill, kind);
            foreach (var (state, weariness, grudges) in aside.states)
            {
                state.warWeariness = weariness;
                state.grievances.Clear();
                foreach ((Grievance grudge, float amount, string reason) in grudges)
                {
                    grudge.amount = amount;
                    grudge.reason = reason;
                    state.grievances.Add(grudge);
                }
            }
            comp.wars.Clear();
            foreach ((War war, bool ended, int endTicks) in aside.wars)
            {
                war.ended = ended;
                war.endTicks = endTicks;
                comp.wars.Add(war);
            }
            foreach ((WorldParty party, int destinationId, int siegeFactionId) in aside.bands)
            {
                party.destinationId = destinationId;
                party.siegeFactionId = siegeFactionId;
            }
            comp.hires.Clear();
            comp.hires.AddRange(aside.hires);
            comp.bounties.Clear();
            comp.bounties.AddRange(aside.bounties);
            comp.legends.Clear();
            comp.legends.AddRange(aside.legends);
            comp.nextLegendId = aside.nextLegendId;
            comp.chronicle.Restore(aside.chronicle);
            List<string> now = StampWarEndWorld(comp);
            return aside.stamp.Except(now).Select(l => $"not given back: {l}").Concat(now.Except(aside.stamp).Select(l => $"left behind: {l}")).ToList();
        }

        /// <summary>One war-end case on a pair of its own: the fixture picks the pair, puts what is in its way aside and proves the
        /// restore. Only a world without two diplomatic factions skips the case, loudly.</summary>
        private static IEnumerable<string> RunWarEndFixture(string caseName, Func<WarEndAside, IEnumerable<string>> body, bool townsBothSides = false, bool reconciles = false)
        {
            LivingWorldComponent comp = hComp;
            if (comp == null) yield break;
            if (!PickWarEndPair(comp, townsBothSides, out Faction a, out Faction b, out string why))
            {
                warEndFixtureSkipped++;
                Log.Message($"[LivingWorld:test] {caseName}: SKIP, {why}");
                yield break;
            }
            string origin = CalmPair(comp, a, b) ? "calm" : "made";
            WarEndAside aside = SnapWarEndFixture(comp, a, b);
            List<string> tail = new List<string>();
            int found = 0;
            try
            {
                string put = StageWarEndFixture(aside, reconciles);
                Log.Message($"[LivingWorld:test] {caseName}: fixture pair {a.Name} and {b.Name} ({origin}; {put})");
                if (a.RelationKindWith(b) != FactionRelationKind.Neutral || a.GoodwillWith(b) != 5)
                {
                    found++;
                    yield return $"{caseName}: fixture: {a.Name} and {b.Name} would not go to peace ({a.GoodwillWith(b)} {a.RelationKindWith(b)})";
                }
                else
                    foreach (string p in body(aside))
                    {
                        found++;
                        yield return p;
                    }
            }
            finally
            {
                tail.AddRange(RestoreWarEndFixture(aside));
            }
            foreach (string p in tail) yield return $"{caseName}: fixture: {p}";
            warEndFixtureRan++;
            Log.Message($"[LivingWorld:test] {caseName}: done ({found + tail.Count} problems)");
        }

        /// <summary>The plan fails when every war-end case skipped: the world really offered no pair for them.</summary>
        private static IEnumerable<string> WarEndFixtureFinal()
        {
            if (warEndFixtureRan + warEndFixtureSkipped == 0)
            {
                yield return "war-end fixtures: no war-ending case ran or skipped";
                yield break;
            }
            if (warEndFixtureRan == 0)
                yield return $"war-end: all {warEndFixtureSkipped} war-ending cases skipped: the world really offered no pair for them";
            else if (warEndFixtureSkipped > 0)
                Log.Message($"[LivingWorld:test] war-end: {warEndFixtureRan} cases ran, {warEndFixtureSkipped} skipped");
        }

        /// <summary>LIVINGWORLD_WAR_END_FIXTURE=1: every diplomatic pair carries a war that just ended, the world the
        /// redeclare window then blocks — the fixture cases must bring their own pair past it.</summary>
        private static void StageEveryPairWarEnd(LivingWorldComponent comp)
        {
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_WAR_END_FIXTURE") != "1") return;
            var facs = new List<Faction>();
            foreach (FactionState fs in comp.livingStates)
            {
                Faction f = fs.faction;
                if (f == null || !Diplomacy.Diplomatic(f) || Tributaries.IsClient(f)) continue;
                if (!facs.Contains(f)) facs.Add(f);
            }
            int made = 0;
            for (int i = 0; i < facs.Count; i++)
                for (int j = i + 1; j < facs.Count; j++)
                {
                    comp.wars.Add(new War
                    {
                        id = comp.NextId(),
                        factionA = facs[i].loadID,
                        factionB = facs[j].loadID,
                        nameA = facs[i].Name,
                        nameB = facs[j].Name,
                        startTicks = SimClock.Now - GenDate.TicksPerDay,
                        endTicks = SimClock.Now,
                        ended = true,
                    });
                    made++;
                }
            Log.Message($"[LivingWorld:test] war-end fixture: LIVINGWORLD_WAR_END_FIXTURE staged {made} just-ended wars over {facs.Count} factions");
        }

        private static IEnumerable<string> WarEndRecords() => RunWarEndFixture("war-end", WarEndRecordsBody, reconciles: true);

        private static IEnumerable<string> WarEndRecordsBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            Faction a = aside.a, b = aside.b;
            int mark = ChronicleMark();
            War w = Diplomacy.StartWar(comp, a, b, "war-end test", ancient: false, announce: false);
            if (w == null)
            {
                yield return "war-end: the fixture war could not start";
                yield break;
            }
            w.factionB = -2; // a side the world no longer knows: the daily reconciliation's defeat path ends the war
            Diplomacy.DailyStep(comp, 0f);
            if (!w.ended)
            {
                yield return "war-end: a vanished side did not end the war";
                yield break;
            }
            List<ChronicleEntry> ends = EntriesSince(mark, LWChronicleDefOf.LW_WarEnded).Where(e => e.factionA == a.loadID).ToList();
            if (ends.Count != 1) yield return $"war-end: the defeat path wrote {ends.Count} war-end entries, expected exactly 1";

            mark = ChronicleMark();
            War w2 = Diplomacy.StartWar(comp, a, b, "war-end test", ancient: false, announce: false);
            if (w2 == null)
            {
                yield return "war-end: the peace fixture war could not start";
                yield break;
            }
            Diplomacy.MakePeace(comp, a, b);
            if (!w2.ended) yield return "war-end: peace did not end the war";
            List<ChronicleEntry> peace = EntriesSince(mark, LWChronicleDefOf.LW_PeaceMade).Where(e => e.factionA == a.loadID && e.factionB == b.loadID).ToList();
            List<ChronicleEntry> extra = EntriesSince(mark, LWChronicleDefOf.LW_WarEnded).Where(e => e.factionA == a.loadID && e.factionB == b.loadID).ToList();
            if (peace.Count != 1 || extra.Count != 0)
                yield return $"war-end: peace wrote {peace.Count} peace + {extra.Count} war-end entries, expected 1 + 0";
        }

        /// <summary>The war-end entry ends with one sentence from what the record holds: the towns taken with the length;
        /// with no town and no envoy it stays the plain text.</summary>
        private static IEnumerable<string> WarEndSentence() => RunWarEndFixture("war-end-sentence", WarEndSentenceBody, townsBothSides: true, reconciles: true);

        private static IEnumerable<string> WarEndSentenceBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            Faction a = aside.a, b = aside.b;
            string townKey = "LW_WarEnd_Sentence_Took";
            // (a) A war that took a town: the end entry names the taker, the town and the length.
            War w = Diplomacy.StartWar(comp, a, b, "war-end-sentence test", ancient: false, announce: true);
            if (w == null) { yield return "war-end-sentence: the town fixture war could not start"; yield break; }
            ChronicleEntry cap = comp.chronicle.Record(LWChronicleDefOf.LW_SettlementCaptured, "capture", a, b, causeId: w.chronicleId);
            cap.placeName = "Test Town";
            int mark = ChronicleMark();
            Diplomacy.EndWar(w, "LW_WarEnd_Relations".Translate().Resolve());
            List<ChronicleEntry> ends = EntriesSince(mark, LWChronicleDefOf.LW_WarEnded).Where(e => e.factionA == a.loadID && e.factionB == b.loadID).ToList();
            if (ends.Count != 1) { yield return $"war-end-sentence: the town end wrote {ends.Count} entries, expected 1"; yield break; }
            // A war as long as only a generated past has them: its length goes into other texts, which colour it themselves.
            string longWar = new War { startTicks = -GenDate.TicksPerYear }.DurationText(int.MaxValue);
            if (longWar.Contains('<')) yield return $"war-end-sentence: the length of a long war comes coloured: '{longWar}'";
            string took = townKey.Translate("Test Town", w.DurationText(w.endTicks, shortForm: false)).Resolve();
            if (!ends[0].text.EndsWith(took, StringComparison.Ordinal))
                yield return $"war-end-sentence: the town end does not end with '{took}': '{ends[0].text}'";

            // (b) A war with no town and no envoy: the entry keeps its plain text, no sentence added.
            War quiet = Diplomacy.StartWar(comp, a, b, "war-end-sentence test", ancient: false, announce: true);
            if (quiet == null) { yield return "war-end-sentence: the quiet fixture war could not start"; yield break; }
            mark = ChronicleMark();
            Diplomacy.EndWar(quiet, "LW_WarEnd_Relations".Translate().Resolve());
            ends = EntriesSince(mark, LWChronicleDefOf.LW_WarEnded).Where(e => e.factionA == a.loadID && e.factionB == b.loadID).ToList();
            if (ends.Count != 1) { yield return $"war-end-sentence: the quiet end wrote {ends.Count} entries, expected 1"; yield break; }
            string plain = LWChronicleDefOf.LW_WarEnded.text.Formatted(a.Name.Named("A"), b.Name.Named("B"), "LW_WarEnd_Relations".Translate().Resolve().Named("REASON")).Resolve();
            if (ends[0].text != plain)
                yield return $"war-end-sentence: the quiet end added a sentence: '{ends[0].text}'";
        }

        private static IEnumerable<string> StalemateWars() => RunWarEndFixture("stalemate", StalemateWarsBody);

        private static IEnumerable<string> StalemateWarsBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            LivingWorldTuningDef t = Tuning.T;
            object daysBox = t == null ? null : t.GetType().GetField("warStalemateDays")?.GetValue(t);
            object cooldownBox = t == null ? null : t.GetType().GetField("warRedeclareDays")?.GetValue(t);
            int days = daysBox is int d ? d : 0, cooldown = cooldownBox is int c ? c : 0;
            Faction a = aside.a, b = aside.b;
            System.Reflection.MethodInfo consider = typeof(Diplomacy).GetMethod("ConsiderWar", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            FactionState sx = comp.StateFor(a), sy = comp.StateFor(b);
            if (consider == null || sx == null || sy == null)
            {
                yield return "stalemate: skipped, no ConsiderWar to test the declaration engine with";
                yield break;
            }
            War w = Diplomacy.StartWar(comp, a, b, "stalemate test", ancient: false, announce: false);
            if (w == null)
            {
                yield return "stalemate: the fixture war could not start";
                yield break;
            }
            Diplomacy.MakePeace(comp, a, b);
            if (!w.ended)
            {
                yield return "stalemate: the fixture war did not end";
                yield break;
            }
            // The declaration engine keeps the pair apart while the last war is fresh; a forced DeclareWar is the test's tool.
            // The pace makes the declaration certain for any ruler: only the cooldown can hold it back.
            if (cooldown > 0)
            {
                consider.Invoke(null, new object[] { comp, sx, sy, 100000f });
                War fresh = Diplomacy.ActiveWar(comp, a, b);
                if (fresh != null) Diplomacy.EndWar(fresh, null);
                foreach (War old in comp.wars)
                    if (!old.Active && old.Between(a.loadID, b.loadID))
                        old.endTicks = (int)(SimClock.Now - (long)(cooldown + 1) * GenDate.TicksPerDay);
                consider.Invoke(null, new object[] { comp, sx, sy, 100000f });
                War allowed = Diplomacy.ActiveWar(comp, a, b);
                if (allowed == null) yield return "stalemate: the declaration engine declined for this pair once the cooldown passed";
                else
                {
                    if (fresh != null) yield return "stalemate: the pair declared war again inside the cooldown";
                    Diplomacy.EndWar(allowed, null);
                }
            }
            if (daysBox == null || cooldownBox == null)
            {
                yield return "stalemate: the build has no war-stalemate tuning (bloodless wars never end)";
                yield break;
            }
            int mark = ChronicleMark();
            War aged = Diplomacy.StartWar(comp, a, b, "stalemate test", ancient: false, announce: false);
            if (aged == null)
            {
                yield return "stalemate: the aged fixture war could not start";
                yield break;
            }
            aged.startTicks = (int)(SimClock.Now - (long)(days + 1) * GenDate.TicksPerDay);
            System.Reflection.MethodInfo sweep = typeof(Diplomacy).GetMethod("StalematePeace", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (sweep == null)
            {
                yield return "stalemate: the build has no StalematePeace (bloodless wars never end)";
                yield break;
            }
            sweep.Invoke(null, new object[] { comp });
            if (!aged.ended) yield return "stalemate: a bloodless war past its days is still active";
            List<ChronicleEntry> peace = EntriesSince(mark, LWChronicleDefOf.LW_PeaceMade).Where(e => e.factionA == a.loadID && e.factionB == b.loadID).ToList();
            List<ChronicleEntry> extra = EntriesSince(mark, LWChronicleDefOf.LW_WarEnded).Where(e => e.factionA == a.loadID && e.factionB == b.loadID).ToList();
            if (peace.Count != 1 || extra.Count != 0)
                yield return $"stalemate: the auto peace wrote {peace.Count} peace + {extra.Count} war-end entries, expected 1 + 0";
        }

        // ---- Sweep exclusions, retries and the cooldown's own paths -------------------------------------------------

        /// <summary>Days of tuning behind the fixtures below (0 when the build has none): the sweep and the cooldown read it.</summary>
        private static int TuningDays(string field)
        {
            LivingWorldTuningDef t = Tuning.T;
            object box = t == null ? null : t.GetType().GetField(field)?.GetValue(t);
            return box is int n ? n : 0;
        }

        /// <summary>Sweep until the war ends or the attempts run out (one war ends per daily step); a people's rest after an ended war (<c>warStalemateRestDays</c>) passes before each.</summary>
        private static void SweepUntil(LivingWorldComponent comp, War w, int attempts)
        {
            long rested = SimClock.Now - (long)(TuningDays("warStalemateRestDays") + 1) * GenDate.TicksPerDay;
            for (int i = 0; i < attempts && w.Active; i++)
            {
                foreach (War x in comp.wars)
                    if (Diplomacy.FadedOut(x, TuningDays("warStalemateDays")) && x.endTicks > rested) x.endTicks = (int)rested;
                Diplomacy.StalematePeace(comp);
            }
        }

        /// <summary>A permanent-enemy war can never be peaced and must not block the wars behind it: the younger stalemate ends.
        /// The daily reconciliation closes it without an entry or a legend.</summary>
        private static IEnumerable<string> StalematePirates() => RunWarEndFixture("stalemate-pirate", StalematePiratesBody, reconciles: true);

        private static IEnumerable<string> StalematePiratesBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            int days = TuningDays("warStalemateDays");
            if (days <= 0) { yield return "stalemate-pirate: the build has no war-stalemate tuning"; yield break; }
            Faction pirates = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f != null && f.def.permanentEnemy && !f.defeated);
            if (pirates == null) { yield return "stalemate-pirate: skipped, the world has no permanent enemy"; yield break; }
            Faction a = aside.a, b = aside.b;
            War young = Diplomacy.StartWar(comp, a, b, "stalemate-pirate test", ancient: false, announce: false);
            War old = Diplomacy.StartWar(comp, a, pirates, "stalemate-pirate test", ancient: false, announce: false);
            if (young == null || old == null) { yield return "stalemate-pirate: the fixture wars could not start"; yield break; }
            young.startTicks = (int)(SimClock.Now - (long)(days + 1) * GenDate.TicksPerDay);
            old.startTicks = (int)(SimClock.Now - 2L * (days + 1) * GenDate.TicksPerDay);
            // The pirate war is older and unpeaceable (vanilla never lifts the hostility): the sweep must leave it out
            // and end the younger war.
            SweepUntil(comp, young, 60);
            if (young.Active) yield return "stalemate-pirate: the younger war never ended behind the unpeaceable older one";
            if (!old.Active) yield return "stalemate-pirate: the sweep ended the pirate war it cannot make peace";
            old.startTicks = (int)(SimClock.Now - (long)(Tuning.T.legendWarYears + 1) * GenDate.TicksPerYear);
            int mark = ChronicleMark(), legends = comp.nextLegendId;
            Diplomacy.DailyStep(comp, 0f);
            if (old.Active) yield return "stalemate-pirate: the daily reconciliation left the pirate war open";
            if (!a.HostileTo(pirates)) yield return "stalemate-pirate: closing the record made peace with the pirates";
            int told = EntriesSince(mark, LWChronicleDefOf.LW_WarEnded).Concat(EntriesSince(mark, LWChronicleDefOf.LW_PeaceMade)).Count(e => e.Concerns(pirates));
            if (told != 0 || comp.legends.Exists(l => l.id >= legends && l.kind == LegendKind.War && (l.factionA == pirates.loadID || l.factionB == pirates.loadID)))
                yield return $"stalemate-pirate: the closed pirate war was told ({told} entries, or a legend)";
        }

        /// <summary>A band already marching at the other side's town means the war is being fought: it does not end.</summary>
        private static IEnumerable<string> StalemateMarch() => RunWarEndFixture("stalemate-march", StalemateMarchBody, townsBothSides: true);

        private static IEnumerable<string> StalemateMarchBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            int days = TuningDays("warStalemateDays");
            if (days <= 0) { yield return "stalemate-march: the build has no war-stalemate tuning"; yield break; }
            Faction a = aside.a, b = aside.b;
            // The fixture pair holds a town on each side: the band marches from one to the other.
            CompSettlementLife from = null, town = null;
            foreach (CompSettlementLife s in comp.StateFor(a).settlements)
                if (s.Active && s.Settlement.Spawned && !s.Settlement.Destroyed) { from = s; break; }
            foreach (CompSettlementLife s in comp.StateFor(b).settlements)
                if (s.Active && s.Settlement.Spawned && !s.Settlement.Destroyed) { town = s; break; }
            WorldParty band = null;
            try
            {
                War w = Diplomacy.StartWar(comp, a, b, "stalemate-march test", ancient: false, announce: false);
                if (w == null) { yield return "stalemate-march: the fixture war could not start"; yield break; }
                w.startTicks = (int)(SimClock.Now - (long)(days + 1) * GenDate.TicksPerDay);
                band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, a, from.Settlement, town.Settlement);
                if (band == null || band.phase != PartyPhase.Outbound || !(band.Destination is Settlement dest) || dest.Faction != b)
                {
                    yield return "stalemate-march: the staged band is not marching at the other side";
                    yield break;
                }
                int mark = ChronicleMark();
                SweepUntil(comp, w, 5);
                if (!w.Active) yield return "stalemate-march: a band marching at the town did not keep the war from ending";
                List<ChronicleEntry> peace = EntriesSince(mark, LWChronicleDefOf.LW_PeaceMade).Where(e => e.factionA == a.loadID && e.factionB == b.loadID).ToList();
                if (peace.Count != 0) yield return $"stalemate-march: the march wrote {peace.Count} peace entries, expected 0";
                band.Disband();
                band = null;
                SweepUntil(comp, w, 60);
                if (w.Active) yield return "stalemate-march: the war never ended once the band left";
            }
            finally
            {
                if (band != null && !band.Destroyed) band.Disband();
            }
        }

        /// <summary>A reconciliation end can spend the last ID: the sweep must leave the aged war alone instead of throwing.</summary>
        private static IEnumerable<string> StalemateLastId() => RunWarEndFixture("stalemate-lastid", StalemateLastIdBody, reconciles: true);

        private static IEnumerable<string> StalemateLastIdBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            int days = TuningDays("warStalemateDays");
            if (days <= 0) { yield return "stalemate-lastid: the build has no war-stalemate tuning"; yield break; }
            Faction a = aside.a, b = aside.b;
            System.Reflection.MethodInfo reconcile = typeof(Diplomacy).GetMethod("Reconcile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            System.Reflection.MethodInfo sweep = typeof(Diplomacy).GetMethod("StalematePeace", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            System.Reflection.FieldInfo nextId = AccessTools.DeclaredField(typeof(LivingWorldComponent), "nextId");
            if (reconcile == null || sweep == null || nextId == null)
            {
                yield return "stalemate-lastid: skipped, no Reconcile/StalematePeace/nextId to test";
                yield break;
            }
            Faction spare = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f != null && f != a && !f.defeated);
            if (spare == null) { yield return "stalemate-lastid: skipped, no second faction to stage the reconciliation war"; yield break; }
            int savedId = (int)nextId.GetValue(comp);
            try
            {
                PutRelation(a, b, -100, FactionRelationKind.Hostile);
                if (!a.HostileTo(b)) { yield return "stalemate-lastid: vanilla refuses the hostility flip"; yield break; }
                int gwHeld = a.GoodwillWith(b); // the sweep must leave this where the test put it
                War aged = Diplomacy.StartWar(comp, a, b, "stalemate-lastid test", ancient: false, announce: false);
                War ended = Diplomacy.StartWar(comp, a, spare, "stalemate-lastid test", ancient: false, announce: false);
                if (aged == null || ended == null) { yield return "stalemate-lastid: the fixture wars could not start"; yield break; }
                aged.startTicks = (int)(SimClock.Now - (long)(days + 1) * GenDate.TicksPerDay);
                // The reconciliation's defeat path ends the second war; every other war the pass ends spends an ID first.
                ended.factionB = -2;
                int spends = 0;
                foreach (War w in comp.wars)
                {
                    if (!w.Active || w == aged || w == ended) continue;
                    Faction x = comp.FactionById(w.factionA), y = comp.FactionById(w.factionB);
                    if (x == null || y == null || x.defeated || y.defeated || !x.HostileTo(y)) spends++;
                }
                // One ID for the fixture's end, one per other end the pass makes: the sweep then has none to record with.
                nextId.SetValue(comp, int.MaxValue - 1 - spends);
                Exception failure = null;
                try { reconcile.Invoke(null, new object[] { comp }); }
                catch (System.Reflection.TargetInvocationException ex) { failure = ex.InnerException ?? ex; }
                if (failure != null) { yield return $"stalemate-lastid: the reconciliation pass threw: {failure.Message}"; yield break; }
                if (!ended.ended || comp.IdHighWater != int.MaxValue)
                {
                    yield return "stalemate-lastid: the reconciliation end did not spend the last ID";
                    yield break;
                }
                failure = null;
                try { sweep.Invoke(null, new object[] { comp }); }
                catch (System.Reflection.TargetInvocationException ex) { failure = ex.InnerException ?? ex; }
                if (failure != null) { yield return $"stalemate-lastid: the sweep threw on the exhausted allocator: {failure.Message}"; yield break; }
                if (!aged.Active) yield return "stalemate-lastid: the sweep ended the aged war without an ID to record the peace";
                if (a.GoodwillWith(b) != gwHeld) yield return "stalemate-lastid: the sweep moved the goodwill of a war it could not record";
            }
            finally
            {
                nextId.SetValue(comp, savedId);
            }
        }

        /// <summary>The re-declare window covers every announced-war path, not only ConsiderWar.</summary>
        private static IEnumerable<string> RedeclarePaths() => RunWarEndFixture("redeclare", RedeclarePathsBody, townsBothSides: true, reconciles: true);

        private static IEnumerable<string> RedeclarePathsBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            int cooldown = TuningDays("warRedeclareDays");
            if (cooldown <= 0) { yield return "redeclare: the build has no war-redeclare tuning"; yield break; }
            System.Reflection.MethodInfo reconcile = typeof(Diplomacy).GetMethod("Reconcile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            if (reconcile == null) { yield return "redeclare: skipped, no Reconcile to test"; yield break; }
            Faction a = aside.a, b = aside.b;
            FactionState sx = comp.StateFor(a), sy = comp.StateFor(b);
            if (sx == null || sy == null) { yield return "redeclare: the pair has no faction state"; yield break; }
            // (a) The reconciliation's live declaration obeys the cooldown: a recent end keeps a hostile pair unrecorded.
            War w = Diplomacy.StartWar(comp, a, b, "redeclare test", ancient: false, announce: false);
            if (w == null) { yield return "redeclare: the fixture war could not start"; yield break; }
            Diplomacy.MakePeace(comp, a, b);
            if (!w.ended) { yield return "redeclare: the fixture war did not end"; yield break; }
            a.TryAffectGoodwillWith(b, a.GoodwillToMakeHostile(b), canSendMessage: false, canSendHostilityLetter: false);
            if (!a.HostileTo(b)) { yield return "redeclare: the pair would not turn hostile again"; yield break; }
            reconcile.Invoke(null, new object[] { comp });
            War declared = Diplomacy.ActiveWar(comp, a, b);
            if (declared != null)
            {
                yield return "redeclare: the reconciliation declared war inside the cooldown";
                yield break;
            }
            // (b) PairDay's relation-threshold escalation obeys the same cooldown; aged out, the same path can declare.
            // The other wars go (the reconciliation is done with them): a side in two wars never declares, which would pass for the cooldown.
            comp.wars.RemoveAll(x => x.Active);
            const int Tries = 1000; // the least warlike pair declares about once in 75 tries at this pace
            for (int i = 0; i < Tries; i++)
            {
                a.TryAffectGoodwillWith(b, -74 - a.GoodwillWith(b), canSendMessage: false, canSendHostilityLetter: false);
                Diplomacy.PairDay(comp, sx, sy, 10f);
                if (Diplomacy.ActiveWar(comp, a, b) != null) { yield return "redeclare: PairDay declared war inside the cooldown"; yield break; }
            }
            foreach (War old in comp.wars)
                if (!old.Active && old.Between(a.loadID, b.loadID))
                    old.endTicks = (int)(SimClock.Now - (long)(cooldown + 1) * GenDate.TicksPerDay);
            bool allowed = false;
            for (int i = 0; i < Tries && !allowed; i++)
            {
                a.TryAffectGoodwillWith(b, -74 - a.GoodwillWith(b), canSendMessage: false, canSendHostilityLetter: false);
                Diplomacy.PairDay(comp, sx, sy, 10f);
                allowed = Diplomacy.ActiveWar(comp, a, b) != null;
            }
            if (!allowed) yield return $"redeclare: the pair never crossed into war in {Tries} tries once the window passed";
        }

        /// <summary>Alliance-join wars, former clients' wars and reconquest wars stay out of the sweep.</summary>
        private static IEnumerable<string> SweepExclusions() => RunWarEndFixture("sweep-exclusions", SweepExclusionsBody);

        private static IEnumerable<string> SweepExclusionsBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            int days = TuningDays("warStalemateDays");
            if (days <= 0) { yield return "sweep-exclusions: the build has no war-stalemate tuning"; yield break; }
            Faction a = aside.a, b = aside.b;
            int aged = (int)(SimClock.Now - (long)(days + 1) * GenDate.TicksPerDay);
            List<TributaryRecord> records = new List<TributaryRecord>();
            try
            {
                War join = Diplomacy.StartWar(comp, a, b, "LW_WarCause_Alliance".Translate(b.Name).Resolve(), ancient: false, announce: false);
                if (join == null) { yield return "sweep-exclusions: the join fixture could not start"; yield break; }
                join.causeKind = WarCauseKind.Legacy;
                join.startTicks = aged;
                SweepUntil(comp, join, 5);
                if (!join.Active) yield return "sweep-exclusions: the sweep ended an alliance-join war";
                Diplomacy.EndWar(join, null);

                comp.clientFactionIds.Add(a.loadID);
                War client = Diplomacy.StartWar(comp, a, b, "sweep-exclusion test", ancient: false, announce: false);
                if (client == null) { yield return "sweep-exclusions: the client fixture could not start"; yield break; }
                client.startTicks = aged;
                SweepUntil(comp, client, 5);
                if (!client.Active) yield return "sweep-exclusions: the sweep ended a former client's war";
                Diplomacy.EndWar(client, null);
                comp.clientFactionIds.Remove(a.loadID);

                War recon = Diplomacy.StartWar(comp, a, b, "LW_WarCause_Reconquest".Translate("Test Town").Resolve(), ancient: false, announce: false);
                if (recon == null) { yield return "sweep-exclusions: the reconquest fixture could not start"; yield break; }
                recon.causeKind = WarCauseKind.Legacy;
                recon.startTicks = aged;
                SweepUntil(comp, recon, 5);
                if (!recon.Active) yield return "sweep-exclusions: the sweep ended a reconquest war";
                Diplomacy.EndWar(recon, null);

                War pointed = Diplomacy.StartWar(comp, a, b, "sweep-exclusion test", ancient: false, announce: false);
                if (pointed == null) { yield return "sweep-exclusions: the pointed fixture could not start"; yield break; }
                pointed.startTicks = aged;
                TributaryRecord rec = new TributaryRecord { state = TributaryState.Released, townName = "Test Town", reconquestWarId = pointed.id };
                comp.tributaries.Add(rec);
                records.Add(rec);
                SweepUntil(comp, pointed, 5);
                if (!pointed.Active) yield return "sweep-exclusions: the sweep ended a war a tributary record claims as its reconquest";
            }
            finally
            {
                foreach (TributaryRecord r in records) comp.tributaries.Remove(r);
                comp.clientFactionIds.Remove(a.loadID); // the fixture's pair never was a client
            }
        }

        /// <summary>Ancient wars write their end entry in the live era only.</summary>
        private static IEnumerable<string> AncientWarEnds() => RunWarEndFixture("ancient-ends", AncientWarEndsBody, reconciles: true);

        private static IEnumerable<string> AncientWarEndsBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            System.Reflection.MethodInfo reconcile = typeof(Diplomacy).GetMethod("Reconcile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            if (reconcile == null) { yield return "ancient-ends: skipped, no Reconcile to test"; yield break; }
            Faction a = aside.a, b = aside.b;
            War defeat = Diplomacy.StartWar(comp, a, b, "ancient test", ancient: true, announce: false);
            if (defeat == null) { yield return "ancient-ends: the defeat fixture could not start"; yield break; }
            defeat.factionB = -2; // a side the world no longer knows: the reconciliation's defeat path ends the war
            int mark = ChronicleMark();
            reconcile.Invoke(null, new object[] { comp });
            if (!defeat.ended) { yield return "ancient-ends: a vanished side did not end the ancient war"; yield break; }
            List<ChronicleEntry> ends = EntriesSince(mark, LWChronicleDefOf.LW_WarEnded).Where(e => e.factionA == a.loadID).ToList();
            if (ends.Count != 1) yield return $"ancient-ends: the ancient defeat path wrote {ends.Count} war-end entries, expected 1";

            War relations = Diplomacy.StartWar(comp, a, b, "ancient test", ancient: true, announce: false);
            if (relations == null) { yield return "ancient-ends: the relations fixture could not start"; yield break; }
            mark = ChronicleMark();
            reconcile.Invoke(null, new object[] { comp });
            if (!relations.ended) { yield return "ancient-ends: calm relations did not end the ancient war"; yield break; }
            ends = EntriesSince(mark, LWChronicleDefOf.LW_WarEnded).Where(e => e.factionA == a.loadID && e.factionB == b.loadID).ToList();
            if (ends.Count != 1) yield return $"ancient-ends: the ancient relations path wrote {ends.Count} war-end entries, expected 1";
        }

        /// <summary>With duplicate active records for a pair, the sweep ends the record it picked, not the first it finds.</summary>
        private static IEnumerable<string> DuplicateRecords() => RunWarEndFixture("duplicate", DuplicateRecordsBody);

        private static IEnumerable<string> DuplicateRecordsBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            int days = TuningDays("warStalemateDays");
            if (days <= 0) { yield return "duplicate: the build has no war-stalemate tuning"; yield break; }
            Faction a = aside.a, b = aside.b;
            int aged = (int)(SimClock.Now - (long)(days + 1) * GenDate.TicksPerDay);
            War first = Diplomacy.StartWar(comp, a, b, "duplicate test", ancient: false, announce: false);
            War second = Diplomacy.StartWar(comp, a, b, "duplicate test", ancient: false, announce: false);
            if (first == null || second == null) { yield return "duplicate: the fixtures could not start"; yield break; }
            first.startTicks = aged;
            second.startTicks = (int)(aged - GenDate.TicksPerDay); // the second-added record is the older one
            SweepUntil(comp, second, 60);
            if (second.Active) yield return "duplicate: the sweep never ended the oldest duplicate record";
            if (!first.Active) yield return "duplicate: the sweep ended the younger duplicate too (one war per step)";
        }

        /// <summary>A zero-battle war the player called to arms stays out of the sweep: only the player may end it.</summary>
        private static IEnumerable<string> StalematePlayerCall() => RunWarEndFixture("stalemate-playercall", StalematePlayerCallBody);

        private static IEnumerable<string> StalematePlayerCallBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            int days = TuningDays("warStalemateDays");
            if (days <= 0) { yield return "stalemate-playercall: the build has no war-stalemate tuning"; yield break; }
            Faction a = aside.a, b = aside.b;
            War w = Diplomacy.DeclareWar(comp, a, b, "LW_WarCause_PlayerCall".Translate(Faction.OfPlayer.Name).Resolve(), idsForCaller: 1, causeKind: WarCauseKind.PlayerCall);
            if (w == null) { yield return "stalemate-playercall: the call-to-arms war could not start"; yield break; }
            w.startTicks = (int)(SimClock.Now - (long)(days + 1) * GenDate.TicksPerDay);
            w.cause = "Aux armes, voisins !";
            SweepUntil(comp, w, 60);
            if (!w.Active) yield return "stalemate-playercall: the sweep ignored the saved cause kind";
            w.causeKind = WarCauseKind.Legacy;
            SweepUntil(comp, w, 5);
            if (!w.Active) yield return "stalemate-playercall: the sweep ended a war in an unknown language";
            w.causeKind = WarCauseKind.Legacy;
            w.cause = "a call to arms from Old Colony";
            SweepUntil(comp, w, 5);
            if (!w.Active || w.causeKind != WarCauseKind.PlayerCall) yield return "stalemate-playercall: lost the old English cause";
            w.causeKind = WarCauseKind.Legacy;
            w.cause = "a border dispute";
            SweepUntil(comp, w, 60);
            if (w.Active) yield return "stalemate-playercall: an ordinary old war escaped the sweep";
        }

        /// <summary>An ancient war's end entry belongs to the live era.</summary>
        private static IEnumerable<string> AncientWarEndEras()
        {
            if (hComp == null) yield break;
            var ancient = new War { ancient = true };
            var fresh = new War { ancient = false };
            if (!Diplomacy.WritesWarEnd(ancient, "r", false, false)) yield return "ancient-eras: live era went silent on an ancient end";
            if (Diplomacy.WritesWarEnd(ancient, "r", true, false)) yield return "ancient-eras: history recorded an ancient end";
            if (Diplomacy.WritesWarEnd(ancient, "r", false, true)) yield return "ancient-eras: inert recorded an ancient end";
            if (Diplomacy.WritesWarEnd(ancient, null, false, false)) yield return "ancient-eras: a null reason recorded";
            if (!Diplomacy.WritesWarEnd(fresh, "r", false, false)) yield return "ancient-eras: the live era went silent on an ordinary end";
            if (!Diplomacy.WritesWarEnd(fresh, "r", true, false)) yield return "ancient-eras: history went silent on an ordinary end";
            foreach (string p in RunWarEndFixture("ancient-eras", AncientWarEndErasBody)) yield return p;
        }

        private static IEnumerable<string> AncientWarEndErasBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            Faction a = aside.a, b = aside.b;
            War w = Diplomacy.StartWar(comp, a, b, "ancient-eras test", ancient: true, announce: false);
            if (w == null) { yield return "ancient-eras: the fixture war could not start"; yield break; }
            int mark = ChronicleMark();
            using (SimClock.History(-100))
                Diplomacy.EndWar(w, "LW_WarEnd_Relations".Translate().Resolve());
            if (!w.ended) { yield return "ancient-eras: the history-era end did not close the record"; yield break; }
            List<ChronicleEntry> ends = EntriesSince(mark, LWChronicleDefOf.LW_WarEnded)
                .Where(e => e.factionA == a.loadID && e.factionB == b.loadID).ToList();
            if (ends.Count != 0) yield return $"ancient-eras: history wrote {ends.Count} entries for an ancient war end, expected 0";
        }

        /// <summary>An ordinary war's missing-side end writes nothing in the silent eras: its entry is a live-era record.</summary>
        private static IEnumerable<string> OrdinaryWarEndEras() => RunWarEndFixture("ordinary-eras", OrdinaryWarEndErasBody, reconciles: true);

        private static IEnumerable<string> OrdinaryWarEndErasBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            System.Reflection.MethodInfo reconcile = typeof(Diplomacy).GetMethod("Reconcile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            if (reconcile == null) { yield return "ordinary-eras: skipped, no Reconcile to test"; yield break; }
            Faction a = aside.a, b = aside.b;
            War w = Diplomacy.StartWar(comp, a, b, "ordinary-eras test", ancient: false, announce: false);
            if (w == null) { yield return "ordinary-eras: the fixture war could not start"; yield break; }
            w.factionB = -2; // a side the world no longer knows: the reconciliation's defeat path ends the war
            int mark = ChronicleMark();
            using (SimClock.History(-100))
                reconcile.Invoke(null, new object[] { comp });
            if (!w.ended) { yield return "ordinary-eras: the history-era end did not close the record"; yield break; }
            List<ChronicleEntry> ends = EntriesSince(mark, LWChronicleDefOf.LW_WarEnded)
                .Where(e => e.factionA == a.loadID && e.factionB == -1).ToList(); // the vanished side records as no faction
            if (ends.Count != 0) yield return $"ordinary-eras: history wrote {ends.Count} entries for an ordinary war end, expected 0";
        }
    }
}
