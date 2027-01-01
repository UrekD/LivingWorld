using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld;

/// <summary>A <see cref="TownStory"/> in words, the way a chronicler tells it: who held the town, the hard years, the better
/// ones, the people you know from there, what you did there, and the plain figures last. What came again and again is told once,
/// the newest things one by one, older ones by the years they fell in, so a town with sixty of them still fits on a page.</summary>
internal static class TownTale
{
    private enum Part : byte { Untold, Held, Hard, Better, Colony }

    /// <summary>How many moments a section tells one by one before the older ones are drawn together.</summary>
    internal const int Kept = 6;
    /// <summary>At most this many lines for all the older years of a section.</summary>
    internal const int Spans = 5;
    private const int MaxPeople = 8, MaxNames = 4, FoeBar = 3;

    /// <summary>What each kind of entry is to a town: its section and the word it is counted under (null: told, never counted).
    /// The Untold ones are told better elsewhere: a march by the raid it led to, a feud by the avenger's own row.</summary>
    private static readonly Dictionary<string, (Part part, string kind)> Kinds = new()
    {
        ["LW_SettlementFounded"] = (Part.Held, "Settled"),
        ["LW_RuinResettled"] = (Part.Held, "Settled"),
        ["LW_NewPeopleArrive"] = (Part.Held, "Settled"),
        ["LW_SettlementCaptured"] = (Part.Held, "Changed"),
        ["LW_SettlementReclaimed"] = (Part.Held, "Changed"),
        ["LW_TownLiberated"] = (Part.Held, "Changed"),
        ["LW_RisingBacked"] = (Part.Held, "Changed"),
        ["LW_Rebellion"] = (Part.Held, "Changed"),
        ["LW_FactionRestored"] = (Part.Held, "Changed"),
        ["LW_PlayerTookTown"] = (Part.Held, "Changed"),
        ["LW_RulerFell"] = (Part.Held, null),
        ["LW_SettlementRazed"] = (Part.Held, "Razed"),
        ["LW_TownSilent"] = (Part.Held, "Razed"),
        ["LW_PlayerDestroyedSettlement"] = (Part.Held, "Razed"),
        ["LW_ColonyFell"] = (Part.Colony, "Other"),
        ["LW_SettlementPlundered"] = (Part.Hard, "Plundered"),
        ["LW_AttackRepelled"] = (Part.Hard, "Repelled"),
        ["LW_Famine"] = (Part.Hard, "Famine"),
        ["LW_Plague"] = (Part.Hard, "Plague"),
        ["LW_SicknessBegan"] = (Part.Hard, "Plague"),
        ["LW_SicknessOver"] = (Part.Better, null),
        ["LW_PatientDied"] = (Part.Hard, null),
        ["LW_PatientHome"] = (Part.Colony, null),
        ["LW_ColonistWentHome"] = (Part.Colony, "Other"),
        ["LW_Blight"] = (Part.Hard, "Blight"),
        ["LW_SettlementShrank"] = (Part.Hard, "Shrank"),
        ["LW_SettlementGrew"] = (Part.Better, "Grew"),
        ["LW_GreatFair"] = (Part.Better, "Fair"),
        ["LW_FaithTookRoot"] = (Part.Better, "Faith"),
        ["LW_RoadJoined"] = (Part.Better, "Road"),
        ["LW_RaidEnded"] = (Part.Colony, "Raids"),
        ["LW_AidDelivered"] = (Part.Colony, "Goods"),
        ["LW_CommissionDelivered"] = (Part.Colony, "Goods"),
        ["LW_TradeRequestFilled"] = (Part.Colony, "Goods"),
        ["LW_PurchaseDelivered"] = (Part.Colony, "Goods"),
        ["LW_GuestsPraised"] = (Part.Colony, "Guests"),
        ["LW_GuestsComplained"] = (Part.Colony, "Guests"),
        ["LW_WarBandMarches"] = (Part.Untold, null),
        ["LW_RaidingPartyMarches"] = (Part.Untold, null),
        ["LW_FeudSworn"] = (Part.Untold, null),
        ["LW_FigureRenowned"] = (Part.Untold, null),
        ["LW_FigureRetired"] = (Part.Untold, null),
    };

