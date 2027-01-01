using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

/// <summary>The story of one town, standing or in ruins (<see cref="TownStory"/>, told by <see cref="TownTale"/>). Read once
/// when it opens, and again when the day, the chronicle or the language changes; a people's name opens its card, a person's the People page.</summary>
public class Dialog_TownStory : Window
{
    private const float HeadHeight = 26f, LineGap = 3f, SectionGap = 10f;

    private readonly Game game = Current.Game;
    private readonly World world = Find.World;
    private readonly int revision = LivingWorldMod.RemovalRevision;
    private TownStory story;
    private List<(string head, List<ProfileLine> lines)> sections;
    private object builtFor;
    private int builtDay, builtRevision;
    private string title;
    private readonly List<(Rect rect, string text, ProfileLine link, bool heading)> rows = new();
    private float rowsWidth = -1f, rowsHeight, viewHeight;
    private Vector2 scroll;

    public override Vector2 InitialSize => new(640f, Mathf.Min(660f, UI.screenHeight));

    internal PlanetTile Tile => story.tile;

    /// <summary>The page as text, a heading or a line each (tests compare it).</summary>
    internal List<string> Rendered() => sections.SelectMany(s => s.lines.Select(l => l.text).Prepend(s.head)).Where(t => t != null).ToList();

    /// <summary>How far down the page scrolls, -1 before it was laid out (the tour's, like <see cref="ScrollY"/>).</summary>
    internal float ScrollEnd => rowsWidth < 0f ? -1f : Mathf.Max(0f, rowsHeight - viewHeight);

    internal float ScrollY { get => scroll.y; set => scroll.y = value; }

    private Dialog_TownStory(TownStory story)
    {
        this.story = story;
        doCloseX = true;
        closeOnClickedOutside = true;
        draggable = true;
        soundAppear = soundClose = null;
        Build(LivingWorldComponent.Instance);
    }

    /// <summary>Opens the story of the town or ruin on this tile, one page per place; false when there is none to tell.</summary>
    internal static bool Open(PlanetTile tile)
    {
        if (Find.WindowStack == null || TownStory.Read(TraceContext.Live, tile) is not { } story) return false;
        foreach (Window w in Find.WindowStack.Windows)
            if (w is Dialog_TownStory open && open.Tile == tile) return true;
        Find.WindowStack.Add(new Dialog_TownStory(story));
        return true;
    }

    private bool StillLive() =>
        Current.ProgramState == ProgramState.Playing && game != null && Current.Game == game && Find.World == world
        && revision == LivingWorldMod.RemovalRevision && !LivingWorldMod.PreparingForRemoval
        && LivingWorldComponent.Instance is { preparedForRemoval: false } comp && comp.world == world;

    private void Build(LivingWorldComponent comp)
    {
        builtFor = LanguageDatabase.activeLanguage;
        builtDay = SimClock.Now / GenDate.TicksPerDay;
        builtRevision = comp.chronicle.Revision;
        sections = TownTale.Sections(comp, story);
        title = (story.Ruin ? "LW_TownStory_RuinTitle".Translate(story.Name).Resolve() : story.Name).CapitalizeFirst();
        rowsWidth = -1f;
    }

    private void Layout(float width)
    {
        if (rowsWidth == width) return;
        rowsWidth = width;
        rows.Clear();
        float y = 0f;
        foreach (var (head, lines) in sections)
        {
            if (head != null)
            {
                rows.Add((new Rect(0f, y, width, HeadHeight), head.Truncate(width), null, true));
                y += HeadHeight;
            }
            foreach (ProfileLine line in lines)
            {
                foreach (var run in Runs(line, width, y))
                {
                    rows.Add((run.rect, run.text, run.link, false));
                    y = Mathf.Max(y, run.rect.yMax);
                }
                y += LineGap;
            }
            y += SectionGap;
        }
        rowsHeight = y;
    }

