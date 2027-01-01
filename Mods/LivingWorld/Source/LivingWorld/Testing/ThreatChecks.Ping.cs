using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

/// <summary>
/// Plan threats-ping (specs/town-threats.md, slice 1b): whom a threat concerns, the letter, the one line, the closing news, the day's limits, and that the letter, the message, the
/// Region page, the town's tab and the mark's tooltip say the same words. It plays on the towns of <see cref="ThreatChecks"/>: one of an enemy of the colony, one of a faction that is none.
/// </summary>
internal static partial class ThreatChecks
{
    private const int ExpectedPingCases = 21;

    /// <summary>All the texts the cases were told, for the last of them.</summary>
    private static readonly HashSet<string> said = new HashSet<string>();

    /// <summary>The day whose alerts were used up in the halfway save (-1: not saved yet), and whether the reload was looked at.</summary>
    private static int alertsSavedDay = -1;
    private static bool alertsReloaded;

    internal static void RegisterPing()
    {
        AutoTest.BeforeSaveSerialize.Add(UseUpAlerts);
        AutoTest.AfterReload.Add(AlertsAfterReload);
        AutoTest.Checks.Add(RunPing);
    }

    private static IEnumerable<string> RunPing()
    {
        var x = new X();
        if (!x.Find())
        {
            problems.Add("threats-ping: no town of an enemy of everybody within reach of a town of a faction that is no enemy of the colony");
            return problems;
        }
        Log.Message($"{T}ping: the friend's town is {x.from.Settlement.Label} of {x.attacker.Name}, the enemy's {x.t.Settlement.Label} of {x.enemy.Name}");
        Case(x, "whom", () => Whom(x));
        foreach (TownThreatKind kind in AllKinds) Case(x, $"letter-{kind}", () => LetterCase(x, kind));
        Case(x, "one-letter", () => OneLetter(x));
        Case(x, "four-alerts", () => FourAlerts(x));
        Case(x, "former", () => FormerCase(x));
        Case(x, "held", () => HeldCase(x));
        Case(x, "hostile", () => HostileCase(x));
        Case(x, "two-homes", () => TwoHomes(x));
        Case(x, "end", () => EndCase(x));
        Case(x, "end-cost", () => EndCost(x));
        Case(x, "end-tribute", () => EndTribute(x));
        Case(x, "end-attacked", () => EndAttacked(x));
        Case(x, "end-owner", () => EndOwner(x));
        Case(x, "food-price", () => FoodPrice(x));
        Case(x, "same-words", () => SameWords(x));
        Case(x, "region-page", () => RegionPage(x));
        Case(x, "gone-town", () => GoneTown(x));
        Case(x, "history", () => HistoryCase(x));
        Case(x, "offer", () => OfferCase(x));
        if (!alertsReloaded) problems.Add("threats-ping: the day's alerts were never looked at after the reload");
        if (cases != ExpectedPingCases) problems.Add($"threats-ping: {cases} cases ran, {ExpectedPingCases} were expected");
        Log.Message($"{T}ping: cases={cases} texts={said.Count} problems={problems.Count}");
        return problems;
    }

    // ---- The fixture ---------------------------------------------------------------------------------------------

    /// <summary>What the colony was told while this ran.</summary>
    private static (List<ChoiceLetter> letters, List<Message> messages) Told(Action what)
    {
        List<Message> live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
        live.Clear(); // the game keeps only the latest few
        List<Letter> before = Find.LetterStack.LettersListForReading.ToList();
        what();
        List<ChoiceLetter> letters = Find.LetterStack.LettersListForReading.Except(before).OfType<ChoiceLetter>().ToList();
        List<Message> messages = live.ToList();
        foreach (ChoiceLetter l in letters)
        {
            said.Add(l.Label.Resolve().StripTags());
            said.Add(l.Text.Resolve().StripTags());
        }
        said.AddRange(messages.Select(m => m.text.StripTags()));
        return (letters, messages);
    }

    private static string Show((List<ChoiceLetter> letters, List<Message> messages) told) =>
        $"{told.letters.Count} letters ({string.Join(" / ", told.letters.Select(l => l.Label.Resolve()))}) and {told.messages.Count} messages ({string.Join(" / ", told.messages.Select(m => m.text))})";

    /// <summary>The colony's standing with the faction of the friend's town. The fields only: nobody is told.</summary>
    private static void Standing(X x, int goodwill, FactionRelationKind kind = FactionRelationKind.Neutral)
    {
        foreach (FactionRelation side in new[] { x.attacker.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(x.attacker) })
        {
            (int oldGoodwill, FactionRelationKind oldKind) = (side.baseGoodwill, side.kind);
            x.Undo(() => (side.baseGoodwill, side.kind) = (oldGoodwill, oldKind));
            (side.baseGoodwill, side.kind) = (goodwill, kind);
        }
        if (x.attacker.PlayerGoodwill != goodwill || x.attacker.PlayerRelationKind != kind) throw new InvalidOperationException($"the goodwill of {x.attacker.Name} is {x.attacker.PlayerGoodwill}, not {goodwill}");
    }

    /// <summary>The colony stands against this people in a war.</summary>
    private static War StandAgainst(X x, Faction f)
    {
        War w = SidesChecks.StandAgainst(x.comp, f);
        x.Undo(() => x.comp.wars.Remove(w));
        return w;
    }

    private static void Range(float tiles) => Tuning.T.threatNearRange = tiles;
    private const float Everywhere = 5000f, Nowhere = -1f;

    private static void Follow(X x, FollowKind kind, int id, string label)
    {
        if (Follows.Is(kind, id)) throw new InvalidOperationException($"{label} is followed already");
        if (!Follows.Toggle(kind, id, label)) throw new InvalidOperationException("no more can be followed");
        x.Undo(() =>
        {
            if (Follows.Is(kind, id)) Follows.Toggle(kind, id, label);
        });
    }

    private static void Hold(X x, Settlement town)
    {
        var held = new TributaryRecord { id = x.comp.NextId(), settlementId = town.ID, state = TributaryState.Held, townName = town.Label, clientFactionId = town.Faction.loadID };
        x.comp.tributaries.Add(held);
        x.Undo(() => x.comp.tributaries.Remove(held));
    }

    /// <summary>A threat as the live game starts one, news included. The game may have nothing to send on one day: then it is asked for another hour.</summary>
    private static TownThreat Begin(X x, CompSettlementLife life, TownThreatKind kind)
    {
        for (int h = 0; h < 50; h++)
            if (TownThreats.Start(x.comp, life, kind, Now - h * Hour, near: true) is { } r) return r;
        throw new InvalidOperationException($"the game has no {kind} to send to {life.Settlement.Label}");
    }

    /// <summary>A friend's town near home, staged for a fight.</summary>
    private static Settlement Friend(X x)
    {
        Stage(x.from);
        Standing(x, 60);
        Range(Everywhere);
        return x.from.Settlement;
    }

