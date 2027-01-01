using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Plan "town-page": the story page of a town (Story/TownStory.cs, Story/TownTale.cs, UI/Dialog_TownStory.cs). Every
/// case writes its own chronicle, legends, people and roots, swapped in and out of the live component, on a real town of the
/// world and on an empty tile for the ruins. A precondition that cannot be met fails the plan.</summary>
internal static class TownPageChecks
{
    private const int Id0 = 30000;
    private static readonly List<string> problems = new();
    private static int cases;
    private static bool finished;
    private static LivingWorldComponent comp;
    private static CompSettlementLife town;
    private static Faction owner, foe;
    private static PlanetTile empty;
    private static int nextId;

    internal static void Register()
    {
        if (AutoTest.Plan != "town-page") return;
        AutoTest.OnBegin.Add(Run);
        AutoTest.Checks.Add(() =>
        {
            Expect(finished, "the cases did not run to the end");
            Log.Message($"[LivingWorld:test] town page: {cases} cases, {problems.Count} problems");
            return problems;
        });
    }

    private static void Expect(bool ok, string message)
    {
        cases++;
        if (!ok) problems.Add("town page: " + message);
    }

    private static void Run()
    {
        comp = TraceContext.Live;
        town = comp?.activeSettlements.FirstOrDefault(s => s.Active && !s.Settlement.HasMap && FactionNews.IsLive(comp, s.Settlement.Faction));
        owner = town?.Settlement.Faction;
        foe = owner == null ? null : comp.livingStates.Select(s => s.faction).FirstOrDefault(f => f != owner && FactionNews.IsLive(comp, f) && !f.Name.Contains(owner.Name) && !owner.Name.Contains(f.Name));
        empty = PlanetTile.Invalid;
        for (int i = 0; comp != null && i < Find.WorldGrid.TilesCount && !empty.Valid; i++)
            if (!Find.WorldObjects.AnyWorldObjectAt(new PlanetTile(i))) empty = new PlanetTile(i);
        if (town == null || foe == null || !empty.Valid)
        {
            problems.Add("town page: SKIPPED (required): no live town, no second people or no empty tile");
            return;
        }
        var saved = (comp.chronicle, comp.legends, comp.nextLegendId, comp.figures, comp.roots);
        var life = (town.originalFactionId, town.occupiedSinceTicks, town.sackedTicks, town.sackSeverity, town.famineDays);
        try
        {
            foreach (Action fixture in new Action[] { HardPast, LongPast, Siege, Raids, Swings, Ruin, RuinStory, RuinCull, YouRazed, OnlyLegends, Rebuilt, Quiet, OnlyYou, PeopleAndColony, JoinedAndDied, ParentOnTheRoad, Links, NamesLead, OpenTwice, StaysFresh, TabForgets, Export, CrowdedPane })
            {
                (comp.chronicle, comp.legends, comp.figures, comp.roots) = (new ChronicleLog(), new List<LegendRecord>(), new List<Figure>(), new List<PawnRoot>());
                (town.originalFactionId, town.occupiedSinceTicks, town.sackedTicks, town.sackSeverity, town.famineDays) = (-1, -1, FactionState.Never, 0f, 0);
                nextId = Id0;
                try { fixture(); }
                catch (Exception e) { problems.Add($"town page: {fixture.Method.Name} threw {e}"); }
            }
            finished = true;
        }
        finally
        {
            CloseStories();
            (comp.chronicle, comp.legends, comp.nextLegendId, comp.figures, comp.roots) = saved;
            (town.originalFactionId, town.occupiedSinceTicks, town.sackedTicks, town.sackSeverity, town.famineDays) = life;
            comp.chronicle.Revision++;
        }
    }

    // ---- fixtures ----

    private static int YearsAgo(float years) => SimClock.TicksAbs - (int)(years * GenDate.TicksPerYear);

    private static ChronicleEntry Tell(string def, float yearsAgo, string text, Faction a = null, Faction b = null, bool player = false, PlanetTile? tile = null,
        string place = null, int? home = null)
    {
        bool here = !tile.HasValue;
        var e = new ChronicleEntry
        {
            id = nextId++, defName = def, text = text, ticksAbs = YearsAgo(yearsAgo), factionA = a?.loadID ?? -1, factionB = b?.loadID ?? -1, involvesPlayer = player,
            tile = tile ?? town.Settlement.Tile, worldObjectId = home ?? (here ? town.Settlement.ID : -1), placeName = place ?? (here ? town.Settlement.Label : null),
        };
        comp.chronicle.entries.Add(e);
        comp.chronicle.Revision++;
        return e;
    }

    private static Figure Known(string name, FigureRole role, FigureStatus status, int homeId)
    {
        var f = new Figure { id = nextId++, name = name, role = role, status = status, factionId = owner.loadID, homeId = homeId, homeName = town.Settlement.Label };
        comp.figures.Add(f);
        return f;
    }

    private static List<(string head, List<ProfileLine> lines)> Page(PlanetTile? tile = null)
    {
        TownStory story = TownStory.Read(comp, tile ?? town.Settlement.Tile);
        if (story == null) return new List<(string, List<ProfileLine>)>();
        var page = TownTale.Sections(comp, story);
        List<string> text = Texts(page);
        Expect(!text.Any(l => l.NullOrEmpty() || l.Contains("LW_") || l.Contains('{')), "a line is empty, untranslated or unfilled: " + string.Join(" | ", text));
        return page;
    }

    private static List<string> Texts(List<(string head, List<ProfileLine> lines)> page) =>
        page.SelectMany(s => s.lines.Select(l => l.text).Prepend(s.head ?? "-")).ToList();

