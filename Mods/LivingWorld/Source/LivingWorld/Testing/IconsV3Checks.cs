using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.MovementChecks;

namespace LivingWorld.Testing
{
    /// <summary>
    /// The v3 icon check: where a v3 icon exists, no Living World command, gizmo, overlay-menu glyph or movement-legend header may
    /// resolve to <see cref="BaseContent.BadTex"/>, null or a vanilla stand-in. Runs from the UiTour.IconsV3 steps (focused or full);
    /// every assertion throws through <see cref="Require"/> so the tour reports the failing surface. The asset set is checked against
    /// the installed PNG paths, the wired sites against the production factories themselves - never against a copy of the mapping.
    /// </summary>
    internal static class IconsV3Checks
    {
        private const string Tag = "[LivingWorld:ui] icons-v3: ";

        /// <summary>Every installed v3 candidate (the 41 approved on 2026-12-19) plus the v2 borders glyph the eighth menu row reuses.</summary>
        internal static readonly (string Name, Func<Texture2D> Load, string Path)[] Installed =
        {
            ("SendAbroad", () => LWIcons.SendAbroad, "LivingWorld/Commands/SendAbroad"),
            ("HireBand", () => LWIcons.HireBand, "LivingWorld/Commands/HireBand"),
            ("Diplomacy", () => LWIcons.Diplomacy, "LivingWorld/Commands/Diplomacy"),
            ("Stewardship", () => LWIcons.Stewardship, "LivingWorld/Commands/Stewardship"),
            ("TributeRate", () => LWIcons.TributeRate, "LivingWorld/Commands/TributeRate"),
            ("TributeGoods", () => LWIcons.TributeGoods, "LivingWorld/Commands/TributeGoods"),
            ("Gift", () => LWIcons.Gift, "LivingWorld/Commands/Gift"),
            ("ReleaseTown", () => LWIcons.ReleaseTown, "LivingWorld/Commands/ReleaseTown"),
            ("AskHome", () => LWIcons.AskHome, "LivingWorld/Commands/AskHome"),
            ("Introduce", () => LWIcons.Introduce, "LivingWorld/Commands/Introduce"),
            ("OrderGoods", () => LWIcons.OrderGoods, "LivingWorld/Commands/OrderGoods"),
            ("SellNow", () => LWIcons.SellNow, "LivingWorld/Commands/SellNow"),
            ("ReturnBody", () => LWIcons.ReturnBody, "LivingWorld/Commands/ReturnBody"),
            ("RetryCollection", () => LWIcons.RetryCollection, "LivingWorld/Commands/RetryCollection"),
            ("BringHome", () => LWIcons.BringHome, "LivingWorld/Commands/BringHome"),
            ("Off", () => LWIcons.Off, "LivingWorld/Overlay/Off"),
            ("WarFronts", () => LWIcons.WarFronts, "LivingWorld/Overlay/WarFronts"),
            ("TradeRoutes", () => LWIcons.TradeRoutes, "LivingWorld/Overlay/TradeRoutes"),
            ("Prosperity", () => LWIcons.Prosperity, "LivingWorld/Overlay/Prosperity"),
            ("Shortage", () => LWIcons.Shortage, "LivingWorld/Overlay/Shortage"),
            ("Faiths", () => LWIcons.Faiths, "LivingWorld/Overlay/Faiths"),
            ("Movement", () => LWIcons.Movement, "LivingWorld/Overlay/Movement"),
            ("Borders", () => LWIcons.Borders, "LivingWorld/UI/Borders"),
            ("PlayerCaravan", () => LWIcons.PlayerCaravan, "LivingWorld/Legend/PlayerCaravan"),
            ("NpcCaravan", () => LWIcons.NpcCaravan, "LivingWorld/Legend/NpcCaravan"),
            ("Pods", () => LWIcons.Pods, "LivingWorld/Legend/Pods"),
            ("ImperialShuttle", () => LWIcons.ImperialShuttle, "LivingWorld/Legend/ImperialShuttle"),
            ("PassengerShuttle", () => LWIcons.PassengerShuttle, "LivingWorld/Legend/PassengerShuttle"),
            ("Gravship", () => LWIcons.Gravship, "LivingWorld/Legend/Gravship"),
            ("OtherFlight", () => LWIcons.OtherFlight, "LivingWorld/Legend/OtherFlight"),
            ("MapDetail", () => LWIcons.MapDetail, "LivingWorld/Features/MapDetail"),
            ("MoveLegend", () => LWIcons.MoveLegend, "LivingWorld/Features/MoveLegend"),
            ("ResizeLegend", () => LWIcons.ResizeLegend, "LivingWorld/Features/ResizeLegend"),
            ("MarketDay", () => LWIcons.MarketDay, "LivingWorld/Features/MarketDay"),
            ("Charter", () => LWIcons.Charter, "LivingWorld/Features/Charter"),
            ("PeaceTerms", () => LWIcons.PeaceTerms, "LivingWorld/Features/PeaceTerms"),
            ("Asylum", () => LWIcons.Asylum, "LivingWorld/Features/Asylum"),
            ("Exchange", () => LWIcons.Exchange, "LivingWorld/Features/Exchange"),
            ("Pursuit", () => LWIcons.Pursuit, "LivingWorld/Features/Pursuit"),
            ("Patrol", () => LWIcons.Patrol, "LivingWorld/Features/Patrol"),
            ("Rebuild", () => LWIcons.Rebuild, "LivingWorld/Features/Rebuild"),
            ("Healer", () => LWIcons.Healer, "LivingWorld/Features/Healer"),
        };

