using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

// Reflection only for the new members, so the file compiles without them and a red run shows the missing feature, not a broken test;
// cases never touch the player's own settings: every load and save works on a separate instance.
internal static class RelationMarksChecks
{
    private const string Tag = "[LivingWorld:relationmarks] ";
    private static readonly List<string> failures = new();
    private static int passed;
    private static readonly FieldInfo Raw = AccessTools.Field(typeof(LivingWorldSettings), "relationMarksRaw");
    private static readonly FieldInfo LastRaw = AccessTools.Field(typeof(LivingWorldSettings), "relationMarksLastRaw");
    private static readonly PropertyInfo Style = AccessTools.Property(typeof(LivingWorldSettings), "relationMarks");
    private static readonly PropertyInfo Last = AccessTools.Property(typeof(LivingWorldSettings), "relationMarksLast");
    private static readonly MethodInfo Toggle = AccessTools.Method(typeof(LivingWorldSettings), "ToggleRelationMarks");
    private static readonly Type EnumType = typeof(LivingWorldSettings).Assembly.GetType("LivingWorld.RelationMarkStyle");
    private static readonly MethodInfo Choose = AccessTools.Method(typeof(LivingWorldSettings), "ChooseRelationMarks", new[] { EnumType });
    private const int Cases = 15;

    internal static void Register()
    {
        if (AutoTest.Plan != "normal") return;
        AutoTest.OnBegin.Add(() => Case("absent-key", AbsentKey));
        AutoTest.OnBegin.Add(() => Case("round-trip", RoundTrip));
        AutoTest.OnBegin.Add(() => Case("toggle", ToggleWalk));
        AutoTest.OnBegin.Add(() => Case("atlas", AtlasCells));
        AutoTest.OnBegin.Add(() => Case("truth-rule", TruthRule));
        AutoTest.OnBegin.Add(() => Case("button-hook", ButtonHook));
        AutoTest.OnBegin.Add(() => Case("picks-remember", PicksRemember));
        AutoTest.OnBegin.Add(() => Case("removal-resync", RemovalResync));
        AutoTest.OnBegin.Add(() => Case("repaint-only", RepaintOnly));
        AutoTest.OnBegin.Add(() => Case("tooltip-cache", TooltipCache));
        AutoTest.OnBegin.Add(() => Case("button-gate", ButtonGate));
        AutoTest.OnBegin.Add(() => Case("click-saves", ClickSaves));
        AutoTest.OnBegin.Add(() => Case("click-isolates", ClickIsolates));
        AutoTest.OnBegin.Add(() => Case("snap-fractional", SnapFractional));
        AutoTest.OnBegin.Add(() => Case("town-icon", TownIconPlace));
        AutoTest.Checks.Add(() =>
        {
            Log.Message(Tag + $"cases={passed}/{Cases}");
            if (passed != Cases && failures.Count == 0) failures.Add("relation marker coverage incomplete");
            return failures;
        });
    }

    private static void Case(string name, Action run)
    {
        try
        {
            run();
            Log.Message($"{Tag}{name} PASS");
            passed++;
        }
        catch (Exception e)
        {
            failures.Add($"{name} {e.Message}");
            Log.Message($"{Tag}{name} FAIL {e.Message}");
        }
    }

    private static void Require(bool ok, string problem)
    {
        if (!ok) throw new InvalidOperationException(problem);
    }

    private static void RequireMembers()
    {
        Require(Raw != null, "the relationMarksRaw field is missing (the setting is not implemented)");
        Require(LastRaw != null, "the relationMarksLastRaw field is missing (the world button has no memory)");
        Require(Style != null, "the relationMarks property is missing (the setting is not implemented)");
        Require(EnumType != null, "the RelationMarkStyle enum is missing (the styles are not implemented)");
        Require(Toggle != null, "ToggleRelationMarks is missing (the world button is not wired)");
        Require(Choose != null, "ChooseRelationMarks is missing (the settings row is not wired)");
    }

    private static int StyleOf(LivingWorldSettings s) => Convert.ToInt32(Style.GetValue(s));
    private static int RawOf(LivingWorldSettings s) => (int)Raw.GetValue(s);
    private static int LastOf(LivingWorldSettings s) => Convert.ToInt32(Last.GetValue(s));

