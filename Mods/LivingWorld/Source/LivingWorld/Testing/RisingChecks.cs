using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Plan "rising": the colony pays the founders of an occupied town for its rising (Systems/Rising.cs). Every case makes a town of one
/// people the occupied town of another and puts the world back; a case that finds no such pair fails the plan.</summary>
internal static class RisingChecks
{
    private static float Pace => LivingWorldMod.Settings.pace;
    private static readonly List<string> problems = new();
    private static int cases;
    private static bool finished, reloaded;
    private static int savedTown = -1, savedUntil;

    internal static void Register()
    {
        if (AutoTest.Plan != "rising") return;
        AutoTest.OnBegin.Add(Run);
        AutoTest.BeforeSave.Add(StageSave);
        AutoTest.AfterReload.Add(AfterReload);
        AutoTest.Checks.Add(() =>
        {
            Expect(finished, "the cases did not run to the end");
            Expect(reloaded, "the save was not read back");
            Log.Message($"[LivingWorld:test] rising: {cases} checks, {problems.Count} problems");
            return problems;
        });
    }

    private static void Expect(bool ok, string message)
    {
        cases++;
        if (!ok) problems.Add("rising: " + message);
    }

    private static void Run()
    {
        foreach (Action<Fixture> run in new Action<Fixture>[] { Calm, ProsperityRecovers, HookedForNow, Sent, OnTheDay, SameDice, NoDrawBelowTheLine, Lapse, Moot, SoldOn, AtPeace, SwitchedOff, PreviewChangesNothing })
        {
            try
            {
                using var fixture = new Fixture();
                run(fixture);
                Log.Message($"[LivingWorld:test] rising {run.Method.Name}: done, {problems.Count} problems so far");
            }
            catch (Exception e) { problems.Add($"rising: {run.Method.Name} threw {e}"); }
        }
        finished = true;
    }

    // ---- Cases ----

    /// <summary>A town long used to its masters stays under the line with the silver too: nothing can be sent and nothing is taken.</summary>
    private static void Calm(Fixture f)
    {
        f.Town.occupiedSinceTicks = SimClock.Now - 4 * GenDate.TicksPerYear;
        f.Town.stock[LWDefOf.LW_Food.index] = 1e12f; // isolate calm from a later famine
        f.Town.prosperity = 1f;
        f.Town.unrest = 0.1f;
        CompSettlementLife paid = f.Town.Trial();
        paid.risingUntil = int.MaxValue;
        float most = 0f;
        for (int day = 0; day < Tuning.T.risingDays; day++)
        {
            SettlementEconomy.DailyStep(paid, f.OccupierState, Pace, f.Comp.AtWar(f.OccupierState));
            most = Mathf.Max(most, paid.unrest);
        }
        if (most >= Rebellion.RiseUnrest) throw new InvalidOperationException($"the calm town reaches {most:F2} with the silver: the case cannot tell");
        Rising.Offer offer = f.Offer();
        string calm = "LW_Rising_NoHope".Translate(f.Town.Settlement.Label.Named("TOWN")).Resolve();
        Expect(offer != null && offer.Days == -1 && offer.Refusal == calm, $"a town that gets to {most:F2} at most is offered: {offer}");
        if (offer == null) return;
        int silver = Demands.ColonySilver(f.Home);
        Expect(Rising.Send(f.Comp, offer) == null && PlayerDiplomacy.EnvoyTo(f.Founders) == null && Demands.ColonySilver(f.Home) == silver, "an envoy left, or silver was taken, for a town too calm to rise");
        Dialog_Diplomacy desk = f.OpenDesk();
        object row = f.Row(desk);
        Expect(row != null && CommsHubChecks.Field<string>(row, "disabled") == calm, "the envoy screen does not refuse the calm town with its reason");
        Expect(row == null || CommsHubChecks.Field<string>(row, "desc")?.Contains(f.Town.unrest.ToStringPercent()) == true, "the row of the calm town does not tell its unrest");
    }