        /// <summary>I1: all 42 icons load from their installed path, none is BadTex.</summary>
        internal static void AssertAssetSet()
        {
            List<string> bad = new List<string>();
            foreach ((string name, Func<Texture2D> load, string path) in Installed)
            {
                Texture2D viaClass = null, viaFinder = null;
                try { viaClass = load(); } catch (Exception e) { bad.Add($"{name}: threw {e.Message}"); continue; }
                viaFinder = ContentFinder<Texture2D>.Get(path, reportFailure: false);
                if (viaClass == null || viaClass == BaseContent.BadTex) bad.Add($"{name}: resolved to {(viaClass == null ? "null" : "BadTex")}");
                else if (viaFinder == null || viaFinder == BaseContent.BadTex) bad.Add($"{name}: the asset at {path} is missing");
                else if (!ReferenceEquals(viaClass, viaFinder)) bad.Add($"{name}: the class returned a different texture than the path");
            }
            Require(bad.Count == 0, $"{Tag}I1 asset set: {bad.Count} of {Installed.Length} icons unresolved - {string.Join("; ", bad)}");
            Log.Message(Tag + $"I1 asset set: {Installed.Length}/{Installed.Length} icons resolve from their installed paths");
        }

        /// <summary>I2: the overlay menu's first-level options each carry their mode's v3 glyph (Borders reuses the v2 glyph); the
        /// second-level shortage menu stays text. Reads the built options through reflection - the widget field, not a copy.</summary>
        internal static void AssertOverlayMenuIcons()
        {
            List<FloatMenuOption> options = WorldOverlay.MenuOptions();
            List<WorldOverlay.MenuEntry> entries = WorldOverlay.MenuEntries();
            Require(options.Count == entries.Count && entries.Count == WorldOverlay.ImplementedModes.Count,
                $"{Tag}I2 menu: {options.Count} options, {entries.Count} entries, {WorldOverlay.ImplementedModes.Count} implemented modes disagree");
            FieldInfo iconField = AccessTools.Field(typeof(FloatMenuOption), "iconTex");
            Require(iconField != null, $"{Tag}I2 menu: FloatMenuOption has no iconTex field (engine drift)");
            List<string> bad = new List<string>();
            for (int i = 0; i < entries.Count; i++)
            {
                Texture2D expected = MenuIcon(entries[i]);
                Texture2D actual = iconField.GetValue(options[i]) as Texture2D;
                if (expected == null || actual == null || actual == BaseContent.BadTex || !ReferenceEquals(actual, expected))
                    bad.Add($"{entries[i].label}: icon {(actual == null ? "null" : actual == BaseContent.BadTex ? "BadTex" : "wrong")}");
            }
            Require(bad.Count == 0, $"{Tag}I2 overlay menu: {bad.Count} rows without their v3 glyph - {string.Join("; ", bad)}");
            Log.Message(Tag + $"I2 overlay menu: {entries.Count} first-level rows carry their v3 glyph");
        }

