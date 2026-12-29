using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Who stands how with whom: goodwill matrix of the living factions (and you).</summary>
    public class Page_Relations : ChroniclePage
    {
        public override string Label => "LW_Tab_Relations".Translate();

        // Cell tooltip text: rebuilt only when the cell's relation, goodwill or the two names move, the glossary line per
        // language, and the whole cache when the roster changes — bounded to one generation of the grid.
        private static LoadedLanguage tipLanguage;
        private static string scaleTip;
        private readonly Dictionary<(Faction a, Faction b), (string from, string to, FactionRelationKind kind, int gw, string tip)> tips = new();
        private List<Faction> roster;

        /// <summary>The player and every faction of the world that holds a settlement.</summary>
        internal static List<Faction> Roster(LivingWorldComponent comp)
        {
            var factions = new List<Faction> { Faction.OfPlayer };
            var owners = new HashSet<Faction>();
            // Every settlement, those in orbit too: the orbital traders have no town on the surface and still fight wars.
            foreach (Settlement town in Find.WorldObjects.Settlements) owners.Add(town?.Faction);
            foreach (FactionState fs in comp.factionStates)
                if (FactionNews.IsLive(comp, fs?.faction) && owners.Contains(fs.faction)) factions.Add(fs.faction);
            return factions;
        }

        public override void Draw(Rect rect)
        {
            List<Faction> factions = Roster(LivingWorldComponent.Instance);
            int n = factions.Count;
            if (!ReferenceEquals(tipLanguage, LanguageDatabase.activeLanguage))
            {
                tipLanguage = LanguageDatabase.activeLanguage;
                scaleTip = "LW_Glossary_Tip_RelationsScale".Translate().Resolve();
                tips.Clear();
            }
            else if (roster == null || roster.Count != n)
                tips.Clear();
            else
                for (int i = 0; i < n; i++)
                    if (roster[i] != factions[i]) { tips.Clear(); break; }
            roster = factions;
            float nameW = 170f;
            float cell = Mathf.Min(64f, (rect.width - nameW) / Mathf.Max(1, n));
            float rowH = Mathf.Min(cell * 0.6f, (rect.height - 34f) / Mathf.Max(1, n)); // the page does not scroll: many peoples on a low screen get lower rows
            Text.Font = GameFont.Tiny;
            // Column headers: faction icons with names on hover.
            for (int j = 0; j < n; j++)
            {
                var h = new Rect(rect.x + nameW + j * cell + (cell - 28f) / 2f, rect.y, 28f, 28f);
                Icon(factions[j], h);
                TooltipHandler.TipRegion(h, factions[j].Name);
            }
            for (int i = 0; i < n; i++)
            {
                float y = rect.y + 34f + i * (rowH);
                Faction a = factions[i];
                GUI.color = a.Color;
                Widgets.Label(new Rect(rect.x, y, nameW - 4f, rowH), a.Name.Truncate(nameW - 6f));
                GUI.color = Color.white;
                for (int j = 0; j < n; j++)
                {
                    Faction b = factions[j];
                    var c = new Rect(rect.x + nameW + j * cell + 1f, y + 1f, cell - 2f, rowH - 2f);
                    if (a == b)
                    {
                        Widgets.DrawBoxSolid(c, new Color(0.1f, 0.1f, 0.1f));
                        continue;
                    }
                    FactionRelation rel = a.RelationWith(b, allowNull: true);
                    if (rel == null) continue;
                    int gw = a.GoodwillWith(b);
                    Color col = rel.kind switch
                    {
                        FactionRelationKind.Hostile => new Color(0.55f, 0.15f, 0.15f),
                        FactionRelationKind.Ally => new Color(0.15f, 0.45f, 0.2f),
                        _ => new Color(0.3f, 0.3f, 0.3f),
                    };
                    Widgets.DrawBoxSolid(c, col);
                    Text.Anchor = TextAnchor.MiddleCenter;
                    Widgets.Label(c, gw.ToStringWithSign());
                    Text.Anchor = TextAnchor.UpperLeft;
                    // The player's own row stays inert: it has no card of its own to open.
                    bool opens = a != Faction.OfPlayer;
                    if (opens && Mouse.IsOver(c)) Widgets.DrawHighlight(c);
                    var tipKey = (a, b);
                    if (!tips.TryGetValue(tipKey, out var tip) || tip.kind != rel.kind || tip.gw != gw
                        || tip.from != a.Name || tip.to != b.Name)
                    {
                        string baseTip = "LW_Tab_Relations_Tip".Translate(
                            a.Name.Named("FROM"), b.Name.Named("TO"), rel.kind.GetLabelCap().Named("RELATION"),
                            gw.ToStringWithSign().Named("GOODWILL"), scaleTip.Named("SCALE")).Resolve();
                        tip = (a.Name, b.Name, rel.kind, gw, opens
                            ? baseTip + "\n" + "LW_Tab_Relations_ClickTip".Translate(a.Name.Named("FACTION")).Resolve()
                            : baseTip);
                        tips[tipKey] = tip;
                    }
                    TooltipHandler.TipRegion(c, tip.tip);
                    if (opens && Widgets.ButtonInvisible(c, doMouseoverSound: false)) Dialog_FactionProfile.Open(a);
                }
            }
            Text.Font = GameFont.Small;
        }

        private static void Icon(Faction f, Rect r)
        {
            Texture2D tex = f.def.FactionIcon;
            if (tex == null) return;
            GUI.color = f.Color;
            GUI.DrawTexture(r, tex);
            GUI.color = Color.white;
        }
    }
}