    private static List<string> Section(List<(string head, List<ProfileLine> lines)> page, string key, string name = null)
    {
        string head = key.Translate(name ?? town.Settlement.Label).Resolve().CapitalizeFirst();
        return page.Where(s => s.head == head).SelectMany(s => s.lines).Select(l => l.text).ToList();
    }

    private static string Dump(List<(string head, List<ProfileLine> lines)> page) => "\n" + string.Join("\n", Texts(page));

    private static void CloseStories()
    {
        foreach (Window w in Find.WindowStack.Windows.Where(w => w is Dialog_TownStory or Dialog_FactionProfile).ToList()) Find.WindowStack.TryRemove(w, doCloseSound: false);
    }

    // ---- cases ----

    private static void HardPast()
    {
        Tell("LW_SettlementFounded", 30f, "FOUNDED.", owner);
        ChronicleEntry fell = Tell("LW_SettlementCaptured", 20f, "TAKEN.", foe, owner);
        Tell("LW_RulerFell", 20f, "RULER DIED.", owner, foe).ticksAbs = fell.ticksAbs;
        Tell("LW_Famine", 19f, "HUNGER.", foe);
        Tell("LW_SettlementReclaimed", 12f, "TAKEN BACK.", owner, foe);
        Tell("LW_SettlementPlundered", 0.2f, "SACKED.", foe, owner);
        Tell("LW_WarBandMarches", 0.1f, "MARCHED.", owner, player: true);
        town.sackedTicks = SimClock.Now - GenDate.TicksPerYear / 5;
        town.sackSeverity = 0.4f;
        var page = Page();
        List<string> held = Section(page, "LW_TownStory_Head_Held"), hard = Section(page, "LW_TownStory_Head_Hard");
        string opening = page[0].lines[0].text;
        Expect(page[0].head == null && opening == "LW_TownStory_Open_ChangedPlundered".Translate(town.Settlement.Label, "LW_DigestPlundersTwice".Translate(), "LW_DigestPlundersOnce".Translate()).Resolve(),
            "the opening does not sum up the town's fate: " + opening);
        Expect(held.Count == 3 && held[0].Contains("FOUNDED") && held[1].Contains("TAKEN. RULER DIED.") && held[2].Contains("TAKEN BACK"), "the holders are not told in order, a ruler's death with the fall:" + Dump(page));
        int year = GenDate.Year(YearsAgo(30f), Find.WorldGrid.LongLatOf(town.Settlement.Tile).x);
        Expect(held.Count > 0 && held[0] == "LW_Profile_Dated".Translate(year.ToString(), "FOUNDED.").Resolve(), "an old event is not dated by its year:" + Dump(page));
        Expect(hard.Count == 2 && hard[0].Contains("HUNGER") && hard[1].StartsWith(comp.chronicle.entries.First(e => e.text == "SACKED.").DateString), "the hard years are wrong, or a fresh event lost its day:" + Dump(page));
        Expect(!Texts(page).Any(l => l.Contains("MARCHED")), "a march is told although the raid tells it");
        Expect(page[^1].lines.Any(l => l.text.StartsWith("Last sacked on the ")), "the figures at the end lack the last sack:" + Dump(page));
        Expect(!Texts(page).Contains("LW_TownStory_NoFounder".Translate().Resolve()), "a town with a founding says nobody remembers it");
    }

    private static void LongPast()
    {
        Tell("LW_SettlementFounded", 30f, "FOUNDED.", owner);
        for (int i = 0; i < 12; i++) Tell("LW_SettlementCaptured", 29f - i * 2f, $"TURN {i}.", i % 2 == 0 ? foe : owner, i % 2 == 0 ? owner : foe);
        for (int i = 0; i < 48; i++)
        {
            string def = i % 4 == 0 ? "LW_Famine" : i % 4 == 1 ? "LW_AttackRepelled" : "LW_SettlementPlundered";
            Tell(def, 29.5f - i * 0.6f, $"BLOW {i}.", def == "LW_AttackRepelled" ? owner : foe, def == "LW_AttackRepelled" ? foe : owner);
        }
        var page = Page();
        List<string> held = Section(page, "LW_TownStory_Head_Held"), hard = Section(page, "LW_TownStory_Head_Hard");
        Expect(held.Count == 2 + TownTale.Kept && held[0].Contains("FOUNDED") && held[^1].Contains("TURN 11"), "twelve changes of hands are not drawn together:" + Dump(page));
        string six = "LW_TownStory_Times_Changed".Translate("LW_DigestPlundersTimes".Translate(12 - TownTale.Kept)).Resolve();
        Expect(held.Count > 1 && held[1].Contains(six, StringComparison.OrdinalIgnoreCase), $"the older changes are not counted as '{six}':" + Dump(page));
        string twice = "LW_DigestPlundersTwice".Translate().Resolve();
        Expect(hard[^1].Contains(foe.Name) && hard[^1].Contains(twice) && hard[^2].Contains("BLOW 44"), "the newest blows are not told, two alike in one line:" + Dump(page));
        Expect(hard.Count <= 2 + TownTale.Spans + TownTale.Kept, $"the hard years take {hard.Count} lines");
        Expect(hard.Distinct().Count() == hard.Count, "a line stands there twice:" + Dump(page));
        Expect(hard[0].Contains(foe.Name), "the worst enemy is not named:" + Dump(page));
        Expect(hard[1].Contains("LW_TownStory_Times_Repelled".Translate(Many(12)).Resolve(), StringComparison.OrdinalIgnoreCase), "the attacks that failed are not told in one line:" + Dump(page));
        Expect(Texts(page).Count <= 30, $"a town with 61 events takes {Texts(page).Count} lines:" + Dump(page));
    }

