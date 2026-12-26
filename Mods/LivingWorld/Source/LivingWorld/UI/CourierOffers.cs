using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;
using static LivingWorld.Couriers;

namespace LivingWorld
{
    [HarmonyPatch(typeof(Corpse),nameof(Corpse.GetGizmos))]
    internal static class CourierOffers
    {
        // A selected corpse is queried on every repaint: keep only the last pair of commands, keyed by IDs,
        // check availability on each read, and resolve the body and current visit again on click.
        private static (LoadedLanguage language, int record, int corpse, int parent) last;
        private static Command_Action[] actions;
        internal static void Reset() => actions = null;

        private static void Postfix(Corpse __instance, ref IEnumerable<Gizmo> __result)
        {
            if (LivingWorldComponent.Instance?.warDead.Count > 0) __result = __result.Concat(Commands(__instance));
        }

        internal static Command_Action CallOff(WorldParty p) => new Command_Action
        {
            groupable = false, defaultLabel = Text("CallOff"), defaultDesc = Text(p.courier.Kin ? "KinCallOffDesc" : "CallOffDesc",p.courier.name.Named("NAME")), icon = TexCommand.ClearPrioritizedWork,
            action = () => { if (p.Spawned && For(p.recordId) == p) Cancel(p); }
        };

        internal static IEnumerable<Gizmo> Commands(Corpse body)
        {
            if (body?.InnerPawn == null || WarDead.For(body.InnerPawn) is not { asked: true } r || WarDead.BodyOf(r) != body)
                return Array.Empty<Gizmo>();
            if (For(r.id) is WorldParty p)
                return p.courier.Local ? new Gizmo[] { CallOff(p) } : Array.Empty<Gizmo>();
            if (!WarDead.Active) return Array.Empty<Gizmo>();
            if (Retrying(r.id)) return RetryCommand(body,r.id,r.name);

            int parent = body.Map?.Parent?.ID ?? -1;
            var key = (LanguageDatabase.activeLanguage,r.id,r.corpseId,parent);
            bool disabled = !Ready;
            if (actions == null || last != key || actions[0].Disabled != disabled || actions[1].Disabled != disabled)
            {
                actions = OfferCommands(r.id,r.corpseId,parent,disabled,r.name);
                last = key;
            }
            return actions;
        }

        private static Gizmo[] RetryCommand(Corpse body, int record, string name) => new Gizmo[]
        {
            new Command_Action { groupable = false, defaultLabel = Text("RetryLabel"), defaultDesc = name + "\n" + Text("Retry"), icon = LWIcons.RetryCollection, action = () => Retry(record) }
        };

        private static Command_Action[] OfferCommands(int record, int corpse, int parent, bool disabled, string name)
        {
            var hire = new Command_Action { groupable = false, defaultLabel = Text("Hire"), defaultDesc = name + "\n" + Text("HireDesc"),
                icon = PartyIcons.Courier, action = () => Traders(record,corpse,parent) };
            var kin = new Command_Action { groupable = false, defaultLabel = Text("Kin"), defaultDesc = name + "\n" + Text("KinDesc"),
                icon = LWPartyDefOf.LW_KinCollection?.Icon, action = () => Request(record,corpse,parent,-1) };
            if (disabled) { hire.Disable(Text("Off")); kin.Disable(Text("Off")); }
            return new[] { hire,kin };
        }

        private static void Traders(int record, int corpse, int parent)
        {
            WarDeadRecord r = LivingWorldComponent.Instance?.warDead.Find(a => a.id == record);
            if (WarDead.BodyOf(r) is not Corpse body || body.thingIDNumber != corpse || body.Map?.Parent?.ID != parent)
            {
                MessageLines.Send(Text("Changed"),MessageTypeDefOf.RejectInput,historical:false);
                return;
            }
            var options = new List<FloatMenuOption>();
            if (body.Map is Map map)
                foreach (Lord lord in map.lordManager.lords)
                    if (lord.LordJob is LordJob_TradeWithColony && TraderCaravanUtility.FindTrader(lord) is { Spawned: true } trader
                        && Bridge.ContextOf(lord) is { kind: ContextKind.Trade } ctx)
                    {
                        int id = trader.thingIDNumber;
                        string name = Text("Trader",trader.LabelShort.Named("TRADER"),trader.Faction.Name.Named("FACTION"),(ctx.originName ?? "?").Named("SOURCE"));
                        options.Add(new FloatMenuOption(name,() => Request(record,corpse,parent,id)));
                    }
            if (options.Count == 0) MessageLines.Send(Text("NoTrader"),MessageTypeDefOf.RejectInput,historical:false);
            else Find.WindowStack.Add(new FloatMenu(options));
        }

