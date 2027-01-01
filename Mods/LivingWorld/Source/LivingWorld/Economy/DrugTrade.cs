using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>What the colony was told of the addicts in a town.</summary>
    public enum DrugStage : byte { None, Trouble, Epidemic }

    /// <summary>
    /// Hard drugs the colony sells or gives a town hook some of its people, who work less until they recover. Only the player's own deals
    /// in the trade window count, and nothing here is random: a deal adds a number of addicts, each day takes a share of them away.
    /// With enough of them the town has an epidemic: its faction blames the colony and the town stops trading such drugs with it.
    /// Medicine the colony sells or gives there cures addicts at once. Groups that come from the town bring their share of addicts along.
    /// </summary>
    public static class DrugTrade
    {
        private static readonly Dictionary<ThingDef, float> chances = new Dictionary<ThingDef, float>();

        internal static bool On => LivingWorldMod.Settings is { drugEpidemics: true, simulateEconomy: true };

        /// <summary>The game's own chance that a first dose hooks its user. 0 for a drug that hooks only heavy users (beer) and for one that hooks everyone for life (luciferium).</summary>
        internal static float HookChance(ThingDef def)
        {
            if (def == null) return 0f;
            if (chances.TryGetValue(def, out float chance)) return chance;
            CompProperties_Drug drug = def.GetCompProperties<CompProperties_Drug>();
            bool counted = drug?.chemical?.addictionHediff != null && drug.addictiveness > 0f && drug.addictiveness < 1f && drug.minToleranceToAddict <= 0f;
            return chances[def] = counted ? drug.addictiveness : 0f;
        }

        /// <summary>Do drugs sold to this trader reach the people of the town? The same buyers as for arms: the town's own owner, not hostile to the colony.</summary>
        internal static bool Counts(CompSettlementLife town, Faction traderFaction) =>
            On && !SimClock.InHistory && town?.Active == true && ArmsTrade.Buyer(town, traderFaction) != null;

        /// <summary>Does medicine reach the people of the town? Also a gift to a hostile one: the epidemic itself can have made its faction an enemy.</summary>
        internal static bool Cures(CompSettlementLife town, Faction traderFaction) =>
            On && !SimClock.InHistory && town?.Active == true && traderFaction != null && town.Settlement.Faction == traderFaction;

        /// <summary>What the rows of a deal give the town of each counted drug; what the colony buys back counts against it. Null when no row holds one.</summary>
        internal static Dictionary<ThingDef, int> Given(List<Tradeable> rows)
        {
            Dictionary<ThingDef, int> given = null;
            if (rows == null) return null;
            foreach (Tradeable t in rows)
            {
                if (t == null || t.IsCurrency || t.CountToTransfer == 0 || HookChance(t.ThingDef) <= 0f) continue;
                given ??= new Dictionary<ThingDef, int>();
                given.TryGetValue(t.ThingDef, out int count);
                given[t.ThingDef] = count + t.CountToTransferToDestination;
            }
            return given;
        }

        // A trader may merge or repack the delivery. Keep at least the previous total of each drug,
        // never take more than the net sale, and credit only the doses actually used.
        internal static void Consume(Dictionary<ThingDef, int> given, Dictionary<Thing, int> before, List<Thing> stock)
        {
            foreach (ThingDef def in given.Keys.ToList())
            {
                if (given[def] <= 0) continue;
                int old = before.Where(pair => pair.Key.def == def).Sum(pair => pair.Value);
                var stacks = stock.Where(t => t is not Pawn && !t.Destroyed && t.def == def).Distinct().ToList();
                int left = Mathf.Min(given[def], stacks.Sum(t => t.stackCount) - old);
                given[def] = 0;
                foreach (Thing item in stacks)
                {
                    if (left <= 0) break;
                    before.TryGetValue(item, out int kept);
                    int take = Mathf.Min(left, item.stackCount - kept);
                    if (take <= 0) continue;
                    item.SplitOff(take).Destroy();
                    given[def] += take;
                    left -= take;
                }
            }
        }

        /// <summary>The market value of the medicine the rows of a deal give the town; what the colony buys back counts against it.</summary>
        internal static float Medicine(List<Tradeable> rows)
        {
            float value = 0f;
            if (rows != null)
                foreach (Tradeable t in rows)
                    if (t != null && !t.IsCurrency && t.CountToTransfer != 0 && Commodities.Of(t.ThingDef) == LWDefOf.LW_Medicine && t.AnyThing is Thing item)
                        value += item.MarketValue * t.CountToTransferToDestination;
            return Mathf.Max(0f, value);
        }

        /// <summary>The people so many doses would hook in a town where nobody is hooked yet.</summary>
        private static float Hooks(Dictionary<ThingDef, int> given)
        {
            float hooks = 0f;
            if (given != null)
                foreach (KeyValuePair<ThingDef, int> drug in given) hooks += Mathf.Max(0, drug.Value) * HookChance(drug.Key);
            return hooks;
        }

        internal readonly record struct Outcome(float Added, float Cured, float Total, int Count, bool StartsBan,
            float Opening, double Exposure);

        // Apply saturation to all doses since recovery, then deduct only actual cures. Spare medicine
        // does not prevent later addictions. Plague treatment has already been set aside.
        internal static Outcome Project(CompSettlementLife s, Dictionary<ThingDef, int> given, float medicine)
        {
            float opening = s.drugExposure > 0 || s.drugCured > 0f ? s.drugOpening : s.hooked;
            double exposure = s.drugExposure + Hooks(given);
            float most = Tuning.T.drugShareMax * s.population;
            float Cases(double doses) => opening >= most ? 0f : Mathf.Min((float)doses * (1f - opening / most), most - opening);
            float cases = Cases(exposure);
            float added = cases - Cases(s.drugExposure);
            float before = Mathf.Max(0f, opening + cases - s.drugCured);
            float cured = Mathf.Min(before, medicine / Tuning.T.drugCureSilver);
            float total = before - cured;
            int count = Mathf.RoundToInt(total);
            return new(added, cured, total, count, added > cured && !Epidemic(s) && count >= EpidemicAt(s), opening, exposure);
        }

        internal static void ResetDay(CompSettlementLife s) => (s.drugOpening, s.drugExposure, s.drugCured) = (0f, 0d, 0f);

        /// <summary>The share of the town's people who are hooked, 0 to <c>drugShareMax</c>: every effect follows it.</summary>
        internal static float Share(CompSettlementLife s) =>
            s.hooked <= 0f || !On ? 0f : Mathf.Clamp(s.hooked / Mathf.Max(1f, s.population), 0f, Tuning.T.drugShareMax);

        /// <summary>The multiple on everything the town makes except medicine: an epidemic must not raise the price of its own cure. Exactly 1 with no addict.</summary>
        public static float WorkFactor(CompSettlementLife s) => 1f - Tuning.T.drugWorkLoss * Share(s);

        internal static int Addicts(CompSettlementLife s) => Mathf.RoundToInt(s.hooked);

        /// <summary>The number of addicts at which a town of this size shows drug trouble.</summary>
        internal static int TroubleAt(CompSettlementLife s) =>
            Mathf.Max(Tuning.T.drugTroubleMin, Mathf.RoundToInt(Tuning.T.drugTroubleShare * s.population));

        /// <summary>The number of addicts at which the epidemic begins.</summary>
        internal static int EpidemicAt(CompSettlementLife s) =>
            Mathf.Max(Tuning.T.drugEpidemicMin, Mathf.RoundToInt(Tuning.T.drugEpidemicShare * s.population));

        /// <summary>Can the town ever have that many addicts? A hamlet is too small for an epidemic.</summary>
        private static bool CanReach(CompSettlementLife s, int addicts) => Mathf.RoundToInt(Tuning.T.drugShareMax * s.population) >= addicts;

        /// <summary>From the letter until the epidemic is over. The town trades no counted drug with the colony then.</summary>
        internal static bool Epidemic(CompSettlementLife s) => s != null && s.hookedTold == DrugStage.Epidemic && On;

        internal static bool Banned(CompSettlementLife town, ThingDef item) =>
            Epidemic(town) && HookChance(item) > 0f;

        /// <summary>The addicts' term of the town's unrest target.</summary>
        public static float UnrestTerm(CompSettlementLife s) => Mathf.Min(Tuning.T.drugUnrestMax, Tuning.T.drugUnrest * Share(s));

        /// <summary>The multiple on the garrison a town with an epidemic keeps. Exactly 1 without one.</summary>
        public static float GarrisonFactor(CompSettlementLife s) => Epidemic(s) ? 1f - Tuning.T.drugGuardLoss * Share(s) : 1f;

        /// <summary>What an epidemic takes from the town's prosperity target.</summary>
        public static float ProsperityLoss(CompSettlementLife s) => Epidemic(s) ? Tuning.T.drugProsperityLoss * Share(s) : 0f;

        /// <summary>The units of drugs a day the addicts of an epidemic use on top of what everyone uses; 0 for any other good.</summary>
        internal static float Demand(CompSettlementLife s, CommodityDef c) =>
            c == LWDefOf.LW_Drugs && Epidemic(s) ? Tuning.T.drugDemand * Share(s) * s.population : 0f;

        /// <summary>Days until the epidemic is over when nobody new is hooked, at the pace the world runs now.</summary>
        internal static int DaysLeft(CompSettlementLife s)
        {
            float share = Share(s), over = Tuning.T.drugOverShare;
            if (share <= over) return 1;
            float perDay = -Mathf.Log(1f - 1f / Tuning.T.drugRecoveryDays) * Mathf.Max(0.05f, LivingWorldMod.Settings.pace);
            return Mathf.Max(1, Mathf.CeilToInt(Mathf.Log(share / over) / perDay));
        }

        /// <summary>The goodwill to ask of vanilla: few enough that the loss itself (vanilla adds up to a quarter) stays within <c>drugGoodwill</c>.</summary>
        private static int GoodwillRequest(Faction f) => GoodwillRequest(f, Tuning.T.drugGoodwill);

        internal static int GoodwillRequest(Faction f, int most)
        {
            int ask = most;
            while (ask > 1 && -f.CalculateAdjustedGoodwillChange(Faction.OfPlayer, -ask) > most) ask--;
            return ask;
        }

        /// <summary>The goodwill the colony loses with the faction when the epidemic begins; 0 when it cannot change now.</summary>
        internal static int GoodwillLoss(Faction f)
        {
            Faction player = Faction.OfPlayer;
            int ask = GoodwillRequest(f);
            if (!f.CanChangeGoodwillFor(player, -ask)) return 0;
            int after = Mathf.Clamp(f.BaseGoodwillWith(player) + f.CalculateAdjustedGoodwillChange(player, -ask), -100, 100);
            return Mathf.Max(0, f.PlayerGoodwill - Mathf.Min(after, Find.GoodwillSituationManager.GetMaxGoodwill(f)));
        }

        /// <summary>A finished deal or gift: its counted drugs hook people of the town, its medicine cures them.</summary>
        internal static void Notify_Deal(CompSettlementLife s, Dictionary<ThingDef, int> given, float medicine = 0f)
        {
            if (!On || SimClock.InHistory || s?.Active != true) return;
            Outcome result = Project(s, given, medicine);
            float added = result.Added, cured = result.Cured;
            if (added <= 0f && cured <= 0f) return;
            if (added > 0f) NoteChemical(s, given, added);
            s.drugOpening = result.Opening;
            s.drugExposure = result.Exposure;
            s.drugCured += cured;
            s.hooked = result.Total;
            if (s.hooked <= 0f) s.hookedOn = null;
            if (Testing.AutoTest.Active) Log.Message($"[LivingWorld:drugs] deal {s.Settlement.Label}: +{added:F2} addicts, {cured:F2} cured, {s.hooked:F2} of {s.population:F0}");
            if (added <= cured) return;
            int addicts = result.Count;
            if (result.StartsBan) Begin(s);
            else if (s.hookedTold == DrugStage.None && addicts >= TroubleAt(s))
            {
                s.hookedTold = DrugStage.Trouble;
                MessageLines.Send("LW_Drug_TroubleMsg".Translate(Faction.OfPlayer.Name.Named("COLONY"), s.Settlement.Label.Named("TOWN"), addicts.Named("ADDICTS")).Resolve(),
                    s.Settlement, MessageTypeDefOf.NegativeEvent);
            }
        }

        /// <summary>The town is hooked on the chemical that hooked most: another one takes its place when a single deal hooks more people on it than the town had addicts.</summary>
        private static void NoteChemical(CompSettlementLife s, Dictionary<ThingDef, int> given, float added)
        {
            ChemicalDef main = null;
            float most = 0f;
            foreach (ChemicalDef chemical in given.Keys.Select(ChemicalOf).Distinct())
            {
                float hooks = Hooks(given.Where(d => ChemicalOf(d.Key) == chemical).ToDictionary(d => d.Key, d => d.Value));
                if (hooks > most) (main, most) = (chemical, hooks);
            }
            if (main != null && (s.hookedOn == null || added * most / Hooks(given) > s.hooked)) s.hookedOn = main.defName;
        }

        private static ChemicalDef ChemicalOf(ThingDef drug) => drug.GetCompProperties<CompProperties_Drug>().chemical;

        /// <summary>Vanilla picks the trader after the lord is made. Wait for the end of the arrival in this world.</summary>
        internal static void Notify_GroupArrived(Lord lord, IncidentContext ctx)
        {
            if (!On || LivingWorldComponent.Instance is not { } comp || ctx.drugPending) return;
            ctx.drugPending = true;
            comp.drugArrivals.Add((lord, ctx));
        }

        /// <summary>Every tick: the groups whose arrival is over get their addicts.</summary>
        internal static void Tick(LivingWorldComponent comp)
        {
            var arrivals = comp.drugArrivals;
            if (arrivals.Count == 0) return;
            foreach (var (lord, ctx) in arrivals)
                try
                {
                    ctx.drugPending = false;
                    if (comp.contexts.Contains(ctx)) HookArrivals(lord, ctx);
                }
                catch (Exception e) { LWLog.ErrorOnce("addicts among arrivals: " + e, 0x4c57a207); }
            arrivals.Clear();
        }

        /// <summary>How many of a group from the town are addicts: the town's share, and at least one in an epidemic.</summary>
        internal static int AddictsAmong(CompSettlementLife s, int people) => Mathf.Max(Epidemic(s) ? 1 : 0, Mathf.RoundToInt(people * Share(s)));

        /// <summary>Gives a group from a hooked town its addicts, with the game's own addiction. A raid the bridge did not send only guesses its town: nobody there.</summary>
        internal static void HookArrivals(Lord lord, IncidentContext ctx)
        {
            if (!On || ctx.kind == ContextKind.Raid && ctx.partyId < 0) return;
            CompSettlementLife town = (LivingWorldComponent.WorldObjectById(ctx.originId) as Settlement)?.GetComponent<CompSettlementLife>();
            if (town?.Active != true || town.hooked <= 0f || town.hookedOn == null) return;
            ChemicalDef chemical = DefDatabase<ChemicalDef>.GetNamedSilentFail(town.hookedOn);
            if (chemical?.addictionHediff == null) return;
            // Slaves for sale are not from the town.
            List<Pawn> people = lord.ownedPawns.Where(p => p.RaceProps.Humanlike && !p.Dead && p.kindDef != PawnKindDefOf.Slave).ToList();
            int left = AddictsAmong(town, people.Count) - people.Count(p => p.health.hediffSet.HasHediff(chemical.addictionHediff));
            foreach (Pawn p in people)
            {
                if (left <= 0) break;
                if (p.health.hediffSet.HasHediff(chemical.addictionHediff) || !CanBeHooked(p, chemical) || Known(p)) continue;
                p.health.AddHediff(chemical.addictionHediff);
                left--;
            }
        }

        /// <summary>The game's own conditions for an addicted newcomer.</summary>
        private static bool CanBeHooked(Pawn p, ChemicalDef chemical) =>
            p.RaceProps.IsFlesh && p.DevelopmentalStage.Adult() && !p.IsTeetotaler() && (p.genes == null || p.genes.AddictionChanceFactor(chemical) > 0f);

        /// <summary>The trader, and anyone the player may know: a figure, a ruler, a quest's person, a former colonist, a colonist's relative.</summary>
        internal static bool Known(Pawn p) =>
            p.TraderKind != null || p.kindDef.trader || p.mindState?.wantsToTradeWithColony == true || p.Faction?.leader == p || Figures.Of(p) != null
            || Invitations.QuestReserved(p) || PawnUtility.EverBeenColonistOrTameAnimal(p) || PawnRelationUtility.GetMostImportantColonyRelative(p) != null;

        /// <summary>The epidemic is known: the one letter, and once what it costs the colony.</summary>
        private static void Begin(CompSettlementLife s)
        {
            s.hookedTold = DrugStage.Epidemic;
            Settlement town = s.Settlement;
            Faction faction = town.Faction, player = Faction.OfPlayer;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int loss = GoodwillLoss(faction);
            string text = "LW_Drug_EpidemicText".Translate(Addicts(s).Named("ADDICTS"), Mathf.RoundToInt(s.population).Named("POP"), town.Label.Named("TOWN"),
                faction.NameColored.Named("FACTION")).Resolve();
            if (loss > 0) text += " " + "LW_Drug_Goodwill".Translate(faction.NameColored.Named("FACTION"), loss.Named("GOODWILL")).Resolve();
            text += "\n\n" + "LW_Drug_EpidemicBan".Translate(town.Label.Named("TOWN"), CountLabel.Days(DaysLeft(s)).Named("DAYS"),
                Tuning.T.drugCureSilver.Named("SILVER")).Resolve();
            Find.LetterStack.ReceiveLetter("LW_Drug_EpidemicLabel".Translate(town.Label.Named("TOWN")), text, LetterDefOf.NegativeEvent, town, faction);
            Diplomacy.AddGrudge(comp.ExistingStateFor(faction), player, Tuning.T.drugGrudge, "LW_Grudge_Drugs".Translate(town.Label).Resolve());
            faction.TryAffectGoodwillWith(player, -GoodwillRequest(faction), canSendMessage: false, canSendHostilityLetter: true,
                reason: LWHistoryDefOf.LW_HookedOurTown, lookTarget: town);
            ChronicleEventDef def = LWChronicleDefOf.LW_DrugEpidemic;
            comp.chronicle.Record(def, def.text.Formatted(town.Label.Named("SETTLEMENT"), faction.Name.Named("FACTION"), player.Name.Named("COLONY")).Resolve(),
                faction, null, town, involvesPlayer: true, silent: true);
            Roots.Notify(town, HomeNews.Hooked);
        }

        private static void End(CompSettlementLife s)
        {
            Settlement town = s.Settlement;
            ChronicleEventDef def = LWChronicleDefOf.LW_DrugEpidemicOver;
            LivingWorldComponent.Instance.chronicle.Record(def, def.text.Formatted(town.Label.Named("SETTLEMENT"), Faction.OfPlayer.Name.Named("COLONY")).Resolve(),
                town.Faction, null, town, involvesPlayer: true, silent: true);
            string text = "LW_Drug_OverMsg".Translate(town.Label.Named("TOWN")).Resolve();
            if (!town.Faction.HostileTo(Faction.OfPlayer)) text += " " + "LW_Drug_OverTrade".Translate().Resolve();
            MessageLines.Send(text, town, MessageTypeDefOf.PositiveEvent);
        }

        /// <summary>Daily: some addicts recover, and an epidemic with few left is over. Does nothing with the setting off.</summary>
        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            bool on = On;
            float kept = on ? Mathf.Pow(1f - 1f / Tuning.T.drugRecoveryDays, pace) : 1f;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                ResetDay(s);
                if (!on || s.hooked <= 0f && s.hookedTold == DrugStage.None || !s.Active) continue;
                s.hooked = Mathf.Min(s.hooked * kept, Tuning.T.drugShareMax * s.population);
                if (s.hooked < 0.1f) (s.hooked, s.hookedOn) = (0f, null);
                if (s.hookedTold == DrugStage.None || s.hooked >= Tuning.T.drugOverShare * s.population) continue;
                bool epidemic = s.hookedTold == DrugStage.Epidemic;
                s.hookedTold = DrugStage.None;
                if (epidemic) End(s);
            }
        }

        public static void Notify_PreparedForRemoval()
        {
            if (LivingWorldComponent.Instance is { } comp)
            {
                foreach (var ctx in comp.contexts) ctx.drugPending = false;
                comp.drugArrivals.Clear();
            }
            foreach (Settlement town in Find.WorldObjects.Settlements)
                if (town.GetComponent<CompSettlementLife>() is { } life)
                {
                    ResetDay(life);
                    (life.hooked, life.hookedTold, life.hookedOn) = (0f, DrugStage.None, null);
                }
        }

        private static string AddictsText(int count) => count == 0 ? "LW_Drug_Addicts_None".Translate().Resolve() : CountLabel.Of("LW_Drug_Addicts", count);

        private static int Percent(float share) => Mathf.RoundToInt(share * 100f);

        private static string DealLine(Outcome result, float medicine)
        {
            string line = "LW_Drug_TipDeal".Translate(AddictsText(result.Count).Named("TOTAL")).Resolve();
            if (result.StartsBan) line += " " + "LW_Drug_TipBan".Translate().Resolve();
            if (medicine <= 0f) return line;
            int cured = Mathf.RoundToInt(result.Cured);
            return line + " " + (cured > 0 ? "LW_Drug_TipCureDeal".Translate(AddictsText(cured).Named("CURED")) : "LW_Drug_TipCureDealFew".Translate()).Resolve();
        }

        public static string TooltipLines(CompSettlementLife s, Faction traderFaction, ThingDef def)
        {
            bool remedy = Commodities.Of(def) == LWDefOf.LW_Medicine;
            float chance = HookChance(def);
            bool counts = Counts(s, traderFaction);
            if (remedy ? !Cures(s, traderFaction) : chance <= 0f || !counts) return null;
            var rows = TradeSession.deal?.AllTradeables;
            var given = counts ? Given(rows) : null;
            float medicine = Medicine(rows);
            medicine -= Sickness.ReserveValue(s, medicine);
            Outcome result = Project(s, given, medicine);
            if (remedy)
            {
                if (Addicts(s) == 0 && result.Added == 0f) return null;
                string cure = "LW_Drug_TipCure".Translate(s.Settlement.Label.Named("TOWN"), AddictsText(Addicts(s)).Named("ADDICTS"), Tuning.T.drugCureSilver.Named("SILVER")).Resolve();
                if (medicine > 0f) return cure + "\n" + DealLine(result, medicine);
                return Sickness.Sick(s) && Medicine(rows) > 0f ? null : cure;
            }
            string text = "LW_Drug_Tip".Translate(def.label.CapitalizeFirst().Named("DRUG"), Mathf.RoundToInt(1f / chance).Named("N"), s.Settlement.Label.Named("TOWN"),
                Mathf.RoundToInt(s.population).Named("POP"), AddictsText(Addicts(s)).Named("ADDICTS")).Resolve();
            if (Hooks(given) > 0f) text += "\n" + DealLine(result, medicine);
            if (!CanReach(s, TroubleAt(s))) return text;
            text += "\n" + "LW_Drug_TipTrouble".Translate(TroubleAt(s).Named("LOW")).Resolve();
            if (!CanReach(s, EpidemicAt(s))) return text;
            text += " " + "LW_Drug_TipEpidemic".Translate(EpidemicAt(s).Named("HIGH"), s.Settlement.Label.Named("TOWN")).Resolve();
            int loss = GoodwillLoss(traderFaction);
            return loss > 0 ? text + " " + "LW_Drug_Goodwill".Translate(traderFaction.Name.Named("FACTION"), loss.Named("GOODWILL")).Resolve() : text;
        }

        /// <summary>The settlement tab's line on the town's addicts, or null under the trouble mark.</summary>
        public static string TabLine(CompSettlementLife s)
        {
            if (Epidemic(s))
                return "LW_Tab_DrugEpidemic".Translate(AddictsText(Addicts(s)).Named("ADDICTS"), Percent(Share(s)).Named("PCT"), Percent(1f - WorkFactor(s)).Named("WORK"),
                    Percent(1f - GarrisonFactor(s)).Named("GUARDS"), CountLabel.Days(DaysLeft(s)).Named("DAYS")).Resolve();
            if (!On || Addicts(s) < TroubleAt(s)) return null;
            return "LW_Tab_DrugTrouble".Translate(AddictsText(Addicts(s)).Named("ADDICTS"), Percent(Share(s)).Named("PCT"), Percent(1f - WorkFactor(s)).Named("WORK")).Resolve();
        }
    }

    // The game greys a row its trader will not trade, in sales, purchases and gifts alike.
    [HarmonyPatch(typeof(Tradeable), nameof(Tradeable.TraderWillTrade), MethodType.Getter)]
    public static class Patch_Tradeable_TraderWillTrade
    {
        public static void Postfix(Tradeable __instance, ref bool __result)
        {
            if (!__result || !(DrugTrade.On || Sickness.Any || GreyOutbreak.Any)) return;
            try
            {
                bool drug = DrugTrade.On && DrugTrade.HookChance(__instance.ThingDef) > 0f;
                bool food = GreyOutbreak.Any && !__instance.IsCurrency && Commodities.Of(__instance.ThingDef) == LWDefOf.LW_Food;
                if (!Sickness.Any && !drug && !food) return;
                var origin = TradeListOrigin.ForRow();
                if (Sickness.Any && Sickness.Shut(origin) && !Sickness.Allowed(__instance)) __result = false;
                else if (DrugTrade.Banned(origin, __instance.ThingDef)) __result = false;
                else if (food)
                {
                    // A shared row must stay editable so the player can buy or undo a sale.
                    var action = !TradeSession.giftMode && __instance.CountHeldBy(Transactor.Trader) > 0
                        ? TradeAction.PlayerBuys : TradeAction.PlayerSells;
                    if (GreyOutbreak.Banned(origin, LWDefOf.LW_Food, action)) __result = false;
                }
            }
            catch (Exception e) { LWLog.ErrorOnce("drug ban: " + e, 0x4c57a206); }
        }
    }
}
