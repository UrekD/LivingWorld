using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using static System.FormattableString;

namespace LivingWorld.Testing;

/// <summary>
/// Plan threats-join (specs/town-threats.md, slice 3): what the colony's part in the fight is worth. The town's thanks and what they hang on, the one result and what it does to the abstract
/// fight, stray shots, the things of the fallen, the button, and the colony's former people among the defenders. Both sides stand stunned in most scenes, so that only what the scene does counts.
/// </summary>
internal static partial class ThreatMapChecks
{
    private static void JoinScenes(Action<string, Func<IEnumerable<int>>> Scene)
    {
        Scene("share", Share);
        Scene("button", Button);
        Scene("thanked", Thanked);
        Scene("untouched", Untouched);
        Scene("left", LeftCase);
        Scene("back", Back);
        Scene("too-late", TooLate);
        Scene("guard", GuardCase);
        Scene("lost", Lost);
        Scene("alone", Alone);
        Scene("stray", Stray);
        Scene("training", Training);
        Scene("training-shots", TrainingShots);
        Scene("entry", Entry);
        Scene("no-room", NoRoom);
        Scene("next-roll", NextRoll);
        Scene("entrance", Entrance);
        Scene("gear", Gear);
        Scene("owner-changed", OwnerChanged);
        Scene("attacked-inside", AttackedInside);
        Scene("switched", Switched);
        Scene("formers", FormersCase);
        Scene("kcsg", Kcsg);
    }

    // ---- What the scenes share -----------------------------------------------------------------------------------

    /// <summary>A map on which nothing happens by itself: no guns, and both sides stunned for a day.</summary>
    private static Map Still(float share, string animal = null)
    {
        Map map = Enter(share, animal: animal);
        Quiet(map);
        return map;
    }

    private static void Quiet(Map map)
    {
        // Guns the test takes away are not damage done to the town.
        Rec.buildings -= map.listerThings.GetThingsOfType<Building_Turret>().Count(g => g.Faction == Town.Faction && Rec.rect.Contains(g.Position));
        NoGuns(map);
        foreach (Pawn p in Standing(map, p => Attacks(p) || Defends(p))) p.stances.stunner.StunFor(GenDate.TicksPerDay, null, addBattleLog: false, showMote: false);
    }

    /// <summary>A blow by one of the colony's people; <paramref name="meant"/> is what they aimed at.</summary>
    private static void Strike(Pawn by, Thing target, float amount, DamageDef def = null, Thing meant = null) =>
        target.TakeDamage(new DamageInfo(def ?? DamageDefOf.Bullet, amount, 1f, -1f, by, intendedTarget: meant));

    private static void Mend(Pawn p)
    {
        foreach (Hediff h in p.health.hediffSet.hediffs.Where(h => h is Hediff_Injury).ToArray()) p.health.RemoveHediff(h);
    }

    /// <summary>The next news counts from now on; the game drops a message whose text is still on the screen.</summary>
    private static int Listen()
    {
        AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages").Clear();
        return Now;
    }

    /// <summary>All letters and messages since this tick, as the player finds them in the history.</summary>
    private static List<string> News(int since) => Find.Archive.ArchivablesListForReading.Where(a => a.CreatedTicksGame >= since)
        .Select(a => (a is ChoiceLetter l ? l.Label.Resolve() + "\n" + l.Text.Resolve() : a.ArchivedLabel).StripTags()).ToList();

    /// <summary>Every sentence of this text was in the news, whatever its names were; a long message is told in several.</summary>
    private static bool Told(int since, string key)
    {
        List<string> news = News(since);
        return key.Translate().RawText.Split(new[] { ". " }, StringSplitOptions.None).All(s => news.Exists(n => Speaks(n, s)));
    }

    /// <summary>The text has the words of this raw one, with any names in the places of its arguments. The game makes a capital of a letter behind a colon.</summary>
    internal static bool Speaks(string text, string raw) => Regex.IsMatch(text, Regex.Replace(Regex.Escape(raw), @"\\\{[A-Za-z0-9_]+\}", ".+"), RegexOptions.IgnoreCase);

    private static string Show(int since) => string.Join(" / ", News(since).Select(n => n.Replace("\n", " ")));

    /// <summary>A click on the button, and what it queued: the game runs that once its window has been drawn, and here nothing is drawn.</summary>
    private static void Click(Command_Action button)
    {
        button.action();
        FieldInfo current = AccessTools.Field(typeof(LongEventHandler), "currentEvent");
        for (int i = 0; i < 64 && LongEventHandler.AnyEventNowOrWaiting; i++)
        {
            if (current.GetValue(null) is { } queued) AccessTools.Field(queued.GetType(), "alreadyDisplayed").SetValue(queued, true);
            LongEventHandler.LongEventsUpdate(out _);
        }
    }

    private static int Chronicled(ChronicleEventDef def) => Comp.chronicle.entries.Count(e => e.def == def);

    private static (int saved, int held, int lost) Chronicled() =>
        (Chronicled(LWChronicleDefOf.LW_ColonySavedTown), Chronicled(LWChronicleDefOf.LW_ThreatHeld), Chronicled(LWChronicleDefOf.LW_ThreatLost));

    /// <summary>The colony struck once and has this share of the damage; the pack is dead and the town is held.</summary>
    private static IEnumerable<int> Win(float ours, float theirs)
    {
        Map map = HelpedMap;
        if (ours > 0f) Strike(Colonists(map).First(), Standing(map, Attacks).First(), 1f);
        yield return HelpMaps.CountInterval;
        (Rec.damageByColony, Rec.damageByTown) = (ours, theirs);
        Kill(map, Attacks);
        yield return 2 * HelpMaps.CountInterval;
        Expect(Rec.result == HelpResult.Held, $"with the pack dead it is {Rec.result}");
        Expect(Rec.damageByColony == ours && Rec.damageByTown == theirs, Invariant($"the damage counted went from {ours}/{theirs} to {Rec.damageByColony}/{Rec.damageByTown}"));
    }

    // ---- The scenes ----------------------------------------------------------------------------------------------

    /// <summary>The share that earns thanks, exact at its edge; for a town that was held, or whose soldiers fell (asked only when the attackers are beaten).</summary>
    private static IEnumerable<int> Share()
    {
        static HelpMap Of(float ours, float theirs, HelpResult result = HelpResult.Held) => new HelpMap { damageByColony = ours, damageByTown = theirs, result = result };
        Expect(HelpMaps.Earned(Of(10f, 40f)), "exactly the share is not enough");
        Expect(!HelpMaps.Earned(Of(9.99f, 40f)), "less than the share is enough");
        Expect(HelpMaps.Earned(Of(10f, 40f, HelpResult.Fallen)) && !HelpMaps.Earned(Of(9.99f, 40f, HelpResult.Fallen)), "after the town's soldiers fell it is another share");
        Expect(!HelpMaps.Earned(Of(0f, 0f)) && !HelpMaps.Earned(null), "somebody who did nothing is thanked");
        foreach (HelpResult result in new[] { HelpResult.Open, HelpResult.Left, HelpResult.Betrayed }) Expect(!HelpMaps.Earned(Of(50f, 10f, result)), $"{result} is thanked");
        yield return 1;
    }