        internal static void Quote(CourierQuote q) => Request(q.RecordId,q.CorpseId,q.ParentId,q.TraderId);
        internal static void Request(int record, int corpse, int parent, int trader)
        {
            if (!TryQuote(record,corpse,parent,trader,out CourierQuote q,out string refusal))
            {
                MessageLines.Send(refusal,MessageTypeDefOf.RejectInput,historical:false);
                return;
            }
            bool kin = q.Mode == ReturnMode.Kin;
            string confirm = kin ? Text("KinConfirm") : Text("Confirm",q.Fee.Named("FEE"));
            void Agree() => Confirm(q);
            Find.WindowStack.Add(new Dialog_MessageBox(Description(q),confirm,Agree,"GoBack".Translate(),Decline,acceptAction:Agree,cancelAction:Decline));
        }
    }

    internal static partial class Couriers
    {
        private static string Days(int ticks) => (Math.Ceiling(ticks / 6000d) / 10).ToString("F1");
        private static string Left(int tick) => tick < Now ? Text("Expired") : (tick - Now).ToStringTicksToPeriod(allowSeconds:false,allowYears:false);
        internal static string Description(CourierQuote q)
        {
            WarDeadRecord r = Comp.warDead.Find(a => a.id == q.RecordId);
            if (r == null) return Text("Changed");
            bool kin = q.Mode == ReturnMode.Kin;
            var town = LivingWorldComponent.WorldObjectById(q.TownId) as Settlement;
            var trader = LocalPawn(WarDead.BodyOf(r)?.Map,q.TraderId);
            string offer = Text(kin ? "KinQuote" : "Quote", (trader?.LabelShort ?? "?").Named("TRADER"),q.Fee.Named("FEE"),
                r.name.Named("NAME"),(town?.Label ?? "?").Named("TOWN"),q.Kg.ToString("F1").Named("KG"),q.Edges.Named("EDGES"),
                Days(q.TravelTicks).Named("DAYS"),Left(q.DeadlineTick).Named("LEFT"),Days(q.ApproachTicks).Named("OUT"),Days(q.TravelTicks).Named("BACK"));
            if (!kin) offer += "\n\n" + Text(Camps.Enabled ? "Risk" : "RiskNoCamps");
            offer += "\n\n" + Text("Credit");
            if (r.byColony || town?.Faction?.HasGoodwill != true) offer += " " + Text("NoGoodwill");
            if (r.homeId != q.TownId) offer += " " + Text("NoFame");
            return offer;
        }

        internal static WorldParty ForBody(Corpse body)
        {
            foreach (WorldParty p in bound)
                if (p.courier.stage != TripStage.Homeward && Exact(p.courier,body)) return p;
            return null;
        }
        private static string Who(CourierLoad c) => c.Kin ? c.carrierName : c.traderName ?? c.carrierName;
        // The title and inspect pane often repaint for many frames while paused.
        // Match every displayed input, including a diversion or language change.
        internal sealed class Display
        {
            internal (LoadedLanguage language, bool kin, string name) titleKey;
            internal string title, status;
            internal (LoadedLanguage language, TripStage stage, string actor, string name, string goal, string town, int deadline, int now) statusKey;
        }

        internal static string Label(WorldParty p)
        {
            CourierLoad c = p.courier;
            var cache = c.display;
            var key = (LanguageDatabase.activeLanguage,c.Kin,c.name);
            if (cache.title == null || cache.titleKey != key)
            {
                cache.title = Text(c.Kin ? "KinParty" : "MerchantParty",c.name.Named("NAME"));
                cache.titleKey = key;
            }
            return cache.title;
        }

        private static void ResetDisplay() => CourierOffers.Reset();