    // Draw and hit-test the same rectangles. Keep each name together when it fits,
    // and let the game wrap a name wider than the whole page within its own rectangle.
    internal static IEnumerable<(Rect rect, string text, ProfileLine link)> Runs(ProfileLine line, float width, float y)
    {
        if (line.target == ProfileTargetKind.None)
        {
            yield return (new Rect(0f, y, width, Text.CalcHeight(line.text, width)), line.text, null);
            yield break;
        }
        var links = new List<ProfileLine> { line };
        if (line.otherLinks != null) links.AddRange(line.otherLinks);
        links.Sort((a, b) => a.nameStart.CompareTo(b.nameStart));
        float x = 0f, height = Text.LineHeight;
        int offset = 0;
        foreach (ProfileLine link in links.Append(null))
        {
            int end = link?.nameStart ?? line.text.Length;
            string plain = line.text.Substring(offset, end - offset).StripTags();
            foreach (System.Text.RegularExpressions.Match word in System.Text.RegularExpressions.Regex.Matches(plain, @"\S+|[^\S\n]+|\n"))
            {
                if (word.Value == "\n") { NextLine(); continue; }
                if (char.IsWhiteSpace(word.Value[0]))
                {
                    if (x > 0) x += Mathf.Max(1f, Text.CalcSize("a" + word.Value + "a").x - Text.CalcSize("aa").x);
                    continue;
                }
                yield return (Place(word.Value), word.Value, null);
            }
            if (link == null) break;
            yield return (Place(link.targetName), link.targetName, link);
            offset = link.nameEnd;
        }

        void NextLine()
        {
            x = 0f;
            y += height + Mathf.Max(0f, Text.SpaceBetweenLines); // below zero it would lay one line over the click targets of the next
            height = Text.LineHeight;
        }

        Rect Place(string part)
        {
            float w = Mathf.Min(width, Mathf.Ceil(Text.CalcSize(part).x));
            if (x > 0f && x + w > width) NextLine();
            float h = Text.CalcHeight(part, w);
            height = Mathf.Max(height, h);
            var rect = new Rect(x, y, w, h);
            x += w;
            return rect;
        }
    }

    public override void DoWindowContents(Rect inRect)
    {
        if (!StillLive())
        {
            Close(doCloseSound: false);
            return;
        }
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (!ReferenceEquals(builtFor, LanguageDatabase.activeLanguage) || builtDay != SimClock.Now / GenDate.TicksPerDay || builtRevision != comp.chronicle.Revision)
        {
            story = TownStory.Read(comp, story.tile) ?? story;
            Build(comp);
        }
        Text.Font = GameFont.Medium;
        var titleRect = new Rect(inRect.x, inRect.y, inRect.width - 30f, 32f);
        string shown = title.Truncate(titleRect.width);
        Widgets.Label(titleRect, shown);
        if (shown != title) TooltipHandler.TipRegion(titleRect, title);
        Text.Font = GameFont.Small;
        var outer = new Rect(inRect.x, inRect.y + 38f, inRect.width, inRect.height - 38f);
        viewHeight = outer.height;
        float width = outer.width - 16f;
        Layout(width);
        ProfileLine clicked = null;
        Widgets.BeginScrollView(outer, ref scroll, new Rect(0f, 0f, width, rowsHeight));
        foreach (var (row, text, line, heading) in rows)
        {
            if (row.yMax < scroll.y || row.y > scroll.y + outer.height) continue;
            bool link = line != null && CanFollow(comp, line);
            if (heading) GUI.color = new Color(0.9f, 0.75f, 0.35f);
            else if (link) GUI.color = Widgets.NormalOptionColor;
            Widgets.Label(row, text);
            GUI.color = Color.white;
            if (!link) continue;
            TooltipHandler.TipRegion(row, (line.target == ProfileTargetKind.Faction ? "LW_TownStory_LinkFaction" : "LW_Profile_LinkPerson").Translate(line.targetName));
            if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
            if (Widgets.ButtonInvisible(row, doMouseoverSound: false)) clicked = line;
        }
        Widgets.EndScrollView();
        if (clicked != null) Follow(comp, clicked);
    }

    /// <summary>The name still leads somewhere: asked when drawn, since a people can fall while the page is open.</summary>
    private static bool CanFollow(LivingWorldComponent comp, ProfileLine line) => line.target switch
    {
        ProfileTargetKind.Faction => FactionNews.IsLive(comp, comp.FactionById(line.targetId)),
        ProfileTargetKind.Person => comp.figures.Exists(f => f != null && f.id == line.targetId),
        _ => false,
    };

    /// <summary>A people's card opens above the page, and closing it leads back to the story. The People page is in the
    /// Chronicle, which a page read from the world map has to open first; the story then makes room for it.</summary>
    private void Follow(LivingWorldComponent comp, ProfileLine line)
    {
        if (line.target == ProfileTargetKind.Faction)
        {
            Dialog_FactionProfile.Open(comp.FactionById(line.targetId));
            return;
        }
        if (MainTabWindow_Chronicle.CaptureSourceTab() == null && DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle", false) is { } tab)
            Find.MainTabsRoot.SetCurrentTab(tab, playSound: false);
        if (Dialog_FactionProfile.Activate(line)) Close(doCloseSound: false);
    }
}