    private static void AbsentKey()
    {
        RequireMembers();
        string[] names = Enum.GetNames(EnumType);
        Require(names.Length == 4, $"RelationMarkStyle has {names.Length} styles, expected 4 (Badges, Signs, Underlines, Off)");
        Require(names.SequenceEqual(new[] { "Badges", "Signs", "Underlines", "Off" }),
            $"the style order is {string.Join(", ", names)}, expected Badges, Signs, Underlines, Off (append-only)");
        using var dir = new TempDir();
        string file = Write(dir, "<simulateEconomy>False</simulateEconomy>");
        Load(file, out LivingWorldSettings missing);
        Require(missing != null, "the file did not load");
        Require(!missing.simulateEconomy, "the rest of the file did not load");
        Require(StyleOf(missing) == 0, $"a file without relationMarks loaded as {StyleOf(missing)}, expected 0 (Badges)");
        foreach (int bad in new[] { -5, 4, 99 })
        {
            file = Write(dir, $"<simulateEconomy>False</simulateEconomy><relationMarks>{bad}</relationMarks>");
            Load(file, out LivingWorldSettings s);
            Require(s != null && !s.simulateEconomy, $"relationMarks {bad}: the file did not load");
            Require(StyleOf(s) == 0, $"relationMarks {bad} loaded as {StyleOf(s)}, expected 0 (Badges)");
        }
        Require(StyleOf(new LivingWorldSettings()) == 0, "a fresh settings object is not Badges");
    }

    private static void RoundTrip()
    {
        RequireMembers();
        using var dir = new TempDir();
        foreach (int style in new[] { 0, 1, 2, 3 })
        {
            var s = new LivingWorldSettings { simulateEconomy = false };
            Raw.SetValue(s, style);
            LastRaw.SetValue(s, style == 3 ? 0 : style);
            string file = Path.Combine(dir.Path, $"style{style}.xml");
            Save(file, s);
            string text = File.ReadAllText(file);
            Require(text.Contains($"<relationMarks>{style}</relationMarks>"),
                $"style {style}: the file written back has no <relationMarks>{style}</relationMarks>");
            Load(file, out LivingWorldSettings loaded);
            Require(loaded != null && !loaded.simulateEconomy, $"style {style}: the file did not load");
            Require(StyleOf(loaded) == style && RawOf(loaded) == style,
                $"style {style}: reloaded as {StyleOf(loaded)}/{RawOf(loaded)}, expected {style}");
            Require(LastOf(loaded) == (style == 3 ? 0 : style), $"style {style}: the remembered style was lost");
        }
    }

    private static void ToggleWalk()
    {
        RequireMembers();
        var s = new LivingWorldSettings();
        Dictionary<string, object> before = Fields(s);
        Toggle.Invoke(s, null);
        Require(StyleOf(s) == 3, $"the first click left the style at {StyleOf(s)}, expected 3 (Off)");
        Require(LastOf(s) == 0, $"the first click remembered {LastOf(s)}, expected 0 (Badges)");
        Toggle.Invoke(s, null);
        Require(StyleOf(s) == 0, $"the second click left the style at {StyleOf(s)}, expected 0 (Badges)");
        Raw.SetValue(s, 2); // Underlines
        Toggle.Invoke(s, null);
        Require(StyleOf(s) == 3 && LastOf(s) == 2, $"switching off from Underlines gave {StyleOf(s)}/{LastOf(s)}, expected 3/2");
        Toggle.Invoke(s, null);
        Require(StyleOf(s) == 2, $"cycling back gave {StyleOf(s)}, expected 2 (Underlines)");
        var walk = new LivingWorldSettings();
        for (int i = 0; i < 4; i++)
        {
            Require(StyleOf(walk) == i, $"the pick walk was at {StyleOf(walk)} at step {i}, expected {i}");
            Choose.Invoke(walk, new object[] { (RelationMarkStyle)((i + 1) % 4) });
        }
        Require(StyleOf(walk) == 0, "the pick walk did not return to Badges after four steps");
        List<string> changed = Fields(s).Where(kv => !Equals(kv.Value, before[kv.Key])).Select(kv => kv.Key).ToList();
        Require(changed.OrderBy(x => x).SequenceEqual(new[] { "relationMarksLastRaw", "relationMarksRaw" }),
            $"the button touched: {string.Join(", ", changed)}");
    }

