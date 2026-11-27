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
    /// Compat wave D, part E1: World Tech Level (specs/compat-wave-d.md decision 7). w0 runs everywhere (the adapter inert without the mod); w1-w7 run in a world held to
    /// Medieval for the case, w8 in a run whose world was capped at generation (<c>LIVINGWORLD_WTL_LEVEL</c>, the plan's <c>wtlcap</c> folder).
    /// </summary>
    public static partial class CompatChecks
    {
        /// <summary>The environment variable a capped run sets (the test prefix below applies it before World Tech Level copies the level into the game).</summary>
        internal const string WtlLevelVariable = "LIVINGWORLD_WTL_LEVEL";

        internal static bool TryWtlEnvLevel(out TechLevel level)
        {
            level = TechLevel.Archotech;
            string text = Environment.GetEnvironmentVariable(WtlLevelVariable);
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                level = (TechLevel)Enum.Parse(typeof(TechLevel), text, true);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private static string InWtlWorld(Func<string> body)
        {
            using (WtlCompat.TestWorldLevel(TechLevel.Medieval)) return body();
        }

        /// <summary>w0: without the mod nothing is capped and nothing is filtered (guard; with the mod active the other cases hold the behaviour).</summary>
        private static string W0()
        {
            if (WtlCompat.Expected) return null;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (FactionDef d in DefDatabase<FactionDef>.AllDefsListForReading) WChk("w0", WtlCompat.Cap(d) == TechLevel.Archotech, $"{d.defName} is capped at {WtlCompat.Cap(d)} without the mod");
            WChk("w0", WtlCompat.Cap((Faction)null) == TechLevel.Archotech && WtlCompat.World == TechLevel.Archotech, "a null faction or the world is capped without the mod");
            Faction any = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => !f.IsPlayer);
            int things = 0;
            foreach (ThingDef d in DefDatabase<ThingDef>.AllDefsListForReading)
            {
                things++;
                if (!WtlCompat.Allows(d, any) || !WtlCompat.AllowsWorld(d)) WChk("w0", false, $"{d.defName} is not allowed without the mod");
            }
            foreach (XenotypeDef d in DefDatabase<XenotypeDef>.AllDefsListForReading)
                if (!WtlCompat.AllowsXenotype(d, any)) WChk("w0", false, $"{d.defName} is not allowed without the mod");
            foreach (FactionState fs in comp.factionStates)
            {
                if (fs.faction?.def == null) continue;
                TechLevel baseTech = fs.faction.def.techLevel;
                TechLevel want = fs.techBonus <= 0 || baseTech < TechLevel.Neolithic ? baseTech : (TechLevel)Mathf.Min((int)baseTech + fs.techBonus, (int)TechLevel.Ultra);
                WChk("w0", KnowHow.Effective(fs.faction) == want, $"{fs.faction.Name}'s know-how reads {KnowHow.Effective(fs.faction)}, expected {want} without the mod");
                WChk("w0", KnowHow.EffectiveBonus(fs.faction) == fs.techBonus, $"{fs.faction.Name}'s effective bonus is {KnowHow.EffectiveBonus(fs.faction)}, its learned bonus {fs.techBonus}");
            }
            Log.Message($"{WTag}w0: {things} things and {comp.factionStates.Count} factions read uncapped without the mod");
            return null;
        }

        /// <summary>A simulated Neolithic faction the world's level applies to (World Tech Level excludes some kinds; they are out of scope and logged).</summary>
        private static FactionState WtlNeolithic(string c)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            var neolithic = comp.factionStates.Where(fs => fs.faction != null && !fs.faction.defeated && fs.faction.def.techLevel == TechLevel.Neolithic).ToList();
            foreach (FactionState fs in neolithic.Where(fs => WtlCompat.Cap(fs.faction) != TechLevel.Medieval))
                Log.Message($"{WTag}{c}: {fs.faction.Name} is excluded by World Tech Level (cap {WtlCompat.Cap(fs.faction)}), out of scope");
            FactionState pick = neolithic.FirstOrDefault(fs => WtlCompat.Cap(fs.faction) == TechLevel.Medieval);
            if (pick == null) WChk(c, false, $"fixture: no simulated Neolithic faction held to Medieval ({neolithic.Count} Neolithic ones)");
            return pick;
        }

        private static void WithBonus(FactionState fs, int bonus, Action body)
        {
            int was = fs.techBonus;
            try
            {
                fs.techBonus = bonus;
                body();
            }
            finally
            {
                fs.techBonus = was;
            }
        }

        /// <summary>w1: what a faction learns stops at the world's level; without the cap it would go two ages up.</summary>
        private static string W1()
        {
            FactionState fs = WtlNeolithic("w1");
            if (fs == null) return null;
            WithBonus(fs, 2, () =>
            {
                WChk("w1", KnowHow.Effective(fs.faction) == TechLevel.Medieval, $"{fs.faction.Name} (Neolithic, bonus 2) is {KnowHow.Effective(fs.faction)} in a Medieval world, expected Medieval");
                using (WtlCompat.TestWorldLevel(TechLevel.Archotech))
                    WChk("w1", KnowHow.Effective(fs.faction) == TechLevel.Industrial, $"the control: {fs.faction.Name} (Neolithic, bonus 2) is {KnowHow.Effective(fs.faction)} in an uncapped world, expected Industrial");
            });
            return null;
        }

        /// <summary>w2: a faction at the world's level learns no more.</summary>
        private static string W2()
        {
            FactionState fs = WtlNeolithic("w2");
            if (fs == null) return null;
            WithBonus(fs, 1, () => WChk("w2", !KnowHow.CanLearn(fs), $"{fs.faction.Name} (Neolithic, bonus 1) can still learn in a Medieval world"));
            WithBonus(fs, 0, () => WChk("w2", KnowHow.CanLearn(fs), $"{fs.faction.Name} (Neolithic, bonus 0) cannot learn in a Medieval world"));
            return null;
        }

        /// <summary>w3: the bonus that shows (the label, battle strength, raid gear chance) is the one the cap leaves.</summary>
        private static string W3()
        {
            FactionState fs = WtlNeolithic("w3");
            if (fs == null) return null;
            WithBonus(fs, 2, () =>
            {
                WChk("w3", KnowHow.EffectiveBonus(fs.faction) == 1, $"the effective bonus of {fs.faction.Name} is {KnowHow.EffectiveBonus(fs.faction)}, expected 1");
                WChk("w3", Mathf.Abs(KnowHow.BattleFactor(fs.faction) - 1.15f) < 0.0001f, $"the battle factor is {KnowHow.BattleFactor(fs.faction)}, expected 1.15");
                string label = KnowHow.Label(fs);
                WChk("w3", label.EndsWith("→ " + TechLevel.Medieval.ToStringHuman()), $"the label reads '{label}', expected one ending in '→ {TechLevel.Medieval.ToStringHuman()}'");
            });
            return null;
        }

        /// <summary>w4: raiders of a capped faction do not carry weapons above the world's level (ten upgrades; the same ten uncapped do reach above it).</summary>
        private static string W4()
        {
            FactionState fs = WtlNeolithic("w4");
            if (fs == null) return null;
            ThingDef bow = DefDatabase<ThingDef>.GetNamed("Bow_Short");
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Drifter, fs.faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            try
            {
                List<ThingDef> Upgrades()
                {
                    var made = new List<ThingDef>();
                    Rand.PushState(0x57544C34);
                    try
                    {
                        for (int i = 0; i < 10; i++)
                        {
                            p.equipment.DestroyAllEquipment();
                            p.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(bow));
                            if (RaidGear.Upgrade(p, TechLevel.Industrial)) made.Add(p.equipment.Primary.def);
                        }
                    }
                    finally
                    {
                        Rand.PopState();
                    }
                    return made;
                }
                List<ThingDef> capped = Upgrades(), control;
                using (WtlCompat.TestWorldLevel(TechLevel.Archotech)) control = Upgrades();
                foreach (ThingDef d in capped.Distinct())
                    WChk("w4", WtlCompat.AllowsWorld(d), $"a raider of {fs.faction.Name} upgraded to {d.defName}, above the world's level");
                WChk("w4", control.Any(d => !WtlCompat.AllowsWorld(d)), $"fixture: the uncapped control upgrades ({string.Join(", ", control.Select(d => d.defName).Distinct())}) hold nothing above Medieval");
                Log.Message($"{WTag}w4: capped {capped.Count} upgrades ({string.Join(", ", capped.Select(d => d.defName).Distinct())}), control {control.Count}");
            }
            finally
            {
                Discard(p);
            }
            return null;
        }

        /// <summary>w5: tribute, orders and commissions deal in goods the world has: nothing the cap forbids, though the uncapped plan picks it.</summary>
        private static string W5()
        {
            var commodities = new[] { "LW_Medicine", "LW_Components" }.Select(n => DefDatabase<CommodityDef>.GetNamedSilentFail(n)).ToList();
            if (commodities.Any(c => c == null))
            {
                WChk("w5", false, "fixture: LW_Medicine or LW_Components is missing");
                return null;
            }
            var uncappedAbove = new List<string>();
            foreach (CommodityDef c in commodities)
            {
                GoodsPlanProbe capped = GoodsProbe(c);
                WChk("w5", capped.plan == null || WtlCompat.AllowsWorld(capped.plan), $"{c.defName}: the tribute plan is {capped.plan?.defName}, above the world's level");
                WChk("w5", capped.makeable == null || WtlCompat.AllowsWorld(capped.makeable), $"{c.defName}: the town makes {capped.makeable?.defName} for an order, above the world's level");
                GoodsPlanProbe free;
                using (WtlCompat.TestWorldLevel(TechLevel.Archotech)) free = GoodsProbe(c);
                if (free.plan != null && !WtlCompat.AllowsWorld(free.plan)) uncappedAbove.Add($"{c.defName}: {free.plan.defName}");
            }
            WChk("w5", uncappedAbove.Count > 0, "fixture: no uncapped plan of LW_Medicine or LW_Components picks a good above Medieval");
            CompSettlementLife life = LivingWorldComponent.Instance.activeSettlements.FirstOrDefault(s => s.Active);
            WChk("w5", life != null, "fixture: no active town for the commission pick");
            if (life == null) return null;
            bool always = Commissions.TestAlways;
            Commissions.TestAlways = true;
            Rand.PushState(0x57544C35);
            try
            {
                for (int i = 0; i < 20; i++)
                {
                    CommissionGood good = Commissions.PickGood(life);
                    WChk("w5", good == null || WtlCompat.AllowsWorld(good.thing), $"the commission pick is {good?.thing?.defName}, above the world's level");
                }
            }
            finally
            {
                Rand.PopState();
                Commissions.TestAlways = always;
            }
            return null;
        }

        private struct GoodsPlanProbe
        {
            public ThingDef plan, makeable;
        }

        private static GoodsPlanProbe GoodsProbe(CommodityDef c)
        {
            TributeGoods.GoodsPlan plan = TributeGoods.Plan(c, 2000f, TechLevel.Ultra);
            PurchaseOrders.Makeable(c, TechLevel.Ultra, out ThingDef thing, out _);
            return new GoodsPlanProbe { plan = plan.Any ? plan.def : null, makeable = thing };
        }

        /// <summary>w-goods: an asked commodity is made only of goods the world has: components are not made in a Medieval world (NotMade, no plan), medicine is the herbal one.</summary>
        private static string WGoods()
        {
            CompSettlementLife life = LivingWorldComponent.Instance.activeSettlements.FirstOrDefault(s => s.Active && s.initialized);
            CommodityDef parts = DefDatabase<CommodityDef>.GetNamedSilentFail("LW_Components"), medicine = LWDefOf.LW_Medicine;
            WChk("w-goods", life != null && parts != null && medicine != null, "fixture: no active town, or LW_Components or LW_Medicine is missing");
            if (life == null || parts == null || medicine == null) return null;
            float partsStock = life.stock[parts.index], medicineStock = life.stock[medicine.index];
            try
            {
                life.stock[parts.index] = 1.2f * life.TargetStock(parts) + 5000f;
                life.stock[medicine.index] = 1.2f * life.TargetStock(medicine) + 5000f;
                GoodsPick asked = Tributaries.PickGoods(life, 0.5f, TechLevel.Ultra, GoodsAsk.Commodity, parts);
                WChk("w-goods", !asked.Any && !asked.plan.Any && asked.shortage == GoodsShort.NotMade, $"components asked in a Medieval world: {asked.shortage}, plan {asked.plan.def?.defName ?? "none"}, expected NotMade with no plan");
                GoodsPick herbal = Tributaries.PickGoods(life, 0.5f, TechLevel.Ultra, GoodsAsk.Commodity, medicine);
                WChk("w-goods", herbal.Any && herbal.plan.def?.defName == "MedicineHerbal", $"medicine asked in a Medieval world makes {herbal.plan.def?.defName ?? "nothing"}, expected MedicineHerbal");
            }
            finally
            {
                life.stock[parts.index] = partsStock;
                life.stock[medicine.index] = medicineStock;
            }
            return null;
        }

        /// <summary>w6: no people arrives above the world's level.</summary>
        private static string W6()
        {
            Rand.PushState(0x57544C36);
            try
            {
                FactionDef advanced = Renewal.PickKind(2);
                WChk("w6", advanced == null || WtlCompat.Cap(advanced) == TechLevel.Archotech, $"an advanced people arrives in a Medieval world: {advanced?.defName}");
                for (int i = 0; i < 20; i++)
                {
                    FactionDef any = Renewal.PickKind(0);
                    WChk("w6", any == null || any.techLevel <= TechLevel.Medieval || WtlCompat.Cap(any) == TechLevel.Archotech, $"a {any?.techLevel} people ({any?.defName}) arrives in a Medieval world");
                }
            }
            finally
            {
                Rand.PopState();
            }
            return null;
        }

        /// <summary>w7: a town's mix lists a people the world's level forbids: the generation keeps the baseliner and not that people (and does keep it uncapped).</summary>
        private static string W7()
        {
            if (!ModsConfig.BiotechActive) return "Biotech is not active";
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            XenotypeDef hussar = DefDatabase<XenotypeDef>.GetNamedSilentFail("Hussar");
            WChk("w7", hussar != null, "fixture: the Hussar xenotype is missing");
            if (hussar == null) return null;
            CompSettlementLife town = null;
            PawnKindDef kind = null;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                Faction owner = s.Settlement.Faction;
                if (!s.Active || owner == null || owner.IsPlayer || owner.def.pawnGroupMakers == null || WtlCompat.Cap(owner) != TechLevel.Medieval) continue;
                kind = owner.def.pawnGroupMakers.Where(m => m.kindDef == PawnGroupKindDefOf.Combat && m.options != null).SelectMany(m => m.options).Select(o => o.kind)
                    .FirstOrDefault(k => k != null && k.race == ThingDefOf.Human && k.useFactionXenotypes && k.xenotypeSet == null);
                if (kind == null) continue;
                town = s;
                break;
            }
            WChk("w7", town != null, "fixture: no town of a faction held to Medieval with a human combat kind that takes the faction's xenotypes");
            if (town == null) return null;
            List<string> keys = town.xenoKeys;
            List<float> shares = town.xenoShares;
            CompSettlementLife map = TownMixScope.MapTown;
            try
            {
                town.xenoKeys = new List<string> { hussar.defName, XenotypeDefOf.Baseliner.defName };
                town.xenoShares = new List<float> { 0.5f, 0.5f };
                TownMixScope.MapTown = town;
                Dictionary<XenotypeDef, float> avail = PawnGenerator.XenotypesAvailableFor(kind, null, town.Settlement.Faction);
                bool baseliner = avail.ContainsKey(XenotypeDefOf.Baseliner), cappedHussar = avail.ContainsKey(hussar);
                WChk("w7", baseliner, "the baseliner is not among the xenotypes available to the town's people");
                WChk("w7", !cappedHussar, $"{hussar.defName} is among the xenotypes available to the town's people in a Medieval world");
                bool freeHussar;
                using (WtlCompat.TestWorldLevel(TechLevel.Archotech)) freeHussar = PawnGenerator.XenotypesAvailableFor(kind, null, town.Settlement.Faction).ContainsKey(hussar);
                WChk("w7", freeHussar, $"the control: {hussar.defName} is not among the xenotypes available to the town's people in an uncapped world");
            }
            finally
            {
                TownMixScope.MapTown = map;
                town.xenoKeys = keys;
                town.xenoShares = shares;
            }
            return null;
        }

        /// <summary>w8: in a world capped at generation (the capped plan only), history and know-how stayed within the cap (guard).</summary>
        private static string W8()
        {
            if (!TryWtlEnvLevel(out TechLevel level)) return "the world is not capped (LIVINGWORLD_WTL_LEVEL unset)";
            WChk("w8", WtlCompat.World == level, $"the world's level is {WtlCompat.World}, the run asked for {level}");
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int checkedFactions = 0;
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f?.def == null || f.IsPlayer) continue;
                TechLevel cap = WtlCompat.Cap(f);
                WChk("w8", KnowHow.Effective(f) <= (TechLevel)Mathf.Max((int)f.def.techLevel, (int)cap), $"{f.Name} knows {KnowHow.Effective(f)}, above the cap {cap} (kind {f.def.techLevel})");
                checkedFactions++;
            }
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                if (!f.IsPlayer && !f.Hidden && f.def.techLevel > WtlCompat.Cap(f))
                    WChk("w8", false, $"{f.Name} ({f.def.defName}) is {f.def.techLevel} in a world capped at {WtlCompat.Cap(f)}");
            Log.Message($"{WTag}w8: world level {WtlCompat.World}, {checkedFactions} simulated factions within their cap");
            return null;
        }
    }

    /// <summary>
    /// A capped run: the plan's <c>wtlcap</c> folder sets <c>LIVINGWORLD_WTL_LEVEL</c>, and this prefix writes it into World Tech Level's current level before its own
    /// <c>GenerateWorld</c> prefix copies the level into the game (the harness calls <c>GenerateWorld</c> directly, which the mod's page flow would have set up). Test only: it
    /// applies when the variable is set and the mod is active. The Empire and the Traders Guild are set as excluded
    /// from the cap: the game creates them again when a save loads, above the world's level.
    /// </summary>
    [HarmonyPatch(typeof(WorldGenerator), "GenerateWorld")]
    public static class Patch_WorldGenerator_WtlTestLevel
    {
        static bool Prepare() => Patch_WorldGenerator_WtlTestLevelPrepare.Applies();

        [HarmonyPriority(Priority.First)]
        static void Prefix()
        {
            if (!CompatChecks.TryWtlEnvLevel(out TechLevel level)) return;
            WtlCompat.TestSetWorldLevel(level);
            WtlCompat.TestExcludeFactions("Empire", "TradersGuild");
        }
    }

    /// <summary>
    /// A capped run, continued: the game creates the Empire, the Traders Guild and the hidden factions of Anomaly and Odyssey whenever a save loads and finds them missing, which
    /// a capped world (the mod's filter keeps them out of generation) always does. Done here when the game starts, so the harness's save/load round trip sees the same factions
    /// before and after (the states Living World makes for them would otherwise appear only after the reload).
    /// </summary>
    [HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
    public static class Patch_Game_FinalizeInit_WtlTestFactions
    {
        static bool Prepare() => Patch_WorldGenerator_WtlTestLevelPrepare.Applies();

        static void Postfix()
        {
            try
            {
                BackCompatibility.FactionManagerPostLoadInit();
            }
            catch (Exception e)
            {
                LWLog.Warning("capped run: the factions a load would add were not made: " + e.Message);
            }
        }
    }

    internal static class Patch_WorldGenerator_WtlTestLevelPrepare
    {
        internal static bool Applies() => WtlCompat.Expected && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(CompatChecks.WtlLevelVariable));
    }
}