    private static void MarketPrices(X x, bool on)
    {
        bool prices = LivingWorldMod.Stored.marketPrices;
        x.Undo(() => LivingWorldMod.Stored.marketPrices = prices);
        LivingWorldMod.Stored.marketPrices = on;
    }

    /// <summary>The news came whole: the text in as many messages as it is long, one of them with this sound, all leading to the town.</summary>
    private static bool Says((List<ChoiceLetter> letters, List<Message> messages) told, string text, MessageTypeDef def, Settlement town)
    {
        List<string> lines = MessageLines.Split(text.StripTags());
        return told.letters.Count == 0 && told.messages.Count == lines.Count && told.messages.All(m => m.lookTargets.PrimaryTarget.WorldObject == town)
            && told.messages.Count(m => m.def == def) == 1 && lines.All(line => told.messages.Any(m => m.text.StripTags() == line));
    }

    // ---- Whom it concerns ----------------------------------------------------------------------------------------

    private static void Whom(X x)
    {
        const string id = "whom";
        Settlement s = x.from.Settlement;

        void Is(string what, Settlement town, string reason, bool shown)
        {
            Expect(id, ThreatNews.Reason(town) == reason, $"{what}: the reason is {ThreatNews.Reason(town) ?? "none"}, not {reason ?? "none"}");
            Expect(id, ThreatNews.Shown(town) == shown, $"{what}: {(shown ? "no mark and no row" : "a mark and a row")}");
        }

        int friends = Mathf.RoundToInt(Tuning.T.siegeAlertMinGoodwill);
        Expect(id, friends == 40, $"a friend is one from goodwill {friends} on, not 40");
        Expect(id, Mathf.Approximately(Tuning.T.threatNearRange, 25f), $"near is {Tuning.T.threatNearRange} tiles, not 25");
        Range(Everywhere);
        Standing(x, 40);
        Is("a friend's town near home", s, "LW_SiegeAlert_Friend", true);
        Standing(x, 39);
        Is("a neutral town near home", s, null, true);
        Standing(x, 80, FactionRelationKind.Ally);
        Is("an ally's town near home", s, "LW_SiegeAlert_Friend", true);
        Is("an enemy's town near home", x.t.Settlement, null, true);
        Range(Nowhere);
        Is("an ally's town far away", s, null, false);
        Is("an enemy's town far away", x.t.Settlement, null, false);

        Standing(x, 0);
        Follow(x, FollowKind.Town, s.ID, s.Label);
        Is("a followed town far away", s, "LW_SiegeAlert_Followed", true);
        Follows.Toggle(FollowKind.Town, s.ID, s.Label);
        Follow(x, FollowKind.Faction, x.attacker.loadID, x.attacker.Name);
        Is("a town of a followed faction", s, "LW_Threat_FollowedFaction", true);
        Expect(id, Sieges.TownReason(s) == "LW_SiegeAlert_Followed", "a siege alert has another reason for a town of a followed faction");
        Stage(x.from);
        var far = Told(() => Begin(x, x.from, TownThreatKind.Mechanoids));
        string text = far.letters.Count == 1 ? far.letters[0].Text.Resolve().StripTags() : "";
        Expect(id, text.Contains($", a town of {x.attacker.Name}, whom you follow".StripTags()) && !text.Contains("LW_SiegeAlert_Followed".Translate().Resolve()), $"with only the faction followed: {Show(far)}, '{text}'");
        x.comp.lw_townThreats = null;
        Follow(x, FollowKind.Town, s.ID, s.Label);
        Is("a followed town of a followed faction", s, "LW_SiegeAlert_Followed", true);
        Follows.Toggle(FollowKind.Town, s.ID, s.Label);
        Follows.Toggle(FollowKind.Faction, x.attacker.loadID, x.attacker.Name);
        Follow(x, FollowKind.Town, x.t.parent.ID, x.t.Settlement.Label);
        Is("an enemy's town that is followed", x.t.Settlement, null, true);
        Is("no town", null, null, false);
        Hold(x, s);
        Is("a held town far away", s, "LW_Threat_Held", true);
        Expect(id, Sieges.AlertReason(s, x.enemy) == null, "a march on a held town is announced as a siege alert too");
    }

    // ---- The first sign ------------------------------------------------------------------------------------------

    private static void LetterCase(X x, TownThreatKind kind)
    {
        string id = $"letter-{kind}";
        Settlement s = Friend(x);
        MarketPrices(x, true);
        (ulong, int) before = RandState();
        TownThreat r = null;
        var told = Told(() => r = Begin(x, x.from, kind));
        Expect(id, RandState() == before, "the news moved the game's random numbers");
        Expect(id, told.letters.Count == 1 && told.messages.Count == 0, $"the first sign gave {Show(told)}, not one letter");
        if (told.letters.Count == 0) return;
        ChoiceLetter letter = told.letters[0];
        string label = letter.Label.Resolve().StripTags(), text = letter.Text.Resolve().StripTags();
        Expect(id, letter.def == LetterDefOf.NegativeEvent && letter.lookTargets.PrimaryTarget.WorldObject == s, $"the letter is a {letter.def.defName} and leads to {letter.lookTargets.PrimaryTarget}");
        Expect(id, label == ThreatNews.Headline(r, s).StripTags(), $"its title is '{label}'");
        string warning = OpenMatters.Left(r.fightTick - r.startTick), fight = OpenMatters.Left(r.endTick - r.fightTick), reason = "LW_SiegeAlert_Friend".Translate(x.attacker.Name.Named("DEFENDER")).Resolve().StripTags();
        string stake = "LW_Threat_Stake".Translate().Resolve(), sell = "LW_Threat_SellFood".Translate().Resolve();
        foreach (string part in new[] { s.Label, warning, fight, reason, stake, sell }) Expect(id, text.Contains(part), $"the letter does not say '{part}': {text}");
        if (kind == TownThreatKind.Manhunters)
            Expect(id, label.Contains(DefDatabase<PawnKindDef>.GetNamed(r.animal).GetLabelPlural(), StringComparison.OrdinalIgnoreCase), $"'{label}' does not name the {r.animal}");
        Expect(id, char.IsUpper(label[0]) && char.IsUpper(text[0]), "a sentence starts with a small letter");
        Log.Message($"{T}{id}: {label} | {text.Replace("\n", " ")}");
        War against = StandAgainst(x, s.Faction);
        text = ThreatNews.Letter(r, s, "LW_SiegeAlert_Friend").text;
        Expect(id, text.Contains(stake) && !text.Contains(sell) && ThreatNews.Offer(r, s, Now, brief: false) == null && ThreatNews.Offer(r, s, Now, brief: true) == null,
            $"the colony stands against the town in a war, and the letter still sends it there: {text}");
        x.comp.wars.Remove(against);
        Expect(id, ThreatNews.Letter(r, s, "LW_SiegeAlert_Friend").text.Contains(sell), "after the step back the letter does not name the food");
        LivingWorldMod.Stored.marketPrices = false;
        text = ThreatNews.Letter(r, s, "LW_SiegeAlert_Friend").text;
        Expect(id, text.Contains(stake) && !text.Contains(sell), $"with market prices off the letter still promises a better price for food: {text}");
    }