    private static void AtlasCells()
    {
        // Resolved by name so the case compiles against a build without the draw pass and fails there, not at compile time.
        Type marks = typeof(LivingWorldMod).Assembly.GetType("LivingWorld.RelationMarks");
        Require(marks != null, "RelationMarks is missing (the draw pass is not implemented)");
        MethodInfo cells = AccessTools.Method(marks, "CellRect");
        Require(cells != null, "RelationMarks.CellRect is missing (the atlas is not implemented)");
        var rects = new Rect[6];
        for (int i = 0; i < 6; i++) rects[i] = (Rect)cells.Invoke(null, new object[] { i });
        for (int i = 0; i < 6; i++)
        {
            Require(rects[i].width > 0f && rects[i].height > 0f, $"cell {i} has no area");
            Require(rects[i].xMin >= 0f && rects[i].yMin >= 0f && rects[i].xMax <= 1f && rects[i].yMax <= 1f,
                $"cell {i} ({rects[i]}) leaves the sheet");
        }
        for (int i = 0; i < 6; i++)
            for (int j = i + 1; j < 6; j++)
                Require(!rects[i].Overlaps(rects[j]), $"cells {i} and {j} overlap");
        // Read the shipped table itself (private field) instead of guessing rect indices.
        var table = AccessTools.Field(marks, "Cells")?.GetValue(null) as System.Collections.IDictionary;
        Require(table != null, "RelationMarks.Cells is missing (the style table is not implemented)");
        ValueTuple<int, int> Pair(RelationMarkStyle style) => (ValueTuple<int, int>)table[style];
        Require(Pair(RelationMarkStyle.Badges) == (0, 1), $"Badges' cells are wrong ({Pair(RelationMarkStyle.Badges)})");
        Require(Pair(RelationMarkStyle.Signs) == (2, 1), $"Signs must reuse Badges' enemy triangle and keep its own heart ({Pair(RelationMarkStyle.Signs)})");
        Require(Pair(RelationMarkStyle.Underlines) == (4, 5), $"Underlines' cells are wrong ({Pair(RelationMarkStyle.Underlines)})");
    }

    private static void TruthRule()
    {
        MethodInfo of = AccessTools.Method(typeof(MovementOverlay), "RelationOf", new[] { typeof(Faction) });
        Require(of != null, "MovementOverlay.RelationOf is missing");
        int Unknown = Convert.ToInt32(Enum.Parse(ofReturnType(of), "Unknown"));
        int Friendly = Convert.ToInt32(Enum.Parse(ofReturnType(of), "Friendly"));
        int Hostile = Convert.ToInt32(Enum.Parse(ofReturnType(of), "Hostile"));
        Require(Convert.ToInt32(of.Invoke(null, new object[] { null })) == Unknown, "a missing owner is not Unknown");
        Require(Convert.ToInt32(of.Invoke(null, new object[] { Faction.OfPlayer })) == Friendly, "the player is not friendly");
        foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
        {
            if (f == null || f.Hidden || f == Faction.OfPlayer) continue;
            int got = Convert.ToInt32(of.Invoke(null, new object[] { f }));
            var kind = f.RelationKindWith(Faction.OfPlayer);
            int want = kind == FactionRelationKind.Hostile ? Hostile : kind == FactionRelationKind.Ally ? Friendly : Unknown;
            Require(got == want, $"{f.Name}: relation read as {got}, expected {want} from {kind}");
        }
        var hidden = new Faction { hidden = true };
        Require(Convert.ToInt32(of.Invoke(null, new object[] { hidden })) == Unknown, "a hidden owner is marked");
    }

    private static Type ofReturnType(MethodInfo m) => m.ReturnType;

    /// <summary>Pins the toggle button's wiring into the world view's widget row, so a dropped patch fails the suite instead of the tour
    /// shots.</summary>
    private static void ButtonHook()
    {
        var target = AccessTools.Method(typeof(PlaySettings), nameof(PlaySettings.DoPlaySettingsGlobalControls));
        Require(target != null, "DoPlaySettingsGlobalControls is missing");
        var patches = Harmony.GetPatchInfo(target);
        Require(patches?.Postfixes?.Any(p => p.PatchMethod?.DeclaringType?.Name == "Patch_PlaySettings_OverlayButton") == true,
            "the world-map relation-marks button is not hooked into the world widget row");
    }