    private static string Many(int n) => "LW_DigestPlundersTimes".Translate(n).Resolve();

    private static string YearAt(float yearsAgo) => GenDate.Year(YearsAgo(yearsAgo), Find.WorldGrid.LongLatOf(town.Settlement.Tile).x).ToString();

    private static string Between(float from, float to) => "LW_TownStory_Years".Translate(YearAt(from), YearAt(to)).Resolve();

    /// <summary>Forty attacks that failed, by two enemies in turn, with a famine among them.</summary>
    private static void Siege()
    {
        for (int i = 0; i < 40; i++) Tell("LW_AttackRepelled", 29f - i * 0.7f, $"HELD {i}.", owner, i % 4 == 3 ? null : foe);
        Tell("LW_Famine", 15.1f, "HUNGER.", owner);
        var page = Page();
        List<string> hard = Section(page, "LW_TownStory_Head_Hard");
        int years = int.Parse(YearAt(29f - 39 * 0.7f)) - int.Parse(YearAt(29f));
        Expect(page[0].lines[0].text == "LW_TownStory_Open_HeldOut".Translate(town.Settlement.Label, years).Resolve(), "the opening does not say how long the town held out:" + Dump(page));
        Expect(hard.Count == 3 && hard[0] == "LW_TownStory_WorstFoe".Translate(foe.Name, Many(30)).Resolve() && hard[2].Contains("HUNGER")
            && hard[1] == "LW_TownStory_Older".Translate(Between(29f, 29f - 39 * 0.7f), "LW_TownStory_Times_Repelled".Translate(Many(40))).Resolve(),
            "forty attacks that failed are not told in two sentences:" + Dump(page));
    }

    private static void Raids()
    {
        for (int i = 0; i < 3; i++) Tell("LW_SettlementPlundered", 12f - i, $"SACKED {i}.", foe, owner);
        Tell("LW_Famine", 9f, "HUNGER.", owner);
        for (int i = 0; i < 2; i++) Tell("LW_SettlementPlundered", 8f - i, $"SACKED AGAIN {i}.", foe, owner);
        Tell("LW_SettlementCaptured", 6f, "TAKEN.", foe, owner);
        Tell("LW_SettlementPlundered", 5f, "SACKED LATER.", foe, owner);
        var page = Page();
        List<string> hard = Section(page, "LW_TownStory_Head_Hard");
        string Run(float from, float to, string times) => "LW_TownStory_Again_Plundered".Translate(Between(from, to), foe.Name, times).Resolve();
        Expect(hard.Count == 5 && hard[1] == Run(12f, 10f, Many(3)) && hard[2].Contains("HUNGER"), "three raids in a row are not one line:" + Dump(page));
        Expect(hard.Count == 5 && hard[3] == Run(8f, 7f, "LW_DigestPlundersTwice".Translate().Resolve()) + " " + "LW_TownStory_EndTaken".Translate().Resolve(),
            "the raids do not say what came of them:" + Dump(page));
        Expect(hard[^1] == "LW_Profile_Dated".Translate(YearAt(5f), "SACKED LATER.").Resolve(), "a raid after the town changed hands is counted with those before:" + Dump(page));
        Expect(!hard.Any(l => l.Contains(town.Settlement.Label) && !foe.Name.Contains(town.Settlement.Label)), "the page's own lines repeat the name of the town:" + Dump(page));
    }

    private static void Swings()
    {
        string Size(string tier) => DefDatabase<SettlementTierDef>.GetNamed("LW_" + tier).label;
        string Sized(ChronicleEventDef def, string tier) =>
            def.text.Formatted(town.Settlement.Label.Named("SETTLEMENT"), owner.Name.Named("FACTION"), Size(tier).Named("TIER")).Resolve();
        void Grew(float yearsAgo, string tier) => Tell("LW_SettlementGrew", yearsAgo, Sized(LWChronicleDefOf.LW_SettlementGrew, tier), owner);
        void Shrank(float yearsAgo, string tier) => Tell("LW_SettlementShrank", yearsAgo, Sized(LWChronicleDefOf.LW_SettlementShrank, tier), owner);
        string Step(float yearsAgo, string tier) =>
            "LW_TownStory_GrewStep".Translate(Size(tier), "LW_TownStory_InYear".Translate(YearAt(yearsAgo)).Resolve()).Resolve();
        Grew(20f, "Village");
        Shrank(19f, "Hamlet");
        Grew(18f, "Village");
        Grew(15f, "Town");
        Grew(10f, "Town"); // a plague between: no entry says that it dwindled
        Shrank(8f, "Village");
        var page = Page();
        List<string> better = Section(page, "LW_TownStory_Head_Better"), hard = Section(page, "LW_TownStory_Head_Hard");
        Expect(better.Count == 2 && better[0] == "LW_TownStory_GrewInto".Translate(new List<string> { Step(20f, "Village"), Step(15f, "Town") }.ToCommaList(useAnd: true)).Resolve(),
            "growth is not told as what the town became for the first time:" + Dump(page));
        Expect(better.Count == 2 && better[1] == "LW_TownStory_GrewAgain".Translate(Between(18f, 10f), "LW_DigestPlundersTwice".Translate()).Resolve(),
            "dwindling and growing again is not told once:" + Dump(page));
        Expect(hard.Count == 1 && hard[0].Contains(Sized(LWChronicleDefOf.LW_SettlementShrank, "Village")), "the hard years do not tell only what the town never grew back from:" + Dump(page));
        Tell("LW_SettlementRazed", 7f, "BURNED.", foe, owner);
        Tell("LW_RuinResettled", 6f, "REBUILT.", owner);
        Grew(4f, "Village");
        page = Page();
        better = Section(page, "LW_TownStory_Head_Better");
        Expect(better.Count == 3 && better[2] == "LW_Profile_Dated".Translate(YearAt(4f), Sized(LWChronicleDefOf.LW_SettlementGrew, "Village")).Resolve(),
            "a rebuilt town is measured by the one before it:" + Dump(page));
    }