    /// <summary>The button at the caravan: there for a pack or an open map, with the reason when it is refused, and nothing about it makes an enemy of the town.</summary>
    private static IEnumerable<int> Button()
    {
        StageTown();
        CompSettlementLife life = Life;
        Faction faction = Town.Faction;
        Caravan caravan = MakeCaravan(3);
        int goodwill = faction.PlayerGoodwill;
        float full = life.garrison;
        string Label(string key) => key.Translate(Town.Label.Named("TOWN")).Resolve();
        Command_Action Shown(Caravan c) => c.GetGizmos().OfType<Command_Action>().SingleOrDefault(g => g.defaultLabel == Label("LW_Help_Gizmo") || g.defaultLabel == Label("LW_Help_Gizmo_Open"));
        void Refused(string key, Action set, Action back)
        {
            set();
            try
            {
                Command_Action b = Shown(caravan);
                string why = b?.disabledReason;
                Expect(b is { Disabled: true } && why != null && Speaks(why, key.Translate().RawText) && !why.Contains("LW_") && !why.Contains("{"), $"{key}: the button is {(b == null ? "not there" : b.Disabled ? "off" : "on")} with '{why}'");
            }
            finally
            {
                back();
            }
        }
        Expect(Shown(caravan) == null, "a button at a town without a threat");
        TownThreat threat = Pack(-1f);
        threat.kind = TownThreatKind.Insects;
        Expect(Shown(caravan) == null, "a button against insects");
        threat.kind = TownThreatKind.Manhunters;
        Expect(Shown(caravan) is { Disabled: false } first && first.defaultLabel == Label("LW_Help_Gizmo"), $"the button of a town in its warning is off: '{Shown(caravan)?.disabledReason}'");
        Refused("LW_Help_No_Visited", () => threat.visited = true, () => threat.visited = false);
        Refused("LW_Help_No_Hostile", () => SetGoodwill(faction, -80, FactionRelationKind.Hostile), () => SetGoodwill(faction, 60));
        Refused("LW_Help_No_FewDefenders", () => life.garrison = 0f, () => life.garrison = full);
        WorldParty band = null;
        Refused("LW_Help_No_Siege", () => band = Camp(life), () => band?.Destroy());
        life.garrison = full;
        EnterCooldownComp cooldown = Town.GetComponent<EnterCooldownComp>();
        Refused("LW_Help_No_Cooldown", () => cooldown.Start(1f), cooldown.Stop);
        Expect(faction.PlayerGoodwill == goodwill && !faction.HostileTo(Faction.OfPlayer), $"looking at the button took the goodwill from {goodwill} to {faction.PlayerGoodwill}");
        yield return 1;

        Click(Shown(caravan));
        Map map = HelpedMap;
        Expect(map != null && Colonists(map).Count() == 3 && caravan.Destroyed, "the button did not lead the caravan in");
        if (map == null) yield break;
        Quiet(map);
        yield return HelpMaps.CountInterval;
        Expect(faction.PlayerGoodwill == goodwill && !faction.HostileTo(Faction.OfPlayer), $"going in took the goodwill from {goodwill} to {faction.PlayerGoodwill}");

        // One town at a time: at another the button names the one where the colony's people are.
        CompSettlementLife elsewhere = Comp.activeSettlements.Find(s => s.Active && s != life && s.Settlement is { HasMap: false } t && t.Faction is { IsPlayer: false } f && !f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction && TownThreats.Of(Comp, t.ID) == null);
        if (elsewhere == null || TownThreats.Start(Comp, elsewhere, TownThreatKind.Manhunters, Now, near: false) is not { } second) Expect(false, "no other town for a second threat");
        else
        {
            string why = HelpMaps.CannotJoin(Comp, MakeCaravan(1), elsewhere.Settlement);
            Expect(why != null && Speaks(why, "LW_Help_No_Slot".Translate().RawText) && why.Contains(Town.Label), $"a second town: '{why}'");
            Comp.lw_townThreats.Remove(second);
            Disband();
        }

        Caravan late = MakeCaravan(1);
        Expect(Shown(late) is { Disabled: false } join && join.defaultLabel == Label("LW_Help_Gizmo_Open"), $"no button to join those who are there: '{Shown(late)?.disabledReason}'");
        if (Shown(late) is { } follow) Click(follow);
        Expect(Colonists(map).Count() == 4 && late.Destroyed, "the second caravan did not get in by the button");
        foreach (int w in GoHome(HelpResult.Left)) yield return w;
    }

    /// <summary>Every line of the thanks: who gets them, how much, how often, and that the letter names the goodwill that was really given.</summary>
    private static IEnumerable<int> Thanked()
    {
        foreach ((string row, float ours, float theirs, int goodwill, int[] credits, string last, bool save) in new (string, float, float, int, int[], string, bool)[]
        {
            ("21 percent", 21f, 79f, 60, [], "LW_Help_Thanks_Goodwill", true),
            ("19 percent", 19f, 81f, 60, [], null, false),
            ("a spectator", 0f, 100f, 60, [], null, false),
            ("nearly full, the first thanks long ago", 50f, 50f, 95, [120, 1], "LW_Help_Thanks_Goodwill", false),
            ("full", 50f, 50f, 100, [], "LW_Help_Thanks_Full", false),
            ("a third time", 50f, 50f, 60, [119, 1], "LW_Help_Thanks_Enough", false),
        })
        {
            Map map = Still(0.5f);
            Faction faction = Town.Faction;
            List<int> people = Colonists(map).Select(p => p.thingIDNumber).ToList();
            foreach (int w in Win(ours, theirs)) yield return w;
            Expect(Rec.helpers.Count == (ours > 0f ? 1 : 0), $"{row}: {Rec.helpers.Count} colonists are held for helpers");
            int helper = Rec.helpers.FirstOrDefault();
            SetGoodwill(faction, goodwill);
            Comp.lw_threatCredits = credits.Length == 0 ? null : credits.Select(days => new ThreatCredit { factionId = faction.loadID, tick = Now - days * GenDate.TicksPerDay }).ToList();
            int since = Listen(), before = faction.PlayerGoodwill;
            float fame = Life.fame;
            (int saved, int held, int lost) = Chronicled();
            foreach (int w in GoHome(HelpResult.Held, save: save, then: ended =>
            {
                faction = Town.Faction; // of the loaded game
                int gain = faction.PlayerGoodwill - before;
                bool thanked = last != null, paid = thanked && last != "LW_Help_Thanks_Enough";
                Expect(ended == "won", $"{row}: the fight ended as '{ended}'");
                List<string> letters = News(since).Where(n => n.StartsWith("LW_Help_Thanks_Label".Translate(Town.Label.Named("TOWN")).Resolve().StripTags())).ToList();
                Expect(letters.Count == (thanked ? 1 : 0), $"{row}: {letters.Count} letters of thanks: {Show(since)}");
                if (letters.Count == 1)
                {
                    Expect(Speaks(letters[0], last.Translate().RawText), $"{row}: the letter does not end with {last}: {letters[0]}");
                    if (last == "LW_Help_Thanks_Goodwill") Expect(Regex.IsMatch(letters[0], Regex.Escape(": " + gain.ToStringWithSign() + ".")), $"{row}: goodwill changed by {gain}, and the letter says: {letters[0]}");
                }
                Expect(last == "LW_Help_Thanks_Goodwill" ? gain > 0 && (goodwill > 60 || gain >= Tuning.T.threatThanksGoodwill) : gain == 0, $"{row}: goodwill changed by {gain}");
                Expect(Mathf.Abs(Life.fame - fame - (paid ? Tuning.T.threatThanksFame : 0f)) < 0.02f, Invariant($"{row}: fame went from {fame:F2} to {Life.fame:F2}"));
                Expect((Comp.lw_threatCredits?.Count ?? 0) == (paid ? credits.Count(d => d < 120) + 1 : credits.Length), $"{row}: {Comp.lw_threatCredits?.Count ?? 0} thanks are remembered");
                Expect(Chronicled() == (saved + (thanked ? 1 : 0), held + (thanked ? 0 : 1), lost), $"{row}: the chronicle has {Chronicled()}, before it was {(saved, held, lost)}");
                string deed = "LW_Deed_SavedTown".Translate(Town.Label).Resolve();
                foreach (Pawn p in Find.WorldObjects.Caravans.SelectMany(c => c.PawnsListForReading).Where(p => people.Contains(p.thingIDNumber)))
                {
                    int deeds = Legends.Of(Comp, p).Count(d => d.text == deed);
                    Expect(deeds == (thanked && p.thingIDNumber == helper ? 1 : 0), $"{row}: {p.LabelShort} has {deeds} such deeds");
                }
            })) yield return w;
        }
    }