    private static void ProsperityRecovers(Fixture f)
    {
        CompSettlementLife town = f.Town.Trial();
        town.occupiedSinceTicks = SimClock.Now - 4 * GenDate.TicksPerYear;
        (town.population, town.prosperity, town.unrest, town.hooked) = (300f, 0.1f, 0.3f, 0f);
        town.faithKeys = null;
        town.consumptionPerCapita = new float[Commodities.Count]; // full stores throughout
        float average = f.Comp.initialAvgSettlements;
        var holdings = f.OccupierState.settlements;
        var saved = holdings.ToArray();
        try
        {
            f.Comp.initialAvgSettlements = 0f; // cap four
            holdings.Clear();
            holdings.AddRange(Enumerable.Repeat(town, f.Comp.AtWar(f.OccupierState) ? 9 : 11));
            Expect(Rising.OfferFor(f.Comp, f.Founders, town, 0) is { Days: -1, Refusal: not null },
                "the forecast sold a rising that prosperity recovery prevents");
        }
        finally
        {
            holdings.Clear();
            holdings.AddRange(saved);
            f.Comp.initialAvgSettlements = average;
        }
    }

    private static void HookedForNow(Fixture f)
    {
        f.Town.occupiedSinceTicks = SimClock.Now - 4 * GenDate.TicksPerYear;
        f.Town.stock[LWDefOf.LW_Food.index] = 1e12f; // isolate recovery from a later famine
        f.Town.prosperity = 0.3f;
        int Day(bool recover)
        {
            CompSettlementLife trial = f.Town.Trial();
            trial.risingUntil = int.MaxValue;
            for (int day = 1; day <= Tuning.T.risingDays; day++)
            {
                trial.occupiedSinceTicks -= GenDate.TicksPerDay;
                SettlementEconomy.DailyStep(trial, f.OccupierState, Pace, f.Comp.AtWar(f.OccupierState));
                if (trial.unrest >= Rebellion.RiseUnrest) return day;
                if (recover) trial.hooked *= Mathf.Pow(1f - 1f / Tuning.T.drugRecoveryDays, Pace);
            }
            return -1;
        }
        float hooked = f.Town.hooked;
        try
        {
            int told = 0;
            for (float share = 0.02f; share <= Tuning.T.drugShareMax; share += 0.01f)
                foreach (float unrest in new[] { 0.1f, 0.3f, 0.5f })
                {
                    (f.Town.hooked, f.Town.unrest) = (share * f.Town.population, unrest);
                    int real = Day(recover: true);
                    if (real == Day(recover: false)) continue;
                    told++;
                    Rising.Offer offer = f.Offer();
                    Expect(offer != null && offer.Days == real, $"{share:P0} hooked, unrest {unrest}: the offer says day {offer?.Days}, with the recovery it is {real}");
                }
            Expect(told > 0, "no share of addicts makes a difference to the day: the case cannot tell");
        }
        finally { f.Town.hooked = hooked; }
    }