        internal static string Status(WorldParty p)
        {
            CourierLoad c = p.courier;
            var cache = c.display;
            string goal = c.stage switch
            {
                TripStage.Delivering => p.PublicGoal && p.Destination is Settlement town && Accepts(p,town) ? town.Label : null,
                TripStage.Approaching or TripStage.BringingBack => p.PublicGoal ? c.mapName : null,
                TripStage.Homeward => null,
                _ => c.mapName
            };
            var key = (LanguageDatabase.activeLanguage,c.stage,Who(c),c.name,goal,c.townName,c.deadlineTick,Now);
            if (cache.status == null || cache.statusKey != key)
            {
                string keyName = goal == null ? (c.stage == TripStage.Delivering && p.Destination == null ? "Rerouting" : "InTransit") :
                    c.cleanup == CleanupAction.ReleaseLocal && c.reasonKey == "MapClosed" && Cargo(c) != null ? "AwaitHome" : c.stage.ToString();
                string leg = Text(keyName,Who(c).Named("CARRIER"),(goal ?? "?").Named("GOAL"),c.name.Named("NAME"));
                cache.status = Text("Inspect",leg.Named("LEG"),c.townName.Named("TOWN"),Left(c.deadlineTick).Named("LEFT"));
                cache.statusKey = key;
            }
            return cache.status;
        }

        internal static string Inspect(WorldParty p) => Status(p);
        internal static Matter MatterFor(WorldParty p, int now)
        {
            CourierLoad c = p.courier;
            Corpse body = WarDead.BodyOf(Record(p));
            GlobalTargetInfo target = c.Local && Collector(c) is Pawn actor ? new GlobalTargetInfo(actor) :
                c.Local && body?.Spawned == true && c.stage != TripStage.Approaching ? new GlobalTargetInfo(body) : new GlobalTargetInfo(p);
            return new Matter { kind = MatterKind.WarDead, sortId = p.recordId, dueTick = c.deadlineTick, urgent = c.deadlineTick - now < GenDate.TicksPerDay,
                what = Label(p), due = Status(p), target = target };
        }

        private static void Notice(WorldParty p, string key)
        {
            CourierLoad c = p.courier;
            try
            {
                string message = Text(key,c.name.Named("NAME"),Who(c).Named("CARRIER"),(p.Destination?.Label ?? c.townName).Named("TOWN"),
                    (c.paid ? c.fee : 0).Named("FEE"));
                if (key == "CalledOff" && c.reasonKey != null)
                    message += " " + Text(c.reasonKey,c.fee.Named("FEE"),c.silverAtRefusal.Named("HAVE"));
                if (c.paid && key is "CalledOff" or "Unloaded" or "Departed") message += " " + Text("Paid",c.fee.Named("FEE"));
                // What became of the silver the colony paid stays in the history.
                MessageLines.Send(message,MessageTypeDefOf.NeutralEvent,historical:key == "Incomplete" || c.paid && key is "CalledOff" or "Unloaded");
            }
            catch (Exception ex) { Warn(ex); }
        }

        internal static string Receipt(CourierLoad c, string where, bool chronicle) =>
            Text((c.Kin ? "Kin" : "Paid") + (chronicle ? "Chronicle" : "Return"),c.name.Named("NAME"),Who(c).Named("CARRIER"),
                where.Named("TOWN"),Faction.OfPlayer.Name.Named("COLONY"),c.requesterName.Named("FACTION"));

        private static void Outcome(WorldParty p, bool lost)
        {
            CourierLoad c = p.courier;
            if (c.resultSent) return;
            try
            {
                string key = lost ? "Lost" : "NoCredit";
                string label = Text(key + "Label",c.name.Named("NAME"));
                string bodyKey = lost && c.returningBody ? "ReturnLoss" : key + "Text";
                string text = Text(bodyKey,c.name.Named("NAME"),Who(c).Named("CARRIER"),
                    (lost ? c.townName : p.Destination?.Label ?? c.townName).Named("TOWN"),c.mapName.Named("MAP"),
                    Text(c.reasonKey ?? "Closed").Named("CAUSE"));
                if (lost && c.paid) text += " " + Text("Retained",c.fee.Named("FEE"));
                c.resultSent = true;
                Find.LetterStack.ReceiveLetter(label,text,lost ? LetterDefOf.NegativeEvent : LetterDefOf.NeutralEvent,p.Destination);
            }
            catch (Exception ex) { Warn(ex); }
        }
    }
}