    /// <summary>The order the words of a line of older years stand in.</summary>
    internal static readonly string[] CountWords =
    {
        "Changed", "Razed", "Settled", "Plundered", "Repelled", "Famine", "Plague", "Blight", "Shrank", "Fair", "Faith", "Road",
        "Raids", "Goods", "Guests", "Other",
    };

    /// <summary>The kinds whose entries read the same each time, so several in a row are told as one line.</summary>
    private static readonly HashSet<string> Repeats = new() { "Plundered", "Repelled", "Famine", "Blight", "Fair" };

    private static (Part part, string kind) KindOf(TownEvent e) =>
        e.defName != null && Kinds.TryGetValue(e.defName, out var known) ? known : e.player ? (Part.Colony, "Other") : (Part.Untold, null);

    private static int Count(List<TownEvent> events, string kind) => events.Count(e => KindOf(e).kind == kind);

    /// <summary>The town was settled, changed hands or fell.</summary>
    private static bool Turns(TownEvent e) => KindOf(e) is (Part.Held, not null);

    /// <summary>The enemy who came, -1 for none. A town taken back by its founders was not attacked by an enemy.</summary>
    private static int Foe(TownEvent e) => e.defName switch
    {
        "LW_SettlementPlundered" or "LW_SettlementCaptured" or "LW_SettlementRazed" => e.factionA,
        "LW_AttackRepelled" => e.factionB,
        _ => -1,
    };

    /// <summary>The page as headed sections, in the order it is read; the opening lines have no heading, empty sections are left out.</summary>
    internal static List<(string head, List<ProfileLine> lines)> Sections(LivingWorldComponent comp, TownStory story)
    {
        var sections = new List<(string head, List<ProfileLine> lines)>();
        List<TownEvent> Of(Part part) => story.events.Where(e => KindOf(e).part == part).ToList();
        List<TownEvent> held = Of(Part.Held), hard = Of(Part.Hard), better = Of(Part.Better), deeds = Of(Part.Colony);
        void Add(string key, List<ProfileLine> lines)
        {
            if (lines.Count > 0) sections.Add((key?.Translate(story.Name).Resolve().CapitalizeFirst(), lines));
        }

        var parents = new HashSet<int>();
        List<ProfileLine> colony = Colony(comp, story, held, deeds, parents);
        List<ProfileLine> opening = Opening(comp, story, held, hard, quiet: held.Count + hard.Count + better.Count == 0, you: colony.Count > 0);
        // Up here, since every tale below may call it so.
        if (story.olderNames.Count > 0) opening.Add(Plain("LW_TownStory_OlderNames".Translate(story.olderNames.ToCommaList(useAnd: true)).Resolve()));
        Add(null, opening);
        var good = new List<ProfileLine>();
        Growth(comp, story, good, hard);
        Tell(comp, story, good, better.FindAll(e => KindOf(e).kind != "Grew"), Spans);
        TownEvent end = story.Ruin ? held.FindLast(Turns) : null;
        if (end?.defName == "LW_TownSilent") held.Remove(end);
        Add("LW_TownStory_Head_Held", Held(comp, story, held, hard));
        Add("LW_TownStory_Head_Hard", Hard(comp, story, held, hard));
        Add("LW_TownStory_Head_Better", good);
        Add("LW_TownStory_Head_People", People(story, parents));
        Add("LW_TownStory_Head_Colony", colony);
        Add("LW_TownStory_Head_Today", Today(story));
        if (end?.defName == "LW_TownSilent") Add(null, new List<ProfileLine> { Moment(comp, story, new List<TownEvent> { end }) });
        return sections;
    }

    // ---- the sections ----