    private static void RuinStory()
    {
        Tell("LW_SettlementFounded", 19f, "FOUNDED.", owner, tile: empty, place: "Ashford", home: Id0 + 900);
        for (int i = 0; i < 3; i++) Tell("LW_SettlementPlundered", 10f - i, $"SACKED {i}.", foe, owner, tile: empty, place: "Ashford", home: Id0 + 900);
        ChronicleEntry razed = Tell("LW_SettlementRazed", 5f, "BURNED.", foe, owner, tile: empty, place: "Ashford", home: Id0 + 900);
        string Opening(string stood) => "LW_TownStory_Open_RuinBy".Translate("Ashford", foe.Name, TownStory.Read(comp, empty).At(razed.ticksAbs)).Resolve() + " " + stood;
        var page = Page(empty);
        Expect(page[0].lines.Single().text == Opening(CountLabel.Of("LW_TownStory_Stood", 14)), "a ruin does not say who ended it and how long it stood:" + Dump(page));
        Expect(page[0].lines[0] is { target: ProfileTargetKind.Faction } line && line.targetId == foe.loadID, "who ended it is no link");
        Expect(Section(page, "LW_TownStory_Head_Hard", "Ashford")[^1].EndsWith(" " + "LW_TownStory_EndRazed".Translate().Resolve()), "the raids do not end with the fall:" + Dump(page));
        razed.ticksAbs = YearsAgo(18.5f);
        comp.chronicle.entries.RemoveAll(e => e.defName == "LW_SettlementPlundered");
        page = Page(empty);
        Expect(page[0].lines.Single().text == Opening("LW_TownStory_StoodBriefly".Translate().Resolve()), "a town that stood for half a year is given a whole one:" + Dump(page));
        Tell("LW_RuinResettled", 3f, "REBUILT.", owner, tile: empty, place: "Ashford", home: Id0 + 901);
        page = Page(empty);
        Expect(page[0].lines.Single().text == "LW_TownStory_Open_Ruin".Translate("Ashford").Resolve(), "a ruin blames the fall of the town before it:" + Dump(page));
    }

    private static void RuinCull()
    {
        ChronicleEntry founded = Tell("LW_SettlementFounded", 19f, "FOUNDED.", owner, tile: empty, place: "Ashford", home: Id0 + 900);
        ChronicleEntry razed = Tell("LW_SettlementRazed", 5f, "BURNED.", foe, owner, tile: empty, place: "Ashford", home: Id0 + 900);
        comp.chronicle.entries.Remove(founded);
        long foundingTicks = YearsAgo(19f);
        comp.legends.Add(new LegendRecord
        {
            id = 1, kind = LegendKind.Rise, detail = "arrival", factionA = owner.loadID, place = "Ashford",
            year = GenDate.Year(foundingTicks, 0f), day = (byte)GenDate.DayOfYear(foundingTicks, 0f),
        });
        var page = Page(empty);
        string opening = "LW_TownStory_Open_RuinBy".Translate("Ashford", foe.Name, TownStory.Read(comp, empty).At(razed.ticksAbs)).Resolve();
        Expect(page[0].lines.Single().text == opening, "a legend-only founding was used to say how long the ruin stood:" + Dump(page));
    }

    private static void Ruin()
    {
        Tell("LW_SettlementPlundered", 6f, "SACKED.", foe, owner, tile: empty, place: "Ashford", home: Id0 + 900);
        ChronicleEntry razed = Tell("LW_SettlementRazed", 5f, "BURNED.", foe, owner, tile: empty, place: "Ashford", home: Id0 + 900);
        comp.legends.Add(new LegendRecord { id = 1, kind = LegendKind.Ruin, tile = empty.tileId, place = "Ashford", nameA = owner.Name, nameB = foe.Name,
            year = GenDate.Year(razed.ticksAbs, 0f), day = (byte)GenDate.DayOfYear(razed.ticksAbs, 0f) });
        Known("Old Mara", FigureRole.Merchant, FigureStatus.Dead, Id0 + 900);
        TownStory story = TownStory.Read(comp, empty);
        Expect(story is { Ruin: true, name: "Ashford" } && story.events.Count == 2, "a ruin is not read, or its fall is told by the chronicle and the legends both");
        var page = Page(empty);
        List<string> held = Section(page, "LW_TownStory_Head_Held", "Ashford");
        Expect(page.Count > 0 && page[0].lines.Single().text == "LW_TownStory_Open_RuinBy".Translate("Ashford", foe.Name, story.At(razed.ticksAbs)).Resolve(), "a ruin does not open as one:" + Dump(page));
        Expect(held.Count == 2 && held[1].Contains("BURNED"), "the holders of a ruin do not end with its fall:" + Dump(page));
        Expect(Section(page, "LW_TownStory_Head_People", "Ashford").Count == 1, "a ruin lost the people known from it:" + Dump(page));
        Expect(Section(page, "LW_TownStory_Head_Today", "Ashford").Count == 0, "a ruin has figures of today");
    }

