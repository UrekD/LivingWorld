using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

/// <summary>A faction's card (<see cref="FactionProfile"/>): what the world has on record of it, each fact with its date. Reads only; it closes when its world or the faction is gone.</summary>
public class Dialog_FactionProfile : Window
{
    private readonly Faction faction;
    private readonly Game game = Current.Game;
    private readonly World world = Find.World;
    private readonly int revision = LivingWorldMod.RemovalRevision;
    private Vector2 scroll;
    private FactionProfile profile;
    private readonly Dictionary<(string, float, int), float> heights = new();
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

    public override Vector2 InitialSize => new(640f, 660f);

    public Dialog_FactionProfile(Faction faction)
    {
        this.faction = faction;
        doCloseX = true;
        closeOnClickedOutside = true;
        draggable = true;
        soundAppear = soundClose = null;
    }

    /// <summary>Opens the card of a faction that is in the world and alive (one card at a time per faction); false when it is not.</summary>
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

    public override void DoWindowContents(Rect inRect)
    {
        if (!StillLive())
        {
            Close(doCloseSound: false);
            return;
        }
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        // The derived layer is cached on the log; the live layer moves with the game's ticks. A paused dialog
        // still repaints on same-tick changes, so the painting pass reads fresh -- and only that pass: the layout,
        // input and mouseover passes of the same frame reuse the model the last repaint built.
        if (profile == null || Event.current.type == EventType.Repaint) profile = FactionProfile.Build(comp, faction);
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width - 30f, 32f), "LW_Profile_Title".Translate(faction.Name));
        Text.Font = GameFont.Small;
        Rect outer = new(inRect.x, inRect.y + 38f, inRect.width, inRect.height - 38f);
        float width = outer.width - 16f;
        var sections = Sections(profile);
        float height = 0f;
        foreach (var (head, lines) in sections)
        {
            height += HeadHeight;
            foreach (ProfileLine line in lines) height += HeightOf(line.text, width) + 3f;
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
        foreach (var (head, lines) in sections)
        {
            GUI.color = new Color(0.9f, 0.75f, 0.35f);
            Widgets.Label(new Rect(0f, y, width, HeadHeight), head);
            GUI.color = Color.white;
            y += HeadHeight;
            foreach (ProfileLine line in lines)
            {
                float h = HeightOf(line.text, width);
                // Only the visible rows are drawn (the scroll position moves between passes).
                if (!(y + h < scroll.y || y > scroll.y + outer.height))
                {
                    Widgets.Label(new Rect(0f, y, width, h), line.text);
                    if (painted != null && y >= scroll.y && y + h <= scroll.y + outer.height) painted.Add(line.text);
                }
                y += h + 3f;
            }
            y += 8f;
        }
        Widgets.EndScrollView();
        if (painted != null) Testing.UiTour.TraceRepaint(this, painted);
    }

    private const float HeadHeight = 24f;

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
        if (p.Enemy != null) enemy.Add(Plain(p.Enemy));
        if (p.Towns != null) enemy.Add(Plain(p.Towns));
        Add("LW_Profile_Head_Enemy", enemy);
        Add("LW_Profile_Head_Present", p.Present);
        Add("LW_Profile_Head_Wars", p.Wars);
        Add("LW_Profile_Head_Legends", p.Legends);
        return sections;
    }
}
