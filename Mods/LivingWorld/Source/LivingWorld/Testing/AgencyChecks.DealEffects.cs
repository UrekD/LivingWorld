using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>What a finished deal leaves behind at the town: goods bought and brought back, animals sold, arms given to a town at war.</summary>
    public static partial class AgencyChecks
    {
        /// <summary>What the colony bought beyond the stores (<see cref="CompSettlementLife"/>): null when the version under test keeps no such record.</summary>
        private static readonly FieldInfo DebtField = typeof(CompSettlementLife).GetField("overdrawn", BindingFlags.Instance | BindingFlags.NonPublic),
            DebtTickField = typeof(CompSettlementLife).GetField("overdrawnTick", BindingFlags.Instance | BindingFlags.NonPublic);

        private static void CheckDealEffects(CompSettlementLife life, TradeMemoryFixture fixture)
        {
            LivingWorldComponent world = TraceContext.Live;
            var before = (Stock: (float[])life.stock.Clone(), life.recentTrade, life.LastTrade, world.aidRequests, life.armsSupplied, life.armsFactionId);
            Message[] shown = LiveMessages.ToArray();
            try
            {
                world.aidRequests = new List<AidRequest>();
                LivingWorldMod.Settings.marketPrices = true;
                CheckBroughtBack(life, fixture);
                CheckAnimalSale(life, fixture);
                LivingWorldMod.Settings.marketPrices = false;
                CheckArmsUsed(life, fixture, world);
            }
            finally
            {
                Array.Copy(before.Stock, life.stock, before.Stock.Length);
                (life.recentTrade, life.LastTrade, world.aidRequests, life.armsSupplied, life.armsFactionId) =
                    (before.recentTrade, before.LastTrade, before.aidRequests, before.armsSupplied, before.armsFactionId);
                LiveMessages.Clear();
                LiveMessages.AddRange(shown);
            }
        }

        /// <summary>The trader had twice what the stores held: bought and brought back, the stores are as they were.</summary>
        private static void CheckBroughtBack(CompSettlementLife life, TradeMemoryFixture fixture)
        {
            CommodityDef good = Commodities.Of(fixture.BuyDef);
            float units = 4 * fixture.BuyDef.BaseMarketValue / good.silverPerUnit, held = units / 2f;
            DebtField?.SetValue(life, null);
            life.stock[good.index] = held;
            fixture.Run("a purchase beyond the stores empties them", d => d.Exchanged && life.stock[good.index] == 0f, d => d.Buy(), records: null);
            CheckDebtSaved(life);
            Thing back = fixture.Add(fixture.Inventory, fixture.BuyDef, 4);
            fixture.Run("goods bought and brought back leave the stores as they were", d => d.Exchanged && Math.Abs(life.stock[good.index] - held) < 0.001f,
                d => d.Transfer(back, selling: true, 4), records: null);
            TradeExpect(Math.Abs(life.stock[good.index] - held) < 0.001f, $"{good.defName} in store {life.stock[good.index]:F3}, before the two deals {held:F3}");
            // Paid off: what comes after that counts in full.
            Thing more = fixture.Add(fixture.Inventory, fixture.BuyDef, 4);
            fixture.Run("a later sale counts in full", d => d.Exchanged && Math.Abs(life.stock[good.index] - held - units) < 0.001f,
                d => d.Transfer(more, selling: true, 4), records: null);
        }

        private static void CheckDebtSaved(CompSettlementLife life)
        {
            if (DebtField?.GetValue(life) is not float[] debt)
            {
                TradeExpect(false, "no record of what was bought beyond the stores");
                return;
            }
            string file = Path.GetTempFileName();
            try
            {
                var saved = new CompSettlementLife { parent = life.parent, initialized = true };
                DebtField.SetValue(saved, debt);
                DebtTickField.SetValue(saved, DebtTickField.GetValue(life));
                var loaded = new CompSettlementLife { parent = life.parent };
                Scribe.saver.InitSaving(file, "Block");
                try { saved.PostExposeData(); }
                finally { Scribe.saver.FinalizeSaving(); }
                Scribe.loader.InitLoading(file);
                try { loaded.PostExposeData(); }
                finally { Scribe.loader.FinalizeLoading(); }
                TradeExpect(DebtField.GetValue(loaded) is float[] read && read.Zip(debt, (a, b) => Math.Abs(a - b)).All(x => x < 0.001f) && read.Length == debt.Length
                    && (int)DebtTickField.GetValue(loaded) == (int)DebtTickField.GetValue(life), "what was bought beyond the stores survives a save");
            }
            finally { File.Delete(file); }
        }

        private static void CheckAnimalSale(CompSettlementLife life, TradeMemoryFixture fixture)
        {
            Pawn animal = PawnGenerator.GeneratePawn(new PawnGenerationRequest(DefDatabase<PawnKindDef>.GetNamed("Muffalo"), Faction.OfPlayer,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            try
            {
                fixture.Caravan.AddPawn(animal, addCarriedPawnToWorldPawnsIfAny: true);
                animal.inventory.innerContainer.ClearAndDestroyContents();
                CommodityDef good = Commodities.Of(animal.def);
                if (good == null) throw new InvalidOperationException("SKIP the market has no commodity for a muffalo");
                float held = life.stock[good.index], worth = 0f;
                fixture.Run("an animal that stayed with the caravan is no sale", d => d.Exchanged && fixture.Caravan.ContainsPawn(animal) && life.stock[good.index] == held,
                    d => d.SkipRows.Add(d.Transfer(animal, selling: true, 1)), records: null, hits: 1);
                fixture.Run("a sold animal counts in the stores", d => d.Exchanged && !animal.Destroyed && fixture.Stock.Contains(animal)
                        && worth > 0f && Math.Abs(life.stock[good.index] - held - worth) < 0.01f,
                    d =>
                    {
                        worth = animal.MarketValue / good.silverPerUnit;
                        d.Transfer(animal, selling: true, 1);
                    }, records: null);
                TradeExpect(Math.Abs(life.stock[good.index] - held - worth) < 0.01f, $"{good.defName} in store {held:F2} -> {life.stock[good.index]:F2}, the animal is worth {worth:F2}");
            }
            finally { DiscardTradePawn(animal); }
        }

        /// <summary>With market prices off, arms that count for a town at war are put to use, not back on sale: by sale, and as a gift that earns no goodwill.</summary>
        private static void CheckArmsUsed(CompSettlementLife life, TradeMemoryFixture fixture, LivingWorldComponent world)
        {
            Faction buyer = fixture.Town.Faction, colony = Faction.OfPlayer;
            Faction enemy = world.factionStates.Select(s => s.faction).FirstOrDefault(f => f != null && f != buyer && FactionState.IsSimulated(f) && Diplomacy.Diplomatic(f));
            if (enemy == null || !Diplomacy.Diplomatic(buyer)) throw new InvalidOperationException("SKIP arms need two factions diplomacy runs for");
            List<War> wars = world.wars.ToList();
            List<FactionState> states = world.factionStates.ToList();
            FactionRelation[] relations = { buyer.RelationWith(enemy), enemy.RelationWith(buyer), enemy.RelationWith(colony), colony.RelationWith(enemy) };
            var were = relations.Select(r => (r.baseGoodwill, r.kind)).ToArray();
            try
            {
                // Only this war can count, its enemy is the colony's too (no grudge, no goodwill), and its thresholds are told already (no entry).
                foreach (FactionRelation r in relations) (r.baseGoodwill, r.kind) = (-100, FactionRelationKind.Hostile);
                world.factionStates.RemoveAll(s => s.faction != buyer && s.faction != enemy);
                world.wars.Clear();
                int told = Tuning.T.armsChronicleThresholds?.Count ?? 0;
                world.wars.Add(new War { id = world.NextId(), factionA = buyer.loadID, factionB = enemy.loadID, nameA = buyer.Name, nameB = enemy.Name,
                    startTicks = SimClock.Now, armsNotedA = told, armsNotedB = told, armsBoth = true });
                LivingWorldMod.Settings.armsTrade = true;
                life.armsSupplied = 0f;
                life.armsFactionId = buyer.loadID;
                ThingDef medicine = ThingDefOf.MedicineIndustrial;
                int count = (int)Math.Ceiling(Tuning.T.armsMinValue / (medicine.BaseMarketValue * Tuning.T.armsMedicineWeight));
                float counted = count * medicine.BaseMarketValue * Tuning.T.armsMedicineWeight;
                Thing doses = fixture.Add(fixture.Inventory, medicine, count);
                int onSale = 0;
                fixture.Run("medicine sold to a town at war arms it and is used up",
                    d => d.Exchanged && Math.Abs(life.armsSupplied - counted) < 0.01f && fixture.Stock.TotalStackCountOfDef(medicine) == onSale,
                    d =>
                    {
                        onSale = fixture.Stock.TotalStackCountOfDef(medicine);
                        d.Transfer(doses, selling: true, count);
                    }, records: null);

                Thing spear = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("MeleeWeapon_Spear"), ThingDefOf.Steel);
                spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Outsider);
                if (spear.MarketValue < Tuning.T.armsMinValue || !fixture.Inventory.TryAdd(spear, canMergeWithExistingStacks: false))
                    throw new InvalidOperationException($"SKIP no spear to give ({spear.MarketValue:F0} silver)");
                float after = Math.Min(life.armsSupplied + spear.MarketValue, ArmsTrade.StoreCap(life));
                fixture.Run("a weapon given without thanks arms the town and is used up",
                    d => d.Success && !d.Traded && Math.Abs(life.armsSupplied - after) < 0.01f && spear.Destroyed && !fixture.Stock.Any(t => t.def == spear.def),
                    d =>
                    {
                        // The best of friends: nothing more to gain.
                        foreach (FactionRelation r in new[] { buyer.RelationWith(colony), colony.RelationWith(buyer) }) r.baseGoodwill = 100;
                        d.Transfer(spear, selling: true, 1);
                    }, records: null, gift: true);
                CheckArmsPartly(life, fixture);
                CheckArmsBesideAid(life, fixture, world);
            }
            finally
            {
                world.wars.Clear();
                world.wars.AddRange(wars);
                world.factionStates.Clear();
                world.factionStates.AddRange(states);
                for (int i = 0; i < relations.Length; i++) (relations[i].baseGoodwill, relations[i].kind) = were[i];
            }
        }

        private static Thing Weapon(TradeMemoryFixture fixture, Predicate<float> worth, ThingDef not = null, float health = 1f)
        {
            foreach (string name in new[] { "MeleeWeapon_Spear", "MeleeWeapon_Knife", "MeleeWeapon_Club" })
                foreach (ThingDef stuff in new[] { ThingDefOf.Steel, ThingDefOf.WoodLog })
                    foreach (QualityCategory quality in QualityUtility.AllQualityCategories)
                    {
                        ThingDef def = DefDatabase<ThingDef>.GetNamed(name);
                        if (def == not || !def.stuffCategories.Any(c => stuff.stuffProps.categories.Contains(c))) continue;
                        Thing made = ThingMaker.MakeThing(def, stuff);
                        made.TryGetComp<CompQuality>()?.SetQuality(quality, ArtGenerationContext.Outsider);
                        made.HitPoints = (int)(made.MaxHitPoints * health);
                        if (worth(made.MarketValue) && fixture.Inventory.TryAdd(made, canMergeWithExistingStacks: false)) return made;
                        made.Destroy();
                    }
            throw new InvalidOperationException("SKIP no weapon of the value the case needs");
        }

        /// <summary>Two weapons that are worth enough only together, and the town got one of them: that one arms nobody, so it is not used up either.</summary>
        private static void CheckArmsPartly(CompSettlementLife life, TradeMemoryFixture fixture)
        {
            float min = Tuning.T.armsMinValue, before = life.armsSupplied = 0f;
            bool Small(float v) => v > min / 2f && v < min - 1f;
            Thing got = Weapon(fixture, Small), missing = Weapon(fixture, Small, not: got.def, health: 0.7f); // a new club has no quality and is worth more
            fixture.Run("a weapon below the least stays on sale when the other one was not delivered",
                d => d.Exchanged && life.armsSupplied == before && !got.Destroyed && fixture.Stock.Contains(got) && fixture.Inventory.Contains(missing),
                d =>
                {
                    d.Transfer(got, selling: true, 1);
                    d.SkipRows.Add(d.Transfer(missing, selling: true, 1));
                }, records: null, hits: 1);
        }

        /// <summary>A town at war that is sick too: medicine kept for its sick arms nobody, so it does not lift weapons over the least a deal must be worth either.</summary>
        private static void CheckArmsBesideAid(CompSettlementLife life, TradeMemoryFixture fixture, LivingWorldComponent world)
        {
            var were = (life.sickKind, life.sickSince, life.sickToll, life.sickAid, life.sickCare, LivingWorldMod.Settings.simulateEconomy, LivingWorldMod.Settings.silentTowns);
            bool listed = world.sickTowns.Contains(life);
            ThingDef medicine = ThingDefOf.MedicineIndustrial;
            try
            {
                (life.sickKind, life.sickSince, life.sickToll, life.sickAid, life.sickCare) = (SickKind.Plague, SimClock.Now, 100f, 0f, 0f);
                (LivingWorldMod.Settings.simulateEconomy, LivingWorldMod.Settings.silentTowns) = (true, true);
                if (!listed) world.sickTowns.Add(life);
                float min = Tuning.T.armsMinValue, dose = medicine.BaseMarketValue * Tuning.T.armsMedicineWeight;
                int count = (int)Math.Ceiling(min / dose);
                float before = life.armsSupplied = 0f;
                Thing small = Weapon(fixture, v => v > min / 2f && v < min - 1f);
                Thing doses = fixture.Add(fixture.Inventory, medicine, count);
                fixture.Run("weapons below the least stay on sale beside medicine for the sick",
                    d => d.Exchanged && life.sickAid > 0f && life.armsSupplied == before && !small.Destroyed && fixture.Stock.Contains(small),
                    d =>
                    {
                        d.Transfer(small, selling: true, 1);
                        d.Transfer(doses, selling: true, count);
                    }, records: null);
                Thing large = Weapon(fixture, v => v >= min);
                doses = fixture.Add(fixture.Inventory, medicine, count);
                float after = Math.Min(large.MarketValue, ArmsTrade.StoreCap(life));
                fixture.Run("weapons above the least arm the town once beside medicine for the sick",
                    d => d.Exchanged && Math.Abs(life.armsSupplied - after) < 0.01f && large.Destroyed,
                    d =>
                    {
                        d.Transfer(large, selling: true, 1);
                        d.Transfer(doses, selling: true, count);
                    }, records: null);
            }
            finally
            {
                (life.sickKind, life.sickSince, life.sickToll, life.sickAid, life.sickCare, LivingWorldMod.Settings.simulateEconomy, LivingWorldMod.Settings.silentTowns) = were;
                if (!listed) world.sickTowns.Remove(life);
            }
        }
    }
}