    /// <summary>The chronicle's entry of a town the colony destroyed has no place name; the legend of the same day has it.</summary>
    private static void YouRazed()
    {
        ChronicleEntry razed = Tell("LW_PlayerDestroyedSettlement", 2f, "BURNED.", Faction.OfPlayer, owner, player: true, tile: empty);
        comp.legends.Add(new LegendRecord { id = 1, kind = LegendKind.Ruin, tile = empty.tileId, place = "Ashford", nameA = owner.Name, nameB = Faction.OfPlayer.Name,
            year = GenDate.Year(razed.ticksAbs, 0f), day = (byte)GenDate.DayOfYear(razed.ticksAbs, 0f) });
        var page = Page(empty);
        Expect(page.Count > 0 && page[0].lines[0].text == "LW_TownStory_Open_RuinYours".Translate("Ashford", TownStory.Read(comp, empty).At(razed.ticksAbs)).Resolve(),
            "a town the colony destroyed lost its name or who did it:" + Dump(page));
        Expect(Section(page, "LW_TownStory_Head_Colony", "Ashford").Count == 0, "the colony's deed is told again after the opening:" + Dump(page));
        Expect(Section(page, "LW_TownStory_Head_Held", "Ashford").Count(l => l.Contains("BURNED")) == 1 && !Texts(page).Any(l => l.Contains(" to the ground")),
            "the fall of a town the colony destroyed is missing or told twice:" + Dump(page));
    }

    private static void OnlyLegends()
    {
        comp.legends.Add(new LegendRecord { id = 1, kind = LegendKind.Ruin, tile = empty.tileId, place = "Ashford", nameA = "The Forgotten", nameB = "The Burners", year = 5400, day = 12 });
        var page = Page(empty);
        Expect(Section(page, "LW_TownStory_Head_Held", "Ashford").Any(l => l.StartsWith("5400: ") && l.Contains("The Burners") && l.Contains("The Forgotten")),
            "a ruin only the legends tell of has no fall:" + Dump(page));
        Expect(page[0].lines[0].text == "LW_TownStory_Open_RuinBy".Translate("Ashford", "The Burners", "LW_TownStory_InYear".Translate("5400").Resolve()).Resolve(),
            "the opening does not name who ended a ruin only the legends tell of:" + Dump(page));
        comp.legends.Clear();
        Expect(TownStory.Read(comp, empty) == null && !Dialog_TownStory.Open(empty) && TownStory.Read(comp, PlanetTile.Invalid) == null, "an empty tile or no tile has a story");
    }

    private static void Rebuilt()
    {
        Tell("LW_SettlementCaptured", 10f, "TAKEN.", foe, owner, place: "Ashford", home: Id0 + 900);
        Tell("LW_SettlementRazed", 9f, "BURNED.", foe, owner, place: "Ashford", home: Id0 + 900);
        Tell("LW_RuinResettled", 7f, "REBUILT.", owner);
        var page = Page();
        Expect(page[0].lines[0].text == "LW_TownStory_Open_Rebuilt".Translate(town.Settlement.Label).Resolve(), "a rebuilt town does not say what it stands on:" + Dump(page));
        Expect(page[0].lines[^1].text == "LW_TownStory_OlderNames".Translate("Ashford").Resolve(), "the old name is lost:" + Dump(page));
        Expect(page[0].lines.Count == 3, "the opening tells of the old town's fate as if it were the new one's:" + Dump(page));
        Tell("LW_SettlementPlundered", 5f, "SACKED.", foe, owner);
        page = Page();
        Expect(page[0].lines[1].text == "LW_TownStory_Open_Plundered".Translate(town.Settlement.Label, "LW_DigestPlundersOnce".Translate()).Resolve(),
            "the opening does not tell what befell the town since it was rebuilt:" + Dump(page));
    }

    private static void Quiet()
    {
        var page = Page();
        Expect(page.Count == 2 && page[0].lines.Count == 2 && page[0].lines[0].text == "LW_TownStory_Open_Quiet".Translate(town.Settlement.Label).Resolve(),
            "a quiet town is not told in one sentence and its holder:" + Dump(page));
        // Its people still know whose they were when the chronicle no longer tells how it was taken.
        (town.originalFactionId, town.occupiedSinceTicks) = (foe.loadID, SimClock.Now - 8 * GenDate.TicksPerYear);
        page = Page();
        Expect(page[0].lines.Count == 2 && page[0].lines[0].text.Contains(owner.Name) && page[0].lines[1].text.Contains(foe.Name), "an occupied town does not name both its holders:" + Dump(page));
        town.occupiedSinceTicks = SimClock.Now - 5 * GenDate.TicksPerDay;
        page = Page();
        Expect(page[0].lines[0].text.Contains(" since the "), "a day after 'since' has no article:" + Dump(page));
    }

