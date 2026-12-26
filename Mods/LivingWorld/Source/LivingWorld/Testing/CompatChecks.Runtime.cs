using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using RimWorld;
using HarmonyLib;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LivingWorld.Testing
{
    public static partial class CompatChecks
    {
        private static string RuntimeStartupCase()
        {
            const string name = "rc1";
            var malformedSettlement = new WorldObjectDef
            {
                defName = "LW_TestBadSettlement",
                worldObjectClass = typeof(Settlement),
                comps = new List<WorldObjectCompProperties> { null },
            };
            var validSettlement = new WorldObjectDef { defName = "LW_TestSettlement", worldObjectClass = typeof(Settlement) };
            var malformedCaravan = new WorldObjectDef
            {
                defName = "LW_TestBadCaravan",
                worldObjectClass = typeof(Caravan),
                comps = new List<WorldObjectCompProperties> { null },
            };
            var validCaravan = new WorldObjectDef { defName = "LW_TestCaravan", worldObjectClass = typeof(Caravan) };
            WorldObjectDef[] fixtures = { malformedSettlement, validSettlement, malformedCaravan, validCaravan };
            SettlementCompInjector.Setup.Inject(fixtures);
            RoadCompInjector.Setup.Inject(fixtures);
            SiegeCompInjector.Setup.Inject(fixtures);
            WChk(name, malformedSettlement.comps.Count == 1 && malformedSettlement.inspectorTabs == null,
                "settlement preflight edited a malformed def");
            WChk(name, malformedCaravan.comps.Count == 1, "caravan preflight edited a malformed def");
            WChk(name, validSettlement.comps?.Exists(p => p.compClass == typeof(CompSettlementLife)) == true,
                "valid settlement after malformed settlement was skipped");
            WChk(name, validCaravan.comps?.Exists(p => p.compClass == typeof(CompRoadBuilder)) == true
                && validCaravan.comps.Exists(p => p.compClass == typeof(CompSiegeRelief)),
                "valid caravan after malformed caravan was skipped");
            (Type vanilla, Type owned)[] workers =
            {
                (typeof(IncidentWorker_RaidEnemy), typeof(IncidentWorker_RaidEnemy_LW)),
                (typeof(IncidentWorker_TraderCaravanArrival), typeof(IncidentWorker_TraderCaravanArrival_LW)),
                (typeof(IncidentWorker_VisitorGroup), typeof(IncidentWorker_VisitorGroup_LW)),
                (typeof(IncidentWorker_RaidFriendly), typeof(IncidentWorker_RaidFriendly_LW)),
            };
            foreach (var pair in workers)
            {
                IncidentDef Definition() => new IncidentDef { defName = $"LW_Fixture_{pair.vanilla.Name}", workerClass = pair.vanilla };
                var cold = Definition();
                IncidentWorkers.Swap(null, cold.defName, pair.vanilla, pair.owned);
                IncidentWorkers.Swap(cold, cold.defName, pair.vanilla, pair.owned);
                WChk(name, IncidentWorkers.Ready(cold, pair.owned) && cold.Worker.GetType() == pair.owned, $"{pair.owned.Name} cold swap did not verify");
                IncidentWorker cache = cold.Worker;
                cold.workerClass = typeof(FixtureWorker);
                WChk(name, !IncidentWorkers.Ready(cold, pair.owned, cache) && cold.Worker == cache, "declaration drift replaced or admitted the cached worker");

                var warmed = Definition();
                IncidentWorker vanilla = warmed.Worker;
                IncidentWorkers.Swap(warmed, warmed.defName, pair.vanilla, pair.owned);
                WChk(name, !IncidentWorkers.Ready(warmed, pair.owned) && warmed.Worker == vanilla, "a pre-cached vanilla worker was admitted or cleared");

                var foreign = Definition();
                foreign.workerClass = typeof(FixtureWorker);
                IncidentWorkers.Swap(foreign, foreign.defName, pair.vanilla, pair.owned);
                int constructors = FixtureWorker.Constructors;
                WChk(name, !IncidentWorkers.Ready(foreign, pair.owned) && FixtureWorker.Constructors == constructors,
                    "checking an unmatched declaration constructed its worker");
            }
            var throwing = new IncidentDef { defName = "LW_FixtureThrowingWorker", workerClass = typeof(FixtureWorker) };
            int before = FixtureWorker.Constructors;
            WChk(name, !IncidentWorkers.Ready(throwing, typeof(FixtureWorker)) && !IncidentWorkers.Ready(throwing, typeof(FixtureWorker))
                && FixtureWorker.Constructors == before + 1, "an unchanged failed worker declaration was retried or admitted");
            throwing.workerClass = null;
            IncidentWorkers.Read(throwing);
            throwing.workerClass = typeof(FixtureWorker);
            WChk(name, IncidentWorkers.Read(throwing) == null && FixtureWorker.Constructors == before + 2,
                "an observed null declaration prevented a fresh construction attempt");
            var unrelated = new WorldObjectDef { worldObjectClass = typeof(Caravan), defName = "LW_TestWrongClass" };
            unrelated.comps.Add(new WorldObjectCompProperties { compClass = typeof(string) });
            RoadCompInjector.Setup.Inject(new[] { unrelated });
            WChk(name, !RoadCompInjector.Ready(unrelated) && unrelated.comps.Count == 1, "non-comp class admitted");
            validSettlement.inspectorTabsResolved.Clear(); // raw tab already present
            SettlementCompInjector.Setup.Inject(fixtures);
            WChk(name, validSettlement.inspectorTabs.Count(t => t == typeof(WITab_SettlementLife)) == 1
                && validSettlement.inspectorTabsResolved.Count(t => t is WITab_SettlementLife) == 1
                && SettlementCompInjector.Ready(validSettlement), "repeated setup failed to restore exactly the missing resolved tab");

            var tiers = DefDatabase<SettlementTierDef>.AllDefsListForReading;
            var savedTiers = tiers.ToList();
            try
            {
                tiers.RemoveAll(t => t.minPopulation <= 0);
                LivingWorldStartup.RefreshSimulationReady();
                WChk(name, new CompSettlementLife { population = 1 }.Tier == null && !SettlementCompInjector.Ready(validSettlement)
                    && RoadCompInjector.Ready(validCaravan) && SiegeCompInjector.Ready(validCaravan),
                    "missing base tier admitted a small town or disabled independent caravan controls");
            }
            finally
            {
                tiers.Clear();
                tiers.AddRange(savedTiers);
                LivingWorldStartup.RefreshSimulationReady();
            }

            var map = Find.AnyPlayerHomeMap;
            var comp = LivingWorldComponent.Instance;
            var from = comp.activeSettlements.First(s => !s.Settlement.Faction.def.caravanTraderKinds.NullOrEmpty()
                && Bridge.CanSendVisitors(s.Settlement.Faction) && Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile));
            var faction = from.Settlement.Faction;
            var oldTrader = IncidentDefOf.TraderCaravanArrival;
            var hints = new Dictionary<int, int> { [faction.loadID] = 37 };
            try
            {
                IncidentDefOf.TraderCaravanArrival = new IncidentDef { defName = "LW_TestSource", workerClass = typeof(ThrowingTraderSource) };
                WChk(name, !Neighbours.CanSendTraders(faction, map), "throwing source predicate escaped");
                foreach (var broken in new[] { null, throwing })
                {
                    IncidentDefOf.TraderCaravanArrival = broken;
                    WChk(name, !Neighbours.CanSendTraders(faction, map) && Neighbours.Send(broken, hints, faction, 42, map) == Neighbours.SendResult.Refused,
                        "daily source selection or dispatch admitted a missing/broken worker");
                }
                WChk(name, !Neighbours.RecentVanilla(map, null, 0) && hints[faction.loadID] == 37,
                    "a missing incident affected the recent-incident check or overwrote the preferred town");
            }
            finally { IncidentDefOf.TraderCaravanArrival = oldTrader; }

            var sender = new IncidentDef
            {
                defName = "LW_TestThrowingSend", targetTags = oldTrader.targetTags, category = oldTrader.category,
                workerClass = typeof(ThrowingSend),
            };
            var failed = (ThrowingSend)sender.Worker;
            failed.hints = hints;
            var oldVisit = IncidentDefOf.VisitorGroup;
            var oldHint = Bridge.PreferredTradeSource.TryGetValue(faction.loadID, out int priorTown);
            int oldGap = comp.lastNeighbourVisitTick;
            try
            {
                failed.throwBeforeExecution = true;
                WChk(name, Neighbours.Send(sender, hints, faction, 42, map) == Neighbours.SendResult.Refused && failed.seen < 0,
                    "throwing eligibility counted as a possible launch");
                failed.throwBeforeExecution = false;
                // CanFireNow caches by tick. Use a fresh def/worker for the post-publication case.
                sender = new IncidentDef { defName = "LW_TestPublishedSend", workerClass = typeof(ThrowingSend), category = oldTrader.category, targetTags = oldTrader.targetTags };
                failed = (ThrowingSend)sender.Worker;
                failed.hints = Bridge.PreferredTradeSource;
                Bridge.PreferredTradeSource[faction.loadID] = 37;
                IncidentDefOf.TraderCaravanArrival = sender;
                IncidentDefOf.VisitorGroup = new IncidentDef { defName = "LW_TestFallback", workerClass = typeof(ThrowingSend), category = oldVisit.category, targetTags = oldVisit.targetTags };
                var fallback = (ThrowingSend)IncidentDefOf.VisitorGroup.Worker;
                fallback.hints = Bridge.PreferredVisitSource;
                try
                {
                    var result = Neighbours.SendFrom(comp, from, map, trade: true, force: true, Find.TickManager.TicksGame, oldGap);
                    WChk(name, result == Neighbours.SendResult.ExecutionFailed && failed.published?.Spawned == true
                        && failed.seen == from.Settlement.ID && failed.copyHint < 0 && failed.replayedHint < 0
                        && Bridge.PreferredTradeSource[faction.loadID] == 37 && fallback.seen < 0,
                        "post-publication failure dispatched visitors or leaked the preferred town");
                }
                finally { fallback.published?.Disband(); }
            }
            finally
            {
                IncidentDefOf.TraderCaravanArrival = oldTrader;
                IncidentDefOf.VisitorGroup = oldVisit;
                comp.lastNeighbourVisitTick = oldGap;
                if (oldHint) Bridge.PreferredTradeSource[faction.loadID] = priorTown;
                else Bridge.PreferredTradeSource.Remove(faction.loadID);
                failed.published?.Disband();
            }

            var visitors = LWPartyDefOf.LW_Visitors;
            var party = LWPartyDefOf.LW_Party;
            int limit = LivingWorldMod.Stored.maxParties;
            try
            {
                LivingWorldMod.Stored.maxParties = WorldParty.All.Count + PartyBudget.ReservedForPlayer + 1;
                LWPartyDefOf.LW_Visitors = null;
                WChk(name, !PartyBudget.CanMake(LWPartyDefOf.LW_Visitors) && PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Merchants)
                    && PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_WarBand), "one missing kind disabled other kinds");
                var merchant = LWPartyDefOf.LW_Merchants;
                try
                {
                    foreach (var broken in new[] { null, new PartyKindDef { workerClass = null }, new PartyKindDef { workerClass = typeof(ThrowingPartyWorker) } })
                    {
                        LWPartyDefOf.LW_Merchants = broken;
                        CheckInstantDelivery(name);
                    }
                }
                finally { LWPartyDefOf.LW_Merchants = merchant; }
                LWPartyDefOf.LW_Party = null;
                CheckInstantDelivery(name);
                WChk(name, !PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Merchants) && !PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_WarBand),
                    "NPC senders admitted travel without its world object def");
            }
            finally
            {
                LWPartyDefOf.LW_Party = party;
                LWPartyDefOf.LW_Visitors = visitors;
                LivingWorldMod.Stored.maxParties = limit;
            }
            return null;
        }

        private static void CheckInstantDelivery(string name)
        {
            var seller = new CompSettlementLife { parent = new Settlement(), stock = new float[Commodities.Count] };
            var buyer = new CompSettlementLife { parent = new Settlement(), stock = new float[Commodities.Count] };
            var food = LWDefOf.LW_Food;
            seller.stock[food.index] = 10;
            int parties = WorldParty.All.Count;
            Trade.Send(LivingWorldComponent.Instance, seller, buyer, food, 4);
            WChk(name, seller.Stock(food) == 6 && buyer.Stock(food) == 4 && buyer.recentTrade == 4 && WorldParty.All.Count == parties,
                "missing party def lost merchant cargo or published an unusable party");
        }

        public sealed class FixtureWorker : IncidentWorker
        {
            internal static int Constructors;
            public FixtureWorker()
            {
                Constructors++;
                throw new InvalidOperationException("fixture constructor");
            }
        }

        public sealed class ThrowingTraderSource : IncidentWorker_TraderCaravanArrival
        {
            public override bool FactionCanBeGroupSource(Faction f, IncidentParms parms, bool desperate = false) => throw new InvalidOperationException("fixture source");
        }

        public sealed class ThrowingPartyWorker : PartyWorker
        {
            public ThrowingPartyWorker() => throw new InvalidOperationException("fixture party constructor");
        }

        public sealed class ThrowingSend : IncidentWorker
        {
            internal Dictionary<int, int> hints;
            internal bool throwBeforeExecution;
            internal WorldParty published;
            internal int seen = -1;
            internal int copyHint, replayedHint;
            protected override bool CanFireNowSub(IncidentParms parms) => throwBeforeExecution ? throw new InvalidOperationException("fixture eligibility") : true;
            protected override bool TryExecuteWorker(IncidentParms parms)
            {
                var map = (Map)parms.target;
                copyHint = Bridge.TakePreferred(hints, parms.faction, map, def, parms.ShallowCopy())?.ID ?? -1;
                var town = Bridge.TakePreferred(hints, parms.faction, map, def, parms);
                seen = town?.ID ?? -1;
                replayedHint = Bridge.TakePreferred(hints, parms.faction, map, def, parms)?.ID ?? -1;
                published = WorldParty.Launch(LWPartyDefOf.LW_Merchants, parms.faction, town, map.Parent);
                throw new InvalidOperationException("fixture dispatch");
            }
        }

        /// <summary>The commission patch on the footing of the purchase patch above: lazy, never twice, a missing result, pawn or faction def left alone, and no wrapping of a pawn that cannot have the command.</summary>
        private static void RuntimeCommissionGizmoCase(Pawn pawn, Faction faction)
        {
            const string name = "rc3c";
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int enumerations = 0;
            var command = new Command_Action();
            IEnumerable<Gizmo> Original()
            {
                enumerations++;
                yield return command;
            }

            IEnumerable<Gizmo> plain = Original();
            IEnumerable<Gizmo> result = plain;
            Patch_Pawn_GetGizmos_Commission.Postfix(pawn, ref result);
            WChk(name, ReferenceEquals(plain, result), "a pawn that is no merchant with an open order was wrapped");
            var figure = new Figure { id = -4711, pawn = pawn, role = FigureRole.Merchant, status = FigureStatus.Active, factionId = faction.loadID, commissionDef = ThingDefOf.Steel, commissionCount = 1, commissionPrice = 10 };
            comp.figures.Add(figure);
            // The wrapper asks the figure whether it lives (vanilla reads the health tracker for that); a bare pawn has none.
            bool hadHealth = pawn.health != null;
            if (!hadHealth) pawn.health = new Pawn_HealthTracker(pawn);
            try
            {
                enumerations = 0;
                result = Original();
                IEnumerable<Gizmo> original = result;
                Patch_Pawn_GetGizmos_Commission.Postfix(pawn, ref result);
                WChk(name, !ReferenceEquals(original, result), "a merchant with an open order was not wrapped");
                var firstWrapper = result;
                Patch_Pawn_GetGizmos_Commission.Postfix(pawn, ref result);
                WChk(name, ReferenceEquals(firstWrapper, result), "repeat delivery wrapped the same pawn a second time");
                WChk(name, enumerations == 0, "wrapping evaluated the lazy original");
                WChk(name, result.Single() == command && result.Single() == command && enumerations == 2, "lazy enumeration lost original items");
                // The purchase wrapper around ours and ours replayed over it: the original is still enumerated once per pass. This merchant is not on a colony map, so no sale command
                // exists to be added twice (that is checked with a merchant on a map, in the commissions plan, "S2 sells"); here nothing is added and nothing throws.
                enumerations = 0;
                result = Original();
                Patch_Pawn_GetGizmos_Commission.Postfix(pawn, ref result);
                Patch_Pawn_GetGizmos_Purchase.Postfix(pawn, ref result);
                Patch_Pawn_GetGizmos_Commission.Postfix(pawn, ref result);
                WChk(name, enumerations == 0 && result.Count() == 1 && result.First() == command && enumerations == 2, "a replay over the purchase wrapper changed the gizmos of a merchant who is off the map");
                result = null;
                Patch_Pawn_GetGizmos_Commission.Postfix(pawn, ref result);
                WChk(name, result == null, "a missing gizmo result was replaced");
                IEnumerable<Gizmo> kept = Original();
                result = kept;
                Patch_Pawn_GetGizmos_Commission.Postfix(null, ref result);
                WChk(name, ReferenceEquals(kept, result), "a missing pawn wrapped the gizmos");
                var noDef = new Pawn { def = ThingDefOf.Human };
                noDef.SetFactionDirect(new Faction());
                Patch_Pawn_GetGizmos_Commission.Postfix(noDef, ref result);
                WChk(name, ReferenceEquals(kept, result), "a pawn of a faction without a def wrapped the gizmos");
            }
            finally
            {
                comp.figures.Remove(figure);
                if (!hadHealth) pawn.health = null;
            }
        }

        private static string RuntimePawnIngressCase()
        {
            const string name = "rc3";
            var pawn = new Pawn { def = ThingDefOf.Human };
            Feuds.Hunters.Add(pawn, null);
            try
            {
                Patch_AIFightEnemy_UpdateEnemyTarget_Feuds.Postfix(null);
                Patch_AIFightEnemy_UpdateEnemyTarget_Feuds.Postfix(pawn);
            }
            finally
            {
                Feuds.Hunters.Remove(pawn);
            }

            Faction faction = Find.FactionManager.AllFactionsListForReading.First(f => !f.IsPlayer);
            pawn.SetFactionDirect(faction);
            int enumerations = 0;
            var command = new Command_Action();
            IEnumerable<Gizmo> Original()
            {
                enumerations++;
                yield return command;
            }

            IEnumerable<Gizmo> result = Original();
            Patch_Pawn_GetGizmos_Purchase.Postfix(pawn, ref result);
            var firstWrapper = result;
            Patch_Pawn_GetGizmos_Purchase.Postfix(pawn, ref result);
            WChk(name, ReferenceEquals(firstWrapper, result), "repeat delivery wrapped the same pawn a second time");
            WChk(name, enumerations == 0, "wrapping evaluated the lazy original");
            WChk(name, result.Single() == command && result.Single() == command && enumerations == 2,
                "lazy enumeration lost original items");
            result = null;
            Patch_Pawn_GetGizmos_Purchase.Postfix(pawn, ref result);
            WChk(name, result == null, "a missing gizmo result was replaced");
            RuntimeCommissionGizmoCase(pawn, faction);
            WChk(name, Patch_SettlementDefeatUtility_CheckDefeated.Prefix(null, out var missingTown) && missingTown == null,
                "a missing settlement blocked vanilla or created a defeat snapshot");
            var town = new Settlement();
            var state = new Patch_SettlementDefeatUtility_CheckDefeated.DefeatState { town = town };
            var nested = new Patch_SettlementDefeatUtility_CheckDefeated.DefeatState { town = town };
            WChk(name, !state.Claim(town, true), "live town credited as defeated");
            AccessTools.Field(typeof(WorldObject), "destroyed").SetValue(town, true);
            WChk(name, !state.Claim(new Settlement(), true) && !state.Claim(town, false) && state.Claim(town, true)
                && !state.Claim(town, true) && !nested.Claim(town, true), "defeat claim lost its actual town or credited it twice");
            return null;
        }

        private static float transitionAdaptDays;
        private static int transitionMapId;
        private static Dictionary<int, string> discardedThings;
        private static Dictionary<string, string> discardedNotices;

        internal static void DiscardedWorldTransitions()
        {
            var map = Find.AnyPlayerHomeMap;
            transitionMapId = map.uniqueID;
            var thingsBefore = map.listerThings.AllThings.ToHashSet();
            var adaptation = Find.StoryWatcher.watcherPopAdaptation;
            transitionAdaptDays = adaptation.AdaptDays;
            discardedThings = new Dictionary<int, string>();
            discardedNotices = new Dictionary<string, string>();
            var archive = Find.Archive.ArchivablesListForReading;
            var archiveBefore = archive.ToList();
            var live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            var liveBefore = live.ToList();
            try
            {
                RuntimeTransitions("rc3");
                CheckPassengerRecovery();
                CheckCommissionRefusal();
                CheckLoadedPartyWorker();
                CheckWarCapacity();
                CheckCallCapacity();
            }
            catch (Exception e) { wcProblems.Add($"compat discarded world: {e}"); }
            finally
            {
                adaptation.ResetAdaptDays();
                adaptation.Debug_OffsetAdaptDays(transitionAdaptDays);
                // Also check map additions from the passenger and capacity probes. Only
                // RuntimeTransitions owns the generated pawn and the gear it destroys.
                foreach (var thing in map.listerThings.AllThings.Except(thingsBefore))
                    if (thing.def.HasThingIDNumber) discardedThings[thing.thingIDNumber] = thing.ThingID;
                foreach (var notice in archive.Except(archiveBefore).ToList())
                {
                    discardedNotices.Add(notice.GetUniqueLoadID(), notice.ArchivedLabel);
                    if (notice is Letter letter) DwRemoveLetter(letter);
                    else Find.Archive.Remove(notice);
                }
                // Posting can evict an older live message or cull an unpinned archive entry.
                live.RemoveAll(m => !liveBefore.Contains(m));
                live.InsertRange(0, liveBefore.Except(live).ToList());
                foreach (var entry in archiveBefore.Except(archive).ToList())
                    archive.Insert(archiveBefore.IndexOf(entry), entry);
            }
        }

        private static void CheckPassengerRecovery()
        {
            var map = Find.AnyPlayerHomeMap;
            var pawn = map.mapPawns.FreeColonistsSpawned.First(p => !p.Downed);
            var party = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, (Settlement)map.Parent, map.Parent);
            var comp = LivingWorldComponent.Instance;
            int saved = comp.IdHighWater;
            try
            {
                WChk("rc10a", party.Board(pawn), "passenger did not board");
                HighWater.SetValue(comp, int.MaxValue);
                var command = party.GetGizmos().OfType<Command_Action>().Single(c => c.defaultLabel == "LW_ReturnPassengers".Translate().Resolve());
                command.action();
                WChk("rc10a", party.Destroyed && pawn.Spawned && pawn.Map == map && comp.IdHighWater == int.MaxValue,
                    "exhausted world stranded the passenger or allocated on return");
            }
            finally
            {
                HighWater.SetValue(comp, saved);
                party.Disband();
            }
        }

        private static void CheckCommissionRefusal()
        {
            var comp = LivingWorldComponent.Instance;
            var payer = comp.factionStates.First(s => s.faction != null && s.treasury >= 10);
            int saved = comp.IdHighWater;
            var merchant = new Figure { factionId = payer.factionId, pawn = Find.AnyPlayerHomeMap.mapPawns.FreeColonistsSpawned.First() };
            float treasury = payer.treasury;
            try
            {
                merchant.id = comp.NextId();
                comp.figures.Add(merchant);
                var letter = new ChoiceLetter_Commission { figureId = merchant.id, thing = ThingDefOf.Steel, count = 1, price = 10 };
                HighWater.SetValue(comp, int.MaxValue);
                WChk("rc10a", !Commissions.Accept(letter) && payer.treasury == treasury && merchant.commissionDef == null,
                    "an exhausted allocator accepted or debited a payable commission");
            }
            finally
            {
                comp.figures.Remove(merchant);
                HighWater.SetValue(comp, saved);
            }
        }

        private static void CheckLoadedPartyWorker()
        {
            var home = (Settlement)Find.AnyPlayerHomeMap.Parent;
            var tick = AccessTools.Method(typeof(WorldParty), "TickInterval");
            foreach (var broken in new[] { null, new PartyKindDef { workerClass = null }, new PartyKindDef { workerClass = typeof(ThrowingPartyWorker) } })
            {
                var p = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, home, home);
                try
                {
                    p.kind = broken;
                    p.GetInspectString();
                    tick.Invoke(p, new object[] { 1 });
                    p.Retarget(null);
                    tick.Invoke(p, new object[] { 1 });
                    WChk("rc1", p.Spawned && p.phase == PartyPhase.Outbound, "unavailable kind consumed the saved party");
                }
                finally { p.Disband(); }
            }
        }

        private static void CheckWarCapacity()
        {
            var comp = LivingWorldComponent.Instance;
            var factions = comp.factionStates.Select(s => s.faction).Where(Diplomacy.Diplomatic).ToList();
            var pair = (from a in factions from b in factions where a != b && !a.HostileTo(b) select (a, b)).First();
            int goodwill = pair.a.GoodwillWith(pair.b), wars = comp.wars.Count, entries = comp.chronicle.Count, saved = comp.IdHighWater;
            try
            {
                HighWater.SetValue(comp, int.MaxValue - 1);
                var war = Diplomacy.DeclareWar(comp, pair.a, pair.b, "capacity probe");
                WChk("rc10a", war == null && !pair.a.HostileTo(pair.b) && goodwill == pair.a.GoodwillWith(pair.b)
                    && wars == comp.wars.Count && entries == comp.chronicle.Count && comp.IdHighWater == int.MaxValue - 1,
                    "last ID allowed a partial announced war");
                WChk("rc10a", new ChronicleLog().Record(LWChronicleDefOf.LW_Unknown, "last entry", silent: true).id == int.MaxValue - 1,
                    "one-ID record could not use the last ID");
            }
            finally { HighWater.SetValue(comp, saved); }
        }

        private static void CheckCallCapacity()
        {
            var comp = LivingWorldComponent.Instance;
            var home = (Settlement)Find.AnyPlayerHomeMap.Parent;
            var factions = comp.activeSettlements.Select(s => s.Settlement.Faction).Where(Diplomacy.Diplomatic).Distinct();
            var (ally, enemy) = (from a in factions from b in factions where a != b && a.CanChangeGoodwillFor(b, -100) select (a, b)).First();
            BridgeChecks.AidRig.Put(ally, enemy, 0, FactionRelationKind.Neutral);
            BridgeChecks.AidRig.Put(ally, Faction.OfPlayer, 100, FactionRelationKind.Ally);
            BridgeChecks.AidRig.Put(enemy, Faction.OfPlayer, -100, FactionRelationKind.Hostile);
            WChk("rc10a", PlayerDiplomacy.CallToArmsValid(ally, enemy), "capacity fixture lacks a valid call to arms");
            int saved = comp.IdHighWater, wars = comp.wars.Count, entries = comp.chronicle.Count;
            var outcome = PlayerDiplomacy.TestOutcome;
            try
            {
                PlayerDiplomacy.TestOutcome = true;
                foreach (int available in new[] { 2, 3 })
                {
                    var envoy = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, home, comp.StateFor(ally).settlements[0].Settlement);
                    try
                    {
                        envoy.targetFactionId = ally.loadID;
                        envoy.secondFactionId = enemy.loadID;
                        envoy.mission = (byte)EnvoyMission.PlayerCallToArms;
                        HighWater.SetValue(comp, int.MaxValue - available);
                        int letters = Find.LetterStack.LettersListForReading.Count;
                        PlayerDiplomacy.Answer(envoy);
                        WChk("rc10a", envoy.phase == PartyPhase.Returning && Find.LetterStack.LettersListForReading.Count > letters,
                            $"call with {available} IDs lost its reply or envoy");
                        if (available == 2)
                            WChk("rc10a", !ally.HostileTo(enemy) && comp.wars.Count == wars && comp.chronicle.Count == entries
                                && comp.IdHighWater == int.MaxValue - 2, "insufficient IDs admitted a partial call to arms");
                        else
                            WChk("rc10a", ally.HostileTo(enemy) && comp.wars.Count == wars + 1 && comp.chronicle.Count == entries + 2
                                && comp.chronicle.Get(int.MaxValue - 1)?.def == LWChronicleDefOf.LW_PlayerCallToArms && comp.IdHighWater == int.MaxValue,
                                "exact-fit call lost the announced war or the player's deed");
                    }
                    finally { envoy.Disband(); }
                }
            }
            finally
            {
                PlayerDiplomacy.TestOutcome = outcome;
                HighWater.SetValue(comp, saved);
            }
        }

        private static void RuntimeTransitions(string name)
        {
            var comp = LivingWorldComponent.Instance;
            var map = Find.AnyPlayerHomeMap;
            var target = map.mapPawns.FreeColonistsSpawned.First(p => !p.Downed);
            var home = comp.activeSettlements.First(s => s.Settlement.Faction.HostileTo(Faction.OfPlayer)).Settlement;
            bool figures = LivingWorldMod.Stored.figures;
            Pawn pawn = null;
            var gear = new List<Thing>();
            Rand.PushState(0x52c3);
            try
            {
                LivingWorldMod.Stored.figures = false; // recruitment does not generate a relative for a disposable pawn
                pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Drifter, home.Faction,
                    forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                ThingOwnerUtility.GetAllThingsRecursively(pawn, gear);
                discardedThings.Add(pawn.thingIDNumber, pawn.ThingID);
                GenSpawn.Spawn(pawn, target.Position, map);
                Feuds.Hunters.Add(pawn, target);
                pawn.mindState.duty = new PawnDuty(DutyDefOf.AssaultColony);
                pawn.mindState.enemyTarget = null;
                Patch_AIFightEnemy_UpdateEnemyTarget_Feuds.Postfix(pawn);
                WChk(name, pawn.mindState.enemyTarget == null, "a hunter without a live oath acquired its target");
                var avenger = new Figure
                {
                    pawn = pawn, role = FigureRole.Warlord, factionId = home.Faction.loadID, homeId = home.ID,
                    nemesis = target, avenges = "fallen warlord"
                };
                comp.figures.Add(avenger);
                try
                {
                    WChk(name, Feuds.ValidOath(comp, avenger), "invalid hunter oath fixture");
                    Patch_AIFightEnemy_UpdateEnemyTarget_Feuds.Postfix(pawn);
                    WChk(name, pawn.mindState.enemyTarget == target, "eligible hunter did not acquire its target");
                }
                finally { comp.figures.Remove(avenger); }
                Feuds.Hunters[pawn] = null;
                Patch_AIFightEnemy_UpdateEnemyTarget_Feuds.Postfix(pawn);
                Feuds.Hunters.Remove(pawn);

                var player = Faction.OfPlayer;
                Patch_GuestTracker_SetGuestStatus_Prisoners.Prefix(pawn.guest, player, GuestStatus.Prisoner, pawn, out var guest);
                Patch_GuestTracker_SetGuestStatus_Prisoners.Postfix(pawn.guest, player, GuestStatus.Prisoner, pawn, guest);
                WChk(name, Prisoners.RecordOf(pawn) == null, "an unperformed capture was recorded");
                pawn.guest.SetGuestStatus(player, GuestStatus.Prisoner);
                var record = Prisoners.RecordOf(pawn);
                WChk(name, record != null && record.factionId == home.Faction.loadID, "actual capture did not record its town");
                comp.prisoners.Remove(record);
                Patch_GuestTracker_SetGuestStatus_Prisoners.Postfix(new Pawn_GuestTracker(pawn), player, GuestStatus.Prisoner, pawn, guest);
                pawn.guest.SetGuestStatus(player, GuestStatus.Prisoner);
                WChk(name, Prisoners.RecordOf(pawn) == null, "a stale tracker or repeated capture published a record");

                Patch_Pawn_SetFaction_Roots.Prefix(pawn, player, out var prior);
                Patch_Pawn_SetFaction_Roots.Postfix(pawn, player, prior);
                var mismatched = prior;
                mismatched.pawn = target;
                pawn.SetFactionDirect(player);
                Patch_Pawn_SetFaction_Roots.Postfix(pawn, player, mismatched);
                pawn.SetFactionDirect(home.Faction);
                WChk(name, Roots.Of(pawn) == null, "an unperformed faction change recorded a root");
                pawn.SetFaction(player);
                WChk(name, Roots.Of(pawn)?.factionId == home.Faction.loadID, "actual recruitment lost the prior faction");
            }
            finally
            {
                try
                {
                    if (pawn != null)
                    {
                        Feuds.Hunters.Remove(pawn);
                        comp.prisoners.RemoveAll(r => r.pawn == pawn);
                        comp.roots.RemoveAll(r => r.pawn == pawn);
                        if (!pawn.Destroyed) pawn.Destroy();
                    }
                    foreach (var item in gear.Where(t => t.Spawned))
                    {
                        discardedThings.Add(item.thingIDNumber, item.ThingID);
                        item.Destroy();
                    }
                }
                finally
                {
                    LivingWorldMod.Stored.figures = figures;
                    Rand.PopState();
                }
            }
        }

        private static string RuntimeTileCase()
        {
            const string name = "rc8";
            PlanetLayer layer = Find.WorldGrid.Surface;
            Map map = Find.AnyPlayerHomeMap;
            // Waylith compares Vector3 exactly. Find a real hop that reaches a distinct endpoint exactly at t = 1.
            var neighbours = new List<PlanetTile>();
            PlanetTile FindStart(PlanetTile endTile)
            {
                layer.GetTileNeighbors(endTile, neighbours);
                Vector3 to = layer.GetTileCenter(endTile);
                foreach (PlanetTile neighbour in neighbours)
                {
                    Vector3 from = layer.GetTileCenter(neighbour);
                    if (layer.Origin + from != layer.Origin + to && Vector3.Lerp(from, to, 1f) == to)
                        return neighbour;
                }
                return PlanetTile.Invalid;
            }

            PlanetTile end = map.Tile;
            PlanetTile start = FindStart(end);
            for (int i = 0; !start.Valid && i < layer.TilesCount; i++)
            {
                var candidate = new PlanetTile(i, layer);
                if (candidate == map.Tile) continue;
                start = FindStart(candidate);
                if (start.Valid) end = candidate;
            }
            if (!start.Valid) return "no adjacent surface tiles interpolate exactly to a distinct endpoint";

            var absent = new PlanetTile(0, int.MaxValue);
            var oversized = new PlanetTile(layer.TilesCount, layer);
            WChk(name, Bridge.TravelTarget((IncidentParms)null) == null && Bridge.NearestSettlement(Faction.OfPlayer, absent) == null
                && Bridge.NearestSettlement(Faction.OfPlayer, oversized) == null, "invalid raw travel input entered the tile topology");
            WChk(name, Bridge.TravelTarget(map) == map && Territory.LayerOf(map.Tile) == layer, "valid home map no longer admitted");
            var bad = new Settlement { def = map.Parent.def };
            bad.SetFaction(Faction.OfPlayer);
            // The public tile setter itself indexes the grid. Model a damaged *loaded* raw tile.
            AccessTools.Field(typeof(WorldObject), "tile").SetValue(bad, oversized);
            var towns = Find.WorldObjects.Settlements;
            towns.Insert(0, bad);
            try
            {
                WChk(name, Bridge.NearestSettlement(Faction.OfPlayer, map.Tile) == map.Parent,
                    "a malformed candidate ahead of the home hid the valid settlement");
            }
            finally { towns.Remove(bad); }

            var origin = LivingWorldComponent.Instance.activeSettlements.First().Settlement;
            var damaged = WorldParty.Launch(LWPartyDefOf.LW_WarBand, origin.Faction, origin, map.Parent);
            try
            {
                var healthy = WorldParty.Launch(LWPartyDefOf.LW_WarBand, origin.Faction, null, map.Parent, start);
                try
                {
                    var hop = AccessTools.Field(typeof(WorldParty), "nextTile");
                    hop.SetValue(damaged, oversized);
                    hop.SetValue(healthy, end);
                    Vector3 expectedOrigin = origin.DrawPos;
                    Vector3 expectedEnd = end == map.Tile ? map.Parent.DrawPos : layer.Origin + layer.GetTileCenter(end);
                    Vector3 damagedPosition = damaged.DrawPos;
                    Vector3 healthyPosition = healthy.DrawPos;
                    WChk(name, damagedPosition == expectedOrigin, "bad interpolation hop displaced its party");
                    WChk(name, healthyPosition == expectedEnd, "bad interpolation hop hid the following valid endpoint");
                }
                finally { healthy.Disband(); }

                AccessTools.Field(typeof(WorldObject), "tile").SetValue(damaged, absent);
                var entry = new ChronicleEntry { text = "retained", worldObjectId = damaged.ID, tile = map.Tile };
                var target = entry.Target;
                WChk(name, target.WorldObject == null && target.Tile == map.Tile, "malformed spawned target hid the saved tile");
                entry.tile = absent;
                WChk(name, !entry.Target.IsValid && entry.text == "retained", "missing location hid the entry text");
            }
            finally
            {
                AccessTools.Field(typeof(WorldObject), "tile").SetValue(damaged, origin.Tile);
                damaged.Disband();
            }
            var log = new ChronicleLog();
            int tick = SimClock.TicksAbs;
            ChronicleEventDef battle = LWChronicleDefOf.LW_AttackRepelled;
            log.entries.Add(new ChronicleEntry { id = 1, ticksAbs = tick, tile = map.Tile, def = battle, text = "valid" });
            log.entries.Add(new ChronicleEntry { id = 2, ticksAbs = tick, tile = oversized, def = battle, text = "oversized" });
            log.entries.Add(new ChronicleEntry { id = 3, ticksAbs = tick, tile = absent, def = battle, text = "missing layer" });
            var drawn = new List<ChronicleEntry>();
            WorldDrawLayer_LWOverlayMarks.ScanBattles(log, layer, tick, drawn, out int newest, out int count);
            WChk(name, newest == 1 && count == 1 && drawn.Count == 1 && drawn[0].id == 1, "bad Chronicle tiles hid or replaced a valid mark");
            WChk(name, log.entries.Count == 3 && log.entries[2].text == "missing layer", "skipping a location discarded historical text");
            return null;
        }

        private sealed class RecordingSettlement : Settlement
        {
            internal Action ReadLabel;
            public override string Label
            {
                get
                {
                    ReadLabel?.Invoke();
                    return "fixture";
                }
            }
        }

        private static readonly FieldInfo HighWater = AccessTools.DeclaredField(typeof(LivingWorldComponent), "nextId");
        private static int highWaterBeforeSave;

        private static void RuntimeIdBeforeSave() => highWaterBeforeSave = (int)HighWater.GetValue(LivingWorldComponent.Instance);

        private static void RuntimeIdAfterReload()
        {
            var comp = LivingWorldComponent.Instance;
            try { CheckDiscardedWorld(); }
            finally
            {
                discardedThings = null;
                discardedNotices = null;
            }
            int loaded = (int)HighWater.GetValue(comp);
            WChk("rc10a", highWaterBeforeSave > 1 && loaded == highWaterBeforeSave, "the ID high-water did not survive save and reload");
            try
            {
                WChk("rc10a", loaded > 0 && loaded < int.MaxValue && comp.NextId() == loaded, "allocation did not resume at the saved high-water");
            }
            finally { HighWater.SetValue(comp, loaded); }
        }

        private static void CheckDiscardedWorld()
        {
            WChk("rc3", discardedThings?.Count > 0 && discardedNotices?.Count > 0, "missing discarded fixture identities");
            float loadedDays = Find.StoryWatcher.watcherPopAdaptation.AdaptDays;
            WChk("rc3", loadedDays == transitionAdaptDays, $"population adaptation was {transitionAdaptDays} days before the fixture, reloaded {loadedDays}");
            var map = Find.Maps.FirstOrDefault(m => m.uniqueID == transitionMapId);
            WChk("rc3", map?.IsPlayerHome == true, $"home map {transitionMapId} missing after reload");
            Log.Message($"{WTag}rc3 reload: home map {map?.uniqueID}, population adaptation {transitionAdaptDays} -> {loadedDays} days");
            // Both timelines allocate from the saved counters. Compressed map things get new
            // numbers on load, and the UI can post a new critical alert while the game is paused.
            if (map != null && discardedThings != null)
            {
                foreach (var thing in map.listerThings.AllThings)
                {
                    if (!discardedThings.TryGetValue(thing.thingIDNumber, out var fixtureId)) continue;
                    Log.Message($"{WTag}rc3 map {map.uniqueID}: fixture {fixtureId}, reloaded {thing.ThingID}");
                    WChk("rc3", thing.ThingID != fixtureId, $"discarded thing {fixtureId} on reloaded map {map.uniqueID}");
                }
            }
            if (discardedNotices == null) return;
            foreach (var notice in Find.Archive.ArchivablesListForReading.Union(Find.LetterStack.LettersListForReading))
            {
                string id = notice.GetUniqueLoadID();
                if (!discardedNotices.TryGetValue(id, out var fixtureLabel)) continue;
                Log.Message($"{WTag}rc3 {id}: fixture '{fixtureLabel}', reloaded '{notice.ArchivedLabel}'");
                WChk("rc3", notice.ArchivedLabel != fixtureLabel, $"discarded {id} '{fixtureLabel}' after reload");
            }
        }

        // Load the component through Scribe, including omitted deep/list nodes and post-load initializers.
        // Cloning avoids running the component constructor, which resets process-wide gameplay caches.
        private static void CheckLoadedIds(string name, string data, bool admitted, int expected)
        {
            var live = LivingWorldComponent.Instance;
            var copy = (LivingWorldComponent)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(live, null);
            // PostLoadInit clears and repopulates this unsaved index. A shallow clone still shares it with the live world.
            AccessTools.Field(typeof(LivingWorldComponent), "stateById").SetValue(copy, new Dictionary<int, FactionState>());
            copy.world = new World { worldObjects = new WorldObjectsHolder() };
            var setInstance = AccessTools.PropertySetter(typeof(LivingWorldComponent), nameof(LivingWorldComponent.Instance));
            var loader = Scribe.loader;
            var mode = Scribe.mode;
            try
            {
                var xml = new System.Xml.XmlDocument();
                xml.LoadXml("<component>" + data + "</component>");
                Scribe.loader = new ScribeLoader { curXmlParent = xml.DocumentElement, curParent = copy };
                Scribe.mode = LoadSaveMode.LoadingVars;
                copy.ExposeData();
                WChk(name, !copy.CanAllocate, "allocator admitted an early writer before cross-reference resolution");
                Scribe.loader.crossRefs.RegisterForCrossRefResolve(copy);
                Scribe.loader.initer.RegisterForPostLoadInit(copy);
                Scribe.loader.FinalizeLoading();
                setInstance.Invoke(null, new object[] { copy });
                var log = copy.chronicle;
                var before = log.entries.ToArray();
                var def = LWChronicleDefOf.LW_Unknown;
                WChk(name, copy.CanAllocate == admitted && copy.IdHighWater == expected, $"incorrect load admission for {data}");
                bool published = false;
                try { published = log.Record(def, "load probe", silent: true).id == expected; }
                catch (InvalidOperationException) when (!admitted) { }
                if (!admitted)
                    WChk(name, log.RecordIfAvailable(def, "optional load probe", silent: true) == null, $"optional news used an unavailable ID for {data}");
                WChk(name, admitted == published && copy.IdHighWater == expected + (admitted ? 1 : 0)
                    && log.Count == before.Length + (admitted ? 1 : 0) && before.All(e => log.Get(e.id) == e),
                    $"load admitted or published an incorrect ID for {data}");
            }
            finally
            {
                setInstance.Invoke(null, new object[] { live });
                Scribe.loader = loader;
                Scribe.mode = mode;
            }
        }

        private static string RuntimeChronicleCase()
        {
            const string name = "rc10a";
            var live = LivingWorldComponent.Instance;
            var indexed = live.factionStates.First(fs => fs.faction != null && live.ExistingStateFor(fs.faction) == fs);
            CheckLoadedIds(name, "", true, 1);
            WChk(name, live.ExistingStateFor(indexed.faction) == indexed, "loading a synthetic component cleared the live faction index");
            const string entries = "<chronicle><entries><li><id>2</id><def>LW_Unknown</def></li>"
                + "<li><id>9</id><def>LW_Unknown</def></li></entries><followScannedId>3</followScannedId></chronicle>";
            CheckLoadedIds(name, entries + "<nextId>2</nextId>", false, 2);
            CheckLoadedIds(name, entries + "<nextId>7</nextId>", false, 7);
            CheckLoadedIds(name, entries + "<nextId>19</nextId>", true, 19);
            CheckLoadedIds(name, "<chronicle><followScannedId>21</followScannedId></chronicle><nextId>21</nextId>", false, 21);
            CheckLoadedIds(name, "<figures><li><id>71</id></li></figures>", false, 1);
            CheckLoadedIds(name, "<followed><li><kind>1</kind><id>310</id></li></followed>", true, 1); // vanilla town
            CheckLoadedIds(name, "<followed><li><kind>2</kind><id>310</id></li></followed>", false, 1); // LW figure
            CheckLoadedIds(name, "<schema>2</schema><nextId>19</nextId>", false, 19);
            foreach (int invalid in new[] { 0, -7, int.MaxValue })
                CheckLoadedIds(name, $"<nextId>{invalid}</nextId>", false, invalid);
            var comp = LivingWorldComponent.Instance;
            var counter = HighWater;
            int prior = (int)counter.GetValue(comp);
            var log = new ChronicleLog();
            var def = new ChronicleEventDef { importance = ChronicleImportance.Minor };
            ChronicleEntry inner = null;
            var site = new RecordingSettlement { ReadLabel = () => inner = log.Record(def, "inner", silent: true) };

            void Reject(int value)
            {
                counter.SetValue(comp, value);
                int day = comp.lastDailyTick, count = comp.chronicle.Count;
                comp.DailyStep();
                WChk(name, !comp.CanAllocate && !LivingWorldMod.Settings.worldParties && !Roads.Active
                    && day == comp.lastDailyTick && count == comp.chronicle.Count,
                    "invalid allocator admitted a daily step, party or road job");
                bool rejected = false;
                try { comp.NextId(); }
                catch (InvalidOperationException) { rejected = true; }
                WChk(name, rejected && (int)counter.GetValue(comp) == value, $"invalid high-water {value} advanced or issued an ID");
            }

            try
            {
                var outer = log.Record(def, "outer", wo: site, silent: true);
                WChk(name, inner != null && inner.id < outer.id && log.entries[0] == inner && log.entries[1] == outer,
                    "label reentry published Chronicle IDs out of order");
                WChk(name, inner != null && log.Get(inner.id) == inner && log.Get(outer.id) == outer,
                    "binary lookup failed after label reentry");
                log.FollowTick();
                int scanned = (int)AccessTools.DeclaredField(typeof(ChronicleLog), "followScannedId").GetValue(log);
                WChk(name, scanned == outer.id, "Chronicle follow tick did not advance to the newest published ID");
                var fault = new InvalidOperationException("fixture label");
                site.ReadLabel = () =>
                {
                    inner = log.Record(def, "inner before fault", silent: true);
                    throw fault;
                };
                try { log.Record(def, "outer that did not publish", wo: site, silent: true); }
                catch (InvalidOperationException e) when (e == fault) { }
                WChk(name, log.Count == 3 && log.Get(inner.id) == inner && (int)counter.GetValue(comp) == inner.id + 1,
                    "a label failure lost an inner entry or reserved an outer ID early");
                Reject(0);
                Reject(-1);
                counter.SetValue(comp, int.MaxValue - 1);
                WChk(name, comp.NextId() == int.MaxValue - 1 && (int)counter.GetValue(comp) == int.MaxValue,
                    "last usable ID did not advance to exhaustion");
                Reject(int.MaxValue);
            }
            finally
            {
                counter.SetValue(comp, prior);
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int TraceControlTarget() => 19;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int TraceSkippedTarget() => 23;

        private static bool SkipTraceTarget() => false;

        private static bool TraceSkippedPrefix(ref int __result)
        {
            __result = 91;
            return false;
        }

        private static void TraceStatePrefix(ref int value, out RuntimeCompatProbe.FixtureToken __state)
        {
            value++;
            __state = new RuntimeCompatProbe.FixtureToken();
        }

        private static Exception TraceStatePostfix(RuntimeCompatProbe.FixtureToken __state, object __instance, Exception __exception) => __exception;

        private static void TraceHold(Action action) => action();

        private static MethodInfo TraceMethod(string name) => AccessTools.DeclaredMethod(typeof(CompatChecks), name);

        private static void WithPerfWarningAlreadyReported(Action<MethodInfo> run)
        {
            var warning = AccessTools.DeclaredField(typeof(PerfLog), "warnedInvalidSample");
            int before = (int)warning.GetValue(null);
            try
            {
                warning.SetValue(null, 1);
                run(AccessTools.DeclaredMethod(typeof(PerfLog), "Postfix"));
            }
            finally { warning.SetValue(null, before); }
        }

        private static string RuntimeTraceEntryCase()
        {
            const string name = "rc11";
            using var sink = new MemoryStream();
            long stamp = Stopwatch.Frequency;
            using (var fixture = new RuntimeCompatProbe.Fixture(sink, timestamp: () => stamp))
            {
                var target = TraceMethod(nameof(TraceControlTarget));
                var skipped = TraceMethod(nameof(TraceSkippedTarget));
                var prefix = TraceMethod(nameof(TraceStatePrefix));
                var postfix = TraceMethod(nameof(TraceStatePostfix));
                var hold = TraceMethod(nameof(TraceHold));
                fixture.AttachPerfControl(target, skipped, TraceMethod(nameof(SkipTraceTarget)), TraceMethod(nameof(TraceSkippedPrefix)));
                fixture.Bind(prefix, "prefix");
                fixture.Bind(postfix, "postfix");
                fixture.Bind(hold, "prefix");
                fixture.Inventory();
                // The PerfLog observer is a Harmony-wrapped witness. Some hosts (observed on the Windows PC) cannot generate the
                // replacement wrapper for PerfLog.Postfix, so the witness never attaches and the probe degrades fail-open. That is a
                // host capability the case cannot provide, not a regression: establish it as a precondition and SKIP loudly.
                if (!fixture.PerfPostfixBound)
                    return "host Harmony cannot generate the PerfLog observer wrapper";
                fixture.Clock(17, 1);
                stamp += Stopwatch.Frequency / 40;
                WithPerfWarningAlreadyReported(perf =>
                {
                    perf.Invoke(null, new object[] { -1L, target });
                    perf.Invoke(null, new object[] { long.MaxValue, target });
                    WChk(name, fixture.ControlStatus == "Installed", "an invalid PerfLog timestamp confirmed the exact-target control");
                    WChk(name, (int)target.Invoke(null, null) == 19 && fixture.ControlStatus == "Observed" && !fixture.HasWitness,
                        "the normal wrapper failed to confirm the exact PerfLog postfix entry or changed its result");
                    WChk(name, (int)skipped.Invoke(null, null) == 0 && !fixture.HasWitness,
                        "a skipped original changed its return or generated a missing-method witness");
                    perf.Invoke(null, new object[] { 0L, target });
                    try { perf.Invoke(null, new object[] { 0L }); }
                    catch (TargetParameterCountException) { }
                    WChk(name, !fixture.HasWitness, "a legitimate default or a binder failure generated a witness");
                    perf.Invoke(null, new object[] { 0L, null });
                    WChk(name, fixture.HasWitness, "reflection to the actual PerfLog postfix missed the reserved witness");
                });

                object[] args = { 11, null };
                prefix.Invoke(null, args);
                WChk(name, (int)args[0] == 12 && args[1] is RuntimeCompatProbe.FixtureToken, "observer changed ref/out delivery");
                var sameTick = new RuntimeCompatProbe.FixtureToken();
                var error = new InvalidOperationException("trace fixture");
                using var ready = new ManualResetEventSlim();
                using var done = new ManualResetEventSlim();
                Exception failure = null;
                var worker = new Thread(() =>
                {
                    try
                    {
                        if (!ready.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException("trace fixture start");
                        if (!ReferenceEquals(postfix.Invoke(null, new[] { args[1], null, error }), error))
                            throw new InvalidOperationException("exception result identity changed");
                        postfix.Invoke(null, new object[] { sameTick, null, null });
                    }
                    catch (Exception e) { failure = e; }
                    finally { done.Set(); }
                }) { IsBackground = true };
                worker.Start();
                try
                {
                    hold.Invoke(null, new object[] { (Action)(() =>
                    {
                        hold.Invoke(null, new object[] { (Action)(() => { }) });
                        ready.Set();
                        if (!done.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException("trace fixture overlap");
                    }) });
                }
                finally
                {
                    WChk(name, worker.Join(TimeSpan.FromSeconds(3)) && failure == null, "worker failed or changed the callback result");
                }
                try
                {
                    hold.Invoke(null, new object[] { (Action)(() => throw error) });
                    WChk(name, false, "the observer swallowed a callback exception");
                }
                catch (TargetInvocationException e)
                {
                    WChk(name, ReferenceEquals(e.InnerException, error), "the observer replaced a thrown exception");
                }

                args = new object[] { 21, null };
                prefix.Invoke(null, args);
                fixture.Clock(3, 2);
                postfix.Invoke(null, new[] { args[1], null, null });
                postfix.Invoke(null, new object[] { null, null, null });
                fixture.Finish();
            }
            string[] rows = TraceRows(sink);
            WChk(name, rows.Any(r => r.StartsWith("\"entry\"") && r.Contains("PerfLog.Postfix") && r.Contains("TraceControlTarget")
                    && r.Contains("\"fixture\",25,")), "normal entry lacked the proven target or owner clock source/age");
            WChk(name, rows.Any(r => r.StartsWith("\"entry\"") && r.Contains("TraceControlTarget") && r.Contains("0:default-unknown"))
                && rows.Any(r => r.StartsWith("\"entry\"") && r.Contains("TraceSkippedTarget"))
                && !rows.Any(r => r.StartsWith("\"entry\"") && r.Contains("TraceSkippedPrefix")),
                "a legitimate default was lost, or the skipped prefix was reported as entered");
            WChk(name, rows.Count(r => r.StartsWith("\"perflog-missing-input\"") && r.Contains("unknown-target") && r.Contains("1:missing")) == 1,
                "the reserved reflected witness lacked its argument classification or unknown target");
            WChk(name, rows.Count(r => r.StartsWith("\"entry\"") && r.Contains("\"split\"")) == 1
                && rows.Any(r => r.StartsWith("\"entry\"") && r.Contains("TraceStatePostfix") && r.Contains("\"unknown-pair\""))
                && rows.Any(r => r.StartsWith("\"entry\",2,") && r.Contains("TraceStatePostfix") && r.Contains("\"unknown-pair\""))
                && rows.Any(r => r.StartsWith("\"entry\"") && r.Contains("\"unpaired\"")
                    && r.Contains("0:default-unknown|1:missing|2:optional-null")),
                "a linked split, unrelated same-tick input, epoch invalidation, or absent/default/optional classification was lost");
            WChk(name, rows.Any(r => r.StartsWith("\"overlap\"") && r.Contains("TraceHold") && r.Contains("TraceStatePostfix"))
                && rows.Any(r => r.StartsWith("\"nesting\"") && r.Contains("TraceHold")),
                "overlap did not retain both endpoints, or same-thread nesting was lost");
            RunTraceReplacementDriver(name);
            RunTraceDispatcherControl(name);
            RunTracePostfixOverlapControl(name);
            return null;
        }

        private sealed class ReplacementTrace
        {
            internal int Tick, Speed = 1, DailyRuns;
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void Frame() => Tick += 600;
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void World() { }
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void VanillaTick() { }
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void Draw() { }
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void Component() => Daily();
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void Daily() => DailyRuns++;
        }

        private static bool AllowTraceWorld { get; set; }
        private static bool VetoTraceWorld() => AllowTraceWorld;

        private static void RunTraceReplacementDriver(string name)
        {
            using var sink = new MemoryStream();
            var clock = new ReplacementTrace();
            using (var trace = new RuntimeCompatProbe.Fixture(sink))
            {
                MethodInfo Method(string method) => AccessTools.DeclaredMethod(typeof(ReplacementTrace), method);
                trace.UseFrames(() => (clock.Tick, clock.Speed), Method(nameof(clock.Daily)),
                    AccessTools.DeclaredField(typeof(ReplacementTrace), nameof(clock.DailyRuns)));
                trace.BindPhase(Method(nameof(clock.Frame)), "frame");
                trace.BindPhase(Method(nameof(clock.World)), "world");
                trace.BindPhase(Method(nameof(clock.Draw)), "world-draw");
                trace.BindPhase(Method(nameof(clock.VanillaTick)), "single-tick");
                trace.BindPhase(Method(nameof(clock.Component)), "component");
                trace.BindPhase(Method(nameof(clock.Daily)), "daily");
                var replacement = new Harmony(RuntimeCompatProbe.Owner + ".replacement-control");
                try
                {
                    replacement.Patch(Method(nameof(clock.World)), prefix: new HarmonyMethod(TraceMethod(nameof(VetoTraceWorld))) { priority = Priority.Last });
                    clock.Frame();
                    AllowTraceWorld = true;
                    clock.World();
                    AllowTraceWorld = false;
                    OnTraceWorker(name, clock.World);
                    trace.Flush();
                    string[] preview = TraceRows(sink);
                    WChk(name, preview.Any(r => r.StartsWith("\"phase\"") && r.Contains("original-skipped") && r.Contains("ReplacementTrace.World")
                        && r.Contains("\"bypass\"")) && !preview.Any(IsWorkerWorldBody),
                        "a vetoed worker wrapper was reported as world-body execution");
                    AllowTraceWorld = true;
                    clock.Draw();
                    OnTraceWorker(name, () => { clock.World(); clock.Component(); clock.Daily(); });
                    clock.Draw();
                    using (SimClock.History(-1))
                        OnTraceWorker(name, clock.Component);
                    clock.Frame(); // time advanced without delivering VanillaTick or owner world/component
                    for (int i = 0; i < 13; i++)
                    {
                        clock.Speed = 0;
                        clock.Frame();
                        clock.Speed = 1;
                        clock.Frame();
                    }
                    clock.Speed = 2;
                    clock.Frame();
                    OnTraceWorker(name, clock.Component);
                    clock.Frame();
                    WChk(name, clock.DailyRuns == 4, "the observer changed daily dispatch");
                    trace.Finish();
                }
                finally
                {
                    AllowTraceWorld = false;
                    replacement.UnpatchAll(replacement.Id);
                }
            }

            string[] rows = TraceRows(sink);
            string[] worldBodies = rows.Where(IsWorkerWorldBody).ToArray();
            string worldSlot = worldBodies.FirstOrDefault()?.Split("|slot=")[^1].Split('"')[0];
            WChk(name, worldBodies.Length == 1 && rows.Any(r => r.StartsWith("\"summary\"") && r.Contains("|" + worldSlot + "=1/1|"))
                && rows.Count(r => r.StartsWith("\"day\"") && r.Contains("live-body-returned") && r.Contains("\"body\"")) == 2,
                "the later worker body, separate owner and worker counts, or live daily return evidence was lost");
            WChk(name, rows.Any(r => r.StartsWith("\"world-view\"") && r.Contains("draw-across-live-day")),
                "a world map draw across a worker daily completion was not confirmed");
            WChk(name, rows.Any(r => r.Contains("\"normal\",0,") && r.Contains("speed-total|frame-unsampled-ticks=599|days=1\",600"))
                && rows.Any(r => r.Contains("\"maximum\",0,") && r.Contains("speed-total|frame-unsampled-ticks=599|days=1\",600"))
                && !rows.Any(r => r.Contains("VanillaTick") && r.Contains("body-entry")),
                "owner frame progress or worker daily completion was lost when the vanilla tick was bypassed or detail windows were full");

            static bool IsWorkerWorldBody(string row) => row.StartsWith("\"phase\"") && row.Contains("ReplacementTrace.World")
                && row.Contains("body-entry") && row.Split(',')[12] == "0";
        }

        private sealed class DispatcherTrace
        {
            internal int DailyRuns;
            internal Exception WorldError;

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void World()
            {
                if (WorldError != null) throw WorldError;
                Component();
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void Component()
            {
                TraceMissingInputs(null, null, null);
                Daily();
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void Daily() => DailyRuns++;

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void AfterWorld() { }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void AfterWorldThrows() { }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void HelperOnly() { }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void BeforeReplay() { }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static void ReplayDecoy(long _, MethodBase __) { }

            internal static class TickManagerPatch
            {
                [CompilerGenerated]
                internal sealed class WorkerDispatch
                {
                    [MethodImpl(MethodImplOptions.NoInlining)]
                    internal void Deliver(DispatcherTrace work)
                    {
                        work.World();
                        work.AfterWorld();
                    }
                }
            }

            internal static class DoSingleTickCompat
            {
                internal static Action Bookkeeping;
                internal static MethodInfo Callback;

                [MethodImpl(MethodImplOptions.NoInlining)]
                internal static void RunBookkeeping() => Bookkeeping();

                [MethodImpl(MethodImplOptions.NoInlining)]
                internal static void InvokePostfixes(TickManager _)
                {
                    RunBookkeeping();
                    Callback.Invoke(null, new object[] { 0L, null });
                }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void OtherDispatch() => World();
        }

        private static class HelperOnlyReplayTrace
        {
            internal static class DoSingleTickCompat
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                internal static void InvokePostfixes(TickManager _) => DispatcherTrace.DoSingleTickCompat.RunBookkeeping();
            }
        }

        private static void TraceThrowingDispatchFinalizer(DispatcherTrace work, Exception __exception)
        {
            if (__exception != null) work.AfterWorldThrows();
        }

        private static void RunTraceDispatcherControl(string name)
        {
            const int byteLimit = 64 * 1024;
            using var sink = new MemoryStream();
            var work = new DispatcherTrace();
            var dispatch = new DispatcherTrace.TickManagerPatch.WorkerDispatch();
            MethodInfo perf = AccessTools.DeclaredMethod(typeof(PerfLog), "Postfix");
            int workerThread = 0;
            using (var trace = new RuntimeCompatProbe.Fixture(sink, byteLimit: byteLimit))
            {
                MethodInfo world = AccessTools.DeclaredMethod(typeof(DispatcherTrace), nameof(work.World));
                MethodInfo daily = AccessTools.DeclaredMethod(typeof(DispatcherTrace), nameof(work.Daily));
                trace.UseFrames(() => (925, 1), daily, AccessTools.DeclaredField(typeof(DispatcherTrace), nameof(work.DailyRuns)));
                trace.BindPhase(world, "world");
                trace.BindPhase(AccessTools.DeclaredMethod(typeof(DispatcherTrace), nameof(work.Component)), "component");
                trace.BindPhase(daily, "daily");
                foreach (string observation in new[] { nameof(work.AfterWorld), nameof(work.AfterWorldThrows),
                    nameof(work.HelperOnly), nameof(work.BeforeReplay), nameof(DispatcherTrace.ReplayDecoy) })
                    trace.BindPhase(AccessTools.DeclaredMethod(typeof(DispatcherTrace), observation), "object-add");
                trace.Bind(TraceMethod(nameof(TraceMissingInputs)), "postfix");
                trace.Bind(perf, "postfix");
                trace.BindDispatchers(typeof(DispatcherTrace), world);
                trace.BindDispatchers(typeof(HelperOnlyReplayTrace), world);
                trace.Clock(925, 1);
                string payload = new string('界', 256);
                for (int i = 0; i < 140; i++) trace.Mark("fill-" + i + "-" + payload);
                trace.Flush();
                var foreign = new Harmony(RuntimeCompatProbe.Owner + ".dispatcher-control");
                try
                {
                    foreign.Patch(AccessTools.DeclaredMethod(dispatch.GetType(), nameof(dispatch.Deliver)), finalizer:
                        new HarmonyMethod(TraceMethod(nameof(TraceThrowingDispatchFinalizer))) { priority = Priority.First + 1 });
                    WithPerfWarningAlreadyReported(_ => OnTraceWorker(name, () =>
                    {
                        workerThread = Environment.CurrentManagedThreadId;
                        work.OtherDispatch();
                        dispatch.Deliver(work);
                        work.WorldError = new InvalidOperationException("trace world delivery");
                        try
                        {
                            dispatch.Deliver(work);
                            WChk(name, false, "dispatcher swallowed a world exception");
                        }
                        catch (InvalidOperationException error) when (ReferenceEquals(error, work.WorldError)) { }

                        DispatcherTrace.DoSingleTickCompat.Bookkeeping = () =>
                        {
                            work.HelperOnly();
                            perf.Invoke(null, new object[] { 1L, null });
                        };
                        HelperOnlyReplayTrace.DoSingleTickCompat.InvokePostfixes(null);

                        DispatcherTrace.DoSingleTickCompat.Bookkeeping = () =>
                        {
                            work.BeforeReplay();
                            perf.Invoke(null, new object[] { 1L, null });
                        };
                        DispatcherTrace.DoSingleTickCompat.Callback = AccessTools.DeclaredMethod(typeof(DispatcherTrace), nameof(DispatcherTrace.ReplayDecoy));
                        DispatcherTrace.DoSingleTickCompat.InvokePostfixes(null);
                        DispatcherTrace.DoSingleTickCompat.Callback = perf;
                        DispatcherTrace.DoSingleTickCompat.InvokePostfixes(null);
                    }));
                }
                finally
                {
                    DispatcherTrace.DoSingleTickCompat.Bookkeeping = null;
                    DispatcherTrace.DoSingleTickCompat.Callback = null;
                    foreign.UnpatchAll(foreign.Id);
                }
                trace.Finish();
            }

            string[] rows = TraceRows(sink);
            int detail = rows.Count(r => r.StartsWith("\"fixture\"") && r.Contains("界"));
            WChk(name, sink.ToArray().Length <= byteLimit && detail > 0 && detail < 70
                && rows.LastOrDefault()?.Contains("\"Partial|") == true,
                "dispatcher control did not retain partial UTF-8 detail within the byte budget");
            foreach (string boundary in new[] { "World", "Component", "Daily" })
            {
                string[] bodies = rows.Where(r => r.StartsWith("\"phase\"") && r.Contains("DispatcherTrace." + boundary + "()")
                    && r.Contains("body-entry") && r.Contains("," + workerThread + ",0,")).ToArray();
                WChk(name, bodies.Length == 2 && bodies.Any(Unknown) && bodies.Any(WorldDispatch),
                    "the same worker's " + boundary + " body lacked distinct unknown and matched dispatcher evidence");
            }
            WChk(name, rows.Any(r => r.StartsWith("\"entry\"") && r.Contains("TraceMissingInputs") && Unknown(r))
                && rows.Any(r => r.StartsWith("\"entry\"") && r.Contains("TraceMissingInputs") && WorldDispatch(r)),
                "the callback did not retain the matched dispatch after the unrelated one filled its first worker slot");
            WChk(name, work.DailyRuns == 2 && rows.Any(r => r.StartsWith("\"day\"") && Unknown(r))
                && rows.Any(r => r.StartsWith("\"day\"") && WorldDispatch(r)),
                "the same live daily completion lacked distinct dispatcher evidence");
            string[] witnesses = rows.Where(r => r.StartsWith("\"perflog-missing-input\"")).ToArray();
            WChk(name, witnesses.Length == 2 && witnesses.Any(r => Unknown(r) && r.Contains("\"1:missing\""))
                && witnesses.Any(r => r.Contains("ButterPlusPlus:") && r.Contains("DispatcherTrace+DoSingleTickCompat.InvokePostfixes")
                    && r.Contains("0:default-unknown|1:missing")),
                "unrelated PerfLog work stole the observed replay's named null witness");
            CheckUnknown(nameof(work.HelperOnly), "a helper-only dispatcher armed replay attribution");
            CheckUnknown(nameof(work.BeforeReplay), "bookkeeping before the replay got replay attribution");
            CheckUnknown(nameof(DispatcherTrace.ReplayDecoy), "a different reflected target got replay attribution");
            CheckUnknown(nameof(work.AfterWorld), "dispatcher attribution continued past the delivery call");
            CheckUnknown(nameof(work.AfterWorldThrows), "the earlier dispatcher finalizer inherited the throwing world's marker");

            void CheckUnknown(string observation, string failure)
            {
                string[] observed = rows.Where(r => r.StartsWith("\"phase\"") && r.Contains("DispatcherTrace." + observation + "(")
                    && r.Contains("body-entry") && r.Contains("," + workerThread + ",0,")).ToArray();
                WChk(name, observed.Length == 1 && Unknown(observed[0]), failure);
            }

            static bool Unknown(string row) => row.EndsWith(",\"unknown dispatcher\",\"\"");
            static bool WorldDispatch(string row) => row.Contains("ButterPlusPlus:") && row.Contains("WorkerDispatch.Deliver");
        }

        private static Action traceWorldPostfix;
        private static void RunTraceWorldPostfix() => traceWorldPostfix?.Invoke();

        private static void RunTracePostfixOverlapControl(string name)
        {
            using var sink = new MemoryStream();
            using (var trace = new RuntimeCompatProbe.Fixture(sink))
            {
                MethodInfo world = TraceMethod(nameof(TraceHold));
                trace.BindPhase(world, "world");
                trace.BindPhase(TraceMethod(nameof(TraceDisposeWorld)), "component");
                var foreign = new Harmony(RuntimeCompatProbe.Owner + ".body-exit-control");
                try
                {
                    foreign.Patch(world, postfix: new HarmonyMethod(TraceMethod(nameof(RunTraceWorldPostfix))));
                    trace.Clock(10, 1);
                    traceWorldPostfix = () => OnTraceWorker(name, TraceDisposeWorld);
                    TraceHold(() => { });
                    trace.Clock(20, 2);
                    traceWorldPostfix = null;
                    TraceHold(() => OnTraceWorker(name, TraceDisposeWorld));
                    trace.Finish();
                }
                finally
                {
                    traceWorldPostfix = null;
                    foreign.UnpatchAll(foreign.Id);
                }
            }
            string[] overlaps = TraceRows(sink).Where(r => r.StartsWith("\"overlap\"") && r.Contains("TraceHold")
                && r.Contains("TraceDisposeWorld")).ToArray();
            WChk(name, overlaps.Any(r => r.StartsWith("\"overlap\",1,") && r.Contains("\"body-returned\""))
                && !overlaps.Any(r => r.StartsWith("\"overlap\",1,") && r.Contains("named-body-overlap"))
                && overlaps.Any(r => r.StartsWith("\"overlap\",2,") && r.Contains("named-body-overlap")),
                "a foreign postfix extended the named body overlap, or the actual overlapping body was lost");
        }

        private static void OnTraceWorker(string name, Action action)
        {
            Exception failure = null;
            var worker = new Thread(() =>
            {
                try { action(); }
                catch (Exception error) { failure = error; }
            }) { IsBackground = true };
            worker.Start();
            WChk(name, worker.Join(TimeSpan.FromSeconds(3)) && failure == null, "trace worker failed: " + failure);
        }

        private sealed class UnwritableTrace : MemoryStream
        {
            public override void Write(byte[] buffer, int offset, int count) => throw new IOException("trace fixture sink");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TraceMissingInputs(object __instance, object pawn, object map) { }

        private static string[] TraceRows(MemoryStream sink) =>
            Encoding.UTF8.GetString(sink.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        private static string RuntimeTraceBudgetCase()
        {
            const string name = "rc12";
            WChk(name, !Harmony.GetAllPatchedMethods().Any(method => Harmony.GetPatchInfo(method)?.Owners.Contains(RuntimeCompatProbe.Owner) == true)
                && RuntimeCompatProbe.FilePath == null, "production observer registered or opened a file with the setting off");

            using var sink = new MemoryStream();
            using (var fixture = new RuntimeCompatProbe.Fixture(sink))
            {
                var prefix = TraceMethod(nameof(TraceStatePrefix));
                var postfix = TraceMethod(nameof(TraceStatePostfix));
                var hold = TraceMethod(nameof(TraceHold));
                fixture.Bind(prefix, "prefix");
                fixture.Bind(postfix, "postfix");
                fixture.Bind(hold, "prefix");
                var missing = TraceMethod(nameof(TraceMissingInputs));
                fixture.Bind(missing, "prefix");
                fixture.Bind(TraceMethod(nameof(TraceOptionalInputs)), "postfix");
                fixture.Bind(AccessTools.DeclaredMethod(typeof(PerfLog), "Postfix"), "postfix");
                fixture.FailedBinding();
                fixture.Inventory();
                // Same host-capability precondition as rc11: when Harmony cannot generate the PerfLog.Postfix wrapper the witness
                // never attaches (fail-open), so it cannot be exercised and the later unguarded foreign patch would throw.
                if (!fixture.PerfPostfixBound)
                    return "host Harmony cannot generate the PerfLog observer wrapper";
                fixture.Clock(0, 1);
                object[] args = { 0, null };
                prefix.Invoke(null, args);
                var held = new object[] { (Action)(() => { }) };
                for (int i = 0; i < 8_500; i++) hold.Invoke(null, held);
                postfix.Invoke(null, new[] { args[1], null, null });

                for (int i = 0; i < 1_100; i++)
                {
                    fixture.Clock(i, i < 550 ? 1 : 2, i < 550 ? 1 : 2);
                    fixture.Mark("deduplicate-across-ticks");
                    fixture.Mark("budget-" + i);
                    if (i % 100 == 0) fixture.Flush();
                }
                var present = new object();
                missing.Invoke(null, new[] { null, present, present });
                missing.Invoke(null, new[] { present, null, present });
                TraceMethod(nameof(TraceOptionalInputs)).Invoke(null, new object[] { false, null });
                WithPerfWarningAlreadyReported(perf => perf.Invoke(null, new object[] { 0L, null }));
                fixture.Finish();
            }
            string[] rows = TraceRows(sink);
            WChk(name, rows.Length <= 1_025 && sink.ToArray().Length <= 8 * 1024 * 1024
                && rows.Count(r => r.Contains("budget-")) >= 70 && rows.Count(r => r.Contains("deduplicate-across-ticks")) == 1,
                "file-wide row limits or deduplication failed, or ordinary capacity collapsed");
            WChk(name, rows.Count(r => r.StartsWith("\"perflog-missing-input\"")) == 1
                && rows[^1].StartsWith("\"status\"") && rows[^1].Contains("Partial") && rows[^1].Contains("expired=1")
                && rows.Any(r => r.Contains("TraceStatePostfix") && r.Contains("\"unknown-pair\""))
                && rows.Any(r => r.Contains("fixture-missing-boundary") && r.Contains("bind-failed"))
                && rows.Any(r => r.StartsWith("\"summary\",2,\"maximum\"")),
                "saturation hid the witness, expiry, binding failure or later speed-window summary");

            WChk(name, rows.Any(r => r.StartsWith("\"callback-coverage\"") && r.Contains("TraceMissingInputs") && r.Contains("missing:3/0"))
                && rows.Any(r => r.StartsWith("\"callback-coverage\"") && r.Contains("TraceOptionalInputs")
                    && r.Contains("default-unknown:1/0") && r.Contains("optional-null:2/0")
                    && r.Contains("point=none|argument-union=launch-all-targets(hex-owner/worker)")),
                "ordinary saturation hid a second missing slot, default state or optional input");

            RunTraceByteBudgetControl(name);
            WChk(name, RuntimeCompatProbe.CsvText("=a\"\n") == "\"'=a\"\" \"" &&
                RuntimeCompatProbe.CsvText("\u0000\u202e =1").StartsWith("\"'"),
                "CSV quoting or formula neutralization failed");
            using (var failure = new RuntimeCompatProbe.Fixture(new UnwritableTrace()))
                WChk(name, failure.Status == "Unavailable", "a failed sink was treated as available");

            RunTraceLaunchControl(name);
            RunTraceSaveControl(name);
            RunTraceWriterControl(name);
            return null;
        }

        private static void RunTraceByteBudgetControl(string name)
        {
            const int smallLimit = 16 * 1024;
            using var tight = new MemoryStream();
            using (var fixture = new RuntimeCompatProbe.Fixture(tight, byteLimit: smallLimit))
            {
                fixture.Bind(AccessTools.DeclaredMethod(typeof(PerfLog), "Postfix"), "postfix");
                var missing = TraceMethod(nameof(TraceMissingInputs));
                fixture.Bind(missing, "prefix");
                // Keep this cap independent of the host's Harmony patch inventory.
                string payload = new string('界', 256);
                for (int i = 0; i < 32; i++) fixture.Mark(i + payload);
                fixture.Flush();
                fixture.BindDispatchers(typeof(DispatcherTrace), AccessTools.DeclaredMethod(typeof(DispatcherTrace), nameof(DispatcherTrace.World)));
                var present = new object();
                missing.Invoke(null, new[] { null, present, present });
                WithPerfWarningAlreadyReported(perf =>
                {
                    perf.Invoke(null, new object[] { 1L, null });
                    try
                    {
                        DispatcherTrace.DoSingleTickCompat.Bookkeeping = () => { };
                        DispatcherTrace.DoSingleTickCompat.Callback = perf;
                        DispatcherTrace.DoSingleTickCompat.InvokePostfixes(null);
                    }
                    finally
                    {
                        DispatcherTrace.DoSingleTickCompat.Bookkeeping = null;
                        DispatcherTrace.DoSingleTickCompat.Callback = null;
                    }
                });
                fixture.Finish();
            }
            string[] rows = TraceRows(tight);
            int bytes = tight.ToArray().Length;
            int detail = rows.Count(r => r.StartsWith("\"fixture\"") && r.Contains("界"));
            WChk(name, bytes <= smallLimit && detail > 0 && detail < 32,
                $"UTF-8 byte cap expected some detail to fit and some to drop, got {bytes}/{smallLimit} bytes and {detail}/32 rows");
            string[] witnesses = rows.Where(r => r.StartsWith("\"perflog-missing-input\"")).ToArray();
            WChk(name, witnesses.Length == 2 && witnesses.Any(r => r.EndsWith(",\"unknown dispatcher\",\"\""))
                && witnesses.Any(r => r.Contains("ButterPlusPlus:") && r.Contains("DoSingleTickCompat.InvokePostfixes")
                    && r.Contains("0:default-unknown|1:missing")),
                "UTF-8 byte pressure lost the unknown or matched PerfLog null witness");
            WChk(name, rows.Any(r => r.StartsWith("\"coverage\"") && r.Contains("DoSingleTickCompat.InvokePostfixes") && r.Contains("\"installed\""))
                && rows.Any(r => r.StartsWith("\"callback-coverage\"") && r.Contains("TraceMissingInputs") && r.Contains("missing:1/0")),
                "UTF-8 byte pressure lost late dispatcher binding or callback coverage");
            WChk(name, rows.LastOrDefault() is { } status && status.StartsWith("\"status\"") && status.Contains("\"Partial|queued=0|"),
                "UTF-8 byte pressure lost the final Partial status");
        }

        private static void TraceOptionalInputs(bool __state, Exception __exception) { }

        public sealed class TraceFixtureWorker : IncidentWorker
        {
            internal static int Constructions;
            public TraceFixtureWorker() => Constructions++;
        }

        private static void RunTraceLaunchControl(string name)
        {
            string folder = Path.Combine(Path.GetTempPath(), "livingworld-compat-control-" + Guid.NewGuid().ToString("N"));
            var oldTrader = IncidentDefOf.TraderCaravanArrival;
            int constructed = TraceFixtureWorker.Constructions;
            try
            {
                var cold = new IncidentDef { defName = "LW_TraceColdTrader", workerClass = typeof(TraceFixtureWorker) };
                IncidentDefOf.TraderCaravanArrival = cold;
                var startup = PatchProcessor.GetOriginalInstructions(typeof(LivingWorldStartup).TypeInitializer);
                WChk(name, startup.Any(i => i.Calls(AccessTools.DeclaredMethod(typeof(RuntimeCompatProbe), "RegisterWithRuntimeTrace")))
                    && startup.Any(i => i.operand is MethodInfo method && method.DeclaringType == typeof(RuntimeCompatProbe) && method.Name == "Prepare")
                    && startup.Any(i => i.operand is MethodInfo method && method.DeclaringType == typeof(RuntimeCompatProbe) && method.Name == "Install"),
                    "production startup did not wire the guarded prepare and install path");
                string path;
                int worker = 0, owner = Environment.CurrentManagedThreadId;
                using (var fixture = new RuntimeCompatProbe.Fixture(null, folder: folder, backgroundWriter: true))
                {
                    Type[] types = typeof(RuntimeCompatProbe).Assembly.GetTypes();
                    int registrations = 0;
                    fixture.Launch(false, types, () => registrations++);
                    WChk(name, registrations == 1 && fixture.FilePath == null && !Directory.Exists(folder),
                        "the off startup path installed telemetry or skipped gameplay registration");
                    fixture.Launch(true, types, () =>
                    {
                        registrations++;
                        WChk(name, File.Exists(fixture.FilePath), "gameplay registration ran before trace preparation");
                    });
                    WChk(name, registrations == 2, "the enabled startup path skipped gameplay registration");
                    path = fixture.FilePath;
                    WChk(name, File.Exists(path) && new FileInfo(path).Length > 0 && TraceFixtureWorker.Constructions == constructed,
                        "the real installer failed to create a launch file or constructed a cold worker for telemetry");
                    _ = cold.Worker;
                    OnTraceWorker(name, () =>
                    {
                        worker = Environment.CurrentManagedThreadId;
                        _ = cold.Worker;
                    });
                    ExpectDefaultSnapshot(typeof(Patch_Pawn_SetFaction_Roots));
                    ExpectDefaultSnapshot(typeof(Patch_GuestTracker_SetGuestStatus_Prisoners));
                    var frame = new ReplacementTrace();
                    fixture.UseFrameClock(() => (frame.Tick, frame.Speed));
                    fixture.BindPhase(AccessTools.DeclaredMethod(typeof(ReplacementTrace), nameof(frame.Frame)), "frame");
                    WChk(name, path != null && SpinWait.SpinUntil(() =>
                    {
                        frame.Frame();
                        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                        return reader.ReadToEnd().Contains("live-observed");
                    }, TimeSpan.FromSeconds(3)), "the launched recorder did not write a data row after owner frames");
                    fixture.Finish();
                    WChk(name, fixture.WaitForWriter(), "the launch writer did not finish");
                }
                string[] rows = File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>();
                WChk(name, rows.Any(r => r.Contains("LivingWorld.Bridge.ExecuteDeferred(LivingWorld.WorldParty,LivingWorld.ContextKind,RimWorld.IncidentWorker,LivingWorld.DeferredOutcome&,System.Boolean&)")
                    && r.Contains("\"deferred\"") && r.Contains("prepared|installed")), "the exact five-parameter deferred body was not bound");
                WChk(name, rows.Any(r => r.Contains("world-draw") && r.Contains("prepared|installed")), "the recorder could not hook WorldRenderer.DrawWorldLayers: " + (string.Join(" | ", rows.Where(r => r.Contains("world-draw")).Take(3)) is { Length: > 0 } told ? told : "no row names it") + ". If only the L40 (an older game) says so and the PC passes, the host cannot wrap that method: judge it on the PC. If the PC says so too, the method has another name or arguments now: RuntimeCompatProbe.cs, Phase(typeof(WorldRenderer), ...)");
                foreach (string boundary in new[] { "live-daily-call", "save-serializer", "save-body", "save-call" })
                    WChk(name, rows.Any(r => r.Contains("\"" + boundary + "\"") && r.Contains("\"installed\"")),
                        "the installer missed the " + boundary + " boundary");
                if (!AppDomain.CurrentDomain.GetAssemblies().Any(assembly => assembly.GetName().Name == "ButterPlusPlus"))
                    WChk(name, rows.Any(r => r.StartsWith("\"coverage\"") && r.Contains("\"ButterPlusPlus\",\"unknown-target\",\"dispatcher\"")
                        && r.Contains("\"disabled\"")), "the production trace did not report an absent dispatcher");
                WChk(name, rows.Any(r => r.Contains("Patch_Pawn_SetFaction_Roots.Postfix") && r.Contains("default-unknown:4/0"))
                    && rows.Any(r => r.Contains("Patch_GuestTracker_SetGuestStatus_Prisoners.Postfix") && r.Contains("default-unknown:10/0")),
                    "default faction and guest-transition snapshots were not classified");
                if (HospitalityCompat.InvitationAdapterReady)
                    WChk(name, rows.Any(r => r.Contains("HospitalityCompat.BeginActivation") && r.Contains("Verse.DiaOption.Activate()")
                        && r.Contains("\"prefix\"") && r.Contains("prepared|installed")), "the invitation owner was missing from the trace inventory");
                string[] live = rows.Where(r => r.StartsWith("\"worker\"") && r.Contains("LW_TraceColdTrader") && r.Contains("live-observed")).ToArray();
                WChk(name, rows.Any(r => r.Contains("LW_TraceColdTrader") && r.Contains("live-unobserved"))
                    && live.Any(r => r.Split(',')[11] == owner.ToString() && r.Split(',')[12] == "1")
                    && live.Any(r => r.Split(',')[11] == worker.ToString() && r.Split(',')[12] == "0")
                    && rows.LastOrDefault()?.StartsWith("\"status\"") == true, "the launch trace missed natural worker use or final status");
            }
            finally
            {
                TraceFixtureWorker.Constructions = constructed;
                IncidentDefOf.TraderCaravanArrival = oldTrader;
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
        }

        private static void ExpectDefaultSnapshot(Type patch)
        {
            MethodInfo method = AccessTools.DeclaredMethod(patch, "Postfix");
            method.Invoke(null, method.GetParameters().Select(p => p.ParameterType.IsValueType
                ? Activator.CreateInstance(p.ParameterType) : null).ToArray());
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TraceSave(string path, Action action) => SafeSaver.Save(path, "trace", action);

        private static bool TraceNestedSaver(string path, string documentElementName, Action saveAction, bool leaveOldFile)
        {
            if (path.EndsWith(".nested", StringComparison.Ordinal)) return true;
            SafeSaver.Save(path + ".nested", documentElementName, saveAction, leaveOldFile);
            return false;
        }

        private static IEnumerable<CodeInstruction> TraceSaverEarlyReturn(IEnumerable<CodeInstruction> _) =>
            new[] { new CodeInstruction(OpCodes.Ret) };

        private static void TraceSaverThrow() => throw new InvalidOperationException("fixture saver");
        private static Exception TraceSuppressSaverError() => null;

        private static void RunTraceSaveControl(string name)
        {
            string folder = Path.Combine(Path.GetTempPath(), "livingworld-trace-save-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                using var sink = new MemoryStream();
                using var trace = new RuntimeCompatProbe.Fixture(sink);
                MethodInfo outer = TraceMethod(nameof(TraceSave));
                WChk(name, trace.BindSave(outer), "the real serializer or saver call failed to bind");
                string path = Path.Combine(folder, "requested.xml");
                string value = "created";
                Action scribe = () => Scribe_Values.Look(ref value, "value");
                TraceSave(path, scribe);
                WChk(name, trace.SaveResult == "Written" && File.Exists(path) && File.ReadAllText(path).Contains("<value>created</value>"),
                    "a fresh save did not record a write to the requested destination");
                value = "overwritten";
                TraceSave(path, scribe);
                byte[] good = File.ReadAllBytes(path);
                WChk(name, trace.SaveResult == "Written" && Encoding.UTF8.GetString(good).Contains("<value>overwritten</value>"),
                    "the overwrite did not record the committed replacement bytes");

                MethodInfo saver = AccessTools.DeclaredMethod(typeof(SafeSaver), nameof(SafeSaver.Save),
                    new[] { typeof(string), typeof(string), typeof(Action), typeof(bool) });
                var foreign = new Harmony(RuntimeCompatProbe.Owner + ".saver-control");
                try
                {
                    value = "foreign";
                    MethodInfo veto = TraceMethod(nameof(SkipTraceTarget));
                    foreign.Patch(outer, prefix: new HarmonyMethod(veto) { priority = Priority.First + 1 });
                    // A runtime may omit the state-producing prefix when the wrapper is vetoed.
                    MethodInfo enterPhase = AccessTools.DeclaredMethod(typeof(RuntimeCompatProbe), "EnterPhase");
                    foreign.Patch(enterPhase, prefix: new HarmonyMethod(veto));
                    TraceSave(path, scribe);
                    WChk(name, trace.SaveResult == "Skipped" && File.ReadAllBytes(path).SequenceEqual(good),
                        "a veto with default observer state inherited Written from the preceding attempt");
                    foreign.Unpatch(enterPhase, veto);
                    TraceSave(path, scribe);
                    WChk(name, trace.SaveResult == "Skipped" && File.ReadAllBytes(path).SequenceEqual(good),
                        "an earlier outer save veto did not record its own save outcome");
                    foreign.UnpatchAll(foreign.Id);

                    foreign.Patch(saver, transpiler: new HarmonyMethod(TraceMethod(nameof(TraceSaverEarlyReturn))) { priority = Priority.First });
                    TraceSave(path, scribe);
                    WChk(name, trace.SaveResult == "SaverReturned" && File.ReadAllBytes(path).SequenceEqual(good),
                        "an early saver return was credited as a write");
                    foreign.UnpatchAll(foreign.Id);

                    foreign.Patch(saver, prefix: new HarmonyMethod(TraceMethod(nameof(TraceNestedSaver))) { priority = Priority.First + 1 });
                    TraceSave(path, scribe);
                    WChk(name, trace.SaveResult == "SaverReturned" && File.ReadAllBytes(path).SequenceEqual(good)
                        && File.Exists(path + ".nested") && File.ReadAllText(path + ".nested").Contains("<value>foreign</value>"),
                        "a late prefix's nested write was credited to the skipped outer destination");
                    foreign.UnpatchAll(foreign.Id);

                    foreign.Patch(saver, prefix: new HarmonyMethod(TraceMethod(nameof(TraceSaverThrow))),
                        finalizer: new HarmonyMethod(TraceMethod(nameof(TraceSuppressSaverError))));
                    TraceSave(path, scribe);
                    WChk(name, trace.SaveResult == "SaverReturned" && File.ReadAllBytes(path).SequenceEqual(good),
                        "a swallowed saver exception was credited as a write");
                    foreign.UnpatchAll(foreign.Id);

                    trace.WithRecordingGate(() => OnTraceWorker(name, () => TraceSave(path, scribe)));
                    WChk(name, trace.SaveResult == "ObservationLost" && File.ReadAllText(path).Contains("<value>foreign</value>"),
                        "recorder contention prevented the write or let it inherit a previous outcome");
                    trace.Finish();
                }
                finally { foreign.UnpatchAll(foreign.Id); }
                string[] rows = TraceRows(sink);
                WChk(name, rows.Any(r => r.StartsWith("\"save\"") && r.Contains("Skipped|attempt=3") && r.Contains("finalizer-only"))
                    && rows.Any(r => r.StartsWith("\"save\"") && r.Contains("Skipped|attempt=4"))
                    && rows[^1].Contains("save=ObservationLost|attempt=8"), "the vetoed or latest save attempt was omitted");
            }
            finally { Directory.Delete(folder, recursive: true); }
        }

        private sealed class DelayedTraceSink : MemoryStream
        {
            private int writes;
            internal bool Fail;
            internal readonly ManualResetEventSlim Entered = new ManualResetEventSlim();
            internal readonly ManualResetEventSlim Release = new ManualResetEventSlim();

            public override void Write(ReadOnlySpan<byte> data)
            {
                if (++writes > 1)
                {
                    Entered.Set();
                    if (!Release.Wait(TimeSpan.FromSeconds(5)) || Fail) throw new IOException("trace fixture sink");
                }
                base.Write(data);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TraceDisposeWorld() { }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TraceQuit() { }

        private static void RunTraceWriterControl(string name)
        {
            using var sink = new DelayedTraceSink();
            using (var trace = new RuntimeCompatProbe.Fixture(sink, backgroundWriter: true))
            {
                trace.BindPhase(TraceMethod(nameof(TraceDisposeWorld)), "world-dispose");
                trace.BindPhase(TraceMethod(nameof(TraceQuit)), "quit");
                try
                {
                    trace.Mark("after-header");
                    TraceDisposeWorld();
                    WChk(name, sink.Entered.Wait(TimeSpan.FromSeconds(3)), "world disposal failed to request the writer");
                    WChk(name, !TraceRows(sink).Any(row => row.StartsWith("\"status\"")),
                        "world disposal finalized the trace before the quit request");
                    var elapsed = Stopwatch.StartNew();
                    TraceQuit();
                    WChk(name, elapsed.Elapsed < TimeSpan.FromSeconds(2) && trace.Status == "Partial",
                        "a stalled sink blocked quit past the handoff or appeared finalized");
                }
                finally { sink.Release.Set(); }
                WChk(name, trace.WaitForWriter() && TraceRows(sink).LastOrDefault()?.StartsWith("\"status\"") == true,
                    "a resumed writer did not finish the pending trace");

            }
            RunLateSinkFailure(name);
        }

        private static void RunLateSinkFailure(string name)
        {
            // A fresh session keeps the two writer outcomes independent.
            using var sink = new DelayedTraceSink { Fail = true };
            using var trace = new RuntimeCompatProbe.Fixture(sink, backgroundWriter: true);
            trace.Mark("late-failure");
            sink.Release.Set();
            trace.Flush();
            WChk(name, trace.WaitForWriter() && trace.Status == "Unavailable" && TraceRows(sink).Length == 1,
                "a failed write after the header did not preserve the surviving preview and report an unavailable sink");
        }

    }
}
