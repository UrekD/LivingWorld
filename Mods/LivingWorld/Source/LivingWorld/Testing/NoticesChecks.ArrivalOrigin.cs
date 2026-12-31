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
        static partial void RegisterArrivalOrigin()
        {
            var problems = new List<string> { "arrival origin: the midpoint reload did not run the checks" };
            AutoTest.AfterReload.Add(() => BridgeChecks.CheckArrivalNotices(problems));
            AutoTest.Checks.Add(() => problems);
        }

        internal static StandardLetter ArriveForNotice(Map map, Settlement town, bool expected = true, Action<WorldParty> prepare = null)
        {
            var parms = new IncidentParms { target = map, faction = town.Faction, points = 300f };
            if (!DispatchPreferred(IncidentDefOf.TraderCaravanArrival, parms, town)
                || WorldParty.All.SingleOrDefault(p => p.deferredParms == parms) is not { } party)
                throw new InvalidOperationException("could not dispatch the arrival notice fixture");
            prepare?.Invoke(party);
            var before = Find.LetterStack.LettersListForReading.ToHashSet();
            if (Bridge.ExecuteDeferred(party, ContextKind.Trade) != expected)
                throw new InvalidOperationException("unexpected deferred arrival result");
            return Find.LetterStack.LettersListForReading.OfType<StandardLetter>().LastOrDefault(l => !before.Contains(l)
                && l.relatedFaction == town.Faction && l.def == LetterDefOf.PositiveEvent);
        }
    }

    public static partial class BridgeChecks
    {
        private static string arrivalCase;
        private static StandardLetter nativeReceipt, lookalike;
        private static string originalArrivalText;
        private static LookTargets originalArrivalTargets;

        private static void ObserveNotice(Letter let, ref int delayTicks)
        {
            if (nativeReceipt != null || let is not StandardLetter standard || !standard.Text.RawText.Contains("is approaching.")) return;
            (nativeReceipt, originalArrivalText, originalArrivalTargets) = (standard, standard.Text.RawText, standard.lookTargets);
            if (arrivalCase == "delayed") delayTicks = 60;
            if (arrivalCase != "nested") return;
            lookalike = (StandardLetter)LetterMaker.MakeLetter(standard.Label, standard.Text, standard.def, standard.lookTargets, standard.relatedFaction);
            Find.LetterStack.ReceiveLetter(lookalike);
        }

        private static bool RefuseNoticeRendezvous(Predicate<IntVec3> extraValidator) => arrivalCase != "rendezvous" || extraValidator == null;

        private const string ForeignLine = "One of them was here before.";

        private static void WriteIntoNotice(ref TaggedString baseLetterText)
        {
            if (arrivalCase == "added") baseLetterText += "\n\n" + ForeignLine;
            if (arrivalCase == "rewritten") baseLetterText = "Somebody comes. " + baseLetterText;
        }

        internal static void CheckArrivalNotices(List<string> problems)
        {
            problems.Clear();
            Map map = Find.AnyPlayerHomeMap;
            Settlement town = NoticesChecks.DepartureTown(map) ?? throw new InvalidOperationException("No town for the arrival checks");
            Settlement foreign = Find.WorldObjects.Settlements.First(s => s.Faction != null && s.Faction != town.Faction);
            using var hooks = new InviteFaultProbe();
            hooks.Patch(AccessTools.DeclaredMethod(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
                new[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) }), nameof(ObserveNotice), prefix: true);
            hooks.Patch(AccessTools.DeclaredMethod(typeof(RCellFinder), nameof(RCellFinder.TryFindRandomSpotJustOutsideColony),
                new[] { typeof(IntVec3), typeof(Map), typeof(Pawn), typeof(IntVec3).MakeByRefType(), typeof(Predicate<IntVec3>) }),
                nameof(RefuseNoticeRendezvous), prefix: true);
            foreach (string kind in new[] { "delayed", "rendezvous", "nested", "snapshot", "unknown" }) Check(kind);
            // Another mod's own patch on the letter (They Remember adds a line): the town is still named, unless it rewrote the first sentence.
            hooks.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker), nameof(IncidentWorker.SendIncidentLetter)), nameof(WriteIntoNotice), prefix: true);
            foreach (string kind in new[] { "added", "rewritten" }) Check(kind);

            void Check(string kind)
            {
                arrivalCase = kind;
                void Expect(bool ok, string what) { if (!ok) problems.Add($"arrival origin ({kind}): {what}"); }
                var mark = AidMark.Take(map, departedPawns: true);
                var stats = BridgeStats.Take();
                var isolation = Isolation.Take(map, new[] { town.Faction });
                var before = (Find.TickManager.CurTimeSpeed, Prefs.AutomaticPauseMode, AidComp.IdHighWater, LivingWorldMod.Stored.figures);
                var ids = AccessTools.GetDeclaredFields(typeof(UniqueIDsManager)).Where(f => !f.IsStatic && f.FieldType == typeof(int)).ToArray();
                var oldIds = ids.Select(f => f.GetValue(Find.UniqueIDsManager)).ToArray();
                try
                {
                    Prefs.AutomaticPauseMode = AutomaticPauseMode.AnyLetter;
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                    LivingWorldMod.Stored.figures = false;
                    var shown = NoticesChecks.ArriveForNotice(map, town, expected: kind != "rendezvous", prepare: party =>
                    {
                        if (kind is "snapshot" or "unknown") party.originId = foreign.ID;
                        if (kind == "unknown") party.originName = null;
                        if (kind == "nested") party.originName = "Stale dispatch name";
                    });
                    var receipt = nativeReceipt ?? throw new InvalidOperationException("native letter was not observed");
                    Expect(kind == "delayed" ? shown == null : ReferenceEquals(shown, receipt), "the stack did not keep the native receipt");
                    Expect(receipt.lookTargets == originalArrivalTargets, "the native targets changed");
                    if (kind is "delayed" or "rendezvous" or "unknown" or "rewritten")
                    {
                        Expect(receipt.Text.RawText == originalArrivalText, "fallback changed the native wording");
                        return;
                    }
                    int suffix = originalArrivalText.IndexOf("\n\n", StringComparison.Ordinal);
                    string lead = $"A caravan from {town.Label} ({town.Faction.NameColored.RawText}) has arrived.";
                    Expect(receipt.Text.RawText.StartsWith(lead, StringComparison.Ordinal), "missing exact dispatch town " + town.Label);
                    Expect(suffix >= 0 && receipt.Text.RawText.EndsWith(originalArrivalText[suffix..], StringComparison.Ordinal), "native warning or relations changed");
                    Expect(Find.TickManager.Paused && Find.Archive.Contains(receipt), "native pause or archive entry was lost");
                    if (kind == "added") Expect(receipt.Text.RawText.EndsWith(ForeignLine, StringComparison.Ordinal), "the other mod's line was lost");
                    if (kind == "nested")
                    {
                        Expect(lookalike?.Text.RawText == originalArrivalText && lookalike.lookTargets == originalArrivalTargets, "foreign letter was edited");
                        Log.Message("[LivingWorld:test] arrival origin receipt: " + receipt.Text.Resolve().StripTags().Split('\n')[0]);
                    }
                }
                catch (Exception e) { problems.Add($"arrival origin ({kind}): {e}"); }
                finally
                {
                    (Find.TickManager.CurTimeSpeed, Prefs.AutomaticPauseMode, LivingWorldMod.Stored.figures) =
                        (before.CurTimeSpeed, before.AutomaticPauseMode, before.figures);
                    AccessTools.FieldRefAccess<LetterStack, List<Letter>>(Find.LetterStack, "letterQueue").Remove(nativeReceipt);
                    nativeReceipt = lookalike = null;
                    originalArrivalTargets = null;
                    mark.Cleanup(map);
                    if (isolation.Restore() is { } fault) problems.Add("arrival origin isolation: " + fault);
                    AccessTools.FieldRefAccess<LivingWorldComponent, int>("nextId")(AidComp) = before.IdHighWater;
                    for (int i = 0; i < ids.Length; i++) ids[i].SetValue(Find.UniqueIDsManager, oldIds[i]);
                    CloseCounters(stats, problems, "arrival origin");
                }
            }
        }
    }
}
