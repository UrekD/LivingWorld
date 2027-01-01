using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Compat wave D, part E1 (specs/compat-wave-d.md): the adapter cases (a2, w0) that run everywhere, the Combat Extended group (c1-c9) and the World Tech Level group
    /// (w1-w8, in CompatChecks.WaveD.Wtl.cs). A group is required when its package is active; a CE case logs the upstream errors it let pass, per reason.
    /// </summary>
    public static partial class CompatChecks
    {
        static partial void WaveDGroupsE1(Action<string, bool, string> group)
        {
            group("ce", CeCompat.Expected, "Combat Extended not active");
            group("wtl", WtlCompat.Expected, "World Tech Level not active");
        }

        static partial void WaveDCasesE1(List<(string group, string name, Func<string> body)> cases)
        {
            cases.AddRange(new (string, string, Func<string>)[]
            {
                ("everywhere", "a2", A2), ("everywhere", "w0", W0),
                ("ce", "c1", () => CeCase("c1", C1)), ("ce", "c2", () => CeCase("c2", C2)), ("ce", "c3", () => CeCase("c3", C3)), ("ce", "c4", () => CeCase("c4", C4)),
                ("ce", "c5", () => CeCase("c5", C5)), ("ce", "c6", () => CeCase("c6", C6)), ("ce", "c7", () => CeCase("c7", C7)), ("ce", "c8", () => CeCase("c8", C8)),
                ("ce", "c9", () => CeCase("c9", C9)),
                ("wtl", "w1", () => InWtlWorld(W1)), ("wtl", "w2", () => InWtlWorld(W2)), ("wtl", "w3", () => InWtlWorld(W3)), ("wtl", "w4", () => InWtlWorld(W4)),
                ("wtl", "w5", () => InWtlWorld(W5)), ("wtl", "w6", () => InWtlWorld(W6)), ("wtl", "w7", () => InWtlWorld(W7)), ("wtl", "w8", W8), ("wtl", "w-goods", () => InWtlWorld(WGoods)),
            });
        }

        /// <summary>The skips this part allows (the spec's Tests tables): c5-c8 without a fixture faction, c9 without a defender, w7 without Biotech, w8 outside a capped run.</summary>
        static partial void WaveDSkipE1(string name, string skip, ref bool allowed)
        {
            switch (name)
            {
                case "c5": case "c6": case "c7": case "c8": allowed |= skip == "no hostile faction with a town in reach and no CE strength records"; break;
                case "c9": allowed |= skip == "no CE-patched defender with a magazine gun"; break;
                case "w7": allowed |= skip == "Biotech is not active"; break;
                case "w8": allowed |= skip == "the world is not capped (LIVINGWORLD_WTL_LEVEL unset)"; break;
            }
        }

        // ---- a2: the adapters ----

        private static string A2()
        {
            MethodBase raidPoints = AccessTools.Method(typeof(IncidentWorker_RaidEnemy), "ResolveRaidPoints");
            if (CeCompat.Expected)
            {
                WChk("a2", CeCompat.AmmoReady && CeCompat.StrengthReady, $"Combat Extended is active but its adapter is not ready (missing: {CeCompat.Missing ?? "nothing named"})");
                WChk("a2", PatchedByUs(raidPoints), "Combat Extended is active but nothing of ours is on ResolveRaidPoints");
            }
            else
            {
                WChk("a2", !CeCompat.AmmoReady && !CeCompat.StrengthReady && CeCompat.Missing == null, "Combat Extended is not active but its adapter reads as ready");
                WChk("a2", !PatchedByUs(raidPoints), "Combat Extended is not active but ResolveRaidPoints carries a patch of ours");
            }
            if (WtlCompat.Expected) WChk("a2", WtlCompat.Active, $"World Tech Level is active but its adapter is not ready (missing: {WtlCompat.Missing ?? "nothing named"})");
            else WChk("a2", !WtlCompat.Active && WtlCompat.Missing == null, "World Tech Level is not active but its adapter reads as active");
            return null;
        }

        // ---- the Combat Extended group ----

        /// <summary>A CE case: the upstream errors it let pass are logged per reason (they are counted, never failures; the case's own errors fail it).</summary>
        private static string CeCase(string name, Func<string> body)
        {
            var before = new Dictionary<string, int>(AutoTest.UpstreamBy);
            try
            {
                return body();
            }
            finally
            {
                string delta = string.Join(", ", AutoTest.UpstreamBy.Where(kv => kv.Value > (before.TryGetValue(kv.Key, out int n) ? n : 0)).Select(kv => $"{kv.Key} +{kv.Value - (before.TryGetValue(kv.Key, out int m) ? m : 0)}"));
                Log.Message($"{WTag}{name}: upstream errors let pass: {(delta.Length == 0 ? "none" : delta)}");
            }
        }

        private static readonly Type CeLoadoutType = AccessTools.TypeByName("CombatExtended.LoadoutPropertiesExtension");

        /// <summary>The minimum of the kind's primary magazine count under CE's loadout extension (-1 when it has none).</summary>
        private static float CeMagazineMin(PawnKindDef kind)
        {
            DefModExtension ext = CeLoadoutType == null ? null : kind.modExtensions?.FirstOrDefault(e => CeLoadoutType.IsInstanceOfType(e));
            return ext == null ? -1f : ((FloatRange)AccessTools.Field(CeLoadoutType, "primaryMagazineCount").GetValue(ext)).min;
        }

        private static IEnumerable<Faction> HostileHumanlike() =>
            Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer && !f.defeated && f.def.humanlikeFaction && f.def.pawnGroupMakers != null && f.HostileTo(Faction.OfPlayer)).OrderBy(f => f.loadID);

        private static Pawn CeNewPawn(PawnKindDef kind, Faction f) =>
            PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));

        private static int PackAmmo(Pawn p, ThingDef ammo) => p.inventory.innerContainer.Where(t => t.def == ammo).Sum(t => t.stackCount);

        /// <summary>
        /// Pawns of a hostile kind that carries CE's loadout (a magazine count of at least one), each with an ammo-using ranged primary below Spacer, their packs emptied. A pawn made
        /// and found without such a gun is discarded. Fewer than <paramref name="count"/> is a problem (the fixture is missing).
        /// </summary>
        private static List<Pawn> CeGunPawns(string c, int count)
        {
            var found = new List<Pawn>();
            var kinds = new List<(PawnKindDef kind, Faction f)>();
            foreach (Faction f in HostileHumanlike())
                foreach (PawnKindDef k in f.def.pawnGroupMakers.Where(m => m.options != null).SelectMany(m => m.options).Select(o => o.kind).Where(k => k != null && k.RaceProps.Humanlike).Distinct())
                    if (CeMagazineMin(k) >= 1f && !kinds.Any(x => x.kind == k)) kinds.Add((k, f));
            if (kinds.Count == 0)
            {
                WChk(c, false, "fixture: no kind of a hostile faction carries CE's loadout with a magazine count of at least one");
                return found;
            }
            for (int i = 0; i < 80 && found.Count < count; i++)
            {
                (PawnKindDef kind, Faction f) = kinds[i % kinds.Count];
                Pawn p = CeNewPawn(kind, f);
                ThingWithComps gun = p.equipment?.Primary;
                (bool usesAmmo, bool hasMagazine, _, ThingDef ammo) = CeCompat.AmmoState(gun);
                if (gun == null || !gun.def.IsRangedWeapon || !usesAmmo || !hasMagazine || ammo == null || gun.def.techLevel >= TechLevel.Spacer)
                {
                    Discard(p);
                    continue;
                }
                p.inventory.innerContainer.ClearAndDestroyContents();
                found.Add(p);
            }
            if (found.Count < count) WChk(c, false, $"fixture: {found.Count} pawns with an ammo-using ranged primary below Spacer of {kinds.Count} kinds, wanted {count}");
            return found;
        }

        /// <summary>c1: upgraded guns are loaded and carry what CE's loadout gives them: a spare magazine as far as the pack holds one.</summary>
        private static string C1()
        {
            List<Pawn> pawns = CeGunPawns("c1", 10);
            try
            {
                // One more whose pack is full of steel: a loaded gun and no spare, no error.
                List<Pawn> full = CeGunPawns("c1", 1);
                if (full.Count == 1)
                {
                    (_, _, int cur, ThingDef oldAmmo) = CeCompat.AmmoState(full[0].equipment.Primary);
                    for (int i = 0; i < 400; i++)
                    {
                        Thing probe = ThingMaker.MakeThing(oldAmmo);
                        probe.stackCount = Mathf.Max(1, cur);
                        bool fits = CeCompat.Fits(full[0], probe);
                        probe.Destroy();
                        if (!fits) break;
                        Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
                        steel.stackCount = 25;
                        full[0].inventory.innerContainer.TryAdd(steel);
                    }
                    pawns.Add(full[0]);
                }
                int upgraded = 0;
                Rand.PushState(0x43453031);
                try
                {
                    foreach (Pawn p in pawns)
                    {
                        string was = p.equipment.Primary.def.defName;
                        if (!RaidGear.Upgrade(p, TechLevel.Spacer)) continue;
                        upgraded++;
                        (bool usesAmmo, bool hasMagazine, int cur, ThingDef ammo) = CeCompat.AmmoState(p.equipment.Primary);
                        if (!usesAmmo || !hasMagazine) continue;
                        WChk("c1", cur > 0, $"{p.kindDef.defName}'s {was} became an empty {p.equipment.Primary.def.defName}");
                        int spare = PackAmmo(p, ammo);
                        if (spare == 0)
                        {
                            // No spare: only because a whole magazine of it no longer fits the pack (CE gives no part of one).
                            Thing mag = ThingMaker.MakeThing(ammo);
                            mag.stackCount = Mathf.Max(1, cur);
                            bool whole = CeCompat.Fits(p, mag, out int room) && room >= mag.stackCount;
                            WChk("c1", !whole, $"{p.equipment.Primary.def.defName} came with no spare magazine ({ammo.defName}) though the pack holds {room} rounds, a magazine is {mag.stackCount}");
                            mag.Destroy();
                        }
                        else WChk("c1", spare >= cur, $"{p.equipment.Primary.def.defName} came with {spare} rounds of {ammo.defName}, less than a magazine ({cur})");
                    }
                }
                finally
                {
                    Rand.PopState();
                }
                WChk("c1", upgraded >= 1, $"none of {pawns.Count} raiders was upgraded");
                Log.Message($"{WTag}c1: {upgraded} of {pawns.Count} raiders upgraded");
            }
            finally
            {
                Discard(pawns.ToArray());
            }
            return null;
        }

        /// <summary>The same upgrade twice on a pawn from the same random state: with the seam on, then off (the control). False when the control did not upgrade (no discriminating fixture).</summary>
        private static bool CeSeamedUpgrade(Pawn p, int seed, Action<bool> seam, out bool armedResult, out ThingWithComps afterArmed, out int statsArmed)
        {
            ThingWithComps before = p.equipment.Primary;
            int stats = RaidGear.StatUpgrades;
            Rand.PushState(seed);
            try
            {
                seam(true);
                armedResult = RaidGear.Upgrade(p, TechLevel.Spacer);
            }
            finally
            {
                seam(false);
                Rand.PopState();
            }
            afterArmed = p.equipment.Primary;
            statsArmed = RaidGear.StatUpgrades - stats;
            if (armedResult || afterArmed != before) return true; // the seam let it through: the case's assert reports it
            Rand.PushState(seed);
            try
            {
                return RaidGear.Upgrade(p, TechLevel.Spacer);
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>c2/c3: with the seam on the upgrade is refused and the old gun stays; the same upgrade without it (the control) goes through.</summary>
        private static string CeRefusedUpgrade(string c, Action<bool> seam, bool statsMustHold)
        {
            List<Pawn> pawns = CeGunPawns(c, 6);
            try
            {
                for (int i = 0; i < pawns.Count; i++)
                {
                    Pawn p = pawns[i];
                    ThingWithComps old = p.equipment.Primary;
                    int oldId = old.thingIDNumber;
                    bool control = CeSeamedUpgrade(p, 0x43453230 + i, seam, out bool armed, out ThingWithComps after, out int stats);
                    if (armed || after?.thingIDNumber != oldId)
                    {
                        WChk(c, false, $"with the seam on the upgrade of {p.kindDef.defName} gave {(armed ? "true" : "false")} and its primary is now {after?.def.defName} (was {old.def.defName})");
                        return null;
                    }
                    if (statsMustHold) WChk(c, stats == 0, $"with the seam on the upgrade counted {stats} upgrades");
                    if (control)
                    {
                        Log.Message($"{WTag}{c}: refused with the seam on, upgraded without it ({p.kindDef.defName}: {old.def.defName} to {p.equipment.Primary.def.defName})");
                        return null;
                    }
                }
                WChk(c, false, $"fixture: no pawn of {pawns.Count} could be upgraded without the seam either");
            }
            finally
            {
                Discard(pawns.ToArray());
            }
            return null;
        }

        private static string C2() => CeRefusedUpgrade("c2", on => CeCompat.TestForceNotReady = on, statsMustHold: false);

        private static string C3() => CeRefusedUpgrade("c3", on => CeCompat.TestFailLoad = on, statsMustHold: true);

        /// <summary>c4: no single-use launcher of CE's is a candidate for raiders' upgrades.</summary>
        private static string C4()
        {
            WChk("c4", CeCompat.OneUseVerb(AccessTools.TypeByName("CombatExtended.Verb_ShootCEOneUse")), "OneUseVerb is false for CE's one-use verb");
            WChk("c4", !CeCompat.OneUseVerb(typeof(Verb_Shoot)) && !CeCompat.OneUseVerb(null), "OneUseVerb is true for Verb_Shoot or null");
            ThingDef oneUse = DefDatabase<ThingDef>.AllDefsListForReading.FirstOrDefault(d => d.IsWeapon && d.Verbs != null && d.Verbs.Any(v => CeCompat.OneUseVerb(v.verbClass)));
            WChk("c4", oneUse != null, "fixture: no weapon def has CE's one-use verb");
            MethodInfo candidates = AccessTools.Method(typeof(RaidGear), "Candidates");
            foreach (TechLevel t in new[] { TechLevel.Industrial, TechLevel.Spacer })
                foreach (ThingDef d in (List<ThingDef>)candidates.Invoke(null, new object[] { t, true }))
                    WChk("c4", !d.Verbs.Any(v => CeCompat.OneUseVerb(v.verbClass)), $"{d.defName} ({t}) has CE's one-use verb and is a candidate");
            return null;
        }

        // ---- c5-c8: CE's strength ----

        private const string NoStrengthFixture = "no hostile faction with a town in reach and no CE strength records";
        private static readonly List<float> ceProbe = new List<float>();

        private static void CeProbePostfix(IncidentParms parms) => ceProbe.Add(parms.points);

        private static IncidentParms CeRaidParms(Map map, Faction f, float points)
        {
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            parms.faction = f;
            parms.points = points;
            parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            parms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            parms.pawnGroupMakerSeed = null;
            return parms;
        }

        /// <summary>A hostile faction with a town that can send a band, no CE strength records yet, that the LW worker would pick for a raid.</summary>
        private static Faction CeStrengthFaction(Map map)
        {
            if (map == null || !(IncidentDefOf.RaidEnemy.Worker is IncidentWorker_RaidEnemy_LW worker)) return null;
            foreach (Faction f in HostileHumanlike())
            {
                if (!Bridge.PartiesAllowed(f) || Bridge.PickSource(f, map.Tile, needStrength: true) == null || !Mathf.Approximately(CeCompat.StrengthMultiplier(f), 1f)) continue;
                if (LivingWorldComponent.Instance?.TributeTruce(f) == true || !worker.FactionCanBeGroupSource(f, CeRaidParms(map, null, 1000f))) continue;
                return f;
            }
            return null;
        }

        private static void CeCheckRecord(string c, Faction f, float want)
        {
            float got = CeCompat.StrengthMultiplier(f);
            WChk(c, Mathf.Abs(got - want) < 0.001f, $"fixture: the strength record of {want} reads as {got}");
        }

        private static List<WorldParty> WarBands() => WorldParty.All.Where(x => x.kind == LWPartyDefOf.LW_WarBand).ToList();

        private static WorldParty BandOf(IncidentParms parms) => WorldParty.All.FirstOrDefault(x => x.kind == LWPartyDefOf.LW_WarBand && ReferenceEquals(x.deferredParms, parms));

        /// <summary>c5: a raid's points are scaled by CE's strength once, when the band arrives; the dispatch leaves them alone.</summary>
        private static string C5()
        {
            Map map = Find.AnyPlayerHomeMap;
            Faction f = CeStrengthFaction(map);
            if (f == null) return NoStrengthFixture;
            var harmony = new Harmony("urekd.livingworld.test.ceprobe");
            MethodBase target = AccessTools.Method(typeof(IncidentWorker_RaidEnemy), "ResolveRaidPoints");
            WorldParty band = null;
            try
            {
                using (CeCompat.TestStrengthRecord(f, 0.5f))
                {
                    CeCheckRecord("c5", f, 0.5f);
                    harmony.Patch(target, postfix: new HarmonyMethod(typeof(CompatChecks), nameof(CeProbePostfix)) { priority = Priority.Last, after = new[] { LivingWorldStartup.HarmonyId } });
                    ceProbe.Clear();
                    IncidentParms parms = CeRaidParms(map, f, 1000f);
                    bool ran = IncidentDefOf.RaidEnemy.Worker.TryExecute(parms);
                    band = BandOf(parms);
                    WChk("c5", ran && band != null, $"the raid of {f.Name} did not set out as a war band (ran {ran})");
                    if (band == null) return null;
                    WChk("c5", ceProbe.Count >= 1 && ceProbe.All(x => Mathf.Abs(x - 1000f) < 0.5f), $"the dispatch resolved points {string.Join(", ", ceProbe.Select(x => x.ToString("F0")))}, expected 1000 (CE scales on arrival)");
                    float planned = band.deferredParms.points;
                    string dispatched = string.Join(", ", ceProbe.Select(x => x.ToString("F0")));
                    ceProbe.Clear();
                    Bridge.ExecuteDeferred(band, ContextKind.Raid, out DeferredOutcome outcome);
                    Log.Message($"{WTag}c5: {f.Name}, record 0.5: the dispatch resolved {dispatched} of 1000, the band carries {planned:F0}, the arrival resolved {string.Join(", ", ceProbe.Select(x => x.ToString("F0")))} ({outcome})");
                    WChk("c5", ceProbe.Count >= 1 && ceProbe.All(x => Mathf.Abs(x - 0.5f * planned) < 0.5f),
                        $"the arrival resolved points {string.Join(", ", ceProbe.Select(x => x.ToString("F0")))}, expected {0.5f * planned:F0} (half of the band's {planned:F0}); outcome {outcome}");
                }
            }
            finally
            {
                harmony.Unpatch(target, HarmonyPatchType.Postfix, harmony.Id);
                if (band != null) BridgeChecks.RetireBand(map, band);
            }
            return null;
        }

        /// <summary>c6: a faction CE has broken sends no war band, and its raid does not run the vanilla way either.</summary>
        private static string C6()
        {
            Map map = Find.AnyPlayerHomeMap;
            Faction f = CeStrengthFaction(map);
            if (f == null) return NoStrengthFixture;
            using (CeCompat.TestStrengthRecord(f, 0f))
            {
                CeCheckRecord("c6", f, 0f);
                WChk("c6", !CeCompat.CanRaid(f), $"CE's embargo on {f.Name} reads as CanRaid");
                int bands = WarBands().Count, lords = map.lordManager.lords.Count;
                IncidentParms parms = CeRaidParms(map, f, 1000f);
                bool ran = IncidentDefOf.RaidEnemy.Worker.TryExecute(parms);
                WorldParty band = BandOf(parms);
                WChk("c6", !ran && band == null, $"the embargoed {f.Name}'s raid ran {ran} and {(band == null ? "sent no" : "sent a")} war band");
                WChk("c6", WarBands().Count == bands && map.lordManager.lords.Count == lords, $"war bands {bands} to {WarBands().Count}, lords {lords} to {map.lordManager.lords.Count}");
                if (band != null) BridgeChecks.RetireBand(map, band);
            }
            return null;
        }

        /// <summary>c7: the storyteller does not pick a faction CE has broken as the source of a raid.</summary>
        private static string C7()
        {
            Map map = Find.AnyPlayerHomeMap;
            Faction f = CeStrengthFaction(map);
            if (f == null) return NoStrengthFixture;
            var worker = (IncidentWorker_RaidEnemy_LW)IncidentDefOf.RaidEnemy.Worker;
            IncidentParms parms = CeRaidParms(map, null, 1000f);
            using (CeCompat.TestStrengthRecord(f, 0f))
            {
                CeCheckRecord("c7", f, 0f);
                WChk("c7", !worker.FactionCanBeGroupSource(f, parms), $"{f.Name} is picked as a raid source under CE's embargo");
            }
            WChk("c7", worker.FactionCanBeGroupSource(f, parms), $"{f.Name} is not picked as a raid source once the embargo is gone");
            return null;
        }

        /// <summary>c8: a band that set out and meets a new embargo on arrival is not rerolled: its raid is not applicable.</summary>
        private static string C8()
        {
            Map map = Find.AnyPlayerHomeMap;
            Faction f = CeStrengthFaction(map);
            if (f == null) return NoStrengthFixture;
            IncidentParms parms = CeRaidParms(map, f, 1000f);
            bool ran = IncidentDefOf.RaidEnemy.Worker.TryExecute(parms);
            WorldParty band = BandOf(parms);
            try
            {
                WChk("c8", ran && band != null, $"the raid of {f.Name} did not set out as a war band (ran {ran})");
                if (band == null) return null;
                using (CeCompat.TestStrengthRecord(f, 0f))
                {
                    CeCheckRecord("c8", f, 0f);
                    Bridge.RaidAttempts.Clear();
                    int retries = Bridge.StatRaidRetries;
                    bool done = Bridge.ExecuteDeferred(band, ContextKind.Raid, out DeferredOutcome outcome);
                    WChk("c8", !done && outcome == DeferredOutcome.NotApplicable, $"the band's raid under the embargo came out {outcome} (executed {done}), expected NotApplicable");
                    WChk("c8", Bridge.RaidAttempts.Count == 1, $"{Bridge.RaidAttempts.Count} raid attempts were made, expected one: {string.Join(", ", Bridge.RaidAttempts.Select(a => a.result))}");
                    WChk("c8", Bridge.StatRaidRetries == retries, $"{Bridge.StatRaidRetries - retries} retries were counted");
                }
            }
            finally
            {
                if (band != null) BridgeChecks.RetireBand(map, band);
            }
            return null;
        }

        // ---- c9: town defenders ----

        /// <summary>The defenders of a town map, looked at while the map exists (the step runs after everything else of the generation).</summary>
        private sealed class DefenderStep : GenStep
        {
            public static Faction owner;
            public static int withGun, unloaded;
            public static string unloadedWho = "";
            public override int SeedPart => 0x4C574345;

            public override void Generate(Map map, GenStepParams parms)
            {
                withGun = unloaded = 0;
                unloadedWho = "";
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                {
                    if (p.Faction != owner || !p.RaceProps.Humanlike) continue;
                    (bool usesAmmo, bool hasMagazine, int cur, ThingDef ammo) = CeCompat.AmmoState(p.equipment?.Primary);
                    if (!usesAmmo || !hasMagazine) continue;
                    withGun++;
                    if (cur <= 0 && PackAmmo(p, ammo) <= 0)
                    {
                        unloaded++;
                        unloadedWho += $" {p.kindDef.defName}({p.equipment.Primary.def.defName})";
                    }
                }
            }
        }

        /// <summary>c9: vanilla and CE arm a town's defenders; Living World changes nothing of their gear (a guard: no mutation).</summary>
        private static string C9()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            CompSettlementLife town = comp.activeSettlements.FirstOrDefault(s => s.Active && s.Settlement.Faction is Faction f && !f.IsPlayer && f.def.humanlikeFaction && f.def.pawnGroupMakers != null
                && f.def.pawnGroupMakers.Where(m => m.options != null).SelectMany(m => m.options).Any(o => o.kind != null && CeMagazineMin(o.kind) >= 0f));
            if (town == null) return "no CE-patched defender with a magazine gun";
            var state = new TownMapChecks.TownState(town);
            try
            {
                state.Set(200f, 1f);
                state.Healthy();
                DefenderStep.owner = town.Settlement.Faction;
                var step = new GenStepWithParams(new GenStepDef { defName = "LW_TestDefenders", order = 9999f, genStep = new DefenderStep() }, default);
                TownMapChecks.Generated g = TownMapChecks.GenerateAndRemove(town.Settlement, new[] { step });
                Log.Message($"{WTag}c9: {town.Settlement.Label} ({town.Settlement.Faction.Name}): {g.defenders} defenders, {DefenderStep.withGun} with a magazine gun, {DefenderStep.unloaded} unloaded");
                if (DefenderStep.withGun == 0) return "no CE-patched defender with a magazine gun";
                WChk("c9", DefenderStep.unloaded == 0, $"{DefenderStep.unloaded} of {DefenderStep.withGun} defenders carry an empty gun and no ammo:{DefenderStep.unloadedWho}");
            }
            finally
            {
                state.Restore();
            }
            return null;
        }
    }
}