    /// <summary>More than the inspect pane holds: the urgent rows stay in it, the others are on the settlement tab, and a titled seat has a row less.</summary>
    private static void CrowdedPane()
    {
        FactionDef def = owner.def;
        var was = (town.unrest, town.sickKind, town.sickSince, def.baseTraderKinds, LivingWorldMod.Stored.silentTowns, LivingWorldMod.Stored.simulateEconomy);
        var cooldown = town.Settlement.GetComponent<EnterCooldownComp>();
        TraderKindDef titled = DefDatabase<TraderKindDef>.AllDefsListForReading.Find(k => k.TitleRequiredToTrade != null);
        Expect(cooldown is { Active: false }, "the town has no re-entry cooldown to start");
        Expect(titled != null || !ModsConfig.RoyaltyActive, "no trader for the titled only");
        try
        {
            LivingWorldMod.Stored.silentTowns = LivingWorldMod.Stored.simulateEconomy = true;
            (town.originalFactionId, town.occupiedSinceTicks) = (foe.loadID, SimClock.Now - GenDate.TicksPerDay);
            (town.sackedTicks, town.sackSeverity, town.famineDays, town.unrest) = (SimClock.Now - GenDate.TicksPerDay, 1f, 3, 0.5f);
            (town.sickKind, town.sickSince) = (SickKind.Plague, SimClock.Now - 4 * GenDate.TicksPerDay);
            foreach (TraderKindDef kind in new[] { null, titled }.Distinct())
            foreach (bool left in new[] { false, true })
            {
                if (left) cooldown.Start(1f); else cooldown.Stop();
                int room = 5 - (kind == null ? 0 : 1) - (left ? 1 : 0);
                def.baseTraderKinds = kind == null ? null : new List<TraderKindDef> { kind };
                string seat = (kind == null ? "a town" : "a titled seat") + (left ? " just left" : "");
                var lines = town.InspectLines();
                string[] pane = town.CompInspectStringExtra().Split('\n');
                var over = town.InspectOverflow();
                Expect(pane.SequenceEqual(lines.Take(pane.Length).Select(l => l.text)), seat + " does not show its first rows: " + string.Join(" | ", pane));
                Expect(pane.Sum(row => 1 + row.StripTags().Length / 58) <= room, seat + " overflows the pane: " + string.Join(" | ", pane));
                Expect(pane.Contains("LW_Sick_Inspect".Translate().Resolve()) && (room < 4 || pane.Contains(CountLabel.Of("LW_Inspect_Famine", 3))),
                    seat + " hides its sickness or famine: " + string.Join(" | ", pane));
                Expect(over.SequenceEqual(lines.Skip(pane.Length).Where(l => !l.onTab).Select(l => l.text))
                    && over.Contains("LW_Inspect_Occupied".Translate(foe.Name).Resolve()) && over.Contains(CountLabel.Of("LW_Inspect_Scarred", 1)),
                    seat + " loses what the pane has no room for: " + string.Join(" | ", over));
            }
        }
        finally
        {
            cooldown?.Stop();
            (town.unrest, town.sickKind, town.sickSince, def.baseTraderKinds, LivingWorldMod.Stored.silentTowns, LivingWorldMod.Stored.simulateEconomy) = was;
        }
    }

    private static void OnlyYou()
    {
        Tell("LW_AidDelivered", 0.1f, "FED.", Faction.OfPlayer, owner, player: true);
        var page = Page();
        Expect(page[0].lines[0].text == "LW_TownStory_Open_QuietButYou".Translate(town.Settlement.Label).Resolve() && Section(page, "LW_TownStory_Head_Colony").Single().Contains("FED"),
            "a town only the colony knows does not say so:" + Dump(page));
    }

    private static void PeopleAndColony()
    {
        Pawn child = PawnsFinder.AllMaps_FreeColonists.FirstOrDefault();
        Expect(child != null, "no colonist to come from the town");
        if (child == null) return;
        comp.roots.Add(new PawnRoot { pawn = child, settlementId = town.Settlement.ID, settlementName = town.Settlement.Label, factionId = owner.loadID });
        Known("Parent Gone", FigureRole.Kin, FigureStatus.Dead, town.Settlement.ID).kinOfId = child.thingIDNumber;
        Figure trader = Known("Mara Voss", FigureRole.Merchant, FigureStatus.Captured, town.Settlement.ID);
        (trader.visits, trader.lastColonyVisitAbs) = (4, Mathf.Max(1, SimClock.TicksAbs - GenDate.TicksPerHour));
        Known("Someone Else", FigureRole.Merchant, FigureStatus.Active, Id0 + 901);
        Tell("LW_PlayerTookTown", 3f, "TOOK.", Faction.OfPlayer, foe, player: true);
        for (int i = 0; i < 20; i++) Tell("LW_CommissionDelivered", 2.5f - i * 0.1f, $"GOODS {i}.", Faction.OfPlayer, owner, player: true);
        var page = Page();
        List<string> people = Section(page, "LW_TownStory_Head_People"), colony = Section(page, "LW_TownStory_Head_Colony");
        Expect(people.Count == 1 && people[0].StartsWith("LW_TownStory_Person".Translate("Mara Voss", trader.RoleAt("LW_TownStory_TheTown".Translate())).Resolve()) && people[0].Contains("LW_TownStory_Now_Captured".Translate().Resolve())
            && people[0].Contains("LW_DigestPlundersTimes".Translate(4).Resolve()), "the known people are wrong, or a parent is told twice:" + Dump(page));
        Expect(colony.Count > 3 && colony[0] == "LW_TownStory_HomeOf".Translate(child.LabelShort).Resolve()
            && colony[1] == "LW_TownStory_ParentDead".Translate("Parent Gone", child.LabelShort).Resolve() && colony[2].StartsWith("It was you who took the town, in "),
            "the colony's part does not open with its people and its deed:" + Dump(page));
        Expect(colony.Count(l => l.Contains("GOODS")) == TownTale.Kept && colony[^1].Contains("GOODS 19"), "twenty deliveries are not drawn together:" + Dump(page));
        Expect(page.FindIndex(s => s.lines.Any(l => l.text.Contains("TOOK."))) < page.FindIndex(s => s.lines.Any(l => l.text.Contains("Mara Voss"))), "the figures come before the story");
        foreach (string status in Enum.GetNames(typeof(FigureStatus)).Where(s => s != nameof(FigureStatus.Active)))
            Expect(("LW_TownStory_Now_" + status).CanTranslate(), "no words for the status " + status);
        trader.status = FigureStatus.Retired;
        Expect(Section(Page(), "LW_TownStory_Head_People").Single().Contains("No longer in that role"), "retirement assumes old age");
        trader.status = FigureStatus.Gone;
        Expect(Section(Page(), "LW_TownStory_Head_People").Single().Contains("Whereabouts unknown"), "a missing person is described as taken away");
        foreach (string kind in TownTale.CountWords)
            Expect(("LW_TownStory_Times_" + kind).CanTranslate(), "no words to count " + kind);
    }