    private static void PicksRemember()
    {
        RequireMembers();
        var s = new LivingWorldSettings();
        Raw.SetValue(s, 2); // Underlines
        LastRaw.SetValue(s, 0);
        Choose.Invoke(s, new object[] { RelationMarkStyle.Off });
        Require(StyleOf(s) == 3, $"picking Off left the style at {StyleOf(s)}, expected 3 (Off)");
        Require(LastOf(s) == 2, $"picking Off forgot the style it left: last={LastOf(s)}, expected 2 (Underlines)");
        Toggle.Invoke(s, null);
        Require(StyleOf(s) == 2, $"the button restored {StyleOf(s)}, expected 2 (Underlines)");
        Raw.SetValue(s, 0); // Badges
        LastRaw.SetValue(s, 2);
        Choose.Invoke(s, new object[] { RelationMarkStyle.Signs });
        Require(StyleOf(s) == 1 && LastOf(s) == 2, $"picking Signs changed the state: {StyleOf(s)}/{LastOf(s)}, expected 1/2 (Signs, Underlines remembered)");
    }

    /// <summary>A stale removal boundary (what one prepare-for-removal leaves behind) is consumed the next time the style is read, so
    /// marks come back once the preparation is reversed.</summary>
    private static void RemovalResync()
    {
        RequireMembers();
        FieldInfo stale = AccessTools.Field(typeof(RelationMarks), "removal");
        Require(stale != null, "RelationMarks.removal is missing (the draw pass has no removal boundary)");
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Require(comp != null && !comp.preparedForRemoval && comp.world == Find.World,
            "removal-resync needs a live, unprepared component (the normal plan provides one)");
        int revision = LivingWorldMod.RemovalRevision;
        int before = (int)stale.GetValue(null);
        stale.SetValue(null, revision + 1); // the exact state one prepare-for-removal leaves behind
        try
        {
            RelationMarkStyle style = RelationMarks.Style;
            int after = (int)stale.GetValue(null);
            Require(after == revision, $"the stale removal boundary was not consumed: removal={after}, revision={revision} — marks stay off for the rest of the session");
            RelationMarkStyle effective = LivingWorldMod.Settings.relationMarks;
            Require(style == effective, $"after a stale boundary Style read {style}, expected {effective} (the live setting)");
        }
        finally { stale.SetValue(null, before); } // leave no stale boundary for the next case
    }

    /// <summary>The pass is a postfix on every GUI event; only Repaint may run it — a MouseMove must leave the frame counters
    /// untouched.</summary>
    private static void RepaintOnly()
    {
        RequireMembers();
        MethodInfo draw = AccessTools.Method(typeof(RelationMarks), "Draw");
        Require(draw != null, "RelationMarks.Draw is missing");
        FieldInfo removalField = AccessTools.Field(typeof(RelationMarks), "removal");
        Require(removalField != null, "RelationMarks.removal is missing");
        removalField.SetValue(null, LivingWorldMod.RemovalRevision); // own precondition: a synced boundary, whatever an earlier case left
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Require(comp != null && !comp.preparedForRemoval && comp.world == Find.World,
            "repaint-only needs a live, unprepared component (the normal plan provides one)");
        LivingWorldSettings stored = LivingWorldMod.Stored;
        Require(stored != null, "no stored settings");
        RelationMarkStyle original = stored.relationMarks;
        Event originalEvent = Event.current;
        try
        {
            stored.relationMarks = RelationMarkStyle.Badges; // a style that is not Off: the pass would run on any event
            Require(RelationMarks.Style == RelationMarkStyle.Badges,
                $"Style read {RelationMarks.Style} with the setting at Badges — the gate is closed in this environment and the case would prove nothing");
            long marks = RelationMarks.Marks, builds = RelationMarks.Builds, skipped = RelationMarks.Skipped;
            Event.current = new Event { type = EventType.MouseMove };
            try { draw.Invoke(null, null); }
            catch (TargetInvocationException e)
            {
                throw new InvalidOperationException($"a MouseMove event ran the pass and threw: {e.InnerException?.Message}", e);
            }
            Require(RelationMarks.Marks == marks && RelationMarks.Builds == builds && RelationMarks.Skipped == skipped,
                $"a MouseMove event ran the pass (counters moved: {marks}/{builds}/{skipped} -> {RelationMarks.Marks}/{RelationMarks.Builds}/{RelationMarks.Skipped})");
        }
        finally
        {
            Event.current = originalEvent;
            stored.relationMarks = original;
        }
    }

