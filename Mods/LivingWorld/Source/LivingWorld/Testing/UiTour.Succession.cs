using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        private static MainTabWindow_History successionPanel;
        private static Message successionMessage;
        private static QuickSearchWidget successionSearch;

        static partial void RegisterSuccessionTour() => AddTraceStep("merchant-succession", MerchantSuccessionShot);

        private static void MerchantSuccessionShot()
        {
            CleanUpInvite();
            CommissionChecks.SuccessionFixture fixture = CommissionChecks.PrepareSuccession();
            if (fixture == null)
                throw new InvalidOperationException("Merchant succession SKIP: no eligible nearest town for a vanilla trader caravan.");

            var harmony = new Harmony("urekd.livingworld.test.uitour.succession");
            var drawPage = AccessTools.DeclaredMethod(typeof(MainTabWindow_History), "DoMessagesPage");
            var currentTab = AccessTools.DeclaredField(typeof(MainTabWindow_History), "curTab");
            var showMessages = AccessTools.DeclaredField(typeof(MainTabWindow_History), "showMessages");
            var showLetters = AccessTools.DeclaredField(typeof(MainTabWindow_History), "showLetters");
            (object tab, object messages, object letters) = (currentTab.GetValue(null), showMessages.GetValue(null), showLetters.GetValue(null));
            TimeSpeed speed = Find.TickManager.CurTimeSpeed;
            CommissionChecks.SuccessionArrival arrival = null;
            HoldTraceFixture(() =>
            {
                try
                {
                    harmony.Unpatch(drawPage, HarmonyPatchType.Postfix, harmony.Id);
                    if (Find.MainTabsRoot.OpenTab?.TabWindow == successionPanel) Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                    currentTab.SetValue(null, tab);
                    showMessages.SetValue(null, messages);
                    showLetters.SetValue(null, letters);
                    successionSearch?.Reset();
                    successionPanel = null;
                    successionMessage = null;
                    successionSearch = null;
                    arrival?.Dispose();
                }
                finally
                {
                    fixture.Dispose();
                    Find.TickManager.CurTimeSpeed = speed;
                }
            });

            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            if (!fixture.Retire()) throw new InvalidOperationException("The merchant did not retire with a funded commission for their heir.");
            ThingDef good = fixture.heir.commissionDef;
            int count = fixture.heir.commissionCount;
            bool IsHandoff(string text) => CommissionChecks.HandoffTextMatches(text, fixture.heir, fixture.predecessor, fixture.town, good, count, agreement: true);
            arrival = fixture.Arrival();
            if (!arrival.Execute(fixture.town) || !arrival.HeirSwapped || fixture.heir.visits != 1)
                throw new InvalidOperationException("The vanilla trader caravan did not bring the new merchant.");

            Message[] archived = arrival.MerchantMessages;
            if (archived.Length != 1 || !IsHandoff(archived[0].text))
                throw new InvalidOperationException("The heir's handoff did not reach the vanilla archive with the predecessor, town and complete agreement.");
            // The fixture's own order (Commissions.Accept archives a "taken" message on the predecessor) would add a second row to the
            // predecessor-name search; the handoff alone is what the shot shows. SuccessionArchive.Restore() puts the archive back.
            foreach (Message other in Find.Archive.ArchivablesListForReading.OfType<Message>()
                .Where(m => m != archived[0] && m.lookTargets?.TryGetPrimaryTarget().Thing == fixture.predecessor.pawn).ToArray())
                Find.Archive.Remove(other);
            successionMessage = archived[0];

            CameraJumper.TryHideWorld();
            Find.Selector.ClearSelection();
            Find.WorldSelector.ClearSelection();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            nextFrame = () =>
            {
                MainButtonDef history = DefDatabase<MainButtonDef>.GetNamed("History");
                Find.MainTabsRoot.SetCurrentTab(history, playSound: false);
                successionPanel = (MainTabWindow_History)history.TabWindow;
                var page = Traverse.Create(successionPanel);
                page.Field("tabs").GetValue<List<TabRecord>>().Single(t => t.label == "Messages".Translate().Resolve()).clickedAction();
                page.Field("messagesScrollPos").SetValue(Vector2.zero);
                showMessages.SetValue(null, true);
                showLetters.SetValue(null, false);
                successionSearch = page.Field("quickSearchWidget").GetValue<QuickSearchWidget>();
                string name = fixture.predecessor.name;
                successionSearch.filter.Text = name[..Math.Min(name.Length, successionSearch.maxSearchTextLength)];
                harmony.Patch(drawPage, postfix: new HarmonyMethod(typeof(UiTour), nameof(ReportSuccessionDetail)));
                ExpectTraceRepaint(successionPanel, rows => rows.Count == 1 && rows[0] == successionMessage.text && IsHandoff(rows[0]));
            };
        }

        private static void ReportSuccessionDetail(MainTabWindow_History __instance, bool __runOriginal)
        {
            if (!__runOriginal || successionPanel == null || __instance != successionPanel || successionMessage == null
                || Event.current?.type != EventType.Repaint) return;
            successionSearch?.Focus();
            if (!ExpectsTraceRepaint(successionPanel)) return;

            var page = Traverse.Create(__instance);
            int selected = page.Field("displayedMessageIndex").GetValue<int>();
            List<IArchivable> archive = Find.Archive.ArchivablesListForReading;
            var rendered = page.Field("truncationCache").GetValue<Dictionary<string, string>>();
            if (selected >= 0 && selected < archive.Count && ReferenceEquals(archive[selected], successionMessage)
                && rendered.TryGetValue(successionMessage.text, out string detail))
                TraceRepaint(successionPanel, new[] { detail });
        }
    }
}