        /// <summary>The glyph the menu row of a mode must carry (the mode picker's own order; Borders is the v2 art).</summary>
        private static Texture2D MenuIcon(WorldOverlay.MenuEntry entry)
        {
            // Match by the entry's own label against the mode labels, so the assertion follows the production menu, not a fixed list.
            foreach (WorldOverlayMode mode in WorldOverlay.ImplementedModes)
            {
                string label = mode == WorldOverlayMode.Shortage ? "LW_Overlay_Menu_Shortage".Translate().Resolve() : WorldOverlay.ModeLabel(mode).CapitalizeFirst();
                if (entry.label != label) continue;
                return mode switch
                {
                    WorldOverlayMode.Off => LWIcons.Off,
                    WorldOverlayMode.Borders => LWIcons.Borders,
                    WorldOverlayMode.WarFronts => LWIcons.WarFronts,
                    WorldOverlayMode.Trade => LWIcons.TradeRoutes,
                    WorldOverlayMode.Prosperity => LWIcons.Prosperity,
                    WorldOverlayMode.Shortage => LWIcons.Shortage,
                    WorldOverlayMode.Faiths => LWIcons.Faiths,
                    WorldOverlayMode.Movement => LWIcons.Movement,
                    _ => null,
                };
            }
            return null;
        }

        /// <summary>I3: the movement legend's header lookup gives the seven flight/caravan kinds their v3 art and keeps the eight
        /// party kinds on their installed art; unknown kinds stay on the null fallback (the drawn square).</summary>
        internal static void AssertLegendHeaderIcons()
        {
            MethodInfo partyIcon = AccessTools.Method(typeof(MovementLegend), "PartyIcon");
            Require(partyIcon != null, $"{Tag}I3 legend: MovementLegend.PartyIcon not found (engine drift)");
            Texture2D Look(MovementKind kind) => partyIcon.Invoke(null, new object[] { kind }) as Texture2D;
            List<string> bad = new List<string>();
            Check(bad, "PlayerCaravan", Look(MovementKind.PlayerCaravan), LWIcons.PlayerCaravan);
            Check(bad, "NpcCaravan", Look(MovementKind.NpcCaravan), LWIcons.NpcCaravan);
            Check(bad, "Pods", Look(MovementKind.Pods), LWIcons.Pods);
            Check(bad, "ImperialShuttle", Look(MovementKind.ImperialShuttle), LWIcons.ImperialShuttle);
            Check(bad, "PassengerShuttle", Look(MovementKind.PassengerShuttle), LWIcons.PassengerShuttle);
            Check(bad, "Gravship", Look(MovementKind.Gravship), LWIcons.Gravship);
            Check(bad, "OtherFlight", Look(MovementKind.OtherFlight), LWIcons.OtherFlight);
            // The eight party headers keep their own installed art (INVENTORY: KEEP).
            Check(bad, "Bandits(kept)", Look(MovementKind.Bandits), PartyIcons.Bandits);
            Check(bad, "WarBand(kept)", Look(MovementKind.WarBand), LWPartyDefOf.LW_WarBand?.Icon);
            Check(bad, "Merchants(kept)", Look(MovementKind.Merchants), LWPartyDefOf.LW_Merchants?.Icon);
            Check(bad, "Visitors(kept)", Look(MovementKind.Visitors), LWPartyDefOf.LW_Visitors?.Icon);
            Check(bad, "Envoy(kept)", Look(MovementKind.Envoy), LWPartyDefOf.LW_Envoy?.Icon);
            Check(bad, "Settlers(kept)", Look(MovementKind.Settlers), LWPartyDefOf.LW_Settlers?.Icon);
            Check(bad, "Tribute(kept)", Look(MovementKind.Tribute), LWPartyDefOf.LW_Tribute?.Icon);
            Require(Look(MovementKind.OtherParty) == null, $"{Tag}I3 legend: an unknown kind must stay on the fallback, not an icon");
            Require(bad.Count == 0, $"{Tag}I3 legend headers: {bad.Count} wrong - {string.Join("; ", bad)}");
            Log.Message(Tag + "I3 legend headers: the seven flight/caravan kinds carry their v3 art, the party kinds their own");
        }

