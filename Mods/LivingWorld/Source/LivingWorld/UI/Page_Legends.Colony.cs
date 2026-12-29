using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The colony view of the Legends page: its renown's people and their deeds, and the places of recent deeds.</summary>
    public partial class Page_Legends
    {
        private Vector2 scroll;
        // Rows (a pawn, or the name of one gone from the game) and their deeds, rebuilt when deeds or colonists change.
        private readonly List<(Pawn pawn, string name, List<Deed> deeds)> rows = new List<(Pawn, string, List<Deed>)>();
        private int cachedDeeds = -1, cachedRoster = -1;
        private Deed cachedLast;

        private void DrawColony(LivingWorldComponent comp, Rect outer)
        {
            List<Pawn> colonists = new List<Pawn>();
            foreach (Map m in Find.Maps)
                if (m.IsPlayerHome) colonists.AddRange(m.mapPawns.FreeColonists);
            Deed last = comp.deeds.Count > 0 ? comp.deeds[comp.deeds.Count - 1] : null;
            if (cachedDeeds != comp.deeds.Count || cachedLast != last || cachedRoster != RosterKey(colonists)) Rebuild(comp, colonists);
            ChronicleLog log = comp.chronicle;
            var places = DeedPlaces.Latest().ToArray();
            if (rows.Count == 0 && places.Length == 0)
            {
                Widgets.Label(outer, "LW_LegendsColony_EmptyHint".Translate());
                return;
            }
            // A fresh colony has rows (its people) but no deeds yet: the same hint says how legends start.
            bool noDeedsYet = comp.deeds.Count == 0 && places.Length == 0;
            const float headingHeight = 28f, gap = 4f, buttonWidth = 120f, buttonHeight = 30f, padding = 6f;
            float width = outer.width - 16f, textWidth = width - buttonWidth - 3f * padding;
            bool oldWrap = Text.WordWrap;
            Text.WordWrap = true;
            var placeRows = places.Select(place =>
            {
                var (entry, town) = place;
                string text = "LW_PlacesEvent".Translate(entry.DateString, entry.text).Resolve();
                return (entry, town, text, height: Mathf.Max(buttonHeight, Text.CalcHeight(text, textWidth)) + 2f * padding);
            }).ToArray();
            float height = rows.Sum(row => PersonalHeight(row.deeds) + gap);
            if (places.Length > 0) height += headingHeight + placeRows.Sum(row => row.height + gap);
            if (noDeedsYet) height += 24f + gap;
            var view = new Rect(0f, 0f, width, height);
            scroll.y = Mathf.Clamp(scroll.y, 0f, Mathf.Max(0f, height - outer.height));
            Widgets.BeginScrollView(outer, ref scroll, view);
            float y = 0f;
            System.Func<bool> showTown = null;
            if (noDeedsYet)
            {
                Widgets.Label(new Rect(0f, y, width, 24f), "LW_LegendsColony_EmptyHint".Translate());
                y += 24f + gap;
            }
            if (places.Length > 0)
            {
                Widgets.Label(new Rect(0f, y, width, headingHeight), "LW_DeedPlacesHeading".Translate());
                y += headingHeight;
                string caption = "LW_DeedPlacesShowTown".Translate();
                foreach (var (entry, town, text, rowHeight) in placeRows)
                {
                    var row = new Rect(0f, y, width, rowHeight);
                    Widgets.DrawMenuSection(row);
                    Rect inner = row.ContractedBy(padding);
                    Widgets.Label(new Rect(inner.x, inner.y, textWidth, inner.height), text);
                    var button = new Rect(inner.xMax - buttonWidth, inner.y + (inner.height - buttonHeight) / 2f, buttonWidth, buttonHeight);
                    bool clicked = Widgets.ButtonText(button, caption, doMouseoverSound: false);
                    string tip = "LW_DeedPlacesShowTownTip".Translate(town.LabelCap).Resolve();
                    TooltipHandler.TipRegion(button, tip);
                    bool observe = Testing.UiTour.ExpectsDeedPlaceRepaint && y >= scroll.y && row.yMax <= scroll.y + outer.height;
                    if (clicked || observe)
                    {
                        bool ShowTown() => TryShowDeedTown(comp, log, entry);
                        if (clicked) showTown = ShowTown;
                        if (observe) Testing.UiTour.DeedPlaceRepaint(text, caption, tip, ShowTown);
                    }
                    y += rowHeight + gap;
                }
            }
            Text.WordWrap = oldWrap;
            Vector2 longLat = Neighbourhood.Home is Map home ? Find.WorldGrid.LongLatOf(home.Tile) : Vector2.zero;
            float bottom = scroll.y + outer.height;
            foreach ((Pawn p, string name, List<Deed> deeds) in rows)
            {
                if (y >= bottom) break;
                float h = PersonalHeight(deeds);
                var row = new Rect(0f, y, view.width, h);
                y += h + gap;
                if (row.yMax <= scroll.y) continue;
                Widgets.DrawMenuSection(row);
                Rect inner = row.ContractedBy(6f);
                if (p != null && !p.Discarded) Widgets.ThingIcon(new Rect(inner.x, inner.y, 28f, 28f), p);
                bool colonyRow = p == null && name == Legends.ColonyDeedName;
                string label = p != null ? p.LabelShort : colonyRow ? Faction.OfPlayer.NameColored.Resolve() : name;
                Widgets.Label(new Rect(inner.x + 34f, inner.y, inner.width - 34f, 24f), !colonyRow && (p == null || p.Dead) ? "LW_Legends_Dead".Translate(label).Resolve() : label);
                Text.Font = GameFont.Tiny;
                float ly = inner.y + 26f;
                if (deeds.Count == 0) Widgets.Label(new Rect(inner.x + 34f, ly, inner.width - 34f, DeedHeight), "LW_Legends_NoDeeds".Translate());
                var (first, end) = VisibleDeeds(ly, deeds.Count, scroll.y, bottom);
                for (int i = first; i < end; i++)
                {
                    Deed d = deeds[i];
                    var line = new Rect(inner.x + 34f, ly + i * DeedHeight, inner.width - 34f, DeedHeight);
                    Widgets.Label(line, $"{GenDate.DateFullStringAt(d.ticksAbs, longLat)}: {d.text}");
                }
                Text.Font = GameFont.Small;
            }
            Widgets.EndScrollView();
            showTown?.Invoke();
        }

        private const float DeedHeight = 18f;
        private static float PersonalHeight(List<Deed> deeds) => 34f + Mathf.Max(1, deeds.Count) * DeedHeight;

        // Include partial lines at both edges. The end index is exclusive.
        internal static (int first, int end) VisibleDeeds(float y, int count, float top, float bottom) =>
            (Mathf.Clamp(Mathf.FloorToInt((top - y) / DeedHeight), 0, count),
             Mathf.Clamp(Mathf.CeilToInt((bottom - y) / DeedHeight), 0, count));

        /// <summary>Who the colonists are (not just how many): a departure and an arrival the same day change it.</summary>
        private static int RosterKey(List<Pawn> colonists)
        {
            int key = colonists.Count;
            foreach (Pawn c in colonists) key = key * 31 + c.thingIDNumber;
            return key;
        }

        /// <summary>Everyone with a deed (the dead too), the living without deeds after them.</summary>
        private void Rebuild(LivingWorldComponent comp, List<Pawn> colonists)
        {
            cachedDeeds = comp.deeds.Count;
            cachedLast = comp.deeds.Count > 0 ? comp.deeds[comp.deeds.Count - 1] : null;
            cachedRoster = RosterKey(colonists);
            rows.Clear();
            rows.AddRange(BuildRows(comp, colonists));
        }

        /// <summary>The rows, plus a name-only row for each participant of a shared deed gone from the game.</summary>
        internal static List<(Pawn pawn, string name, List<Deed> deeds)> BuildRows(LivingWorldComponent comp, List<Pawn> colonists)
        {
            var rows = new List<(Pawn, string, List<Deed>)>();
            var seenPawns = new HashSet<Pawn>();
            var seenNames = new HashSet<string>();
            for (int i = comp.deeds.Count - 1; i >= 0; i--)
            {
                Deed d = comp.deeds[i];
                if (d.pawn != null)
                {
                    if (seenPawns.Add(d.pawn)) rows.Add((d.pawn, d.name ?? "?", Legends.Of(comp, d.pawn, d.name)));
                }
                else if (d.name == Legends.ColonyDeedName)
                {
                    if (seenNames.Add(Legends.ColonyDeedName)) rows.Add((null, Legends.ColonyDeedName, Legends.Of(comp, null, Legends.ColonyDeedName)));
                    for (int k = 0; k < (d.names?.Count ?? 0); k++)
                    {
                        Pawn q = d.people != null && k < d.people.Count ? d.people[k] : null;
                        if (q != null)
                        {
                            if (seenPawns.Add(q)) rows.Add((q, d.names[k], Legends.Of(comp, q)));
                        }
                        else if (seenNames.Add(d.names[k])) rows.Add((null, d.names[k], Legends.Of(comp, null, d.names[k])));
                    }
                }
                else if (seenNames.Add(d.name ?? "?")) rows.Add((null, d.name ?? "?", Legends.Of(comp, null, d.name)));
            }
            foreach (Pawn c in colonists)
                if (seenPawns.Add(c)) rows.Add((c, c.LabelShort, Legends.Of(comp, c)));
            return rows;
        }
    }
}