    private static void JoinedAndDied()
    {
        Pawn living = PawnsFinder.AllMaps_FreeColonists.FirstOrDefault();
        Expect(living != null, "no colonist who could have joined from the town");
        Pawn dead = TestPeople.New(PawnKindDefOf.Colonist, owner);
        try
        {
            dead.health.SetDead();
            Known("Still Here", FigureRole.Merchant, FigureStatus.Joined, town.Settlement.ID).pawn = living;
            Known("Lately Dead", FigureRole.Merchant, FigureStatus.Joined, town.Settlement.ID).pawn = dead;
            Known("Long Gone", FigureRole.Merchant, FigureStatus.Joined, town.Settlement.ID);
            var page = Page();
            List<string> people = Section(page, "LW_TownStory_Head_People");
            string yours = "LW_TownStory_Now_Joined".Translate().Resolve(), gone = "LW_TownStory_Now_Dead".Translate().Resolve();
            Expect(people.Count == 3 && people.Single(l => l.Contains("Still Here")).Contains(yours), "a living colonist from the town is not one of your own:" + Dump(page));
            foreach (string name in new[] { "Lately Dead", "Long Gone" })
                Expect(people.Single(l => l.Contains(name)) is { } line && line.Contains(gone) && !line.Contains(yours), $"{name}, who joined and died, is told of as living:" + Dump(page));
        }
        finally
        {
            comp.figures.Clear();
            dead.Destroy(DestroyMode.Vanish);
        }
    }

    private static void ParentOnTheRoad()
    {
        Pawn child = PawnsFinder.AllMaps_FreeColonists.FirstOrDefault();
        Expect(child != null, "no colonist whose parent could live in the town");
        if (child == null) return;
        comp.roots.Add(new PawnRoot { pawn = child, settlementId = town.Settlement.ID, settlementName = town.Settlement.Label, factionId = owner.loadID });
        Pawn pawn = TestPeople.New(PawnKindDefOf.Colonist, owner);
        try
        {
            Figure parent = Known("Ada Voss", FigureRole.Kin, FigureStatus.Active, town.Settlement.ID);
            (parent.kinOfId, parent.pawn) = (child.thingIDNumber, pawn);
            string here = "LW_TownStory_ParentHere".Translate("Ada Voss", child.LabelShort).Resolve();
            // Aboard a party a pawn is neither on a map nor among the people of the world.
            Expect(!parent.Available && !pawn.Spawned, "the fixture's parent is not away");
            var page = Page();
            Expect(!Texts(page).Any(l => l.Contains("Ada Voss")), "a parent on the road is told of as living in the town:" + Dump(page));
            Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            Expect(parent.Available, "the fixture's parent is not at home");
            page = Page();
            Expect(Section(page, "LW_TownStory_Head_Colony").Contains(here), "a parent at home is not told of:" + Dump(page));
        }
        finally
        {
            comp.figures.Clear();
            if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
            pawn.Destroy(DestroyMode.Vanish);
        }
    }

    private static void Links()
    {
        Tell("LW_SettlementCaptured", 4f, $"{foe.Name} took it from {owner.Name}.", foe, owner);
        Tell("LW_SettlementReclaimed", 3f, "Somebody with another name took it back.", owner, foe);
        List<ProfileLine> lines = Page().SelectMany(s => s.lines).ToList();
        ProfileLine named = lines.Find(l => l.text.Contains(foe.Name + " took it")), renamed = lines.Find(l => l.text.Contains("another name"));
        Expect(named is { target: ProfileTargetKind.Faction } && named.targetId == foe.loadID && named.text.Substring(named.nameStart, named.nameEnd - named.nameStart) == foe.Name,
            "the attacker's name is no link");
        foreach (float width in new[] { 560f, 160f })
        {
            var runs = Dialog_TownStory.Runs(named, width, 0f).ToList();
            var first = runs.Single(r => r.text == foe.Name);
            var second = runs.Single(r => r.text == owner.Name);
            Expect(first.link?.targetId == foe.loadID && second.link?.targetId == owner.loadID && !first.rect.Overlaps(second.rect),
                $"the two names share a click target at width {width}: {foe.loadID}/{owner.loadID}, {string.Join("; ", runs.Select(r => $"{r.text} {r.rect} -> {r.link?.targetId}"))}");
        }
        Expect(renamed is { target: ProfileTargetKind.None }, "a line that does not name the people links to it");
    }

