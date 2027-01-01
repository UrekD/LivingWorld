using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

/// <summary>Someone who follows the colony's ideoligion and went home to a town. Kept after their season, so the same person never counts twice.</summary>
public class PreacherRecord : IExposable
{
    public int pawnId = -1;
    public string name;
    public int townId = -1;
    /// <summary>The ideoligion they carry (<see cref="Faiths.KeyOf"/>).</summary>
    public string faith;
    /// <summary>What their word is worth: 1, or more for a known figure, an heir or a ruler.</summary>
    public int weight = 1;
    /// <summary>People they have yet to win over; 0 once their season is over or they were silenced.</summary>
    public float left;
    /// <summary>What the player was told of the faith in this town (0 nothing, 1 it took root, 2 it is the largest): the highest of the town's records counts.</summary>
    public int told;
    /// <summary>The faction whose rulers forbade the faith in this town when this person preached it.</summary>
    public int answeredBy = -1;
    /// <summary>Their ban ends then; -1: none.</summary>
    public int banUntil = -1;

    public void ExposeData()
    {
        Scribe_Values.Look(ref pawnId, "pawn", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref townId, "town", -1);
        Scribe_Values.Look(ref faith, "faith");
        Scribe_Values.Look(ref weight, "weight", 1);
        Scribe_Values.Look(ref left, "left");
        Scribe_Values.Look(ref told, "told");
        Scribe_Values.Look(ref answeredBy, "answeredBy", -1);
        Scribe_Values.Look(ref banUntil, "banUntil", -1);
    }
}

/// <summary>What one answer of a faction's rulers to the colony's ideoligion moved in goodwill (without its sign), and when. Kept for a year.</summary>
public class FaithAnswer : IExposable
{
    public int factionId = -1, amount, tick;

    public void ExposeData()
    {
        Scribe_Values.Look(ref factionId, "faction", -1);
        Scribe_Values.Look(ref amount, "amount");
        Scribe_Values.Look(ref tick, "tick");
    }
}

/// <summary>
/// The colony's ideoligion in the towns (specs/faith-spread.md): people it converted, and colonists who settle there, win a few people over for a season.
/// The daily step goes over their records, never over the towns, and draws no random number. A faction does not take the faith up
/// (<see cref="Faiths.PlayerHolds"/>); its towns may drift.
/// </summary>
internal static class FaithSpread
{
    internal const float PeoplePerSeason = 8f, RootShare = 0.1f, BanShare = 0.3f, DailyLimit = 0.01f;
    internal const int SeasonDays = 15, SmallestTown = 40, GladGoodwill = 2, BanGoodwill = 4;
    private const int NamesShown = 3;

    // The towns the step has seen today: several people preach in one town.
    private static readonly HashSet<int> stepped = new();
    // The records of each town: every town asks for its own at every step, and the list only grows.
    private static readonly Dictionary<int, List<PreacherRecord>> byTown = new();
    private static readonly List<PreacherRecord> nobody = new();
    private static (List<PreacherRecord> list, int count) indexed;
    // The tab asks for its line every frame.
    private static (int townId, int hour, int version, float share, string faith, int owner, Ideo rulerFaith, bool held) lineFor;
    private static string line;
    private static int version;

    private static int Now => Find.TickManager.TicksGame;

    internal static void ResetStatics()
    {
        stepped.Clear();
        byTown.Clear();
        indexed = default;
        lineFor = default;
        line = null;
        version = 0;
    }

