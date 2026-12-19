using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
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

        /// <summary>
        /// The robbery memory of a followed town (v0.4 4.4 D): one world day and the robberies of that day, ascending by day,
        /// at most seven pairs (today and the six previous days). Written only by <see cref="Follows.NoteRobbery"/>; unfollowing
        /// deletes the key and with it the memory.
        /// </summary>
        internal List<int> robberyDays = new List<int>(), robberyCounts = new List<int>();

        /// <summary>Moves with every change of the robbery memory (the Region page rebuilds its cached line when it moves). Not saved.</summary>
        [Unsaved]
        internal int robberyVersion;

        public void ExposeData()
        {
            byte k = (byte)kind;
            Scribe_Values.Look(ref k, "kind");
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref label, "label");
            Scribe_Collections.Look(ref robberyDays, "lw_robberyDays", LookMode.Value);
            Scribe_Collections.Look(ref robberyCounts, "lw_robberyCounts", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                kind = (FollowKind)k;
                robberyDays ??= new List<int>();
                robberyCounts ??= new List<int>();
                if (robberyDays.Count != robberyCounts.Count)
                {
                    robberyDays.Clear(); // a pair list that lost its counts: discard both rather than show a wrong total
                    robberyCounts.Clear();
                }
                // v0.4 14: the loaded clock is not final while the vars load, so the pairs are judged against it once more in
                // PostLoadInit (which Scribe runs for every deep-loaded exposable) and before the cap. A save that carries a
                // pair ahead of the clock or long past the window would otherwise crowd real history out of the seven kept.
                NormalizeRobberies(int.MinValue);
            }
            else if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                NormalizeRobberies(SimClock.TicksAbs / GenDate.TicksPerDay);
            }
        }

        /// <summary>
        /// Drops invalid pairs, merges repeated days by summing (saturated), sorts ascending and keeps the newest seven pairs.
        /// <paramref name="today"/> (int.MinValue: no clock to judge against) also drops the pairs outside today and the six
        /// days before it, the window a read shows (v0.4 14). Without a clock (the vars-loading pass) the cap is skipped too:
        /// pairs ahead of the clock carry the largest days and would survive the cap and evict legitimate ones before the
        /// PostLoadInit pass can filter them against the loaded clock.
        /// </summary>
        private void NormalizeRobberies(int today)
        {
            var days = new List<int>();
            var counts = new List<int>();
            for (int i = 0; i < robberyDays.Count; i++)
            {
                int day = robberyDays[i], count = robberyCounts[i];
                if (day < 0 || count <= 0) continue;
                if (today != int.MinValue && (day > today || day < today - 6)) continue;
                int at = days.Count - 1;
                while (at >= 0 && days[at] > day) at--;
                if (at >= 0 && days[at] == day)
                {
                    long sum = (long)counts[at] + count;
                    counts[at] = sum > int.MaxValue ? int.MaxValue : (int)sum;
                }
                else
                {
                    days.Insert(at + 1, day);
                    counts.Insert(at + 1, count);
                }
            }
            while (days.Count > 7 && today != int.MinValue)
            {
                days.RemoveAt(0);
                counts.RemoveAt(0);
            }
            robberyDays = days;
            robberyCounts = counts;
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

        /// <summary>
        /// A robbery near the colony took a traveller from <paramref name="victim"/>'s town (v0.4 4.4 D): merged into that town's
        /// robbery memory by world day (counts saturate), today and the six previous days kept, the oldest pair evicted on write.
        /// Only the exact live origin, still owned by the victim's faction and followed as a town then reaches here; escapes,
        /// turned settlers and distant losses never do.
        /// </summary>
        internal static void NoteRobbery(WorldParty victim, int ticksAbs)
        {
            Settlement origin = victim?.OwnedOrigin;
            if (origin == null) return;
            FollowKey key = Lookup(FollowKind.Town, origin.ID);
            if (key == null) return;
            key.robberyDays ??= new List<int>();
            key.robberyCounts ??= new List<int>();
            int day = ticksAbs / GenDate.TicksPerDay;
            // v0.4 14: a write prunes what a read would hide (expired pairs, and any pair ahead of the clock) first, so a sparse
            // stale bucket cannot sit in the memory and evict real history on the next write.
            for (int i = key.robberyDays.Count - 1; i >= 0; i--)
                if (key.robberyDays[i] < day - 6 || key.robberyDays[i] > day)
                {
                    key.robberyDays.RemoveAt(i);
                    key.robberyCounts.RemoveAt(i);
                }
            int at = -1;
            for (int i = 0; i < key.robberyDays.Count; i++)
                if (key.robberyDays[i] == day) { at = i; break; }
            if (at >= 0)
            {
                long sum = (long)key.robberyCounts[at] + 1;
                key.robberyCounts[at] = sum > int.MaxValue ? int.MaxValue : (int)sum;
            }
            else
            {
                int insert = key.robberyDays.Count;
                while (insert > 0 && key.robberyDays[insert - 1] > day) insert--;
                key.robberyDays.Insert(insert, day);
                key.robberyCounts.Insert(insert, 1);
                while (key.robberyDays.Count > 7)
                {
                    key.robberyDays.RemoveAt(0);
                    key.robberyCounts.RemoveAt(0);
                }
            }
            key.robberyVersion++;
        }

        /// <summary>
        /// The robbery line of a followed town at <paramref name="ticksAbs"/> (null: nothing within today and the six previous
        /// days): the count over the visible days and the latest visible day's date. No coordinates, camp, victim id or route.
        /// </summary>
        internal static string RobberyLine(FollowKey key, int ticksAbs)
        {
            if (!LivingWorldMod.Settings.showRobberyReports) return null; // v0.4 X: display gate; the memory keeps being recorded either way
            if (key?.robberyDays == null || key.robberyCounts == null) return null;
            int today = ticksAbs / GenDate.TicksPerDay;
            long total = 0;
            int latest = -1;
            for (int i = 0; i < key.robberyDays.Count; i++)
            {
                int day = key.robberyDays[i];
                if (day < today - 6 || day > today) continue; // expired pairs stay saved but are hidden on read
                total += key.robberyCounts[i];
                if (day > latest) latest = day;
            }
            if (total <= 0) return null;
            int mid = (int)((long)latest * GenDate.TicksPerDay + GenDate.TicksPerDay / 2);
            int shown = total > int.MaxValue ? int.MaxValue : (int)total;
            string def = total == 1 ? "LW_Followup_RobberyOne" : "LW_Followup_RobberyMany";
            return def.Translate(key.label.Named("TOWN"), shown.Named("COUNT"), GenDate.DateFullStringAt(mid, Vector2.zero).Named("DATE")).Resolve();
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