    private static void Sent(Fixture f)
    {
        float people = f.Town.population;
        f.Town.population = 300f;
        Expect(Rising.Price(f.Town) == 1900, $"a town of 300 costs {Rising.Price(f.Town)}, expected 1900");
        f.Town.population = people;
        Dialog_Diplomacy desk = f.OpenDesk();
        int travel = CommsHubChecks.Field<int>(desk, "previewedTravel");
        Rising.Offer offer = f.Offer(travel);
        object row = f.Row(desk);
        Expect(offer is { Refusal: null } && offer.Days > travel / GenDate.TicksPerDay, $"an angry occupied town is not offered, or rises before the envoy is there: {offer}");
        Expect(row != null && CommsHubChecks.Field<string>(row, "disabled") == null, "the envoy screen has no row to send for the occupied town: " + (row == null ? "no row" : CommsHubChecks.Field<string>(row, "disabled")));
        if (offer == null || row == null) return;
        string text = CommsHubChecks.Field<string>(row, "desc");
        Expect(text.Contains("Closed gates") && text.Contains("grudge") && CommsHubChecks.Field<string>(row, "sure").Contains("silver comes back"),
            "the preview omits a delay, the grudge or the refund: " + text);
        Expect(text == Rising.Describe(offer), "the row does not show the offer: " + text);
        foreach (string told in new[] { CountLabel.Days(offer.Days), CountLabel.Days(Tuning.T.risingDays), f.Town.unrest.ToStringPercent(), Rebellion.RiseUnrest.ToStringPercent(),
            Rising.GoodwillChange(f.Occupier, Tuning.T.risingOccupierGoodwill).ToStringWithSign(), Rising.GoodwillChange(f.Founders, Tuning.T.risingFounderGoodwill).ToStringWithSign() })
            Expect(text.Contains(told), $"the preview does not tell {told}: {text}");
        Expect(!text.Contains('{') && !text.Contains("LW_"), "the preview is not filled in: " + text);
        int silver = Demands.ColonySilver(f.Home);
        CommsHubChecks.Field<Action>(row, "send")();
        WorldParty envoy = PlayerDiplomacy.EnvoyTo(f.Founders);
        Expect(envoy != null && Mathf.RoundToInt(envoy.silver) == offer.Price && silver - Demands.ColonySilver(f.Home) == offer.Price, "the envoy did not leave with exactly the price");
        if (envoy == null) return;
        Expect(envoy.mission == (byte)EnvoyMission.PlayerBackRising && envoy.recordId == f.Town.Settlement.ID && envoy.secondFactionId == f.Occupier.loadID, "the envoy does not name the town and its occupier");
        string inspect = envoy.GetInspectString();
        Expect(!inspect.Contains("LW_") && !PlayerDiplomacy.EnvoyStatus(envoy).Contains("LW_"), "the envoy's texts are not translated: " + inspect);
        float treasury = f.FoundersState.treasury;
        int letters = Find.LetterStack.LettersListForReading.Count;
        PlayerDiplomacy.Answer(envoy);
        Expect(envoy.silver == 0f && Mathf.Abs(f.FoundersState.treasury - treasury - offer.Price) <= 0.5f, "the founders do not hold the silver");
        Expect(f.Town.risingUntil == SimClock.Now + Tuning.T.risingDays * GenDate.TicksPerDay && Rising.UnrestTerm(f.Town) == Tuning.T.risingUnrest, "the silver is not at work in the town");
        Expect(Find.LetterStack.LettersListForReading.Count == letters + 1, "the answer did not come as one letter");
        Expect(Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Any(l => l.Text.Resolve().Contains("Closed gates can delay it")), "the payment letter promises an immediate rising");
        Expect(f.Offer()?.Refusal == "LW_Rising_Already".Translate(f.Town.Settlement.Label.Named("TOWN")).Resolve(), "a town already paid for is offered again");
    }

