using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld;

// The caravan may have explored the ruin and left before the dead reach the colony.
// Keep the original destination and name even if the ruin has since gone.
internal sealed class SilentSwarm : IExposable
{
    internal int ruinId, mapId, due;
    internal string town;

    public void ExposeData()
    {
        Scribe_Values.Look(ref ruinId, "ruin");
        Scribe_Values.Look(ref mapId, "map");
        Scribe_Values.Look(ref due, "due");
        Scribe_Values.Look(ref town, "town");
    }

    internal static Map Target(PlanetTile tile, bool meals)
    {
        Map nearest = null;
        int limit = meals ? 15 : 8;
        foreach (Map map in Find.Maps)
        {
            if (!Neighbourhood.OnSurface(map) || map.Tile.Layer != tile.Layer) continue;
            int distance = Find.WorldGrid.TraversalDistanceBetween(tile, map.Tile, maxDist: limit);
            if (distance > limit) continue;
            nearest = map;
            if (distance == 0) break;
            limit = distance - 1;
        }
        return nearest;
    }

    internal static bool Schedule(DestroyedSettlement ruin, string name, bool meals)
    {
        if (ruin == null || !SilentDead.Allowed || Target(ruin.Tile, meals) is not Map map) return false;
        var pending = LivingWorldComponent.Instance.silentSwarms;
        if (pending.Exists(s => s.ruinId == ruin.ID)) return false;
        pending.Add(new SilentSwarm
        {
            ruinId = ruin.ID, town = name, mapId = map.uniqueID,
            due = SimClock.Now + Rand.RangeInclusive(3, 8) * GenDate.TicksPerDay
        });
        pending.Sort((a, b) => a.due.CompareTo(b.due));
        return true;
    }

    internal static void Tick(LivingWorldComponent world, int now)
    {
        var pending = world.silentSwarms;
        if (!SilentDead.Allowed) { pending.Clear(); return; }
        while (pending.Count > 0 && pending[0].due <= now)
        {
            var swarm = pending[0];
            pending.RemoveAt(0); // One chance, even if the colony moved or the storyteller says no.
            foreach (Map map in Find.Maps)
                if (map.uniqueID == swarm.mapId && Neighbourhood.OnSurface(map))
                {
                    var def = IncidentDefOf.ShamblerSwarm;
                    var parms = StorytellerUtility.DefaultParmsNow(def.category, map);
                    if (DefDatabase<EntityCodexEntryDef>.GetNamedSilentFail("Shambler")?.Discovered == true)
                        parms.customLetterText = "{BASETEXT}\n\n" + "LW_Silent_Swarm".Translate(swarm.town.Named("TOWN")).Resolve();
                    Find.Storyteller.TryFire(new FiringIncident(def, null, parms));
                    break;
                }
        }
    }
}