    /// <summary>One sentence on the town's fate and one on whose it is. A sentence says only what the tales still told can bear.</summary>
    private static List<ProfileLine> Opening(LivingWorldComponent comp, TownStory story, List<TownEvent> held, List<TownEvent> hard, bool quiet, bool you)
    {
        var lines = new List<ProfileLine>();
        void Say(string key, params NamedArgument[] args) => lines.Add(Plain(key.Translate(args).Resolve()));
        if (story.Ruin)
        {
            lines.Add(End(comp, story, held));
            return lines;
        }
        Faction holder = story.town.Faction;
        if (holder is { IsPlayer: true })
        {
            Say("LW_TownStory_Open_Yours");
            return lines;
        }
        // What befell the town whose ruins it stands on did not befall this one.
        int fell = held.FindLastIndex(e => e.defName == "LW_RuinResettled" || KindOf(e).kind == "Razed");
        if (fell >= 0)
        {
            long since = held[fell].ticks;
            held = held.FindAll(e => e.ticks > since);
            hard = hard.FindAll(e => e.ticks > since);
            Say("LW_TownStory_Open_Rebuilt", story.Name);
        }
        int changed = Count(held, "Changed"), plundered = Count(hard, "Plundered");
        if (changed > 0 && plundered > 0) Say("LW_TownStory_Open_ChangedPlundered", story.Name, Times(changed), Times(plundered));
        else if (changed > 0) Say("LW_TownStory_Open_Changed", story.Name, Times(changed));
        else if (story.formerHolder == null)
        {
            if (quiet) Say(you ? "LW_TownStory_Open_QuietButYou" : "LW_TownStory_Open_Quiet", story.Name);
            else if (plundered > 0) Say("LW_TownStory_Open_Plundered", story.Name, Times(plundered));
            else if (fell < 0)
            {
                List<TownEvent> repelled = hard.FindAll(e => KindOf(e).kind == "Repelled");
                int years = repelled.Count > Kept ? repelled[^1].year - repelled[0].year : 0;
                if (years > 1) Say("LW_TownStory_Open_HeldOut", story.Name, years);
                else Say("LW_TownStory_Open_NeverFell", story.Name);
            }
        }
        if (holder != null)
            lines.Add(story.life is { Occupied: true, occupiedSinceTicks: not -1 } life
                ? About("LW_TownStory_BelongsSince".Translate(holder.Name, story.Since(LegendsExport.SimToAbs(life.occupiedSinceTicks))).Resolve(), holder)
                : About("LW_TownStory_Belongs".Translate(holder.Name).Resolve(), holder));
        // The seat of the town's ruling house, and the heir who follows on the ruler's death of age.
        if (Houses.SeatLine(story) is { Length: > 0 } seat) lines.Add(LivingWorldMod.Settings.figures && Houses.HeirAt(story) is { } heir ? Person(seat, heir) : Plain(seat));
        foreach (string tied in Oaths.SeatLines(comp, story.town)) lines.Add(Plain(tied));
        // The tale of how it was taken may be gone while its people still know whose they were.
        if (story.formerHolder != null && changed == 0)
            lines.Add(About("LW_TownStory_BelongedBefore".Translate(story.formerHolder.Name).Resolve(), story.formerHolder));
        return lines;
    }

    /// <summary>What became of a ruin: who ended it and when, and how long it stood when its founding is known.</summary>
    private static ProfileLine End(LivingWorldComponent comp, TownStory story, List<TownEvent> held)
    {
        int last = held.FindLastIndex(Turns);
        // How a silent town ended is the page's last line, with its date.
        if (last < 0 || KindOf(held[last]).kind != "Razed" || held[last].defName == "LW_TownSilent") return Plain("LW_TownStory_Open_Ruin".Translate(story.Name).Resolve());
        TownEvent fall = held[last];
        Faction foe = comp.FactionById(fall.factionA);
        string by = foe?.Name ?? fall.razedBy, at = story.At(fall);
        bool yours = foe is { IsPlayer: true };
        string text = (yours ? "LW_TownStory_Open_RuinYours".Translate(story.Name, at)
            : fall.player && fall.factionA < 0 ? "LW_TownStory_Open_RuinLeft".Translate(story.Name, at) // the player's own home, abandoned (Story/ColonyEnds.cs)
            : by.NullOrEmpty() ? "LW_TownStory_Open_RuinRazed".Translate(story.Name, at)
            : "LW_TownStory_Open_RuinBy".Translate(story.Name, by, at)).Resolve();
        if (held.FindLast(e => e != fall && KindOf(e).kind is "Settled" or "Razed") is { } first
            && first.chronicled && KindOf(first).kind == "Settled")
        {
            float years = (fall.ticks - first.ticks) / (float)GenDate.TicksPerYear;
            text += " " + (years < 1f ? "LW_TownStory_StoodBriefly".Translate().Resolve() : CountLabel.Of("LW_TownStory_Stood", Mathf.RoundToInt(years)));
        }
        return foe == null || yours ? Plain(text) : About(text, foe);
    }