    /// <summary>In and out again with nobody hurt: the abstract fight goes on as if nobody had come, to the end it had.</summary>
    private static IEnumerable<int> Untouched()
    {
        Still(0.5f);
        TownThreat threat = Threat;
        (float attack, float defence, float garrison, bool won) = (threat.attack, threat.defence, threat.loseGarrison, threat.Won);
        float full = Life.garrison + garrison * 0.5f;
        int since = Listen(), goodwill = Town.Faction.PlayerGoodwill;
        foreach (int w in GoHome(HelpResult.Left, then: over =>
        {
            Expect(over == null && Threat == threat && threat.visited, $"the fight ended as '{over}'");
            Expect((threat.attack, threat.defence, threat.loseGarrison, threat.Won) == (attack, defence, garrison, won), Invariant($"the fight changed: sides {attack:F2}/{defence:F2} are {threat.attack:F2}/{threat.defence:F2}, losses {garrison:F1} are {threat.loseGarrison:F1}"));
            string ended = null;
            TownThreats.TestEnded = (t, _, why) => ended = t == threat ? why : ended;
            TownThreats.HourlyStep(Comp, threat.endTick);
            TownThreats.TestEnded = null;
            Expect(ended == (won ? "won" : "lost"), $"it ended as '{ended}'");
            Expect(!won || Mathf.Abs(Life.garrison - (full - garrison)) < 1f, Invariant($"at the end the garrison is {Life.garrison:F1}, not {full - garrison:F1}"));
            Expect(Town.Faction.PlayerGoodwill == goodwill && !Told(since, "LW_Help_Thanks_Label"), "a visit without a blow was thanked");
        })) yield return w;
    }

    /// <summary>The colony leaves while the pack stands: no thanks however much it did, and what fell is taken off both sides, once, over a load and the counts that follow.</summary>
    private static IEnumerable<int> LeftCase()
    {
        Map map = Still(0.5f);
        Strike(Colonists(map).First(), Standing(map, Attacks).First(), 1f);
        Kill(map, Attacks, leave: Mathf.CeilToInt(Standing(map, Attacks).Count / 2f));
        Kill(map, Defends, leave: Mathf.CeilToInt(Standing(map, Defends).Count * 0.7f));
        yield return HelpMaps.CountInterval;
        (Rec.damageByColony, Rec.damageByTown) = (90f, 10f);
        float attack = Threat.AttackAt(Now), defence = Threat.DefenceAt(Now), garrison = 0f, fame = Life.fame;
        int since = Listen(), goodwill = Town.Faction.PlayerGoodwill;
        (int, int, int) chronicle = Chronicled();
        foreach (int w in GoHome(HelpResult.Left, save: true, then: ended =>
        {
            garrison = Life.garrison;
            Expect(ended == null && Threat is { } t && t.AttackAt(Now) < attack * 0.8f && t.DefenceAt(Now) < defence, Invariant($"the fight goes on as '{ended}' with {Threat?.AttackAt(Now):F2}/{Threat?.DefenceAt(Now):F2} of {attack:F2}/{defence:F2}"));
            Expect(Town.Faction.PlayerGoodwill == goodwill && Life.fame == fame && Comp.lw_threatCredits == null && Chronicled() == chronicle && !Told(since, "LW_Help_Thanks_Label"), $"those who left were thanked: {Show(since)}");
        })) yield return w;
        yield return 2 * HelpMaps.CountInterval;
        yield return Save;
        yield return 2 * HelpMaps.CountInterval;
        Expect(Mathf.Abs(Life.garrison - garrison) < 1f, Invariant($"after the count the garrison went on from {garrison:F1} to {Life.garrison:F1}"));
    }

    /// <summary>One of the colony's people lies there and the others have left. A second caravan that only stands there leaves the fight to the town; with its first blow it is the colony's again, and thanked.</summary>
    private static IEnumerable<int> Back()
    {
        Map map = Still(0.5f);
        Pawn lying = LayDown(map);
        Leave(map, stays: lame);
        Disband();
        yield return 2 * HelpMaps.CountInterval;
        Expect(Rec.result == HelpResult.Left, $"with nobody on their feet it is {Rec.result}");
        Expect(HelpMaps.TryEnter(MakeCaravan(2), Town) == null, "a second caravan does not get in");
        LongEventDrain.Drain(plan);
        foreach (Pawn p in Colonists(map)) p.drafter.FireAtWill = false;
        yield return 2 * HelpMaps.CountInterval;
        Strike(lying, Standing(map, Attacks).First(), 1f);
        Expect(Rec.result == HelpResult.Left, $"with a second caravan that only stands there it is {Rec.result}");
        Pawn by = Colonists(map).First(p => !p.Downed);
        Strike(by, Standing(map, Attacks).First(), 1f);
        Expect(Rec.result == HelpResult.Open && Rec.helpers.Contains(by.thingIDNumber), $"with a second caravan that fights it is {Rec.result}");
        (Rec.damageByColony, Rec.damageByTown) = (50f, 50f);
        Kill(map, Attacks);
        yield return 2 * HelpMaps.CountInterval;
        int since = Listen(), goodwill = Town.Faction.PlayerGoodwill;
        foreach (int w in GoHome(HelpResult.Held, then: ended =>
            Expect(ended == "won" && Town.Faction.PlayerGoodwill > goodwill && Told(since, "LW_Help_Thanks_Label"), $"the second caravan won, it ended as '{ended}', goodwill {goodwill} is {Town.Faction.PlayerGoodwill}: {Show(since)}"))) yield return w;
    }

