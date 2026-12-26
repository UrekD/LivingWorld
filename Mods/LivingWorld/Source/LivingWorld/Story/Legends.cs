using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>A colonist's notable deed (shown on the Legends page).</summary>
    public class Deed : IExposable
    {
        public Pawn pawn;
        public string name;
        public string text;
        public int ticksAbs;
        /// <summary>A shared deed's participants and their names then, index by index; a pawn gone from the game is null.</summary>
        public List<Pawn> people;
        public List<string> names;

        public void ExposeData()
        {
            // A pawn gone from the game entirely: the deed is kept under the saved name.
            if (Scribe.mode == LoadSaveMode.Saving && pawn != null && pawn.Discarded) pawn = null;
            if (Scribe.mode == LoadSaveMode.Saving && people != null)
                for (int i = 0; i < people.Count; i++)
                    if (people[i]?.Discarded == true) people[i] = null;
            Scribe_References.Look(ref pawn, "pawn", saveDestroyedThings: true);
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref text, "text");
            Scribe_Values.Look(ref ticksAbs, "ticks");
            Scribe_Collections.Look(ref people, "people", saveDestroyedThings: true, LookMode.Reference);
            Scribe_Collections.Look(ref names, "names", LookMode.Value);
        }
    }

    /// <summary>The colony's legend: deeds of its people (a warlord slain, a fight abroad, a captive freed) and its
    /// renown, counted from the chronicle's entries about the colony.</summary>
    public static class Legends
    {
        public const int MaxDeeds = 200;

        /// <summary>The saved name marking a deed as the colony's own (several participants), not one pawn's.</summary>
        internal const string ColonyDeedName = "LW_ColonyDeed";

        public static void Add(Pawn colonist, string text)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || colonist == null || SimClock.InHistory) return;
            comp.deeds.Add(new Deed { pawn = colonist, name = colonist.Name?.ToStringShort ?? colonist.LabelShort, text = text, ticksAbs = SimClock.TicksAbs });
            if (comp.deeds.Count > MaxDeeds) comp.deeds.RemoveAt(0);
        }

        /// <summary>One deed for a shared event: the colony's own entry, every participant named in the text.</summary>
        public static void AddEvent(IEnumerable<Pawn> participants, string text)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || participants == null || SimClock.InHistory) return;
            var people = new List<Pawn>();
            foreach (Pawn p in participants)
                if (p != null) people.Add(p);
            if (people.Count == 0) return;
            if (people.Count == 1)
            {
                Add(people[0], text);
                return;
            }
            var names = new List<string>(people.Count);
            foreach (Pawn p in people) names.Add(p.Name?.ToStringShort ?? p.LabelShort);
            comp.deeds.Add(new Deed { pawn = null, name = ColonyDeedName, text = text + " (" + string.Join(", ", names) + ")", ticksAbs = SimClock.TicksAbs, people = people, names = names });
            if (comp.deeds.Count > MaxDeeds) comp.deeds.RemoveAt(0);
        }

        /// <summary>Renown: the colony's chronicle entries, weighted by importance.</summary>
        public static int Renown(LivingWorldComponent comp)
        {
            int score = 0;
            foreach (ChronicleEntry e in comp.chronicle.entries)
                if (e.involvesPlayer) score += e.def.importance == ChronicleImportance.Major ? 3 : e.def.importance == ChronicleImportance.Notable ? 2 : 1;
            return score;
        }

        /// <summary>How much more often friendly neighbours come: +10 % per renown tier (×1.4 for a legendary colony).</summary>
        public static float RenownFactor(LivingWorldComponent comp) => RenownFactor(Renown(comp));

        public static float RenownFactor(int renown) => 1f + 0.1f * Tier(renown);

        /// <summary>0 unknown, 1 known to neighbours, 2 known in the region, 3 renowned, 4 legendary.</summary>
        public static int Tier(int renown) => renown < 10 ? 0 : renown < 30 ? 1 : renown < 70 ? 2 : renown < 150 ? 3 : 4;

        /// <summary>The deeds of one colonist (or, for one gone from the game, of that name), newest first.</summary>
        public static List<Deed> Of(LivingWorldComponent comp, Pawn p, string name = null)
        {
            var list = new List<Deed>();
            for (int i = comp.deeds.Count - 1; i >= 0; i--)
            {
                Deed d = comp.deeds[i];
                if (p != null)
                {
                    if (d.pawn == p || d.people?.Contains(p) == true) list.Add(d);
                }
                else if (d.pawn == null && (d.name == name || d.names?.Contains(name) == true)) list.Add(d);
            }
            return list;
        }
    }
}