    /// <summary>The toggle tooltip is built once per (style, language) and reused; the button rebuilds about three strings on every GUI
    /// event without it.</summary>
    private static void TooltipCache()
    {
        RequireMembers();
        MethodInfo tip = AccessTools.Method(typeof(Patch_PlaySettings_OverlayButton), "MarksToggleTooltip");
        Require(tip != null, "MarksToggleTooltip is missing (the tooltip is rebuilt on every GUI event)");
        string a1 = (string)tip.Invoke(null, new object[] { RelationMarkStyle.Badges });
        string a2 = (string)tip.Invoke(null, new object[] { RelationMarkStyle.Badges });
        Require(!string.IsNullOrEmpty(a1), "the tooltip is empty");
        Require(ReferenceEquals(a1, a2), "the tooltip is not cached (two calls built two strings)");
        string off = (string)tip.Invoke(null, new object[] { RelationMarkStyle.Off });
        Require(!ReferenceEquals(off, a1) && !string.IsNullOrEmpty(off), "the tooltip does not vary with the style");
    }

    private static void ButtonGate()
    {
        RequireMembers();
        PropertyInfo live = AccessTools.Property(typeof(RelationMarks), "Live");
        Require(live != null, "RelationMarks.Live is missing (the button has no gate to follow)");
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Require(comp != null && comp.world == Find.World, "button-gate needs a live component (the normal plan provides one)");
        Require(!comp.preparedForRemoval, "the run is already prepared for removal");
        try
        {
            comp.preparedForRemoval = true;
            Require(!(bool)live.GetValue(null), "Live is true in a prepared save — the button stays lit and clickable");
            Require(RelationMarks.Style == RelationMarkStyle.Off, $"Style read {RelationMarks.Style} in a prepared save, expected Off");
        }
        finally { comp.preparedForRemoval = false; }
        Require((bool)live.GetValue(null), "Live is false in a live, unprepared save");
    }

    /// <summary>The click path toggles the stored style and saves it at once through WriteSettings (every other world-map control does);
    /// a prepared save neither toggles nor writes.</summary>
    private static void ClickSaves()
    {
        RequireMembers();
        MethodInfo click = AccessTools.Method(typeof(Patch_PlaySettings_OverlayButton), "ClickMarksButton");
        Require(click != null, "ClickMarksButton is missing (the button does not save at once)");
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Require(comp != null && !comp.preparedForRemoval && comp.world == Find.World,
            "click-saves needs a live, unprepared component (the normal plan provides one)");
        LivingWorldSettings stored = LivingWorldMod.Stored;
        Require(stored != null, "no stored settings");
        RelationMarkStyle original = stored.relationMarks;
        RelationMarkStyle originalLast = stored.relationMarksLast;
        ModContentPack content = LoadedModManager.GetMod<LivingWorldMod>().Content;
        string file = SettingsFile(content);
        bool hadFile = File.Exists(file);
        byte[] priorBytes = hadFile ? File.ReadAllBytes(file) : null;
        try
        {
            stored.relationMarks = RelationMarkStyle.Badges;
            Require((bool)click.Invoke(null, null), "the click did nothing in a live, unprepared save");
            Require(stored.relationMarks == RelationMarkStyle.Off, $"the click left the style at {stored.relationMarks}, expected Off");
            Require(stored.relationMarksLast == RelationMarkStyle.Badges,
                $"the click did not remember the style it left: last={stored.relationMarksLast}, expected Badges (the isolation contract has nothing to restore)");
            LivingWorldSettings reread = LoadedModManager.ReadModSettings<LivingWorldSettings>(content.FolderName, nameof(LivingWorldMod));
            Require(reread.relationMarks == RelationMarkStyle.Off,
                $"the click did not reach the settings file (read back {reread.relationMarks}, expected Off)");
            comp.preparedForRemoval = true;
            try
            {
                Require(!(bool)click.Invoke(null, null), "the click acted in a prepared save");
                Require(stored.relationMarks == RelationMarkStyle.Off, "the click changed the style in a prepared save");
            }
            finally { comp.preparedForRemoval = false; }
        }
        finally
        {
            stored.relationMarks = original;
            stored.relationMarksLast = originalLast;
            if (hadFile) File.WriteAllBytes(file, priorBytes);
            else if (File.Exists(file)) File.Delete(file); // leave the file as the run found it, absence included
        }
    }

