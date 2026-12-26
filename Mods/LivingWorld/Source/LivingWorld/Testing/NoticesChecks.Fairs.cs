using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    internal static partial class NoticesChecks
    {
        static partial void RegisterFairs()
        {
            bool ran = false;
            AutoTest.AfterReload.Add(() =>
            {
                FairReceipts();
                CheckFairDates();
                ran = true;
            });
            AutoTest.Checks.Add(() => ran ? Array.Empty<string>() : new[] { "notices fairs: midpoint checks did not run" });
        }

        private static void CheckFairDates()
        {
            const int day = GenDate.TicksPerDay, hour = GenDate.TicksPerHour, year = GenDate.TicksPerYear;
            const int now = day + 7, next = now + day, justEligible = next - 30 * day - 1;
            long? Check(long abs, int lastFair, float longitude = 0, int lastDaily = now) =>
                Shocks.ExpectedFairCheck(now, abs, lastDaily, lastFair, longitude, Twelfth.First);
            if (Check(year - 1, justEligible) != next || Check(-1, justEligible) != next
                || Check(year - day + 1, justEligible, 15) != next || Check(year - day + 1, justEligible, -15) != next + day
                || Check(year - hour, justEligible, lastDaily: now - hour + 1) != next)
                throw new InvalidOperationException("forecast missed a local boundary or the hourly daily-check phase");
            if (Check(year - 1, justEligible + 1) != next + day || Check(year - 1, justEligible + 2) != next + day
                || Check(year, now + GenDate.TicksPerTwelfth - 30 * day - 1) != null)
                throw new InvalidOperationException("forecast must use the strict cooldown and exclude the end of the fair twelfth");
        }

        internal static IArchivable FairReceipts() => FairReceipts(null);

        internal static IArchivable FairReceipts(Action<ChoiceLetter> observe)
        {
            const int day = GenDate.TicksPerDay, previewTick = 31 * day + 7;
            using var random = Rand.Block(0);
            var comp = TraceContext.Live ?? throw new InvalidOperationException("no live fair world");
            PlanetTile home = Neighbourhood.Home.Tile;
            var life = comp.activeSettlements.Where(s => s.Active && !s.Settlement.Faction.HostileTo(Faction.OfPlayer))
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(home, s.Settlement.Tile)).First();
            Settlement town = life.Settlement;
            var longLat = Find.WorldGrid.LongLatOf(town.Tile);
            var clock = Find.TickManager;
            int boundary = GenDate.TicksPerYear + (int)life.FairTwelfth * GenDate.TicksPerTwelfth;
            long openingAbs = boundary - GenDate.LocalTicksOffsetFromLongitude(longLat.x) + day - 1;
            var policy = LivingWorldMod.Stored.letterPolicy;
            int days = LivingWorldMod.Stored.digestDays;
            var oldTime = (clock.TicksGame, clock.gameStartAbsTick, clock.CurTimeSpeed, comp.lastDailyTick);
            var oldTown = (life.population, life.prosperity, life.recentTrade, life.lastFairTicks, life.fairUntilTicks, life.fairNoticeTicks, town.trader);
            var active = comp.activeSettlements.ToArray();
            var chronicle = comp.chronicle.Snapshot();
            var nextId = AccessTools.FieldRefAccess<LivingWorldComponent, int>("nextId");
            int oldId = nextId(comp);
            var ids = Find.UniqueIDsManager;
            var nextMessageId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextMessageID");
            var nextLetterId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextLetterID");
            var oldReceiptIds = (nextMessageId(ids), nextLetterId(ids));
            var range = Traverse.Create(typeof(Neighbourhood));
            var rangeFields = new[] { range.Field("cachedTile"), range.Field("cachedTick"), range.Field("cachedReach") };
            var rangeValues = rangeFields.Select(field => field.GetValue()).ToArray();
            var archive = Find.Archive.ArchivablesListForReading;
            var archived = archive.ToArray();
            var live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            var letters = Find.LetterStack.LettersListForReading;
            var queue = AccessTools.FieldRefAccess<LetterStack, List<Letter>>("letterQueue")(Find.LetterStack);
            var (liveBefore, lettersBefore, queueBefore) = (live.ToArray(), letters.ToArray(), queue.ToArray());
            try
            {
                comp.activeSettlements.Clear();
                comp.activeSettlements.Add(life);
                LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
                comp.chronicle.PendingDigest.Clear();
                life.population = DefDatabase<SettlementTierDef>.AllDefsListForReading.First(t => t.order == 2).minPopulation;
                life.prosperity = 0.8f;
                life.lastFairTicks = life.fairNoticeTicks = FactionState.Never;
                life.fairUntilTicks = -1;
                town.trader = new Settlement_TraderTracker(town);
                clock.gameStartAbsTick = (int)openingAbs - previewTick - day;
                clock.DebugSetTicksGame(previewTick);
                comp.lastDailyTick = previewTick + GenDate.TicksPerTwelfth;
                Shocks.DailyStep(comp, 0f);
                if (life.fairNoticeTicks != previewTick || comp.chronicle.Count != chronicle.entries.Count)
                    throw new InvalidOperationException("an empty forecast must still stamp the one-shot notice gate: " +
                        $"stamp {life.fairNoticeTicks} expected {previewTick}, now {life.TwelfthNow} fair {life.FairTwelfth} holds={life.HoldsFairs} on={life.FairOn}, " +
                        $"distance {Find.WorldGrid.ApproxDistanceInTiles(home, town.Tile):F1} of {Neighbourhood.Radius(home, Shocks.FairInviteRange):F1}, entries {comp.chronicle.Count - chronicle.entries.Count}");
                life.fairNoticeTicks = FactionState.Never;
                comp.lastDailyTick = previewTick;
                LivingWorldMod.Stored.digestDays = 15;
                comp.chronicle.ForceDigest();
                Shocks.DailyStep(comp, 0f);
                if (life.fairNoticeTicks != previewTick || life.FairOn) throw new InvalidOperationException("preview must stamp at the daily check without opening the fair");
                ChronicleEntry planned = comp.chronicle.Count == chronicle.entries.Count + 1 ? comp.chronicle.entries[^1] : null;
                if (planned?.def != LWChronicleDefOf.LW_FairPlanned || planned.worldObjectId != town.ID || planned.fairOpeningTick != previewTick + day
                    || comp.chronicle.PendingDigest.Contains(planned.id))
                    throw new InvalidOperationException("a preview for tomorrow waited for a 15-day digest");
                var preview = letters.Except(lettersBefore).OfType<ChoiceLetter>().SingleOrDefault(l => l.Text.Resolve().Contains(planned.text));
                foreach (Letter letter in letters.Except(lettersBefore).ToArray()) Find.LetterStack.RemoveLetter(letter);

                LivingWorldMod.Stored.letterPolicy = LetterPolicy.All;
                comp.chronicle.Announce(planned);
                var own = letters.Except(lettersBefore).SingleOrDefault();
                if (own?.def != LetterDefOf.NeutralEvent || own.lookTargets.PrimaryTarget.WorldObject != town
                    || comp.chronicle.PendingDigest.Contains(planned.id))
                    throw new InvalidOperationException("every notable event missed the fair preview");
                Find.LetterStack.RemoveLetter(own);
                LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;

                // A previously queued forecast must also be dropped if the issue slips to opening day.
                comp.chronicle.PendingDigest.Add(planned.id);
                life.prosperity = 0.4f;
                clock.DebugSetTicksGame(comp.lastDailyTick = previewTick + day);
                Shocks.DailyStep(comp, 0f);
                comp.chronicle.ForceDigest();
                if (life.FairOn || life.lastFairTicks != FactionState.Never || !letters.SequenceEqual(lettersBefore))
                    throw new InvalidOperationException("the fair must skip its forecast date when the town loses prosperity");

                string expected = GenDate.DateFullStringAt(openingAbs, longLat);
                Log.Message($"[LivingWorld:test] notices fairs preview: {planned.text}");
                if (preview == null || !planned.text.Contains(expected))
                    throw new InvalidOperationException($"the preview does not tell of the fair on {expected}: {planned.text}");

                life.prosperity = 0.8f;
                clock.DebugSetTicksGame(comp.lastDailyTick = previewTick + 2 * day);
                bool pricing = LivingWorldMod.Stored.marketPrices;
                try
                {
                    LivingWorldMod.Stored.marketPrices = false;
                    Shocks.DailyStep(comp, 0f);
                }
                finally { LivingWorldMod.Stored.marketPrices = pricing; }
                var opening = letters.Except(lettersBefore).SingleOrDefault(l => l.Label == "LW_FairLabel".Translate(town.Label));
                if (opening is not ChoiceLetter fair || !fair.Text.Resolve().Contains(GenDate.DateFullStringAt(GenTicks.TicksAbs, longLat))
                    || fair.Text.Resolve().Contains("%")) throw new InvalidOperationException("M2: undated fair or unconditional price promise");
                if (opening?.def != LetterDefOf.PositiveEvent || opening.lookTargets.PrimaryTarget.WorldObject != town
                    || life.lastFairTicks != previewTick + 2 * day || life.fairUntilTicks != previewTick + 9 * day
                    || life.fairNoticeTicks != previewTick || comp.chronicle.Count != chronicle.entries.Count + 2)
                    throw new InvalidOperationException("opening must retain the Core letter, town jump, Chronicle entry and seven-day duration");

                observe?.Invoke(fair);
                return preview;
            }
            finally
            {
                (life.population, life.prosperity, life.recentTrade, life.lastFairTicks, life.fairUntilTicks, life.fairNoticeTicks, town.trader) = oldTown;
                comp.activeSettlements.Clear();
                comp.activeSettlements.AddRange(active);
                comp.chronicle.Restore(chronicle);
                LivingWorldMod.Stored.letterPolicy = policy;
                LivingWorldMod.Stored.digestDays = days;
                nextId(comp) = oldId;
                clock.DebugSetTicksGame(oldTime.TicksGame);
                (clock.gameStartAbsTick, clock.CurTimeSpeed, comp.lastDailyTick) = (oldTime.gameStartAbsTick, oldTime.CurTimeSpeed, oldTime.lastDailyTick);
                for (int i = 0; i < rangeFields.Length; i++) rangeFields[i].SetValue(rangeValues[i]);
                live.Clear();
                live.AddRange(liveBefore);
                foreach (Letter letter in letters.Except(lettersBefore).ToArray())
                    Find.LetterStack.RemoveLetter(letter);
                queue.RemoveAll(l => !queueBefore.Contains(l));
                archive.Clear();
                archive.AddRange(archived);
                (nextMessageId(ids), nextLetterId(ids)) = oldReceiptIds;
                if (!archive.SequenceEqual(archived) || !live.SequenceEqual(liveBefore)
                    || !letters.SequenceEqual(lettersBefore) || !queue.SequenceEqual(queueBefore)
                    || (nextMessageId(ids), nextLetterId(ids)) != oldReceiptIds)
                    throw new InvalidOperationException("the fair fixture left synthetic receipts or changed receipt IDs");
            }
        }
    }
}
