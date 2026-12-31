using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// What the player reads of a camp's toll before the first stop: in the camp's inspect line and message, as a message when an order leads a caravan through a camp, and as a question at the Send
    /// button of the packing window. Every number comes from <see cref="Tolls.Judge"/>, the rule of the stop itself. Nothing is saved, no random number is drawn.
    /// </summary>
    internal static class TollWarnings
    {
        /// <summary>Test counter, never reset: warnings shown, as a message or as a question.</summary>
        internal static int StatWarned;
        /// <summary>Tests: the text of the last warning.</summary>
        internal static string LastWarning;

        /// <summary>The caravan the player selected last: selecting a camp to read of it takes the selection off the caravan.</summary>
        private static Caravan lastSelected;

        /// <summary>Camps the player was asked about at the Send button, with where that caravan goes and the tick of the answer: it is not told again when it leaves the map.</summary>
        internal static readonly Dictionary<(int camp, PlanetTile goal), int> agreed = new Dictionary<(int, PlanetTile), int>();
        // Reforming leaves the map inside the confirmed call, with no delay for packing.
        private static List<WorldParty> reforming;

        /// <summary>How long that holds. A caravan is packed and gone by then; if not, the packing was cancelled, and the next one to that goal is told again.</summary>
        private const int AgreedTicks = 2 * GenDate.TicksPerDay;

        private static readonly AccessTools.FieldRef<WorldRoutePlanner, Dialog_FormCaravan> PlannedDialog =
            AccessTools.FieldRefAccess<WorldRoutePlanner, Dialog_FormCaravan>("currentFormCaravanDialog");
        private static readonly AccessTools.FieldRef<Dialog_FormCaravan, bool> Reform = AccessTools.FieldRefAccess<Dialog_FormCaravan, bool>("reform");

        /// <summary>People and packs on the way: a caravan, or what is chosen in the packing window (then <see cref="caravan"/> is null).</summary>
        internal sealed class Travellers
        {
            internal string name;
            internal List<Pawn> people;
            internal List<ThingCount> packs;
            internal Caravan caravan;
        }

        internal static Travellers Of(Caravan c) => new Travellers { name = c.Label, people = c.PawnsListForReading, packs = Tolls.Packs(c), caravan = c };

        internal static Travellers Of(Dialog_FormCaravan dialog)
        {
            var packs = new List<ThingCount>();
            foreach (TransferableOneWay row in dialog.transferables)
            {
                if (row.AnyThing is null or Pawn) continue;
                int left = row.CountToTransfer;
                for (int i = 0; i < row.things.Count && left > 0; i++)
                {
                    int count = Math.Min(left, row.things[i].stackCount);
                    packs.Add(new ThingCount(row.things[i], count));
                    left -= count;
                }
            }
            // What the people carry already, where the window does not list it as goods of its own.
            IgnorePawnsInventoryMode mode = Reform(dialog) ? IgnorePawnsInventoryMode.IgnoreIfAssignedToUnloadOrPlayerPawn : IgnorePawnsInventoryMode.IgnoreIfAssignedToUnload;
            List<Pawn> people = TransferableUtility.GetPawnsFromTransferables(dialog.transferables);
            foreach (Pawn p in people)
                if (!InventoryCalculatorsUtility.ShouldIgnoreInventoryOf(p, mode))
                    foreach (Thing t in p.inventory.innerContainer) packs.Add(new ThingCount(t, t.stackCount));
            return new Travellers { name = "LW_Toll_Packing".Translate().Resolve(), people = people, packs = packs };
        }

        // ---- The camp's own lines --------------------------------------------------------------------------------

        /// <summary>Whom the camp stops, and what it would ask of the caravan that is being packed or was selected last; in the colony's first days, when that begins. Null when it takes no toll.</summary>
        internal static string Line(WorldParty band)
        {
            if (!Tolls.Asks(band)) return Tolls.WouldAsk(band) ? Later() : null;
            int strength = Camps.Approx(band.strength);
            string text = Stops(strength);
            Travellers who = Concerned(band);
            return who == null ? text : text + " " + Quote(band, who, strength);
        }

        private static (WorldParty camp, Caravan caravan, int strength, string text) drawn;
        /// <summary>The real time up to which the kept line is shown (tests set it back).</summary>
        internal static float drawnUntil;

        /// <summary><see cref="Line"/> for the inspect pane, which asks on every drawn frame, also in a paused game: worked out again after half a second, or at once for another camp, caravan or strength.</summary>
        internal static string DrawnLine(WorldParty band)
        {
            float now = Time.realtimeSinceStartup;
            int strength = Camps.Approx(band.strength);
            if (now >= drawnUntil || drawn.camp != band || drawn.caravan != lastSelected || drawn.strength != strength)
            {
                drawn = (band, lastSelected, strength, Line(band));
                drawnUntil = now + 0.5f;
            }
            return drawn.text;
        }

        private static string Later()
        {
            float left = Neighbourhood.FirstDays - (float)Find.TickManager.TicksGame / GenDate.TicksPerDay;
            return "LW_Toll_Later".Translate(CountLabel.Days(Mathf.CeilToInt(left)).Named("DAYS")).Resolve();
        }

        private static string Stops(int strength)
        {
            int free = Tolls.FightersToPass(strength);
            return (free <= 1 ? "LW_Toll_StopsUnarmed".Translate() : "LW_Toll_Stops".Translate(free.Named("COUNT"))).Resolve();
        }

        private static Travellers Concerned(WorldParty band)
        {
            Dialog_FormCaravan dialog = Find.WindowStack.WindowOfType<Dialog_FormCaravan>() ?? PlannedDialog(Find.WorldRoutePlanner);
            if (dialog?.transferables != null && dialog.CurrentTile.Layer == band.Tile.Layer)
            {
                Travellers packing = Of(dialog);
                if (packing.people.Count > 0) return packing;
            }
            Caravan c = lastSelected;
            if (c == null || !c.Spawned || !Find.WorldObjects.Contains(c) || !c.IsPlayerControlled || c.Tile.Layer != band.Tile.Layer || VehiclesCompat.IsVehicleCaravan(c)) return null;
            return Of(c);
        }

        private static string Quote(WorldParty band, Travellers who, int strength)
        {
            NamedArgument name = who.name.Named("CARAVAN");
            if (Passes(band, who)) return "LW_Toll_QuotePass".Translate(name).Resolve();
            switch (Tolls.Judge(who.people, who.packs, strength, out Tolls.Demand demand))
            {
                case Tolls.Verdict.TooStrong: return "LW_Toll_QuoteStrong".Translate(name).Resolve();
                case Tolls.Verdict.Nothing: return "LW_Toll_QuoteNothing".Translate(name).Resolve();
                default: return Price(who.name, demand);
            }
        }

        private static bool Passes(WorldParty band, Travellers who) => who.caravan != null ? Tolls.HasPass(band, who.caravan) : Tolls.HasPaid(band, who.people);

        private static string Price(string caravan, Tolls.Demand demand) =>
            (demand.goods.Count > 0 ? "LW_Toll_QuoteGoods" : "LW_Toll_Quote").Translate(caravan.Named("CARAVAN"), demand.Cost.Named("TOLL"),
                (Tuning.T.banditTollGoodsFactor - 1f).ToStringPercent().Named("EXTRA")).Resolve();

        // ---- The way ---------------------------------------------------------------------------------------------

        /// <summary>The camps on these tiles that would stop them, the nearest first. Only those the player can see: the map's icons can be switched off.</summary>
        internal static List<WorldParty> Stopping(Travellers who, List<PlanetTile> way)
        {
            var stops = new List<WorldParty>();
            foreach (PlanetTile tile in way)
                foreach (WorldParty band in Camps.Camped())
                    if (band.Tile == tile && Tolls.Asks(band) && band.Spawned && !ExpandableWorldObjectsUtility.HiddenByRules(band) && !stops.Contains(band)
                        && !Passes(band, who)
                        && Tolls.Judge(who.people, who.packs, Camps.Approx(band.strength), out _) == Tolls.Verdict.Stopped)
                        stops.Add(band);
            return stops;
        }

        /// <summary>The first camp on the way with its price, and how many more lie behind it.</summary>
        internal static string Text(Travellers who, List<WorldParty> stops)
        {
            WorldParty first = stops[0];
            Tolls.Judge(who.people, who.packs, Camps.Approx(first.strength), out Tolls.Demand demand);
            // A language pack from before 0.21 has no word for "it": the name again, not English in the middle of the sentence.
            string it = "LW_Toll_It".CanTranslate() ? "LW_Toll_It".Translate().Resolve() : who.name;
            string text = "LW_Toll_Warn".Translate(who.name.Named("CARAVAN"), Camps.Place(first.Tile).Named("PLACE")).Resolve().CapitalizeFirst() + " " + Price(it, demand);
            return stops.Count == 1 ? text : text + " " + "LW_Toll_WarnMore".Translate((stops.Count - 1).Named("COUNT")).Resolve();
        }

        /// <summary>The tiles ahead on a path, without the one they stand on: a camp there lets them walk out.</summary>
        internal static List<PlanetTile> Ahead(WorldPath path, PlanetTile from)
        {
            var way = new List<PlanetTile>();
            if (path == null || !path.Found) return way;
            for (int i = 0; i < path.NodesLeftCount; i++)
                if (path.Peek(i) != from) way.Add(path.Peek(i));
            return way;
        }

        /// <summary>A caravan was ordered along these tiles: one message when a camp there would stop it.</summary>
        internal static void Ordered(Caravan c, List<PlanetTile> way, bool leaving = false)
        {
            if (!c.IsPlayerControlled || Tolls.LeftAlone(c) || VehiclesCompat.IsVehicleCaravan(c)) return;
            Travellers who = Of(c);
            List<WorldParty> stops = Stopping(who, way);
            if (stops.Count == 0) return;
            if (leaving)
            {
                if (reforming != null && stops.TrueForAll(reforming.Contains)) return;
                bool told = true;
                foreach (WorldParty band in stops) told &= agreed.Remove((band.ID, c.pather.Destination), out int tick) && Find.TickManager.TicksGame - tick < AgreedTicks;
                if (told) return;
            }
            Told(Text(who, stops));
            MessageLines.Send(LastWarning, new LookTargets(stops[0]), MessageTypeDefOf.CautionInput, historical: false);
        }

        /// <summary>The same for a road the caravan is told to build: it walks there tile by tile.</summary>
        internal static void OrderedRoad(Caravan c, List<int> route)
        {
            var way = new List<PlanetTile>();
            foreach (int id in route)
                if (id != c.Tile.tileId) way.Add(new PlanetTile(id, c.Tile.Layer));
            Ordered(c, way);
        }

        private static void Told(string text)
        {
            LastWarning = text;
            StatWarned++;
        }

        /// <summary>What to ask before a packed caravan is sent (null: nothing), with the camps on its way.</summary>
        internal static string SendQuestion(Dialog_FormCaravan dialog, out List<WorldParty> stops)
        {
            stops = null;
            PlanetTile goal = CaravanPackingAdvice.DestinationTile(dialog);
            if (!goal.Valid || Camps.Live == 0 || dialog.transferables == null) return null;
            Travellers who = Of(dialog);
            using (WorldPath path = dialog.CurrentTile.Layer.Pather.FindPath(dialog.CurrentTile, goal, null))
                stops = Stopping(who, Ahead(path, dialog.CurrentTile));
            return stops.Count == 0 ? null : Text(who, stops) + "\n\n" + Stops(Camps.Approx(stops[0].strength)) + "\n\n" + "CaravanAreYouSure".Translate().Resolve();
        }

        internal static void ConfirmPacking(List<WorldParty> stops, PlanetTile goal)
        {
            int now = Find.TickManager.TicksGame;
            foreach (var entry in agreed)
                if (now - entry.Value >= AgreedTicks) agreed.Remove(entry.Key);
            foreach (WorldParty band in stops)
                if (!band.Destroyed && band.Camping) agreed[(band.ID, goal)] = now;
        }

        internal static void ForgetCamp(int campId)
        {
            foreach (var key in agreed.Keys)
                if (key.camp == campId) agreed.Remove(key);
        }

        internal static void ResetStatics()
        {
            lastSelected = null;
            LastWarning = null;
            drawn = default;
            drawnUntil = 0f;
            agreed.Clear();
        }

        // ---- Hooks -----------------------------------------------------------------------------------------------

        /// <summary>A caravan is being made out of people who leave a map: the game gives it two or three orders in one go, and only the last is the player's.</summary>
        private static int leaving;

        [HarmonyPatch(typeof(WorldSelector), nameof(WorldSelector.Select))]
        private static class Selected
        {
            private static void Postfix(WorldObject obj)
            {
                if (obj is Caravan { IsPlayerControlled: true } c) lastSelected = c;
            }
        }

        /// <summary>
        /// Every order to walk goes through StartPath. Not an order: the path made again after a load (it keeps the pause), a road job's next tile, and the order the caravan is already following.
        /// </summary>
        [HarmonyPatch(typeof(Caravan_PathFollower), nameof(Caravan_PathFollower.StartPath))]
        private static class Order
        {
            private static void Prefix(Caravan_PathFollower __instance, PlanetTile destTile, out bool __state) =>
                __state = __instance.Moving && __instance.curPath != null && __instance.Destination == destTile;

            private static void Postfix(Caravan_PathFollower __instance, bool __result, bool resetPauseStatus, bool __state)
            {
                if (!__result || __state || !resetPauseStatus || leaving > 0 || CompRoadBuilder.InternalStart || Camps.Live == 0) return;
                try
                {
                    Caravan c = Patch_PathFollower_RoadHopArrived.CaravanField(__instance);
                    if (c != null && __instance.Moving) Ordered(c, Ahead(__instance.curPath, c.Tile));
                }
                catch (Exception e) { LWLog.ErrorOnce("toll warning of an order: " + e, 0x4c570b20); }
            }
        }

        [HarmonyPatch(typeof(CaravanExitMapUtility), nameof(CaravanExitMapUtility.ExitMapAndCreateCaravan),
            typeof(IEnumerable<Pawn>), typeof(Faction), typeof(PlanetTile), typeof(PlanetTile), typeof(PlanetTile), typeof(bool))]
        private static class Leave
        {
            private static void Prefix() => leaving++;

            private static void Finalizer(Exception __exception, Caravan __result)
            {
                leaving = Math.Max(0, leaving - 1);
                if (__exception != null || __result == null || leaving > 0 || Camps.Live == 0) return;
                try
                {
                    if (__result.pather.Moving) Ordered(__result, Ahead(__result.pather.curPath, __result.Tile), leaving: true);
                }
                catch (Exception e) { LWLog.ErrorOnce("toll warning of a new caravan: " + e, 0x4c570b21); }
            }
        }

        /// <summary>The game asks its own questions about food and the like before it calls this; ours comes last, in the same kind of window, and "Go back" leads to the packing window.</summary>
        [HarmonyPatch]
        private static class Send
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Dialog_FormCaravan), "TryFormAndSendCaravan");
                yield return AccessTools.Method(typeof(Dialog_FormCaravan), "TryReformCaravan");
            }

            private static readonly MethodInfo CheckForErrors = AccessTools.Method(typeof(Dialog_FormCaravan), "CheckForErrors");
            private static Dialog_FormCaravan confirmed;

            private static bool Prefix(Dialog_FormCaravan __instance, MethodBase __originalMethod, ref bool __result)
            {
                if (confirmed == __instance || Testing.AutoTest.Active && Tolls.TestAnswer == null) return true;
                try
                {
                    string question = SendQuestion(__instance, out List<WorldParty> stops);
                    if (question == null) return true;
                    __result = false;
                    // The game's own refusal (too heavy, nobody to lead) is told by the call and comes before our question.
                    if (!(bool)CheckForErrors.Invoke(__instance, new object[] { TransferableUtility.GetPawnsFromTransferables(__instance.transferables) })) return false;
                    Told(question);
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(question, () => Confirm(__instance, __originalMethod, stops)));
                    return false;
                }
                catch (Exception e)
                {
                    LWLog.ErrorOnce("toll warning at the send button: " + e, 0x4c570b22);
                    return true;
                }
            }

            private static void Confirm(Dialog_FormCaravan dialog, MethodBase send, List<WorldParty> stops)
            {
                confirmed = dialog;
                try
                {
                    if (Reform(dialog)) reforming = stops;
                    if (!(bool)send.Invoke(dialog, null)) return;
                }
                finally
                {
                    confirmed = null;
                    reforming = null;
                }
                if (!Reform(dialog)) ConfirmPacking(stops, CaravanPackingAdvice.DestinationTile(dialog));
                dialog.Close(doCloseSound: false);
            }
        }
    }
}
