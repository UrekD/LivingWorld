using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>
    /// The colony's animals (and mechs) that are still on a help map when it closes: animals alone keep no map open, and the game would lose them with it, and what they carry. (Mechs do, and are
    /// fetched as soon as they are alone: <see cref="HelpMaps.Tick"/>.) They go to the colony's caravan beside the town, else home by themselves as a party of the colony, else they wait at the town as a caravan. Nothing is lost.
    /// </summary>
    public static class AnimalsHome
    {
        private const int NewsSeed = 0x4c570bc3;

        /// <summary>This party is the colony's animals on their way home.</summary>
        internal static bool Is(WorldParty p) => p != null && p.kind == LWPartyDefOf.LW_Envoy && p.Faction == Faction.OfPlayer && (EnvoyMission)p.mission == EnvoyMission.PlayerAnimals;

        /// <summary>Nobody of the colony is on the map any more, or it is about to be removed with the pawns still on it. Never throws.</summary>
        internal static void Fetch(Settlement town)
        {
            if (HelpMaps.Of(town.Map) is not { } r) return;
            try
            {
                List<Pawn> left = town.Map.mapPawns.AllPawns.Where(p => p.Faction == Faction.OfPlayer && !p.RaceProps.Humanlike && !p.Dead && !p.Destroyed).Distinct().ToList();
                if (left.Count == 0) return;
                int count = left.Count;
                string who = Count(left);
                string key = Near(town) is { } caravan && Join(caravan, left) ? "LW_HelpAnimals_Joined" : Walk(town, left) ? "LW_HelpAnimals_Walking" : Wait(town, left) ? "LW_HelpAnimals_Waiting" : null;
                if (key == null) throw new InvalidOperationException($"{left.Count} of {count} animals found no way out");
                ThreatNews.Tell("the colony's animals: ", Gen.HashCombineInt(NewsSeed, r.id), () => MessageLines.Send(
                    key.Translate(who.Named("ANIMALS"), town.Label.Named("TOWN")).Resolve(), town, MessageTypeDefOf.NeutralEvent));
            }
            catch (Exception e)
            {
                LWLog.Error("the colony's animals on a help map: " + e);
            }
        }

        private static string Count(List<Pawn> back)
        {
            int mechs = back.Count(p => p.RaceProps.IsMechanoid);
            var parts = new List<string>();
            if (back.Count > mechs) parts.Add(CountLabel.Of("LW_HelpAnimals_Count", back.Count - mechs));
            if (mechs > 0) parts.Add(CountLabel.Of("LW_HelpAnimals_CountMechs", mechs));
            return parts.ToCommaList(useAnd: true);
        }

        /// <summary>"your animals", "your mechs" or both.</summary>
        internal static NamedArgument Who(IEnumerable<Pawn> walking, bool capital = false)
        {
            bool mechs = false, animals = false;
            foreach (Pawn p in walking)
                if (p.RaceProps.IsMechanoid) mechs = true;
                else animals = true;
            string who = (!mechs ? "LW_HelpAnimals_Who" : animals ? "LW_HelpAnimals_WhoBoth" : "LW_HelpAnimals_WhoMechs").Translate().Resolve();
            return (capital ? who.CapitalizeFirst() : who).Named("WHO");
        }

        /// <summary>The colony's caravan at the town or on the next tile, with somebody in it who leads.</summary>
        private static Caravan Near(Settlement town)
        {
            var close = new List<PlanetTile>();
            Find.WorldGrid.GetTileNeighbors(town.Tile, close);
            return Find.WorldObjects.Caravans.Where(c => c is { Destroyed: false, IsPlayerControlled: true } && (c.Tile == town.Tile || close.Contains(c.Tile)) && c.PawnsListForReading.Any(p => p.IsColonist && !p.Dead))
                .OrderByDescending(c => c.Tile == town.Tile).ThenBy(c => c.ID).FirstOrDefault();
        }

        /// <summary>Those who made it are taken off the list; true when nobody is left on it.</summary>
        private static bool Join(Caravan caravan, List<Pawn> animals) => Each(animals, p =>
        {
            caravan.AddPawn(p, addCarriedPawnToWorldPawnsIfAny: true);
            if (!caravan.ContainsPawn(p)) return false;
            if (!Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
            return true;
        });

        private static bool Walk(Settlement town, List<Pawn> animals)
        {
            if (!LivingWorldMod.Settings.worldParties || LivingWorldMod.PreparingForRemoval || !PartyBudget.CanMake(LWPartyDefOf.LW_Envoy)) return false;
            Settlement home = Find.Maps.Where(m => m.IsPlayerHome).Select(m => m.Parent).OfType<Settlement>().Where(s => s.Faction == Faction.OfPlayer && Find.WorldReachability.CanReach(town.Tile, s.Tile))
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(town.Tile, s.Tile)).ThenBy(s => s.ID).FirstOrDefault();
            if (home == null) return false;
            // No room is asked for: they are a handful of parties at most, and the alternative is to lose them.
            WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, home, town, null, p =>
            {
                p.Tile = town.Tile;
                p.phase = PartyPhase.Returning;
                p.mission = (byte)EnvoyMission.PlayerAnimals;
            });
            bool all = Each(animals, party.Board);
            if (!party.Destroyed && !party.Passengers.Any()) party.Destroy();
            return all;
        }

        private static bool Wait(Settlement town, List<Pawn> animals)
        {
            animals.RemoveAll(p => p.Destroyed || p.Dead);
            if (animals.Count == 0) return true;
            foreach (Pawn p in animals) Loosen(p);
            Caravan caravan = CaravanMaker.MakeCaravan(animals, Faction.OfPlayer, town.Tile, addToWorldPawnsIfNotAlready: true);
            return animals.TrueForAll(caravan.ContainsPawn);
        }

        /// <summary>One that cannot be taken stays on the list and does not keep the others from it.</summary>
        private static bool Each(List<Pawn> animals, Func<Pawn, bool> take)
        {
            animals.RemoveAll(p =>
            {
                try
                {
                    Loosen(p);
                    return take(p);
                }
                catch (Exception e)
                {
                    LWLog.Error($"the colony's animal {p.thingIDNumber} on a help map: {e}");
                    return p.holdingOwner?.Owner is WorldObject;
                }
            });
            return animals.Count == 0;
        }

        /// <summary>Off the map, or out of the arms or the box that holds them: a map that is being removed hands nobody over.</summary>
        private static void Loosen(Pawn p)
        {
            if (p.Spawned)
            {
                if (p.carryTracker?.CarriedThing != null) p.carryTracker.TryDropCarriedThing(p.Position, ThingPlaceMode.Near, out _);
                p.GetLord()?.Notify_PawnLost(p, PawnLostCondition.ExitedMap);
                p.DeSpawn();
            }
            else p.holdingOwner?.Remove(p);
        }

        /// <summary>They are at the colony and walk in from the map's edge. Without a map to walk into, removing the party makes a caravan of them.</summary>
        internal static void Home(WorldParty p)
        {
            List<Pawn> back = p.Disembark(p.PlayerHome());
            if (back.Count > 0) MessageLines.Send("LW_HelpAnimals_Home".Translate(Count(back).Named("ANIMALS"), Town(p).Named("TOWN")).Resolve(), back[0], MessageTypeDefOf.PositiveEvent);
        }

        /// <summary>The row of the open matters.</summary>
        internal static string Status(WorldParty p)
        {
            int ticks = p.Origin is { } home ? p.EstimateArrivalForKnownDestination(home.Tile) : -1;
            return (ticks < 0 ? "LW_HelpAnimals_Status" : "LW_HelpAnimals_Status_ETA").Translate(Who(p.Passengers, capital: true), Town(p).Named("TOWN"), ticks.ToStringTicksToPeriod().Named("ETA")).Resolve();
        }

        internal static string Town(WorldParty p) => p.Destination?.Label ?? "LW_Party_Somewhere".Translate().Resolve();
    }
}