    /// <summary>With the real daily steps it rises on the first day at the line and on none before; the price in goodwill and grudge is paid once.</summary>
    private static void OnTheDay(Fixture f)
    {
        f.Back();
        int told = Rising.DaysToRise(f.Comp, f.Town, 0), day = 0;
        int loss = Rising.GoodwillChange(f.Occupier, Tuning.T.risingOccupierGoodwill), gain = Rising.GoodwillChange(f.Founders, Tuning.T.risingFounderGoodwill);
        int withOccupier = f.Occupier.BaseGoodwillWith(Faction.OfPlayer), withFounders = f.Founders.BaseGoodwillWith(Faction.OfPlayer), mark = f.LastEntry();
        float grudge = Diplomacy.GrudgeAgainst(f.OccupierState, Faction.OfPlayer);
        bool up = false;
        while (!up && day < Tuning.T.risingDays)
        {
            day++;
            float unrest = 0f;
            f.Only(() =>
            {
                SettlementEconomy.DailyStep(f.Town, f.OccupierState, Pace, f.Comp.AtWar(f.OccupierState));
                unrest = f.Town.unrest;
                Rebellion.DailyStep(f.Comp, Pace);
            });
            up = f.Town.Settlement.Faction == f.Founders;
            Expect(up == unrest >= Rebellion.RiseUnrest, $"day {day}: unrest {unrest:F3}, risen {up}");
            if (up != unrest >= Rebellion.RiseUnrest) return;
        }
        Expect(up && Math.Abs(day - told) <= 1, $"it rose on day {day}, the preview said {told}");
        if (!up) return;
        void Answered(string when)
        {
            Expect(f.Occupier.BaseGoodwillWith(Faction.OfPlayer) == withOccupier + loss, $"{when}: goodwill with the occupier went {withOccupier} to {f.Occupier.BaseGoodwillWith(Faction.OfPlayer)}, the preview said {loss}");
            Expect(f.Founders.BaseGoodwillWith(Faction.OfPlayer) == withFounders + gain, $"{when}: goodwill with the founders went {withFounders} to {f.Founders.BaseGoodwillWith(Faction.OfPlayer)}, the preview said {gain}");
            float more = Diplomacy.GrudgeAgainst(f.OccupierState, Faction.OfPlayer) - grudge;
            Expect(Mathf.Abs(more - Tuning.T.risingGrudge) <= 0.01f, $"{when}: the occupier's grudge grew by {more:F1}");
            List<ChronicleEntry> entries = f.Since(mark, LWChronicleDefOf.LW_RisingBacked);
            Expect(entries.Count == 1 && f.Since(mark, LWChronicleDefOf.LW_TownLiberated).Count == 0, $"{when}: {entries.Count} entries of a backed rising, {f.Since(mark, LWChronicleDefOf.LW_TownLiberated).Count} of another");
            Expect(entries.All(e => e.involvesPlayer && e.text.Contains(Faction.OfPlayer.Name) && e.text.Contains(f.Occupier.Name) && e.text.Contains(f.Founders.Name)), $"{when}: the entry does not name the colony and both peoples: " + string.Join(" | ", entries.Select(e => e.text)));
        }
        Expect(!f.Town.Occupied && f.Town.risingUntil == -1, "the town that rose is still occupied or still paid for");
        Answered("on the day");
        f.Only(() => Rebellion.DailyStep(f.Comp, Pace));
        Answered("the day after");
    }

    /// <summary>Without a backed rising (never paid for, or run out) the daily step takes the same draw with the same chance as ever, and no other.</summary>
    private static void SameDice(Fixture f)
    {
        const float pace = 20f;
        int hits = 0, misses = 0;
        for (int seed = 1; seed <= 60 && (hits == 0 || misses < 20); seed++)
        {
            f.Stage();
            f.Town.unrest = 0.9f;
            f.Town.risingUntil = seed % 2 == 0 ? SimClock.Now - 1 : -1;
            Rand.PushState(seed);
            bool rises = Rand.Chance(0.004f * pace * (f.Town.unrest - 0.5f) * 10f);
            float next = Rand.Value;
            Rand.PopState();
            if (rises && hits > 0) continue;
            int mark = f.LastEntry();
            float after = -1f;
            Rand.PushState(seed);
            try
            {
                f.Only(() => Rebellion.DailyStep(f.Comp, pace));
                after = Rand.Value;
            }
            finally { Rand.PopState(); }
            bool rose = f.Town.Settlement.Faction == f.Founders;
            Expect(rose == rises, $"seed {seed}: the old rule says {rises}, the town rose: {rose}");
            if (rises)
            {
                hits++;
                Expect(f.Since(mark, LWChronicleDefOf.LW_TownLiberated).Count == 1 && f.Since(mark, LWChronicleDefOf.LW_RisingBacked).Count == 0, $"seed {seed}: a rising of its own is told as a paid one");
            }
            else
            {
                misses++;
                Expect(after == next, $"seed {seed}: the next number is {after}, before the change it was {next}");
            }
        }
        Expect(hits > 0 && misses > 0, $"{hits} hits and {misses} misses: the case cannot tell");
    }

    private static void NoDrawBelowTheLine(Fixture f)
    {
        f.Back();
        f.Town.unrest = Rebellion.RiseUnrest - 0.01f;
        Rand.PushState(5);
        float next = Rand.Value;
        Rand.PopState();
        float after;
        Rand.PushState(5);
        try
        {
            f.Only(() => Rebellion.DailyStep(f.Comp, 1000f));
            after = Rand.Value;
        }
        finally { Rand.PopState(); }
        Expect(after == next && f.Town.Settlement.Faction == f.Occupier && Rising.Backed(f.Town), "a backed town under the line rose, took a draw or lost its backing");
    }

