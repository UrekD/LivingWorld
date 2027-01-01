using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public partial class Page_Region
    {
        // The state of the world block, kept until what it counts moves: the chronicle revision, the day, or the throttle.
        private ChronicleLog stateLog;
        internal int stateRevision = -1;
        private int stateDay = -1;
        private float stateAt;
        internal readonly List<string> stateLines = new List<string>();

        /// <summary>What the world is doing now, read from the records the component keeps: the towns that go hungry, the
        /// wars fought and the longest of them by its earned name, and the peoples in a dark age. Rebuilt only when the
        /// chronicle revision or the day moved, or once the page's throttle passed. No RNG and nothing written.</summary>
        internal void RefreshWorldState(ChronicleLog log, float realNow)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || log == null)
            {
                stateLines.Clear();
                return;
            }
            int revision = log.Revision;
            int day = SimClock.TicksAbs / GenDate.TicksPerDay;
            if (stateLog == log && stateRevision == revision && stateDay == day && realNow - stateAt < RebuildSeconds) return;
            stateLog = log;
            stateRevision = revision;
            stateDay = day;
            stateAt = realNow;
            stateLines.Clear();
            stateLines.Add(WarLine(comp));
            string age = AgeLine(comp);
            if (age != null) stateLines.Add(age);
        }

        /// <summary>Hungry towns and the wars fought, the longest by its earned name; on a quiet world one line that says so.</summary>
        internal static string WarLine(LivingWorldComponent comp)
        {
            int hungry = 0;
            foreach (CompSettlementLife s in comp.activeSettlements)
                if (s.Active && s.famineDays > 0) hungry++;
            var active = new List<War>();
            foreach (War w in comp.wars)
                if (w?.Active == true) active.Add(w);
            if (hungry == 0 && active.Count == 0) return "LW_Region_State_Quiet".Translate().Resolve();
            var parts = new List<string>
            {
                hungry == 0 ? "LW_Region_State_HungryNone".Translate().Resolve() : CountLabel.Of("LW_Region_State_Hungry", hungry),
                active.Count == 0 ? "LW_Region_State_WarNone".Translate().Resolve() : CountLabel.Of("LW_Wars_Active", active.Count),
            };
            if (active.Count > 0)
            {
                War longest = active[0];
                foreach (War w in active)
                    if ((long)SimClock.Now - w.startTicks > (long)SimClock.Now - longest.startTicks) longest = w;
                // A war without an earned title is named by nothing: the line keeps its count alone.
                if (WarTitles.Shown(comp).TryGetValue(longest, out string title) && !title.NullOrEmpty())
                    parts.Add("LW_Region_State_Longest".Translate(title).Resolve());
            }
            return string.Join(" · ", parts) + ".";
        }

        /// <summary>The peoples in a dark age, from their saved stamps (null: none), by name.</summary>
        internal static string AgeLine(LivingWorldComponent comp)
        {
            var names = new List<string>();
            foreach (FactionState fs in comp.livingStates)
                if (fs?.faction != null && KnowHow.InDarkAge(fs)) names.Add(fs.faction.Name);
            if (names.Count == 0) return null;
            string joined = names.Count == 1 ? names[0] : string.Join(", ", names);
            return (names.Count == 1 ? "LW_Region_State_DarkAge" : "LW_Region_State_DarkAges").Translate(joined).Resolve();
        }

        /// <summary>The drawn height of the block: each line wrapped at the page's width.</summary>
        private float WorldStateHeight(float width)
        {
            if (stateLines.Count == 0) return 0f;
            bool wrap = Text.WordWrap;
            Text.WordWrap = true;
            float height = 0f;
            try
            {
                foreach (string line in stateLines) height += Text.CalcHeight(line, width) + 4f;
            }
            finally
            {
                Text.WordWrap = wrap;
            }
            return height;
        }

        private void DrawWorldState(ref float y, float width)
        {
            if (stateLines.Count == 0) return;
            bool wrap = Text.WordWrap;
            Text.WordWrap = true;
            try
            {
                foreach (string line in stateLines)
                {
                    Widgets.Label(new Rect(8f, y, width - 8f, Text.CalcHeight(line, width)), line);
                    y += Text.CalcHeight(line, width) + 4f;
                }
            }
            finally
            {
                Text.WordWrap = wrap;
            }
        }
    }
}