    private static List<ProfileLine> Held(LivingWorldComponent comp, TownStory story, List<TownEvent> held, List<TownEvent> hard)
    {
        var lines = new List<ProfileLine>();
        bool founded = held.Count > 0 && KindOf(held[0]).kind == "Settled";
        bool own = held.Count > 0 && held[0] is { player: true, defName: "LW_SettlementRazed" }; // the player knows who settled there
        if (!founded && !own && held.Count + hard.Count > 0) lines.Add(Plain("LW_TownStory_NoFounder".Translate().Resolve()));
        Tell(comp, story, lines, held, spans: 1, keepFirst: founded);
        return lines;
    }

    private static List<ProfileLine> Hard(LivingWorldComponent comp, TownStory story, List<TownEvent> held, List<TownEvent> hard)
    {
        var lines = new List<ProfileLine>();
        if (hard.Count == 0) return lines;
        // Its worst enemy, when one stands out.
        var foes = held.Concat(hard).Select(Foe).Where(id => id >= 0).GroupBy(id => id).Select(g => (id: g.Key, times: g.Count())).OrderByDescending(f => f.times).ToList();
        if (foes.Count > 0 && foes[0].times >= FoeBar && (foes.Count == 1 || foes[1].times < foes[0].times)
            && comp.FactionById(foes[0].id) is { IsPlayer: false } worst)
            lines.Add(About("LW_TownStory_WorstFoe".Translate(worst.Name, Times(foes[0].times)).Resolve(), worst));
        // Too much for the page: the attacks that failed are one thing to tell, whatever else befell the town between them.
        List<TownEvent> repelled = hard.FindAll(e => KindOf(e).kind == "Repelled");
        if (repelled.Count > 1 && Drawn(story, hard, anyFoe: false).Count > Kept)
        {
            lines.Add(Counted(repelled));
            hard = hard.FindAll(e => !repelled.Contains(e));
        }
        Tell(comp, story, lines, hard, Spans);
        return lines;
    }

    /// <summary>Growth counts when the town became more than it ever was; that it dwindled and grew again is told once for each town
    /// that stood here. Takes the dwindling it grew back from out of the hard years.</summary>
    private static void Growth(LivingWorldComponent comp, TownStory story, List<ProfileLine> lines, List<TownEvent> hard)
    {
        var grown = new List<(TownEvent e, SettlementTierDef tier)>();
        List<TownEvent> again = new(), dwindled = new();
        int size = -1, most = -1;
        foreach (TownEvent e in story.events)
        {
            string kind = KindOf(e).kind;
            if (kind is "Settled" or "Razed") TellGrowth();
            if (kind is not ("Grew" or "Shrank")) continue;
            SettlementTierDef tier = TierIn(e.text);
            int now = tier?.order ?? size + (kind == "Grew" ? 1 : -1);
            if (kind == "Shrank")
            {
                most = Mathf.Max(most, now + 1);
                dwindled.Add(e);
            }
            else
            {
                if (now > most) grown.Add((e, tier));
                // A raid or a plague takes people without an entry that the town dwindled.
                if (dwindled.Count > 0 || now <= size) again.Add(e);
                hard.RemoveAll(dwindled.Contains);
                dwindled.Clear();
                most = Mathf.Max(most, now);
            }
            size = now;
        }
        TellGrowth();

        void TellGrowth()
        {
            if (grown.Count > 1 && grown.TrueForAll(g => g.tier != null))
                lines.Add(Plain("LW_TownStory_GrewInto".Translate(grown.Select(g => "LW_TownStory_GrewStep".Translate(g.tier.label, story.At(g.e)).Resolve())
                    .ToCommaList(useAnd: true)).Resolve()));
            else foreach (var (e, _) in grown) lines.Add(Moment(comp, story, new List<TownEvent> { e }));
            if (again.Count == 1) lines.Add(Plain("LW_TownStory_GrewAgain_One".Translate(YearsOf(again)).Resolve()));
            else if (again.Count > 1) lines.Add(Plain("LW_TownStory_GrewAgain".Translate(YearsOf(again), Times(again.Count)).Resolve()));
            grown.Clear();
            again.Clear();
            dwindled.Clear();
            size = most = -1;
        }
    }

