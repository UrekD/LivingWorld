using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>What a followed key points at: a faction (its load id), a town (its world object id) or a figure (its figure id).</summary>
    public enum FollowKind : byte { Faction, Town, Figure }

    /// <summary>A faction, town or person the player follows. The label is kept from when it was followed: the Region page shows a target that is gone.</summary>
    public class FollowKey : IExposable
    {
        public FollowKind kind;
        public int id;
        public string label;

        public void ExposeData()
        {
            byte k = (byte)kind;
            Scribe_Values.Look(ref k, "kind");
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref label, "label");
            if (Scribe.mode == LoadSaveMode.LoadingVars) kind = (FollowKind)k;
        }
    }

    /// <summary>
    /// The player's follow list (saved on the component): news that matches it gets a letter of its own (ChronicleLog.FollowTick) and a row
    /// on the Region page. Matching is by ids alone, so a followed town's razing or a followed person's death is delivered too.
    /// </summary>
    public static class Follows
    {
        /// <summary>Counts every change of the list (the Region page rebuilds when it moves).</summary>
        public static int Revision;

        private static List<FollowKey> List => LivingWorldComponent.Instance.followed;

        public static bool Is(FollowKind k, int id) => Lookup(k, id) != null;

        private static FollowKey Lookup(FollowKind k, int id)
        {
            foreach (FollowKey f in List)
                if (f.kind == k && f.id == id) return f;
            return null;
        }

        /// <summary>Follows it, or stops following it. False: refused (the list is full).</summary>
        public static bool Toggle(FollowKind k, int id, string label)
        {
            FollowKey existing = Lookup(k, id);
            if (existing != null) List.Remove(existing);
            else
            {
                if (List.Count >= Tuning.T.followMax)
                {
                    Messages.Message("LW_FollowMax".Translate(Tuning.T.followMax), MessageTypeDefOf.RejectInput, historical: false);
                    return false;
                }
                List.Add(new FollowKey { kind = k, id = id, label = label });
            }
            Revision++;
            return true;
        }

        /// <summary>Does this entry concern something followed (its factions, its town, a person it mentions)? <paramref name="key"/> is the most specific key that does (a person, then a town, then a faction).</summary>
        public static bool Matches(ChronicleEntry e, out FollowKey key)
        {
            // The most specific key names the letter: a person before a town before a faction (a followed town razed by a followed faction is the town's news).
            key = null;
            foreach (FollowKey f in List)
                if (Matches(e, f) && (key == null || Specificity(f.kind) > Specificity(key.kind))) key = f;
            return key != null;
        }

        private static int Specificity(FollowKind k) => k == FollowKind.Figure ? 2 : k == FollowKind.Town ? 1 : 0;

        /// <summary>The entry is about this key's target (ids only: no check that the target still exists).</summary>
        public static bool Matches(ChronicleEntry e, FollowKey f)
        {
            switch (f.kind)
            {
                case FollowKind.Faction: return e.factionA == f.id || e.factionB == f.id;
                case FollowKind.Town: return e.worldObjectId == f.id;
                default: return e.figures != null && e.figures.Contains(f.id);
            }
        }

        /// <summary>The target is still in the world (a faction not defeated, a town standing, a person alive).</summary>
        public static bool Exists(FollowKey f)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            switch (f.kind)
            {
                case FollowKind.Faction: return comp.FactionById(f.id) is Faction fac && !fac.defeated;
                case FollowKind.Town: return LivingWorldComponent.WorldObjectById(f.id) is Settlement;
                default: return Figures.ById(f.id) is Figure fig && fig.pawn != null && !fig.pawn.Dead && !fig.pawn.Discarded;
            }
        }

        /// <summary>Where a click on the key goes when no news does: the town; a person's pawn if on a map, else their home; a faction's town nearest the colony.</summary>
        public static GlobalTargetInfo FallbackTarget(FollowKey f)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            switch (f.kind)
            {
                case FollowKind.Town:
                    return LivingWorldComponent.WorldObjectById(f.id) is Settlement s ? s : GlobalTargetInfo.Invalid;
                case FollowKind.Figure:
                    Figure fig = Figures.ById(f.id);
                    if (fig?.pawn != null && fig.pawn.Spawned) return fig.pawn;
                    return fig != null && LivingWorldComponent.WorldObjectById(fig.homeId) is Settlement home ? home : GlobalTargetInfo.Invalid;
                default:
                    Faction fac = comp.FactionById(f.id);
                    if (fac == null) return GlobalTargetInfo.Invalid;
                    PlanetTile from = Neighbourhood.Home?.Tile ?? PlanetTile.Invalid;
                    Settlement nearest = null;
                    float best = float.MaxValue;
                    foreach (Settlement t in Find.WorldObjects.Settlements)
                    {
                        if (t.Faction != fac) continue;
                        float d = from.Valid && t.Tile.Layer == from.Layer ? Find.WorldGrid.ApproxDistanceInTiles(from, t.Tile) : float.MaxValue - 1f;
                        if (nearest == null || d < best)
                        {
                            nearest = t;
                            best = d;
                        }
                    }
                    return nearest != null ? nearest : GlobalTargetInfo.Invalid;
            }
        }
    }
}
