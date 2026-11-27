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
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class FamiliarFacesTour
        {
            private static bool Prepare() =>
                (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                    ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

            private static void Postfix(bool __runOriginal)
            {
                if (!__runOriginal || steps is not { Count: > 0 } || steps[0].name != "map"
                    || firstTraceStep < 0 || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
                steps.Insert(endTraceStep++, ("familiar-faces", ShowFamiliarFaces));
            }
        }

        private static void ShowFamiliarFaces()
        {
            if (!KnownVoices.CanRead(out var comp))
            {
                nextFrame = ShowFamiliarFaces;
                return;
            }
            var town = comp.activeSettlements.First(t => t.Active && t.Settlement.Faction is { IsPlayer: false }).Settlement;
            var figure = new Figure { id = 11091, name = "Nera Flint", role = FigureRole.Merchant, visits = 1,
                homeName = town.Label, factionId = town.Faction.loadID, firstColonyVisitAbs = SimClock.TicksAbs, lastColonyVisitAbs = SimClock.TicksAbs };
            var button = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            var window = (MainTabWindow_Chronicle)button.TabWindow;
            var fields = Traverse.Create(window);
            var pages = fields.Field("pages").GetValue<List<ChroniclePage>>();
            int index = pages.FindIndex(page => page is Page_People);
            var (original, current, tab, worldMode) =
                (pages[index], fields.Field("current").GetValue<int>(), Find.MainTabsRoot.OpenTab, Find.World.renderer.wantedMode);
            var preview = new FamiliarFacesPreview(comp, new List<Figure> { figure });
            HoldTraceFixture(() =>
            {
                pages[index] = original;
                window.SelectPage(current);
                Find.MainTabsRoot.SetCurrentTab(tab, playSound: false);
                Find.World.renderer.wantedMode = worldMode;
            });
            CloseDialogs();
            CameraJumper.TryHideWorld();
            pages[index] = preview;
            Find.MainTabsRoot.SetCurrentTab(button, playSound: false);
            window.SelectPage(index);
            string date = GenDate.DateFullStringAt(figure.firstColonyVisitAbs, Vector2.zero);
            ExpectTraceRepaint(preview, rows => rows.SequenceEqual(new[] { figure.name,
                $"{figure.RoleLabel.CapitalizeFirst()} ({town.Faction.Name})", "LW_People_Status_Active".Translate().Resolve(),
                "LW_People_FirstVisit".Translate(date).Resolve() }));
        }

        private sealed class FamiliarFacesPreview(LivingWorldComponent comp, List<Figure> figures) : Page_People
        {
            public override void Draw(Rect rect)
            {
                var original = comp.figures;
                comp.figures = figures;
                try { base.Draw(rect); }
                finally { comp.figures = original; }
            }
        }
    }
}