    /// <summary>The size an entry of growth or decline names: the label that stands last, since a name before it can hold one too.
    /// Null when it was written in another language.</summary>
    private static SettlementTierDef TierIn(string text)
    {
        SettlementTierDef named = null;
        int at = -1;
        foreach (SettlementTierDef tier in DefDatabase<SettlementTierDef>.AllDefsListForReading)
        {
            int i = tier.label.NullOrEmpty() ? -1 : text.LastIndexOf(tier.label, StringComparison.Ordinal);
            if (i > at) (named, at) = (tier, i);
        }
        return named;
    }

    /// <summary>The known people of the town, the living and lately seen first; a colonist's parent told of among the colony's
    /// own is not told twice.</summary>
    private static List<ProfileLine> People(TownStory story, HashSet<int> parents)
    {
        var lines = new List<ProfileLine>();
        List<Figure> known = story.figures.Where(f => !parents.Contains(f.id) && (f.role != FigureRole.Heir || f.lastColonyVisitAbs > 0 || f.kills > 0)) // an heir nobody at the colony has met stands in the seat line
            .OrderByDescending(f => f.Alive).ThenByDescending(f => f.lastColonyVisitAbs).ThenBy(f => f.id).ToList();
        foreach (Figure f in known.Take(MaxPeople))
        {
            string role = f.homeName == story.name ? f.RoleAt("LW_TownStory_TheTown".Translate().Resolve()) : f.RoleLabel;
            var said = new List<string> { "LW_TownStory_Person".Translate(f.name, role).Resolve() };
            if (f.lastColonyVisitAbs > 0 && f.lastColonyVisitAbs <= SimClock.TicksAbs)
                said.Add(f.visits > 1 && (f.role is FigureRole.Merchant or FigureRole.Traveller)
                    ? "LW_TownStory_CameOften".Translate(Times(f.visits), story.At(f.lastColonyVisitAbs)).Resolve()
                    : "LW_TownStory_Came".Translate(story.At(f.lastColonyVisitAbs)).Resolve());
            if (f.kills > 0) said.Add(CountLabel.Of("LW_TownStory_Killed", f.kills));
            // Whoever joined the colony keeps that status in death.
            FigureStatus now = f.status == FigureStatus.Joined && f.pawn is not { Dead: false } ? FigureStatus.Dead : f.status;
            if (now != FigureStatus.Active) said.Add(("LW_TownStory_Now_" + now).Translate().Resolve());
            else if (f.Alive && f.FeudOpen && !f.nemesisName.NullOrEmpty()) said.Add("LW_TownStory_Sworn".Translate(f.nemesisName, f.avenges).Resolve());
            lines.Add(Person(string.Join(" ", said), f));
        }
        if (known.Count > MaxPeople) lines.Add(Plain("LW_Profile_Known_More".Translate(known.Count - MaxPeople).Resolve()));
        return lines;
    }

    /// <summary>Who of yours comes from here, the parents they left, and what passed between the town and the colony.</summary>
    private static List<ProfileLine> Colony(LivingWorldComponent comp, TownStory story, List<TownEvent> held, List<TownEvent> deeds, HashSet<int> parents)
    {
        var lines = new List<ProfileLine>();
        if (story.colonists.Count > 0)
        {
            int rest = story.colonists.Count - MaxNames;
            string names = story.colonists.Take(MaxNames).Select(p => p.LabelShort).ToCommaList(useAnd: rest <= 0);
            lines.Add(Plain((rest <= 0 ? "LW_TownStory_HomeOf".Translate(names) : "LW_TownStory_HomeOfMore".Translate(names, rest)).Resolve()));
        }
        foreach (Figure f in story.figures)
        {
            if (f.role != FigureRole.Kin || story.colonists.Find(p => p.thingIDNumber == f.kinOfId) is not Pawn child) continue;
            bool home = f.Alive && f.homeId == story.town?.ID;
            if (home && !f.Available && !f.pawn.Spawned)
            {
                // On the road, as survivors of a captured town are: no line here, and none below that places them in the town.
                parents.Add(f.id);
                continue;
            }
            string key = f.status == FigureStatus.Dead ? "LW_TownStory_ParentDead" : home ? "LW_TownStory_ParentHere" : null;
            if (key == null) continue;
            parents.Add(f.id);
            lines.Add(Person(key.Translate(f.name, child.LabelShort).Resolve(), f));
        }
        if (held.FindLast(e => e.defName == "LW_PlayerTookTown") is { } taken) lines.Add(Plain("LW_TownStory_YouTook".Translate(story.At(taken)).Resolve()));
        // The opening of a ruin already tells who ended it.
        if (held.FindLast(e => e.defName == "LW_PlayerDestroyedSettlement") is { } razed && !(story.Ruin && razed == held.FindLast(Turns)))
            lines.Add(Plain("LW_TownStory_YouRazed".Translate(story.At(razed)).Resolve()));
        Tell(comp, story, lines, deeds, Spans);
        return lines;
    }

