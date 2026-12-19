using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LivingWorld.Testing
{
    internal static partial class CommsHubChecks
    {
        private static Command_Action beforeReload;

        internal static void Register()
        {
            if (AutoTest.Plan == "commshub")
            {
                AutoTest.BeforeSave.Add(() => RadioHooks.Patch(SaveGame, postfix: RadioHook(nameof(CheckRadioAfterSave))));
                AutoTest.AfterReload.Add(CheckRadioAfterReload);
                AutoTest.Checks.Add(() => radioProblems);
            }
            if (AutoTest.Plan != "diplomacy") return;
            AutoTest.OnBegin.Add(() =>
            {
                // Establish-or-skip downstream: the lifecycle case asserts on this command across the save boundary, so take the first
                // talkable town that actually has one (a town whose faction lost its state has none, and the case would judge a gap it did not make).
                Settlement town = Find.WorldObjects.Settlements.FirstOrDefault(t => IsTalkableTown(t) && CommandFor(t) != null);
                beforeReload = town == null ? null : CommandFor(town);
            });
            AutoTest.Checks.Add(Check);
        }

        private static readonly Harmony RadioHooks = new("urekd.livingworld.test.regionaldesk");
        private static readonly MethodInfo SaveGame = AccessTools.Method(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SaveGame));
        private static readonly MethodInfo GreetingBuilder = AccessTools.Method(typeof(FactionDialogMaker), nameof(FactionDialogMaker.FactionDialogFor));
        private static readonly MethodInfo CloseRequest = AccessTools.Method(typeof(Window), nameof(Window.OnCloseRequest));
        private static readonly List<string> radioProblems = new();
        private static Action replayAfterReload;
        private static Action<DiaNode> beforeConstructor;
        private static Window veto;
        private static DiaNode Greeting(Dialog_Negotiation dialog) => Field<DiaNode>(dialog, "curNode");
        private static string Label(DiaOption option) => Field<string>(option, "text");
        private static string DisconnectLabel => "(" + "Disconnect".Translate() + ")";
        private static DiaOption Choice(Dialog_Negotiation dialog, string text) => Greeting(dialog).options.Single(o => Label(o) == text);
        private static void Activate(DiaOption option) => Traverse.Create(option).Method("Activate").GetValue();
        private static void ObserveGreeting(DiaNode __result) => beforeConstructor?.Invoke(__result);
        private static bool VetoClose(Window __instance) => __instance != veto;
        private static HarmonyMethod RadioHook(string name) => new(typeof(CommsHubChecks), name);

        private static void CheckRadioAfterSave()
        {
            // This world is discarded after the midpoint save, before another tick or save.
            using var radio = new RadioFixture();
            var cases = new List<Action<RadioFixture>> { CheckAlly, CheckConstructor, CheckHostile, CheckHandoff };
            if (ModsConfig.IsActive("oskarpotocki.vfe.empire")) cases.Insert(2, CheckEmpire);
            int executed = 0;
            string setup = Run("fixture", radio.SetUp, "regional-desk");
            if (setup != null) radioProblems.Add(setup);
            else
                foreach (var check in cases)
                {
                    string problem = Run(check.Method.Name, () => check(radio), "regional-desk");
                    if (problem?.Contains(": SKIP ", StringComparison.Ordinal) != true) executed++;
                    if (problem != null) radioProblems.Add(problem);
                    Find.WindowStack.WindowOfType<Dialog_Negotiation>()?.Close(doCloseSound: false);
                }
            Log.Message($"[LivingWorld:test] regional-desk required={cases.Count} executed={executed}");
        }

        private static void CheckRadioAfterReload()
        {
            RadioHooks.Unpatch(SaveGame, HarmonyPatchType.Postfix, RadioHooks.Id);
            string problem = Run("reloaded desk", replayAfterReload ?? (() => Expect(false, "missing paid sender across reload")), "regional-desk");
            if (problem != null) radioProblems.Add(problem);
            replayAfterReload = null;
        }

        private static (int parties, int silver) DispatchState() => (WorldParty.All.Count, Demands.ColonySilver(Neighbourhood.Home));

        private static void CheckHostile(RadioFixture radio)
        {
            radio.SetRelation(FactionRelationKind.Hostile);
            var stockCall = radio.Dial();
            stockCall.soundClose = null;
            ulong stockRandom = RandomAfter(Choice(stockCall, DisconnectLabel));
            int gift = PlayerDiplomacy.SuggestedGift();
            Thing stock = ThingMaker.MakeThing(ThingDefOf.Silver);
            stock.stackCount = gift;
            GenSpawn.Spawn(stock, radio.Caller.Position, radio.Map);
            try
            {
                var greeting = radio.Dial();
                var option = radio.Shortcut(greeting);
                var options = Greeting(greeting).options;
                Expect(option != null && options.IndexOf(option) + 1 == options.IndexOf(Choice(greeting, DisconnectLabel)),
                    "powered call did not offer Regional desk before Disconnect");
                var before = HandoffState(radio.Faction);
                Expect(RandomAfter(option) == stockRandom && HandoffState(radio.Faction) == before,
                    "opening the desk changed simulation state or used different RNG from stock Disconnect");
                var desk = OpenDesk;
                Expect(!Find.WindowStack.IsOpen(greeting) && desk != null && Field<Faction>(desk, "faction") == radio.Faction,
                    "radio did not open the called faction's desk");
                Activate(option);
                Expect(Find.WindowStack.Windows.OfType<Dialog_Diplomacy>().SingleOrDefault() == desk, "replayed shortcut opened another desk");
                CheckRadioRemoval(radio, desk, gift);
            }
            finally { if (!stock.Destroyed) stock.Destroy(); }
        }

        private static (int, int, int, (int, int)) HandoffState(Faction faction) =>
            (faction.PlayerGoodwill, LivingWorldComponent.Instance.IdHighWater,
                Field<int>(Find.UniqueIDsManager, "nextWorldObjectID"), DispatchState());

        private static ulong RandomAfter(DiaOption option)
        {
            Rand.PushState(20261127);
            try
            {
                Activate(option);
                return Traverse.Create(typeof(Rand)).Property("StateCompressed").GetValue<ulong>();
            }
            finally { Rand.PopState(); }
        }

        private static object Snapshot(DiaOption o) =>
            (o, Label(o), o.disabled, o.disabledReason, o.resolveTree, o.action, o.link, o.linkLateBind, o.hyperlink);

        private static void CheckAlly(RadioFixture radio)
        {
            radio.SetRelation(FactionRelationKind.Ally);
            Faction faction = radio.Faction;
            var saved = (LivingWorldMod.Settings.requestedCaravansWalk, faction.lastTraderRequestTick);
            LivingWorldMod.Settings.requestedCaravansWalk = false;
            faction.lastTraderRequestTick = -9999999;
            try
            {
                object[] native = null;
                var greeting = radio.Dial(change: root => native = root.options.Select(Snapshot).ToArray());
                DiaNode initial = Greeting(greeting);
                DiaOption desk = radio.Shortcut(greeting);
                Expect(desk != null && native.SequenceEqual(initial.options.Where(o => o != desk).Select(Snapshot))
                    && initial.options.All(o => o.dialog == greeting), "native or foreign options changed identity, order or behavior");
                var trader = Choice(greeting, "RequestTrader".Translate(-Faction.OfPlayer.CalculateAdjustedGoodwillChange(faction, -15)));
                string aid = "RequestMilitaryAid".Translate(-Faction.OfPlayer.CalculateAdjustedGoodwillChange(faction, -25));
                Expect(initial.options.Any(o => Label(o).StartsWith(aid, StringComparison.Ordinal)), "ally greeting lost stock aid");
                Fixture(!trader.disabled && trader.link != null, "native trader branch unavailable: " + trader.disabledReason);
                Activate(trader);
                Expect(Greeting(greeting) == trader.link, "Request trader did not follow its native branch");
                Activate(desk);
                Expect(OpenDesk == null, "cached shortcut opened from the trader subnode");
                Activate(Choice(greeting, "GoBack".Translate()));
                Expect(Greeting(greeting) != initial && radio.Shortcut(greeting) == null, "Back did not rebuild the stock greeting");
                var redial = radio.Redial(greeting);
                if (!ModsConfig.IsActive("orion.hospitality")) return;
                DiaNode root = Greeting(redial);
                var invite = Choice(redial, "InviteGuests".Translate());
                Fixture(!invite.disabled && invite.link != null, "Hospitality invitation unavailable: " + invite.disabledReason);
                Activate(invite);
                Activate(Choice(redial, "OK".Translate()));
                Expect(Greeting(redial) != root && radio.Shortcut(redial) == null, "Hospitality OK did not rebuild the greeting");
                Choice(redial, "InviteGuests".Translate());
                radio.Redial(redial);
            }
            finally { (LivingWorldMod.Settings.requestedCaravansWalk, faction.lastTraderRequestTick) = saved; }
        }

        private static void CheckEmpire(RadioFixture radio)
        {
            Faction empire = Faction.OfEmpire;
            var title = DefDatabase<RoyalTitleDef>.GetNamedSilentFail("VFEE_Archcount");
            var permit = DefDatabase<RoyalTitlePermitDef>.GetNamedSilentFail("VFEI_CallTrooperPlatoon");
            var royalty = radio.Caller.royalty;
            Fixture(empire?.leader is { Dead: false } && title != null && permit != null && royalty != null, "missing VFE Empire title, permit or caller");
            royalty.SetTitle(empire, title, grantRewards: false, sendLetter: false);
            royalty.AddPermit(permit, empire);
            var greeting = radio.Dial(empire);
            Pawn heir = royalty.GetHeir(empire);
            string label = (heir == null ? "RequestSetRoyalHeir" : "RequestChangeRoyalHeir").Translate(
                radio.Caller.Named("HOLDER"), title.GetLabelCapFor(radio.Caller).Named("TITLE"), heir.Named("HEIR"));
            Expect(royalty.HasPermit(permit, empire) && radio.Shortcut(greeting) != null && Choice(greeting, label).link != null,
                "VFE Empire greeting lost its royal heir option");
        }

        private static void CheckConstructor(RadioFixture radio)
        {
            var faction = radio.Faction;
            var caller = radio.Caller;
            void Reject(string reason, Action<DiaNode> change, Action restore = null)
            {
                try
                {
                    var greeting = radio.Dial(change: change);
                    Expect(radio.Shortcut(greeting) == null, reason + " allowed the shortcut");
                    greeting.Close(doCloseSound: false);
                }
                finally { restore?.Invoke(); }
            }
            Reject("duplicate Disconnect", root =>
            {
                var valid = new DiaNode(root.text) { options = { new DiaOption(DisconnectLabel) { resolveTree = true } } };
                var nonRadio = new Dialog_Negotiation(caller, faction, valid, radioMode: false);
                var postfix = AccessTools.Method(typeof(CommsRegionalDesk), "Postfix");
                void Deliver(Dialog_Negotiation dialog, bool ran, Pawn pawn, ICommunicable target, DiaNode node) =>
                    postfix.Invoke(null, new object[] { dialog, ran, pawn, target, node, true });
                Deliver(null, true, caller, faction, valid);
                Deliver(nonRadio, true, null, faction, valid);
                Deliver(nonRadio, true, caller, null, valid);
                Deliver(nonRadio, true, caller, faction, null);
                Deliver(nonRadio, false, caller, faction, valid);
                Expect(radio.Shortcut(nonRadio) == null, "nonradio, null or skipped constructor gained the shortcut");
                root.options.Add(new DiaOption(DisconnectLabel) { resolveTree = true });
            });

            // Change availability after the stock job starts, before its constructor runs.
            var tongue = caller.health.hediffSet.GetNotMissingParts().First(part => part.def.defName == "Tongue");
            Hediff silence = null;
            Reject("lost Talking", _ => silence = caller.health.AddHediff(HediffDefOf.MissingBodyPart, tongue),
                () => { if (silence != null) caller.health.RemoveHediff(silence); });
            Pawn leader = faction.leader;
            Reject("unavailable leader", _ => faction.leader = null, () => faction.leader = leader);
            var flare = GameConditionMaker.MakeCondition(DefDatabase<GameConditionDef>.GetNamed("SolarFlare"), 60);
            Reject("solar flare", _ => radio.Map.gameConditionManager.RegisterCondition(flare), flare.End);
        }

        private static void CheckHandoff(RadioFixture radio)
        {
            var stack = Find.WindowStack;
            var greeting = radio.Dial();
            Action open = radio.Entry(greeting);
            var maps = Find.Maps;
            int index = maps.IndexOf(radio.Map);
            maps.RemoveAt(index);
            try { open(); Expect(stack.IsOpen(greeting) && OpenDesk == null, "detached map allowed handoff"); }
            finally { maps.Insert(index, radio.Map); }
            veto = greeting;
            RadioHooks.Patch(CloseRequest, prefix: RadioHook(nameof(VetoClose)));
            try { open(); Expect(stack.IsOpen(greeting) && OpenDesk == null, "close veto did not leave the greeting usable"); }
            finally
            {
                RadioHooks.Unpatch(CloseRequest, HarmonyPatchType.Prefix, RadioHooks.Id);
                veto = null;
            }
            var competing = new Dialog_Negotiation(radio.Caller, radio.Faction, new DiaNode(""), radioMode: false);
            greeting.closeAction = () => { open(); stack.Add(competing); };
            open();
            Expect(!stack.IsOpen(greeting) && stack.IsOpen(competing) && OpenDesk == null, "close hook reentered or displaced a negotiation");
            competing.Close(doCloseSound: false);
            Action removedConsole = radio.Entry(radio.Dial());
            radio.Console.DeSpawn();
            removedConsole();
            Expect(OpenDesk == null, "despawned console allowed handoff");
        }

        private static void CheckRadioRemoval(RadioFixture radio, Dialog_Diplomacy desk, int gift)
        {
            Action send = Sender(desk, "LW_Dipl_PeaceGift".Translate(gift), requireEnabled: true);
            Fixture(send != null && Field<string>(desk, "cannot") == null, "paid peace offer unavailable");
            var world = LivingWorldComponent.Instance;
            var pending = radio.Dial();
            Action entry = radio.Entry(pending);
            Game game = Current.Game;
            void Replay(string phase, Dialog_Diplomacy expectedDesk)
            {
                var before = DispatchState();
                send();
                entry();
                var after = DispatchState();
                Expect(after == before && OpenDesk == expectedDesk,
                    $"stale radio action {phase} (parties +{after.parties - before.parties}, silver -{before.silver - after.silver})");
            }
            replayAfterReload = () =>
            {
                Expect(Current.Game != game, "midpoint save did not reload");
                Replay("after reload", null);
            };

            LivingWorldMod.PrepareForRemoval();
            try { Replay("after removal", desk); }
            finally { LivingWorldMod.ReEnable(world); }
            Fixture(PlayerDiplomacy.CannotSend(radio.Faction) == null && DispatchState().silver >= gift, "paid dispatch could not resume");
            Replay("after re-enable", desk);
            Expect(Find.WindowStack.IsOpen(pending), "an expired shortcut closed the greeting");
            pending.Close(doCloseSound: false);
            CheckExpiredFactionPin(desk);
            desk.Close(doCloseSound: false);
            radio.Entry(radio.Dial())();
            Expect(OpenDesk != null, "fresh desk failed after re-enable");
        }

        static partial void CheckExpiredFactionPin(Dialog_Diplomacy desk);

        internal sealed class RadioFixture : IDisposable
        {
            private Building battery;
            private FactionRelation outward, inward;
            private (FactionRelationKind outward, FactionRelationKind inward, int goodwill) originalRelation;
            private StoryWatcher_PopAdaptation populationAdaptation;
            private float originalAdaptDays;
            internal Map Map { get; } = Neighbourhood.Home;
            internal Pawn Caller { get; private set; }
            internal Faction Faction { get; private set; }
            internal Building_CommsConsole Console { get; private set; }

            internal void SetUp()
            {
                Fixture(Map != null, "radio has no Surface home");
                Faction = Find.WorldObjects.Settlements.Where(IsTalkableTown).Select(t => t.Faction).FirstOrDefault(f =>
                    f.leader is { Dead: false, Spawned: false } && f.def.canRequestTraders && f.def.canRequestMilitaryAid
                    && !PlayerDiplomacy.PeaceCapped(f) && PlayerDiplomacy.CannotSend(f) == null);
                Fixture(Faction != null, "no callable faction with trader, aid and paid peace");
                ThingDef batteryDef = DefDatabase<ThingDef>.GetNamed("Battery"), consoleDef = ThingDefOf.CommsConsole;
                IntVec3 near = Map.mapPawns.FreeColonistsSpawned.FirstOrDefault()?.Position ?? Map.Center;
                IntVec3 BatteryCell(IntVec3 cell) => cell + IntVec3.East * 3;
                bool Clear(ThingDef def, IntVec3 cell) => GenAdj.OccupiedRect(cell, Rot4.North, def.size)
                    .All(c => c.InBounds(Map) && c.Standable(Map) && c.GetThingList(Map).All(t => t.def.category == ThingCategory.Filth));
                IntVec3 location = GenRadial.RadialCellsAround(near, 15f, useCenter: false).FirstOrFallback(cell =>
                {
                    var interact = ThingUtility.InteractionCellWhenAt(consoleDef, cell, Rot4.North, Map);
                    return Clear(consoleDef, cell) && Clear(batteryDef, BatteryCell(cell)) && interact.InBounds(Map)
                        && interact.Standable(Map) && interact.GetFirstPawn(Map) == null;
                }, IntVec3.Invalid);
                Fixture(location.IsValid, "no clear radio fixture site");
                battery = (Building)GenSpawn.Spawn(batteryDef, BatteryCell(location), Map, Rot4.North);
                Console = (Building_CommsConsole)GenSpawn.Spawn(consoleDef, location, Map, Rot4.North);
                var charge = battery.GetComp<CompPowerBattery>();
                var consumer = Console.GetComp<CompPowerTrader>();
                charge.SetStoredEnergyPct(1f);
                Map.powerNetManager.UpdatePowerNetsAndConnections_First();
                PowerNet network = charge.PowerNet;
                Fixture(network != null && consumer.PowerNet == network && network.batteryComps.Count == 1 && network.powerComps.Count == 1
                    && network.transmitters.All(c => c.parent == battery || c.parent == Console)
                    && network.connectors.All(c => c.parent == battery || c.parent == Console), "radio power network was not isolated");
                consumer.PowerOn = true;
                float stored = charge.StoredEnergy;
                network.PowerNetTick();
                Fixture(Console.CanUseCommsNow && charge.StoredEnergy < stored, "isolated battery did not power the console");
                // Generating a player colonist resets the storyteller's population adaptation.
                populationAdaptation = Find.StoryWatcher.watcherPopAdaptation;
                originalAdaptDays = populationAdaptation.AdaptDays;
                Caller = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, RimWorld.Faction.OfPlayer,
                    forceGenerateNewPawn: true, canGeneratePawnRelations: false, forceNoGear: true, forbidAnyTitle: true,
                    validatorPostGear: p => p.health.capacities.CapableOf(PawnCapacityDefOf.Talking)
                        && p.skills?.GetSkill(SkillDefOf.Social).TotallyDisabled == false));
                GenSpawn.Spawn(Caller, Console.InteractionCell, Map);
                outward = Faction.RelationWith(RimWorld.Faction.OfPlayer);
                inward = RimWorld.Faction.OfPlayer.RelationWith(Faction);
                originalRelation = (outward.kind, inward.kind, outward.baseGoodwill);
                RadioHooks.Patch(GreetingBuilder, postfix: new HarmonyMethod(typeof(CommsHubChecks), nameof(ObserveGreeting)) { priority = Priority.Last });
            }

            internal DiaOption Shortcut(Dialog_Negotiation greeting) => Greeting(greeting).options
                .SingleOrDefault(o => Label(o) == "LW_CommsRegionalDesk_Open".Translate(Map.Parent.LabelCap).Resolve());

            internal Action Entry(Dialog_Negotiation greeting) =>
                Shortcut(greeting)?.action ?? throw new InvalidOperationException("missing shortcut on a powered stock call");

            internal Dialog_Diplomacy OpenCallDesk()
            {
                Entry(Dial())();
                return OpenDesk;
            }

            internal Dialog_Negotiation Redial(Dialog_Negotiation greeting)
            {
                Activate(Choice(greeting, DisconnectLabel));
                Expect(!Find.WindowStack.IsOpen(greeting), "stock Disconnect did not close the call");
                var redial = Dial();
                Expect(Shortcut(redial) != null, "Regional desk did not return on redial");
                return redial;
            }

            internal void SetRelation(FactionRelationKind relation)
            {
                outward.kind = inward.kind = relation;
                outward.baseGoodwill = relation == FactionRelationKind.Ally ? 100 : -100;
            }

            internal Dialog_Negotiation Dial(Faction faction = null, Action<DiaNode> change = null)
            {
                faction ??= Faction;
                var job = JobMaker.MakeJob(JobDefOf.UseCommsConsole, Console);
                job.commTarget = faction;
                job.playerForced = true;
                var previous = Find.WindowStack.WindowOfType<Dialog_Negotiation>();
                beforeConstructor = change;
                try
                {
                    Caller.jobs.StartJob(job, JobCondition.InterruptForced, tag: JobTag.Misc, addToJobsThisTick: false);
                    for (int tick = 0; tick < 10 && Caller.CurJob == job; tick++) Caller.jobs.JobTrackerTick();
                    var greeting = Find.WindowStack.WindowOfType<Dialog_Negotiation>();
                    Fixture(greeting != null && greeting != previous && Field<ICommunicable>(greeting, "commTarget") == faction,
                        "stock console job did not open a fresh call");
                    return greeting;
                }
                finally { beforeConstructor = null; }
            }

            public void Dispose()
            {
                try
                {
                    RadioHooks.Unpatch(GreetingBuilder, HarmonyPatchType.Postfix, RadioHooks.Id);
                    if (inward != null) (outward.kind, inward.kind, outward.baseGoodwill) = originalRelation;
                    Caller?.Destroy();
                    Console?.Destroy();
                    battery?.Destroy();
                    Map?.powerNetManager.UpdatePowerNetsAndConnections_First();
                }
                finally
                {
                    if (populationAdaptation != null)
                    {
                        float daysBeforeRestore = populationAdaptation.AdaptDays;
                        populationAdaptation.ResetAdaptDays();
                        populationAdaptation.Debug_OffsetAdaptDays(originalAdaptDays);
                        Log.Message($"[LivingWorld:test] radio fixture adaptDays before={originalAdaptDays:R} preRestore={daysBeforeRestore:R} after={populationAdaptation.AdaptDays:R}");
                    }
                }
            }
        }

        internal static bool IsTalkableTown(Settlement town) =>
            town.Faction is { def: { permanentEnemy: false }, Hidden: false, temporary: false, defeated: false, HasGoodwill: true }
            && town.GetComponent<CompSettlementLife>()?.Active == true;

        internal static Command_Action CommandFor(Settlement town) => town.GetGizmos().OfType<Command_Action>()
            .SingleOrDefault(g => g.defaultLabel == "LW_TownDiplomacy_Gizmo".Translate().Resolve());

        internal static Dialog_Diplomacy OpenDesk => Find.WindowStack.WindowOfType<Dialog_Diplomacy>();

        internal static Dialog_Diplomacy Open(Command_Action command)
        {
            command.action();
            Expect(OpenDesk != null, "town command did not open Diplomacy");
            return OpenDesk;
        }

        internal static T Field<T>(object instance, string name) => Traverse.Create(instance).Field(name).GetValue<T>();

        internal static Action Sender(Dialog_Diplomacy desk, string label, bool requireEnabled = false)
        {
            IEnumerable options = Field<IEnumerable>(desk, "options");
            return options?.Cast<object>().Where(row => Field<string>(row, "label") == label
                && (!requireEnabled || Field<string>(row, "disabled") == null))
                .Select(row => Field<Action>(row, "send")).SingleOrDefault();
        }

        internal static void Expect(bool result, string message)
        {
            if (!result) throw new InvalidOperationException(message);
        }

        private static void Fixture(bool ready, string reason)
        {
            if (!ready) throw new InvalidOperationException("SKIP " + reason);
        }

        internal static string Run(string name, Action check, string feature = "town-diplomacy")
        {
            try
            {
                check();
                Log.Message($"[LivingWorld:test] {feature} {name}: PASS");
                return null;
            }
            catch (InvalidOperationException error)
            {
                string result = error.Message.StartsWith("SKIP ") ? error.Message : "FAIL " + error.Message;
                Log.Message($"[LivingWorld:test] {feature} {name}: {result}");
                return $"{feature} {name}: {result}";
            }
            finally { OpenDesk?.Close(doCloseSound: false); }
        }

        private static IEnumerable<string> Check()
        {
            string entry = Run("entry", CheckEntry);
            if (entry != null) yield return entry;
            string destination = Run("captured destination", CheckCapturedDestination);
            if (destination != null) yield return destination;
            string lifecycle = Run("lifecycle", CheckLifecycle);
            if (lifecycle != null) yield return lifecycle;
            // The lifecycle case clears live hires left by the other diplomacy fixtures.
            string requote = Run("hire re-quote", CheckHireRequote);
            if (requote != null) yield return requote;
        }

        private static void CheckEntry()
        {
            Fixture(!ResearchProjectDefOf.MicroelectronicsBasics.IsFinished
                && Find.Maps.All(map => map.listerThings.ThingsOfDef(ThingDefOf.CommsConsole).Count == 0), "colony already has radio access");
            Map home = Neighbourhood.Home;
            Fixture(home != null, "no colony");
            Settlement town = Find.WorldObjects.Settlements.Where(IsTalkableTown).FirstOrDefault(t =>
                PlayerDiplomacy.Destination(t.Faction, home) is Settlement destination && destination != t);
            Fixture(town != null, "no talkable town distinct from its faction's envoy destination");
            Faction owner = town.Faction;
            Faction other = Find.WorldObjects.Settlements.Where(IsTalkableTown).Select(t => t.Faction).FirstOrDefault(f => f != owner);
            Fixture(other != null, "no second eligible town owner");

            Command_Action command = CommandFor(town);
            Expect(command != null, "pre-radio town has no Diplomacy command");
            var foreign = new Command_Action { defaultLabel = command.defaultLabel, icon = command.icon, hotKey = command.hotKey };
            bool distinctGroup = command.groupKey != foreign.groupKey;
            foreign.groupKey = command.groupKey;
            Expect(distinctGroup && !command.GroupsWith(foreign) && !foreign.GroupsWith(command),
                "town Diplomacy can merge with a foreign command");
            Dialog_Diplomacy desk = Open(command);
            string selected = "LW_TownDiplomacy_SelectedTown".Translate(town.Label);
            Expect(Field<Faction>(desk, "faction") == owner && Field<string>(desk, "intro")?.StartsWith(selected + "\n", StringComparison.Ordinal) == true,
                "dialog did not preselect the exact clicked town");
            desk.Close(doCloseSound: false);

            FactionDef ownerDef = owner.def;
            try
            {
                owner.def = null;
                command.action();
                Expect(OpenDesk == null, "cached command opened for an owner with no faction def");
            }
            finally { owner.def = ownerDef; }

            try
            {
                town.SetFaction(Faction.OfPlayer);
                Expect(CommandFor(town) == null, "player town exposed Diplomacy");
                command.action();
                Expect(OpenDesk == null, "cached command opened for the player");
                town.SetFaction(other);
                Expect(Field<Faction>(Open(command), "faction") == other, "cached command did not follow the new eligible owner");
            }
            finally { town.SetFaction(owner); }
        }

        private static void CheckCapturedDestination()
        {
            Map home = Neighbourhood.Home;
            Fixture(home != null, "no colony");
            Settlement town = Find.WorldObjects.Settlements.Where(IsTalkableTown).FirstOrDefault(t =>
                PlayerDiplomacy.EnvoyTo(t.Faction) == null && Find.WorldReachability.CanReach(home.Tile, t.Tile)
                && PlayerDiplomacy.Destination(t.Faction, home) is Settlement nearest && nearest != t);
            Fixture(town != null, "no talkable faction with two reachable towns and no envoy");
            Faction owner = town.Faction;
            Faction captor = Find.WorldObjects.Settlements.Where(IsTalkableTown).Select(t => t.Faction).FirstOrDefault(f => f != owner);
            Fixture(captor != null, "no eligible captor");
            Settlement destination = PlayerDiplomacy.Destination(owner, home);
            CompSettlementLife captured = destination.GetComponent<CompSettlementLife>();
            FactionState state = LivingWorldComponent.Instance.ExistingStateFor(owner);
            int lastEnvoy = state.lastPlayerEnvoyTick;
            try
            {
                state.lastPlayerEnvoyTick = FactionState.Never;
                Fixture(PlayerDiplomacy.CannotSend(owner) == null && Demands.ColonySilver(home) > 0,
                    "could not enable a paid envoy");
                destination.SetFaction(captor);
                Fixture(captured.Active && state.settlements.Contains(captured), "capture did not leave an active stale index entry");
                Dialog_Diplomacy desk = Open(CommandFor(town));
                string preview = Field<string>(desk, "intro")?.Split('\n').Skip(1).FirstOrDefault();
                Settlement offered = PlayerDiplomacy.Destination(owner, home);
                bool liveOffer = offered?.Faction == owner && preview?.Contains(offered.Label, StringComparison.Ordinal) == true;

                int silver = Demands.ColonySilver(home);
                WorldParty explicitEnvoy = PlayerDiplomacy.Send(owner, EnvoyMission.PlayerPeace, gift: 1, dest: destination);
                bool rejected = explicitEnvoy == null && Demands.ColonySilver(home) == silver;
                explicitEnvoy?.Destroy();
                state.lastPlayerEnvoyTick = FactionState.Never;
                WorldParty defaultEnvoy = PlayerDiplomacy.Send(owner, EnvoyMission.PlayerPeace);
                bool rerouted = defaultEnvoy?.Destination is Settlement actual && actual.Faction == owner;
                Expect(liveOffer && rejected && rerouted,
                    $"captured destination (live preview={liveOffer}, explicit send rejected before payment={rejected}, default send stayed with owner={rerouted})");
            }
            finally
            {
                PlayerDiplomacy.EnvoyTo(owner)?.Destroy();
                destination.SetFaction(owner);
                state.lastPlayerEnvoyTick = lastEnvoy;
            }
        }

        private static void CheckHireRequote()
        {
            Map home = Neighbourhood.Home;
            Fixture(home != null, "no colony");
            Settlement town = Find.WorldObjects.Settlements.Where(IsTalkableTown).FirstOrDefault(t =>
                !PlayerDiplomacy.PeaceCapped(t.Faction) && PlayerDiplomacy.EnvoyTo(t.Faction) == null
                && PlayerDiplomacy.Destination(t.Faction, home) != null
                && HiredBands.ActiveCount(LivingWorldComponent.Instance, t.Faction.loadID) == 0);
            Fixture(town != null, "no eligible hirer with a route, no envoy and no hire under way");
            Faction hirer = town.Faction;
            Faction player = Faction.OfPlayer;
            FactionRelation hirerPlayer = hirer.RelationWith(player), playerHirer = player.RelationWith(hirer);
            var savedRelations = (hirerPlayer.kind, playerHirer.kind, hirerPlayer.baseGoodwill);
            var hostilities = Find.WorldObjects.Settlements.Where(IsTalkableTown).Select(t => t.Faction).Distinct().Where(f => f != hirer)
                .SelectMany(f => new[] { hirer.RelationWith(f), f.RelationWith(hirer), f.RelationWith(player) })
                .ToDictionary(relation => relation, relation => relation.kind);
            LivingWorldComponent world = LivingWorldComponent.Instance;
            FactionState state = world.ExistingStateFor(hirer);
            int lastEnvoy = state.lastPlayerEnvoyTick;
            float? range = HiredBands.TestRange;
            var garrisons = state.settlements.ToDictionary(t => t, t => t.garrison);
            Dialog_MessageBox first = null, second = null;
            try
            {
                hirerPlayer.kind = playerHirer.kind = FactionRelationKind.Ally;
                hirerPlayer.baseGoodwill = 100;
                foreach (FactionRelation relation in hostilities.Keys) relation.kind = FactionRelationKind.Hostile;
                state.lastPlayerEnvoyTick = FactionState.Never;
                HiredBands.TestRange = 500f;
                foreach (CompSettlementLife t in garrisons.Keys) t.garrison = 400f;
                List<HireOffer> offers = HiredBands.Offers(hirer);
                HireOffer quote = offers.FirstOrDefault(o => o.cannot == null);
                Fixture(quote.source != null, "no usable hire quote: " + string.Join(", ", offers.Select(o => o.cannot)));

                Dialog_Diplomacy desk = Open(CommandFor(town));
                Action staleCall = Sender(desk, "LW_Dipl_Call".Translate(quote.enemy.Name), requireEnabled: true);
                Expect(staleCall != null, "ally desk had no call to arms");
                hirerPlayer.kind = playerHirer.kind = FactionRelationKind.Neutral;
                staleCall();
                Expect(PlayerDiplomacy.EnvoyTo(hirer) == null && state.lastPlayerEnvoyTick == FactionState.Never,
                    "stale call to arms sent an envoy or spent cooldown");
                hirerPlayer.kind = playerHirer.kind = FactionRelationKind.Ally;

                string label = "LW_Hire_Option".Translate(quote.enemy.Name, Mathf.RoundToInt(quote.strength),
                    quote.source.Label, quote.target.Label, quote.price);
                Action send = Sender(desk, label);
                Expect(send != null, "town desk did not offer the hire");

                CompSettlementLife source = quote.source.GetComponent<CompSettlementLife>();
                var existingPrompts = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().ToHashSet();
                source.garrison += 200f;
                send();
                first = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().SingleOrDefault(w => !existingPrompts.Contains(w));
                Expect(first != null, "changed hire price did not open a re-quote");
                desk.Close(doCloseSound: false);

                source.garrison += 200f;
                var tile = Traverse.Create(home.Parent).Field("tile");
                PlanetTile originalTile = home.Tile;
                try
                {
                    tile.SetValue(new PlanetTile(originalTile.tileId, int.MaxValue));
                    first.buttonAAction();
                    Expect(existingPrompts.Count + 1 == Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Count(),
                        "invalid payer accepted a hire re-quote");
                }
                finally { tile.SetValue(originalTile); }
                first.buttonAAction();
                first.Close(doCloseSound: false);
                second = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().SingleOrDefault(w => !existingPrompts.Contains(w));
                Expect(second != null, "valid confirmation did not open its follow-up re-quote");
                HireOffer updated = HiredBands.Offers(hirer).Single(o => o.enemy == quote.enemy);

                LivingWorldMod.PrepareForRemoval();
                LivingWorldMod.ReEnable(world);
                int silver = Demands.ColonySilver(home), contracts = world.hires.Count;
                HireOffer reenabled = HiredBands.Offers(hirer).Single(o => o.enemy == quote.enemy);
                Fixture(reenabled.cannot == null && reenabled.source == quote.source && reenabled.target == quote.target
                    && reenabled.price == updated.price && silver >= updated.price, "could not fund the same re-quote after re-enable");
                second.acceptAction();
                Expect(PlayerDiplomacy.EnvoyTo(hirer) == null && world.hires.Count == contracts && Demands.ColonySilver(home) == silver,
                    "hire re-quote dispatched after re-enable");
            }
            finally
            {
                first?.Close(doCloseSound: false);
                second?.Close(doCloseSound: false);
                PlayerDiplomacy.EnvoyTo(hirer)?.Destroy();
                (hirerPlayer.kind, playerHirer.kind, hirerPlayer.baseGoodwill) = savedRelations;
                foreach (var pair in hostilities) pair.Key.kind = pair.Value;
                state.lastPlayerEnvoyTick = lastEnvoy;
                HiredBands.TestRange = range;
                foreach (var pair in garrisons) pair.Key.garrison = pair.Value;
            }
        }

        private static void CheckLifecycle()
        {
            Map home = Neighbourhood.Home;
            Fixture(home != null, "no colony");
            Settlement town = Find.WorldObjects.Settlements.Where(IsTalkableTown).FirstOrDefault(t =>
                !PlayerDiplomacy.PeaceCapped(t.Faction) && PlayerDiplomacy.EnvoyTo(t.Faction) == null
                && PlayerDiplomacy.Destination(t.Faction, home) != null && CommandFor(t) != null);
            Fixture(town != null, "no uncapped talkable town with a command, a route and no envoy");
            Faction owner = town.Faction;
            FactionState state = LivingWorldComponent.Instance.ExistingStateFor(owner);
            FactionRelation outward = owner.RelationWith(Faction.OfPlayer), inward = Faction.OfPlayer.RelationWith(owner);
            var saved = (outward.kind, inward.kind, state.lastPlayerEnvoyTick);
            try
            {
                outward.kind = inward.kind = FactionRelationKind.Hostile;
                state.lastPlayerEnvoyTick = FactionState.Never;
                string blocker = PlayerDiplomacy.CannotSend(owner);
                Fixture(blocker == null, "could not enable free peace offer: " + blocker);
                CheckLifecycle(town);
            }
            finally
            {
                (outward.kind, inward.kind, state.lastPlayerEnvoyTick) = saved;
                PlayerDiplomacy.EnvoyTo(owner)?.Destroy(); // only a failing replay can leave an envoy here
            }
        }

        private static void CheckLifecycle(Settlement town)
        {
            Command_Action current = CommandFor(town);
            Expect(current != null && beforeReload != null, "missing town command at a save/reload boundary");
            beforeReload.action();
            beforeReload = null;
            Expect(OpenDesk == null, "pre-reload command opened a desk after reload");

            Dialog_Diplomacy desk = Open(current);
            Action send = Sender(desk, "LW_Dipl_PeaceNoGift".Translate());
            Expect(send != null && Field<string>(desk, "cannot") == null, "expected an enabled free peace action");

            LivingWorldComponent world = LivingWorldComponent.Instance;
            LivingWorldMod.PrepareForRemoval(); // Evaluate runs after the last save, in the world about to be discarded.
            try
            {
                Expect(world.preparedForRemoval && CommandFor(town) == null, "prepared world still offered the town command");
                Replay(current, desk, send);
            }
            finally { LivingWorldMod.ReEnable(world); }

            Replay(current, desk, send);
            desk.Close(doCloseSound: false);
            Command_Action fresh = CommandFor(town);
            Expect(fresh != null && Field<Faction>(Open(fresh), "faction") == town.Faction, "fresh command failed after re-enable");
        }

        private static void Replay(Command_Action command, Dialog_Diplomacy desk, Action send)
        {
            int windows = Find.WindowStack.Windows.Count(w => w is Dialog_Diplomacy);
            send();
            bool dispatched = PlayerDiplomacy.EnvoyTo(Field<Faction>(desk, "faction")) != null;
            command.action();
            bool opened = Find.WindowStack.Windows.Count(w => w is Dialog_Diplomacy) != windows || OpenDesk != desk;
            Expect(!opened && !dispatched, $"actions replayed after preparation (command={opened}, sender={dispatched})");
        }
    }
}