        private static void Check(List<string> bad, string name, Texture2D actual, Texture2D expected)
        {
            if (actual == null || actual == BaseContent.BadTex || !ReferenceEquals(actual, expected))
                bad.Add($"{name}: {(actual == null ? "null" : actual == BaseContent.BadTex ? "BadTex" : "not the expected art")}");
        }

        /// <summary>I4: the stranded party's recover command carries the BringHome glyph (it had no icon at all before: BadTex).</summary>
        internal static void AssertStrandedPartyIcon(WorldParty party)
        {
            Require(party != null && !party.Destroyed, $"{Tag}I4 stranded: no party to check");
            Command_Action bringHome = party.GetGizmos().OfType<Command_Action>()
                .FirstOrDefault(c => c.defaultLabel == "LW_ReturnPassengers".Translate().Resolve());
            Require(bringHome != null, $"{Tag}I4 stranded: the party has no recover-passengers command (fixture stale?)");
            Require(bringHome.icon == LWIcons.BringHome && bringHome.icon != null && bringHome.icon != BaseContent.BadTex,
                $"{Tag}I4 stranded: the recover command's icon is {(bringHome.icon == null ? "null (drawn BadTex)" : bringHome.icon == BaseContent.BadTex ? "BadTex" : "not BringHome")}");
            Log.Message(Tag + "I4 stranded: the recover command carries BringHome");
        }

        /// <summary>I5: a held town's stewardship, rate, goods, gift and release commands and the town diplomacy button carry their
        /// v3 glyphs; no vanilla stand-in survives anywhere in the town's gizmo row.</summary>
        internal static void AssertHeldTownIcons(Settlement town)
        {
            Require(town != null && !town.Destroyed, $"{Tag}I5 town: no town to check");
            Command_Action stewardship = TributaryHistory.Command(town);
            Require(stewardship != null, $"{Tag}I5 town: the held town has no stewardship command");
            Require(stewardship.icon == LWIcons.Stewardship, $"{Tag}I5 town: stewardship icon is not the v3 glyph");
            List<Gizmo> tribute = Tributaries.Gizmos(town).ToList();
            HashSet<Texture> icons = tribute.Where(g => g is Command_Action c).Select(g => ((Command_Action)g).icon).ToHashSet();
            Require(icons.Count >= 3, $"{Tag}I5 town: the held town yielded {tribute.Count} tribute gizmos, expected at least rate/goods/release");
            List<string> vanilla = tribute.OfType<Command_Action>()
                .Where(c => c.icon == null || c.icon == BaseContent.BadTex
                    || ReferenceEquals(c.icon, ContentFinder<Texture2D>.Get("UI/Commands/Trade"))
                    || ReferenceEquals(c.icon, ContentFinder<Texture2D>.Get("UI/Commands/FulfillTradeRequest"))
                    || ReferenceEquals(c.icon, TexCommand.GatherSpotActive)
                    || ReferenceEquals(c.icon, TexCommand.ClearPrioritizedWork))
                .Select(c => c.defaultLabel).ToList();
            Require(vanilla.Count == 0, $"{Tag}I5 town: vanilla or missing icons on {string.Join(", ", vanilla)}");
            Require(icons.Contains(LWIcons.TributeRate) && icons.Contains(LWIcons.TributeGoods) && icons.Contains(LWIcons.ReleaseTown),
                $"{Tag}I5 town: the rate/goods/release v3 glyphs are not all on the row");
            Command_Action diplomacy = town.GetComponent<CompSettlementLife>()?.GetGizmos().OfType<Command_Action>()
                .FirstOrDefault(c => c.groupKey == 0x4C575444);
            Require(diplomacy != null && diplomacy.icon == LWIcons.Diplomacy,
                $"{Tag}I5 town: the diplomacy button's icon is {(diplomacy?.icon == null ? "null" : "not the v3 glyph")}");
            Log.Message(Tag + $"I5 town: {town.LabelCap} row carries Stewardship, the tribute glyphs and Diplomacy ({tribute.Count} tribute gizmos)");
        }