    private static List<ProfileLine> Today(TownStory story)
    {
        var lines = new List<ProfileLine>();
        if (story.life is not { } life) return lines;
        lines.Add(Plain("LW_Inspect_Settlement".Translate(life.Tier.LabelCap, Mathf.RoundToInt(life.population), CompSettlementLife.ProsperityLabel(life.prosperity)).Resolve()));
        if (life.famineDays > 0) lines.Add(Plain(CountLabel.Of("LW_Inspect_Famine", life.famineDays)));
        if (life.sackedTicks != FactionState.Never && life.sackSeverity > 0f)
            lines.Add(Plain((life.Scar() >= CompSettlementLife.ScarVisible ? "LW_TownStory_SackedScars" : "LW_TownStory_Sacked")
                .Translate(story.At(LegendsExport.SimToAbs(life.sackedTicks))).Resolve()));
        if (Taken.TownLine(life) is { } taken) lines.Add(Plain(taken));
        return lines;
    }

    // ---- telling ----

    /// <summary>The newest <see cref="Kept"/> things are told one by one, the older ones by spans of years, unless that would save
    /// next to nothing. When they are too many, one kind is drawn together whoever the enemy was.</summary>
    private static void Tell(LivingWorldComponent comp, TownStory story, List<ProfileLine> lines, List<TownEvent> events, int spans, bool keepFirst = false)
    {
        List<List<TownEvent>> moments = Drawn(story, events, anyFoe: false);
        if (moments.Count > Kept) moments = Drawn(story, events, anyFoe: true);
        int from = keepFirst ? 1 : 0, old = moments.Count - Kept;
        if (old - from < 3)
        {
            foreach (List<TownEvent> m in moments) lines.Add(Line(comp, story, m));
            return;
        }
        if (keepFirst) lines.Add(Line(comp, story, moments[0]));
        OlderYears(lines, moments.GetRange(from, old - from).SelectMany(m => m).ToList(), spans);
        foreach (List<TownEvent> m in moments.Skip(old)) lines.Add(Line(comp, story, m));
    }

    /// <summary>The events by the line they are told in: those of one moment (a town taken and the ruler who died with it), and one
    /// kind by one enemy that came again before anything else did and before the town turned.</summary>
    private static List<List<TownEvent>> Drawn(TownStory story, List<TownEvent> events, bool anyFoe)
    {
        var drawn = new List<List<TownEvent>>();
        foreach (TownEvent e in events)
        {
            if (drawn.Count > 0 && (drawn[^1][0].ticks == e.ticks || Again(drawn[^1], e))) drawn[^1].Add(e);
            else drawn.Add(new List<TownEvent> { e });
        }
        return drawn;

        bool Again(List<TownEvent> before, TownEvent e) =>
            Repeats.Contains(KindOf(e).kind ?? "") && before.TrueForAll(b => KindOf(b).kind == KindOf(e).kind && (anyFoe || Foe(b) == Foe(e)))
            && !story.events.Exists(t => t.ticks >= before[^1].ticks && t.ticks <= e.ticks && Turns(t));
    }

    private static ProfileLine Line(LivingWorldComponent comp, TownStory story, List<TownEvent> events)
    {
        string kind = KindOf(events[0]).kind;
        if (events.Count == 1 || !Repeats.Contains(kind ?? "") || events.Exists(e => KindOf(e).kind != kind)) return Moment(comp, story, events);
        int foe = Foe(events[0]);
        if (events.Exists(e => Foe(e) != foe) || comp.FactionById(foe) is not { } enemy) return Counted(events);
        string text = ("LW_TownStory_Again_" + kind).Translate(YearsOf(events), enemy.Name, Times(events.Count)).Resolve();
        // What came of it: the town's next turn, unless this enemy came again before that.
        TownEvent next = story.events.Skip(story.events.IndexOf(events[^1]) + 1).FirstOrDefault(e => Turns(e) || Foe(e) == foe);
        if (next != null && next.factionA == foe && next.defName is "LW_SettlementCaptured" or "LW_SettlementReclaimed" or "LW_SettlementRazed")
            text += " " + (next.defName == "LW_SettlementRazed" ? "LW_TownStory_EndRazed" : "LW_TownStory_EndTaken").Translate().Resolve();
        return About(text, enemy);
    }