    /// <summary>Those who come when their own lie there and the town fights on alone win nothing by a shot at an animal that is down already; the shot that brings down the last one that stands counts.</summary>
    private static IEnumerable<int> TooLate()
    {
        Map map = Still(0.5f, "Rat");
        LayDown(map);
        Leave(map, stays: lame);
        Disband();
        yield return 2 * HelpMaps.CountInterval;
        Expect(Rec.result == HelpResult.Left, $"with nobody on their feet it is {Rec.result}");
        Kill(map, Attacks, leave: 2);
        Pawn down = Standing(map, Attacks).First(), last = Standing(map, Attacks).Last();
        down.health.AddHediff(HediffDefOf.Anesthetic);
        Expect(down.Downed && down != last, "no animal of the pack lies there");
        Expect(HelpMaps.TryEnter(MakeCaravan(2), Town) == null, "a second caravan does not get in");
        LongEventDrain.Drain(plan);
        foreach (Pawn p in Colonists(map)) p.drafter.FireAtWill = false;
        (Rec.damageByColony, Rec.damageByTown) = (50f, 50f);
        int contact = Rec.contactTick;
        yield return HelpMaps.CountInterval;
        Pawn by = Colonists(map).First(p => !p.Downed);
        Strike(by, down, 1f);
        Expect(Rec.result == HelpResult.Left && Rec.damageByColony == 50f && Rec.contactTick == contact && Rec.helpers.Count == 0, Invariant($"after a shot at an animal that lay there it is {Rec.result}, damage {Rec.damageByColony:F1}, {Rec.helpers.Count} helpers"));
        // A random hit can take only the tail. This case needs the last standing animal to fall on this shot.
        last.TakeDamage(new DamageInfo(DamageDefOf.Bullet, 500f, armorPenetration: 1f, instigator: by, hitPart: last.RaceProps.body.corePart));
        Expect((last.Dead || last.Downed) && Rec.result == HelpResult.Open && Rec.damageByColony > 50f && Rec.helpers.Contains(by.thingIDNumber), Invariant($"after the shot at the last one that stood it is {Rec.result}, damage {Rec.damageByColony:F1}, {Rec.helpers.Count} helpers"));
        yield return 2 * HelpMaps.CountInterval;
        foreach (int w in GoHome(HelpResult.Held)) yield return w;
    }

