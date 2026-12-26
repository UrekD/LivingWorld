using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

/// <summary>A faction's card (<see cref="FactionProfile"/>): what the world has on record of it, each fact with its date;
/// reads only, and it closes when its world or the faction is gone.</summary>
public class Dialog_FactionProfile : Window
{
    private readonly Faction faction;
    private readonly Game game = Current.Game;
    private readonly World world = Find.World;
    private readonly int revision = LivingWorldMod.RemovalRevision;
    private Vector2 scroll;
    private FactionProfile profile;
    private List<(string head, List<ProfileLine> lines)> sections;
    private int profileStamp;
    private readonly Dictionary<(string, float, int), float> heights = new();
    private readonly Dictionary<(ProfileTargetKind, string), string> tips = new();

    /// <summary>The link colour as one rich-text tag (a linked line is a single wrapped label like a plain one). The
    /// runtime parser reads a hex colour only behind a '#' (RichText.TryParseColor), so the tag carries one.</summary>
    private static readonly string LinkTag = "<color=#" + ColorUtility.ToHtmlStringRGB(Widgets.NormalOptionColor) + ">";
    private readonly Dictionary<(string, int, int), string> richTexts = new();
    private object tipLang;
    private bool scrollToEnd;

    /// <summary>The UI tour shows the last section.</summary>
    internal void ScrollToEnd() => scrollToEnd = true;

    /// <summary>A measured line height, reused by text, width and font (the two passes of one repaint measure each line once).</summary>
    private float HeightOf(string text, float width)
    {
        var key = (text, width, (int)Text.Font);
        if (!heights.TryGetValue(key, out float h)) heights[key] = h = Text.CalcHeight(text, width);
        return h;
    }

    /// <summary>A line's drawn text: the linked name inside the link-colour tag, everything else verbatim; cached per
    /// (text, name span), so a repaint reuses the string like the heights.</summary>
    internal string DisplayOf(ProfileLine line)
    {
        if (line.target == ProfileTargetKind.None) return line.text;
        var key = (line.text, line.nameStart, line.nameEnd);
        if (!richTexts.TryGetValue(key, out string hit))
        {
            string text = line.text;
            int from = Mathf.Clamp(line.nameStart, 0, text.Length), to = Mathf.Clamp(line.nameEnd, from, text.Length);
            richTexts[key] = hit = text.Substring(0, from) + LinkTag + text.Substring(from, to - from) + "</color>" + text.Substring(to);
        }
        return hit;
    }

    /// <summary>The row's tooltip, once per (kind, name) and language: what a click on the link opens.</summary>
    private string TipOf(ProfileLine line)
    {
        if (!ReferenceEquals(tipLang, LanguageDatabase.activeLanguage))
        {
            tips.Clear();
            tipLang = LanguageDatabase.activeLanguage;
        }
        var key = (line.target, line.targetName);
        if (!tips.TryGetValue(key, out string tip))
        {
            tip = line.target switch
            {
                ProfileTargetKind.Faction => "LW_Profile_LinkFaction".Translate(line.targetName).Resolve(),
                ProfileTargetKind.Settlement => "LW_Profile_LinkTown".Translate(line.targetName).Resolve(),
                ProfileTargetKind.War => "LW_Profile_LinkWar".Translate().Resolve(),
                ProfileTargetKind.Person => "LW_Profile_LinkPerson".Translate(line.targetName).Resolve(),
                _ => string.Empty,
            };
            tips[key] = tip;
        }
        return tip;
    }

