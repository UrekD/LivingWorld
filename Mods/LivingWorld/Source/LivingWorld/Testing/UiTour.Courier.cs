using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        private static Action releaseCourier;
        private static bool rendererLogged;
        static partial void AddCourierSteps(List<(string, Action)> steps)
        {
            foreach (string view in new[] { "quote", "kin", "carry", "movement", "loss", "return" })
                steps.Add(("courier-" + view, () => CourierView(view)));
        }

        static partial void CleanUpCourier()
        {
            Action cleanup = releaseCourier;
            releaseCourier = null;
            cleanup?.Invoke();
        }

        private static Action sampleCourier;
        private static string courierTooltip;
        private static void CourierRepaint()
        {
            if (UnityEngine.Event.current?.type == UnityEngine.EventType.Repaint) sampleCourier?.Invoke();
        }

        // Replay the same label layout, drawing and hovered tooltip with the live provider and
        // a frozen control. Use an offscreen label so the measured view remains unobscured.
        private static void TimeCourierView(string view, Func<string> read, Func<string> hover, Action verify = null)
        {
            // A software renderer can miss the repaint deadline on slow frames; report those
            // instead of failing, like CostTrace: timing is renderer-dependent, checks are not.
            string renderer = UnityEngine.SystemInfo.graphicsDeviceName ?? "";
            bool software = new[] { "llvmpipe", "lavapipe", "softpipe", "swiftshader" }
                .Any(name => renderer.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (!rendererLogged)
            {
                rendererLogged = true;
                Log.Message($"[LivingWorld:courier] renderer='{renderer}' timing={(software ? "informational" : "enforced")}");
            }
            const int count = 200;
            string control = read(), tip = hover();
            void Draw(string value, string description)
            {
                float height = Text.CalcHeight(value,360f);
                Widgets.Label(new UnityEngine.Rect(-500f,0f,360f,height),value);
                var mouse = UnityEngine.Event.current.mousePosition;
                courierTooltip = description;
                TooltipHandler.TipRegion(new UnityEngine.Rect(mouse.x-2,mouse.y-2,4,4),description);
            }
            Action baseline = () => Draw(control,tip), active = () => Draw(read(),hover());
            var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".couriertour");
            var repaint = AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI));
            harmony.Patch(repaint,postfix:new HarmonyMethod(typeof(UiTour),nameof(CourierRepaint)));
            var prior = releaseCourier;
            releaseCourier = () =>
            {
                sampleCourier = null;
                try { harmony.UnpatchAll(harmony.Id); }
                finally { prior?.Invoke(); }
            };
            var rng = AccessTools.Field(typeof(Rand),"iterations");
            var searches = AccessTools.Field(typeof(WorldParty),"admissions");
            var elapsed = new double[count];
            var allocated = new long[count];
            int i = -10;
            Exception failure = null;
            static (long time,long space) Run(Action callback)
            {
                long space = GC.GetAllocatedBytesForCurrentThread();
                long then = System.Diagnostics.Stopwatch.GetTimestamp();
                callback();
                return (System.Diagnostics.Stopwatch.GetTimestamp() - then, GC.GetAllocatedBytesForCurrentThread() - space);
            }
            sampleCourier = () =>
            {
                if (i == count || failure != null) return;
                try
                {
                    object before = rng.GetValue(null), admitted = searches.GetValue(null);
                    var off = Run(baseline);
                    var on = Run(active);
                    if (!Equals(before,rng.GetValue(null)) || !Equals(admitted,searches.GetValue(null)))
                        throw new InvalidOperationException("courier repaint drew RNG or searched");
                    if (i >= 0)
                    {
                        elapsed[i] = (on.time - off.time) * 1000d / System.Diagnostics.Stopwatch.Frequency;
                        allocated[i] = on.space - off.space;
                    }
                    i++;
                }
                catch (Exception ex) { failure = ex; }
            };
            int previous = i;
            void AwaitSamples()
            {
                if (failure != null) throw failure;
                // Allow slow software rendering while still timing out a stalled repaint.
                if (previous != i)
                {
                    previous = i;
                    nextAt = UnityEngine.Time.realtimeSinceStartup + RepaintTimeout;
                    if (i is 0 or 100) Log.Message($"[LivingWorld:courier] {view} sampled {i}/{count}");
                }
                if (i < count) { nextFrame = AwaitSamples; return; }
                sampleCourier = null;
                verify?.Invoke();
                Array.Sort(elapsed);
                Array.Sort(allocated);
                Log.Message($"[LivingWorld:courier] repaint {view} n={count} ms={elapsed[100]:F6}/{elapsed[190]:F6}/{elapsed[^1]:F6} bytes={allocated[100]}/{allocated[190]}/{allocated[^1]} searches=0 draws=0");
                // Timing is renderer-dependent (software only reports, hardware enforces);
                // bytes, searches and draws stay enforced, and a breach counts as a tour error.
                if (allocated[190] > 16384 || (!software && elapsed[190] > .5))
                    Log.Error("[LivingWorld:courier] repaint budget exceeded for " + view);
                else if (software && elapsed[190] > .5)
                    Log.Warning("[LivingWorld:courier] repaint budget exceeded on software renderer for " + view);
            }
            // Loading the planet for the first time on software Vulkan can take
            // longer than a steady repaint. The game's frame watchdog still applies.
            nextAt = UnityEngine.Time.realtimeSinceStartup + 3 * RepaintTimeout;
            nextFrame = AwaitSamples;
        }

        // An interrupted launch leaves the cancelled party tracked until the next reconcile,
        // so wait a bounded window for a verifiable booking before failing with its true state.
        private const int LaunchWaitTicks = 60; // Under one in-game hour; the launch itself is synchronous.

        private static WorldParty AwaitLaunch(int recordId)
        {
            for (int i = 0; i <= LaunchWaitTicks; i++)
            {
                if (i > 0) Find.TickManager.DoSingleTick();
                WorldParty p = Couriers.For(recordId);
                if (p is { Spawned: true } && p.courier.Local) return p;
            }
            WorldParty interrupted = Couriers.For(recordId);
            throw new InvalidOperationException(interrupted == null
                ? "No courier booking after the hire click"
                : "Courier booking interrupted at launch: " + Describe(interrupted));
        }

        private static string Describe(WorldParty p) => p?.courier is CourierLoad c
            ? $"stage={c.stage} cleanup={c.cleanup} reason={c.reasonKey ?? "-"} spawned={p.Spawned}"
            : "party=" + (p?.ToString() ?? "null");

        private const int RetryTicks = 60; // Well inside the 250 ticks an unanswered ask stays open.

        private static Dialog_MessageBox OpenCollection(string view, Corpse body, Pawn trader)
        {
            string key = trader == null ? "Kin" : "Hire";
            Command_Action command = body.GetGizmos().OfType<Command_Action>()
                .Single(c => !c.Disabled && c.defaultLabel == Couriers.Text(key));
            if (string.IsNullOrEmpty(command.defaultDesc)) throw new InvalidOperationException("Missing collection tooltip");
            Messages.Clear(); // A refusal is only a message on screen, never logged: whatever stands there afterwards is the answer.
            command.action();
            if (trader != null)
            {
                var menu = Find.WindowStack.FloatMenu ?? throw new InvalidOperationException("Missing traders");
                var options = (List<FloatMenuOption>)AccessTools.Field(typeof(FloatMenu),"options").GetValue(menu);
                var choice = options.Single(o => !o.Disabled && o.Label.Contains(trader.LabelShort) && o.Label.Contains(trader.Faction.Name));
                menu.Close();
                choice.action();
            }
            WarDeadRecord record = WarDead.For(body.InnerPawn);
            int retries = 0;
            // The trips under way share the few path searches of a tick, so the ask can be put off more than once.
            for (; retries < RetryTicks && record != null && Couriers.Retrying(record.id); retries++)
            {
                Find.TickManager.DoSingleTick();
                body.GetGizmos().OfType<Command_Action>().Single(c => !c.Disabled && c.defaultLabel == Couriers.Text("RetryLabel")).action();
            }
            return Find.WindowStack.WindowOfType<Dialog_MessageBox>() ?? throw new InvalidOperationException(
                $"No courier quote: courier-{view} asked {(trader == null ? "kin" : "a trader")}, retries={retries}, still put off={record != null && Couriers.Retrying(record.id)}, {DescribeAsk(body, trader)}");
        }

        private static string DescribeAsk(Corpse body, Pawn trader)
        {
            string said = string.Join(" | ", AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages").Select(m => m.text));
            Map map = Neighbourhood.Home;
            string state = $"messages=\"{said}\" body={(body.Spawned ? body.Position.ToString() : "not spawned")} silver={Demands.ColonySilver(map)} " +
                $"parties={WorldParty.All.Count}/{LivingWorldMod.Settings.maxParties} hour={GenLocalDate.HourOfDay(map)} colonists awake={map.mapPawns.FreeColonistsSpawned.Count(p => p.Awake())}";
            if (trader == null) return state;
            if (!trader.Spawned) return state + " trader not spawned";
            return state + $" trader={trader.Position} awake={trader.Awake()} trades={trader.CanTradeNow} " +
                $"reaches body={body.Spawned && trader.CanReach(body, Verse.AI.PathEndMode.Touch, Danger.Some)} " +
                $"group unfit={trader.GetLord()?.ownedPawns.Count(p => !p.Spawned || p.Downed || p.InMentalState) ?? -1}";
        }

        private static void CheckJourney(WorldParty party, Pawn collector = null)
        {
            bool dev = Prefs.DevMode;
            string normal = party.Label + party.GetInspectString();
            try
            {
                foreach (bool debug in new[] { false, true, false })
                {
                    Prefs.DevMode = debug;
                    Matter row = LivingWorld.OpenMatters.Build(Find.TickManager.TicksGame).Single(m => m.kind == MatterKind.WarDead && m.sortId == party.recordId);
                    if (collector == null ? row.target.WorldObject != party : row.target.Thing != collector)
                        throw new InvalidOperationException("Wrong courier jump");
                    if (normal != party.Label + party.GetInspectString() || row.due != Couriers.Status(party) || row.what != party.Label ||
                        party.GetGizmos().OfType<Command_Action>().Count(g => g.defaultLabel == Couriers.Text("CallOff")) != (collector == null ? 0 : 1))
                        throw new InvalidOperationException("Inconsistent public courier terms or actions");
                }
            }
            finally { Prefs.DevMode = dev; }
        }

        private static void CourierView(string view)
        {
            courierTooltip = null;
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = () => CourierView(view);
                return;
            }
            CleanUpWarDead();
            CleanUpCourier();
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound:false);
            CameraJumper.TryHideWorld();
            Map map = Neighbourhood.Home;
            var comp = LivingWorldComponent.Instance;
            var oldSpeed = Find.TickManager.CurTimeSpeed;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            var prior = Find.Archive.ArchivablesListForReading.OfType<Letter>().Concat(Find.LetterStack.LettersListForReading).ToHashSet();
            var before = comp.figures.ToHashSet();
            var towns = Find.WorldObjects.Settlements.Where(s => s.Spawned && s.Tile.Layer == map.Tile.Layer && s.Faction is { defeated:false }
                && FactionState.IsSimulated(s.Faction) && !s.Faction.def.permanentEnemy && !s.Faction.HostileTo(Faction.OfPlayer)
                && Find.WorldReachability.CanReach(map.Tile,s.Tile)).OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Tile,map.Tile)).ToList();
            Faction carrier = towns.First(s => s.Faction.def.caravanTraderKinds?.Any(k => k.permitRequiredForTrading == null && k.tradeCurrency == TradeCurrency.Silver) == true).Faction;
            Settlement town = towns.First(s => s.Faction != carrier && !s.Faction.HostileTo(carrier) && !carrier.HostileTo(s.Faction));
            WarDeadRecord r = CourierChecks.MakeAsk(town);
            Corpse body = WarDead.BodyOf(r);
            body.SetForbidden(false,false);
            var silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = 500;
            GenSpawn.Spawn(silver,CellFinder.RandomClosewalkCellNear(body.Position,map,5),map);
            silver.SetForbidden(false,false);
            var party = default(WorldParty);
            var people = new List<Pawn>();
            releaseCourier = () =>
            {
                Couriers.Decline();
                CloseDialogs();
                if (party?.Spawned == true) party.Destroy();
                foreach (Pawn p in people)
                    if (p.Spawned) p.ExitMap(false,Rot4.North);
                if (WarDead.For(r.pawn) == r) WarDead.End(r,WarDeadEnd.Off);
                if (!body.Destroyed) body.Destroy();
                if (!silver.Destroyed) silver.Destroy();
                comp.figures.RemoveAll(f => !before.Contains(f) && f.pawn == r.pawn);
                Figures.ResetCache();
                foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => !prior.Contains(l)).ToList()) Find.LetterStack.RemoveLetter(l);
                foreach (Letter l in Find.Archive.ArchivablesListForReading.OfType<Letter>().Where(l => !prior.Contains(l)).ToList()) Find.Archive.Remove(l);
                Find.TickManager.CurTimeSpeed = oldSpeed;
            };
            Pawn trader = view == "kin" ? null : CourierChecks.Visit(carrier,body);
            if (trader != null) people.AddRange(trader.GetLord().ownedPawns);
            CameraJumper.TryJumpAndSelect(body);
            Find.TickManager.DoSingleTick();
            Dialog_MessageBox box = OpenCollection(view,body,trader);
            if (view is "kin" or "quote")
            {
                int funds = Demands.ColonySilver(map);
                box.buttonBAction();
                box.Close();
                if (Couriers.For(r.id) != null || Demands.ColonySilver(map) != funds || !body.Spawned)
                    throw new InvalidOperationException("Decline changed the booking");
                Find.TickManager.DoSingleTick();
                var quote = OpenCollection(view,body,trader);
                TimeCourierView(view, () => quote.text.ToString(), () => CourierOffers.Commands(body).OfType<Command_Action>()
                    .Single(g => g.defaultLabel == Couriers.Text(view == "kin" ? "Kin" : "Hire")).Desc);
                return;
            }
            box.buttonAAction();
            box.Close();
            party = AwaitLaunch(r.id);
            for (int i = 0; i < 30000 && party.Spawned && party.courier.Local; i++)
            {
                Find.TickManager.DoSingleTick();
                if (view == "carry" && trader.carryTracker.CarriedThing == body)
                {
                    CheckJourney(party,trader);
                    CameraJumper.TryJumpAndSelect(trader);
                    TimeCourierView(view, () => trader.jobs.curDriver.GetReport(), () => Couriers.Status(party));
                    return;
                }
            }
            if (!party.Spawned || party.courier.stage != TripStage.Delivering || Couriers.Cargo(party.courier) != body)
                throw new InvalidOperationException("No verified courier departure: " + Describe(party));
            if (view == "movement")
            {
                for (int i = 0; i < 800; i++) Find.TickManager.DoSingleTick();
                CheckJourney(party);
                CameraJumper.TryShowWorld();
                CameraJumper.TryJumpAndSelect(party);
                var settings = LivingWorldMod.Stored;
                var previous = settings.overlayMode;
                var cleanup = releaseCourier;
                releaseCourier = () =>
                {
                    try { WorldOverlay.ApplyMode(settings, previous, null, true); }
                    finally { cleanup(); }
                };
                WorldOverlay.ApplyMode(settings, WorldOverlayMode.Movement, null, true);
                TimeCourierView(view, party.GetInspectString, () => party.Label, () =>
                {
                    var layer = WorldDrawLayer_LWMovement.ForCurrentWorld();
                    var s = layer.Snapshot;
                    int i = s.IndexOf(party, false);
                    string header = "LW_Movement_Count".Translate("LW_Movement_Kind_Merchants".Translate().Resolve(), s.Count(MovementKind.Merchants)).Resolve();
                    if (i < 0 || s.Entries[i].Kind != MovementKind.Merchants || s.ShowDebug || !layer.PublicDrawn
                        || !s.Legend.VisibleRows.Contains(header)
                        || layer.Geometry.Ranges.Any(r => !r.Debug && r.Row == i && r.MarkerVertices > 0))
                        throw new InvalidOperationException("Missing courier on the public movement layer or legend, or a public ring survived the retirement");
                });
                return;
            }
            if (view == "loss") Couriers.Lost(party,"Robbery");
            else
            {
                party.Tile = town.Tile;
                Couriers.Arrive(party);
            }
            var receipt = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>()
                .FirstOrDefault(l => !prior.Contains(l) && l.Text.ToString().Contains(r.name) && l.def == (view == "loss" ? LetterDefOf.NegativeEvent : LetterDefOf.PositiveEvent));
            if (receipt == null) throw new InvalidOperationException("Missing courier outcome");
            receipt.OpenLetter();
            TimeCourierView(view, () => receipt.Text.ToString(), () => receipt.Label.ToString());
        }
    }
}