    /// <summary>A town's name in the Settlements table and among the Markets prices opens its story.</summary>
    private static void NamesLead()
    {
        var view = Page_Markets.View;
        Page_Markets.View = Page_Markets.MarketsView.Prices;
        try
        {
            // Each page is drawn that much higher, so that its list starts at the top: the replayed click knows no scroll view's place.
            Leads(new Page_Settlements(), -26f, "the Settlements table");
            Leads(new Page_Markets(), -78f, "the Markets prices");
        }
        finally { Page_Markets.View = view; }

        void Leads(ChroniclePage page, float top, string what)
        {
            CloseStories();
            Text.Font = GameFont.Small;
            void Draw() => page.Draw(new Rect(0f, top, 930f, 4000f));
            using var spy = new UiTour.ProfileGuiSpy();
            spy.Render(Draw);
            var link = spy.Events.Find(e => e.kind == "invisible" && e.text != null && comp.activeSettlements.Exists(t => t.Settlement.Label == e.text));
            Expect(link.text != null, what + " have no town's name to click");
            if (link.text == null) return;
            spy.ClickAt(link.rect, Draw);
            var open = Find.WindowStack.Windows.OfType<Dialog_TownStory>().ToList();
            Expect(open.Count == 1 && comp.activeSettlements.Exists(t => t.Settlement.Label == link.text && t.Settlement.Tile == open[0].Tile), $"{link.text} in {what} opened {open.Count} stories, not its own");
            CloseStories();
        }
    }

    private static void OpenTwice()
    {
        Tell("LW_SettlementFounded", 30f, $"{owner.Name} founded it.", owner);
        for (int i = 0; i < 40; i++) Tell("LW_SettlementPlundered", 29f - i * 0.7f, $"BLOW {i}: {foe.Name} came down on the town again and carried off what it could.", foe, owner);
        CloseStories();
        var unchanged = WarHistoryChecks.CaptureReadState(comp);
        Expect(Dialog_TownStory.Open(town.Settlement.Tile) && Dialog_TownStory.Open(town.Settlement.Tile), "the page does not open twice");
        var open = Find.WindowStack.Windows.OfType<Dialog_TownStory>().ToList();
        Expect(open.Count == 1 && open[0].Rendered().Any(l => l.Contains(Many(40))), $"opening twice left {open.Count} pages");
        foreach (float height in new[] { 660f, 480f })
            foreach (Dialog_TownStory page in open) Paint(page, height);
        Expect(unchanged(), "opening or drawing the page changed the world or drew a random number");
        comp.preparedForRemoval = true;
        try { Expect(!Dialog_TownStory.Open(town.Settlement.Tile), "the page opens in a save prepared for removal"); }
        finally { comp.preparedForRemoval = false; }
        CloseStories();
    }

    /// <summary>The page does not stop the game: what happens to the town while it is open is told at the next draw.</summary>
    private static void StaysFresh()
    {
        Tell("LW_SettlementFounded", 30f, "FOUNDED.", owner);
        CloseStories();
        Dialog_TownStory.Open(town.Settlement.Tile);
        Dialog_TownStory page = Find.WindowStack.Windows.OfType<Dialog_TownStory>().Single();
        Paint(page, 660f);
        Tell("LW_SettlementPlundered", 0f, "SACKED JUST NOW.", foe, owner);
        Paint(page, 660f);
        Expect(page.Rendered().Any(l => l.Contains("SACKED JUST NOW")), "an open page does not tell what happened since it was opened");
        CloseStories();
    }

    /// <summary>The town tab lives as long as the program: when the game gives up its maps, the tab gives up the world it drew.</summary>
    private static void TabForgets()
    {
        var tab = new WITab_SettlementLife();
        HarmonyLib.AccessTools.Method(typeof(WITab_SettlementLife), "HistoryRowsFor").Invoke(tab, new object[] { town, null });
        var fields = HarmonyLib.Traverse.Create(tab);
        fields.Field("roadHistState").SetValue(new RoadState());
        fields.Field("roadHistRows").SetValue(new List<RoadDay>());
        Expect(fields.Field("histTown").GetValue() == town && fields.Field("histLog").GetValue() == comp.chronicle, "the tab did not read the town's history");
        tab.Notify_ClearingAllMapsMemory();
        foreach (string field in new[] { "histTown", "histLog", "roadHistState", "roadHistRows" })
            Expect(fields.Field(field).GetValue() == null, $"the town tab keeps {field} of a world that is gone");
    }

    private static void Paint(Dialog_TownStory page, float height)
    {
        var stack = Find.WindowStack;
        var saved = (Event.current, stack.currentlyDrawnWindow, page.windowRect);
        try
        {
            page.windowRect = new Rect(0f, 0f, 640f, height);
            stack.currentlyDrawnWindow = page;
            Event.current = new Event { type = EventType.Repaint, mousePosition = new Vector2(-1f, -1f) };
            page.DoWindowContents(page.windowRect.ContractedBy(Window.StandardMargin).AtZero());
        }
        finally { (Event.current, stack.currentlyDrawnWindow, page.windowRect) = saved; }
    }

    /// <summary>The page and the export read the same records apart from each other: the page leaves the file as it was.</summary>
    private static void Export()
    {
        Tell("LW_SettlementFounded", 30f, "FOUNDED.", owner);
        Tell("LW_SettlementRazed", 5f, "BURNED.", foe, owner, tile: empty, place: "Ashford", home: Id0 + 900);
        (string html, string text) Built()
        {
            LegendDocument doc = LegendsExport.Build(comp);
            doc.subtitle = ""; // holds the minute it was made
            return (doc.ToHtml(), doc.ToText());
        }
        var before = Built();
        Page();
        Page(empty);
        Dialog_TownStory.Open(town.Settlement.Tile);
        var after = Built();
        CloseStories();
        Expect(before.html.Contains("Ashford") && before.text.Contains("FOUNDED."), "the export lost the staged towns");
        Expect(before == after, "reading the page changed the export");
    }
}
