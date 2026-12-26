using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Pins the movement overlay's single key: every listed legend row is composed, paints exactly the party
/// icon its entry names, and every referenced <c>LW_Movement_Key*</c> string resolves in Movement.xml.</summary>
internal static class MapMarksChecks
{
    private const string Tag = "[LivingWorld:mapmarks] ";
    private const string Prefix = "LW_Movement_Key";

    // (key, the row text it must resolve to, the party icon the row must paint; default = none)
    private static readonly (string Key, string Text, MovementKind Icon)[] Rows =
    {
        (Prefix + "_GOrders",    "Orders",                                         default),
        (Prefix + "_OrderOut",   "Outbound: travelling toward a destination",      default),
        (Prefix + "_OrderIn",    "Inbound: returning home",                        default),
        (Prefix + "_GMarks",     "Trade and battle",                               default),
        (Prefix + "_Ribbon",     "Trade ribbon: traffic between towns, not a travelled path", default),
        (Prefix + "_OldBattle",  "Old battle: a past fight, not a live siege",     default),
        (Prefix + "_GRelations", "Relations",                                      default),
        (Prefix + "_Labels",     "Traveller, visitor and pilgrim are told apart by role", default),
        (Prefix + "_Scar",       "A scar is a past defeat that fades, not a current siege", default),
        (Prefix + "_Outpost",    "An outpost keeps its tile; it is never NPC stock", default),
        (Prefix + "_PodReceipt", "A pod drop is not a trip",                       default),
        (Prefix + "_Meeting",    "A meeting is observed contact, not an invitation", default),
        (Prefix + "_GExamples",  "Examples",                                       default),
        (Prefix + "_Example",    "Rare symbols are shown as still, labelled examples", default),
        (Prefix + "_GTracks",    "Layer tracks",                                   default),
        (Prefix + "_Track",      "Each layer keeps its own track behind the icons", default),
    };

    internal static void Register()
    {
        AutoTest.Checks.Add(Check);
        // Every plan echoes the effective detail so the external digest runs can pin raw == effective.
        AutoTest.OnBegin.Add(EchoDetail);
        if (AutoTest.Plan is "normal" or "movement")
        {
            AutoTest.OnBegin.Add(() => CensusCase("recognition", Recognition));
            AutoTest.OnBegin.Add(() => S3Case("S3-detail-neutral", DetailNeutral));
            AutoTest.OnBegin.Add(() => S3Case("S3-legend-fits", LegendFits));
            AutoTest.OnBegin.Add(() => S3Case("S3-crowd-gate", CrowdGate));
            AutoTest.OnBegin.Add(() => S3Case("S3-reset-savediff", ResetSaveDiff));
            AutoTest.OnBegin.Add(() => S3Case("S3-quiet-work", QuietWork));
            AutoTest.OnBegin.Add(() => S3Case("S3-dormant-off", DormantOff));
            AutoTest.OnBegin.Add(() => FixCase("phase-flip", PhaseFlip));
            AutoTest.OnBegin.Add(() => FixCase("focus-pending", FocusPending));
            AutoTest.OnBegin.Add(() => FixCase("legend-shrink", LegendShrink));
            AutoTest.Checks.Add(() =>
            {
                Log.Message($"{Tag}recognition cases={censusPassed}/1");
                if (censusPassed != 1 && censusFailures.Count == 0) censusFailures.Add("recognition coverage incomplete");
                return censusFailures;
            });
            AutoTest.Checks.Add(() =>
            {
                Log.Message($"{Tag}S3 cases={s3Passed}/6");
                if (s3Passed != 6 && s3Failures.Count == 0) s3Failures.Add("S3 detail-selector coverage incomplete");
                return s3Failures;
            });
            AutoTest.Checks.Add(() =>
            {
                Log.Message($"{Tag}fix cases={fixPassed}/3");
                if (fixPassed != 3 && fixFailures.Count == 0) fixFailures.Add("fix-round coverage incomplete");
                return fixFailures;
            });
        }
    }

    private static readonly List<string> censusFailures = new();
    private static int censusPassed;
    private static readonly List<string> s3Failures = new();
    private static int s3Passed;
    private static readonly List<string> fixFailures = new();
    private static int fixPassed;

    private static void CensusCase(string name, Action run) => RunCase(name, run, ref censusPassed, censusFailures);
    private static void S3Case(string name, Action run) => RunCase(name, run, ref s3Passed, s3Failures);
    private static void FixCase(string name, Action run) => RunCase(name, run, ref fixPassed, fixFailures);

    private static void RunCase(string name, Action run, ref int passed, List<string> failures)
    {
        try
        {
            run();
            Log.Message($"{Tag}{name} PASS");
            passed++;
        }
        catch (Exception e)
        {
            failures.Add($"{name} {e.GetBaseException().Message}");
            Log.Message($"{Tag}{name} FAIL {e.GetBaseException().Message}");
        }
    }

    private static void Require(bool ok, string problem)
    {
        if (!ok) throw new InvalidOperationException(problem);
    }

    private static IEnumerable<string> Check()
    {
        var failures = new List<string>();
        Dictionary<string, (MovementKind Kind, bool Icon)> composed;
        try { composed = ComposeRows(); }
        catch (Exception e)
        {
            Log.Message($"{Tag}FAIL could not compose the legend: {e}");
            failures.Add($"mapmarks: could not compose the movement legend: {e.Message}");
            return failures;
        }
        foreach (var (key, text, icon) in Rows)
        {
            bool wantIcon = icon != default(MovementKind);
            if (!composed.TryGetValue(text, out var painted)) failures.Add($"mapmarks: legend row missing: {text}");
            else if (painted.Icon != wantIcon || (wantIcon && painted.Kind != icon))
                failures.Add($"mapmarks: legend row {key} paints {(painted.Icon ? painted.Kind.ToString() : "no icon")}, expected {(wantIcon ? icon.ToString() : "no icon")}");
            if (!key.CanTranslate()) failures.Add($"mapmarks: key not in Movement.xml: {key}");
        }
        foreach (string literal in CodeKeyLiterals())
            if (!literal.CanTranslate()) failures.Add($"mapmarks: code references a key missing from Movement.xml: {literal}");
        if (failures.Count == 0) Log.Message($"{Tag}key rows={Rows.Length} ok");
        foreach (string f in failures) Log.Message($"{Tag}FAIL {f}");
        return failures;
    }

    /// <summary>Compose a fresh (empty) overlay's legend and collect every row it produced: text → (party kind, has an icon).</summary>
    private static Dictionary<string, (MovementKind Kind, bool Icon)> ComposeRows()
    {
        var type = typeof(MovementLegend);
        var snapshot = new MovementOverlay();
        var legend = snapshot.Legend;
        AccessTools.Method(type, "Language")?.Invoke(legend, null);
        AccessTools.Method(type, "Compose").Invoke(legend, new object[] { snapshot });
        var field = AccessTools.Field(type, "items");
        var list = (IList)field.GetValue(legend);
        var itemType = field.FieldType.GetGenericArguments()[0];
        var text = AccessTools.Property(itemType, "Text");
        var kind = AccessTools.Property(itemType, "Kind");
        var icon = AccessTools.Property(itemType, "Icon");
        var rows = new Dictionary<string, (MovementKind, bool)>();
        foreach (var item in list)
        {
            string row = (string)text.GetValue(item);
            if (!rows.ContainsKey(row))
                rows.Add(row, ((MovementKind)kind.GetValue(item), (bool)icon.GetValue(item)));
        }
        return rows;
    }

