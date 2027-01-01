using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    public static partial class CommissionChecks
    {
        private static int handoverTownId = -1, successionHeirId = -1, successionPredecessorId = -1;

        internal static SuccessionFixture PrepareSuccession(int excludedTown = -1)
        {
            LivingWorldComponent comp = TraceContext.Live;
            Map map = Neighbourhood.Home;
            if (comp == null || map?.IsPlayerHome != true || Bridge.Scope != null
                || !LivingWorldMod.Settings.figures || comp.figures.Count > Figures.MaxFigures - 2)
                return null;

            IncidentWorker_TraderCaravanArrival worker = SuccessionWorker();
            if (worker == null) return null;
            var parms = new IncidentParms { target = map };
            foreach (FactionState state in HandoverFactions(comp))
            {
                Faction faction = state.faction;
                if (faction.HostileTo(Faction.OfPlayer) || !worker.FactionCanBeGroupSource(faction, parms)) continue;
                Settlement town = Bridge.NearestSettlement(faction, map.Tile);
                CompSettlementLife life = town?.GetComponent<CompSettlementLife>();
                if (life?.Active != true || town.ID == excludedTown || Figures.FindFor(town.ID, FigureRole.Merchant) != null
                    || PurchaseOrders.OriginFor(faction, map) != null) continue;
                TraderKindDef kind = SuccessionTraderKind(faction);
                PawnKindDef pawnKind = SuccessionPawnKind(faction, map);
                if (kind != null && pawnKind != null) return new SuccessionFixture(comp, map, life, state, kind, pawnKind, worker);
            }
            return null;
        }

        private static IncidentWorker_TraderCaravanArrival SuccessionWorker()
        {
            IncidentWorker worker = IncidentDefOf.TraderCaravanArrival?.Worker;
            if (worker is IncidentWorker_TraderCaravanArrival traderWorker) return traderWorker;
            Log.Message($"[LivingWorld:test] succession: SKIP unsupported trader arrival worker {worker?.GetType().FullName ?? "(missing)"}");
            return null;
        }

        internal static TraderKindDef SuccessionTraderKind(Faction faction) =>
            faction.def.caravanTraderKinds?.FirstOrDefault(k => k != null && k.permitRequiredForTrading == null
                && k.category != IncidentWorker_TraderCaravanArrival.SlaverTraderKindCategory
                && (k.faction == null || k.faction == faction.def) && k.CalculatedCommonality > 0f);

        internal static PawnKindDef SuccessionPawnKind(Faction faction, Map map)
        {
            var group = new PawnGroupMakerParms { faction = faction, tile = map.Tile, groupKind = PawnGroupKindDefOf.Trader, points = 1000f };
            return faction.def.pawnGroupMakers?.Where(m => m.kindDef == group.groupKind && m.CanGenerateFrom(group))
                .SelectMany(m => m.traders).Where(o => o.selectionWeight > 0f).Select(o => o.kind)
                .FirstOrDefault(k => k.trader && k != PawnKindDefOf.Slave && k.defaultFactionDef == faction.def);
        }

        internal sealed class SuccessionFixture : IDisposable
        {
            internal readonly LivingWorldComponent comp;
            internal readonly Map map;
            internal readonly Settlement town;
            private readonly TraderKindDef kind;
            private readonly PawnKindDef pawnKind;
            private readonly IncidentWorker_TraderCaravanArrival worker;
            private readonly SuccessionArchive archive = new SuccessionArchive();
            private readonly TownFixture site;
            private readonly MarketSnap market;
            private readonly ChronicleLog.State chronicle;
            private readonly float treasury;
            private bool keepFigures;
            private Pawn merchantPawn;
            internal Figure predecessor, heir;

            internal SuccessionFixture(LivingWorldComponent comp, Map map, CompSettlementLife life, FactionState state,
                TraderKindDef kind, PawnKindDef pawnKind, IncidentWorker_TraderCaravanArrival worker)
            {
                this.comp = comp;
                this.map = map;
                town = life.Settlement;
                this.kind = kind;
                this.pawnKind = pawnKind;
                this.worker = worker;
                site = new TownFixture { life = life, fs = state };
                market = new MarketSnap(life);
                chronicle = comp.chronicle.Snapshot();
                treasury = state.treasury;
            }

            internal bool Retire()
            {
                Faction faction = town.Faction;
                merchantPawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(pawnKind, faction,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                Find.WorldPawns.PassToWorld(merchantPawn);
                predecessor = Figures.Register(merchantPawn, FigureRole.Merchant, town);
                if (predecessor == null || ParkaOrder(site, map, "succession", predecessor) == null) return false;

                var order = Order(predecessor);
                heir = Careers.Retire(comp, predecessor);
                return heir != null && heir.Available && heir.visits == 0 && heir.pawn.GetTraderCaravanRole() == TraderCaravanRole.Trader
                    && heir.successorOf == predecessor.id && predecessor.status == FigureStatus.Retired
                    && predecessor.commissionDef == null && order.id > 0 && order.count > 0 && Order(heir) == order;
            }

            internal SuccessionArrival Arrival() => new SuccessionArrival(comp, map, heir, town, kind, worker, archive);

            internal void KeepForReload() => keepFigures = true;

            public void Dispose()
            {
                Commissions.End(heir);
                Commissions.End(predecessor);
                site.fs.treasury = treasury;
                market.Restore();
                comp.chronicle.Restore(chronicle);
                archive.Restore();
                if (keepFigures)
                {
                    predecessor.deeds.Clear();
                    heir.deeds.Clear();
                    return;
                }
                RemoveSuccessionFigure(comp, heir, heir?.pawn);
                RemoveSuccessionFigure(comp, predecessor, merchantPawn);
            }
        }

        private static (ThingDef def, int count, int price, int due, int id) Order(Figure f) =>
            (f.commissionDef, f.commissionCount, f.commissionPrice, f.commissionDue, f.commissionId);

        private static void RemoveSuccessionFigure(LivingWorldComponent comp, Figure figure, Pawn pawn)
        {
            if (figure != null) comp.figures.Remove(figure);
            Figures.ResetCache();
            if (pawn != null) DiscardSuccessionPawn(pawn);
        }

        internal static void DiscardSuccessionPawn(Pawn pawn)
        {
            if (!pawn.Destroyed && !pawn.Discarded) pawn.Destroy();
            // Pawn.Destroy registers the destroyed pawn with WorldPawns.
            if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
        }

        internal sealed class SuccessionArchive
        {
            private readonly HashSet<Letter> originalLetters = Find.LetterStack.LettersListForReading.ToHashSet();
            private readonly IArchivable[] originalArchive = Find.Archive.ArchivablesListForReading.ToArray();
            private readonly Message[] originalMessages = LiveMessages.ToArray();

            private static List<Message> LiveMessages => AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            internal Message[] Messages => Find.Archive.ArchivablesListForReading.Except(originalArchive).OfType<Message>().ToArray();

            internal void Restore()
            {
                foreach (Letter letter in Find.LetterStack.LettersListForReading.Where(l => !originalLetters.Contains(l)).ToArray())
                    Find.LetterStack.RemoveLetter(letter);
                List<IArchivable> archived = Find.Archive.ArchivablesListForReading;
                foreach (IArchivable item in archived.Except(originalArchive).ToArray()) Find.Archive.Remove(item);
                archived.Clear();
                archived.AddRange(originalArchive);
                LiveMessages.Clear();
                LiveMessages.AddRange(originalMessages);
            }
        }

        internal sealed class SuccessionArrival : IDisposable
        {
            private static readonly Harmony Witness = new Harmony("urekd.livingworld.test.succession");
            private static readonly MethodInfo VanillaWorker = AccessTools.DeclaredMethod(typeof(IncidentWorker_TraderCaravanArrival), "TryExecuteWorker");
            private static readonly MethodInfo MakeLord = AccessTools.DeclaredMethod(typeof(LordMaker), nameof(LordMaker.MakeNewLord));
            private static SuccessionArrival active;
            private const string NoVanillaBody = "expected one vanilla worker body";
            private const string AmbiguousArrival = "ambiguous arrival";

            private readonly LivingWorldComponent comp;
            private readonly Map map;
            private readonly Figure heir;
            private readonly IncidentWorker_TraderCaravanArrival worker;
            private readonly SuccessionArchive archive;
            private readonly HashSet<Lord> originalLords;
            private readonly HashSet<Pawn> originalMapPawns;
            private readonly HashSet<Pawn> originalWorldPawns;
            private readonly List<Pawn> roster = new List<Pawn>();
            private readonly HashSet<Lord> ownedLords = new HashSet<Lord>();
            private readonly IncidentParms parms;
            private int vanillaRuns;
            private int faultHits;
            private bool faultInjected;
            private Lord nestedLord;
            private Pawn faultBystander;

            internal Lord lord;
            internal string Failure { get; private set; }
            internal Message[] Archived => archive.Messages;
            internal Message[] MerchantMessages => Archived.Where(m => m.def == MessageTypeDefOf.PositiveEvent
                && m.lookTargets?.TryGetPrimaryTarget().Thing == heir.pawn).ToArray();

            internal SuccessionArrival(LivingWorldComponent comp, Map map, Figure heir, Settlement town, TraderKindDef kind,
                IncidentWorker_TraderCaravanArrival worker, SuccessionArchive archive)
            {
                this.comp = comp;
                this.map = map;
                this.heir = heir;
                this.worker = worker;
                this.archive = archive;
                originalLords = map.lordManager.lords.ToHashSet();
                originalMapPawns = Find.Maps.SelectMany(m => m.mapPawns.AllPawns).ToHashSet();
                originalWorldPawns = Find.WorldPawns.AllPawnsAliveOrDead.ToHashSet();
                parms = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, map);
                parms.faction = town.Faction;
                parms.traderKind = kind;
                parms.storeGeneratedNeutralPawns = roster;
            }

            internal bool Execute(Settlement town)
            {
                if (active != null) return Skip("another succession arrival is in progress");
                bool parties = LivingWorldMod.Stored.worldParties;
                bool freshWasOn = Patch_PawnGenerator_FreshUnrelated.On;
                int partiesBefore = WorldParty.All.Count, dispatches = Bridge.StatMerchants;
                try
                {
                    active = this;
                    Witness.Patch(VanillaWorker, postfix: new HarmonyMethod(typeof(SuccessionArrival), nameof(RecordVanillaRun)));
                    Witness.Patch(MakeLord, postfix: new HarmonyMethod(typeof(SuccessionArrival), nameof(RecordRosterLord)));
                    // The swap destroys its stand-in, so the vanilla worker needs to generate a fresh roster.
                    if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Enable();
                    int generatedBefore = Patch_PawnGenerator_FreshUnrelated.Seen;
                    LivingWorldMod.Stored.worldParties = false;
                    if (Bridge.PartiesAllowed(town.Faction)) return Skip("caravan dispatch is still enabled");
                    bool executed = worker.TryExecute(parms);
                    if (vanillaRuns != 1) return Skip($"{NoVanillaBody}, observed {vanillaRuns} ({worker.GetType().FullName})");
                    Lord[] arrivals = map.lordManager.lords.Where(l => !originalLords.Contains(l)).ToArray();
                    if (arrivals.Length != 1 || ownedLords.Count != 1 || !ownedLords.Contains(arrivals[0]))
                        return Skip($"{AmbiguousArrival} ({arrivals.Length} new lords, {ownedLords.Count} tied to the fixture roster)");
                    lord = arrivals[0];
                    IncidentContext context = Bridge.ContextOf(lord);
                    return (executed && lord.Map == map && lord.faction == town.Faction && context?.kind == ContextKind.Trade
                        && context.lordId == lord.loadID && context.originId == town.ID && context.factionId == town.Faction.loadID
                        && Patch_PawnGenerator_FreshUnrelated.Seen > generatedBefore
                        && WorldParty.All.Count == partiesBefore && Bridge.StatMerchants == dispatches)
                        || Skip("vanilla arrival did not establish the fresh nearest-town caravan and context");
                }
                finally
                {
                    active = null;
                    LivingWorldMod.Stored.worldParties = parties;
                    if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Disable();
                    Witness.Unpatch(MakeLord, HarmonyPatchType.Postfix, Witness.Id);
                    Witness.Unpatch(VanillaWorker, HarmonyPatchType.Postfix, Witness.Id);
                }
            }

            private bool Skip(string reason)
            {
                Failure = reason;
                // A case that injects a fault wants this refusal: no fixture is missing there.
                Log.Message($"[LivingWorld:test] succession: {(faultInjected ? "the injected fault was refused:" : "SKIP")} {reason}");
                return false;
            }

            private static void RecordVanillaRun(IncidentWorker_TraderCaravanArrival __instance, IncidentParms parms, bool __runOriginal)
            {
                SuccessionArrival arrival = active;
                if (__runOriginal && arrival != null && __instance == arrival.worker && parms == arrival.parms)
                    arrival.vanillaRuns++;
            }

            private static void RecordRosterLord(Lord __result, Map map, IEnumerable<Pawn> startingPawns, bool __runOriginal)
            {
                SuccessionArrival arrival = active;
                if (__runOriginal && arrival != null && map == arrival.map && __result?.LordJob is LordJob_TradeWithColony
                    && __result.faction == arrival.parms.faction && !arrival.originalLords.Contains(__result)
                    && arrival.roster.Count > 0 && startingPawns is List<Pawn> pawns && pawns.SequenceEqual(arrival.roster))
                    arrival.ownedLords.Add(__result);
            }

            // Both faults run while the heir is unavailable, so neither can consume the first swap.
            internal static void CheckFaults(SuccessionFixture fixture)
            {
                var fault = new Harmony("urekd.livingworld.test.succession.fault");
                using (SuccessionArrival bypass = fixture.Arrival())
                {
                    bypass.faultInjected = true;
                    fault.Patch(VanillaWorker, prefix: new HarmonyMethod(typeof(SuccessionArrival), nameof(BypassVanillaWorker)));
                    try
                    {
                        Expect(!bypass.Execute(fixture.town) && bypass.faultHits == 1 && bypass.Failure?.StartsWith(NoVanillaBody, StringComparison.Ordinal) == true,
                            "succession: a skipped vanilla worker did not fire once and report the replacement bypass");
                    }
                    finally
                    {
                        fault.Unpatch(VanillaWorker, HarmonyPatchType.Prefix, fault.Id);
                    }
                }

                Pawn bystander = fixture.map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.GetLord() == null);
                if (bystander == null)
                {
                    Log.Message("[LivingWorld:test] succession: SKIP ambiguous arrival fault has no preexisting map pawn");
                    Expect(false, "succession: ambiguous arrival fault fixture missing");
                    return;
                }
                var duty = bystander.mindState.duty;
                SuccessionArrival nested = fixture.Arrival();
                nested.faultBystander = bystander;
                nested.faultInjected = true;
                fault.Patch(VanillaWorker, postfix: new HarmonyMethod(typeof(SuccessionArrival), nameof(AddNestedLord)));
                try
                {
                    using (nested)
                        Expect(!nested.Execute(fixture.town) && nested.faultHits == 1 && nested.Failure?.StartsWith(AmbiguousArrival, StringComparison.Ordinal) == true,
                            "succession: the second caravan lord fault did not fire once and report the ambiguity");
                    Expect(nested.nestedLord != null && fixture.map.lordManager.lords.Contains(nested.nestedLord)
                        && bystander.Spawned && bystander.Map == fixture.map && bystander.GetLord() == nested.nestedLord,
                        "succession: arrival cleanup touched the unrelated lord or its preexisting map pawn");
                }
                finally
                {
                    fault.Unpatch(VanillaWorker, HarmonyPatchType.Postfix, fault.Id);
                    if (nested.nestedLord != null && fixture.map.lordManager.lords.Contains(nested.nestedLord))
                    {
                        nested.nestedLord.RemovePawn(bystander);
                        fixture.map.lordManager.RemoveLord(nested.nestedLord);
                    }
                    bystander.mindState.duty = duty;
                }
            }

            private static bool BypassVanillaWorker(IncidentParms parms, ref bool __result)
            {
                SuccessionArrival arrival = active;
                if (arrival == null || parms != arrival.parms) return true;
                arrival.faultHits++;
                __result = true;
                return false;
            }

            private static void AddNestedLord(IncidentParms parms, bool __runOriginal, bool __result)
            {
                SuccessionArrival arrival = active;
                Pawn pawn = arrival?.faultBystander;
                if (!__runOriginal || !__result || pawn == null || parms != arrival.parms) return;
                arrival.faultHits++;
                arrival.nestedLord = LordMaker.MakeNewLord(pawn.Faction, new LordJob_TradeWithColony(pawn.Faction, pawn.Position), arrival.map, new[] { pawn });
            }

            internal bool HeirSwapped => lord != null && heir.pawn.Spawned && heir.pawn.GetLord() == lord
                && TraderCaravanUtility.FindTrader(lord) == heir.pawn
                && heir.pawn.mindState.wantsToTradeWithColony && heir.pawn.TraderKind == parms.traderKind
                && roster.Any(p => p != heir.pawn && p.GetTraderCaravanRole() == TraderCaravanRole.Trader && !lord.ownedPawns.Contains(p));

            public void Dispose()
            {
                Pawn[] pawns = roster.Append(heir.pawn).Where(p => p != null && !originalMapPawns.Contains(p)).Distinct().ToArray();
                foreach (Pawn p in pawns)
                {
                    if (!originalWorldPawns.Contains(p))
                        DiscardSuccessionPawn(p);
                    else if (p.Destroyed || p.Discarded)
                        Expect(false, "succession: the vanilla caravan lost a preexisting pawn");
                    else
                    {
                        p.GetLord()?.RemovePawn(p);
                        if (p.Spawned) p.DeSpawn();
                        if (!Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
                    }
                }
                foreach (Lord l in ownedLords)
                {
                    if (map.lordManager.lords.Contains(l))
                    {
                        if (l.ownedPawns.Count > 0)
                        {
                            Expect(false, "succession: fixture lord still has pawns outside the fixture roster");
                            continue;
                        }
                        map.lordManager.RemoveLord(l);
                    }
                    comp.contexts.RemoveAll(c => c.lordId == l.loadID);
                }
                archive.Restore();
                var removed = pawns.Where(p => !originalWorldPawns.Contains(p)).ToArray();
                if (removed.Length > 0)
                {
                    Expect(removed.All(p => (p.Destroyed || p.Discarded) && !Find.WorldPawns.Contains(p)),
                        "succession: a fixture arrival pawn survived cleanup");
                    Log.Message("[LivingWorld:test] succession: disposed roster " + string.Join(" ", removed.Select(p => p.GetUniqueLoadID())));
                }
            }
        }

        internal static bool HandoffTextMatches(string text, Figure heir, Figure predecessor, Settlement town, ThingDef good, int count, bool agreement)
        {
            if (text.NullOrEmpty()) return false;
            string remaining = text.StripTags();
            var names = new[] { heir.pawn.Name?.ToStringShort, predecessor.name, town.Label };
            // Consume each name separately so a shared family name cannot witness both people.
            foreach (string name in names.OrderByDescending(n => n?.Length ?? 0))
            {
                if (name.NullOrEmpty()) return false;
                string value = name.StripTags();
                int index = remaining.IndexOf(value, StringComparison.OrdinalIgnoreCase);
                if (index < 0) return false;
                remaining = remaining.Remove(index, value.Length);
            }
            return remaining.Contains(good.label.StripTags(), StringComparison.OrdinalIgnoreCase) == agreement
                && System.Text.RegularExpressions.Regex.IsMatch(remaining, $@"(?<!\d){count}(?!\d)") == agreement;
        }

        private static string OrdinaryReturn(Figure heir, Settlement town, int visits) =>
            "LW_MerchantReturns".Translate(heir.pawn.Named("PAWN"), town.Label.Named("HOME"), visits.Named("VISITS"));

        private static bool MessageMatches(SuccessionArrival arrival, string expected) =>
            arrival.MerchantMessages is { Length: 1 } messages && messages[0].text == expected.CapitalizeFirst();

        private static void SuccessionBeforeSave()
        {
            using SuccessionFixture fixture = PrepareSuccession(handoverTownId);
            if (fixture == null || !fixture.Retire())
            {
                Log.Message("[LivingWorld:test] succession: SKIP no separate nearest-town funded heir fixture");
                Expect(false, "succession: required fixture missing");
                return;
            }

            var (comp, map, town, heir, predecessor) = (fixture.comp, fixture.map, fixture.town, fixture.heir, fixture.predecessor);
            var order = Order(heir);
            int faction = heir.factionId;
            int failedLordId;
            heir.factionId = -1;
            try
            {
                SuccessionArrival.CheckFaults(fixture);
                using (var failed = fixture.Arrival())
                {
                    Expect(!heir.Available && failed.Execute(town) && TraderCaravanUtility.FindTrader(failed.lord) != null
                        && !failed.HeirSwapped && heir.visits == 0 && failed.MerchantMessages.Length == 0,
                        "succession: unavailable heir did not leave a registered context with a vanilla trader, zero visits and no message");
                    failedLordId = failed.lord?.loadID ?? -1;
                }
            }
            finally
            {
                heir.factionId = faction;
            }

            SuccessionGuards(comp, map, town, heir, predecessor);
            bool IsHandoff(string text, bool agreement) => HandoffTextMatches(text, heir, predecessor, town, order.def, order.count, agreement);
            using (var first = fixture.Arrival())
            {
                Expect(first.Execute(town) && first.lord.loadID != failedLordId && first.HeirSwapped && heir.visits == 1 && Order(heir) == order,
                    "succession: the fresh vanilla lord did not swap in the heir with the inherited order and first visit");
                Expect(first.MerchantMessages is { Length: 1 } messages && IsHandoff(messages[0].text, agreement: true),
                    "succession: first archived PositiveEvent did not name the heir, predecessor, town and agreement with the heir as look target");
                if (first.lord != null)
                {
                    int count = first.Archived.Length;
                    int contexts = comp.contexts.Count;
                    IncidentContext context = Bridge.ContextOf(first.lord);
                    Bridge.Notify_LordMade(first.lord, map);
                    Expect(context != null && ReferenceEquals(context, Bridge.ContextOf(first.lord))
                        && comp.contexts.Count == contexts && heir.visits == 1 && first.Archived.Length == count,
                        "succession: redelivery duplicated the visit, context or message");
                }
            }

            void FirstVisit(string label, bool? agreement)
            {
                heir.visits = 0;
                using var arrival = fixture.Arrival();
                Expect(arrival.Execute(town) && arrival.HeirSwapped && heir.visits == 1, $"succession: {label} did not reach the first swap");
                bool matches = agreement.HasValue
                    ? arrival.MerchantMessages is { Length: 1 } messages && IsHandoff(messages[0].text, agreement.Value)
                    : MessageMatches(arrival, OrdinaryReturn(heir, town, 1));
                Expect(matches, $"succession: {label} had the wrong archived message");
            }

            int graceBoundary = Find.TickManager.TicksGame - GenDate.TicksPerDay * Commissions.DueDays;
            try
            {
                heir.ClearCommission();
                FirstVisit("cleared order", agreement: false);
                (heir.commissionDef, heir.commissionCount, heir.commissionPrice, heir.commissionDue, heir.commissionId) =
                    (order.def, order.count, order.price, graceBoundary - 1, order.id);
                FirstVisit("lapsed order", agreement: false);
                (heir.commissionDef, heir.commissionCount, heir.commissionPrice, heir.commissionDue, heir.commissionId) =
                    (order.def, order.count, order.price, graceBoundary, -1);
                FirstVisit("legacy order at grace boundary", agreement: true);
                (heir.commissionDef, heir.commissionCount, heir.commissionPrice, heir.commissionDue, heir.commissionId) = order;
                heir.successorOf = int.MaxValue;
                FirstVisit("missing predecessor", agreement: null);
                heir.successorOf = predecessor.id;

                MapParent parent = map.info.parent;
                IncidentContext scope = Bridge.Scope;
                try
                {
                    map.info.parent = town;
                    Bridge.Scope = new IncidentContext { kind = ContextKind.Trade, originId = town.ID, originName = town.Label, factionId = faction };
                    Expect(!map.IsPlayerHome, "succession: scoped away map still counts as a player home");
                    FirstVisit("scoped non-home", agreement: null);
                }
                finally
                {
                    Bridge.Scope = scope;
                    map.info.parent = parent;
                }

                using var later = fixture.Arrival();
                Expect(later.Execute(town) && later.HeirSwapped && heir.visits == 2 && MessageMatches(later, OrdinaryReturn(heir, town, 2)),
                    "succession: the first non-home swap did not consume eligibility for the later home swap");
            }
            finally
            {
                heir.visits = 1;
                heir.successorOf = predecessor.id;
                (heir.commissionDef, heir.commissionCount, heir.commissionPrice, heir.commissionDue, heir.commissionId) = order;
            }
            heir.pawn.inventory.DestroyAll();
            successionPredecessorId = predecessor.id;
            successionHeirId = heir.id;
            fixture.KeepForReload();
            Log.Message($"[LivingWorld:test] succession: vanilla arrivals, archive and guards checked for figures {successionPredecessorId} and {successionHeirId} before save");
        }

        private static void SuccessionSaveClean()
        {
            if (successionHeirId < 0) return;
            bool FixtureLetter(ChoiceLetter_Commission letter) => letter.figureId == successionPredecessorId || letter.figureId == successionHeirId;
            Expect(!Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Commission>().Any(FixtureLetter),
                "succession: a fixture commission letter remains on the letter stack before save");
            Expect(!Find.Archive.ArchivablesListForReading.OfType<ChoiceLetter_Commission>().Any(FixtureLetter),
                "succession: a fixture commission letter remains in the archive before save");
        }

        private static void SuccessionGuards(LivingWorldComponent comp, Map map, Settlement town, Figure heir, Figure predecessor)
        {
            ref uint seed = ref AccessTools.StaticFieldRefAccess<uint>(typeof(Rand), "seed");
            ref uint iterations = ref AccessTools.StaticFieldRefAccess<uint>(typeof(Rand), "iterations");
            Stack<ulong> stack = AccessTools.StaticFieldRefAccess<Stack<ulong>>(typeof(Rand), "stateStack");
            ulong[] stackBefore = stack.ToArray();
            var before = (seed, iterations, comp.IdHighWater, comp.chronicle.Count, comp.chronicle.Revision, heir.visits, heir.successorOf, Order(heir));
            TaggedString? Select() => Figures.MerchantSuccessionMessage(heir, town, map);
            Expect(HandoffTextMatches(Select()?.Resolve(), heir, predecessor, town, heir.commissionDef, heir.commissionCount, agreement: true),
                "succession: eligible live selector did not choose the handoff");
            bool prepared = comp.preparedForRemoval;
            try
            {
                using (SimClock.History(-1))
                    Expect(Select() == null, "succession: selector was active during history");
                comp.preparedForRemoval = true;
                Expect(Select() == null, "succession: selector was active after preparing for removal");
            }
            finally
            {
                comp.preparedForRemoval = prepared;
            }
            bool offThread = false;
            TaggedString? foreign = Task.Run(() =>
            {
                offThread = !UnityData.IsInMainThread;
                return Select();
            }).GetAwaiter().GetResult();
            Expect(offThread && foreign == null, "succession: off-thread selector probe missed or produced a handoff");
            Expect(stack.SequenceEqual(stackBefore)
                && before == (seed, iterations, comp.IdHighWater, comp.chronicle.Count, comp.chronicle.Revision, heir.visits, heir.successorOf, Order(heir)),
                "succession: selector changed RNG, ids, Chronicle or the inherited figure state");
        }

        private static void SuccessionAfterReload()
        {
            if (successionHeirId < 0) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Figure heir = Figures.ById(successionHeirId), predecessor = Figures.ById(successionPredecessorId);
            Map map = Neighbourhood.Home;
            Settlement town = heir == null ? null : LivingWorldComponent.WorldObjectById(heir.homeId) as Settlement;
            try
            {
                if (map == null || town == null || heir?.Available != true || heir.visits != 1
                    || predecessor?.status != FigureStatus.Retired || heir.successorOf != predecessor.id
                    || town != Bridge.NearestSettlement(town.Faction, map.Tile) || PurchaseOrders.OriginFor(town.Faction, map) != null)
                {
                    Expect(false, "succession: save/reload lost the visited heir, their predecessor or the nearest-town fixture");
                    return;
                }

                TraderKindDef kind = SuccessionTraderKind(town.Faction);
                IncidentWorker_TraderCaravanArrival worker = SuccessionWorker();
                if (kind == null || worker == null)
                {
                    Expect(false, "succession: after reload the trader worker or trader kind is unavailable");
                    return;
                }
                using var arrival = new SuccessionArrival(comp, map, heir, town, kind, worker, new SuccessionArchive());
                Expect(arrival.Execute(town) && arrival.HeirSwapped && heir.visits == 2 && MessageMatches(arrival, OrdinaryReturn(heir, town, 2)),
                    "succession: the fresh lord after reloading did not archive a single ordinary return");
                Log.Message("[LivingWorld:test] succession: later vanilla arrival and archive checked after reload");
            }
            finally
            {
                RemoveSuccessionFigure(comp, heir, heir?.pawn);
                RemoveSuccessionFigure(comp, predecessor, predecessor?.pawn);
            }
        }
    }
}
