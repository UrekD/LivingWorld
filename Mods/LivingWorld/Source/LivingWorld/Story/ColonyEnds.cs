using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>One colony of the player that ended (specs/v22.md part B, slice 1): typed fields and names only, nothing per person
    /// but the name. One per ended home, the list keeps the newest ten.</summary>
    public class ColonyEnd : IExposable
    {
        public string name;
        /// <summary>The surface tile (-1: a home off the surface, which leaves no ruin).</summary>
        public int tile = -1;
        /// <summary>The game tick of the end: a home settled on the tile after it is another colony.</summary>
        public int ticks;
        public int byFactionId = -1;
        /// <summary>Their name then: they can be gone or be called something else when it is told.</summary>
        public string byName;
        public FallCause cause;
        /// <summary>How many of the colony's people were found at the end, dead, alive or taken.</summary>
        public int people;
        public List<string> names = new List<string>();
        /// <summary>The <see cref="LegendRecord.id"/> of the Fall row (-1: none, the inert run).</summary>
        public int legendId = -1;
        /// <summary>New people took the home over after this end: what becomes of it now is another colony's end.</summary>
        public bool resettled;

        public void ExposeData()
        {
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref tile, "tile", -1);
            Scribe_Values.Look(ref ticks, "ticks");
            Scribe_Values.Look(ref byFactionId, "by", -1);
            Scribe_Values.Look(ref byName, "byName");
            Scribe_Values.Look(ref cause, "cause");
            Scribe_Values.Look(ref people, "people");
            Scribe_Values.Look(ref legendId, "legend", -1);
            Scribe_Values.Look(ref resettled, "resettled");
            Scribe_Collections.Look(ref names, "names", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) names ??= new List<string>();
        }
    }

    /// <summary>What stays of a colony that ended: the record of its end when the game ends (nobody of the colony is left anywhere) or its people
    /// leave their last home, and a ruin with its name when a home of the player leaves the world. A home that lives is never touched; a
    /// gravship that flies on leaves nothing; a colony that fell before 0.22 is not invented.</summary>
    public static class ColonyEnds
    {
        public const int MaxEnds = 10, MaxNames = 8, NearTiles = 25;

        /// <summary>The game has just found nobody of the colony anywhere: every home of the player is recorded as ended, once.</summary>
        internal static void Notify_GameEnding()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!Ready(comp) || Find.WorldObjects == null) return;
            var seen = new HashSet<int>(); // who was taken is of no home: counted with the first
            foreach (Settlement s in Homes())
            {
                try { End(comp, s, s.Map, seen); }
                catch (Exception e) { LWLog.ErrorOnce("the end of " + s.Label + ": " + e, 0x4c570e01); }
            }
        }

        private static List<Settlement> Homes()
        {
            var homes = new List<Settlement>();
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s?.Faction is { IsPlayer: true } && !s.Destroyed && !EmpireCompat.IsForeignManagedColony(s)) homes.Add(s);
            return homes;
        }

        /// <summary>No other home of the player is left: no settlement, no other map that counts as a home (a landed gravship), no gravship in the air.</summary>
        private static bool LastHome(Settlement home) =>
            Homes().TrueForAll(s => s == home) && !Find.Maps.Exists(m => m != home.Map && m.IsPlayerHome) && Find.CurrentGravship == null;

        private static bool Ready(LivingWorldComponent comp) =>
            comp?.CanAllocate == true && !comp.preparedForRemoval && !LivingWorldMod.PreparingForRemoval && !SimClock.InHistory && !Tuning.Inert;

        /// <summary>Records the end of one home, once per home: a second call for the same tile and the same settling changes nothing. The map
        /// may be gone (null): then nobody is named and nobody did it. Returns the record, or null when nothing was written.</summary>
        internal static ColonyEnd End(LivingWorldComponent comp, Settlement home, Map map, HashSet<int> seen = null)
        {
            if (!Ready(comp) || home == null || EndOf(comp, home) != null) return null;
            Faction by = map == null ? null : Attacker(map);
            ColonyEnd end = Read(home, map, by, by != null ? FallCause.Razed : FallCause.Collapsed, seen);
            Write(comp, end, by, home);
            return end;
        }

        /// <summary>The end of one home as its map shows it now; nothing is written yet.</summary>
        private static ColonyEnd Read(Settlement home, Map map, Faction by, FallCause cause, HashSet<int> seen = null)
        {
            var end = new ColonyEnd
            {
                name = LegendRecords.SnapName(home.Label) ?? "?", tile = Territory.LayerOf(home.Tile)?.IsRootSurface == true ? home.Tile.tileId : -1,
                ticks = SimClock.Now, byFactionId = by?.loadID ?? -1, byName = by?.Name, cause = cause,
            };
            if (map != null) end.people = People(map, end.names, seen);
            return end;
        }

        private static void Write(LivingWorldComponent comp, ColonyEnd end, Faction by, Settlement home)
        {
            (comp.lw_colonyEnds ??= new List<ColonyEnd>()).Add(end);
            while (comp.lw_colonyEnds.Count > MaxEnds) comp.lw_colonyEnds.RemoveAt(0);
            LegendRecord fall = LegendRecords.Add(comp, LegendKind.Fall, Faction.OfPlayer, by, end.tile, end.name, detail: end.cause.ToString(), nameA: end.name);
            end.legendId = fall?.id ?? -1;
            comp.chronicle.RecordIfAvailable(LWChronicleDefOf.LW_ColonyFell, Text(end), Faction.OfPlayer, by, home, home.Tile, involvesPlayer: true, silent: true);
        }

        /// <summary>The record of this home's end, if it was written since the home was settled and nobody has taken it over after it.</summary>
        internal static ColonyEnd EndOf(LivingWorldComponent comp, Settlement home)
        {
            if (comp?.lw_colonyEnds == null || home == null) return null;
            int tile = Territory.LayerOf(home.Tile)?.IsRootSurface == true ? home.Tile.tileId : -1;
            foreach (ColonyEnd e in comp.lw_colonyEnds)
                if (e != null && e.tile == tile && (tile >= 0 || e.name == home.Label) && e.ticks >= home.creationGameTicks && !e.resettled) return e;
            return null;
        }

        /// <summary>The ends within <see cref="NearTiles"/> of a surface tile, oldest first: what a town there knows of.</summary>
        internal static IEnumerable<ColonyEnd> Near(LivingWorldComponent comp, PlanetTile tile)
        {
            if (comp?.lw_colonyEnds == null || Territory.LayerOf(tile)?.IsRootSurface != true || Find.WorldGrid == null) yield break;
            foreach (ColonyEnd e in comp.lw_colonyEnds)
                if (e != null && e.tile >= 0 && e.tile != tile.tileId && Find.WorldGrid.ApproxDistanceInTiles(new PlanetTile(e.tile), tile) <= NearTiles) yield return e;
        }

        internal static string Text(ColonyEnd end)
        {
            return end.byName != null
                ? LWChronicleDefOf.LW_ColonyFell.text.Formatted(end.name.Named("COLONY"), end.byName.Named("BY")).Resolve()
                : (end.cause == FallCause.Abandoned ? "LW_ColonyFell_Left" : "LW_ColonyFell_NoOne").Translate(end.name.Named("COLONY")).Resolve();
        }

        /// <summary>The people who hold the map: the faction with the most armed humanlike enemies of the colony on it (null: nobody). A prisoner, a
        /// wounded raider and one who runs hold nothing.</summary>
        internal static Faction Attacker(Map map)
        {
            if (map?.mapPawns == null) return null;
            var count = new Dictionary<Faction, int>();
            Faction best = null;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p?.Faction == null || p.Faction.IsPlayer || !p.RaceProps.Humanlike || p.IsPrisoner || p.equipment?.Primary == null
                    || p.ThreatDisabled(null) || p.MentalStateDef == MentalStateDefOf.PanicFlee || !p.HostileTo(Faction.OfPlayer)) continue;
                count[p.Faction] = count.TryGetValue(p.Faction, out int n) ? n + 1 : 1;
                if (best == null || count[p.Faction] > count[best] || count[p.Faction] == count[best] && p.Faction.loadID < best.loadID) best = p.Faction;
            }
            return best;
        }

        /// <summary>Counts the colony's people found on the map (alive, dead or buried) and taken by others, and fills the first names, sorted, up to
        /// <see cref="MaxNames"/>. Nothing but the name is kept of anyone. <paramref name="seen"/>: who another home has counted already.</summary>
        internal static int People(Map map, List<string> names, HashSet<int> seen = null)
        {
            seen ??= new HashSet<int>();
            var all = new List<string>();
            void Take(Pawn p)
            {
                if (p == null || p.Faction?.IsPlayer != true && p.HostFaction?.IsPlayer != true || !p.RaceProps.Humanlike || p.IsSlave || !seen.Add(p.thingIDNumber)) return;
                all.Add(p.LabelShort ?? "?");
            }
            if (map?.mapPawns != null)
            {
                foreach (Pawn p in map.mapPawns.AllPawns)
                    if (p.Faction?.IsPlayer == true) Take(p);
                var corpses = new List<Corpse>();
                ThingOwnerUtility.GetAllThingsRecursively(map, ThingRequest.ForGroup(ThingRequestGroup.Corpse), corpses);
                foreach (Corpse c in corpses)
                    if (c.InnerPawn?.Faction?.IsPlayer == true) Take(c.InnerPawn);
            }
            // The captors keep the list of whom they took; who has joined them is no longer of the colony.
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                if (f?.kidnapped?.KidnappedPawnsListForReading is { } taken)
                    foreach (Pawn p in taken)
                        if (p?.Faction?.IsPlayer == true) Take(p);
            all.Sort(string.CompareOrdinal);
            names?.Clear();
            for (int i = 0; names != null && i < all.Count && i < MaxNames; i++) names.Add(all[i]);
            return all.Count;
        }

        /// <summary>What a home's abandonment needs after the game has taken it away.</summary>
        public sealed class AbandonState
        {
            internal string label;
            internal PlanetTile tile;
            internal Faction by;
            internal Settlement home;
            /// <summary>Nobody of the colony lives there: its end, when recorded, is what became of the home.</summary>
            internal bool dead;
            /// <summary>The end to write when this was the last home and its end is not recorded yet; else null.</summary>
            internal ColonyEnd end;
        }

        /// <summary>Before the game abandons a home of the player: its name, tile and who holds its map. Null when nothing is to be done
        /// (another faction's, a gravship that flies on, off the surface, the mod leaving).</summary>
        internal static AbandonState BeforeAbandon(Settlement home, bool wasGravshipLaunch)
        {
            if (wasGravshipLaunch || home?.Faction is not { IsPlayer: true } || home.Destroyed || !Ready(LivingWorldComponent.Instance)) return null;
            if (home.Tile.LayerDef != PlanetLayerDefOf.Surface || Territory.LayerOf(home.Tile)?.IsRootSurface != true || EmpireCompat.IsForeignManagedColony(home)) return null;
            Map map = home.Map;
            // A home whose people are all dead or gone was sacked; one its people walk away from is abandoned.
            bool dead = map == null || map.mapPawns.FreeColonistsSpawnedCount == 0;
            Faction by = dead ? Attacker(map) : null;
            return new AbandonState
            {
                label = home.Label, tile = home.Tile, by = by, home = home, dead = dead,
                // Its people can be away with a caravan: the game does not end, but the colony has no home left.
                end = LastHome(home) && EndOf(LivingWorldComponent.Instance, home) == null ? Read(home, map, by, by != null ? FallCause.Razed : FallCause.Abandoned) : null,
            };
        }

        /// <summary>After the game abandoned it: the end of the colony when it was its last home, then the nameless marker the game left
        /// becomes a ruin with the colony's name and its row in the Legends, linked to the record of the end when there is one. Returns the ruin, null when none was made.</summary>
        internal static DestroyedSettlement AfterAbandon(AbandonState state)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (state == null || !Ready(comp) || Find.WorldObjects == null) return null;
            if (state.end != null && state.home.Destroyed && EndOf(comp, state.home) == null)
            {
                Write(comp, state.end, state.by, state.home);
                // The side taken in a war outlives the home: a colony that stays away from it for good has to say so.
                if (Sides.Current(comp) is War w) MessageLines.Send("LW_Sides_LastHome".Translate(Sides.SideName(w)).Resolve(), MessageTypeDefOf.NeutralEvent);
            }
            PlanetTile tile = state.tile;
            WorldObject marker = null;
            foreach (WorldObject o in Find.WorldObjects.AllWorldObjects)
                if (o is AbandonedSettlement && o.Tile == tile && o.Faction is { IsPlayer: true }) { marker = o; break; }
            // Another mod left something else here, or holds the tile: that is its place, not a ruin of ours.
            if (marker == null || Expansion.OccupiedByOther(tile, null)) return null;
            DestroyedSettlement ruin = AddRuin(tile);
            if (ruin == null) return null;
            Find.WorldObjects.Remove(marker);
            // Those who sacked it can be gone by now, from its map or from the world: the record of the end knows them. People who came after
            // that end and leave the home now abandon it.
            ColonyEnd end = EndOf(comp, state.home);
            if (end != state.end && !state.dead) end = null;
            bool razed = end != null ? end.cause == FallCause.Razed : state.by != null;
            LegendRecord legend = LegendRecords.Add(comp, LegendKind.Ruin, Faction.OfPlayer, end == null ? state.by : null, tile.tileId, state.label,
                detail: (razed ? FallCause.Razed : FallCause.Abandoned).ToString(), causeId: end?.legendId ?? -1, nameB: end?.byName);
            if (end != null) legend.factionB = end.byFactionId;
            RuinExpeditions.RecordRaze(comp, ruin, legend, null);
            return ruin;
        }

        /// <summary>Puts a ruin a caravan can explore on the tile; null, and nothing on the tile, when another mod's def makes something else or
        /// adding it fails.</summary>
        private static DestroyedSettlement AddRuin(PlanetTile tile)
        {
            if (WorldObjectMaker.MakeWorldObject(tile.LayerDef.DestroyedSettlementWorldObjectDef) is not DestroyedSettlement ruin || ruin.GetComponent<RuinExpeditionComp>() == null) return null;
            ruin.Tile = tile;
            ruin.SetFaction(Faction.OfPlayer);
            try { Find.WorldObjects.Add(ruin); }
            catch
            {
                // The game lists an object before it sets it up: half a ruin would go into the save.
                if (Find.WorldObjects.Contains(ruin)) Find.WorldObjects.Remove(ruin);
                throw;
            }
            return ruin;
        }
    }

    /// <summary>The game has just found nobody of the colony: what stays of it is written once. First and last around the check, so that
    /// everyone else who keeps a game going has spoken.</summary>
    [HarmonyPatch(typeof(GameEnder), nameof(GameEnder.CheckOrUpdateGameOver))]
    public static class Patch_GameEnder_ColonyEnds
    {
        /// <summary>The game that found nobody while a colony moves or a map is made: its people are in no map yet, the next check knows.</summary>
        private static GameEnder waiting;

        [HarmonyPriority(Priority.First)]
        public static void Prefix(GameEnder __instance, out bool __state) => __state = __instance?.gameEnding ?? false;

        [HarmonyPriority(Priority.Last)]
        public static void Postfix(GameEnder __instance, bool __state)
        {
            if (__instance == null) return;
            bool ended = __instance.gameEnding && (!__state || waiting == __instance);
            waiting = ended && (QuestPart_NewColony.IsGeneratingNewColony || MapGenerator.mapBeingGenerated != null) ? __instance : null;
            if (ended && waiting == null) ColonyEnds.Notify_GameEnding();
        }
    }

    /// <summary>The player goes on with new wanderers after the game's end: they live in the same home, which the game settles no second time.</summary>
    [HarmonyPatch(typeof(IncidentWorker_GameEndedWanderersJoin), "TryExecuteWorker")]
    public static class Patch_GameEndedWanderersJoin_ColonyEnds
    {
        public static void Postfix(IncidentParms parms, bool __result)
        {
            if (!__result || parms?.target is not Map { Parent: Settlement home }) return;
            if (ColonyEnds.EndOf(LivingWorldComponent.Instance, home) is { } end) end.resettled = true;
        }
    }

    /// <summary>A home of the player that is abandoned leaves a ruin with its name, not the game's nameless marker. A gravship launch
    /// (the colony flies on) and a home off the surface are left to the game.</summary>
    [HarmonyPatch(typeof(Settlement), nameof(Settlement.Abandon))]
    public static class Patch_Settlement_Abandon
    {
        public static void Prefix(Settlement __instance, bool wasGravshipLaunch, out ColonyEnds.AbandonState __state)
        {
            __state = null;
            try { __state = ColonyEnds.BeforeAbandon(__instance, wasGravshipLaunch); }
            catch (Exception e) { LWLog.ErrorOnce("before a home is abandoned: " + e, 0x4c570e02); }
        }

        public static void Postfix(ColonyEnds.AbandonState __state)
        {
            if (__state == null) return;
            try { ColonyEnds.AfterAbandon(__state); }
            catch (Exception e) { LWLog.ErrorOnce("the ruin of an abandoned home: " + e, 0x4c570e03); }
        }
    }
}