    /// <summary>Drives the real ClickSaves body over a distinguishable prior state: the click must leave both memory fields and the
    /// settings file (its bytes, or its absence) as found.</summary>
    private static void ClickIsolates()
    {
        RequireMembers();
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Require(comp != null && !comp.preparedForRemoval && comp.world == Find.World,
            "click-isolates needs a live, unprepared component (the normal plan provides one)");
        LivingWorldSettings stored = LivingWorldMod.Stored;
        Require(stored != null, "no stored settings");
        MethodInfo saves = AccessTools.Method(typeof(RelationMarksChecks), "ClickSaves");
        Require(saves != null, "ClickSaves is missing");
        ModContentPack content = LoadedModManager.GetMod<LivingWorldMod>().Content;
        string file = SettingsFile(content);
        RelationMarkStyle priorStyle = stored.relationMarks;
        RelationMarkStyle priorLast = stored.relationMarksLast;
        bool hadFile = File.Exists(file);
        byte[] priorBytes = hadFile ? File.ReadAllBytes(file) : null;
        try
        {
            stored.relationMarks = RelationMarkStyle.Signs;
            stored.relationMarksLast = RelationMarkStyle.Underlines;
            saves.Invoke(null, null);
            Require(stored.relationMarks == RelationMarkStyle.Signs,
                $"the click case did not restore the style: {stored.relationMarks}, expected Signs");
            Require(stored.relationMarksLast == RelationMarkStyle.Underlines,
                $"the click case did not restore the remembered style: {stored.relationMarksLast}, expected Underlines");
            Require(File.Exists(file) == hadFile, $"the click case changed the settings file's presence (expected {(hadFile ? "present" : "absent")})");
            if (hadFile)
                Require(File.ReadAllBytes(file).SequenceEqual(priorBytes), "the click case did not restore the settings file bytes");
            if (hadFile) File.Delete(file);
            saves.Invoke(null, null);
            Require(stored.relationMarks == RelationMarkStyle.Signs && stored.relationMarksLast == RelationMarkStyle.Underlines,
                $"the click case disturbed the memory fields in the absence variant ({stored.relationMarks}/{stored.relationMarksLast})");
            Require(!File.Exists(file), "the click case created a settings file where none existed");
        }
        finally
        {
            stored.relationMarks = priorStyle;
            stored.relationMarksLast = priorLast;
            if (hadFile) File.WriteAllBytes(file, priorBytes);
            else if (File.Exists(file)) File.Delete(file);
        }
    }

    /// <summary>The gate and the claw sit on the town's icon also while the important icons are switched off: that switch is not the towns'.</summary>
    private static void TownIconPlace()
    {
        Type marks = typeof(LivingWorldMod).Assembly.GetType("LivingWorld.RelationMarks");
        MethodInfo place = AccessTools.Method(marks, "TownIcon");
        Require(place != null, "RelationMarks.TownIcon is missing (the marks of a town follow the groups' switch)");
        Settlement town = LivingWorldComponent.Instance?.activeSettlements.Select(s => s.Settlement).FirstOrDefault(s => !s.Faction.IsPlayer && !s.HasMap);
        Require(town != null, "no town to mark");
        FieldInfo expanded = AccessTools.Field(typeof(ExpandableWorldObjectsUtility), "transitionPct");
        PlaySettings play = Find.PlaySettings;
        var was = (play.showImportantExpandingIcons, play.showBasesExpandingIcons, expanded.GetValue(null));
        try
        {
            (play.showImportantExpandingIcons, play.showBasesExpandingIcons) = (false, true);
            expanded.SetValue(null, 1f);
            Rect icon = ExpandableWorldObjectsUtility.ExpandedIconScreenRect(town), got = (Rect)place.Invoke(null, new object[] { town });
            Require(got == icon, $"with the important icons off the town's icon is at {icon}, its marks at {got}");
        }
        finally
        {
            (play.showImportantExpandingIcons, play.showBasesExpandingIcons) = (was.Item1, was.Item2);
            expanded.SetValue(null, was.Item3);
        }
    }

