using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Arms to the front: weapons (and medicine at half) sold or given to a town whose faction is at war strengthen that town's
    /// defence, anger the buyer's enemies and are chronicled; only the player's own deals count, and the supply is used up in battles.
    /// </summary>
    public static class ArmsTrade
    {
        /// <summary>Tooltip scratch: the hover runs every frame.</summary>
        private static readonly List<War> tipWars = new List<War>();
        private static readonly List<string> tipNames = new List<string>();

        /// <summary>The counted value of one deal, in silver: weapons bought back in the same deal net out, medicine counts at its weight; other goods nothing.</summary>
        internal static float CountedValue(List<(CommodityDef c, float sold, float bought)> moves, float reserved = 0f)
        {
            float soldW = 0f, boughtW = 0f, soldM = 0f, boughtM = 0f;
            foreach ((CommodityDef c, float sold, float bought) in moves)
            {
                if (c == LWDefOf.LW_Weapons)
                {
                    soldW += sold;
                    boughtW += bought;
                }
                else if (c == LWDefOf.LW_Medicine)
                {
                    soldM += sold;
                    boughtM += bought;
                }
            }
            return Mathf.Max(0f, soldW - boughtW) + Tuning.T.armsMedicineWeight * Mathf.Max(0f, soldM - boughtM - reserved);
        }

        /// <summary>
        /// Who a sale arms: the trader's own faction, while it still owns the town the trader comes from, and only a faction
        /// diplomacy runs for that is not hostile to the colony. Null otherwise.
        /// </summary>
        internal static Faction Buyer(CompSettlementLife origin, Faction traderFaction)
        {
            if (origin == null || traderFaction == null || origin.Settlement.Faction != traderFaction) return null;
            return Diplomacy.Diplomatic(traderFaction) && !traderFaction.HostileTo(Faction.OfPlayer) ? traderFaction : null;
        }

        /// <summary>The wars that make a sale to <paramref name="buyer"/> count: active records, plus hostile born enemies without one.</summary>
        internal static void QualifyingWars(LivingWorldComponent comp, Faction buyer, List<War> into)
        {
            into.Clear();
            foreach (War war in comp.wars)
            {
                if (!war.Active || !war.Involves(buyer.loadID)) continue;
                Faction e = comp.FactionById(war.Other(buyer.loadID));
                if (e != null && !e.defeated && Diplomacy.Diplomatic(e) && buyer.HostileTo(e)
                    && Diplomacy.AtOdds(comp, buyer, e)) into.Add(war);
            }
            // A born enemy has no saved record. This transient row feeds the existing deal ledger without entering comp.wars.
            foreach (FactionState state in comp.factionStates)
            {
                Faction e = state.faction;
                if (e == null || e == buyer || e.defeated || !FactionState.IsSimulated(e) || !Diplomacy.Diplomatic(e)
                    || !Diplomacy.BornEnemy(buyer, e) || !buyer.HostileTo(e)
                    || Diplomacy.ActiveWar(comp, buyer, e) != null || !Diplomacy.AtOdds(comp, buyer, e)) continue;
                var war = new War { id = -1, factionA = buyer.loadID, factionB = e.loadID, nameA = buyer.Name, nameB = e.Name, startTicks = SimClock.Now };
                BindBornWar(comp, buyer, war, create: false);
                into.Add(war);
            }
        }

        // A pair ledger is allocated only by an actual deal. Reads and tooltips leave a missing key missing.
        private const int MaxBornArmsPairs = 64;

        private static bool SamePair(ArmsPairLedger ledger, Faction a, Faction b) =>
            ledger.factionA == a.loadID && ledger.factionB == b.loadID
            || ledger.factionA == b.loadID && ledger.factionB == a.loadID;

        internal static ArmsPairLedger LedgerFor(LivingWorldComponent comp, Faction buyer, Faction enemy, bool create)
        {
            if (comp == null || buyer == null || enemy == null || buyer == enemy) return null;
            List<ArmsPairLedger> list = comp.lw_armsDeals;
            if (list != null)
                foreach (ArmsPairLedger ledger in list)
                    if (ledger != null && SamePair(ledger, buyer, enemy)) return ledger;
            if (!create) return null;
            if (list == null) list = comp.lw_armsDeals = new List<ArmsPairLedger>();
            list.RemoveAll(l => l == null);
            if (list.Count >= MaxBornArmsPairs)
            {
                int oldest = 0;
                for (int i = 1; i < list.Count; i++)
                    if (list[i].lastTick < list[oldest].lastTick) oldest = i;
                list.RemoveAt(oldest);
            }
            var made = new ArmsPairLedger
            {
                factionA = buyer.loadID, factionB = enemy.loadID, chronicleId = comp.NextId(),
                firstTick = SimClock.Now, lastTick = SimClock.Now,
            };
            list.Add(made);
            return made;
        }

        internal static ArmsPairLedger BindBornWar(LivingWorldComponent comp, Faction buyer, War war, bool create)
        {
            if (war == null || war.id >= 0) return null;
            Faction enemy = comp.FactionById(war.Other(buyer.loadID));
            ArmsPairLedger ledger = LedgerFor(comp, buyer, enemy, create);
            if (ledger == null) return null;
            if (ledger.chronicleId < 0 && create) ledger.chronicleId = comp.NextId();
            war.chronicleId = ledger.chronicleId;
            war.factionA = ledger.factionA;
            war.factionB = ledger.factionB;
            war.nameA = ledger.factionA == buyer.loadID ? buyer.Name : enemy.Name;
            war.nameB = ledger.factionB == buyer.loadID ? buyer.Name : enemy.Name;
            war.startTicks = ledger.firstTick;
            war.endTicks = ledger.lastTick;
            war.armsA = ledger.armsA;
            war.armsB = ledger.armsB;
            war.armsNotedA = ledger.armsNotedA;
            war.armsNotedB = ledger.armsNotedB;
            war.armsBoth = ledger.armsBoth;
            return ledger;
        }

        private static void StoreBornWar(ArmsPairLedger ledger, War war)
        {
            ledger.armsA = war.armsA;
            ledger.armsB = war.armsB;
            ledger.armsNotedA = war.armsNotedA;
            ledger.armsNotedB = war.armsNotedB;
            ledger.armsBoth = war.armsBoth;
        }

        /// <summary>Goodwill points to ask of vanilla for a deal of this counted value: 1..armsGoodwillMax, and few enough that the loss itself (after vanilla adds a quarter above natural goodwill) stays within the cap.</summary>
        internal static int GoodwillRequest(Faction enemy, float w)
        {
            int max = Tuning.T.armsGoodwillMax;
            int req = Mathf.Clamp(Mathf.RoundToInt(w / Tuning.T.armsGoodwillPerSilver), 1, max);
            // Vanilla adds a quarter to a loss above natural goodwill: step down so the loss itself stays within the cap.
            while (req > 1 && -enemy.CalculateAdjustedGoodwillChange(Faction.OfPlayer, -req) > max) req--;
            return req;
        }

        /// <summary>The most arms a town keeps: a multiple of what reaches the defence cap at its garrison now.</summary>
        internal static float StoreCap(CompSettlementLife s) =>
            Tuning.T.armsStoreFactor * Tuning.T.armsDefenceCap * (s.garrison + 10f) * Tuning.T.armsSilverPerPoint;

        /// <summary>The multiple on the town's defence from the colony's arms: 1 with the setting off, no supply, or an owner other than the one armed. Pure.</summary>
        public static float DefenceFactor(CompSettlementLife s)
        {
            if (!LivingWorldMod.Settings.armsTrade || s.armsSupplied <= 0f || s.Settlement.Faction?.loadID != s.armsFactionId) return 1f;
            return 1f + Mathf.Min(Tuning.T.armsDefenceCap, s.armsSupplied / ((s.garrison + 10f) * Tuning.T.armsSilverPerPoint));
        }

        /// <summary>The factor for a battle at the town, which uses up a share of the supply. Writes only when the factor is above 1, so a frozen supply (setting off) stays frozen.</summary>
        internal static float UseInBattle(CompSettlementLife s)
        {
            float f = DefenceFactor(s);
            if (f > 1f) s.armsSupplied *= 1f - Tuning.T.armsBattleUse;
            return f;
        }

        /// <summary>The deal arms the town (<see cref="Notify_Deal"/>'s own conditions): what it hands over goes into use and is not for sale again. Medicine kept for the sick (<paramref name="reserved"/>) arms nobody.</summary>
        internal static bool Counts(CompSettlementLife origin, Faction traderFaction, List<(CommodityDef, float, float)> moves, float reserved)
        {
            if (!LivingWorldMod.Settings.armsTrade || SimClock.InHistory || origin is not { Active: true }
                || Buyer(origin, traderFaction) is not { } buyer || LivingWorldComponent.Instance is not { } comp
                || CountedValue(moves, reserved) < Tuning.T.armsMinValue) return false;
            var wars = new List<War>();
            QualifyingWars(comp, buyer, wars);
            return wars.Count > 0;
        }

        /// <summary>
        /// A finished deal (or gift) with a trader of <paramref name="origin"/>'s market. Counts only at war: supply on the town,
        /// the wars' ledgers, grudge and goodwill with the buyer's enemies, and the chronicle.
        /// </summary>
        public static void Notify_Deal(CompSettlementLife origin, Faction traderFaction, List<(CommodityDef, float, float)> moves, Pawn negotiator, float reserved = 0f)
        {
            if (!LivingWorldMod.Settings.armsTrade || SimClock.InHistory || origin == null || !origin.Active) return;
            Faction buyer = Buyer(origin, traderFaction);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (buyer == null || comp == null) return;
            float w = CountedValue(moves, reserved);
            if (w < Tuning.T.armsMinValue) return;
            // Call-local lists: a goodwill callback (a hostility flip) can end contracts or change relations while they are walked.
            var wars = new List<War>();
            QualifyingWars(comp, buyer, wars);
            if (wars.Count == 0) return;

            // Supply on the town.
            if (origin.armsFactionId != buyer.loadID)
            {
                origin.armsSupplied = 0f;
                origin.armsFactionId = buyer.loadID;
            }
            // The cap bounds what a sale adds: a garrison that fell (a sack) lowers it, and a supply already held above it is kept as it is.
            float cap = StoreCap(origin);
            if (origin.armsSupplied < cap) origin.armsSupplied = Mathf.Min(origin.armsSupplied + w, cap);

            // Ledgers, thresholds and both sides.
            var crossed = new List<War>();
            var newest = new List<float>();
            List<float> thresholds = Tuning.T.armsChronicleThresholds;
            foreach (War war in wars)
            {
                ArmsPairLedger born = war.id < 0 ? BindBornWar(comp, buyer, war, create: true) : null;
                bool sideA = war.factionA == buyer.loadID;
                if (sideA) war.armsA += w;
                else war.armsB += w;
                float total = sideA ? war.armsA : war.armsB;
                int n = 0;
                foreach (float t in thresholds)
                    if (t <= total) n++;
                if (n > (sideA ? war.armsNotedA : war.armsNotedB))
                {
                    if (sideA) war.armsNotedA = n;
                    else war.armsNotedB = n;
                    crossed.Add(war);
                    newest.Add(thresholds[n - 1]);
                }
                if (!war.armsBoth && war.armsA >= Tuning.T.armsBothSidesMin && war.armsB >= Tuning.T.armsBothSidesMin)
                    NoteBothSides(comp, war, buyer, origin, negotiator);
                if (born != null)
                {
                    StoreBornWar(born, war);
                    born.lastTick = SimClock.Now;
                }
            }

            // Grudge and goodwill: each distinct enemy of the colony's customer that is not yet the colony's own.
            var enemies = new List<Faction>();
            foreach (War war in wars)
            {
                Faction e = comp.FactionById(war.Other(buyer.loadID));
                if (e != null && !enemies.Contains(e) && !e.HostileTo(Faction.OfPlayer)) enemies.Add(e);
            }
            foreach (Faction e in enemies)
            {
                Diplomacy.AddGrudge(comp.ExistingStateFor(e), Faction.OfPlayer, Mathf.Min(Tuning.T.armsGrudgeMax, w * Tuning.T.armsGrudgePerSilver),
                    "LW_Grudge_ArmedEnemy".Translate(buyer.Name).Resolve());
                e.TryAffectGoodwillWith(Faction.OfPlayer, -GoodwillRequest(e, w), canSendMessage: true, canSendHostilityLetter: true,
                    reason: LWHistoryDefOf.LW_ArmedOurEnemy, lookTarget: origin.Settlement);
            }

            // One entry per deal, however many wars crossed a threshold.
            if (crossed.Count > 0)
            {
                ChronicleEventDef ce = LWChronicleDefOf.LW_ColonyArmedSide;
                var names = new List<string>();
                foreach (War war in crossed) names.Add(comp.FactionById(war.Other(buyer.loadID)).Name);
                float value = newest[0];
                foreach (float v in newest) value = Mathf.Min(value, v);
                string text = ce.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), buyer.Name.Named("BUYER"), names.ToCommaList(useAnd: true).Named("ENEMIES"),
                    Mathf.RoundToInt(value).Named("VALUE"), origin.Settlement.Label.Named("SETTLEMENT")).Resolve();
                comp.chronicle.Record(ce, text, buyer, comp.FactionById(crossed[0].Other(buyer.loadID)), origin.Settlement, involvesPlayer: true, silent: true,
                    causeId: crossed[0].chronicleId);
            }

            if (Testing.AutoTest.Active)
            {
                var grudged = new List<string>();
                foreach (Faction e in enemies) grudged.Add(e.Name);
                Log.Message($"[LivingWorld:arms] deal {origin.Settlement.Label} ({buyer.Name}): counted {w:F1} supplied {origin.armsSupplied:F1} wars {wars.Count} grudged {grudged.ToCommaList()}");
            }
        }

        /// <summary>Both sides of a war have bought the colony's arms: chronicled once per war, and a deed for the one who closed the deal.</summary>
        private static void NoteBothSides(LivingWorldComponent comp, War war, Faction buyer, CompSettlementLife origin, Pawn negotiator)
        {
            war.armsBoth = true;
            Faction enemy = comp.FactionById(war.Other(buyer.loadID));
            if (enemy == null) return;
            ChronicleEventDef ce = LWChronicleDefOf.LW_ColonyArmedBothSides;
            comp.chronicle.Record(ce, ce.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), buyer.Name.Named("A"), enemy.Name.Named("B")).Resolve(), buyer, enemy,
                origin.Settlement, involvesPlayer: true, silent: true, causeId: war.chronicleId);
            Legends.Add(negotiator, "LW_Deed_ArmedBothSides".Translate(buyer.Name, enemy.Name).Resolve());
        }

        public static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp != null) comp.lw_armsDeals = null;
            tipWars.Clear();
            tipNames.Clear();
        }

        /// <summary>Daily: a supply passes to nobody when its town changes hands, and fades (faster at peace) below the floor. Does nothing with the setting off.</summary>
        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (!LivingWorldMod.Settings.armsTrade) return;
            var qualifying = new List<War>();
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                if (s.armsSupplied <= 0f) continue;
                Faction owner = s.Settlement.Faction;
                if (owner == null || owner.loadID != s.armsFactionId)
                {
                    Spend(s);
                    continue;
                }
                bool atWar = comp.AtWar(comp.ExistingStateFor(owner));
                QualifyingWars(comp, owner, qualifying);
                atWar |= qualifying.Count > 0;
                s.armsSupplied *= Mathf.Pow(atWar ? Tuning.T.armsDecayWar : Tuning.T.armsDecayPeace, pace);
                if (s.armsSupplied < Tuning.T.armsFloor) Spend(s);
            }
        }

        private static void Spend(CompSettlementLife s)
        {
            s.armsSupplied = 0f;
            s.armsFactionId = -1;
        }

        /// <summary>The warning under the price of a weapon or medicine the player sells to a town at war, or null when nothing counts.</summary>
        public static string TooltipLines(CompSettlementLife origin, Faction traderFaction, CommodityDef c)
        {
            if (!LivingWorldMod.Settings.armsTrade || origin == null || !origin.Active || (c != LWDefOf.LW_Weapons && c != LWDefOf.LW_Medicine)) return null;
            Faction buyer = Buyer(origin, traderFaction);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (buyer == null || comp == null) return null;
            if (c == LWDefOf.LW_Medicine && Sickness.Sick(origin))
            {
                float medicine = DrugTrade.Medicine(TradeSession.deal?.AllTradeables);
                if (medicine <= Sickness.ReserveValue(origin, medicine)) return null;
            }
            QualifyingWars(comp, buyer, tipWars);
            if (tipWars.Count == 0) return null;
            string town = origin.Settlement.Label;
            tipNames.Clear();
            foreach (War war in tipWars) tipNames.Add(comp.FactionById(war.Other(buyer.loadID)).Name);
            string text = "LW_Arms_TooltipWar".Translate(town, tipNames.ToCommaList(useAnd: true));
            tipNames.Clear();
            foreach (War war in tipWars)
            {
                Faction e = comp.FactionById(war.Other(buyer.loadID));
                if (!e.HostileTo(Faction.OfPlayer)) tipNames.Add(e.Name);
            }
            text += "\n" + (tipNames.Count > 0 ? "LW_Arms_TooltipGrudge".Translate(tipNames.ToCommaList(useAnd: true)) : "LW_Arms_TooltipNoGrudge".Translate());
            float room = Mathf.Max(0f, StoreCap(origin) - (origin.armsFactionId == buyer.loadID ? origin.armsSupplied : 0f));
            text += "\n" + (room >= Tuning.T.armsMinValue
                ? "LW_Arms_TooltipRoom".Translate(town, Mathf.RoundToInt(room / 10f) * 10)
                : "LW_Arms_TooltipFull".Translate(town));
            text += "\n" + "LW_Arms_TooltipMin".Translate(Mathf.CeilToInt(Tuning.T.armsMinValue));
            if (c == LWDefOf.LW_Medicine) text += "\n" + "LW_Arms_TooltipMedicine".Translate();
            return text;
        }

        /// <summary>The settlement tab's line on the colony's arms in the town, or null (setting off, under 1 silver, or the supply is for another owner).</summary>
        public static string TabLine(CompSettlementLife s)
        {
            if (!LivingWorldMod.Settings.armsTrade || s.armsSupplied < 1f || s.Settlement.Faction?.loadID != s.armsFactionId) return null;
            return "LW_Tab_Arms".Translate(Mathf.RoundToInt(s.armsSupplied), "+" + Mathf.RoundToInt((DefenceFactor(s) - 1f) * 100f) + "%");
        }
    }
}