        /// <summary>I6: the crosshair pair - send abroad and hire a band - carry their own v3 faces, never the attack crosshair.
        /// Scans every active town's factories; logs how many gizmos it saw (zero eligible towns is a loud skip, not a pass).</summary>
        internal static void AssertCrosshairPair()
        {
            int abroad = 0, hire = 0;
            List<string> bad = new List<string>();
            foreach (CompSettlementLife life in LivingWorldComponent.Instance.activeSettlements)
            {
                foreach (Gizmo g in Abroad.Gizmos(life))
                {
                    abroad++;
                    if (g is Command_Action c && (c.icon == null || c.icon == BaseContent.BadTex || ReferenceEquals(c.icon, TexCommand.Attack) || !ReferenceEquals(c.icon, LWIcons.SendAbroad)))
                        bad.Add($"send abroad on {life.Settlement.LabelCap}: {(c.icon == null ? "null" : ReferenceEquals(c.icon, TexCommand.Attack) ? "attack crosshair" : "not SendAbroad")}");
                }
                foreach (Gizmo g in HiredBands.Gizmos(life))
                {
                    hire++;
                    if (g is Command_Action c && (c.icon == null || c.icon == BaseContent.BadTex || ReferenceEquals(c.icon, TexCommand.Attack) || !ReferenceEquals(c.icon, LWIcons.HireBand)))
                        bad.Add($"hire band on {life.Settlement.LabelCap}: {(c.icon == null ? "null" : ReferenceEquals(c.icon, TexCommand.Attack) ? "attack crosshair" : "not HireBand")}");
                }
            }
            Require(bad.Count == 0, $"{Tag}I6 crosshair pair: {string.Join("; ", bad)}");
            Log.Message(Tag + $"I6 crosshair pair: saw {abroad} send-abroad and {hire} hire gizmos, none on the attack crosshair"
                + (abroad + hire == 0 ? " (no eligible town in this world - the scan was vacuous)" : ""));
        }

        /// <summary>I7: the handover command shape keeps its vanilla fulfilment default for the commission delivered at the town
        /// (INVENTORY: KEEP); the per-caller override exists for SellNow and ReturnBody once wired.</summary>
        internal static void AssertHandoverDefault()
        {
            Command_Action plain = Handover.Command("LW_IconsV3_Probe", "d", "c", null, null);
            Texture2D fulful = ContentFinder<Texture2D>.Get("UI/Commands/FulfillTradeRequest");
            Require(plain.icon == fulful && fulful != null && fulful != BaseContent.BadTex,
                $"{Tag}I7 handover: the default command lost its fulfilment icon");
            Command_Action overridden = Handover.Command("LW_IconsV3_Probe", "d", "c", null, null, LWIcons.SellNow);
            Require(overridden.icon == LWIcons.SellNow,
                $"{Tag}I7 handover: the per-caller override did not reach the command");
            Log.Message(Tag + "I7 handover: the default keeps the fulfilment icon, a caller's override reaches its command");
        }
    }
}