    /// <summary>One letter on the first day whatever starts, one line for the next, and a letter again on the next day.</summary>
    private static void OneLetter(X x)
    {
        const string id = "one-letter";
        Settlement s = Friend(x);
        var signs = new List<bool>();
        ThreatNews.TestSign = (_, _, letter) => signs.Add(letter);
        var first = Told(() => Begin(x, x.from, TownThreatKind.Mechanoids));
        Expect(id, first.letters.Count == 1 && first.messages.Count == 0, $"the first threat gave {Show(first)}");
        var ids = new HashSet<string>();
        for (int n = 2; n <= 3; n++)
        {
            x.comp.lw_townThreats = null;
            TownThreat r = null;
            var next = Told(() => r = Begin(x, x.from, n == 2 ? TownThreatKind.Mechanoids : TownThreatKind.Manhunters));
            string line = $"{ThreatNews.Headline(r, s)}: {ThreatNews.State(r, r.startTick)}.".StripTags();
            Expect(id, next.letters.Count == 0 && next.messages.Count == 1, $"threat {n} of the day gave {Show(next)}, not one line");
            if (next.messages.Count != 1) continue;
            Message m = next.messages[0];
            Expect(id, m.def == MessageTypeDefOf.SilentInput && m.text.StripTags() == line, $"the line is a {m.def.defName}: '{m.text}', not '{line}'");
            Expect(id, ids.Add(m.GetUniqueLoadID()), "two lines have the same id");
            Log.Message($"{T}{id}: {m.text}");
        }
        int now = Now;
        x.Undo(() => Find.TickManager.DebugSetTicksGame(now));
        Find.TickManager.DebugSetTicksGame(now + Day);
        x.comp.lw_townThreats = null;
        var tomorrow = Told(() => Begin(x, x.from, TownThreatKind.Mechanoids));
        Expect(id, tomorrow.letters.Count == 1 && tomorrow.messages.Count == 0, $"on the next day the threat gave {Show(tomorrow)}");
        Expect(id, signs.SequenceEqual([true, false, false, true]), $"the signs were told as {string.Join(", ", signs)}");
    }

    /// <summary>The camp's notice, the threat's letter and the siege alerts of a day are four at most, whichever comes first.</summary>
    private static void FourAlerts(X x)
    {
        const string id = "four-alerts";
        Friend(x);
        Expect(id, Tuning.T.siegeAlertMaxPerDay == 4, $"the day has {Tuning.T.siegeAlertMaxPerDay} alerts, not 4");
        LivingWorldMod.Stored.maxParties = 120;
        List<CompSettlementLife> targets = x.comp.activeSettlements.Where(s => s.Settlement.Faction is { } f && !f.HostileTo(Faction.OfPlayer) && Tributaries.HeldFor(s.Settlement) == null
                && !Follows.Is(FollowKind.Town, s.parent.ID) && Military.CanLaunchBand(x.enemy, x.t, s))
            .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(x.t.Settlement.Tile, s.Settlement.Tile)).Take(5).ToList();
        if (targets.Count < 5) throw new InvalidOperationException($"the enemy can march on {targets.Count} towns, five are needed");
        foreach (CompSettlementLife s in targets) Follow(x, FollowKind.Town, s.parent.ID, s.Settlement.Label);

        int March()
        {
            int alerts = Sieges.StatAlerts;
            foreach (CompSettlementLife target in targets)
            {
                x.t.garrison = 5000f;
                if (Military.LaunchBand(x.comp, x.comp.StateFor(x.enemy), x.t, target, 150f).party == null) throw new InvalidOperationException($"no band could be launched at {target.Settlement.Label}");
            }
            return Sieges.StatAlerts - alerts;
        }

        int Threat()
        {
            x.comp.lw_townThreats = null;
            var told = Told(() => Begin(x, x.from, TownThreatKind.Mechanoids));
            Expect(id, told.letters.Count + told.messages.Count == 1, $"a threat gave {Show(told)}");
            return told.letters.Count;
        }

        int today = GenDate.DaysPassed;
        bool camp = Sieges.TakeCampMessageSlot(today);
        int letters = Threat(), alerts = March();
        Expect(id, camp && letters == 1 && alerts == 2, $"a camp's notice ({camp}) and a threat ({letters} letters) left room for {alerts} siege alerts, not 2");
        Expect(id, Threat() == 0, "a second threat of the day gave a letter");

        Sieges.ResetStatics();
        letters = Threat();
        camp = Sieges.TakeCampMessageSlot(today);
        Expect(id, letters == 1 && camp, "after a threat's letter the camp's notice is lost");
        Expect(id, March() == 2, "with the threat's letter first the day has another number of alerts");

        Sieges.ResetStatics();
        alerts = March();
        Expect(id, alerts == 4, $"five marches gave {alerts} alerts, not 4");
        Expect(id, Threat() == 0, "a letter came past the day's four alerts");
        Expect(id, !Sieges.TakeCampMessageSlot(today), "a camp's notice came past the day's four alerts");