    /// <summary>The last day counts; after it the backing is gone, and nobody hears of it.</summary>
    private static void Lapse(Fixture f)
    {
        f.Town.risingUntil = SimClock.Now;
        f.Only(() => Rebellion.DailyStep(f.Comp, Pace));
        Expect(f.Town.risingUntil == SimClock.Now && Rising.Backed(f.Town), "the backing ended before its last day was over");
        f.Town.risingUntil = SimClock.Now - 1;
        Expect(Rising.UnrestTerm(f.Town) == 0f, "silver that ran out still stirs the town");
        int entries = f.Comp.chronicle.Count, letters = Find.LetterStack.LettersListForReading.Count, messages = f.Messages.Count;
        var standing = f.Standing();
        f.Only(() => Rebellion.DailyStep(f.Comp, Pace));
        Expect(f.Town.risingUntil == -1 && f.Town.Settlement.Faction == f.Occupier, "the backing that ran out stays on the town, or the town rose");
        Expect(f.Comp.chronicle.Count == entries && Find.LetterStack.LettersListForReading.Count == letters && f.Messages.Count == messages && f.Standing() == standing, "the end of the time made news or changed a relation");
    }

    /// <summary>The town is no longer theirs to take back when the envoy arrives: the silver comes home.</summary>
    private static void Moot(Fixture f)
    {
        Rising.Offer offer = f.Offer();
        WorldParty envoy = offer == null ? null : Rising.Send(f.Comp, offer);
        Expect(envoy != null, $"the envoy was not sent: {offer}, {PlayerDiplomacy.CannotSend(f.Founders)}");
        if (envoy == null) return;
        var before = Find.LetterStack.LettersListForReading.ToList();
        f.Town.originalFactionId = f.Occupier.loadID;
        float treasury = f.FoundersState.treasury;
        PlayerDiplomacy.Answer(envoy);
        Expect(Find.LetterStack.LettersListForReading.Except(before).OfType<ChoiceLetter>().Any(l => l.Text.Resolve().Contains("rising in " + f.Town.Settlement.Label)),
            "the refusal does not name the intended rising");
        Expect(Mathf.RoundToInt(envoy.silver) == offer.Price && f.FoundersState.treasury == treasury && f.Town.risingUntil == -1 && envoy.phase == PartyPhase.Returning, "the silver for a rising that cannot be does not come home");
    }

    private static void SoldOn(Fixture f)
    {
        f.Back();
        int mark = f.LastEntry();
        var standing = f.Standing();
        SettlementOps.Capture(f.Town.Settlement, f.Founders);
        Expect(f.Town.risingUntil == -1 && f.Since(mark, LWChronicleDefOf.LW_RisingBacked).Count == 0 && f.Standing() == standing, "a town that changed hands by arms is still paid for, or the colony answered for it");
    }

    private static void AtPeace(Fixture f)
    {
        f.Back();
        Expect(Rising.UnrestTerm(f.Town) == Tuning.T.risingUnrest, "the control: a backed town has no term");
        f.Relation(f.Founders, f.Occupier, FactionRelationKind.Neutral, 0);
        Expect(!Rising.Backed(f.Town) && Rising.UnrestTerm(f.Town) == 0f && f.Offer() == null, "founders at peace with the occupier are still paid to take the town");
    }

    private static void SwitchedOff(Fixture f)
    {
        f.Back();
        LivingWorldSettings s = LivingWorldMod.Stored;
        var was = (s.allowConquest, s.simulateDiplomacy, s.simulateEconomy);
        try
        {
            foreach (string off in new[] { "conquest", "diplomacy", "economy" })
            {
                (s.allowConquest, s.simulateDiplomacy, s.simulateEconomy) = (off != "conquest", off != "diplomacy", off != "economy");
                Expect(Rising.UnrestTerm(f.Town) == 0f && f.Offer() == null, $"with {off} off a rising is still offered or at work");
            }
        }
        finally { (s.allowConquest, s.simulateDiplomacy, s.simulateEconomy) = was; }
    }