    /// <summary>"5470 to 5500: attackers driven off 120 times."</summary>
    private static ProfileLine Counted(List<TownEvent> events) =>
        Plain("LW_TownStory_Older".Translate(YearsOf(events), CountOf(KindOf(events[0]).kind, events.Count)).Resolve());

    private static string CountOf(string kind, int n) => ("LW_TownStory_Times_" + kind).Translate(Times(n)).Resolve();

    private static string YearsOf(IEnumerable<TownEvent> events)
    {
        string a = events.First().year.ToString(), b = events.Last().year.ToString();
        return a == b ? a : "LW_TownStory_Years".Translate(a, b).Resolve();
    }

    private static ProfileLine Moment(LivingWorldComponent comp, TownStory story, List<TownEvent> moment)
    {
        ProfileLine line = Plain("LW_Profile_Dated".Translate(story.When(moment[0]), string.Join(" ", moment.Select(e => e.text))).Resolve());
        // Match longer names first so a short faction name cannot steal part of another.
        var factions = moment.SelectMany(e => new[] { e.factionA, e.factionB }).Distinct().Select(id => comp.FactionById(id))
            .Where(f => FactionNews.IsLive(comp, f) && !f.Name.NullOrEmpty()).OrderByDescending(f => f.Name.Length);
        foreach (Faction f in factions)
            Link(line, ProfileTargetKind.Faction, f.loadID, f.Name);
        return line;
    }

    /// <summary>"5479 to 5483: plundered twice, famine once."</summary>
    private static void OlderYears(List<ProfileLine> lines, List<TownEvent> events, int spans)
    {
        int start = events[0].year, years = events[^1].year - start + 1;
        int size = Mathf.Max(5, (years + spans - 1) / spans);
        foreach (IGrouping<int, TownEvent> span in events.GroupBy(e => Mathf.Clamp((e.year - start) / size, 0, spans - 1)))
        {
            var words = new List<string>();
            foreach (string kind in CountWords)
            {
                int n = span.Count(e => KindOf(e).kind == kind);
                if (n > 0) words.Add(CountOf(kind, n));
            }
            if (words.Count == 0) continue;
            lines.Add(Plain("LW_TownStory_Older".Translate(YearsOf(span), words.ToCommaList()).Resolve()));
        }
    }

    /// <summary>"once", "twice", "7 times".</summary>
    private static string Times(int n) => (n == 1 ? "LW_DigestPlundersOnce".Translate()
        : n == 2 ? "LW_DigestPlundersTwice".Translate() : "LW_DigestPlundersTimes".Translate(n)).Resolve();

    private static ProfileLine Plain(string text) => new() { text = text, source = ProfileSource.Chronicle };

    private static ProfileLine About(string text, Faction f) => Link(Plain(text), ProfileTargetKind.Faction, f.loadID, f.Name);

    private static ProfileLine Person(string text, Figure f) => Link(Plain(text), ProfileTargetKind.Person, f.id, f.name);

    private static ProfileLine Link(ProfileLine line, ProfileTargetKind target, int id, string name)
    {
        if (name.NullOrEmpty()) return line;
        for (int start = 0; start < line.text.Length;)
        {
            int at = line.text.IndexOf(name, start, StringComparison.Ordinal);
            if (at < 0) break;
            start = at + name.Length;
            bool Overlaps(ProfileLine link) => link.nameStart < start && link.nameEnd > at;
            ProfileLine span = line;
            if (line.target != ProfileTargetKind.None)
            {
                if (Overlaps(line) || line.otherLinks?.Exists(Overlaps) == true) continue;
                span = new ProfileLine { text = line.text };
                (line.otherLinks ??= new()).Add(span);
            }
            (span.target, span.targetId, span.targetName) = (target, id, name);
            (span.nameStart, span.nameEnd) = (at, start);
        }
        return line;
    }
}