        Sieges.ResetStatics();
        Expect(id, Threat() == 1 && Threat() == 0 && Threat() == 0, "three threats in a day gave more or less than one letter");
        Expect(id, March() == 3, "two threats told in one line took alerts from the sieges");
    }

    /// <summary>The camp's notice, the threat's letter and two siege alerts: the day of the halfway save has no alert left.</summary>
    private static void UseUpAlerts()
    {
        Sieges.ResetStatics();
        alertsSavedDay = GenDate.DaysPassed;
        Expect("alerts-reload", Sieges.TakeCampMessageSlot(alertsSavedDay) && Sieges.TakeThreatLetterSlot(alertsSavedDay), "the day had no slot for a camp's notice and a letter");
        LivingWorldComponent.Instance.alertsToday = Tuning.T.siegeAlertMaxPerDay;
    }

    /// <summary>A reload on the same day opens no fifth alert, neither by the count nor by the day of the last notice and letter; the next day opens as ever.</summary>
    private static void AlertsAfterReload()
    {
        const string id = "alerts-reload";
        alertsReloaded = true;
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Expect(id, GenDate.DaysPassed == alertsSavedDay, $"the save of day {alertsSavedDay} came back on day {GenDate.DaysPassed}");
        Expect(id, comp.alertDay == alertsSavedDay && comp.alertsToday == Tuning.T.siegeAlertMaxPerDay, $"{comp.alertsToday} alerts of day {comp.alertDay} came back");
        (int camp, int letter) = (comp.campMessageDay, comp.threatLetterDay);
        (comp.campMessageDay, comp.threatLetterDay) = (-1, -1);
        Expect(id, !Sieges.TakeCampMessageSlot(alertsSavedDay) && !Sieges.TakeThreatLetterSlot(alertsSavedDay), "a fifth alert came after the reload");
        (comp.campMessageDay, comp.threatLetterDay, comp.alertsToday) = (camp, letter, 0);
        Expect(id, !Sieges.TakeCampMessageSlot(alertsSavedDay) && !Sieges.TakeThreatLetterSlot(alertsSavedDay), "a second notice or letter of the day came after the reload");
        Expect(id, Sieges.TakeCampMessageSlot(alertsSavedDay + 1) && Sieges.TakeThreatLetterSlot(alertsSavedDay + 1) && comp.alertsToday == 2, "the next day does not open with a notice and a letter");
        Sieges.ResetStatics();
    }

    /// <summary>Who once was of the colony and lives in the town now is named in the letter; who lives in another town, or with notable people switched off, is not.</summary>
    private static void FormerCase(X x)
    {
        const string id = "former";
        Settlement s = Friend(x);
        bool figures = LivingWorldMod.Stored.figures;
        x.Undo(() => LivingWorldMod.Stored.figures = figures);
        LivingWorldMod.Stored.figures = true;
        TownThreat r = Plant(x.comp, x.from, TownThreatKind.Mechanoids, Now, won: true);
        string Text() => ThreatNews.Letter(r, s, "LW_SiegeAlert_Friend").text.StripTags();
        Pawn Settler(Settlement home)
        {
            Pawn p = TestPeople.New(PawnKindDefOf.Colonist, home.Faction);
            Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.KeepForever);
            x.Undo(() =>
            {
                x.comp.figures.RemoveAll(f => f.pawn == p);
                Figures.ResetCache();
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
            });
            if (Figures.RegisterFormer(p, home) == null) throw new InvalidOperationException($"{p.LabelShort} is not remembered");
            return p;
        }

        Pawn other = Settler(x.t.Settlement);
        string none = Text();
        Expect(id, !none.Contains("former colonist") && !none.Contains(other.LabelShort), $"nobody of the colony lives there, and the letter says '{none}'");
        Pawn one = Settler(s);
        string text = Text();
        Expect(id, text.Contains($"Your former colonist {one.LabelShort} lives there."), $"{one.LabelShort} lives there, and the letter says '{text}'");
        Log.Message($"{T}{id}: {text.Replace("\n", " ")}");
        Pawn two = Settler(s);
        text = Text();
        Expect(id, text.Contains("Your former colonists ") && text.Contains(one.LabelShort) && text.Contains(two.LabelShort), $"{one.LabelShort} and {two.LabelShort} live there, and the letter says '{text}'");
        LivingWorldMod.Stored.figures = false;
        Expect(id, Text() == none, "with notable people switched off the letter names somebody");
    }

    private static void HeldCase(X x)
    {
        const string id = "held";
        Stage(x.from);
        Standing(x, 0);
        Range(Nowhere);
        var stranger = Told(() => Begin(x, x.from, TownThreatKind.Mechanoids));
        Expect(id, stranger.letters.Count + stranger.messages.Count == 0, $"a neutral town far away gave {Show(stranger)}");
        x.comp.lw_townThreats = null;
        Hold(x, x.from.Settlement);
        var told = Told(() => Begin(x, x.from, TownThreatKind.Mechanoids));
        Expect(id, told.letters.Count == 1 && told.messages.Count == 0 && told.letters[0].Text.Resolve().StripTags().Contains("LW_Threat_Held".Translate().Resolve()), $"a held town gave {Show(told)}, or the letter does not say it is held");
        Expect(id, OpenMatters.Build(Now, includeStock: false).Count(m => m.kind == MatterKind.Threat) == 1, "the held town's threat is no open matter");
    }

    /// <summary>An enemy's town near home that is even followed: the mark and the row, and not a word sent from the first sign to the end.</summary>
    private static void HostileCase(X x)
    {
        const string id = "hostile";
        Range(Everywhere);
        Follow(x, FollowKind.Town, x.t.parent.ID, x.t.Settlement.Label);
        foreach (bool won in new[] { false, true })
        {
            Stage(x.t);
            var told = Told(() =>
            {
                Begin(x, x.t, TownThreatKind.Mechanoids);
                x.comp.lw_townThreats = null;
                TownThreat r = Plant(x.comp, x.t, TownThreatKind.Mechanoids, Now, won);
                ThreatNews.Notify_Started(r, x.t);
                Expect(id, ThreatNews.ShownNow().Any(s => s.threat == r) && OpenMatters.Build(Now, includeStock: false).Any(m => m.kind == MatterKind.Threat && m.sortId == r.id), "the followed enemy town has no mark or no row");
                Drive(x.comp, Now);
            });
            Expect(id, x.ended == (won ? "won" : "lost"), $"it ended as '{x.ended}'");
            Expect(id, told.letters.Count + told.messages.Count == 0, $"an enemy's town gave {Show(told)}");
        }
    }

    /// <summary>A second home beside the friend's town, listed after the first: the threat is told, once; a siege alert still knows the first home only.</summary>
    private static void TwoHomes(X x)
    {
        const string id = "two-homes";
        Settlement s = Friend(x);
        Map home = Neighbourhood.Home ?? throw new InvalidOperationException("no home");
        var tiles = new List<PlanetTile> { s.Tile };
        PlanetTile free = PlanetTile.Invalid;
        for (int i = 0; i < tiles.Count && i < 40 && !free.Valid; i++)
        {
            var beside = new List<PlanetTile>();
            s.Tile.Layer.GetTileNeighbors(tiles[i], beside);
            foreach (PlanetTile t in beside)
            {
                if (tiles.Contains(t)) continue;
                tiles.Add(t);
                if (!free.Valid && !Find.World.Impassable(t) && !Find.WorldObjects.AnyWorldObjectAt(t)) free = t;
            }
        }
        if (!free.Valid) throw new InvalidOperationException("no free tile beside the town");
        float range = Find.WorldGrid.ApproxDistanceInTiles(free, s.Tile) + 0.5f, alertRange = Tuning.T.siegeAlertRange;
        if (Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile) <= range) throw new InvalidOperationException("the town lies beside the first home");
        Range(range);
        x.Undo(() => Tuning.T.siegeAlertRange = alertRange);
        Tuning.T.siegeAlertRange = range;
        Expect(id, ThreatNews.Reason(s) == null, "with one home, far away, the town concerns the colony");
        var parent = (Settlement)WorldObjectMaker.MakeWorldObject(free.LayerDef.SettlementWorldObjectDef);
        parent.Tile = free;
        parent.SetFaction(Faction.OfPlayer);
        parent.Name = "Second colony";
        Find.WorldObjects.Add(parent);
        try
        {
            Map second = MapGenerator.GenerateMap(new IntVec3(80, 1, 80), parent, new MapGeneratorDef { genSteps = new List<GenStepDef>() }, extraInitBeforeContentGen: m =>
            {
                foreach (IntVec3 cell in m.AllCells) m.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
            });
            LongEventDrain.Drain("threats-ping"); // the burst has no frames; pump what the map queued
            Expect(id, Neighbourhood.Home == home && Neighbourhood.OnSurface(second), "the second home is no home, or the first one");
            Expect(id, ThreatNews.Reason(s) == "LW_SiegeAlert_Friend" && ThreatNews.Shown(s), "a friend's town beside the second home is no concern");
            Expect(id, Sieges.AlertReason(s, x.enemy) == null, "a siege alert counts from the second home now");
            var told = Told(() => Begin(x, x.from, TownThreatKind.Mechanoids));
            Expect(id, told.letters.Count == 1 && told.messages.Count == 0, $"beside the second home a threat gave {Show(told)}");
            x.comp.lw_townThreats = null;
            Sieges.ResetStatics();
            Range(Everywhere);
            told = Told(() => Begin(x, x.from, TownThreatKind.Mechanoids));
            Expect(id, told.letters.Count == 1 && told.messages.Count == 0, $"near both homes a threat gave {Show(told)}");
        }
        finally
        {
            if (parent.HasMap) Current.Game.DeinitAndRemoveMap(parent.Map, notifyPlayer: false);
            if (parent.Spawned) parent.Destroy();
        }
        Range(range);
        Expect(id, ThreatNews.Reason(s) == null, "without the second home the town still concerns the colony");
    }

    // ---- The end -------------------------------------------------------------------------------------------------

    /// <summary>Between the first sign and the end nothing is sent; then one line, and none when the setting is turned off.</summary>
    private static void EndCase(X x)
    {
        const string id = "end";
        Settlement s = Friend(x);
        foreach (TownThreatKind kind in AllKinds)
            foreach (bool won in new[] { true, false })
            {
                Stage(x.from);
                x.from.stock[LWDefOf.LW_Food.index] = 1000000f; // plenty: the price stays out of it
                TownThreat r = Plant(x.comp, x.from, kind, Now, won);
                r.told = true;
                int fight = r.endTick - Hour;
                var during = Told(() =>
                {
                    for (int tick = Now; tick <= fight; tick += Hour) TownThreats.HourlyStep(x.comp, tick);
                });
                Expect(id, r.phase == TownThreatPhase.Fight && during.letters.Count + during.messages.Count == 0, $"{kind}: before the end came {Show(during)}");
                var after = Told(() => Drive(x.comp, r.endTick));
                string text = ThreatNews.Result(r, x.from, won);
                Expect(id, x.ended == (won ? "won" : "lost") && Says(after, text, won ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.NegativeEvent, s), $"{kind}, {x.ended}: {Show(after)}");
                Log.Message($"{T}{id}: {text.StripTags()}");
            }
        Plant(x.comp, x.from, TownThreatKind.Insects, Now - 60 * Hour, won: false).told = true;
        LivingWorldMod.Stored.townThreats = false;
        var none = Told(() => TownThreats.ReconcileLoadedWorld(x.comp));
        Expect(id, x.ended == "off" && none.letters.Count + none.messages.Count == 0, $"with the setting off ({x.ended}) came {Show(none)}");
    }

    /// <summary>The end says what the town lost, as the town shows it: the people by number, the soldiers and the food as a share of what it had. A victory says it only when it was dear.</summary>
    private static void EndCost(X x)
    {
        const string id = "end-cost";
        Friend(x);
        CommodityDef food = LWDefOf.LW_Food;
        foreach (TownThreatKind kind in AllKinds)
        {
            Stage(x.from);
            (float people, float soldiers, float stores) = (x.from.population, x.from.garrison, x.from.stock[food.index]);
            Plant(x.comp, x.from, kind, Now, won: false).told = true;
            var told = Told(() => Drive(x.comp, Now));
            string text = string.Join(" ", told.messages.Select(m => m.text.StripTags()));
            foreach (string part in new[]
                {
                    CountLabel.Of("LW_Count_People", Mathf.RoundToInt(people - x.from.population)),
                    "LW_Threat_Soldiers".Translate((1f - x.from.garrison / soldiers).ToStringPercent().Named("SHARE")).Resolve(),
                    "LW_Threat_Food".Translate((1f - x.from.stock[food.index] / stores).ToStringPercent().Named("SHARE")).Resolve(),
                })
                Expect(id, text.Contains(part), $"{kind}: the town lost {part}, and the message is '{text}'");
        }

        var end = new TownThreat { kind = TownThreatKind.Mechanoids, garrison = 100f, tookGarrison = 15f, tookPeople = 1f };
        string cheap = ThreatNews.Result(end, x.from, won: true);
        end.tookGarrison = 22f;
        string dear = ThreatNews.Result(end, x.from, won: true);
        Expect(id, !cheap.Any(char.IsDigit) && dear.Contains("22%") && dear.Contains(CountLabel.Of("LW_Count_People", 1)) && !dear.Contains("LW_Threat_Food".Translate("0%".Named("SHARE")).Resolve()),
            $"a victory for 15% of the soldiers is told as '{cheap}', one for 22% as '{dear}'");
        end = new TownThreat { kind = TownThreatKind.Mechanoids };
        string nothing = ThreatNews.Result(end, x.from, won: false);
        Expect(id, ThreatNews.Losses(end) == null && !nothing.Any(char.IsDigit), $"a town with nothing to lose: '{nothing}'");
        Log.Message($"{T}{id}: {dear}");
    }

    /// <summary>A lost fight at a held town says that the next tribute is smaller when it is, and not after a victory or while no tribute is asked.</summary>
    private static void EndTribute(X x)
    {
        const string id = "end-tribute";
        Friend(x);
        Hold(x, x.from.Settlement);
        TributaryRecord held = Tributaries.HeldFor(x.from.Settlement);
        FactionState client = x.comp.StateFor(x.attacker);
        float treasury = client.treasury;
        x.Undo(() => client.treasury = treasury);
        client.treasury = 1000000f;
        string clause = "LW_Threat_Tribute".Translate().Resolve();
        foreach ((bool won, TributeRate rate) in new[] { (false, TributeRate.Normal), (true, TributeRate.Normal), (false, TributeRate.Suspended) })
        {
            Stage(x.from);
            x.from.stock[LWDefOf.LW_Food.index] = 1000000f;
            held.rate = rate;
            int before = Tributaries.EstimateNextPayment(held, out GoodsPick _);
            Plant(x.comp, x.from, TownThreatKind.Mechanoids, Now, won).told = true;
            var told = Told(() => Drive(x.comp, Now));
            int after = Tributaries.EstimateNextPayment(held, out GoodsPick _);
            string text = string.Join(" ", told.messages.Select(m => m.text.StripTags()));
            bool says = text.Contains(clause), wanted = !won && rate == TributeRate.Normal;
            Expect(id, says == wanted && (!wanted || after < before), $"{x.ended}, {rate}: the next tribute goes from {before} to {after}, and the message is '{text}'");
            Log.Message($"{T}{id}: {rate}, {before} to {after}: {text}");
        }
    }

    /// <summary>The colony attacks the town: the threat is gone, and that is told in one line to who heard of it or saw its mark, of an enemy's town too, and to nobody else.</summary>
    private static void EndAttacked(X x)
    {
        const string id = "end-attacked";
        Friend(x);
        foreach ((CompSettlementLife town, bool told, float range, bool says) in new[] { (x.from, true, Nowhere, true), (x.from, false, Nowhere, false), (x.from, false, Everywhere, true), (x.t, false, Everywhere, true), (x.t, false, Nowhere, false) })
            foreach (bool fight in new[] { false, true })
            {
                Stage(town);
                Range(range);
                TownThreat r = Plant(x.comp, town, TownThreatKind.Insects, fight ? Now - 60 * Hour : Now, won: false);
                r.told = told;
                TownThreats.HourlyStep(x.comp, Now);
                var gone = Told(() => TownThreats.Settle(x.comp, town.Settlement, Now));
                string text = "LW_Threat_Gone".Translate("LW_Threat_Insects".Translate().Resolve().Named("ATTACKERS"), town.Settlement.Label.Named("TOWN")).Resolve();
                Expect(id, x.ended == "attacked" && r.phase == (fight ? TownThreatPhase.Fight : TownThreatPhase.Warning) && (says ? Says(gone, text, MessageTypeDefOf.NeutralEvent, town.Settlement) : gone.letters.Count + gone.messages.Count == 0),
                    $"{town.Settlement.Label} attacked in the {r.phase} ({x.ended}), {(told ? "" : "not ")}told of the sign, near is {range}: {Show(gone)}");
            }
    }

    /// <summary>The end is told of the towns whose first sign was told, and of no other: not by who holds them when the fight ends, except that nothing is said of an enemy's town.</summary>
    private static void EndOwner(X x)
    {
        const string id = "end-owner";
        Settlement s = Friend(x), t = x.t.Settlement;
        TownThreat r = null;
        var sign = Told(() => r = Begin(x, x.from, TownThreatKind.Mechanoids));
        Expect(id, r.told && sign.letters.Count == 1, $"a friend's town: {Show(sign)}, and the threat is {(r.told ? "" : "not ")}marked as told");
        Standing(x, 0);
        Range(Nowhere);
        Expect(id, ThreatNews.Reason(s) == null, "the town still concerns the colony: the case shows nothing");
        var end = Told(() => Drive(x.comp, Now));
        Expect(id, x.ended is "won" or "lost" && Says(end, ThreatNews.Result(r, x.from, x.ended == "won"), x.ended == "won" ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.NegativeEvent, s), $"told of the sign, and the owner no friend at the end ({x.ended}): {Show(end)}");

        Stage(x.from);
        Plant(x.comp, x.from, TownThreatKind.Mechanoids, Now, won: false).told = true;
        s.SetFaction(x.enemy);
        x.Undo(() => s.SetFaction(x.attacker));
        end = Told(() => Drive(x.comp, Now));
        Expect(id, x.ended == "lost" && end.letters.Count + end.messages.Count == 0, $"told of the sign, and an enemy's town at the end ({x.ended}): {Show(end)}");

        Standing(x, 60);
        Range(Everywhere);
        sign = Told(() => r = Begin(x, x.t, TownThreatKind.Mechanoids));
        Expect(id, !r.told && sign.letters.Count + sign.messages.Count == 0, $"an enemy's town: {Show(sign)}, and the threat is {(r.told ? "" : "not ")}marked as told");
        t.SetFaction(x.attacker);
        x.Undo(() => t.SetFaction(x.enemy));
        Expect(id, ThreatNews.Reason(t) != null, "the town is no concern of the colony after it changed hands: the case shows nothing");
        end = Told(() => Drive(x.comp, Now));
        Expect(id, x.ended is "won" or "lost" && end.letters.Count + end.messages.Count == 0, $"never told of the sign, and a friend's town at the end ({x.ended}): {Show(end)}");
    }

    /// <summary>
    /// What the player gets for food is told when the food that was lost raised it above the usual price, and never with market prices off. The town makes half of what it eats, so that its
    /// price can be high. The dead eat nothing: until the town's next day, which makes less too, the price may even be lower than before the fight.
    /// </summary>
    private static void FoodPrice(X x)
    {
        const string id = "food-price";
        Friend(x);
        CommodityDef grain = LWDefOf.LW_Food;
        MarketPrices(x, true);
        Stage(x.from);
        float[] produced = x.from.producedDaily;
        x.Undo(() => x.from.producedDaily = produced);
        x.from.producedDaily = produced == null ? new float[Commodities.Count] : (float[])produced.Clone();
        x.from.producedDaily[grain.index] = 0.5f * x.from.DailyConsumption(grain);
        int named = 0, silent = 0;
        float scarce = 0f;
        foreach (float food in new[] { 1000000f, 2000f, 1000f, 500f, 250f, 120f, 60f })
        {
            Stage(x.from);
            x.from.stock[grain.index] = food;
            Plant(x.comp, x.from, TownThreatKind.Insects, Now, won: false).told = true;
            var told = Told(() => Drive(x.comp, Now));
            float after = MarketTrade.PlayerFactorAt(x.from, grain, playerBuys: false), left = x.from.stock[grain.index];
            x.from.stock[grain.index] = food;
            float before = MarketTrade.PlayerFactorAt(x.from, grain, playerBuys: false);
            x.from.stock[grain.index] = left;
            Expect(id, left < food && after >= before, FormattableString.Invariant($"of {food:F0} food {left:F0} are left, and the price went from {before:F2} to {after:F2}"));
            string price = "LW_Threat_FoodPrice".Translate(after.ToString("F1").Named("FACTOR")).Resolve().StripTags(), text = string.Join(" ", told.messages.Select(m => m.text.StripTags()));
            bool says = text.Contains(price), dear = after > 1.05f && after.ToString("F1") != before.ToString("F1");
            Expect(id, says == dear && (says || !text.Contains('×')), FormattableString.Invariant($"with {food:F0} food the price went from {before:F2} to {after:F2} and the message is '{text}'"));
            Log.Message(FormattableString.Invariant($"{T}{id}: {food:F0} food, {before:F2} to {after:F2}: {text}"));
            if (says)
            {
                named++;
                scarce = food;
            }
            else silent++;
        }
        Expect(id, named > 0 && silent > 0, $"the price was told {named} times and left out {silent} times: one of the two was never tried");

        War against = StandAgainst(x, x.from.Settlement.Faction);
        Stage(x.from);
        x.from.stock[grain.index] = scarce;
        Plant(x.comp, x.from, TownThreatKind.Insects, Now, won: false).told = true;
        var shut = Told(() => Drive(x.comp, Now));
        Expect(id, x.ended == "lost" && shut.messages.Count > 0 && !shut.messages.Any(m => m.text.Contains('×')), $"the town is shut to the colony by the side it took, {x.ended}: {Show(shut)}");
        x.comp.wars.Remove(against);

        LivingWorldMod.Stored.marketPrices = false;
        Stage(x.from);
        x.from.stock[grain.index] = scarce;
        Plant(x.comp, x.from, TownThreatKind.Insects, Now, won: false).told = true;
        var off = Told(() => Drive(x.comp, Now));
        Expect(id, x.ended == "lost" && off.messages.Count > 0 && !off.messages.Any(m => m.text.Contains('×')), $"with market prices off, {x.ended}: {Show(off)}");
    }

    // ---- The words -----------------------------------------------------------------------------------------------

    /// <summary>In the warning and in the fight the row, the tab and the mark's tooltip say what the letter's title and the line said.</summary>
    private static void SameWords(X x)
    {
        const string id = "same-words";
        Settlement s = Friend(x);
        Expect(id, Enum.GetValues(typeof(MatterKind)).Cast<MatterKind>().Max() == MatterKind.Threat, "the new kind of open matter is not the last");
        foreach (TownThreatKind kind in AllKinds)
        {
            x.comp.lw_townThreats = null;
            Stage(x.from);
            TownThreat r = Plant(x.comp, x.from, kind, Now, won: true);
            Same("the warning", r.fightTick);
            string warned = ThreatNews.Headline(r, s);
            (r.startTick, r.fightTick, r.endTick) = (r.startTick - (r.fightTick - Now), Now, r.endTick - (r.fightTick - Now));
            TownThreats.HourlyStep(x.comp, Now);
            Same("the fight", r.endTick);
            int left = 100, half = (r.fightTick + r.endTick) / 2;
            for (int tick = Now; tick <= r.endTick; tick += Hour)
            {
                int then = ThreatNews.DefenceLeft(r, tick);
                Expect(id, then <= left, $"{kind}: the defence rose from {left}% to {then}% in the fight");
                left = then;
            }
            int middle = ThreatNews.DefenceLeft(r, half);
            Expect(id, left < middle && middle < 100 && ThreatNews.Line(r, x.from, half).Contains($"{middle}%"), $"{kind}: halfway the defence is {middle}%, at the end {left}%, and the line is '{ThreatNews.Line(r, x.from, half)}'");
            Expect(id, warned != ThreatNews.Headline(r, s), $"{kind}: the fight has the words of the warning");

            void Same(string when, int next)
            {
                string headline = ThreatNews.Headline(r, s), left = OpenMatters.Left(next - Now), strength = r.phase == TownThreatPhase.Fight ? "100%" : Mathf.Clamp01(TownMaps.RawStrength(x.from)).ToStringPercent();
                List<Matter> rows = OpenMatters.Build(Now, includeStock: false).Where(m => m.kind == MatterKind.Threat).ToList();
                Expect(id, rows.Count == 1, $"{kind}, {when}: {rows.Count} rows");
                if (rows.Count != 1) return;
                Expect(id, rows[0].what == headline && rows[0].dueTick == next, $"{kind}, {when}: the row says '{rows[0].what}' for tick {rows[0].dueTick}, not '{headline}' for {next}");
                Expect(id, rows[0].due.Contains(left) && rows[0].note.Contains(strength), $"{kind}, {when}: the row's second line '{rows[0].due}{rows[0].note}' is without {left} or {strength}");
                string note = ThreatNews.Note(r, x.from, Now), offer = ThreatNews.Offer(r, s, Now, brief: true);
                Expect(id, rows[0].note == note + (offer == null ? "" : " · " + offer) && (offer == null || kind == TownThreatKind.Manhunters), $"{kind}, {when}: the row's note '{rows[0].note}' is not '{note}' with the offer '{offer}'");
                Expect(id, ThreatNews.TownLine(x.from) == $"{headline}: {rows[0].due}{note}" && ThreatNews.Line(r, x.from, Now) == ThreatNews.TownLine(x.from), $"{kind}, {when}: the tab says '{ThreatNews.TownLine(x.from)}'");
                Expect(id, ThreatNews.Letter(r, s, "LW_Threat_Held").label == headline, $"{kind}, {when}: the letter's title is another");
                said.Add(ThreatNews.TownLine(x.from).StripTags());
                Log.Message($"{T}{id}: {ThreatNews.TownLine(x.from)}");
            }
        }
        Range(Nowhere);
        Expect(id, !ThreatNews.ShownNow().Any() && ThreatNews.TownLine(x.from) != null, "far away the town has a mark, or its own tab says nothing");
        Range(Everywhere);
        LivingWorldMod.Stored.townThreats = false;
        Expect(id, !ThreatNews.ShownNow().Any() && ThreatNews.TownLine(x.from) == null, "with the setting off the mark or the tab's line stays");
    }

    /// <summary>An open Region page follows a threat within the hour: the first sign, the attack, the end and the setting turned off, with no new hour and no new entry in the chronicle.</summary>
    private static void RegionPage(X x)
    {
        const string id = "region-page";
        Friend(x);
        int max = Tuning.T.regionMattersMax;
        x.Undo(() => Tuning.T.regionMattersMax = max);
        Tuning.T.regionMattersMax = 1000; // one page holds all
        var page = new Page_Region();
        int revision = x.comp.chronicle.Revision, now = Now;
        bool Refresh() => page.RefreshMatters(now, 0f, false, revision);
        int Rows() => page.matters.Count(m => m.kind == MatterKind.Threat);

        Refresh();
        Expect(id, !Refresh() && Rows() == 0, "the page is built again with nothing new, or has a row without a threat");
        TownThreat r = Plant(x.comp, x.from, TownThreatKind.Mechanoids, now, won: true);
        Expect(id, Refresh() && Rows() == 1, $"a new threat gives {Rows()} rows");
        (r.startTick, r.fightTick, r.endTick) = (r.startTick - (r.fightTick - now), now, r.endTick - (r.fightTick - now));
        Refresh();
        TownThreats.HourlyStep(x.comp, now);
        Expect(id, r.phase == TownThreatPhase.Fight && Refresh() && page.matters.Any(m => m.kind == MatterKind.Threat && m.what == ThreatNews.Headline(r, x.from.Settlement)), "the page still tells of the warning when the attack has begun");
        Expect(id, !Refresh(), "the page is built again while nothing changes");
        r.fightTick -= (r.endTick - r.fightTick) / 2; // hours of fighting, and the clock stands still
        Expect(id, Refresh() && ThreatNews.DefenceLeft(r, now) < 100 && page.matters.Any(m => m.kind == MatterKind.Threat && m.note.Contains($"{ThreatNews.DefenceLeft(r, now)}%")), "the row does not follow the defence");
        LivingWorldMod.Stored.townThreats = false;
        Expect(id, Refresh() && Rows() == 0, "the row stays with the setting off");
        LivingWorldMod.Stored.townThreats = true;
        Refresh();
        Expect(id, Rows() == 1, "the row does not come back with the setting");
        TownThreats.HourlyStep(x.comp, r.endTick);
        Expect(id, x.comp.lw_townThreats == null && Refresh() && Rows() == 0, "the row of a fight that has ended stays");
        Expect(id, x.comp.chronicle.Revision == revision, "the chronicle changed meanwhile: the case shows nothing");
    }

    /// <summary>A threat whose town is gone costs the open map no search of the world, tick after tick, until the hour drops it.</summary>
    private static void GoneTown(X x)
    {
        const string id = "gone-town";
        Friend(x);
        Plant(x.comp, x.from, TownThreatKind.Mechanoids, Now, won: true);
        Plant(x.comp, x.t, TownThreatKind.Mechanoids, Now, won: true).townId = int.MaxValue;
        Expect(id, ThreatNews.ShownNow().Count() == 1, $"{ThreatNews.ShownNow().Count()} threats are shown, not the one with a town");
        int now = Now, builds = LivingWorldComponent.ObjectIndexBuilds;
        x.Undo(() => Find.TickManager.DebugSetTicksGame(now));
        for (int i = 1; i <= 5; i++)
        {
            Find.TickManager.DebugSetTicksGame(now + i);
            Expect(id, ThreatNews.ShownNow().Count() == 1, "the threat with a town is shown no more");
        }
        Expect(id, LivingWorldComponent.ObjectIndexBuilds == builds, $"five looks built the index of all objects {LivingWorldComponent.ObjectIndexBuilds - builds} times");
    }

    private static void HistoryCase(X x)
    {
        const string id = "history";
        Settlement s = Friend(x);
        TownThreat r = Plant(x.comp, x.from, TownThreatKind.Mechanoids, Now, won: true);
        r.told = true;
        using (new HistoryScope(-Day))
        {
            Expect(id, ThreatNews.Reason(s) == null && !ThreatNews.ShownNow().Any(), "a threat in history concerns the colony");
            var told = Told(() =>
            {
                ThreatNews.Notify_Started(r, x.from);
                ThreatNews.Notify_Ended(r, x.from, "won");
            });
            Expect(id, told.letters.Count + told.messages.Count == 0, $"history gave {Show(told)}");
        }
        Expect(id, ThreatNews.Reason(s) != null, "after history the town is no concern");
    }

    /// <summary>
    /// The letter and the row say that the colony can help against animals, with a caravan's way against the end of the fight, or that none is likely to make it. Against insects and mechanoids
    /// nobody can come, and no text speaks of it. And none of the texts the cases were told is raw or broken.
    /// </summary>
    private static void OfferCase(X x)
    {
        const string id = "offer";
        Settlement s = Friend(x);
        x.Undo(() => CaravanEta.TestNoHome = CaravanEta.TestUnreachable = false);
        CaravanEta.Estimate way = CaravanEta.FromHome(s.Tile);
        if (!way.Valid || !way.reachable) throw new InvalidOperationException("no home of the colony can reach the town");
        var help = new Regex(@"\b(help\w*|join\w*|caravans?|rescue\w*|relie\w+|aid|assist\w*|reinforce\w*|your (people|colonists|fighters|soldiers))\b", RegexOptions.IgnoreCase);
        foreach (TownThreatKind kind in AllKinds)
        {
            x.comp.lw_townThreats = null;
            TownThreat r = Plant(x.comp, x.from, kind, Now, won: true);
            string Text()
            {
                string text = ThreatNews.Letter(r, s, "LW_Threat_Held").text.StripTags();
                said.Add(text);
                return text;
            }
            string Row() => OpenMatters.Build(Now, includeStock: false).Single(m => m.kind == MatterKind.Threat).note.StripTags();
            if (kind != TownThreatKind.Manhunters)
            {
                Expect(id, !help.IsMatch(Text()) && !help.IsMatch(Row()), $"{kind}: '{help.Match(Text() + Row()).Value}' in '{Text()}' or '{Row()}'");
                continue;
            }
            void Says(string when, string letter, string row)
            {
                string text = Text(), note = Row();
                Expect(id, ThreatMapChecks.Speaks(text, letter.Translate().RawText), $"{when}: the letter is without {letter}: '{text}'");
                Expect(id, row == null ? note == ThreatNews.Note(r, x.from, Now).StripTags() : ThreatMapChecks.Speaks(note, row.Translate().RawText), $"{when}: the row's note is '{note}', without {row ?? "an offer"} expected");
                Log.Message($"{T}{id}: {when}: {text.Replace("\n", " ")} | {note}");
                if (letter is not ("LW_Threat_Offer" or "LW_Threat_Offer_Late")) return;
                string home = way.home.Parent.Label, road = OpenMatters.Left(way.ticks), end = OpenMatters.Left(r.endTick - Now);
                Expect(id, text.Contains(home) && text.Contains(road) && text.Contains(end) && note.Contains(home) && note.Contains(road), $"{when}: {home}, {road} and {end} are not all in '{text}' and '{note}'");
            }
            r.endTick = Mathf.Max(r.fightTick + Hour, Now + way.ticks * 4);
            Says("in time", "LW_Threat_Offer", "LW_Matter_CaravanInTime");
            // Read in the fight itself: before it, the way may be shorter than the warning.
            (int fight, int endTick) = (r.fightTick, r.endTick);
            (r.attack, r.defence) = TownThreats.SidesAt(r, x.from, Now);
            (r.phase, r.fightTick, r.endTick) = (TownThreatPhase.Fight, Now, Now + Mathf.Max(1, way.ticks / 2));
            if (HelpMaps.Refusal(x.comp, s, Now) == null) Says("too late", "LW_Threat_Offer_Late", "LW_Matter_CaravanLate");
            else Expect(id, false, $"in the fight the town cannot be helped: '{HelpMaps.Refusal(x.comp, s, Now)}'");
            (r.phase, r.fightTick, r.endTick, r.attack, r.defence) = (TownThreatPhase.Warning, fight, endTick, 0f, 0f);
            CaravanEta.TestUnreachable = true;
            Says("no way over land", "LW_Threat_Offer_NoWay", "LW_Matter_CaravanNoWay");
            CaravanEta.TestUnreachable = false;
            CaravanEta.TestNoHome = true;
            Says("no home", "LW_Threat_Offer_NoHome", null);
            CaravanEta.TestNoHome = false;
            r.visited = true;
            Expect(id, ThreatNews.Offer(r, s, Now, brief: false) == null && ThreatNews.Offer(r, s, Now, brief: true) == null, "a town that was helped already is offered again");
        }
        List<string> keys = LanguageDatabase.activeLanguage.keyedReplacements.Keys.Where(k => k.StartsWith("LW_Threat_") || k.StartsWith("LW_Settings_TownThreats")).ToList();
        Expect(id, keys.Count >= 18, $"only {keys.Count} keys of the feature were found");
        Expect(id, said.Count >= 20, $"only {said.Count} texts were told");
        foreach (string text in said)
            Expect(id, !text.Contains('{') && !text.Contains('}') && !text.Contains("LW_") && !text.Contains(" ,") && !text.Contains("  "), $"a raw or broken text: '{text}'");
    }
}