    internal static void StopPreaching(Pawn p)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (p == null || comp?.lw_preachers is not { } records) return;
        bool changed = false;
        foreach (PreacherRecord r in records)
            if (r.pawnId == p.thingIDNumber && r.left != 0f)
            {
                r.left = 0f;
                changed = true;
            }
        if (changed) version++;
    }

    internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
    {
        if (comp != null)
        {
            comp.lw_preachers = null;
            comp.lw_faithAnswers = null;
        }
        ResetStatics();
    }

    /// <summary>
    /// They are home in <paramref name="town"/>. <paramref name="since"/>: when they came into the colony's hands, for one of another people. Only who was
    /// converted after that counts, the others are among the town's faithful already. Null: one of the colony's own.
    /// <paramref name="arrived"/>: the faith they came with, where it was written down (<see cref="Faiths.KeyOf"/>). It decides alone: who was converted
    /// away from the colony's ideoligion and back is no convert, and who was converted at the very moment they came is one.
    /// Call it before <see cref="Figures"/> writes them down as freed or as a former colonist.
    /// </summary>
    internal static void CameHome(Pawn p, Settlement town, int? since, string arrived = null)
    {
        try
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!Dlc.FaithSpread || Current.ProgramState != ProgramState.Playing || SimClock.InHistory || comp == null || comp.preparedForRemoval) return;
            if (p is not { Dead: false, ideo: { } faith } || town?.GetComponent<CompSettlementLife>() is not { Active: true } s) return;
            if (Faction.OfPlayer.ideos?.PrimaryIdeo is not { } ours || p.Ideo != ours) return;
            if (since is { } from && (arrived != null ? arrived == Faiths.KeyOf(ours) : faith.PreviousIdeos.Count == 0 || faith.joinTick <= from)) return;
            if (comp.lw_preachers?.Any(r => r.pawnId == p.thingIDNumber) == true || !Faiths.EnsureMix(s)) return;
            bool first = comp.lw_preachers == null;
            var record = new PreacherRecord
            {
                pawnId = p.thingIDNumber, name = p.Name?.ToStringShort ?? p.LabelShort, townId = town.ID, faith = Faiths.KeyOf(ours), weight = Weight(comp, p, town.Faction)
            };
            record.left = record.weight * PeoplePerSeason;
            // What the town was before the first of them came is no news.
            if (!Of(comp, town.ID, record.faith).Any()) record.told = Reached(s, ours);
            (comp.lw_preachers ??= new List<PreacherRecord>()).Add(record);
            if (first)
                MessageLines.Send("LW_Preach_First".Translate(record.name.Named("NAME"), town.Label.Named("TOWN"),
                    ours.name.Named("FAITH")).Resolve(), town, MessageTypeDefOf.PositiveEvent);
            version++;
            if (Shares(town.Faction, ours) && town.Faction.leader != p) Glad(comp, record, town, ours);
        }
        catch (Exception e)
        {
            LWLog.ErrorOnce("a convert's way home: " + e, 0x4c570f31);
        }
    }

    private static int Weight(LivingWorldComponent comp, Pawn p, Faction people)
    {
        if (people.leader == p) return 4;
        if (Figures.Of(p) is not { } known) return 1;
        if (comp.ExistingStateFor(people) is { } fs && Houses.For(fs) is { } house && house.heirId == known.id) return 3;
        return known.OnceHeld || known.role is FigureRole.Freed or FigureRole.FormerColonist ? 1 : 2;
    }

    /// <summary>The town's records, in the order in which they came. Sorted anew when somebody came home since; a record never moves to another town.</summary>
    private static List<PreacherRecord> In(LivingWorldComponent comp, int townId)
    {
        if (comp.lw_preachers is not { } all) return nobody;
        if (indexed != (all, all.Count))
        {
            byTown.Clear();
            foreach (PreacherRecord r in all)
            {
                if (!byTown.TryGetValue(r.townId, out List<PreacherRecord> here)) byTown[r.townId] = here = new List<PreacherRecord>();
                here.Add(r);
            }
            indexed = (all, all.Count);
        }
        return byTown.TryGetValue(townId, out List<PreacherRecord> found) ? found : nobody;
    }

    private static IEnumerable<PreacherRecord> Of(LivingWorldComponent comp, int townId, string faith) => In(comp, townId).Where(r => r.faith == faith);

    /// <summary>
    /// The faith for which the town keeps a place beside its few largest, so that a small following does not fall to larger ones at every step; null: none.
    /// One that somebody still preaches there, else what is left of an earlier one; of several the largest. The place stays while "Your ideoligion spreads" is off.
    /// </summary>
    internal static string Carried(LivingWorldComponent comp, CompSettlementLife s)
    {
        if (!Dlc.Faiths) return null;
        string kept = null;
        float most = Tuning.T.faithDropShare;
        bool preached = false;
        foreach (PreacherRecord r in In(comp, s.parent.ID))
        {
            float share = TownMix.Get(s.faithKeys, s.faithShares, r.faith);
            bool preaches = r.left > 0f;
            if (share <= 0f || preached && !preaches || preached == preaches && share < most || !Faiths.IsResolved(r.faith)) continue;
            (kept, most, preached) = (r.faith, share, preaches);
        }
        return kept;
    }

    /// <summary>The rulers or their people follow the faith themselves.</summary>
    private static bool Shares(Faction f, Ideo ideo) => f.ideos?.PrimaryIdeo == ideo || f.leader?.Ideo == ideo;

    /// <summary>The share from which the rulers forbid the faith; above 1: never.</summary>
    internal static float BanMark(Settlement town, Ideo ideo) =>
        Tributaries.HeldFor(town) != null ? 2f : RulerBanMark(town.Faction, ideo);

    internal static float RulerBanMark(Faction f, Ideo ideo)
    {
        if (f.ideos?.PrimaryIdeo is not { } own || Shares(f, ideo) || f.ideos.Has(ideo)) return 2f;
        float intolerance = Faiths.Intolerance(own);
        return intolerance < 1f ? 2f : BanShare / intolerance;
    }

    /// <summary>A town that submits again keeps its rulers. End their ban too, so it cannot return on release.</summary>
    internal static void Notify_Held(LivingWorldComponent comp, int townId)
    {
        foreach (PreacherRecord r in In(comp, townId))
        {
            if (r.banUntil < 0) continue;
            r.banUntil = -1;
            version++;
        }
    }

    /// <summary>When the ban of the town's present rulers ends, or -1.</summary>
    internal static int BanEnd(LivingWorldComponent comp, Settlement town, string faith)
    {
        int end = -1;
        foreach (PreacherRecord r in Of(comp, town.ID, faith))
            if (r.answeredBy == town.Faction.loadID && r.banUntil > Now) end = Math.Max(end, r.banUntil);
        return end;
    }

    private static int Reached(CompSettlementLife s, Ideo ideo) =>
        Faiths.Dominant(s, out Ideo largest, out _) && largest == ideo ? 2
            : TownMix.Get(s.faithKeys, s.faithShares, Faiths.KeyOf(ideo)) >= RootShare ? 1 : 0;

    internal static void DailyStep(LivingWorldComponent comp)
    {
        if (!Dlc.FaithSpread || comp.lw_preachers == null) return;
        stepped.Clear();
        foreach (PreacherRecord r in comp.lw_preachers)
            if (r.left > 0f && stepped.Add(r.townId))
                TownStep(comp, r.townId);
    }

    /// <summary>All who preach in the town share its day, whichever faith of the colony they carry: one that it followed before may still be on its way.</summary>
    private static void TownStep(LivingWorldComponent comp, int townId)
    {
        var town = LivingWorldComponent.WorldObjectById(townId) as Settlement;
        var preachers = new List<PreacherRecord>();
        foreach (PreacherRecord r in In(comp, townId))
            if (town == null || !Faiths.IsResolved(r.faith)) r.left = 0f;
            else if (r.left > 0f) preachers.Add(r);
        if (preachers.Count == 0 || town.GetComponent<CompSettlementLife>() is not { Active: true } s || !Faiths.EnsureMix(s)) return;
        version++;
        var faiths = new List<(Ideo ideo, List<PreacherRecord> who)>();
        float daily = 0f;
        foreach (IGrouping<string, PreacherRecord> of in preachers.GroupBy(r => r.faith))
        {
            if (BanEnd(comp, town, of.Key) >= 0) continue;
            (Ideo ideo, List<PreacherRecord> who) = (Faiths.Resolve(of.Key), of.ToList());
            if (TooLarge(s, ideo))
            {
                Forbid(comp, who, town, ideo);
                continue;
            }
            faiths.Add((ideo, who));
            foreach (PreacherRecord r in who) daily += Today(r);
        }
        if (faiths.Count == 0) return;
        float people = Mathf.Max(SmallestTown, s.population), scale = Mathf.Min(1f, people * DailyLimit / daily);
        foreach ((Ideo ideo, List<PreacherRecord> who) in faiths)
        {
            float won = 0f;
            foreach (PreacherRecord r in who)
            {
                float today = Today(r) * scale;
                won += today;
                r.left -= today;
                if (r.left < 0.001f) r.left = 0f;
            }
            TownMix.Add(ref s.faithKeys, ref s.faithShares, Faiths.KeyOf(ideo), won / people);
        }
        foreach ((Ideo ideo, List<PreacherRecord> who) in faiths)
        {
            Tell(comp, who[0], s, ideo);
            // Asked again on the same day: it may have been the last day of the last of them.
            if (TooLarge(s, ideo)) Forbid(comp, who, town, ideo);
        }
    }

    private static bool TooLarge(CompSettlementLife s, Ideo ideo) =>
        TownMix.Get(s.faithKeys, s.faithShares, Faiths.KeyOf(ideo)) >= BanMark(s.Settlement, ideo);

    private static float Today(PreacherRecord r) => Mathf.Min(r.left, r.weight * PeoplePerSeason / SeasonDays);

    private static void Tell(LivingWorldComponent comp, PreacherRecord r, CompSettlementLife s, Ideo ideo)
    {
        Settlement town = s.Settlement;
        if (Faiths.OwnerFaith(s) == ideo) return; // it is the rulers' own faith: no news that the town follows it
        int reached = Reached(s, ideo);
        if (reached <= Of(comp, town.ID, r.faith).Max(o => o.told)) return;
        r.told = reached;
        string key = reached == 2 ? "LW_Preach_Largest" : Faction.OfPlayer.ideos?.PrimaryIdeo == ideo ? "LW_Preach_Rooted" : "LW_Preach_RootedFormer";
        string text = key.Translate(ideo.name.Named("FAITH"), town.Label.Named("TOWN"),
            town.Faction.Name.Named("FACTION")).Resolve();
        if (key == "LW_Preach_Rooted") text += BanWarning(town, ideo);
        MessageLines.Send(text, town, MessageTypeDefOf.PositiveEvent);
    }

    private static string BanWarning(Settlement town, Ideo ideo)
    {
        float mark = BanMark(town, ideo);
        return mark <= 1f ? " " + "LW_Preach_BanMark".Translate(mark.ToStringPercent("0.#").Named("MARK")).Resolve() : "";
    }

    // ---- What the rulers say to it ----

    private static void Glad(LivingWorldComponent comp, PreacherRecord r, Settlement town, Ideo ideo)
    {
        int gained = Answer(comp, town, GladGoodwill, LWHistoryDefOf.LW_SharedOurFaith);
        if (gained == 0) return;
        MessageLines.Send("LW_Preach_Glad".Translate(r.name.Named("NAME"), ideo.name.Named("FAITH"), town.Label.Named("TOWN"), town.Faction.Name.Named("FACTION"),
            gained.ToStringWithSign().Named("GOODWILL")).Resolve(), town, MessageTypeDefOf.PositiveEvent);
    }

    /// <summary>Whoever preaches there is silenced for good; who comes home during the ban waits for its end.</summary>
    private static void Forbid(LivingWorldComponent comp, List<PreacherRecord> preachers, Settlement town, Ideo ideo)
    {
        PreacherRecord first = preachers[0];
        int change = Answer(comp, town, -BanGoodwill, LWHistoryDefOf.LW_SpreadAnotherFaith);
        first.answeredBy = town.Faction.loadID;
        first.banUntil = Now + GenDate.TicksPerYear;
        foreach (PreacherRecord r in preachers) r.left = 0f;
        string text = "LW_Preach_Forbidden".Translate(town.Faction.Name.Named("FACTION"), ideo.name.Named("FAITH"), town.Label.Named("TOWN"),
            Names(preachers).Named("NAMES")).Resolve();
        if (change != 0) text += " " + "LW_Preach_Goodwill".Translate(change.ToStringWithSign().Named("GOODWILL")).Resolve();
        MessageLines.Send(text, town, MessageTypeDefOf.NegativeEvent);
        ChronicleEventDef def = LWChronicleDefOf.LW_ColonyFaithForbidden;
        comp.chronicle.RecordIfAvailable(def, def.text.Formatted(town.Faction.Name.Named("FACTION"), ideo.name.Named("FAITH"), Faction.OfPlayer.Name.Named("COLONY"),
            town.Label.Named("SETTLEMENT")).Resolve(), town.Faction, Faction.OfPlayer, wo: town, silent: true);
    }

    /// <summary>Their rulers answer with goodwill, as far as a year allows: all answers of one faction together stay within what a filled aid request gives. What it moved.</summary>
    private static int Answer(LivingWorldComponent comp, Settlement town, int wanted, HistoryEventDef reason)
    {
        Faction f = town.Faction;
        int spent = 0;
        comp.lw_faithAnswers?.RemoveAll(a => Now - a.tick >= GenDate.TicksPerYear);
        foreach (FaithAnswer a in comp.lw_faithAnswers ?? Enumerable.Empty<FaithAnswer>())
            if (a.factionId == f.loadID) spent += a.amount;
        // The goodwill beneath: what is shown can be held down for a while, as during an attack on one of their towns.
        int room = Mathf.Max(0, AidRequests.FilledGoodwill - spent), before = f.BaseGoodwillWith(Faction.OfPlayer);
        int most = Mathf.Min(Mathf.Abs(wanted), room), change = Math.Sign(wanted) * most;
        // The game adds up to a quarter when goodwill moves towards its natural level.
        while (Mathf.Abs(f.CalculateAdjustedGoodwillChange(Faction.OfPlayer, change)) > most) change -= Math.Sign(wanted);
        if (change != 0) f.TryAffectGoodwillWith(Faction.OfPlayer, change, canSendMessage: false, canSendHostilityLetter: true, reason: reason, lookTarget: town);
        int moved = f.BaseGoodwillWith(Faction.OfPlayer) - before;
        if (moved != 0) (comp.lw_faithAnswers ??= new List<FaithAnswer>()).Add(new FaithAnswer { factionId = f.loadID, amount = Mathf.Abs(moved), tick = Now });
        return moved;
    }

    // ---- The town's tab ----

    /// <summary>
    /// The share of the colony's ideoligion in the town, who brought it, who preaches it and how it stands. A faith the colony followed before gets its own
    /// line, by its name, while somebody preaches it or the rulers forbid it. Null when there is nothing to tell.
    /// </summary>
    internal static string TabLine(CompSettlementLife s)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (!Dlc.FaithSpread || comp?.lw_preachers == null || Faction.OfPlayer.ideos?.PrimaryIdeo is not { } ours) return null;
        Settlement town = s.Settlement;
        string faith = Faiths.KeyOf(ours);
        var asked = (town.ID, Now / GenDate.TicksPerHour, version, TownMix.Get(s.faithKeys, s.faithShares, faith), faith,
            town.Faction?.loadID ?? -1, town.Faction?.leader?.Ideo, Tributaries.HeldFor(town) != null);
        if (lineFor == asked) return line;
        lineFor = asked;
        var lines = new List<string>();
        foreach (IGrouping<string, PreacherRecord> of in In(comp, town.ID).GroupBy(r => r.faith).OrderBy(g => g.Key == faith ? 0 : 1))
        {
            int ban = BanEnd(comp, town, of.Key);
            if (Faiths.Resolve(of.Key) is not { } ideo || ideo != ours && ban < 0 && !of.Any(r => r.left > 0f)) continue;
            lines.Add(FaithLine(s, ideo, of.ToList(), ban, ideo == ours));
        }
        line = lines.Count == 0 ? null : string.Join("\n", lines);
        return line;
    }

    private static string FaithLine(CompSettlementLife s, Ideo ideo, List<PreacherRecord> all, int ban, bool present)
    {
        List<PreacherRecord> past = all.FindAll(r => r.left <= 0f), active = all.FindAll(r => r.left > 0f);
        string text = (present ? "LW_Preach_Tab" : "LW_Preach_TabFormer").Translate(ideo.name.Named("FAITH"),
            TownMix.Get(s.faithKeys, s.faithShares, Faiths.KeyOf(ideo)).ToStringPercent("0.#").Named("SHARE")).Resolve();
        if (ban < 0) text += BanWarning(s.Settlement, ideo);
        if (past.Count > 0) text += " " + "LW_Preach_TabPast".Translate(Names(past).Named("NAMES")).Resolve();
        if (ban >= 0) text += " " + "LW_Preach_TabBan".Translate((ban - Now).ToStringTicksToPeriod(allowSeconds: false).Named("TIME")).Resolve();
        if (active.Count > 0) text += " " + (ban >= 0 ? "LW_Preach_TabWaiting" : "LW_Preach_TabActive").Translate(Names(active).Named("NAMES")).Resolve();
        return text;
    }

    private static string Names(List<PreacherRecord> who)
    {
        if (who.Count <= NamesShown) return who.Select(r => r.name).ToCommaList(useAnd: true);
        return "LW_Preach_More".Translate(who.Take(NamesShown).Select(r => r.name).ToCommaList().Named("NAMES"), (who.Count - NamesShown).Named("COUNT")).Resolve();
    }
}