    /// <summary>The preview tries the daily step on copies: a step that starts to send news or to touch more than its town fails here.</summary>
    private static void PreviewChangesNothing(Fixture f)
    {
        string State() => string.Join("/", f.Town.unrest, f.Town.prosperity, f.Town.population, f.Town.garrison, f.Town.hunger, f.Town.famineDays, f.Town.growthState, f.Town.recentTrade,
            f.Town.occupiedSinceTicks, f.Town.risingUntil, string.Join(",", f.Town.stock), f.Town.producedDaily == null ? "-" : string.Join(",", f.Town.producedDaily),
            f.Town.importsDaily == null ? "-" : string.Join(",", f.Town.importsDaily), f.OccupierState.treasury, f.FoundersState.treasury, f.Comp.IdHighWater, f.Comp.chronicle.Revision,
            Find.LetterStack.LettersListForReading.Count, f.Messages.Count, f.Standing(), Traverse.Create(typeof(Rand)).Property("StateCompressed").GetValue<ulong>());
        string before = State();
        Rising.Offer offer = f.Offer(3 * GenDate.TicksPerDay);
        string text = offer == null ? null : Rising.Describe(offer);
        string after = State();
        Expect(text != null && before == after, $"the preview changed the world:\n{before}\n{after}");
        Expect(offer == null || offer.Days > 3, $"the town rises on day {offer?.Days}, the envoy arrives on day 3");
    }

    // ---- Save ----

    private static void StageSave()
    {
        CompSettlementLife town = LivingWorldComponent.Instance.activeSettlements.FirstOrDefault(s => s.Active);
        if (town == null) return;
        savedTown = town.parent.ID;
        savedUntil = town.risingUntil = SimClock.Now + 30 * GenDate.TicksPerDay;
    }

    private static void AfterReload()
    {
        CompSettlementLife town = LivingWorldComponent.Instance.activeSettlements.FirstOrDefault(s => s.parent.ID == savedTown);
        reloaded = true;
        Expect(town != null && town.risingUntil == savedUntil, $"the backing of town {savedTown} came back as {town?.risingUntil}, saved was {savedUntil}");
        Expect(LivingWorldComponent.Instance.activeSettlements.All(s => s == town || s.risingUntil == -1), "a town that was never paid for has a backing after the load");
        if (town != null) town.risingUntil = -1;
    }

    // ---- Fixture ----

    /// <summary>One town of the occupier made a town the founders lost a while ago: restless, poor, fed. The founders are the occupier's enemies and receive the colony's envoys.</summary>
    internal sealed class Fixture : IDisposable
    {
        internal readonly LivingWorldComponent Comp = LivingWorldComponent.Instance;
        internal readonly Map Home = Neighbourhood.Home;
        internal readonly Faction Founders, Occupier;
        internal readonly FactionState FoundersState, OccupierState;
        internal readonly CompSettlementLife Town;
        internal readonly List<Message> Messages = Traverse.Create(typeof(Messages)).Field("liveMessages").GetValue<List<Message>>();
        private readonly List<(Faction a, Faction b, FactionRelationKind kind, int goodwill)> relations = new();
        private readonly List<(FactionState fs, float treasury, int envoy, List<Grievance> grievances)> states = new();
        private readonly CompSettlementLife was;
        private readonly HashSet<WorldParty> parties = new(WorldParty.All);
        private readonly List<Letter> letters = Find.LetterStack.LettersListForReading.ToList();
        private readonly List<Thing> silver = new();
        private readonly List<Dialog_Diplomacy> desks = new();

