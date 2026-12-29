using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>Who is in a ruin when a caravan comes: the town's dead in their graves, and in one ruin of four outlaws in a house. All of it is
    /// the game's own (graves, corpses, a lord), so the map saves and closes like any other.</summary>
    internal static class RuinPeople
    {
        /// <summary>After this many years some of the graves have been opened.</summary>
        private const int OldYears = 5;
        private const float PoorPower = 50f, ShareOfPoints = 0.4f;

        /// <summary>Tests and pictures: whether outlaws live in the next ruin, whatever its id says.</summary>
        internal static bool? TestOutlaws;

        // The stone says who lies here; the game sets this only for the colony's own dead.
        private static readonly AccessTools.FieldRef<Building_Casket, bool> contentsKnown = AccessTools.FieldRefAccess<Building_Casket, bool>("contentsKnown");

        /// <summary>Somebody who died in the town and left no body anywhere.</summary>
        internal sealed class Dead
        {
            internal string name;
            internal long diedAbs;
            /// <summary>The dead person, if the game still has them: only read, for age and gender.</summary>
            internal Pawn pawn;
        }

        // ---- The dead ----

        /// <summary>Three to six graves in rows beside the houses. One bears the name of somebody known to have died here.</summary>
        internal static void DigGraves(Map map, LivingWorldComponent comp, LegendRecord ruin, Faction people, List<IntVec3> houseCells)
        {
            if (ruin == null || people == null || people.IsPlayer || !people.def.humanlikeFaction || houseCells.Count == 0) return;
            long fallAbs = (ruin.year - 5500L) * GenDate.TicksPerYear + (long)ruin.day * GenDate.TicksPerDay;
            Dead named = NamedDead(comp, map.Tile, ruin);
            int count = Rand.RangeInclusive(3, 6);
            if (ruin.Silent)
            {
                var rooms = houseCells.Where(c => c.InBounds(map) && c.Standable(map) && c.GetFirstItem(map) == null).ToList();
                rooms.Shuffle();
                foreach (IntVec3 cell in rooms.Take(count))
                    if (Body(people, null, fallAbs, map.Tile) is Corpse corpse)
                        GenSpawn.Spawn(corpse, cell, map);
                if (named == null) return;
                count = 1;
            }
            List<IntVec3> plot = Plot(map, houseCells, count);
            plot.Shuffle();
            int opened = RuinMapGeneration.AgeYears(ruin, SimClock.TicksAbs) < OldYears ? 0 : Math.Min(plot.Count - 1, Math.Max(1, plot.Count / 3));
            for (int i = 0; i < plot.Count; i++)
            {
                bool full = i < plot.Count - opened;
                Corpse body = full ? Body(people, i == 0 ? named : null, fallAbs - Rand.Range(0, GenDate.TicksPerYear), map.Tile) : null;
                if (full && body == null) continue;
                foreach (IntVec3 cell in GraveCells(plot[i])) cell.GetPlant(map)?.Destroy();
                var grave = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Grave), plot[i], map, Rot4.South) as Building_Grave;
                if (body == null)
                {
                    foreach (IntVec3 cell in GenAdj.CellsAdjacent8Way(plot[i], Rot4.South, ThingDefOf.Grave.size))
                        if (cell.InBounds(map) && Rand.Bool) FilthMaker.TryMakeFilth(cell, map, ThingDefOf.Filth_Dirt);
                }
                else if (grave != null && grave.TryAcceptThing(body, allowSpecialEffects: false)) contentsKnown(grave) = true;
                else body.Destroy();
            }
        }

        private static CellRect GraveCells(IntVec3 cell) => GenAdj.OccupiedRect(cell, Rot4.South, ThingDefOf.Grave.size);

        /// <summary>Two rows of three on open ground near a house; of many tries the one with room for the most.</summary>
        private static List<IntVec3> Plot(Map map, List<IntVec3> houseCells, int count)
        {
            var houses = new HashSet<IntVec3>(houseCells);
            bool Free(IntVec3 c) => c.InBounds(map) && !houses.Contains(c) && !c.Roofed(map) && c.Standable(map) && c.GetEdifice(map) == null
                && c.GetFirstItem(map) == null && c.SupportsStructureType(map, ThingDefOf.Grave.terrainAffordanceNeeded);
            int near = GenRadial.NumCellsInRadius(3f), far = GenRadial.NumCellsInRadius(14f);
            var best = new List<IntVec3>();
            for (int i = 0; i < 300 && best.Count < count; i++)
            {
                IntVec3 corner = houseCells.RandomElement() + GenRadial.RadialPattern[Rand.Range(near, far)];
                var fit = new List<IntVec3>();
                for (int n = 0; n < 6 && fit.Count < count; n++)
                {
                    IntVec3 cell = corner + new IntVec3(n % 3 * 2, 0, n / 3 * 3);
                    if (GraveCells(cell).Cells.All(Free)) fit.Add(cell);
                }
                if (fit.Count > best.Count) best = fit;
            }
            return best;
        }

        /// <summary>A new person of the fallen people, dead since that day; never a person the world already has.</summary>
        private static Corpse Body(Faction people, Dead who, long diedAbs, PlanetTile tile)
        {
            PawnKindDef kind = people.RandomPawnKind();
            if (kind?.RaceProps == null || !kind.RaceProps.Humanlike || !kind.RaceProps.IsFlesh) return null;
            float? age = who?.pawn?.ageTracker?.AgeBiologicalYearsFloat;
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, people, PawnGenerationContext.NonPlayer, tile, forceGenerateNewPawn: true,
                canGeneratePawnRelations: false, fixedBiologicalAge: age, fixedChronologicalAge: age, fixedGender: who?.pawn?.gender,
                forceNoIdeo: true, forbidAnyTitle: true, forceNoGear: true));
            if (who != null) pawn.Name = NameFrom(who.name);
            pawn.Kill(null);
            Corpse body = pawn.Corpse;
            if (body == null) return null;
            long since = Math.Max(0L, SimClock.TicksAbs - (who?.diedAbs ?? diedAbs));
            pawn.ageTracker.BirthAbsTicks -= since;
            body.Age = (int)Math.Min(since, 2000000000L); // the game counts in an int
            if (body.GetComp<CompRottable>() is { } rot) rot.RotProgress += body.Age;
            return body;
        }

        private static Name NameFrom(string name)
        {
            NameTriple parts = NameTriple.FromString(name);
            return parts.ToStringFull == name ? parts : new NameSingle(name);
        }

        /// <summary>A ruler who fell with this town, else a colonist's parent killed when it was razed: both die off the map, so no body lies elsewhere.
        /// A notable's death entry names the home town, not the place of death, so it alone proves nothing.</summary>
        internal static Dead NamedDead(LivingWorldComponent comp, PlanetTile tile, LegendRecord ruin)
        {
            if (comp?.chronicle == null || ruin == null || ruin.place.NullOrEmpty() || ruin.nameA.NullOrEmpty()) return null;
            List<ChronicleEntry> entries = comp.chronicle.entries;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                ChronicleEntry e = entries[i];
                if (e.def == LWChronicleDefOf.LW_RulerFell && e.tile == tile && e.factionA == ruin.factionA && e.placeName == ruin.place && FallenRuler(e, ruin) is string name)
                    return new Dead { name = name, diedAbs = e.ticksAbs };
            }
            ChronicleEntry razed = entries.FindLast(e => e.tile == tile && (e.def == LWChronicleDefOf.LW_SettlementRazed || e.def == LWChronicleDefOf.LW_TownSilent || e.def == LWChronicleDefOf.LW_PlayerDestroyedSettlement));
            if (razed == null) return null;
            foreach (Figure f in comp.figures)
                if (f.role == FigureRole.Kin && f.status == FigureStatus.Dead && f.factionId == ruin.factionA && f.homeName == ruin.place && !f.name.NullOrEmpty() && f.pawn?.Corpse == null
                    && entries.Exists(e => e.def == LWChronicleDefOf.LW_FigureDied && e.ticksAbs == razed.ticksAbs && e.figures?.Contains(f.id) == true))
                    return new Dead { name = f.name, diedAbs = razed.ticksAbs, pawn = f.pawn };
            return null;
        }

        /// <summary>The entry keeps the ruler's name only inside its sentence: read back with the def's own text; null when that does not fit (another language).</summary>
        private static string FallenRuler(ChronicleEntry e, LegendRecord ruin)
        {
            string pattern = Regex.Replace(Regex.Escape(e.def.text), @"\\\{(\w+)\}", hole => hole.Groups[1].Value switch
            {
                "NAME" => "(?<name>.+?)",
                "FACTION" => Regex.Escape(ruin.nameA),
                "SETTLEMENT" => Regex.Escape(ruin.place),
                _ => ".+",
            });
            Match match = Regex.Match(e.text ?? "", "^" + pattern + "$");
            string name = match.Success ? match.Groups["name"].Value.Trim() : "";
            return name.Length == 0 || name == "?" ? null : name;
        }

        // ---- The outlaws ----

        /// <summary>One ruin of four, always the same ones.</summary>
        internal static bool Inhabited(int ruinId) => (Gen.HashCombineInt(ruinId, 0x53515541) & int.MaxValue) % 4 == 0;

        private static bool OutlawsAllowed(int ruinId) => TestOutlaws ?? (Inhabited(ruinId) && Find.Storyteller.difficulty.allowBigThreats);

        private static bool Fighter(Pawn p) => p.IsFreeColonist && !p.Downed && p.ageTracker.Adult && !p.WorkTagIsDisabled(WorkTags.Violent);

        private static IEnumerable<Faction> Bands(Faction owner) => Find.FactionManager.AllFactionsListForReading.Where(f =>
            f != owner && !f.defeated && !f.temporary && Camps.QualifiesDef(f.def) && f.HostileTo(Faction.OfPlayer) && PoorKinds(f).Count > 0);

        // A reachable house can only be checked once the map exists.
        internal static bool MayDefend(DestroyedSettlement ruin, Caravan caravan) =>
            OutlawsAllowed(ruin.ID) && caravan.PawnsListForReading.Any(Fighter) && Bands(ruin.Faction).Any();

        /// <summary>Outlaws in one of the houses, before the caravan walks in: they defend it and never come out to hunt. Returns their faction, or null when nobody lives there.</summary>
        internal static Faction Settle(Map map, int ruinId, Caravan caravan, LegendRecord legend = null)
        {
            bool silent = legend?.Silent == true;
            if (silent ? !SilentDead.Allowed : !OutlawsAllowed(ruinId)) return null;
            var made = new List<Pawn>();
            try
            {
                if (silent) return SilentDead.InHouses(map, caravan, RuinMapGeneration.AgeYears(legend, SimClock.TicksAbs), made);
                TraverseParms way = TraverseParms.For(TraverseMode.PassDoors);
                List<IntVec3> cells = RuinMapGeneration.HouseCells?.Where(c => c.Standable(map) && map.reachability.CanReachMapEdge(c, way)).ToList();
                if (cells.NullOrEmpty()) return null;
                if (!Bands(map.ParentFaction).TryRandomElement(out Faction outlaws)) return null;
                // Under a roof if there is one, and out of gunshot from where the caravan comes in.
                IntVec3 home = cells.RandomElementByWeight(c => (c.Roofed(map) ? 10f : 1f) * (c.DistanceToEdge(map) >= 45 ? 10f : 1f));
                foreach (PawnKindDef kind in Draw(outlaws, caravan))
                {
                    Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, outlaws, PawnGenerationContext.NonPlayer, map.Tile, forceGenerateNewPawn: true,
                        canGeneratePawnRelations: false, mustBeCapableOfViolence: true, forceAddFreeWarmLayerIfNeeded: true));
                    made.Add(pawn);
                    GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(home, map, 4), map);
                }
                if (made.Count == 0) return null;
                LordMaker.MakeNewLord(outlaws, new LordJob_DefendPoint(home, wanderRadius: 6f, defendRadius: 14f), map, made);
                return outlaws;
            }
            catch (Exception e)
            {
                LWLog.Error("ruin defenders: " + e.GetBaseException().Message);
                foreach (Pawn pawn in made)
                    if (!pawn.Destroyed) pawn.Destroy(DestroyMode.Vanish);
                return null;
            }
        }

        private static List<PawnKindDef> PoorKinds(Faction f) => (f.def.pawnGroupMakers ?? new List<PawnGroupMaker>())
            .Where(g => g.kindDef == PawnGroupKindDefOf.Combat).SelectMany(g => g.options).Select(o => o.kind)
            .Where(k => k.RaceProps.Humanlike && k.isFighter && !k.factionLeader && k.combatPower > 0f && k.combatPower <= PoorPower).Distinct().ToList();

        /// <summary>By the caravan alone: a share of the raid points it would draw on the road, and fewer of them than fighters came. Two visitors meet one, the poorest.</summary>
        private static List<PawnKindDef> Draw(Faction outlaws, Caravan caravan)
        {
            var drawn = new List<PawnKindDef>();
            int fighters = caravan.PawnsListForReading.Count(Fighter);
            if (fighters == 0) return drawn;
            List<PawnKindDef> kinds = PoorKinds(outlaws);
            float left = ShareOfPoints * StorytellerUtility.DefaultThreatPointsNow(caravan);
            PawnKindDef next = kinds.MinBy(k => k.combatPower);
            do
            {
                drawn.Add(next);
                left -= next.combatPower;
            }
            while (drawn.Count < fighters - 1 && kinds.Where(k => k.combatPower <= left).TryRandomElement(out next));
            return drawn;
        }
    }
}