    /// <summary>Pixel snapping must round the rectangle that is drawn, at a fractional UI scale; resolved by reflection like the other
    /// new members.</summary>
    private static void SnapFractional()
    {
        Type marks = typeof(LivingWorldMod).Assembly.GetType("LivingWorld.RelationMarks");
        Require(marks != null, "RelationMarks is missing (the draw pass is not implemented)");
        MethodInfo snap = AccessTools.Method(marks, "TrySnap");
        Require(snap != null, "RelationMarks.TrySnap is missing (snapping still rounds a throwaway copy for the overlap check)");
        float priorScale = Prefs.UIScale;
        try
        {
            Prefs.UIScale = 1.25f; // a fractional scale: the physical-pixel grid the marks must land on
            float scale = Prefs.UIScale;
            Require(scale > 0f, $"Prefs.UIScale read {scale} — no usable scale to snap against");
            Rect input = new Rect(10.37f, 20.61f, 13.9f, 13.2f);
            object[] args = { input, null };
            snap.Invoke(null, args);
            Rect snapped = (Rect)args[1];
            foreach (float v in new[] { snapped.x, snapped.y, snapped.width, snapped.height })
                Require(Math.Abs(v * scale - Mathf.Round(v * scale)) < 0.001f,
                    $"component {v:+0.####} is off the {scale} physical-pixel grid");
            Require(!snapped.Equals(input), $"snapping left the fractional rect untouched ({snapped})");
            // The scale is really used: a different scale grids the same input differently (when the
            // environment gives a different scale back).
            Prefs.UIScale = 1.5f;
            float scale2 = Prefs.UIScale;
            if (Math.Abs(scale2 - scale) > 0.001f)
            {
                object[] args2 = { input, null };
                snap.Invoke(null, args2);
                Require(!((Rect)args2[1]).Equals(snapped), $"the snapped rect ignores the UI scale ({snapped} at {scale}, same at {scale2})");
            }
        }
        finally { Prefs.UIScale = priorScale; }
    }

    /// <summary>The settings file the game reads and writes for this mod (the path formula
    /// LoadedModManager.GetSettingsFilename uses): Config/Mod_&lt;folder&gt;_LivingWorldMod.xml.</summary>
    private static string SettingsFile(ModContentPack content) =>
        System.IO.Path.Combine(GenFilePaths.ConfigFolderPath, GenText.SanitizeFilename($"Mod_{content.FolderName}_{nameof(LivingWorldMod)}.xml"));

    private static Dictionary<string, object> Fields(LivingWorldSettings s) =>
        typeof(LivingWorldSettings).GetFields(BindingFlags.Public | BindingFlags.Instance).ToDictionary(f => f.Name, f => f.GetValue(s));

    private static string Write(TempDir dir, string body)
    {
        string file = Path.Combine(dir.Path, "in.xml");
        File.WriteAllText(file, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<SettingsBlock><ModSettings Class=\"LivingWorld.LivingWorldSettings\">" + body + "</ModSettings></SettingsBlock>");
        return file;
    }

    private static void Load(string file, out LivingWorldSettings loaded)
    {
        loaded = null;
        Require(Scribe.mode == LoadSaveMode.Inactive, "a Scribe session is open");
        Scribe.loader.InitLoading(file);
        try { Scribe_Deep.Look(ref loaded, "ModSettings"); }
        finally { Scribe.loader.FinalizeLoading(); }
    }

    private static void Save(string file, LivingWorldSettings s)
    {
        Require(Scribe.mode == LoadSaveMode.Inactive, "a Scribe session is open");
        Scribe.saver.InitSaving(file, "SettingsBlock");
        try { Scribe_Deep.Look(ref s, "ModSettings"); }
        finally { Scribe.saver.FinalizeSaving(); }
    }

    private sealed class TempDir : IDisposable
    {
        // No scratch in /tmp (shared per-user quota): the run's own game folder holds it.
        internal readonly string Path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(LivingWorldMod).Assembly.Location), "RelationMarksChecks-" + Guid.NewGuid().ToString("N"));
        internal TempDir() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (IOException) { }
        }
    }
}