        internal Fixture()
        {
            bool Fits(Faction f) => Diplomacy.Diplomatic(f) && FactionState.IsSimulated(f) && !Tributaries.WasClient(f) && Comp.ExistingStateFor(f)?.settlements.Count > 1;
            List<Faction> all = Comp.livingStates.Select(s => s.faction).Where(Fits).ToList();
            Founders = all.FirstOrDefault(f => PlayerDiplomacy.EnvoyTo(f) == null && PlayerDiplomacy.Destination(f, Home) != null);
            foreach (Faction f in all.Where(f => f != Founders))
            {
                Settlement seat = SettlementOps.CapitalOf(f);
                Town ??= Comp.ExistingStateFor(f).settlements.FirstOrDefault(s => s.Active && s.HasEconomyProfile && s.Settlement != seat && !Rebellion.TiedDown(s.Settlement, f));
            }
            if (Founders == null || Town == null) throw new InvalidOperationException("SKIPPED (required): no two peoples with towns, one of them in reach of an envoy");
            Occupier = Town.Settlement.Faction;
            FoundersState = Comp.StateFor(Founders);
            OccupierState = Comp.StateFor(Occupier);
            was = Town.Trial();
            foreach ((Faction a, Faction b) in new[] { (Founders, Occupier), (Founders, Faction.OfPlayer), (Occupier, Faction.OfPlayer) })
                foreach ((Faction x, Faction y) in new[] { (a, b), (b, a) })
                    relations.Add((x, y, x.RelationWith(y).kind, x.RelationWith(y).baseGoodwill));
            foreach (FactionState fs in new[] { FoundersState, OccupierState })
                states.Add((fs, fs.treasury, fs.lastPlayerEnvoyTick, fs.grievances
                    .Select(g => new Grievance { otherFactionId = g.otherFactionId, amount = g.amount, reason = g.reason, sinceTicks = g.sinceTicks }).ToList()));
            // Before the first tick vanilla has no goodwill numbers yet, and the preview would tell them without its adjustment.
            Find.GoodwillSituationManager.RecalculateAll(canSendHostilityChangedLetter: false);
            for (int left = 4000; left > 0;)
            {
                Thing stack = ThingMaker.MakeThing(ThingDefOf.Silver);
                stack.stackCount = Math.Min(left, stack.def.stackLimit);
                left -= stack.stackCount;
                if (GenPlace.TryPlaceThing(stack, Home.Center, Home, ThingPlaceMode.Near, out Thing placed) && !silver.Contains(placed)) silver.Add(placed);
            }
            Stage();
        }

