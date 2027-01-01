using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Request trader from a town: the comms console's <i>Request trader</i> offers the ally's towns within reach, and
    /// the caravan walks from the one picked, with that town's goods, instead of arriving at a set time. Vanilla's own cost stays (goodwill,
    /// cooldown); a caravan that cannot deliver hands its request back, once, as vanilla's own queued incident.
    /// </summary>
    public static class RequestedTraders
    {
        /// <summary>Our postfix is on the Request trader option and our prefix on the queue's Add (process-level, proven after patching): without both the colony would pick a town and get vanilla's caravan.</summary>
        public static bool Patched { get; private set; }

        /// <summary>The setting, our trader worker, both patches and play.</summary>
        public static bool Active => LivingWorldMod.Settings.requestedCaravansWalk && Tuning.T != null && PartyBudget.CanMake(LWPartyDefOf.LW_Merchants)
            && IncidentWorkers.Ready(IncidentDefOf.TraderCaravanArrival, typeof(IncidentWorker_TraderCaravanArrival_LW)) && Patched && !SimClock.InHistory;

        /// <summary>After patching: both patches are installed by this mod, or Request trader stays vanilla's.</summary>
        public static void CheckPatched(Harmony harmony)
        {
            MethodBase option = Patch_FactionDialogMaker_RequestTraderOption.TargetMethod(), add = Patch_IncidentQueue_Add_RequestedTraders.TargetMethod();
            bool postfix = option != null && Harmony.GetPatchInfo(option)?.Postfixes.Any(p => p.owner == harmony.Id && p.PatchMethod.DeclaringType == typeof(Patch_FactionDialogMaker_RequestTraderOption)) == true;
            bool prefix = add != null && Harmony.GetPatchInfo(add)?.Prefixes.Any(p => p.owner == harmony.Id && p.PatchMethod.DeclaringType == typeof(Patch_IncidentQueue_Add_RequestedTraders)) == true;
            Patched = postfix && prefix;
            if (!Patched) LWLog.Warning($"requested caravans are not patched (option {postfix}, queue {prefix}); Request trader stays vanilla");
        }

        // The town picked, while vanilla's action runs (the queue patch reads it).
        private static int scopeFactionId = -1, scopeTownId = -1;
        private static bool warnedForeign;

        /// <summary>A launch is under way: a route that fails inside it is the launch's failure (the request goes to vanilla's queue), not a request lost on the road.</summary>
        internal static bool Launching;

        // Tests.
        internal static bool TestLaunchFails, TestLaunchThrows;
        internal static DiaNode LastKindNode;
        internal static int StatLaunched, StatRerouted;

        internal static void ResetStatics()
        {
            scopeFactionId = scopeTownId = -1;
            warnedForeign = false;
            Launching = false;
            TestLaunchFails = TestLaunchThrows = false;
            LastKindNode = null;
            StatLaunched = StatRerouted = 0;
        }

        /// <summary>The towns that can be asked, nearest first: the faction's, active, free of a map or a quest, reachable and within reach; at most the tuned number.</summary>
        internal static List<Settlement> TownsFor(Faction f, Map map)
        {
            var list = new List<(Settlement s, float d)>();
            FactionState fs = LivingWorldComponent.Instance?.ExistingStateFor(f);
            if (fs == null) return new List<Settlement>();
            foreach (CompSettlementLife s in fs.settlements)
                if (TownOk(f, s.Settlement, map, out float d)) list.Add((s.Settlement, d));
            return list.OrderBy(x => x.d).ThenBy(x => x.s.ID).Take(Tuning.T.traderRequestMaxTowns).Select(x => x.s).ToList();
        }

        internal static bool TownOk(Faction f, Settlement s, Map map) => TownOk(f, s, map, out _);

        private static bool TownOk(Faction f, Settlement s, Map map, out float tiles)
        {
            tiles = 0f;
            CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
            if (life == null || !life.Active || Sickness.Shut(life) || s.Faction != f || SettlementOps.Protected(s) || !Find.WorldReachability.CanReach(s.Tile, map.Tile)) return false;
            tiles = Find.WorldGrid.ApproxDistanceInTiles(s.Tile, map.Tile);
            return tiles <= Tuning.T.traderRequestReach;
        }

        /// <summary>Vanilla's request (queue the caravan, cooldown, goodwill) with the town picked in scope; a town no longer fit leaves vanilla's action alone.</summary>
        internal static void Run(Action vanilla, Faction f, Settlement town, Map map = null)
        {
            if (Sides.ShutTo(f)) return; // vanilla's action charges the goodwill: nobody would come for it
            map ??= Find.AnyPlayerHomeMap;
            if (!Active || map == null || !TownOk(f, town, map))
            {
                vanilla();
                return;
            }
            scopeFactionId = f.loadID;
            scopeTownId = town.ID;
            try
            {
                vanilla();
            }
            finally
            {
                scopeFactionId = scopeTownId = -1;
            }
        }

        /// <summary>The queue patch's question: the caravan being queued is the one asked of this town.</summary>
        internal static bool TryTake(IncidentDef def, IncidentParms parms)
        {
            if (scopeTownId < 0 || def != IncidentDefOf.TraderCaravanArrival || parms?.faction == null || parms.faction.loadID != scopeFactionId) return false;
            return Bridge.TryDispatchRequestedTraders(def, parms, LivingWorldComponent.WorldObjectById(scopeTownId) as Settlement);
        }

        /// <summary>
        /// A requested caravan that cannot come hands its request back to vanilla's queue, once: at once, with vanilla's retry window. Not a launch that
        /// failed (the dispatcher hands that one over itself), not a request that is no longer one (a quest's, an unforced one), and not to a
        /// faction that is hostile now or shut to the colony (Story/Sides.cs), or a colony that is gone.
        /// </summary>
        internal static void HandBack(WorldParty p, IncidentParms requested)
        {
            if (requested == null || !requested.forced || requested.quest != null || Launching) return;
            Faction f = requested.faction ?? p?.Faction;
            if (f is not { defeated: false } || f.HostileTo(Faction.OfPlayer) || Sides.ShutTo(f) || requested.target is not Map map || !Find.Maps.Contains(map) || !map.IsPlayerHome) return;
            // The queue executes the live worker, which reads its category after a successful arrival.
            static IncidentDef QueueableTrader(IncidentDef candidate) =>
                IncidentWorkers.ReadDeferred(candidate) is IncidentWorker_TraderCaravanArrival trader && trader.def.category != null ? trader.def : null;
            var def = QueueableTrader(IncidentDefOf.TraderCaravanArrival) ?? QueueableTrader(p?.deferredDef);
            if (def == null)
            {
                // Old parties did not store the charge. Rev60 charges 15 goodwill plus at most 4
                // for moving towards natural goodwill. Settle at the upper bound, capped as usual.
                var player = Faction.OfPlayer;
                int goodwill = Math.Min(100, player.BaseGoodwillWith(f) + 19);
                player.RelationWith(f).baseGoodwill = f.RelationWith(player).baseGoodwill = goodwill;
                if (f.lastTraderRequestTick == p.departedTicks) f.lastTraderRequestTick = Find.TickManager.TicksGame - 240000;
                p.deferredParms = null;
                player.Notify_GoodwillSituationsChanged(f, false, null, null);
                MessageLines.Send("LW_RequestTrader_Settled".Translate(f.Name), MessageTypeDefOf.NeutralEvent);
                return;
            }
            // What the failed attempt resolved is not the request's: vanilla finds a fresh entry cell.
            requested.spawnCenter = IntVec3.Invalid;
            requested.spawnRotation = Rot4.South;
            // Outside the scope of a request being made: the queue patch must not take this one for the request under way.
            (int faction, int town) = (scopeFactionId, scopeTownId);
            scopeFactionId = scopeTownId = -1;
            try
            {
                Find.Storyteller.incidentQueue.Add(def, Find.TickManager.TicksGame, requested, 240000);
                p.deferredParms = null;
            }
            finally
            {
                (scopeFactionId, scopeTownId) = (faction, town);
            }
            StatRerouted++;
            MessageLines.Send("LW_RequestTrader_Rerouted".Translate((p?.originName ?? "?").Named("TOWN"), map.Parent.Label.Named("COLONY"), f.Name.Named("FACTION")), MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>The mod is being removed: each caravan on the road hands its request back to vanilla (a prepared world has no parties to deliver it).</summary>
        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            foreach (WorldParty p in WorldParty.All.ToArray())
            {
                if (!p.CarriesTraderIncident) continue;
                IncidentParms requested = p.deferredParms;
                HandBack(p, requested);
                p.deferredParms = null;
            }
        }

        // ---- The dialog ----

        private static string TextOf(DiaOption o) => (string)Traverse.Create(o).Field("text").GetValue();

        /// <summary>The comms console's Request trader: the kind node's options each lead to a choice of town, which leads on to vanilla's own "sent" node.</summary>
        internal static void OnOption(DiaOption opt, Map map, Faction f, Pawn negotiator)
        {
            if (!Active || opt == null || opt.disabled || opt.link == null || Bridge.TravelTarget(map) == null || !FactionState.IsSimulated(f) || !Bridge.PartiesAllowed(f)) return;
            DiaNode kinds = opt.link;
            string sentText = "TraderSent".Translate(f.leader).CapitalizeFirst().RawText;
            DiaNode sent = null;
            var requests = new List<DiaOption>();
            foreach (DiaOption o in kinds.options)
            {
                if (o.action == null) continue;
                if (o.linkLateBind != null || o.link == null || (sent != null && o.link != sent) || o.link.text.RawText != sentText)
                {
                    if (!warnedForeign) LWLog.Warning($"the request trader dialog of {f.Name} has a shape this mod does not know (another mod?); left as it is");
                    warnedForeign = true;
                    return;
                }
                sent = o.link;
                requests.Add(o);
            }
            if (requests.Count == 0) return;
            List<Settlement> towns = TownsFor(f, map);
            if (towns.Count == 0) return;
            LastKindNode = kinds;
            foreach (DiaOption o in requests)
            {
                Action vanilla = o.action;
                var choose = new DiaNode("LW_RequestTrader_ChooseTown".Translate());
                foreach (Settlement town in towns)
                {
                    Settlement t = town;
                    choose.options.Add(new DiaOption("LW_RequestTrader_Town".Translate(t.Label.Named("TOWN"), Find.WorldGrid.ApproxDistanceInTiles(t.Tile, map.Tile).ToString("0").Named("TILES")))
                    {
                        action = () => Run(vanilla, f, t, map),
                        link = sent,
                    });
                }
                choose.options.Add(new DiaOption("GoBack".Translate()) { link = kinds });
                o.action = null;
                o.link = choose;
            }
        }
    }

    /// <summary>Request trader: offers the towns that can send the caravan; a people the colony stands against sends none and says why.</summary>
    [HarmonyPatch]
    public static class Patch_FactionDialogMaker_RequestTraderOption
    {
        private static readonly Type[] Args = { typeof(Map), typeof(Faction), typeof(Pawn) };

        static bool Prepare()
        {
            if (TargetMethod() != null) return true;
            LWLog.Warning("FactionDialogMaker.RequestTraderOption not found; Request trader stays vanilla");
            return false;
        }

        public static MethodBase TargetMethod() => AccessTools.Method(typeof(FactionDialogMaker), "RequestTraderOption", Args);

        static void Postfix(DiaOption __result, Map map, Faction faction, Pawn negotiator)
        {
            try
            {
                if (Sides.ShutReason(faction) is string why) __result?.Disable(why);
                RequestedTraders.OnOption(__result, map, faction, negotiator);
            }
            catch (Exception e)
            {
                LWLog.Error("request trader option: " + e);
            }
        }
    }

    /// <summary>The caravan vanilla's request action queues, while a town is picked: it walks from that town instead.</summary>
    [HarmonyPatch]
    public static class Patch_IncidentQueue_Add_RequestedTraders
    {
        public static MethodBase TargetMethod() => AccessTools.Method(typeof(IncidentQueue), nameof(IncidentQueue.Add), new[] { typeof(IncidentDef), typeof(int), typeof(IncidentParms), typeof(int) });

        static bool Prepare()
        {
            if (TargetMethod() != null) return true;
            LWLog.Warning("IncidentQueue.Add not found; Request trader stays vanilla");
            return false;
        }

        static bool Prefix(IncidentDef def, IncidentParms parms, ref bool __result)
        {
            try
            {
                if (!RequestedTraders.TryTake(def, parms)) return true;
            }
            catch (Exception e)
            {
                LWLog.Error("requested caravan: " + e);
                return true;
            }
            __result = true;
            return false;
        }
    }
}
