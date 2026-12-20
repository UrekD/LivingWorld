using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using static LivingWorld.Testing.MovementChecks;

namespace LivingWorld.Testing
{
    /// <summary>v0.5 candidate (Map detail on the world map): the player looked for the Map detail setting on the
    /// world map and did not find it. This step opens the menu the world view button opens, requires the Map detail
    /// entry (it fails until the menu carries one), clicks it open, checks the three choices and the reset, writes
    /// the choice through the menu, puts the player's choice back and reopens the submenu fresh for the shot.</summary>
    public static partial class UiTour
    {
        static partial void AddMapDetailMenuSteps(List<(string, Action)> steps);

        // The submenu the entry opened, read off the window it added (the same list ToOptions built).
        private static readonly FieldInfo FloatMenuOptionsField = AccessTools.Field(typeof(FloatMenu), "options");

        static partial void AddMapDetailMenuSteps(List<(string, Action)> steps) => steps.Add(("map-detail-menu", MapDetailMenu));

        private static void MapDetailMenu()
        {
            CloseDialogs();
            CameraJumper.TryShowWorld();
            List<FloatMenuOption> options = WorldOverlay.WorldMapMenuOptions();
            FloatMenuOption entry = options.FirstOrDefault(o => o.Label.Contains("Map detail", StringComparison.Ordinal));
            Require(entry != null && entry.action != null,
                "map-detail-menu: the world overlay menu has no Map detail entry (the setting must be reachable on the world map)");
            Log.Message($"[LivingWorld:ui] map-detail-menu: {options.Count} entries, the Map detail entry reads '{entry.Label}'");
            FloatMenu sub = OpenMapDetailSubmenu(options, entry);
            var choices = (List<FloatMenuOption>)FloatMenuOptionsField.GetValue(sub);
            Require(choices is { Count: 4 },
                $"map-detail-menu: the submenu has {choices?.Count ?? 0} entries, expected the three choices and the reset");
            Require(choices[0].Label == "Current" && choices[1].Label == "Quiet" && choices[2].Label == "Colony-focused"
                    && choices[3].Label == "Reset map detail",
                $"map-detail-menu: the submenu reads [{string.Join(", ", choices.Select(c => c.Label))}], expected Current, Quiet, Colony-focused, Reset map detail");
            MapDetailLevel before = LivingWorldMod.Stored.mapDetail;
            try
            {
                Require(choices[1].action != null, "map-detail-menu: the Quiet choice has no action");
                choices[1].action();
                Require(LivingWorldMod.Stored.mapDetail == MapDetailLevel.Quiet,
                    $"map-detail-menu: choosing Quiet left the setting at {LivingWorldMod.Stored.mapDetail}");
            }
            finally
            {
                // The player's choice goes back, saved with it; the shot shows a submenu rebuilt after the restore.
                LivingWorldMod.Stored.mapDetail = before;
                LoadedModManager.GetMod<LivingWorldMod>().WriteSettings();
            }
            Find.WindowStack.TryRemove(sub, doCloseSound: false);
            OpenMapDetailSubmenu(options, entry);
            Log.Message($"[LivingWorld:ui] map-detail-menu: submenu open over the world map, the stored detail was {before}");
        }

        /// <summary>What a click on the entry does: the submenu opens over the menu, and the parent menu closes with the click.</summary>
        private static FloatMenu OpenMapDetailSubmenu(List<FloatMenuOption> options, FloatMenuOption entry)
        {
            var main = new FloatMenu(options) { vanishIfMouseDistant = false };
            Find.WindowStack.Add(main);
            entry.action();
            Find.WindowStack.TryRemove(main, doCloseSound: false);
            FloatMenu sub = Find.WindowStack.Windows.OfType<FloatMenu>().LastOrDefault();
            Require(sub != null, "map-detail-menu: the Map detail entry opened no submenu");
            sub.vanishIfMouseDistant = false;
            return sub;
        }
    }
}