        /// <summary>The start of every case (and of every try inside one): the occupier holds the town, which was the founders'.</summary>
        internal void Stage()
        {
            if (Town.Settlement.Faction != Occupier) SettlementOps.Capture(Town.Settlement, Occupier);
            CopyTown();
            Town.originalFactionId = Founders.loadID;
            Town.occupiedSinceTicks = SimClock.Now - 10 * GenDate.TicksPerDay;
            Town.unrest = 0.5f;
            Town.prosperity = 0.4f;
            Town.risingUntil = -1;
            foreach (CommodityDef c in Commodities.All) Town.stock[c.index] = Town.TargetStock(c);
            Relation(Founders, Occupier, FactionRelationKind.Hostile, -80);
            Relation(Founders, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
            Relation(Occupier, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
            FoundersState.lastPlayerEnvoyTick = FactionState.Never;
        }

        /// <summary>The silver is at work, as after the envoy's answer.</summary>
        internal void Back() => Town.risingUntil = SimClock.Now + Tuning.T.risingDays * GenDate.TicksPerDay;

        internal Rising.Offer Offer(int travelTicks = 0) => Rising.OfferFor(Comp, Founders, Town, travelTicks);

        internal void Relation(Faction a, Faction b, FactionRelationKind kind, int goodwill)
        {
            foreach (FactionRelation r in new[] { a.RelationWith(b), b.RelationWith(a) }) (r.kind, r.baseGoodwill) = (kind, goodwill);
        }

        internal (int, int, float, float) Standing() => (Occupier.BaseGoodwillWith(Faction.OfPlayer), Founders.BaseGoodwillWith(Faction.OfPlayer),
            Diplomacy.GrudgeAgainst(OccupierState, Faction.OfPlayer), Diplomacy.GrudgeAgainst(FoundersState, Faction.OfPlayer));

        internal int LastEntry() => Comp.chronicle.entries.Count == 0 ? -1 : Comp.chronicle.entries[^1].id;

        internal List<ChronicleEntry> Since(int id, ChronicleEventDef def) => Comp.chronicle.entries.Where(e => e.id > id && e.def == def && e.worldObjectId == Town.Settlement.ID).ToList();

        /// <summary>Only this town in the daily lists.</summary>
        internal void Only(Action step)
        {
            List<CompSettlementLife> all = Comp.activeSettlements.ToList();
            Comp.activeSettlements.Clear();
            Comp.activeSettlements.Add(Town);
            try { step(); }
            finally
            {
                Comp.activeSettlements.Clear();
                Comp.activeSettlements.AddRange(all);
            }
        }

        internal Dialog_Diplomacy OpenDesk()
        {
            var desk = new Dialog_Diplomacy(Founders);
            Find.WindowStack.Add(desk);
            desks.Add(desk);
            return desk;
        }

        internal object Row(Dialog_Diplomacy desk)
        {
            string label = "LW_Rising_Option".Translate(Town.Settlement.Label.Named("TOWN"), Rising.Price(Town).Named("SILVER")).Resolve();
            return CommsHubChecks.Field<System.Collections.IList>(desk, "options").Cast<object>().FirstOrDefault(r => CommsHubChecks.Field<string>(r, "label") == label);
        }

        private void CopyTown()
        {
            (Town.population, Town.prosperity, Town.garrison, Town.unrest, Town.hunger) = (was.population, was.prosperity, was.garrison, was.unrest, was.hunger);
            (Town.famineDays, Town.famineAnnounced, Town.recentTrade, Town.growthState) = (was.famineDays, was.famineAnnounced, was.recentTrade, was.growthState);
            (Town.originalFactionId, Town.occupiedSinceTicks, Town.risingUntil) = (was.originalFactionId, was.occupiedSinceTicks, was.risingUntil);
            Town.stock = (float[])was.stock.Clone();
            Town.importsDaily = (float[])was.importsDaily?.Clone();
            Town.producedDaily = (float[])was.producedDaily?.Clone();
        }

        public void Dispose()
        {
            foreach (Dialog_Diplomacy desk in desks) Find.WindowStack.TryRemove(desk, doCloseSound: false);
            foreach (WorldParty p in WorldParty.All.Where(p => !parties.Contains(p) && p.PlayerEnvoy).ToList())
            {
                p.silver = 0f; // the fixture's own silver: it does not come home
                p.Disband();
            }
            if (Town.Settlement.Faction != Occupier) SettlementOps.Capture(Town.Settlement, Occupier);
            CopyTown();
            foreach ((FactionState fs, float treasury, int envoy, List<Grievance> grievances) in states)
            {
                (fs.treasury, fs.lastPlayerEnvoyTick) = (treasury, envoy);
                fs.grievances.Clear();
                fs.grievances.AddRange(grievances);
            }
            foreach ((Faction a, Faction b, FactionRelationKind kind, int goodwill) in relations)
            {
                FactionRelation r = a.RelationWith(b);
                (r.kind, r.baseGoodwill) = (kind, goodwill);
            }
            foreach (Thing t in silver)
                if (!t.Destroyed) t.Destroy();
            foreach (Letter l in Find.LetterStack.LettersListForReading.Except(letters).ToList()) Find.LetterStack.RemoveLetter(l);
            Comp.RebuildIndexes(seedMissing: false);
        }
    }
}

public static partial class UiTour
{
    /// <summary>The envoy screen with the offer to back a rising, for a people hostile to the colony: the most rows it can have above the fold.</summary>
    static partial void AddRisingSteps(List<(string, Action)> steps) => steps.Add(("envoy-rising", () =>
    {
        CloseDialogs();
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        CameraJumper.TryHideWorld();
        var fixture = new RisingChecks.Fixture();
        HoldTraceFixture(fixture.Dispose);
        fixture.Relation(fixture.Founders, Faction.OfPlayer, FactionRelationKind.Hostile, -80);
        if (fixture.Row(fixture.OpenDesk()) == null) throw new InvalidOperationException("envoy-rising: the envoy screen has no row for the occupied town");
    }));
}