    /// <summary>The line's link can be followed now: a faction needs a living card and a war its record, both an open
    /// Chronicle to show them in. Asked at draw time, since a fall does not rebuild the cached lines.</summary>
    private static bool CanFollow(ProfileLine line)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        return line.target switch
        {
            ProfileTargetKind.None => false,
            ProfileTargetKind.Faction => ChronicleOpen && FactionNews.IsLive(comp, comp?.FactionById(line.targetId)),
            ProfileTargetKind.War => ChronicleOpen && comp?.wars?.Find(w => w != null && w.id == line.targetId) != null,
            ProfileTargetKind.Person => ChronicleOpen && comp?.figures?.Find(f => f != null && f.id == line.targetId) != null,
            _ => true,
        };
    }

    private static bool ChronicleOpen => Find.WindowStack?.WindowOfType<MainTabWindow_Chronicle>() != null;

    /// <summary>The text a line is painted and measured with: its link only while the link leads somewhere.</summary>
    private string Painted(ProfileLine line) => CanFollow(line) ? DisplayOf(line) : line.text;

    public override Vector2 InitialSize => new(640f, Mathf.Min(660f, UI.screenHeight));

    public Dialog_FactionProfile(Faction faction)
    {
        this.faction = faction;
        doCloseX = true;
        closeOnClickedOutside = true;
        draggable = true;
        soundAppear = soundClose = null;
    }

    /// <summary>Opens the card of a faction in the world and alive (one card at a time per faction); false when it is not.</summary>
    internal static bool Open(Faction faction)
    {
        if (!FactionNews.IsLive(LivingWorldComponent.Instance, faction) || Find.WindowStack == null) return false;
        foreach (Window w in Find.WindowStack.Windows)
            if (w is Dialog_FactionProfile open && open.faction == faction) return true;
        Find.WindowStack.Add(new Dialog_FactionProfile(faction));
        return true;
    }

    /// <summary>The world the card was opened in is still the running one and the faction is still on the registry and alive.</summary>
    internal bool StillLive() =>
        Current.ProgramState == ProgramState.Playing && game != null && Current.Game == game && Find.World == world
        && revision == LivingWorldMod.RemovalRevision && !LivingWorldMod.PreparingForRemoval
        && LivingWorldComponent.Instance is { preparedForRemoval: false } comp && comp.world == world && FactionNews.IsLive(comp, faction);

    internal FactionProfile Shown => profile;

    /// <summary>The faction whose card is open (tests assert which card a control opened).</summary>
    internal Faction Subject => faction;

    // Towns update daily. Battles and visits can change between days without a chronicle entry.
    private int ProfileStamp(LivingWorldComponent comp)
    {
        var stamp = new System.HashCode();
        stamp.Add((comp.chronicle, comp.chronicle?.Revision, comp.lastDailyTick, LanguageDatabase.activeLanguage));
        stamp.Add((comp.legends, comp.nextLegendId, comp.legends.Count, faction.leader, Find.WorldObjects.Settlements.Count));
        foreach (War war in comp.wars)
            if (war != null) stamp.Add((war.id, war.ended, war.endTicks, war.battles, war.score));
        foreach (Figure figure in comp.figures)
            if (figure != null && figure.factionId == faction.loadID)
                stamp.Add((figure.id, figure.Alive, figure.visits, figure.lastColonyVisitAbs, figure.Renowned));
        return stamp.ToHashCode();
    }

    public override void DoWindowContents(Rect inRect)
    {
        if (!StillLive())
        {
            Close(doCloseSound: false);
            return;
        }
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (profile == null || Event.current.type == EventType.Repaint)
        {
            int stamp = ProfileStamp(comp);
            if (profile == null || profileStamp != stamp)
            {
                profile = FactionProfile.Build(comp, faction);
                sections = Sections(profile);
                profileStamp = stamp;
                richTexts.Clear();
                heights.Clear();
                tips.Clear();
            }
        }
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width - 30f, 32f), "LW_Profile_Title".Translate(faction.Name));
        Text.Font = GameFont.Small;
        Rect outer = new(inRect.x, inRect.y + 38f, inRect.width, inRect.height - 38f);
        float width = outer.width - 16f;
        float height = 0f;
        foreach (var (head, lines) in sections)
        {
            height += HeadHeight;
            foreach (ProfileLine line in lines) height += LineH(line, width) + 3f;
            height += 8f;
        }
        var view = new Rect(0f, 0f, width, height);
        if (scrollToEnd)
        {
            scroll.y = Mathf.Max(0f, height - outer.height);
            scrollToEnd = false;
        }
        var painted = Testing.UiTour.ExpectsTraceRepaint(this) ? new List<string>() : null;
        Widgets.BeginScrollView(outer, ref scroll, view);
        float y = 0f;
        bool closeAfter = false;
        foreach (var (head, lines) in sections)
        {
            GUI.color = new Color(0.9f, 0.75f, 0.35f);
            Widgets.Label(new Rect(0f, y, width, HeadHeight), head);
            GUI.color = Color.white;
            y += HeadHeight;
            foreach (ProfileLine line in lines)
            {
                float h = LineH(line, width);
                var row = new Rect(0f, y, width, h);
                // Only the visible rows are drawn (the scroll position moves between passes).
                if (!(y + h < scroll.y || y > scroll.y + outer.height))
                {
                    Widgets.Label(row, Painted(line));
                    if (painted != null && y >= scroll.y && y + h <= scroll.y + outer.height) painted.Add(line.text);
                    // A line with a target is a link: its name in the link colour, the whole row the click target.
                    if (CanFollow(line))
                    {
                        TooltipHandler.TipRegion(row, TipOf(line));
                        if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                        if (Widgets.ButtonInvisible(row, doMouseoverSound: false) && Activate(line)) closeAfter = true;
                    }
                }
                y += h + 3f;
            }
            y += 8f;
        }
        Widgets.EndScrollView();
        // The card gets out of the way of what its link opened.
        if (closeAfter) Close(doCloseSound: false);
        if (painted != null) Testing.UiTour.TraceRepaint(this, painted);
    }

    /// <summary>What a line's link does (a faction page, a map jump, a war's focus view); false when the target is
    /// gone or no window can take it.</summary>
    internal static bool Activate(ProfileLine line)
    {
        switch (line.target)
        {
            case ProfileTargetKind.Faction:
                return Page_Legends.FollowFactionLink(line.targetId);
            case ProfileTargetKind.Settlement:
                return JumpToSettlement(line.targetId);
            case ProfileTargetKind.War:
                return OpenWarsPage(line.targetId);
            case ProfileTargetKind.Person:
                return OpenPeoplePage(line.targetId);
            default:
                return false;
        }
    }

    /// <summary>Opens the Chronicle on the People page scrolled to this person; false when the Chronicle is gone or the
    /// figure is not on record.</summary>
    private static bool OpenPeoplePage(int figureId)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (comp?.figures?.Find(f => f != null && f.id == figureId) == null) return false;
        if (Find.WindowStack?.WindowOfType<MainTabWindow_Chronicle>() is not { } window) return false;
        if (!window.SelectPage<Page_People>()) return false;
        var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
        if (pages?.Find(p => p is Page_People) is not Page_People people) return false;
        people.ScrollToFigure(figureId);
        return true;
    }

    /// <summary>Opens the Wars page with this war focused (an already focused war stays focused); false when the war
    /// record, the page or the tab is gone.</summary>
    private static bool OpenWarsPage(int warId)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (comp?.wars == null || Find.WindowStack?.WindowOfType<MainTabWindow_Chronicle>() is not { } window) return false;
        if (comp.wars.Find(w => w != null && w.id == warId) is not War war) return false;
        if (!window.SelectPage<Page_Wars>()) return false;
        var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
        if (pages?.Find(p => p is Page_Wars) is not Page_Wars wars) return false;
        // The page's own Focus button toggles; the link only ever focuses, so a second click leaves it focused.
        if (wars.FocusOf(comp)?.id != war.id) wars.ToggleFocus(war);
        return true;
    }

    /// <summary>Jumps the map camera to the live settlement with this world id (false when it is gone).</summary>
    private static bool JumpToSettlement(int id)
    {
        if (id < 0 || Find.WorldObjects?.Settlements == null) return false;
        foreach (Settlement settlement in Find.WorldObjects.Settlements)
            if (settlement != null && settlement.ID == id)
            {
                // CameraJumper's world transition plays a sound that can advance the simulation RNG, so inside a block.
                using var random = Rand.Block(0);
                Find.MainTabsRoot?.EscapeCurrentTab(playSound: false); // an open Chronicle would cover the town on the world map
                CameraJumper.TryJumpAndSelect(settlement);
                return true;
            }
        return false;
    }

    private const float HeadHeight = 24f;

    /// <summary>The height a line is drawn at: the wrapped measure of exactly the text it paints.</summary>
    private float LineH(ProfileLine line, float width) => HeightOf(Painted(line), width);

    private static ProfileLine Plain(string text) => new() { text = text, source = ProfileSource.Live };

    /// <summary>The card as headed sections, in the order it is drawn (empty sections are left out).</summary>
    internal static List<(string head, List<ProfileLine> lines)> Sections(FactionProfile p)
    {
        var sections = new List<(string, List<ProfileLine>)>();
        void Add(string key, List<ProfileLine> lines)
        {
            if (lines.Count > 0) sections.Add((key.Translate().Resolve(), lines));
        }
        Add("LW_Profile_Head_Origin", new List<ProfileLine> { p.Origin });
        Add("LW_Profile_Head_Leaders", p.Leaders);
        var enemy = new List<ProfileLine>();
        // The enemy line carries its own link target from AddWars; Towns stays an unlinked count summary.
        if (p.Enemy != null) enemy.Add(p.Enemy);
        if (p.Towns != null) enemy.Add(Plain(p.Towns));
        Add("LW_Profile_Head_Enemy", enemy);
        Add("LW_Profile_Head_Present", p.Present);
        Add("LW_Profile_Head_Wars", p.Wars);
        Add("LW_Profile_Head_KnownPeople", p.People);
        Add("LW_Profile_Head_Legends", p.Legends);
        return sections;
    }
}
