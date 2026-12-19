using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.BaseGen;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Town maps under KCSG (specs/compat-wave-c.md, cases k1 to k10; plan "townmaps"). KCSG replaces vanilla's town step, so Living World steers only the points
    /// KCSG reads and writes the aftermath's record. A step another mod replaces (VFE Settlers) or a KCSG resolver we do not steer gets the record alone. The cases
    /// are required when the framework (VEF) is active and its adapter must then be ready; without it they are one SKIP line, except k10 (the fixture search).
    /// </summary>
    public static partial class TownMapChecks
    {
        private const string VbgePackageId = "vanillaexpanded.basegeneration", Medieval2PackageId = "oskarpotocki.vfe.medieval2", ClassicalPackageId = "oskarpotocki.vfe.classical";
        private const string KcsgRooms = "KCSG room generation";

        private static int kcsgSkips;

        // ---- Probes (case-local patches, own Harmony id, undone in the case's finally) ----

        /// <summary>What the town's own pawn group symbol was asked for, and whether the town's people were generated in the town's scope.</summary>
        private sealed class KcsgProbe : IDisposable
        {
            private const string Id = "UrekD.LivingWorld.test.kcsgprobe";
            private static KcsgProbe current;
            private readonly Harmony harmony = new Harmony(Id);
            private readonly Faction faction;
            private readonly CompSettlementLife town;
            public float points = -1f;
            public PawnGroupKindDef kind;
            public int hits, scopedPawns, pawns;

            public KcsgProbe(Faction faction, CompSettlementLife town)
            {
                this.faction = faction;
                this.town = town;
                current = this;
                try
                {
                    harmony.Patch(AccessTools.Method(typeof(SymbolResolver_PawnGroup), nameof(SymbolResolver_PawnGroup.Resolve)), prefix: new HarmonyMethod(typeof(KcsgProbe), nameof(PawnGroupPrefix)));
                    harmony.Patch(AccessTools.Method(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), new[] { typeof(PawnGenerationRequest) }), prefix: new HarmonyMethod(typeof(KcsgProbe), nameof(PawnPrefix)));
                }
                catch
                {
                    // A constructor that throws is never disposed: the first patch and the static must not outlive it.
                    harmony.UnpatchAll(Id);
                    current = null;
                    throw;
                }
            }

            private static void PawnGroupPrefix(ResolveParams rp)
            {
                KcsgProbe p = current;
                if (p == null || rp.faction != p.faction || p.hits++ > 0) return;
                p.points = rp.pawnGroupMakerParams?.points ?? -1f;
                p.kind = rp.pawnGroupKindDef;
            }

            private static void PawnPrefix()
            {
                KcsgProbe p = current;
                if (p == null) return;
                p.pawns++;
                if (TownMixScope.MapTown == p.town) p.scopedPawns++;
            }

            public void Dispose()
            {
                harmony.UnpatchAll(Id);
                if (current == this) current = null;
            }
        }

        /// <summary>A step another mod replaced: spawns six humanlike pawns of the town's faction and skips the original (what Settlers' prefix does, without its content).</summary>
        private static class ReplaceStep
        {
            private const string Id = "UrekD.LivingWorld.test.replacestep";
            public static bool On;
            public const int Count = 6;

            public static IDisposable Install()
            {
                var harmony = new Harmony(Id);
                harmony.Patch(AccessTools.Method(typeof(GenStep_Settlement), "ScatterAt"), prefix: new HarmonyMethod(typeof(ReplaceStep), nameof(Prefix)) { priority = Priority.Last });
                On = true;
                return new Undo(() =>
                {
                    On = false;
                    harmony.UnpatchAll(Id);
                });
            }

            /// <summary>True when a patch of this class is still on vanilla's step (a case that did not undo it); it is removed here.</summary>
            public static bool Leaked()
            {
                bool leaked = On || (Harmony.GetPatchInfo(AccessTools.Method(typeof(GenStep_Settlement), "ScatterAt"))?.Prefixes.Any(p => p.owner == Id) ?? false);
                On = false;
                new Harmony(Id).UnpatchAll(Id);
                return leaked;
            }

            private static bool Prefix(Map map)
            {
                if (!On || map.Parent is not Settlement s || map.ParentFaction != s.Faction) return true;
                Faction f = map.ParentFaction;
                for (int i = 0; i < Count; i++)
                {
                    PawnKindDef kind = f.def.pawnGroupMakers.SelectMany(m => m.options).Select(o => o.kind).Where(k => k.RaceProps.Humanlike).RandomElement();
                    Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true));
                    GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                }
                return false;
            }
        }

        private sealed class Undo : IDisposable
        {
            private Action undo;

            public Undo(Action undo) => this.undo = undo;

            public void Dispose()
            {
                undo?.Invoke();
                undo = null;
            }
        }

        // ---- Plumbing ----

        private static System.Reflection.FieldInfo kcsgStructureLayout;

        /// <summary>
        /// KCSG sets <c>GenOption.structureLayout</c> for a faction with single layouts and never clears it; the pre-clear of a later settlement-layout town (<c>LayoutUtils.CleanRect</c>)
        /// reads that stale layout against its own, larger rect and throws "Error in GenStep: IndexOutOfRangeException" (an upstream fault: any play session that makes a single-layout
        /// town map and then a settlement-layout one has it). The maps of these cases are generated one after the other, so each starts from a cleared static.
        /// </summary>
        internal static void ResetStaleKcsgLayout()
        {
            if (!KcsgCompat.Active) return;
            kcsgStructureLayout ??= AccessTools.Field(AccessTools.TypeByName("KCSG.GenOption"), "structureLayout");
            kcsgStructureLayout?.SetValue(null, null);
        }

        private static (int total, int rooms) UpstreamMark() => (AutoTest.UpstreamErrorCount, AutoTest.UpstreamBy.TryGetValue(KcsgRooms, out int n) ? n : 0);

        /// <summary>A KCSG case fails on any upstream error but KCSG's own room generation (which is logged with its count).</summary>
        private static void UpstreamCheck(List<string> bad, string what, (int total, int rooms) mark)
        {
            (int total, int rooms) now = UpstreamMark();
            int other = now.total - mark.total - (now.rooms - mark.rooms);
            if (other > 0) bad.Add($"townmap ({what}): {other} upstream errors other than {KcsgRooms} were logged");
            if (now.rooms > mark.rooms) Log.Message($"{Tag}{what}: {now.rooms - mark.rooms} upstream errors of {KcsgRooms} (KCSG's own, filtered)");
        }

        /// <summary>One KCSG case, logged PASS, FAIL or SKIP by name; the body returns null when it ran, or the reason it could not.</summary>
        private static void KcsgCase(List<string> bad, string name, Func<string> body)
        {
            int before = bad.Count;
            string skip = null;
            (int total, int rooms) mark = UpstreamMark();
            Guard(bad, "kcsg " + name, () => skip = body());
            if (ReplaceStep.Leaked()) KcsgFail(bad, name, "the replaced-step patch was left on vanilla's town step (it is removed now)");
            UpstreamCheck(bad, "kcsg " + name, mark);
            if (skip != null && bad.Count == before) kcsgSkips++;
            Log.Message($"{Tag}kcsg {name}: {(bad.Count != before ? "FAIL" : skip != null ? "SKIP" : "PASS")}{(skip != null ? " (" + skip + ")" : "")}");
        }

        private static void KcsgFail(List<string> bad, string name, string what) => bad.Add($"townmap (kcsg {name}): {what}");

        private static bool Layouts => ModsConfig.IsActive(VbgePackageId) || ModsConfig.IsActive(Medieval2PackageId);

        /// <summary>Whether the pawn group kind's makers of the faction can make a group from the points (vanilla's own test, as <c>VanillaAccepts</c> for the settlement kind).</summary>
        private static bool Accepts(Settlement s, float points, PawnGroupKindDef kind)
        {
            Faction f = s.Faction;
            var parms = new PawnGroupMakerParms { faction = f, points = points, groupKind = kind, inhabitants = true, tile = s.Tile };
            return f.def.pawnGroupMakers != null && f.def.pawnGroupMakers.Any(m => m.kindDef == kind && m.CanGenerateFrom(parms));
        }

        /// <summary>The colony hostile to the town's faction for a case (field by field, as the aftermath cases do), then as it was.</summary>
        private sealed class Hostile : IDisposable
        {
            private readonly Faction faction, player;
            private readonly FactionRelation toPlayer, fromPlayer;
            private readonly FactionRelationKind kindTo, kindFrom;
            private readonly int goodwillTo, goodwillFrom;
            private readonly bool was;

            public Hostile(Faction faction)
            {
                this.faction = faction;
                player = Faction.OfPlayer;
                toPlayer = faction.RelationWith(player);
                fromPlayer = player.RelationWith(faction);
                kindTo = toPlayer.kind;
                kindFrom = fromPlayer.kind;
                goodwillTo = toPlayer.baseGoodwill;
                goodwillFrom = fromPlayer.baseGoodwill;
                was = faction.HostileTo(player);
                if (!was) SetRaidRelation(faction, player, FactionRelationKind.Hostile, -80);
            }

            public bool Ok => faction.HostileTo(player);

            public void Dispose()
            {
                if (was) return;
                toPlayer.kind = kindTo;
                toPlayer.baseGoodwill = goodwillTo;
                fromPlayer.kind = kindFrom;
                fromPlayer.baseGoodwill = goodwillFrom;
            }
        }

        /// <summary>The map of a town held open (the town's state as the case set it), with the pawns it made; closed with <see cref="CloseOpen"/>.</summary>
        private sealed class OpenMap
        {
            public Settlement town;
            public Map map;
            public PawnBaseline baseline;
            public readonly List<Pawn> made = new List<Pawn>();
            public bool closed;
        }

        private static OpenMap OpenMapOf(Settlement s)
        {
            var o = new OpenMap { town = s, baseline = PawnBaseline.Take() };
            ResetStaleKcsgLayout();
            TownMaps.Last = null;
            TownMaps.LastSkip = null;
            try
            {
                o.map = GetOrGenerateMapUtility.GetOrGenerateMap(s.Tile, new IntVec3(150, 1, 150), null);
                LongEventDrain.Drain("kcsg"); // v0.4 s13 round2: the burst has no frames; pump what the map queued
                if (o.map != null)
                    foreach (Pawn p in o.map.mapPawns.AllPawnsSpawned)
                        if (p.Faction == s.Faction) o.made.Add(p);
            }
            catch
            {
                CloseOpen(o);
                throw;
            }
            return o;
        }

        private static void CloseOpen(OpenMap o)
        {
            if (o == null || o.closed) return;
            o.closed = true;
            Dispose(o.map, o.town, o.baseline, o.made);
        }

        // ---- The cases ----

        /// <summary>k1 to k10. Required when VEF is active (its adapter must be ready); k10 runs everywhere.</summary>
        private static void KcsgCases(List<string> bad, LivingWorldComponent c)
        {
            kcsgTowns.Clear();
            KcsgCase(bad, "k10", () => K10(bad, c));
            KcsgCase(bad, "k11", () => K11(bad, c));
            if (!KcsgCompat.Expected) Log.Message($"{Tag}kcsg SKIP (Vanilla Expanded Framework is not active): k1 to k9");
            else
            {
                KcsgCase(bad, "k1", () => K1(bad));
                if (KcsgCompat.Active)
                {
                    KcsgCase(bad, "k2", () => K2(bad, c));
                    KcsgCase(bad, "k2s", () => K2s(bad, c));
                    KcsgCase(bad, "k3", () => K3(bad, c));
                    KcsgCase(bad, "k4", () => K4(bad, c));
                    KcsgCase(bad, "k5", () => K5(bad, c));
                    KcsgCase(bad, "k6", () => K6(bad, c));
                    KcsgCase(bad, "k7", () => K7(bad, c));
                    KcsgCase(bad, "k8", () => K8(bad, c));
                    KcsgCase(bad, "k9", () => K9(bad, c));
                }
            }
            Log.Message($"{Tag}kcsg skips={kcsgSkips}");
        }

        /// <summary>
        /// The towns the KCSG cases used so far: a town whose map was made before has its defenders kept by the world (vanilla reuses them), so the cases that need defenders to
        /// fall take a town no case used yet when the world has one.
        /// </summary>
        private static readonly HashSet<int> kcsgTowns = new HashSet<int>();

        private static CompSettlementLife Fresh(LivingWorldComponent c, Func<Faction, bool> prefer)
        {
            CompSettlementLife town = FindMapFixture(c, empire: false, prefer: prefer, strict: true, skip: t => kcsgTowns.Contains(t.Settlement.ID))
                ?? FindMapFixture(c, empire: false, prefer: prefer, strict: true);
            if (town != null) kcsgTowns.Add(town.Settlement.ID);
            return town;
        }

        private static CompSettlementLife LayoutFixture(LivingWorldComponent c, bool single) =>
            Fresh(c, f => KcsgCompat.Generates(f) && KcsgCompat.SingleLayout(f) == single);

        private static CompSettlementLife AnyKcsgFixture(LivingWorldComponent c) => Fresh(c, KcsgCompat.Generates);

        /// <summary>k1: the adapter is ready and both targets carry our hooks.</summary>
        private static string K1(List<string> bad)
        {
            const string name = "k1";
            if (!KcsgCompat.Active)
            {
                KcsgFail(bad, name, $"Vanilla Expanded Framework is active but the KCSG adapter is not ready (missing: {KcsgCompat.Missing ?? "nothing named"})");
                return null;
            }
            const string owner = LivingWorldStartup.HarmonyId;
            bool Has(IEnumerable<Patch> list) => list != null && list.Any(p => p.owner == owner);
            Patches step = Harmony.GetPatchInfo(KcsgCompat.ScatterAt), symbol = Harmony.GetPatchInfo(KcsgCompat.SettlementResolve);
            if (step == null || !Has(step.Prefixes) || !Has(step.Postfixes) || !Has(step.Finalizers)) KcsgFail(bad, name, "KCSG.GenStep_Settlement.ScatterAt lacks our prefix, postfix or finalizer");
            if (symbol == null || !Has(symbol.Prefixes)) KcsgFail(bad, name, "KCSG.SymbolResolver_Settlement.Resolve lacks our prefix");
            return null;
        }

        /// <summary>The checks both layout kinds share: the map went through our KCSG hooks, steered the points KCSG reads, and left its layout alone.</summary>
        private static void KcsgTown(List<string> bad, string name, CompSettlementLife town, Generated g, KcsgProbe probe, float factorBefore, bool expectSingle)
        {
            Settlement ts = town.Settlement;
            if (!Applied(bad, name, g)) return;
            TownMapStats st = g.stats;
            PawnGroupKindDef kind = KcsgCompat.GroupKind();
            float planned = TownMaps.PlannedPoints(town, kind) ?? -1f;
            if (st.recordOnly) KcsgFail(bad, name, "the map got the record only");
            if (!Near(st.points, planned) || !Accepts(ts, st.points, kind)) KcsgFail(bad, name, $"points {st.points:F0}, planned {planned:F0} for {kind?.defName}, in a maker's range: {Accepts(ts, st.points, kind)}");
            if (st.rect != st.vanillaRect || st.rect.IsEmpty) KcsgFail(bad, name, $"the grounds {st.vanillaRect} became {st.rect}, or are empty (the layout's own rect stands)");
            if (st.loot != 0f) KcsgFail(bad, name, $"loot {st.loot:F0}, expected 0 (no loot scatter)");
            if (g.defenders <= 0) KcsgFail(bad, name, "the map has no humanlike defenders");
            if (expectSingle != KcsgCompat.SingleLayout(ts.Faction)) KcsgFail(bad, name, $"the fixture's layout kind is not what the case asked for (single {expectSingle})");
            if (expectSingle && kind != PawnGroupKindDefOf.Settlement) KcsgFail(bad, name, $"a single layout's group kind is {kind?.defName}, expected Settlement");
            if (!Near01(st.pointsFactor, factorBefore) && expectSingle) KcsgFail(bad, name, $"the factor read at resolve time was {st.pointsFactor:F2}, the stale one the previous layout left is {factorBefore:F2}");
            if (probe.hits == 0) KcsgFail(bad, name, "the pawn group symbol was never resolved for the town's faction");
            else
            {
                if (Math.Abs(probe.points - st.points * st.pointsFactor) > 1f) KcsgFail(bad, name, $"KCSG's pawn group got {probe.points:F1} points, expected {st.points:F1} x {st.pointsFactor:F2} = {st.points * st.pointsFactor:F1}");
                if (probe.kind != kind) KcsgFail(bad, name, $"KCSG's pawn group kind was {probe.kind?.defName}, expected {kind?.defName}");
            }
            if (probe.scopedPawns == 0) KcsgFail(bad, name, $"none of the {probe.pawns} pawns generated for the map was made in the town's scope (MapTown)");
            Log.Message($"{Tag}kcsg {name}: {ts.LabelCap} ({ts.Faction.def.defName}) layout {g.layout} {(expectSingle ? "single" : "settlement")} points {st.points:F0} factor {st.pointsFactor:F2} probe {probe.points:F0} {probe.kind?.defName} defenders {g.defenders} rect {st.rect.Width}x{st.rect.Height}");
        }

        /// <summary>k2: a town of a settlement-layout faction (VBGE, Medieval 2).</summary>
        private static string K2(List<string> bad, LivingWorldComponent c)
        {
            if (!Layouts) return "neither VBGE nor Medieval 2 is active";
            CompSettlementLife town = LayoutFixture(c, single: false);
            if (town == null)
            {
                KcsgFail(bad, "k2", "no settlement-layout town in this world (VBGE or Medieval 2 is active)");
                return null;
            }
            var state = new TownState(town);
            try
            {
                state.Set(200f, 1f);
                state.Healthy();
                float factor = KcsgCompat.PointsFactor();
                Generated g;
                using (var probe = new KcsgProbe(town.Settlement.Faction, town))
                {
                    g = GenerateAndRemove(town.Settlement);
                    KcsgTown(bad, "k2", town, g, probe, factor, expectSingle: false);
                }
            }
            finally
            {
                state.Restore();
            }
            return null;
        }

        /// <summary>k2s: right after k2, a town of a faction with single layouts (Classical republics): the factor is the stale one k2's layout left.</summary>
        private static string K2s(List<string> bad, LivingWorldComponent c)
        {
            if (!ModsConfig.IsActive(ClassicalPackageId)) return "VFE Classical is not active";
            CompSettlementLife town = LayoutFixture(c, single: true);
            if (town == null)
            {
                KcsgFail(bad, "k2s", "no single-layout town in this world (VFE Classical is active)");
                return null;
            }
            var state = new TownState(town);
            try
            {
                state.Set(200f, 1f);
                state.Healthy();
                float stale = KcsgCompat.PointsFactor();
                Log.Message($"{Tag}kcsg k2s: the stale factor before the map is {stale:F2}");
                Generated g;
                using (var probe = new KcsgProbe(town.Settlement.Faction, town))
                {
                    g = GenerateAndRemove(town.Settlement);
                    KcsgTown(bad, "k2s", town, g, probe, stale, expectSingle: true);
                }
            }
            finally
            {
                state.Restore();
            }
            return null;
        }

        /// <summary>k3: the same town, depleted and healthy: fewer points, and fewer defenders when the same layout was chosen.</summary>
        private static string K3(List<string> bad, LivingWorldComponent c)
        {
            CompSettlementLife town = AnyKcsgFixture(c);
            if (town == null) return "no town of a KCSG faction in this world";
            var state = new TownState(town);
            try
            {
                state.Set(200f, 1f);
                state.Healthy();
                Generated healthy = GenerateAndRemove(town.Settlement);
                state.Set(30f, 0.2f);
                Generated depleted = GenerateAndRemove(town.Settlement);
                if (!Applied(bad, "k3 healthy", healthy) | !Applied(bad, "k3 depleted", depleted)) return null;
                if (depleted.stats.points >= healthy.stats.points) KcsgFail(bad, "k3", $"the depleted town's {depleted.stats.points:F0} points are not fewer than the healthy town's {healthy.stats.points:F0}");
                if (healthy.layout != depleted.layout)
                {
                    Log.Message($"{Tag}kcsg k3: SKIP the defenders comparison (layouts {healthy.layout} and {depleted.layout})");
                    kcsgSkips++;
                }
                else if (depleted.defenders >= healthy.defenders) KcsgFail(bad, "k3", $"the depleted town has {depleted.defenders} humanlike defenders, the healthy one {healthy.defenders} (layout {healthy.layout})");
                Log.Message($"{Tag}kcsg k3: healthy {healthy.stats.points:F0} points {healthy.defenders} defenders, depleted {depleted.stats.points:F0} points {depleted.defenders} defenders (layouts {healthy.layout}, {depleted.layout})");
            }
            finally
            {
                state.Restore();
            }
            return null;
        }

        /// <summary>k4: the record is the garrison and the defenders on the map; half of them killed and the map removed lowers the garrison and is chronicled.</summary>
        private static string K4(List<string> bad, LivingWorldComponent c)
        {
            CompSettlementLife town = AnyKcsgFixture(c);
            if (town == null) return "no town of a KCSG faction in this world";
            return Raid(bad, "k4", c, town, kill: 0, expectRecordOnly: false);
        }

        /// <summary>
        /// A map of the town held open, a heavy share of its defenders (or <paramref name="kill"/> of them when it is above 0) down, then removed for real: the record held what the map was made with, the
        /// garrison falls by the share lost, and a heavy loss is chronicled once. <paramref name="expectRecordOnly"/> asks for the aftermath's record alone (a replaced step).
        /// </summary>
        private static string Raid(List<string> bad, string name, LivingWorldComponent c, CompSettlementLife town, int kill, bool expectRecordOnly, IDisposable replace = null)
        {
            Settlement ts = town.Settlement;
            Faction faction = ts.Faction;
            var state = new TownState(town);
            float mapGarrison = town.mapGarrison;
            int mapDefenders = town.mapDefenders, mapFactionId = town.mapFactionId, lastId = LastId(c);
            using (var hostile = new Hostile(faction))
            {
                RaidMap r = null;
                try
                {
                    if (!hostile.Ok)
                    {
                        KcsgFail(bad, name, "the town's faction could not be made hostile to the colony");
                        return null;
                    }
                    TownMaps.Last = null; // not the previous case's stats
                    TownMaps.LastSkip = null;
                    r = OpenRaid(bad, "kcsg " + name, town, state);
                    replace?.Dispose();
                    replace = null;
                    if (r == null) return null;
                    TownMapStats st = TownMaps.Last;
                    if (st == null) KcsgFail(bad, name, "the map has no stats");
                    else if (st.recordOnly != expectRecordOnly) KcsgFail(bad, name, $"record-only is {st.recordOnly}, expected {expectRecordOnly} (skip {TownMaps.LastSkip ?? "none"})");
                    else if (expectRecordOnly)
                    {
                        RecordOnlyChecks(bad, name, "replaced", st, TownMaps.LastSkip);
                        if (town.mapDefenders != ReplaceStep.Count) KcsgFail(bad, name, $"the record counts {town.mapDefenders} defenders, the replaced step made {ReplaceStep.Count}");
                    }
                    int standing = TownMaps.CountDefenders(r.map, faction, standingOnly: false);
                    if (town.mapDefenders != standing) KcsgFail(bad, name, $"the record counts {town.mapDefenders} defenders, the map has {standing}");
                    int count = kill > 0 ? kill : (int)Math.Ceiling(r.defenders * (Tuning.T.v8LostThreshold + 0.05f)); // a heavy loss, with a margin over the threshold (the world's own pawns among the defenders cannot be killed)
                    if (r.victims.Count < count || count < 1)
                    {
                        KcsgFail(bad, name, $"only {r.victims.Count} of the {r.defenders} defenders can be killed, {count} are needed (fixture)");
                        return null;
                    }
                    int killed = TakeDown(r, count, kill: true);
                    float lost = killed / (float)r.defenders;
                    if (killed < count || SettlementDefeatUtility.IsDefeated(r.map, r.faction) || lost < Tuning.T.v8LostThreshold)
                    {
                        KcsgFail(bad, name, $"{killed} of {count} killed, defeated {SettlementDefeatUtility.IsDefeated(r.map, r.faction)}{NoThreatWhy(r)}, lost {lost:F2} (fixture)");
                        return null;
                    }
                    float garrison = town.garrison;
                    TownMaps.LastAftermath = (-1, "not run", 0f, 0f);
                    CloseRaid(r);
                    (int id, string skip, float got, float loss) = TownMaps.LastAftermath;
                    if (id != ts.ID || skip != null) KcsgFail(bad, name, $"the removal skipped the town ({(id != ts.ID ? "another or no town" : skip)})");
                    if (!Near(got, lost)) KcsgFail(bad, name, $"lost {got:F3}, expected {lost:F3} ({killed} of {r.defenders})");
                    float want = AfterRaid(garrison, r.record, lost);
                    if (!Near01(town.garrison, want) || !(town.garrison < garrison)) KcsgFail(bad, name, $"garrison {town.garrison:F2}, expected {want:F2} below {garrison:F2} (generated with {r.record:F2}, lost {lost:F3}, loss {loss:F2})");
                    int entries = RaidEntries(c, lastId);
                    if (entries != 1) KcsgFail(bad, name, $"{entries} LW_ColonyRaidedTown entries, expected 1");
                    Log.Message($"{Tag}kcsg {name}: {killed} of {r.defenders} killed, lost {got:F2}, garrison {garrison:F1} -> {town.garrison:F1}, entries {entries}");
                }
                finally
                {
                    replace?.Dispose();
                    if (r != null) CloseRaid(r);
                    state.Restore();
                    town.mapGarrison = mapGarrison;
                    town.mapDefenders = mapDefenders;
                    town.mapFactionId = mapFactionId;
                    c.chronicle.RollbackAfter(lastId);
                }
            }
            return null;
        }

        /// <summary>k5: one freed friend inside: the points drop by the share and KCSG is given the reduced points; one letter.</summary>
        private static string K5(List<string> bad, LivingWorldComponent c)
        {
            CompSettlementLife town = AnyKcsgFixture(c);
            if (town == null) return "no town of a KCSG faction in this world";
            Settlement ts = town.Settlement;
            var state = new TownState(town);
            Figure f = null;
            RaidMap r = null;
            KcsgProbe probe = null;
            int lastId = LastId(c);
            using (var hostile = new Hostile(ts.Faction)) // the friends of a town the colony does not fight give no cut
            try
            {
                if (!hostile.Ok)
                {
                    KcsgFail(bad, "k5", "the town's faction could not be made hostile to the colony");
                    return null;
                }
                f = TempFigure(FigureRole.Freed, ts);
                int letters = FriendsLetters(ts);
                probe = new KcsgProbe(ts.Faction, town);
                r = OpenRaid(bad, "kcsg k5", town, state, expectedCut: 0.12f);
                if (r == null) return null;
                TownMapStats st = TownMaps.Last;
                if (st == null)
                {
                    KcsgFail(bad, "k5", "the map has no stats");
                    return null;
                }
                PawnGroupKindDef kind = KcsgCompat.GroupKind();
                float reduced = TownMaps.PlannedPoints(town, kind, 0.12f) ?? -1f;
                if (!(st.friendCut > 0f) || st.friendIds.Count != 1 || st.friendIds[0] != f.id) KcsgFail(bad, "k5", $"cut {st.friendCut:F3} for {st.friendIds.Count} friends (skip {st.friendSkip ?? "none"}, generator {st.generator})");
                if (!Near(st.points, reduced)) KcsgFail(bad, "k5", $"points {st.points:F1}, expected the planned points less the friends' share {reduced:F1}");
                if (!(st.pointsWithoutFriends > st.points)) KcsgFail(bad, "k5", $"the points without friends {st.pointsWithoutFriends:F1} are not above the cut points {st.points:F1}");
                if (probe.hits == 0) KcsgFail(bad, "k5", "the pawn group symbol was never resolved for the town's faction");
                else if (Math.Abs(probe.points - st.points * st.pointsFactor) > 1f) KcsgFail(bad, "k5", $"KCSG's pawn group got {probe.points:F1} points, expected ({st.pointsWithoutFriends:F1} less the cut = {st.points:F1}) x {st.pointsFactor:F2}");
                if (FriendsLetters(ts) != letters + 1) KcsgFail(bad, "k5", $"{FriendsLetters(ts) - letters} new friends' letters, expected 1");
                Log.Message($"{Tag}kcsg k5: cut {st.friendCut:F2}, points {st.pointsWithoutFriends:F0} -> {st.points:F0}, probe {probe.points:F0}");
            }
            finally
            {
                probe?.Dispose();
                if (r != null) CloseRaid(r);
                RemoveFriendsLetters(ts);
                DropFigure(f, null);
                state.Restore();
                TownMaps.ClearFriendsPending();
                c.chronicle.RollbackAfter(lastId);
            }
            return null;
        }

        /// <summary>k6: a famine town's stockpiles are thinned, inside its rect; the case sets no loot value that would make the loot hook's absence block it.</summary>
        private static string K6(List<string> bad, LivingWorldComponent c)
        {
            CompSettlementLife town = AnyKcsgFixture(c);
            if (town == null) return "no town of a KCSG faction in this world";
            var state = new TownState(town);
            try
            {
                state.Set(200f, 1f);
                state.Sacked(daysAgo: 1f, severity: 1f, famine: 10, foodShare: 0.1f);
                CommodityDef food = LWDefOf.LW_Food;
                float scale = TownMaps.StockScale(town, food, famine: true);
                Generated g = GenerateAndRemove(town.Settlement);
                if (!Applied(bad, "k6", g)) return null;
                TownMapStats st = g.stats;
                if (st.thinSkip != null) KcsgFail(bad, "k6", $"the stockpiles were not looked at ({st.thinSkip}; loot {st.loot:F0})");
                if (st.loot != 0f) KcsgFail(bad, "k6", $"loot {st.loot:F0}, expected 0");
                if (st.thinSkip != null) return null;
                return K6Judge(bad, st, food, scale);
            }
            finally
            {
                state.Restore();
            }
        }

        /// <summary>
        /// k6's verdict on a finished map's stats: null when food in the stockpiles thinned as the scale asks, else the reason there was nothing to judge.
        /// Only food is at famine level, so only food has to thin: the overall stockpile value may stay put when the layout's stockpiles hold nothing else of the sort, or no food.
        /// Only what lies in the layout's own rect is looked at: every thing the thinning counted is inside it by construction (itemsBefore counts rect things only).
        /// </summary>
        internal static string K6Judge(List<string> bad, TownMapStats st, CommodityDef food, float scale)
        {
            if (!Thinned(bad, "kcsg k6 thinning of food", st, food, scale)) return "no food in the stockpiles of this layout";
            var e = st.byCommodity[food];
            // A decrease is certain only when rounding cannot keep every unit (a stack of one stays with the chance the share says): up to the upper bound, "unchanged" is a valid outcome.
            if (st.afterBounds[food].high < e.valueBefore - 0.01f && !(e.valueAfter < e.valueBefore)) KcsgFail(bad, "k6", $"the food in the stockpiles went from {e.valueBefore:F0} to {e.valueAfter:F0}, expected less (the rounding keeps at most {st.afterBounds[food].high:F0})");
            return null;
        }

        /// <summary>k7: a step another mod replaced (six pawns, original skipped): the record only, and the aftermath works from it.</summary>
        private static string K7(List<string> bad, LivingWorldComponent c)
        {
            CompSettlementLife town = Fresh(c, f => !KcsgCompat.Generates(f));
            if (town == null) return "kcsg: no vanilla-generated town";
            // The patch is on every vanilla town map of the session until undone: it goes in any case, also when the case throws before the map is open.
            using (IDisposable replace = ReplaceStep.Install())
                return Raid(bad, "k7", c, town, kill: 4, expectRecordOnly: true, replace);
        }

        /// <summary>The checks of a map whose step was replaced or whose resolver we do not steer: the record alone, no points, nothing thinned.</summary>
        private static void RecordOnlyChecks(List<string> bad, string name, string wantSkip, TownMapStats st, string skip)
        {
            if (skip != wantSkip) KcsgFail(bad, name, $"the skip reason was {skip ?? "none"}, expected {wantSkip}");
            if (st == null) KcsgFail(bad, name, "the map has no stats");
            else
            {
                if (!st.recordOnly) KcsgFail(bad, name, "the stats are not record-only");
                if (st.points != 0f) KcsgFail(bad, name, $"points {st.points:F0} were set, expected 0");
                if (st.itemsBefore != 0 || st.itemsRemoved != 0 || st.stockpileValueBefore != 0f) KcsgFail(bad, name, $"stockpiles were thinned ({st.itemsRemoved}/{st.itemsBefore})");
            }
        }

        /// <summary>k8: the faction's KCSG extension names another resolver than the settlement one: its map gets the record only, KCSG's pawn group never asked.</summary>
        private static string K8(List<string> bad, LivingWorldComponent c)
        {
            CompSettlementLife town = AnyKcsgFixture(c);
            if (town == null) return "no town of a KCSG faction in this world";
            DefModExtension ext = KcsgCompat.ExtensionOf(town.Settlement.Faction);
            System.Reflection.FieldInfo field = AccessTools.Field(ext.GetType(), "symbolResolver");
            if (field == null)
            {
                KcsgFail(bad, "k8", "KCSG.CustomGenOption.symbolResolver was not found");
                return null;
            }
            object original = field.GetValue(ext);
            var state = new TownState(town);
            try
            {
                state.Set(200f, 1f);
                state.Healthy();
                field.SetValue(ext, "kcsg_randomfilth");
                Generated g;
                using (var probe = new KcsgProbe(town.Settlement.Faction, town))
                {
                    g = GenerateAndRemove(town.Settlement);
                    if (probe.hits != 0) KcsgFail(bad, "k8", $"KCSG's pawn group symbol was resolved {probe.hits} times for a faction whose resolver is another");
                }
                LogMs("kcsg k8", g);
                if (g.map == null) KcsgFail(bad, "k8", "no map was generated");
                if (g.errors > 0) KcsgFail(bad, "k8", $"{g.errors} errors logged while generating");
                RecordOnlyChecks(bad, "k8", "kcsg resolver", g.stats, g.skip);
            }
            finally
            {
                field.SetValue(ext, original);
                state.Restore();
            }
            return null;
        }

        /// <summary>k9: a Settlers civil town: its step is Settlers', so the record only; the record holds the garrison and the defenders on the map.</summary>
        private static string K9(List<string> bad, LivingWorldComponent c)
        {
            if (!ModsConfig.IsActive(SettlersPackageId)) return "VFE Settlers is not active";
            CompSettlementLife town = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                Settlement ts = s.Settlement;
                if (!s.Active || ts.Faction == null || !ReplacedTown(ts.Faction) || ts.Faction.def.defName != "SettlerCivil" || SettlementOps.Protected(ts) || c.ExistingStateFor(ts.Faction) == null
                    || c.roots.Exists(r => r.settlementId == ts.ID) || c.figures.Exists(f => (f.role == FigureRole.Freed || f.role == FigureRole.Kin) && f.homeId == ts.ID)) continue;
                town = s;
                break;
            }
            if (town == null)
            {
                KcsgFail(bad, "k9", "no SettlerCivil town in this world (VFE Settlers is active)");
                return null;
            }
            var state = new TownState(town);
            float mapGarrison = town.mapGarrison;
            int mapDefenders = town.mapDefenders, mapFactionId = town.mapFactionId;
            OpenMap o = null;
            try
            {
                state.Set(200f, 1f);
                state.Healthy();
                int errors = AutoTest.ErrorCount;
                o = OpenMapOf(town.Settlement);
                if (o.map == null)
                {
                    KcsgFail(bad, "k9", "no map was generated");
                    return null;
                }
                if (AutoTest.ErrorCount != errors) KcsgFail(bad, "k9", $"{AutoTest.ErrorCount - errors} errors logged while generating");
                RecordOnlyChecks(bad, "k9", "replaced", TownMaps.Last, TownMaps.LastSkip);
                int standing = TownMaps.CountDefenders(o.map, town.Settlement.Faction, standingOnly: false);
                if (!(town.mapGarrison > 0f) || town.mapDefenders != standing || town.mapFactionId != town.Settlement.Faction.loadID)
                    KcsgFail(bad, "k9", $"the record is {town.mapGarrison:F1}/{town.mapDefenders}/{town.mapFactionId}, the map has {standing} defenders of faction {town.Settlement.Faction.loadID}");
                Log.Message($"{Tag}kcsg k9: {town.Settlement.LabelCap} ({town.Settlement.Faction.def.defName}) record {town.mapGarrison:F1} garrison, {town.mapDefenders} defenders");
            }
            finally
            {
                CloseOpen(o);
                state.Restore();
                town.mapGarrison = mapGarrison;
                town.mapDefenders = mapDefenders;
                town.mapFactionId = mapFactionId;
            }
            return null;
        }

        /// <summary>k11 (everywhere): a building that cannot be destroyed (a steam geyser, which a KCSG layout can carry in a town's grounds), and a powered one in a town whose grid is already built, are never ones the scars hit.</summary>
        private static string K11(List<string> bad, LivingWorldComponent c)
        {
            ThingDef geyser = ThingDefOf.SteamGeyser;
            if (geyser == null || geyser.destroyable) return "no steam geyser def, or it is destroyable";
            Map map = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
            if (map == null) return "no map";
            // Never spawned, so there is nothing to take out of the world (destroying a geyser would itself log the error this case is about).
            var b = (Building)ThingMaker.MakeThing(geyser);
            if (TownMaps.Breakable(b, map)) KcsgFail(bad, "k11", "a steam geyser, which cannot be destroyed, counts as a building the scars may damage");
            var plain = (Building)ThingMaker.MakeThing(ThingDefOf.Heater);
            if (!TownMaps.Breakable(plain, map)) KcsgFail(bad, "k11", "a heater, an ordinary building, is not damageable (the control)");
            // A KCSG town's power grid is built before the scars land: its powered buildings stand (a vanilla town has none yet at that point).
            if (plain.GetComp<CompPower>() == null || TownMaps.Breakable(plain, map, keepPower: true)) KcsgFail(bad, "k11", "a powered building is damageable in a town whose grid is already built");
            return null;
        }

        /// <summary>k10: the fixture search: strict finds only what the preference accepts, the loose one falls back to a town, and neither returns a town whose step another mod replaced.</summary>
        private static string K10(List<string> bad, LivingWorldComponent c)
        {
            CompSettlementLife none = FindMapFixture(c, empire: false, prefer: f => false, strict: true);
            if (none != null) KcsgFail(bad, "k10", $"a strict search that nothing satisfies returned {none.Settlement.LabelCap}");
            CompSettlementLife loose = FindMapFixture(c, empire: false, prefer: f => false);
            if (loose == null) KcsgFail(bad, "k10", "the non-strict search that nothing satisfies found no town at all");
            foreach (CompSettlementLife t in new[] { none, loose, FindMapFixture(c, empire: false), FindMapFixture(c, empire: false, prefer: f => true, strict: true) })
                if (t != null && ReplacedTown(t.Settlement.Faction)) KcsgFail(bad, "k10", $"a search returned the replaced town {t.Settlement.LabelCap} ({t.Settlement.Faction.def.defName})");
            return null;
        }
    }
}