    /// <summary>Every <c>LW_Movement_Key*</c> literal stored in this assembly's user-string heap.</summary>
    private static IEnumerable<string> CodeKeyLiterals()
    {
        string path = typeof(MapMarksChecks).Assembly.Location;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) yield break;
        byte[] bytes = File.ReadAllBytes(path);
        byte[] needle = Encoding.Unicode.GetBytes(Prefix);
        var seen = new HashSet<string>();
        for (int i = 0; i + needle.Length <= bytes.Length; i++)
        {
            if (bytes[i] != needle[0]) continue;
            int j = 1;
            while (j < needle.Length && bytes[i + j] == needle[j]) j++;
            if (j != needle.Length) continue;
            var sb = new StringBuilder(Prefix);
            for (int k = i + needle.Length; k + 1 < bytes.Length; k += 2)
            {
                char c = (char)(bytes[k] | (bytes[k + 1] << 8));
                if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_') sb.Append(c);
                else break;
            }
            string s = sb.ToString();
            if (s.Length > Prefix.Length && seen.Add(s)) yield return s;
        }
    }

    private static readonly PropertyInfo EntryRelation = AccessTools.Property(typeof(MovementEntry), "Relation");
    private static readonly MethodInfo RelationOfMethod = AccessTools.Method(typeof(MovementOverlay), "RelationOf", new[] { typeof(Faction) });
    private static readonly Type RelationEnum = typeof(MovementOverlay).Assembly.GetType("LivingWorld.MovementRelation");
    private static readonly FieldInfo HostileRimField = AccessTools.Field(typeof(MovementGeometry), "HostileRim");
    private static readonly FieldInfo FriendlyRimField = AccessTools.Field(typeof(MovementGeometry), "FriendlyRim");
    private static readonly FieldInfo SiegeRimField = AccessTools.Field(typeof(MovementGeometry), "SiegeRim");

    private static void RequireMembers()
    {
        Require(RelationEnum != null && Enum.GetNames(RelationEnum).Length == 3, "the MovementRelation enum is missing (M3 relation rims are not implemented)");
        Require(EntryRelation != null, "MovementEntry.Relation is missing (M3 relation rims are not implemented)");
        Require(RelationOfMethod != null, "MovementOverlay.RelationOf is missing (M3 relation rims are not implemented)");
        Require(HostileRimField != null && FriendlyRimField != null && SiegeRimField != null, "the rim colours are missing (M3 outline geometry is not implemented)");
        Require(AccessTools.Field(typeof(MovementLegend), "collapsed") != null, "the collapsible legend is missing (A13 is not implemented)");
    }

    // Production scale buckets: near (15) sits inside the tile floor, far (98) above it.
    private static MovementScale ScaleAt(int bucket, float iconFactor) => new(bucket,
        MathF.Pow(1.05f, bucket) * 2 * MathF.Tan(60f * Mathf.Deg2Rad / 2) / Math.Max(1f, UI.screenHeight), iconFactor);

    private static MovementRelation Rel(Faction owner) => (MovementRelation)RelationOfMethod.Invoke(null, new object[] { owner });

    private static void Recognition()
    {
        RequireMembers();
        var player = Faction.OfPlayer;
        Require(Rel(player) == MovementRelation.Friendly, "the player faction must map to a friendly relation");
        var all = Find.FactionManager.AllFactionsListForReading;
        var settings = LivingWorldMod.Stored;
        var savedMode = settings.overlayMode;
        var savedDetail = settings.mapDetail;
        try
        {
            settings.overlayMode = WorldOverlayMode.Movement;
            // Pin the detail before any sampling so the first sample does not depend on the player's setting.
            settings.mapDetail = MapDetailLevel.Current;
            using var f = new MovementChecks.Fixture();
            var allyOwner = f.A.Faction;
            // Distinct owners: the hostile owner can never be the fixture faction flipped to Ally, and the player
            // is excluded from every relation probe.
            var hostileOwner = all.FirstOrDefault(x => x != null && !x.Hidden && x != player && x != allyOwner && x.HostileTo(player));
            Require(hostileOwner != null, "SKIP need a hostile faction distinct from the fixture owner");
            Require(Rel(hostileOwner) == MovementRelation.Hostile, "a hostile faction must map to a hostile relation");
            var neutralOwner = all.FirstOrDefault(x => x != null && !x.Hidden && x != player && x != allyOwner
                && !x.HostileTo(player) && x.RelationKindWith(player) == FactionRelationKind.Neutral);
            if (neutralOwner != null)
                Require(Rel(neutralOwner) == MovementRelation.Unknown, "a neutral faction must map to no extra mark");
            Require(Rel(null) == MovementRelation.Unknown, "an unknown owner must degrade to no extra mark");
            var allyRelation = allyOwner.RelationWith(player, allowNull: true);
            var savedKind = allyRelation?.kind ?? FactionRelationKind.Neutral;
            try
            {
                if (allyRelation != null) allyRelation.kind = FactionRelationKind.Ally;
                var ally = f.Party(LWPartyDefOf.LW_Merchants, faction: allyOwner);
                var hostile = f.Party(LWPartyDefOf.LW_Merchants, faction: hostileOwner);
                var tribute = f.Party(LWPartyDefOf.LW_Tribute);
                var returning = f.Party(LWPartyDefOf.LW_Merchants);
                returning.phase = PartyPhase.Returning;
                returning.Tile = f.B.Tile;
                var besieger = f.Party(LWPartyDefOf.LW_WarBand);
                besieger.siegeUntilTick = Find.TickManager.TicksGame + 500;
                var camper = f.Party(LWPartyDefOf.LW_WarBand);
                camper.campUntilTick = Find.TickManager.TicksGame + 500;
                var stranger = f.Party(LWPartyDefOf.LW_Merchants);
                stranger.phase = PartyPhase.Outbound;
                stranger.destinationId = -1;
                stranger.destinationTile = f.Far.Tile;

                // The shipped art must keep merchant pouch, tribute seal and kin distinct.
                var merchantArt = PartyIconChecks.Expected("LivingWorld/World/Merchants");
                var tributeArt = PartyIconChecks.Expected("LivingWorld/World/Tribute");
                Require(merchantArt != tributeArt, "A1: merchant pouch and tribute seal must differ");
                Require(PartyIconChecks.Matches(ally, merchantArt) && PartyIconChecks.Matches(hostile, merchantArt)
                    && PartyIconChecks.Matches(returning, merchantArt), "A1: ordinary and returning merchants need the merchant art");
                Require(PartyIconChecks.Matches(tribute, tributeArt), "A1: the deliberate tribute needs the tribute seal");

                var S = new MovementOverlay();
                var G = new MovementGeometry();
                var surface = Find.WorldGrid.Surface;
                double time = 100;
                MovementGate Gate() => S.ReadGate(surface, true);
                void Read()
                {
                    long before = S.Samples;
                    var gate = Gate();
                    S.Refresh(gate, ++time);
                    S.Refresh(gate, time + .01);
                    Require(S.Samples == before + 1, "cadence");
                }
                Read();
                float iconFactor = S.IconFactor * 1.35f;
                var near = ScaleAt(15, iconFactor);
                var far = ScaleAt(98, iconFactor);

                var hostileRim = (Color32)HostileRimField.GetValue(null);
                var friendlyRim = (Color32)FriendlyRimField.GetValue(null);
                var siegeRim = (Color32)SiegeRimField.GetValue(null);
                Require(!hostileRim.Equals(friendlyRim) && !hostileRim.Equals(siegeRim) && !friendlyRim.Equals(siegeRim), "A7: relation rims must be distinct");
                var merchantFill = MovementOverlay.Colour(MovementKind.Merchants);
                Require(!hostileRim.Equals(merchantFill) && !friendlyRim.Equals(merchantFill) && !siegeRim.Equals(merchantFill), "A7: rims must not reuse the kind fill");

                void View(string when, MovementScale scale)
                {
                    G.BuildIfChanged(S, Gate(), scale);
                    Require(G.GeometryProblem() == null, G.GeometryProblem());
                    int allyIdx = S.IndexOf(ally, false), hostileIdx = S.IndexOf(hostile, false),
                        tributeIdx = S.IndexOf(tribute, false), returningIdx = S.IndexOf(returning, false),
                        besiegerIdx = S.IndexOf(besieger, false), camperIdx = S.IndexOf(camper, false),
                        strangerIdx = S.IndexOf(stranger, false);
                    Require(allyIdx >= 0 && hostileIdx >= 0 && tributeIdx >= 0 && returningIdx >= 0 && besiegerIdx >= 0
                        && camperIdx >= 0 && strangerIdx >= 0,
                        $"{when}: staged parties missing from the public list");
                    Require(S.Entries[allyIdx].Kind == MovementKind.Merchants && S.Entries[allyIdx].Status == MovementStatus.Outbound, $"{when}: allied merchant role/stop");
                    Require(S.Entries[hostileIdx].Kind == MovementKind.Merchants && S.Entries[hostileIdx].Status == MovementStatus.Outbound, $"{when}: hostile merchant role/stop");
                    Require(S.Entries[tributeIdx].Kind == MovementKind.Tribute && S.Entries[tributeIdx].Status == MovementStatus.Outbound, $"{when}: tribute role/stop");
                    Require(S.Entries[returningIdx].Status == MovementStatus.Returning, $"{when}: returning stop");
                    Require(S.Entries[besiegerIdx].Kind == MovementKind.Siege && S.Entries[besiegerIdx].Status == MovementStatus.Besieging, $"{when}: siege role/stop");
                    Require(S.Entries[camperIdx].Kind == MovementKind.Bandits && S.Entries[camperIdx].Status == MovementStatus.Camped, $"{when}: camped role/stop");
                    Require(S.Entries[strangerIdx].Kind == MovementKind.Merchants && S.Entries[strangerIdx].Status == MovementStatus.Outbound, $"{when}: private-goal stranger role/stop");
                    // Public rings are retired; rims and the pennant survive only in dev diagnostics and on the
                    // emphasised row (MovementChecks.Emphasis pins the siege rim there).
                    void NoRing(int index, string what)
                    {
                        // A retired row may carry no range at all; the default struct's zero vertices prove no ring.
                        var r = G.Ranges.FirstOrDefault(x => !x.Debug && x.Row == index);
                        Require(r.MarkerVertices == 0, $"{when}: {what} still draws a public ring (retired by v0.5 relation markers)");
                    }
                    NoRing(allyIdx, "ally"); NoRing(hostileIdx, "hostile"); NoRing(tributeIdx, "tribute");
                    NoRing(returningIdx, "returning"); NoRing(besiegerIdx, "besieger"); NoRing(camperIdx, "camper");
                    NoRing(strangerIdx, "stranger");
                    foreach (var (party, index) in new[] { (ally, allyIdx), (hostile, hostileIdx), (tribute, tributeIdx),
                        (returning, returningIdx), (besieger, besiegerIdx), (camper, camperIdx), (stranger, strangerIdx) })
                    {
                        var click = S.ClickAt(false, index);
                        Require(S.TryResolve(click, Gate(), out var pos) && pos == S.Entries[index].Position, $"{when}: missed selection on {party}");
                    }
                }
                View("ordinary near", near);
                View("ordinary far", far);

                // Measure the baseline: the 300-party crowd must add exactly its parties.
                int baseline = S.Entries.Count;
                Require(baseline >= 7, $"fix 23: the staged groups must be in the measured baseline ({baseline})");
                Enumerable.Range(0, 300).Select(_ => f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far)).ToArray();
                Read();
                Require(S.Entries.Count == baseline + 300,
                    $"I3: the crowd must add exactly its 300 parties to the measured baseline ({baseline} -> {S.Entries.Count})");
                // Capture per-kind totals to compare under colony focus.
                var crowdTotals = KindTotals(S);
                View("crowded near", near);
                View("crowded far", far);
                Require(G.Batches.All(b => b.Vertices <= 40000), "I3: batch budget");

                // Draw-off suppresses optional detail only; the public list stays untouched.
                Require(S.TryResolve(S.ClickAt(false, S.IndexOf(returning, false)), Gate(), out _), "I3: selection must survive the crowd");
                int beforeOff = S.Entries.Count;
                G.BuildIfChanged(S, new MovementGate(surface, true, false, false, LivingWorldMod.Stored.mapDetail), near);
                Require(G.Ranges.Count == 0 && G.Batches.Count == 0 && S.Entries.Count == beforeOff, "A5: draw-off must suppress detail only");
                Read();

                // Quiet suppresses connector lines and dots but keeps totals and selection.
                settings.mapDetail = MapDetailLevel.Quiet;
                Read();
                int quietEntries = S.Entries.Count;
                G.BuildIfChanged(S, Gate(), near);
                Require(G.Ranges.Where(r => !r.Debug).All(r => r.DashCount == 0 && r.DotVertices == 0), "G9: quiet must suppress connector lines and dots");
                Require(G.Ranges.Where(r => !r.Debug).All(r => r.MarkerVertices == 0), "G9: quiet keeps no public rings (v0.5 retired them)");
                Require(S.Entries.Count == quietEntries, "G9: quiet must keep the total");
                Require(S.TryResolve(S.ClickAt(false, S.IndexOf(ally, false)), Gate(), out _), "G9: quiet must keep selection");

                // Colony focus keeps one public sample and limits only the extra connector mark.
                var keepsExtra = AccessTools.Method(typeof(MovementOverlay), "ColonyKeepsExtra");
                Require(keepsExtra != null, "the colony extra-mark filter is missing (fix 06 is not implemented)");
                settings.mapDetail = MapDetailLevel.ColonyFocused;
                Read();
                Require(S.IndexOf(stranger, false) >= 0, "fix 06: colony focus must keep the private row in the public sample");
                Require(S.IndexOf(returning, false) >= 0, "fix 06: a return leg must survive colony focus (the review 06 regression)");
                Require(S.IndexOf(ally, false) >= 0 && S.IndexOf(besieger, false) >= 0, "G2: public announcements and stops must survive");
                var colonyTotals = KindTotals(S);
                foreach (var (kind, count) in colonyTotals)
                    Require(count == crowdTotals[kind], $"fix 06: colony focus must keep the {kind} total identical ({count} vs {crowdTotals[kind]})");
                int total = 0;
                foreach (MovementKind k in Enum.GetValues(typeof(MovementKind))) total += S.Count(k);
                Require(total == S.Entries.Count, "A11/G13: the visible count must equal the drawn list from one sample");
                // Every drawn connector is an obligation or a near-home goal; a distant public goal loses its mark.
                G.BuildIfChanged(S, Gate(), near);
                Require(G.GeometryProblem() == null, G.GeometryProblem());
                int dropped = 0;
                for (int i = 0; i < S.Entries.Count; i++)
                {
                    var row = S.Entries[i];
                    var range = G.Ranges.FirstOrDefault(x => !x.Debug && x.Row == i);
                    Require(range.MarkerVertices == 0, $"fix 06: colony focus keeps the row but the public rings are retired (row {i})");
                    bool keeps = (bool)keepsExtra.Invoke(S, new object[] { row });
                    if (!row.Destination.Valid)
                        Require(range.DashCount == 0, $"fix 06: a row without a public goal draws no connector (row {i})");
                    else if (keeps)
                        Require(range.DashCount > 0, $"fix 06: an obligation or near-home goal keeps its connector (row {i})");
                    else
                    {
                        Require(range.DashCount == 0, $"fix 06: a distant public goal must lose the extra mark (row {i})");
                        dropped++;
                    }
                }
                Log.Message($"{Tag}fix 06: colony focus kept the identical sample and limited {dropped} distant extra marks");
                settings.mapDetail = MapDetailLevel.Current;
                Read();
                Require(S.IndexOf(stranger, false) >= 0, "G2: leaving colony focus must restore the private row");
                foreach (var layer in Find.WorldGrid.PlanetLayers.Values)
                {
                    var gate = S.ReadGate(layer, true);
                    S.Refresh(gate, ++time);
                    S.Refresh(gate, time + .01);
                    int sum = 0;
                    foreach (MovementKind k in Enum.GetValues(typeof(MovementKind))) sum += S.Count(k);
                    Require(sum == S.Entries.Count, $"A11/G13: counts must come from one sample on {layer}");
                }
                Read();

                var stale = S.ClickAt(false, S.IndexOf(ally, false));
                Require(S.TryResolve(stale, Gate(), out _), "I4: baseline handle must resolve");
                ally.Destroy();
                Read();
                Require(!S.TryResolve(stale, Gate(), out _), "I4: a replaced group must invalidate its handle");
                var replacement = f.Party(LWPartyDefOf.LW_Merchants, faction: allyOwner);
                Read();
                var ownerClick = S.ClickAt(false, S.IndexOf(replacement, false));
                replacement.SetFaction(hostileOwner);
                Read();
                Require(!S.TryResolve(ownerClick, Gate(), out _), "I4: an owner change must invalidate its handle");
                var hiddenFaction = all.FirstOrDefault(x => x != null && x.Hidden);
                if (hiddenFaction != null)
                {
                    var hiddenClick = S.ClickAt(false, S.IndexOf(replacement, false));
                    replacement.SetFaction(hiddenFaction);
                    Read();
                    Require(!S.TryResolve(hiddenClick, Gate(), out _), "I4: a hidden transition must invalidate its handle");
                }
                else Log.Message($"{Tag}I4: no hidden faction in the world, hidden transition skipped");

                var liveLayer = WorldDrawLayer_LWMovement.ForCurrentWorld();
                if (liveLayer != null)
                {
                    long samples = liveLayer.Snapshot.Samples, builds = liveLayer.Geometry.Builds, uploads = liveLayer.Uploads;
                    var off = liveLayer.Snapshot.ReadGate(PlanetLayer.Selected, false);
                    liveLayer.Snapshot.Refresh(off, 12345);
                    Require(liveLayer.Snapshot.Samples == samples, "I1: an inactive gate must not sample");
                    if (!WorldDrawLayer_LWMovement.ViewActive)
                    {
                        liveLayer.Render();
                        Require(liveLayer.Geometry.Builds == builds && liveLayer.Uploads == uploads, "I1: the overlay must be dormant outside the active view");
                    }
                }

                var legend = new MovementLegend();
                var collapsedField = AccessTools.Field(typeof(MovementLegend), "collapsed");
                collapsedField.SetValue(legend, true);
                AccessTools.Method(typeof(MovementLegend), "Reset", new[] { typeof(bool) }).Invoke(legend, new object[] { false });
                Require(!(bool)collapsedField.GetValue(legend), "A13: the collapse must never persist across resets");
                var partyIcon = AccessTools.Method(typeof(MovementLegend), "PartyIcon", new[] { typeof(MovementKind) });
                Require(partyIcon != null, "A4: the legend party glyph resolver is missing");
                Require((UnityEngine.Object)partyIcon.Invoke(null, new object[] { MovementKind.Visitors }) == LWPartyDefOf.LW_Visitors.Icon, "A4: the legend kin glyph must be the visitors icon");
                var kinArt = PartyIconChecks.Expected("LivingWorld/World/KinCollection");
                Require(kinArt != merchantArt, "A4/M1: kin collection art must differ from the merchant pouch");
                Log.Message($"{Tag}recognition entries={S.Entries.Count} vertices={G.Vertices.Count} batches={G.Batches.Count}");
            }
            finally
            {
                if (allyRelation != null) allyRelation.kind = savedKind;
            }
        }
        finally
        {
            settings.mapDetail = savedDetail;
            settings.overlayMode = savedMode;
        }
    }

    // These cases run on the shipped rig and observe through existing internals only; nothing here adds or changes a production member.

    /// <summary>Logs raw and clamped detail so the external digest runs can pin the selector's effective value.</summary>
    private static void EchoDetail()
    {
        var s = LivingWorldMod.Stored;
        Log.Message($"{Tag}detail echo plan={AutoTest.Plan} raw={s.mapDetailRaw} effective={s.mapDetail}");
        if (s.mapDetailRaw != (int)s.mapDetail)
            Log.Warning($"{Tag}detail echo MISMATCH raw={s.mapDetailRaw} effective={s.mapDetail} (the selector did not clamp)");
    }

    /// <summary>A snapshot of journeys, collections and counters taken while paused, so any diff comes from the code under test.</summary>
    private static string SimDigest()
    {
        var sb = new StringBuilder();
        sb.Append("parties=").Append(WorldParty.All.Count)
          .Append("|journeys=").Append(string.Join(",", WorldParty.All.OrderBy(p => p.ID)
              .Select(p => $"{p.ID}:{p.phase}:{p.Tile}:{p.destinationId}:{p.originId}")))
          .Append("|factions=").Append(Find.FactionManager.AllFactionsListForReading.Count);
        var c = LivingWorldComponent.Instance;
        if (c != null)
            sb.Append("|comp=").Append(c.factionStates.Count).Append(c.contexts.Count).Append(c.wars.Count).Append(c.tradeLinks.Count)
              .Append(c.npcVisits.Count).Append(c.figures.Count).Append(c.revenge.Count).Append(c.aidRequests.Count).Append(c.roots.Count)
              .Append(c.refugees.Count).Append(c.warRequests.Count).Append(c.prisoners.Count).Append(c.deeds.Count).Append(c.tributaries.Count)
              .Append(c.hires.Count).Append(c.siegeCredits.Count);
        sb.Append("|stats=").Append(NpcVisits.StatArrived).Append(NpcVisits.StatLaunched).Append(Camps.StatSpawned)
          .Append(Interception.StatEncounters).Append(Trade.StatLaunched);
        return sb.ToString();
    }

    private static Dictionary<MovementKind, int> KindTotals(MovementOverlay S)
    {
        var d = new Dictionary<MovementKind, int>();
        foreach (MovementKind k in Enum.GetValues(typeof(MovementKind))) d.Add(k, S.Count(k));
        return d;
    }

    private static string Totals(Dictionary<MovementKind, int> d) => string.Join(",", d.Select(kv => $"{kv.Key}={kv.Value}"));

    /// <summary>A matched view with enough kinds and stops for the legend and the mark filter; returns the staged parties for ID
    /// pinning.</summary>
    private static List<WorldParty> StageView(MovementChecks.Fixture f)
    {
        var staged = new List<WorldParty>
        {
            f.Party(LWPartyDefOf.LW_Merchants),
            f.Party(LWPartyDefOf.LW_Tribute),
        };
        var returning = f.Party(LWPartyDefOf.LW_Merchants);
        returning.phase = PartyPhase.Returning;
        returning.Tile = f.B.Tile;
        staged.Add(returning);
        var stranger = f.Party(LWPartyDefOf.LW_Merchants);
        stranger.phase = PartyPhase.Outbound;
        stranger.destinationId = -1;
        stranger.destinationTile = f.Far.Tile;
        staged.Add(stranger);
        var besieger = f.Party(LWPartyDefOf.LW_WarBand);
        besieger.siegeUntilTick = Find.TickManager.TicksGame + 500;
        staged.Add(besieger);
        return staged;
    }

    private static void WithRig(Action<LivingWorldSettings, MovementChecks.Fixture> run)
    {
        var settings = LivingWorldMod.Stored;
        var saved = (settings.overlayMode, settings.mapDetail, DebugViewSettings.drawWorldObjects);
        try
        {
            settings.overlayMode = WorldOverlayMode.Movement;
            DebugViewSettings.drawWorldObjects = true;
            using var f = new MovementChecks.Fixture();
            run(settings, f);
        }
        finally
        {
            (settings.overlayMode, settings.mapDetail, DebugViewSettings.drawWorldObjects) = saved;
        }
    }

    /// <summary>Map detail is appearance only: journeys and public totals stay identical under all three choices.</summary>
    private static void DetailNeutral()
    {
        WithRig((settings, f) =>
        {
            var staged = StageView(f);
            var S = new MovementOverlay();
            var G = new MovementGeometry();
            var surface = Find.WorldGrid.Surface;
            var scale = ScaleAt(15, 1f);
            double time = 100;
            string sim = SimDigest();
            Dictionary<MovementKind, int> current = null, quiet = null;
            foreach (var level in new[] { MapDetailLevel.Current, MapDetailLevel.Quiet, MapDetailLevel.ColonyFocused })
            {
                settings.mapDetail = level;
                var gate = S.ReadGate(surface, true);
                Require(gate.Detail == level, $"detail-neutral: the gate must carry {level}");
                S.Refresh(gate, ++time);
                Require(G.BuildIfChanged(S, gate, scale), $"detail-neutral: {level} must build");
                Require(SimDigest() == sim, $"detail-neutral: changing the map detail to {level} touched the simulation");
                var now = KindTotals(S);
                foreach (var p in staged)
                    Require(S.IndexOf(p, false) >= 0, $"detail-neutral: {level} must keep every staged ID in the public sample");
                if (current == null) current = now;
                else foreach (var (kind, count) in now)
                    Require(count == current[kind], $"detail-neutral: {level} must keep the {kind} total identical ({count} vs {current[kind]})");
                if (level == MapDetailLevel.Quiet) quiet = now;
            }
            Require(quiet.SequenceEqual(current), $"detail-neutral: quiet must keep the public totals ({Totals(quiet)} vs {Totals(current)})");
            Log.Message($"{Tag}detail-neutral: journeys, staged IDs and public totals identical under all three choices (current={Totals(current)})");
        });
    }

    /// <summary>Compose a fresh overlay's legend and read its rows' texts (Language + Compose, as ComposeRows does).</summary>
    private static (IList Items, Func<int, string> Text) ComposedRows(MovementOverlay S)
    {
        var type = typeof(MovementLegend);
        var legend = S.Legend;
        AccessTools.Method(type, "Language")?.Invoke(legend, null);
        AccessTools.Method(type, "Compose").Invoke(legend, new object[] { S });
        var field = AccessTools.Field(type, "items");
        var list = (IList)field.GetValue(legend);
        var text = AccessTools.Property(field.FieldType.GetGenericArguments()[0], "Text");
        return (list, i => (string)text.GetValue(list[i]));
    }

    /// <summary>The legend stays readable at 1280x720 under every choice: the painted two-tier window keeps the group
    /// list and both marks collapsed, and the open key still fits the column.</summary>
    private static void LegendFits()
    {
        var settings = LivingWorldMod.Stored;
        var screen = (UI.screenWidth, UI.screenHeight, settings.relationMarks);
        try
        {
            WithRig((s, f) =>
            {
                StageView(f);
                settings.relationMarks = RelationMarkStyle.Badges;
                var S = new MovementOverlay();
                var surface = Find.WorldGrid.Surface;
                double time = 100;
                UI.screenWidth = 1280;
                UI.screenHeight = 720;
                var bar = Find.ColonistBar;
                float top = OverlayLegend.TopFor(Prefs.DevMode, bar?.DrawLocs, bar?.Size ?? Vector2.zero, bar?.Scale ?? 1f);
                string friendly = (Prefix + "_MarkFriendly").Translate().Resolve();
                string enemy = (Prefix + "_MarkEnemy").Translate().Resolve();
                foreach (var level in new[] { MapDetailLevel.Current, MapDetailLevel.Quiet, MapDetailLevel.ColonyFocused })
                {
                    s.mapDetail = level;
                    var gate = S.ReadGate(surface, true);
                    S.Refresh(gate, ++time);
                    S.Refresh(gate, time + .01);
                    var legend = S.Legend;
                    var type = typeof(MovementLegend);
                    var (rows, text) = ComposedRows(S);
                    int items = rows.Count;
                    int keyStart = Enumerable.Range(0, items).FirstOrDefault(i => text(i) == (Prefix + "_GOrders").Translate().Resolve(), -1);
                    int markA = Enumerable.Range(0, items).FirstOrDefault(i => text(i) == friendly, -1);
                    int markB = Enumerable.Range(0, items).FirstOrDefault(i => text(i) == enemy, -1);
                    Require(markA > keyStart && markB > markA, $"legend-fits {level}: the composed legend must carry both mark rows after the key head");
                    Require(items >= Rows.Length && keyStart > 0,
                        $"legend-fits {level}: the composed legend must explain the key after the group rows ({items} rows, key at {keyStart})");
                    float availH = UI.screenHeight - top - 164f - 16f;
                    int fixedRows = Prefs.DevMode ? 3 : 2;
                    float width = Mathf.Min(350f, UI.screenWidth * .5f - Alert.Width - 12f - 48f);
                    Require(width > 100f && UI.screenWidth - width - Alert.Width - 12f >= 0,
                        $"legend-fits {level}: the panel must fit horizontally (width={width:F0})");
                    AccessTools.Method(type, "MeasureRows").Invoke(legend, new object[] { width });
                    var heights = (IList)AccessTools.Field(type, "rowHeights").GetValue(legend);
                    // Draw's own math: the collapse row when the painted rows overflow, then the pixel walk.
                    float Painted(bool open)
                    {
                        AccessTools.Field(type, "keyExpanded").SetValue(legend, open);
                        float totalH = 0f;
                        for (int v = 0; v < legend.VisualCount; v++) totalH += (float)heights[legend.ItemAt(v)];
                        bool collapse = totalH > availH - fixedRows * 23f;
                        var (visible, paintedH) = legend.PaintWindow(availH - (fixedRows + (collapse ? 1 : 0)) * 23f);
                        Require(visible > 0, $"legend-fits {level}: the {(open ? "open" : "collapsed")} key must paint a row");
                        return (fixedRows + (collapse ? 1 : 0)) * 23f + paintedH + 16f;
                    }
                    float collapsed = Painted(false);
                    var painted = Enumerable.Range(0, legend.VisualCount).Select(v => legend.ItemAt(v)).ToArray();
                    Require(painted.SequenceEqual(Enumerable.Range(0, keyStart).Concat(new[] { markA, markB })),
                        $"legend-fits {level}: collapsed must paint the {keyStart} ordinary rows plus both marks (painted {painted.Length} of {items})");
                    Require(top + collapsed <= UI.screenHeight,
                        $"legend-fits {level}: the collapsed panel must stay readable on a 720 screen (top={top:F0} height={collapsed:F0})");
                    float open = Painted(true);
                    Require(legend.VisualCount == items && open > collapsed && top + open <= UI.screenHeight,
                        $"legend-fits {level}: the open key must add rows and still fit (open={open:F0} collapsed={collapsed:F0} height limit {UI.screenHeight - top:F0})");
                    Log.Message($"{Tag}legend-fits {level}: items={items} keyAt={keyStart} collapsed={painted.Length} rows {collapsed:F0}px, open {items} rows {open:F0}px, top+height<={UI.screenHeight}");
                }
            });
        }
        finally { (UI.screenWidth, UI.screenHeight, settings.relationMarks) = screen; }
    }

    /// <summary>With 300 parties staged, sampling, building and draw calls stay within the gate budgets.</summary>
    private static void CrowdGate()
    {
        WithRig((settings, f) =>
        {
            StageView(f);
            Enumerable.Range(0, 300).Select(_ => f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far)).ToArray();
            var S = new MovementOverlay();
            var G = new MovementGeometry();
            var surface = Find.WorldGrid.Surface;
            double time = 100;
            MovementGate Gate() => S.ReadGate(surface, true);
            void Read() { var g = Gate(); S.Refresh(g, ++time); S.Refresh(g, time + .01); }
            settings.mapDetail = MapDetailLevel.Current;
            Read();
            Require(S.Entries.Count >= 305, $"crowd-gate: the complete public list must survive the crowd ({S.Entries.Count})");
            var near = ScaleAt(15, S.IconFactor * 1.35f);
            long samples = S.Samples;
            for (int i = 0; i < 5; i++) Require(S.Refresh(Gate(), time += .11), $"crowd-gate: sample {i} at the cadence must run");
            Require(S.Samples == samples + 5, $"crowd-gate: the cadence must take exactly one sample per scheduled tick ({S.Samples - samples})");
            for (int i = 0; i < 10; i++) Require(!S.Refresh(Gate(), time), "crowd-gate: a same-instant refresh must be refused");
            Require(S.Samples == samples + 5, "crowd-gate: the rapid fire must not sample");
            foreach (var level in new[] { MapDetailLevel.Current, MapDetailLevel.Quiet, MapDetailLevel.ColonyFocused })
            {
                settings.mapDetail = level;
                Read();
                long builds = G.Builds;
                Require(G.BuildIfChanged(S, Gate(), near), $"crowd-gate: {level} must build once");
                Require(!G.BuildIfChanged(S, Gate(), near), $"crowd-gate: {level} must not rebuild unchanged");
                Require(G.Builds == builds + 1, $"crowd-gate: {level} build budget ({G.Builds - builds})");
                Require(G.GeometryProblem() == null, G.GeometryProblem());
                Require(G.Batches.All(b => b.Vertices <= 40000), $"crowd-gate: {level} batch budget");
                Require(G.Batches.Count <= 8 && G.PublicBatches <= 4,
                    $"crowd-gate: {level} draw-call budget batches={G.Batches.Count} public={G.PublicBatches}");
                Require(G.Ranges.Count(r => !r.Debug) <= S.Entries.Count,
                    $"crowd-gate: {level} geometry ranges must stay within the public list ({G.Ranges.Count(r => !r.Debug)}/{S.Entries.Count})");
                Require(G.Vertices.Count <= S.Entries.Count * 148 + 64,
                    $"crowd-gate: {level} vertex budget ({G.Vertices.Count} > {S.Entries.Count * 148 + 64})");
                Log.Message($"{Tag}crowd-gate {level}: entries={S.Entries.Count} vertices={G.Vertices.Count} batches={G.Batches.Count} public={G.PublicBatches}");
            }
        });
    }

    private static Dictionary<string, object> Fields(LivingWorldSettings s) =>
        typeof(LivingWorldSettings).GetFields(BindingFlags.Public | BindingFlags.Instance).ToDictionary(f => f.Name, f => f.GetValue(s));

    private static void SaveSettings(string file, LivingWorldSettings s)
    {
        Require(Scribe.mode == LoadSaveMode.Inactive, "reset-savediff: a Scribe session is open");
        Scribe.saver.InitSaving(file, "SettingsBlock");
        try { Scribe_Deep.Look(ref s, "ModSettings"); }
        finally { Scribe.saver.FinalizeSaving(); }
    }

    private sealed class ScratchDir : IDisposable
    {
        internal readonly string Path;
        internal ScratchDir(string name)
        {
            string root = Environment.GetEnvironmentVariable("LIVINGWORLD_SCRATCH");
            Path = System.IO.Path.Combine(root ?? System.IO.Path.GetTempPath(), $"lw-s3-{name}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>The reset restores appearance only: the saves differ in the single mapDetail line and the simulation is
    /// untouched.</summary>
    private static void ResetSaveDiff()
    {
        var settings = LivingWorldMod.Stored;
        var savedDetail = settings.mapDetail;
        Require(Scribe.mode == LoadSaveMode.Inactive, "reset-savediff: a Scribe session is open");
        using var dir = new ScratchDir("reset");
        string fileA = System.IO.Path.Combine(dir.Path, "before.xml"), fileB = System.IO.Path.Combine(dir.Path, "after.xml");
        try
        {
            settings.mapDetail = MapDetailLevel.Quiet;
            string sim = SimDigest();
            Dictionary<string, object> before = Fields(settings);
            SaveSettings(fileA, settings);
            settings.ResetMapDetail();
            SaveSettings(fileB, settings);
            Require(SimDigest() == sim, "reset-savediff: the reset touched the simulation");
            Dictionary<string, object> after = Fields(settings);
            List<string> changed = before.Where(kv => !Equals(kv.Value, after[kv.Key])).Select(kv => kv.Key).ToList();
            Require(changed.SequenceEqual(new[] { "mapDetailRaw" }), $"reset-savediff: the reset touched settings: {string.Join(", ", changed)}");
            string[] a = File.ReadAllLines(fileA), b = File.ReadAllLines(fileB);
            Require(a.Length == b.Length, "reset-savediff: the saved files differ in length");
            List<int> diff = Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]).ToList();
            Require(diff.Count == 1 && a[diff[0]].Contains("<mapDetail>") && b[diff[0]].Trim() == "<mapDetail>0</mapDetail>",
                $"reset-savediff: the save diff must be the single mapDetail line, got {diff.Count}: {string.Join(" | ", diff.Select(i => a[i] + " -> " + b[i]))}");
            Log.Message($"{Tag}reset-savediff: appearance only — one mapDetail line in the save, simulation untouched");
        }
        finally { settings.mapDetail = savedDetail; }
    }

    private static double Percentile(double[] sorted, double p) =>
        sorted[Math.Min(sorted.Length - 1, Math.Max(0, (int)Math.Ceiling(p * sorted.Length) - 1))];

    /// <summary>Quiet builds strictly fewer vertices and drops connectors without getting slower (loose p95 bound;
    /// headless timing is noisy, the vertex reduction is the invariant).</summary>
    private static void QuietWork()
    {
        WithRig((settings, f) =>
        {
            StageView(f);
            Enumerable.Range(0, 24).Select(_ => f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far)).ToArray();
            var S = new MovementOverlay();
            var G = new MovementGeometry();
            var surface = Find.WorldGrid.Surface;
            double time = 100;
            MovementGate Gate() => S.ReadGate(surface, true);
            S.Refresh(Gate(), ++time);
            var near = ScaleAt(15, S.IconFactor * 1.35f);
            var far = ScaleAt(98, S.IconFactor * 1.35f);
            (double[] Ms, long Bytes, int Vertices, int Triangles, int Dashes, int Dots) Measure(MapDetailLevel level)
            {
                settings.mapDetail = level;
                const int Iterations = 24;
                var ms = new double[Iterations];
                long bytes = 0, builds = G.Builds, samples = S.Samples;
                for (int i = 0; i < Iterations; i++)
                {
                    time += .11;
                    Require(S.Refresh(Gate(), time), $"quiet-work: {level} iteration {i} must sample");
                    long b0 = GC.GetAllocatedBytesForCurrentThread();
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    Require(G.BuildIfChanged(S, Gate(), i % 2 == 0 ? near : far), $"quiet-work: {level} iteration {i} must build");
                    sw.Stop();
                    ms[i] = sw.Elapsed.TotalMilliseconds;
                    bytes += GC.GetAllocatedBytesForCurrentThread() - b0;
                }
                Require(G.Builds == builds + Iterations && S.Samples == samples + Iterations,
                    $"quiet-work: {level} step budget builds={G.Builds - builds} samples={S.Samples - samples}");
                Array.Sort(ms);
                return (ms, bytes, G.Vertices.Count, G.Triangles.Count,
                    G.Ranges.Where(r => !r.Debug).Sum(r => r.DashCount), G.Ranges.Where(r => !r.Debug).Sum(r => r.DotVertices));
            }
            var cur = Measure(MapDetailLevel.Current);
            var quiet = Measure(MapDetailLevel.Quiet);
            Require(quiet.Vertices < cur.Vertices, $"quiet-work: quiet must build fewer vertices ({quiet.Vertices} vs {cur.Vertices})");
            Require(quiet.Dashes == 0 && cur.Dashes > 0, $"quiet-work: quiet must drop the connector lines (quiet={quiet.Dashes} cur={cur.Dashes})");
            Require(Percentile(quiet.Ms, .95) <= Percentile(cur.Ms, .95) * 1.5 + 0.5,
                $"quiet-work: quiet must not cost more (p95 {Percentile(quiet.Ms, .95):F2} vs {Percentile(cur.Ms, .95):F2} ms)");
            Log.Message($"{Tag}G4 quiet-vs-current iterations=24 build p50/p95/max ms " +
                $"cur={Percentile(cur.Ms, .5):F2}/{Percentile(cur.Ms, .95):F2}/{cur.Ms.Max():F2} " +
                $"quiet={Percentile(quiet.Ms, .5):F2}/{Percentile(quiet.Ms, .95):F2}/{quiet.Ms.Max():F2} " +
                $"vertices cur={cur.Vertices} quiet={quiet.Vertices} triangles cur={cur.Triangles} quiet={quiet.Triangles} " +
                $"alloc-bytes/build cur={cur.Bytes / 24} quiet={quiet.Bytes / 24} dashes cur={cur.Dashes} quiet={quiet.Dashes} dots cur={cur.Dots} quiet={quiet.Dots}");
        });
    }

    /// <summary>When off the overlay is invisible, resets a dirty snapshot once, then does no work and allocates nothing.</summary>
    private static void DormantOff()
    {
        var settings = LivingWorldMod.Stored;
        var savedMode = settings.overlayMode;
        var layer = MovementChecks.Layer();
        Require(layer != null, "dormant-off: the movement layer is missing");
        try
        {
            settings.overlayMode = WorldOverlayMode.Off;
            Require(!WorldOverlay.MovementMode, "dormant-off: mode off must not be movement mode");
            Require(!layer.Visible, "dormant-off: the layer must stay invisible while the overlay is off");
            // Dirty the snapshot behind the guard's back while the mode is on.
            settings.overlayMode = WorldOverlayMode.Movement;
            using var f = new MovementChecks.Fixture();
            f.Party(LWPartyDefOf.LW_Merchants);
            var gate = layer.Snapshot.ReadGate(Find.WorldGrid.Surface, true);
            layer.Snapshot.Refresh(gate, Time.realtimeSinceStartupAsDouble + 10);
            Require(layer.Snapshot.Entries.Count > 0, "dormant-off: the dirty fixture must sample");
            settings.overlayMode = WorldOverlayMode.Off;
            long samples = layer.Snapshot.Samples, builds = layer.Geometry.Builds, uploads = layer.Uploads,
                pubs = layer.PublicSubmissions, debugs = layer.DebugSubmissions;
            layer.Render(); // the off guard resets a dirty snapshot, then returns
            Require(layer.Snapshot.Entries.Count == 0 && layer.Geometry.Batches.Count == 0,
                "dormant-off: the off guard must reset a dirty snapshot");
            Require(layer.Snapshot.Samples == samples && layer.Geometry.Builds == builds && layer.Uploads == uploads
                && layer.PublicSubmissions == pubs && layer.DebugSubmissions == debugs,
                "dormant-off: an off render must not sample, build or submit");
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++) layer.Render();
            Require(GC.GetAllocatedBytesForCurrentThread() == bytes, "dormant-off: clean off renders must allocate nothing beyond the guard");
            Require(layer.Snapshot.Samples == samples && layer.Geometry.Builds == builds && layer.Uploads == uploads
                && layer.PublicSubmissions == pubs && layer.DebugSubmissions == debugs,
                "dormant-off: repeated off renders must stay frozen");
            Log.Message($"{Tag}dormant-off: invisible while off, dirty snapshot reset once, then zero work and zero allocation");
        }
        finally
        {
            settings.overlayMode = savedMode;
            MovementChecks.Layer()?.ResetMovement();
        }
    }

    /// <summary>The geometry key compares the rendered shape, so a phase flip at a fixed position must rebuild.</summary>
    private static void PhaseFlip()
    {
        WithRig((settings, f) =>
        {
            settings.mapDetail = MapDetailLevel.Current;
            var stranger = f.Party(LWPartyDefOf.LW_Merchants);
            stranger.phase = PartyPhase.Outbound;
            stranger.destinationId = -1;
            stranger.destinationTile = f.Far.Tile;
            var S = new MovementOverlay();
            var G = new MovementGeometry();
            var surface = Find.WorldGrid.Surface;
            double time = 100;
            var gate = S.ReadGate(surface, true);
            S.Refresh(gate, ++time);
            var near = ScaleAt(15, S.IconFactor * 1.35f);
            int idx = S.IndexOf(stranger, false);
            Require(idx >= 0, "phase-flip: the staged party is missing from the public sample");
            Require(G.BuildIfChanged(S, gate, near), "phase-flip: the first build must run");
            int outbound = G.Ranges.FirstOrDefault(x => !x.Debug && x.Row == idx).MarkerVertices;
            Require(outbound == 0, $"phase-flip: the outbound leg draws no public ring (v0.5 retired them, got {outbound})");
            stranger.phase = PartyPhase.Returning;
            S.Refresh(gate, ++time);
            Require(S.Entries[idx].Status == MovementStatus.Returning, "phase-flip: the leg must read as returning");
            Require(G.BuildIfChanged(S, gate, near),
                "fix 21: a phase flip between two moving statuses must rebuild the geometry (the key missed the pennant)");
            int pennant = G.Ranges.FirstOrDefault(x => !x.Debug && x.Row == idx).MarkerVertices;
            Require(pennant == 0, $"phase-flip: the return leg draws no public ring either (v0.5 retired them, got {pennant})");
            Log.Message($"{Tag}phase-flip: the fixed-position phase flip rebuilt with no public ring ({outbound} -> {pennant} vertices)");
        });
    }

    /// <summary>An inactive refresh keeps the pending focus against the empty sample; the deadline still drops it.</summary>
    private static void FocusPending()
    {
        var all = Find.FactionManager.AllFactionsListForReading;
        Require(Find.WorldSelector != null, "focus-pending SKIP: no world selector");
        var settings = LivingWorldMod.Stored;
        var saved = (settings.overlayMode, settings.mapDetail, DebugViewSettings.drawWorldObjects, PlanetLayer.Selected);
        try
        {
            settings.overlayMode = WorldOverlayMode.Movement;
            settings.mapDetail = MapDetailLevel.Current;
            DebugViewSettings.drawWorldObjects = true;
            using var f = new MovementChecks.Fixture();
            var enemy = all.FirstOrDefault(x => x != null && !x.Hidden && !x.defeated && x.HostileTo(f.A.Faction));
            Require(enemy != null, "focus-pending SKIP: no faction hostile to the fixture town's owner");
            LivingWorldComponent.Instance.tributaries.Add(new TributaryRecord
                { settlementId = f.A.ID, state = TributaryState.Held, townName = f.A.Label });
            PlanetLayer.Selected = Find.WorldGrid.Surface;
            var band = f.Party(LWPartyDefOf.LW_WarBand, faction: enemy, goal: f.A);
            band.siegeUntilTick = Find.TickManager.TicksGame + 500;
            band.siegeFactionId = f.A.Faction.loadID;
            Require(OpenMatters.ShowMarch(band), "focus-pending SKIP: the staged band is not a public march");
            Find.WorldSelector.Select(band, playSound: false);
            var S = new MovementOverlay();
            var surface = Find.WorldGrid.Surface;
            var active = S.ReadGate(surface, true);
            S.Refresh(active, 101);
            Require(S.IndexOf(band, false) >= 0, "focus-pending: the staged band must be in the public sample");
            S.Highlight(band, 101);
            S.Refresh(S.ReadGate(surface, true), 102);
            int painted = S.PaintedIndex;
            Require(painted >= 0, "focus-pending: the armed emphasis must paint on the active view");
            S.Refresh(S.ReadGate(surface, false), 103);
            Require(S.PaintedIndex == painted && painted >= 0,
                "fix 20: an inactive refresh must keep the pending focus against the empty sample");
            S.Refresh(S.ReadGate(surface, true), 104);
            Require(S.PaintedIndex == painted, "fix 20: the pending focus must resolve again when the view returns");
            S.Refresh(S.ReadGate(surface, true), 106);
            Require(S.PaintedIndex == -1, "focus-pending: the deadline must still drop the emphasis after the fix");
            Log.Message($"{Tag}focus-pending: the pending focus survived the inactive refresh and expired on schedule");
        }
        finally
        {
            (settings.overlayMode, settings.mapDetail, DebugViewSettings.drawWorldObjects, PlanetLayer.Selected) = saved;
            Find.WorldSelector.ClearSelection();
        }
    }

    /// <summary>A collapse clears itself when the list shrinks to fit; the expand control cannot vanish with zero rows.</summary>
    private static void LegendShrink()
    {
        var type = typeof(MovementLegend);
        var layout = AccessTools.Method(type, "Layout", new[] { typeof(int), typeof(int) });
        Require(layout != null, "the legend layout seam is missing (fix 31 is not implemented)");
        var collapsed = AccessTools.Field(type, "collapsed");
        var button = AccessTools.Field(type, "collapseButton");
        var legend = new MovementLegend();
        int visible = (int)layout.Invoke(legend, new object[] { 20, 10 });
        Require(visible == 9 && (bool)button.GetValue(legend), $"legend-shrink: an oversized list must offer the collapse (visible={visible})");
        collapsed.SetValue(legend, true);
        visible = (int)layout.Invoke(legend, new object[] { 20, 10 });
        Require(visible == 0, $"legend-shrink: a collapsed oversized list must hide its rows (visible={visible})");
        visible = (int)layout.Invoke(legend, new object[] { 5, 10 });
        Require(visible == 5 && !(bool)collapsed.GetValue(legend) && !(bool)button.GetValue(legend),
            $"legend-shrink: a list that shrinks to fit must clear the collapse and show its rows (visible={visible})");
        Log.Message($"{Tag}legend-shrink: the collapse clears when the list fits; the expand control cannot vanish with zero rows");
    }
}