    /// <summary>One of the colony came to guard the town in time. A caravan that joins the fight near its end moves the numbers of the abstract fight, and the guard still stays to its end; one who really came after it began turns back.</summary>
    private static IEnumerable<int> GuardCase()
    {
        const float share = 0.9f;
        Find.TickManager.DebugSetTicksGame(Mathf.Max(Now, 5 * GenDate.TicksPerDay)); // a young game has no room for a fight that began long ago, and a tick below 0 means "not yet"
        StageTown();
        TownThreat threat = Pack(share);
        int begun = threat.begunTick;
        Expect(begun > Hour, $"the fight began at tick {begun}: the case shows nothing");
        WorldParty Guard(int since)
        {
            WorldParty w = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, Find.Maps.Select(m => m.Parent).OfType<Settlement>().First(s => s.Map.IsPlayerHome), Town);
            (w.targetFactionId, w.mission, w.lw_threatId, w.lw_abroadSince, w.lw_abroadUntil) = (Town.Faction.loadID, (byte)EnvoyMission.PlayerHomeguard, threat.id, since, since + 10 * GenDate.TicksPerDay);
            if (!w.Board(TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer))) throw new InvalidOperationException("the guard does not board");
            w.Tile = Town.Tile;
            return w;
        }
        WorldParty guard = Guard(begun - Hour), late = Guard(begun + Hour);
        int outcome = Mercenaries.TestOutcome;
        Mercenaries.TestOutcome = 0;
        try
        {
            Map map = Enter(threat, MakeCaravan(3), Life.garrison, share);
            Quiet(map);
            Expect(threat.fightTick < begun - Hour, "the visit did not move the start of the fight: the case shows nothing");
            Abroad.Arrived(guard);
            Abroad.Arrived(late);
            Expect(guard.phase == PartyPhase.Outbound, $"a guard who came an hour before the fight is {guard.phase}");
            Expect(late.phase == PartyPhase.Returning, $"a guard who came an hour after it began is {late.phase}");
            Kill(map, Attacks);
            yield return 2 * HelpMaps.CountInterval;
            int since = Listen();
            foreach (int w in GoHome(HelpResult.Held)) yield return w;
            if (guard.phase == PartyPhase.Outbound) Abroad.Arrived(guard); // else its own step was here first
            Expect(guard.phase == PartyPhase.Returning && Told(since, "LW_CallHome_HeldLabel"), $"the guard is not told that the town held: {guard.phase}, {Show(since)}");
        }
        finally
        {
            Mercenaries.TestOutcome = outcome;
            foreach (WorldParty w in new[] { guard, late })
            {
                foreach (Pawn p in w.Passengers.ToArray()) p.Destroy();
                if (!w.Destroyed) w.Destroy();
            }
        }
    }

    /// <summary>The town's soldiers fall and the colony finishes the pack: the same thanks as ever, in words of their own; below the share it is told what it cost, and no thanks.</summary>
    private static IEnumerable<int> Alone()
    {
        foreach ((float ours, float theirs) in new[] { (60f, 40f), (10f, 90f) })
        {
            bool thanked = ours > theirs;
            Map map = Still(0.5f);
            Strike(Colonists(map).First(), Standing(map, Attacks).First(), 1f);
            Kill(map, Defends);
            yield return 2 * HelpMaps.CountInterval;
            Expect(Rec.result == HelpResult.Fallen && Standing(map, Attacks).Count > 0, $"with the defenders dead it is {Rec.result}");
            Kill(map, Attacks);
            yield return 2 * HelpMaps.CountInterval;
            (Rec.damageByColony, Rec.damageByTown) = (ours, theirs);
            int since = Listen(), goodwill = Town.Faction.PlayerGoodwill;
            (int saved, int held, int lost) = Chronicled();
            foreach (int w in GoHome(HelpResult.Fallen, then: ended =>
            {
                int gain = Town.Faction.PlayerGoodwill - goodwill;
                Expect(ended == "won" && (thanked ? gain >= Tuning.T.threatThanksGoodwill : gain == 0), $"{ours}/{theirs}: it ended as '{ended}', goodwill changed by {gain}");
                Expect(Told(since, "LW_Help_Thanks_Text_Fallen") == thanked && Told(since, "LW_Help_Fallen_Won") != thanked && !Told(since, "LW_Help_Thanks_Text"), $"{ours}/{theirs}: what the player is told: {Show(since)}");
                Expect(!thanked || Told(since, "LW_Help_Thanks_Cost"), $"{ours}/{theirs}: the letter does not say what it cost: {Show(since)}");
                Expect(Chronicled() == (saved + (thanked ? 1 : 0), held + (thanked ? 0 : 1), lost), $"{ours}/{theirs}: the chronicle has {Chronicled()}, before it was {(saved, held, lost)}");
            })) yield return w;
        }
    }

    /// <summary>The last defender falls while the pack stands: the town pays for a lost fight, and the colony neither pays nor is thanked.</summary>
    private static IEnumerable<int> Lost()
    {
        Map map = Still(0.5f, "Rat"); // boomrats would burst and take the last one with them
        Strike(Colonists(map).First(), Standing(map, Attacks).First(), 1f);
        Kill(map, Defends);
        yield return 2 * HelpMaps.CountInterval;
        Expect(Rec.result == HelpResult.Fallen && Standing(map, Attacks).Count > 0, $"with the defenders dead it is {Rec.result}");
        Kill(map, Attacks, leave: 1);
        yield return HelpMaps.CountInterval;
        (Rec.damageByColony, Rec.damageByTown) = (90f, 10f);
        float prosperity = Life.prosperity;
        int since = Listen(), goodwill = Town.Faction.PlayerGoodwill;
        (int saved, int held, int lost) = Chronicled();
        foreach (int w in GoHome(HelpResult.Fallen, then: ended =>
        {
            Expect(ended == "lost", $"it ended as '{ended}'");
            Expect(Mathf.Abs(prosperity - Life.prosperity - TownThreats.TuningOf(TownThreatKind.Manhunters).prosperity) < 0.02f && Life.sackSeverity > 0f, Invariant($"prosperity went from {prosperity:F2} to {Life.prosperity:F2}, the scar is {Life.sackSeverity:F2}"));
            Expect(Town.Faction.PlayerGoodwill == goodwill && Comp.lw_threatCredits == null, "a town that fell gave or took goodwill");
            Expect(Chronicled() == (saved, held, lost + 1), $"the chronicle has {Chronicled()}, before it was {(saved, held, lost)}");
            Expect(News(since).Count > 0 && !Told(since, "LW_Help_Thanks_Label"), $"what the player is told: {Show(since)}");
        })) yield return w;
    }

    /// <summary>Stray shots beside the pack are let go up to a point, and one explosion whole; everything else has the game's price. A capture is a betrayal.</summary>
    private static IEnumerable<int> Stray()
    {
        Map map = Still(0.1f, "Rat"); // a shell strikes one down
        Faction faction = Town.Faction;
        Pawn by = Colonists(map).First();
        // The spot is among the town's own, far from the rest of the pack.
        Pawn beast = Standing(map, Attacks).First();
        List<Pawn> targets = Standing(map, Defends).Where(Lorded).Take(4).ToList();
        IntVec3 spot = targets[0].Position;
        IntVec3 Beside() => CellFinder.RandomClosewalkCellNear(spot, map, 3);
        foreach (Pawn p in targets.Skip(1)) Put(p, Beside());
        Put(beast, Beside());
        yield return 1;
        // When the last one fell another of the pack comes to stand beside them.
        void Near()
        {
            if (beast.Dead || beast.Downed) beast = Standing(map, Attacks).First();
            if (!beast.Position.InHorDistOf(spot, 5f)) Put(beast, Beside());
        }
        int Cost(Action harm)
        {
            int before = faction.PlayerGoodwill;
            harm();
            foreach (Pawn p in targets) Mend(p);
            return before - faction.PlayerGoodwill;
        }
        int cost = Cost(() =>
        {
            for (int i = 0; i < 20; i++) Strike(by, targets[i % targets.Count], 1f);
        });
        Expect(cost == 0 && Rec.forgiven == 20, $"20 stray shots cost {cost} goodwill, {Rec.forgiven} was let go");
        int goodwill = faction.PlayerGoodwill;
        GenExplosion.DoExplosion(beast.Position, map, 2.9f, DamageDefOf.Bomb, by, 6);
        yield return 60;
        Expect(faction.PlayerGoodwill == goodwill && Rec.blasts.Count == 1 && Rec.forgiven is > 20 and <= 30, $"one shell cost {goodwill - faction.PlayerGoodwill}, let go are {Rec.forgiven} in {Rec.blasts.Count} explosions");
        foreach (Pawn p in targets) Mend(p);
        Near();
        for (int i = 0; i < 10 && Rec.forgiven < 30; i++) Expect(Cost(() => Strike(by, targets[0], 1f)) == 0, $"with {Rec.forgiven} let go a stray shot costs already");
        Expect(Rec.forgiven == 30 && Cost(() => Strike(by, targets[0], 1f)) > 0 && Rec.forgiven == 30, $"with {Rec.forgiven} let go the next stray shot costs nothing");
        yield return Save;
        (map, faction) = (HelpedMap, Town.Faction);
        by = Colonists(map).First();
        targets = targets.Select(p => map.mapPawns.AllPawnsSpawned.First(q => q.thingIDNumber == p.thingIDNumber)).ToList();
        beast = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == beast.thingIDNumber) ?? Standing(map, Attacks).First();
        Expect(Cost(() => Strike(by, targets[0], 1f)) > 0, "after the load the town lets stray shots go again");

        // From here on there is enough left to let go: what costs costs for its own sake.
        SetGoodwill(faction, 60);
        void Case(string what, bool free, Action harm, bool own = false) // own: the game asks nothing for it by itself
        {
            Rec.forgiven = 0;
            int paid = Cost(harm);
            Expect(free ? paid == 0 && (Rec.forgiven > 0 || own) : paid > 0 && Rec.forgiven == 0, $"{what} costs {paid}, {Rec.forgiven} was let go");
        }
        // The shell strikes the animal down before it reaches the town's people: no attacker stands close by any more, and it is one accident all the same.
        bool fell = false;
        for (int i = 0; i < 20 && !fell; i++)
        {
            Near();
            Put(beast, GenAdj.CellsAdjacent8Way(targets[0]).First(c => c.InBounds(map) && c.Standable(map)));
            Rec.forgiven = 0;
            goodwill = faction.PlayerGoodwill;
            GenExplosion.DoExplosion(beast.Position, map, 2.9f, DamageDefOf.Bomb, by, 6);
            yield return 60;
            fell = beast.Dead || beast.Downed;
            Expect(faction.PlayerGoodwill == goodwill && Rec.forgiven > 0, $"a shell that {(fell ? "struck the animal down" : "hurt the animal")} cost {goodwill - faction.PlayerGoodwill}, let go are {Rec.forgiven}");
            foreach (Pawn p in targets) Mend(p);
        }
        Expect(fell, "no shell struck the animal down: the case shows nothing");
        Near();
        yield return 1;
        Case("a shot aimed at a defender", false, () => Strike(by, targets[0], 1f, meant: targets[0]));
        Case("a stab", false, () => Strike(by, targets[0], 1f, DamageDefOf.Stab));
        Case("a flame", false, () => Strike(by, targets[0], 1f, DamageDefOf.Flame));
        Case("a stray shot beside an attacker", true, () => Strike(by, targets[0], 1f));
        // Other mods work the harm out themselves and make a blow of their own of it.
        DamageDef twofold = Gen.MemberwiseClone(DamageDefOf.Bullet);
        twofold.workerClass = typeof(BluntHarm);
        AccessTools.Field(typeof(DamageDef), "workerInt").SetValue(twofold, null);
        Case("a stray shot that does its harm in a blow of its own", true, () => Strike(by, targets[0], 1f, twofold));
        Case("a blow after that shot", false, () => Strike(by, targets[0], 1f, DamageDefOf.Blunt));
        Case("a stray shot that kills", true, () => targets[3].TakeDamage(new DamageInfo(DamageDefOf.Bullet, 15f, 999f, -1f, by, targets[3].health.hediffSet.GetBrain())));
        Expect(targets[3].Dead, "the shot did not kill: the case shows nothing");
        Put(beast, Rec.pack);
        yield return 1;
        Expect(!Standing(map, Attacks).Exists(p => p.Position.InHorDistOf(targets[0].Position, Tuning.T.threatForgivenRange)), "an attacker is still close by: the next case shows nothing");
        Case("a shot with no attacker close by", false, () => Strike(by, targets[0], 1f));
        Case("a shot meant for an attacker farther away", true, () => Strike(by, targets[0], 1f, meant: beast), own: true);
        beast.Kill(null);
        Case("a shot meant for one that is dead", true, () => Strike(by, targets[0], 1f, meant: beast.Corpse));
        foreach (Fire fire in map.listerThings.GetThingsOfType<Fire>().ToArray()) fire.Destroy();

        Expect(Rec.result == HelpResult.Open && !faction.HostileTo(Faction.OfPlayer), $"before the capture it is {Rec.result}");
        faction.Notify_MemberCaptured(targets[0], Faction.OfPlayer);
        Expect(faction.HostileTo(Faction.OfPlayer) && Rec.result == HelpResult.Betrayed, $"after a capture it is {Rec.result}");
        Peace(map);
        foreach (int w in GoHome(HelpResult.Betrayed)) yield return w;
    }

    /// <summary>Somebody who trains on a thing of the town does it no harm that counts, on a help map and on a visit in peace. Their job says so, not the thing. Who attacks it pays, and betrays the town.</summary>
    private static IEnumerable<int> Training()
    {
        Map map = Still(0.1f);
        Faction faction = Town.Faction;
        Pawn by = Colonists(map).First(), other = Colonists(map).Last();
        Building dummy = TrainedOn(map, faction);
        IntVec3 Beside() => GenAdj.CellsAdjacentCardinal(dummy).First(x => x.InBounds(map) && x.Standable(map));
        // Another mod's training dummy: a pastime whose worker strikes the building.
        var training = new JobDef { defName = "LW_Test_Training", driverClass = typeof(TrainingBlows), reportString = "training.", joyKind = DefDatabase<JoyKindDef>.GetNamed("Gaming_Dexterity") };
        void Train()
        {
            by.drafter.Drafted = false;
            by.playerSettings.hostilityResponse = HostilityResponseMode.Ignore;
            Put(by, Beside());
            by.jobs.StartJob(JobMaker.MakeJob(training, dummy), JobCondition.InterruptForced);
        }
        int Cost(Action harm)
        {
            int before = faction.PlayerGoodwill;
            harm();
            return before - faction.PlayerGoodwill;
        }
        void Mended() => dummy.HitPoints = dummy.MaxHitPoints;
        Mended();
        int goodwill = faction.PlayerGoodwill, whole = dummy.HitPoints;
        Train();
        yield return 600;
        Expect(by.CurJobDef == training && dummy.HitPoints < whole, $"nobody trained: the job is {by.CurJobDef?.defName}, the {dummy.def.defName} has {dummy.HitPoints} of {whole}");
        Expect(faction.PlayerGoodwill == goodwill && Rec is { result: HelpResult.Open, forgiven: 0 }, $"{whole - dummy.HitPoints} damage in training cost {goodwill - faction.PlayerGoodwill} goodwill, {Rec.forgiven} was let go, it is {Rec.result}");
        Mended();
        by.jobs.EndCurrentJob(JobCondition.InterruptForced);
        int cost = Cost(() => Strike(by, dummy, 5f, DamageDefOf.Blunt));
        Expect(cost > 0, "a blow after the training costs nothing");
        // The same on the map of a town visited in peace, of which there is no record.
        Train();
        yield return 1;
        List<HelpMap> open = Comp.lw_helpMaps;
        Comp.lw_helpMaps = null;
        try { cost = Cost(() => Strike(by, dummy, 5f, DamageDefOf.Blunt)); }
        finally { Comp.lw_helpMaps = open; }
        Expect(cost == 0, $"training on a visit in peace costs {cost}");

        // Everything else has its price: a blow by who does not train, on what nobody trains on, and an order to attack.
        cost = Cost(() => Strike(other, dummy, 5f, DamageDefOf.Blunt));
        Expect(cost > 0, "a blow by somebody who does not train costs nothing");
        Pawn defender = Standing(map, Defends).First(Lorded);
        cost = Cost(() => Strike(by, defender, 5f, DamageDefOf.Blunt));
        Expect(cost > 0, "a blow at a defender in the middle of the training costs nothing");
        by.drafter.Drafted = true;
        cost = Cost(() => Strike(by, dummy, 5f, DamageDefOf.Blunt));
        Expect(cost > 0, "a drafted colonist's blow costs nothing");
        by.drafter.Drafted = false;
        Mended();
        SetGoodwill(faction, -70);
        Put(by, Beside());
        Job order = JobMaker.MakeJob(JobDefOf.AttackMelee, dummy);
        Expect(by.jobs.TryTakeOrderedJob(order), "the order to attack was not taken");
        for (int i = 0; i < 60 && Rec.result == HelpResult.Open; i++)
        {
            Mended();
            yield return 30;
        }
        Expect(Rec.result == HelpResult.Betrayed && faction.HostileTo(Faction.OfPlayer), $"after an ordered attack it is {Rec.result}, with {faction.PlayerGoodwill} goodwill");
        Peace(map);
        foreach (int w in GoHome(HelpResult.Betrayed)) yield return w;
    }

    private sealed class TrainingBlows : JobDriver
    {
        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            Toil strike = ToilMaker.MakeToil();
            strike.tickAction = () =>
            {
                pawn.rotationTracker.FaceTarget(job.targetA);
                pawn.meleeVerbs.TryMeleeAttack(job.targetA.Thing);
            };
            strike.defaultCompleteMode = ToilCompleteMode.Never;
            yield return strike;
        }
    }

    /// <summary>The harm of a shot as a second, blunt blow, without the game's own way to hurt a person.</summary>
    private sealed class BluntHarm : DamageWorker
    {
        public override DamageResult Apply(DamageInfo dinfo, Thing victim) => victim.TakeDamage(new DamageInfo(DamageDefOf.Blunt, dinfo.Amount, 1f, -1f, dinfo.Instigator));
    }

    /// <summary>Nobody shoots at those who leave a town they made an enemy of; that its people turned on them was right.</summary>
    private static void Peace(Map map)
    {
        SetGoodwill(Town.Faction, -70);
        map.attackTargetsCache.Notify_FactionHostilityChanged(Town.Faction, Faction.OfPlayer);
        aims = 0;
    }

    /// <summary>The town's fallen leave nothing that a caravan could take, and what is the colony's own stays its own.</summary>
    private static IEnumerable<int> Gear()
    {
        Map map = Still(0.1f);
        List<Pawn> town = Standing(map, Defends).Where(p => p.RaceProps.Humanlike).ToList();
        Expect(town.Count >= 2, $"only {town.Count} people among the defenders");
        List<Thing> carried = town.SelectMany(p => (p.equipment?.AllEquipmentListForReading ?? new List<ThingWithComps>()).Concat(p.inventory?.innerContainer ?? Enumerable.Empty<Thing>())).ToList();
        List<Pawn> dead = town.Take(town.Count / 2).ToList(), down = town.Skip(town.Count / 2).ToList();
        List<Thing> clothes = dead.SelectMany(p => p.apparel.WornApparel).ToList<Thing>();
        List<(Pawn p, Apparel a)> worn = down.SelectMany(p => p.apparel.WornApparel.Select(a => (p, a))).ToList();
        foreach (Pawn p in dead) p.Kill(null);
        foreach (Pawn p in down) p.health.AddHediff(HediffDefOf.Anesthetic);
        Pawn ours = Colonists(map).First();
        ours.equipment.TryDropEquipment(ours.equipment.Primary, out ThingWithComps rifle, ours.Position, forbid: false);
        yield return 10;
        Expect(carried.Count > 0 && clothes.Count > 0 && down.All(p => p.Downed), $"{carried.Count} weapons and things carried, {clothes.Count} clothes of the dead, {down.Count(p => p.Downed)} of {down.Count} lie there: the case shows nothing");
        List<Thing> left = carried.Concat(clothes).Where(t => !t.Destroyed).ToList();
        Expect(left.Count == 0, "of the fallen are still there: " + string.Join(", ", left.Select(t => $"{t.def.defName} with {t.ParentHolder}")));
        Expect(worn.All(w => w.a.Wearer == w.p), "somebody who only went down lost clothes");
        HashSet<int> theirs = carried.Concat(clothes).Concat(worn.Select(w => w.a)).Select(t => t.thingIDNumber).ToHashSet();
        List<Thing> dialog = CaravanFormingUtility.AllReachableColonyItems(map, allowEvenIfOutsideHomeArea: true, allowEvenIfReserved: true).ToList();
        Expect(!dialog.Exists(t => theirs.Contains(t.thingIDNumber)), "the caravan could take: " + string.Join(", ", dialog.Where(t => theirs.Contains(t.thingIDNumber)).Select(t => t.def.defName)));
        Expect(rifle is { Destroyed: false } && dialog.Contains(rifle), "a colonist's own rifle on the ground cannot be taken along");
        Log.Message($"{T}{id}: {carried.Count} things carried and {clothes.Count} clothes went with {dead.Count} dead and {down.Count} down");
        foreach (int w in GoHome(HelpResult.Fallen)) yield return w;
    }

    /// <summary>The town belongs to others by the time it is saved, or its owners have become enemies elsewhere: it is saved all the same, and nobody thanks for it.</summary>
    private static IEnumerable<int> OwnerChanged()
    {
        foreach (bool hostile in new[] { false, true })
        {
            Map map = Still(0.5f);
            Faction old = Town.Faction, next = old;
            if (!hostile)
            {
                next = Find.FactionManager.AllFactionsListForReading.Where(f => f != old && f is { IsPlayer: false, Hidden: false, temporary: false, defeated: false } && f.def.humanlikeFaction && Comp.ExistingStateFor(f) != null && f.CanChangeGoodwillFor(Faction.OfPlayer, -1))
                    .OrderBy(f => f.HostileTo(old)).FirstOrDefault() ?? throw new InvalidOperationException("no other faction for the town");
                SetGoodwill(next, 40);
                Town.SetFaction(next);
            }
            foreach (int w in Win(50f, 50f)) yield return w;
            if (hostile)
            {
                old.TryAffectGoodwillWith(Faction.OfPlayer, -200, canSendMessage: false, canSendHostilityLetter: false);
                Expect(old.HostileTo(Faction.OfPlayer) && Rec.result == HelpResult.Held, $"after a quarrel elsewhere it is {Rec.result}");
            }
            int since = Listen(), a = old.PlayerGoodwill, b = next.PlayerGoodwill;
            (int, int, int) chronicle = Chronicled();
            string key = hostile ? "LW_Help_NoThanks_Hostile" : "LW_Help_NoThanks";
            foreach (int w in GoHome(HelpResult.Held, then: ended =>
            {
                Expect(ended == "won", $"{key}: it ended as '{ended}'");
                Expect(Told(since, key) && !Told(since, "LW_Help_Thanks_Label"), $"{key} was not told: {Show(since)}");
                Expect(old.PlayerGoodwill == a && next.PlayerGoodwill == b && Comp.lw_threatCredits == null && Chronicled() == chronicle, $"{key}: somebody thanked all the same, goodwill {a} and {b} are {old.PlayerGoodwill} and {next.PlayerGoodwill}");
                if (Town.Faction != old) Town.SetFaction(old);
            })) yield return w;
        }
    }

    /// <summary>A second caravan attacks the town the first one helps: a betrayal on the open map with the usual aftermath, once, and no second fight.</summary>
    private static IEnumerable<int> AttackedInside()
    {
        Map map = Still(0.1f);
        Caravan caravan = MakeCaravan(2);
        SettlementUtility.Attack(caravan, Town);
        LongEventDrain.Drain(plan);
        Expect(HelpedMap == map && Town.Map == map && Colonists(map).Count() == 5, "those who attack are not on the open map");
        Expect(Rec.result == HelpResult.Betrayed && Town.Faction.HostileTo(Faction.OfPlayer), $"after the attack it is {Rec.result}");
        Kill(map, Attacks);
        Kill(map, Defends);
        yield return 3 * HelpMaps.CountInterval;
        aims = 0; // that its people turned on those who attacked them was right
        float garrison = Life.garrison;
        foreach (int w in GoHome(HelpResult.Betrayed)) yield return w;
        Expect(TownMaps.LastAftermath is { skip: null } a && a.town == townId && Life.garrison < garrison, $"the usual aftermath did not come: {TownMaps.LastAftermath}");
        Expect(Raids() == raided + 1, $"the chronicle has {Raids() - raided} raids of the colony on the town, not 1");
    }

    /// <summary>The setting is turned off with the map open and the fight won: it is carried back and thanked for as if it were on.</summary>
    private static IEnumerable<int> Switched()
    {
        Still(0.5f);
        foreach (int w in Win(50f, 50f)) yield return w;
        bool on = LivingWorldMod.Stored.townThreats;
        int since = Listen(), goodwill = Town.Faction.PlayerGoodwill;
        try
        {
            LivingWorldMod.Stored.townThreats = false;
            TownThreats.DropIfOff(Comp); // as when the settings are written
            foreach (int w in GoHome(HelpResult.Held, then: ended =>
            {
                Expect(ended == "won" && Town.Faction.PlayerGoodwill > goodwill, $"with the setting off it ended as '{ended}', goodwill {goodwill} is {Town.Faction.PlayerGoodwill}: {Show(since)}");
                Expect(Threat == null, "with the setting off the fight goes on");
            })) yield return w;
        }
        finally
        {
            LivingWorldMod.Stored.townThreats = on;
        }
    }

    /// <summary>
    /// Four who once were of the colony live in the town: they stand among its defenders, under arms. What is their own stays theirs: with the one who goes down, and where the dead one fell.
    /// The third gets the one weapon in the town that is not bound to its owner, the fourth one like a bound one; both are gone when they go down. Those who live go back to the town with the map.
    /// </summary>
    private static IEnumerable<int> FormersCase()
    {
        StageTown();
        bool figures = LivingWorldMod.Stored.figures;
        LivingWorldMod.Stored.figures = true;
        var formers = new List<Pawn>();
        ThingDef rifle = DefDatabase<ThingDef>.GetNamed("Gun_BoltActionRifle");
        try
        {
            for (int i = 0; i < 80 && formers.Count < 4; i++)
            {
                Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Town.Faction);
                if (p.WorkTagIsDisabled(WorkTags.Violent) || p.Downed || !p.DevelopmentalStage.Adult()) continue;
                p.equipment.DestroyAllEquipment();
                if (formers.Count < 2)
                {
                    p.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(rifle, rifle.MadeFromStuff ? GenStuff.DefaultStuffFor(rifle) : null));
                    p.inventory.innerContainer.TryAdd(ThingMaker.MakeThing(ThingDefOf.Gold));
                }
                Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.KeepForever);
                if (Figures.RegisterFormer(p, Town) == null) throw new InvalidOperationException($"{p.LabelShort} is not remembered");
                formers.Add(p);
            }
            ThingWithComps free = null;
            int bound = 0;
            HelpMaps.TestPlacing = m =>
            {
                foreach (Pawn p in m.mapPawns.AllPawnsSpawned.Where(p => TownMaps.IsDefender(p, Town.Faction) && Figures.Of(p) == null && Town.Faction.leader != p))
                {
                    if (p.equipment?.Primary is not { } weapon) continue;
                    if (weapon.TryGetComp<CompBiocodable>() == null) // a mace cannot be bound
                    {
                        p.equipment.DestroyEquipment(weapon);
                        p.equipment.AddEquipment(weapon = (ThingWithComps)ThingMaker.MakeThing(rifle));
                    }
                    CompBiocodable lockOf = weapon.TryGetComp<CompBiocodable>();
                    if (!lockOf.Biocoded) lockOf.CodeFor(p);
                    bound++;
                    free = weapon;
                }
                free?.TryGetComp<CompBiocodable>().UnCode();
            };
            Map map;
            try { map = GoIn(0.1f); }
            finally { HelpMaps.TestPlacing = null; }
            Expect(bound > 4, $"only {bound} weapons of the town could be bound: the case shows little");
            Expect(formers.All(p => p.Spawned && p.Map == map && Defends(p) && Lorded(p)), "former colonists are not among the defenders: " + string.Join(", ", formers.Select(p => $"{p.LabelShort} spawned={p.Spawned} defends={Defends(p)} lord={p.GetLord()?.LordJob}")));
            Expect(formers.All(p => p.equipment.Primary != null), "a former colonist stands there with empty hands");
            Quiet(map);
            yield return HelpMaps.CountInterval;
            Pawn fallen = formers[0], alive = formers[1], unarmed = formers[2], second = formers[3];
            ThingWithComps firstRifle = fallen.equipment.Primary, own = alive.equipment.Primary, lent = unarmed.equipment.Primary, like = second.equipment.Primary;
            Thing Gold(Pawn p) => p.inventory.innerContainer.FirstOrDefault(t => t.def == ThingDefOf.Gold);
            Thing gold = Gold(fallen);
            Expect(firstRifle?.def == rifle && own?.def == rifle && gold != null && Gold(alive) != null, "the former colonists did not come with their own things: the case shows nothing");
            Expect(lent != null && lent == free, $"the one with empty hands did not get the weapon that is bound to nobody ({free?.LabelCap}) but {lent?.LabelCap ?? "none"}");
            Expect(like != null && !CompBiocodable.IsBiocoded(like), $"with only bound weapons left the other one holds {like?.LabelCap ?? "none"}");
            Expect(CeCompat.AmmoState(like) is not { usesAmmo: true, hasMagazine: true, curMag: 0 }, "with Combat Extended the new weapon is empty");
            fallen.Kill(null);
            alive.health.AddHediff(HediffDefOf.Anesthetic);
            unarmed.health.AddHediff(HediffDefOf.Anesthetic);
            second.health.AddHediff(HediffDefOf.Anesthetic);
            Expect(firstRifle.Spawned && gold.Spawned, $"the dead one's own things do not lie there: rifle destroyed={firstRifle.Destroyed}, gold destroyed={gold.Destroyed}");
            Expect(alive.Downed && !own.Destroyed && alive.equipment.Primary == own && Gold(alive) != null, $"the one who went down lost their own things: rifle destroyed={own.Destroyed}");
            Expect(unarmed.Downed && lent is null or { Destroyed: true } && second.Downed && like is null or { Destroyed: true }, "a weapon the town lent is still there");
            if (alive.equipment.Primary == own)
            {
                alive.equipment.TryDropEquipment(own, out ThingWithComps dropped, alive.Position);
                Expect(dropped == null && alive.inventory.innerContainer.Contains(own), $"a weapon of their own that falls from the hand is not in their pack: {own.ParentHolder}");
            }
            Kill(map, Attacks);
            yield return 2 * HelpMaps.CountInterval;
            foreach (int w in GoHome(HelpResult.Held, then: _ =>
            {
                Expect(!alive.Dead && !alive.Destroyed && Find.WorldPawns.Contains(alive) && alive.Faction == Town.Faction, $"the one who lived is not back in the world: dead={alive.Dead} destroyed={alive.Destroyed} faction={alive.Faction}");
                List<Pawn> there = Figures.FormersOf(Town);
                Expect(!own.Destroyed && own.ParentHolder is Pawn_InventoryTracker { pawn: { } bearer } && bearer == alive && Gold(alive) != null, $"their own things did not go home with them: {own.ParentHolder}, destroyed={own.Destroyed}");
                Expect(there.Contains(alive) && there.Contains(unarmed) && there.Contains(second) && !there.Contains(fallen), $"{there.Count} former colonists live in the town now");
            })) yield return w;
        }
        finally
        {
            LivingWorldMod.Stored.figures = figures;
            Comp.figures.RemoveAll(f => formers.Contains(f.pawn));
            Figures.ResetCache();
            foreach (Pawn p in formers.Where(Find.WorldPawns.Contains)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
        }
    }

    /// <summary>A town that another mod builds from its own layouts, when such a mod is there.</summary>
    private static IEnumerable<int> Kcsg()
    {
        if (!KcsgCompat.Active || !Comp.activeSettlements.Exists(s => s.Settlement?.Faction is { } f && KcsgCompat.Generates(f)))
        {
            Log.Message($"{T}{id}: no towns with layouts, nothing to play");
            yield break;
        }
        StageTown(of: KcsgCompat.Generates);
        GoIn(0.5f);
        yield return Hour;
        foreach (int w in GoHome(Rec.result == HelpResult.Open ? HelpResult.Left : Rec.result)) yield return w;
    }
}
