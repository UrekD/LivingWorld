using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Choose a side in a war (specs/v22.md, part C, slice C1). The declaration's letter offers the colony a side when both peoples
    /// are at peace with it and each has a town within reach; the choice says its price before the click. One war, one side: goodwill
    /// and a grudge at once, and until the war ends the enemy's merchants stay away and its towns are shut to the colony's caravans
    /// (the user's decision of 29 Dec). The colony can step back on the Wars page, at a price. A player who never chooses sees the
    /// same world: nothing here draws from Rand, and nothing changes unless the choice is made.
    /// </summary>
    public static class Sides
    {
        /// <summary>Vanilla turns a people hostile at this goodwill (DiplomacyTuning): the ask says so before the click.</summary>
        private const int HostileAt = -75;
        /// <summary>Tests widen the reach to the whole planet.</summary>
        internal static float? TestRange;

        private static bool Live(out LivingWorldComponent comp)
        {
            comp = LivingWorldComponent.Instance;
            // While the save is prepared for removal nothing is shut any more: a requested caravan on the road goes back to vanilla's queue.
            return comp != null && !comp.preparedForRemoval && !LivingWorldMod.PreparingForRemoval && !SimClock.InHistory;
        }

        /// <summary>The colony stands on a side of this war now: the war runs and the colony has not stepped back.</summary>
        public static bool Standing(War w) => w is { Active: true, playerSide: >= 0, playerSideUntil: < 0 };

        /// <summary>The war the colony stands in now, or null.</summary>
        public static War Current(LivingWorldComponent comp)
        {
            if (comp?.wars == null) return null;
            foreach (War w in comp.wars)
                if (Standing(w)) return w;
            return null;
        }

        /// <summary>The faction the colony stands against now, or null.</summary>
        public static Faction Enemy(LivingWorldComponent comp) => Current(comp) is War w ? comp.FactionById(w.Other(w.playerSide)) : null;

        /// <summary>The faction's merchants stay away and its towns are shut: the colony stands against it in a running war.</summary>
        public static bool ShutTo(Faction f) =>
            f != null && !f.IsPlayer && Live(out LivingWorldComponent comp) && Current(comp) is War w && w.Other(w.playerSide) == f.loadID;

        internal static string SideName(War w) => (w.playerSide == w.factionA ? w.nameA : w.nameB) ?? "?";

        /// <summary>
        /// The declaration offers a choice: a running war of the simulation (not ancient, not called for by the colony, not joined for an
        /// ally), no side taken in any war, both peoples diplomatic, at peace with the colony and not its clients, their goodwill free to move
        /// (no quest holds it), each with a town within reach of a home. Reads only, no draw.
        /// </summary>
        public static bool Qualifies(LivingWorldComponent comp, War w)
        {
            if (w == null || !w.Active || w.ancient || w.causeKind is WarCauseKind.PlayerCall or WarCauseKind.Alliance || comp == null || Current(comp) != null) return false;
            return Reachable(comp, comp.FactionById(w.factionA)) && Reachable(comp, comp.FactionById(w.factionB));
        }

        private static bool Reachable(LivingWorldComponent comp, Faction f)
        {
            if (!Diplomacy.Diplomatic(f) || f.HostileTo(Faction.OfPlayer) || Tributaries.IsClient(f) || !f.CanChangeGoodwillFor(Faction.OfPlayer, 1)) return false;
            FactionState state = comp.ExistingStateFor(f);
            if (state == null) return false;
            foreach (Map map in Find.Maps)
            {
                if (!Neighbourhood.OnSurface(map)) continue;
                float range = TestRange ?? Neighbourhood.RadiusNoStore(map.Tile, Neighbours.Range);
                if (Locality.Nearest(state, map.Tile, range, out _) != null) return true;
            }
            return false;
        }

        /// <summary>The war a declaration entry tells of: the running war of the pair that carries the entry, or the one being started (its id is set after the letter went).</summary>
        private static War WarOf(LivingWorldComponent comp, ChronicleEntry e)
        {
            if (e == null || e.def != LWChronicleDefOf.LW_WarDeclared) return null;
            War found = null;
            foreach (War w in comp.wars)
                if (w.Active && !w.ancient && w.Between(e.factionA, e.factionB) && (w.chronicleId == e.id || w.chronicleId < 0)) found = w;
            return found;
        }

        /// <summary>A declaration that offers a choice gets a letter of its own under every policy but Off: the choice needs a letter to sit on.</summary>
        internal static bool WantsOwnLetter(ChronicleEntry e) =>
            Live(out LivingWorldComponent comp) && WarOf(comp, e) is War w && Qualifies(comp, w);

        /// <summary>The declaration's own letter was sent: it carries the choice while the war qualifies.</summary>
        internal static void Notify_Letter(ChronicleEntry e, Letter letter)
        {
            if (letter == null || !Live(out LivingWorldComponent comp)) return;
            War w = WarOf(comp, e);
            if (w != null && Qualifies(comp, w)) w.sideLetterId = letter.ID;
        }

        /// <summary>The two choices of a declaration letter that still offers them, else null.</summary>
        internal static IEnumerable<DiaOption> Options(StandardLetter letter)
        {
            if (letter == null || letter.ArchivedOnly || !Live(out LivingWorldComponent comp)) return null;
            War war = null;
            foreach (War w in comp.wars)
                if (w.sideLetterId == letter.ID) { war = w; break; }
            if (war == null || war.playerSide >= 0 || !Qualifies(comp, war)) return null;
            Faction a = comp.FactionById(war.factionA), b = comp.FactionById(war.factionB);
            return new[] { Option(comp, war, a, b, letter), Option(comp, war, b, a, letter) };
        }

        private static DiaOption Option(LivingWorldComponent comp, War w, Faction side, Faction enemy, StandardLetter letter)
        {
            var node = new DiaNode(AskText(side, enemy));
            var yes = new DiaOption("LW_Sides_Stand".Translate(side.Name)) { resolveTree = true };
            yes.action = () =>
            {
                if (!Take(comp, w, side)) return;
                if (Find.LetterStack.LettersListForReading.Contains(letter)) Find.LetterStack.RemoveLetter(letter); // the ask is answered; the declaration stays in the archive
            };
            node.options.Add(yes);
            var back = new DiaOption("LW_Sides_Back".Translate()) { resolveTree = true };
            back.action = () => { if (!letter.ArchivedOnly || Find.Archive.Contains(letter)) letter.OpenLetter(); };
            node.options.Add(back);
            return new DiaOption("LW_Sides_Stand".Translate(side.Name)) { link = node };
        }

        /// <summary>The goodwill the people would have with the colony after the change, as the game applies it: none while a quest holds it, else pulled toward the people's natural goodwill by a quarter of the gap, clamped, and capped by the situation (a client, an ideoligion).</summary>
        internal static int After(Faction f, int change)
        {
            Faction player = Faction.OfPlayer;
            if (!f.CanChangeGoodwillFor(player, change)) return f.PlayerGoodwill;
            int after = Mathf.Clamp(f.BaseGoodwillWith(player) + f.CalculateAdjustedGoodwillChange(player, change), -100, 100);
            return Mathf.Min(after, Find.GoodwillSituationManager.GetMaxGoodwill(f));
        }

        /// <summary>", hostile" when the people are hostile at this goodwill: they turn at <see cref="HostileAt"/>, and back only at 0.</summary>
        private static string HostileText(Faction f, int after) =>
            f != null && after <= (f.HostileTo(Faction.OfPlayer) ? -1 : HostileAt) ? "LW_Sides_AskHostile".Translate().Resolve() : "";

        /// <summary>What the choice costs and brings, said before the click, from the numbers of the moment.</summary>
        internal static string AskText(Faction side, Faction enemy)
        {
            LivingWorldTuningDef t = Tuning.T;
            int sideAfter = After(side, t.sideGoodwill);
            int enemyAfter = After(enemy, -t.sideEnemyGoodwill);
            return "LW_Sides_Ask".Translate(side.Name.Named("SIDE"), enemy.Name.Named("ENEMY"), (sideAfter - side.PlayerGoodwill).Named("GAIN"), sideAfter.Named("SIDEAFTER"),
                (enemy.PlayerGoodwill - enemyAfter).Named("LOSS"), enemyAfter.Named("ENEMYAFTER"), Why.GrudgeWord(t.sideGrudge).Named("GRUDGE"), HostileText(enemy, enemyAfter).Named("HOSTILE"),
                t.sideBackGoodwill.Named("BACK"), Why.GrudgeWord(t.sideBackGrudge).Named("BACKGRUDGE")).Resolve();
        }

        /// <summary>
        /// The colony takes the side: goodwill both ways, the enemy's grudge, the chronicle entry with the declaration as its cause
        /// (the Why? of every consequence), and the enemy's answer when the loss made it hostile: one war raid through Revenge, so it
        /// counts against the cap like any vendetta. False when the war does not offer the choice (any more).
        /// </summary>
        public static bool Take(LivingWorldComponent comp, War w, Faction side)
        {
            if (!Live(out _) || w == null || side == null || w.playerSide >= 0 || !w.Involves(side.loadID) || !Qualifies(comp, w)) return false;
            Faction enemy = comp.FactionById(w.Other(side.loadID));
            if (enemy == null) return false;
            LivingWorldTuningDef t = Tuning.T;
            w.playerSide = side.loadID;
            w.playerSideSince = SimClock.Now;
            w.playerSideUntil = -1;
            w.sideLetterId = -1;
            side.TryAffectGoodwillWith(Faction.OfPlayer, t.sideGoodwill, canSendMessage: true, canSendHostilityLetter: true, LWHistoryDefOf.LW_TookOurSide);
            enemy.TryAffectGoodwillWith(Faction.OfPlayer, -t.sideEnemyGoodwill, canSendMessage: true, canSendHostilityLetter: true, LWHistoryDefOf.LW_TookEnemySide);
            Diplomacy.AddGrudge(comp.StateFor(enemy), Faction.OfPlayer, t.sideGrudge, "LW_Grudge_TookSide".Translate(side.Name).Resolve());
            ChronicleEntry e = null;
            if (comp.HasIds(1))
            {
                ChronicleEventDef def = LWChronicleDefOf.LW_PlayerTookSide;
                e = comp.chronicle.Record(def, def.text.Formatted(side.Name.Named("SIDE"), enemy.Name.Named("ENEMY")).Resolve(), side, enemy,
                    involvesPlayer: true, silent: true, causeId: w.chronicleId);
                // The Why? of this entry is the declaration it points at: nothing else was decided on.
                Why.Begin().Add(WhyKind.Cause, w.chronicleId).Commit(e);
            }
            if (enemy.HostileTo(Faction.OfPlayer) && comp.ExistingStateFor(enemy) is FactionState es && Neighbourhood.Home is Map home)
                Revenge.Schedule(enemy, Locality.Nearest(es, home.Tile, float.PositiveInfinity, out _)?.Settlement.ID ?? -1, e?.id ?? w.chronicleId);
            MessageLines.Send("LW_Sides_Taken".Translate(side.Name, enemy.Name).Resolve(), MessageTypeDefOf.NeutralEvent);
            return true;
        }

        /// <summary>The colony steps back before the end: the side it leaves loses goodwill and holds a grudge; the enemy keeps its grudge, but its towns open again.</summary>
        public static bool StepBack(LivingWorldComponent comp, War w)
        {
            if (!Live(out _) || !Standing(w)) return false;
            Faction side = comp.FactionById(w.playerSide), enemy = comp.FactionById(w.Other(w.playerSide));
            LivingWorldTuningDef t = Tuning.T;
            w.playerSideUntil = SimClock.Now;
            CallOffRaid(comp, w);
            if (side != null)
            {
                side.TryAffectGoodwillWith(Faction.OfPlayer, -t.sideBackGoodwill, canSendMessage: true, canSendHostilityLetter: true, LWHistoryDefOf.LW_LeftOurSide);
                Diplomacy.AddGrudge(comp.StateFor(side), Faction.OfPlayer, t.sideBackGrudge, "LW_Grudge_LeftSide".Translate().Resolve());
            }
            if (comp.HasIds(1))
            {
                ChronicleEventDef def = LWChronicleDefOf.LW_PlayerSteppedBack;
                ChronicleEntry took = comp.chronicle.entries.FindLast(x => x.causeId == w.chronicleId && x.def == LWChronicleDefOf.LW_PlayerTookSide);
                ChronicleEntry e = comp.chronicle.Record(def, def.text.Formatted(SideName(w).Named("SIDE"), (enemy?.Name ?? w.nameB).Named("ENEMY")).Resolve(), side, enemy,
                    involvesPlayer: true, silent: true, causeId: w.chronicleId);
                WhyDraft why = Why.Begin().Add(WhyKind.Cause, w.chronicleId);
                if (took != null) why.Add(WhyKind.Cause, took.id);
                why.Commit(e);
            }
            MessageLines.Send("LW_Sides_SteppedBack".Translate(SideName(w)).Resolve(), MessageTypeDefOf.NeutralEvent);
            return true;
        }

        /// <summary>
        /// The answer the choice called for has no reason any more (the colony stepped back, or the war is over): the enemy's raid that has not
        /// set out is called off. A band on the road marches on, and a vendetta with another cause (a feud, a rescue, a killing) stays.
        /// </summary>
        internal static void CallOffRaid(LivingWorldComponent comp, War w)
        {
            if (comp == null || w.playerSide < 0 || w.chronicleId < 0) return;
            int enemy = w.Other(w.playerSide);
            var causes = new HashSet<int> { w.chronicleId }; // the declaration itself, when the choice got no entry of its own
            foreach (ChronicleEntry e in comp.chronicle.entries)
                if (e.causeId == w.chronicleId && e.def == LWChronicleDefOf.LW_PlayerTookSide) causes.Add(e.id);
            foreach (int cause in causes) Revenge.CancelCause(comp, enemy, cause);
        }

        /// <summary>The step-back dialog of the Wars page: the price, then the step.</summary>
        internal static void AskStepBack(LivingWorldComponent comp, War w)
        {
            if (!Standing(w)) return;
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(StepBackText(comp, w), () => StepBack(comp, w)));
        }

        /// <summary>What the step back costs, from the numbers of the moment, and whether the enemy's towns open with it (a hostile people's stay shut until there is peace with it).</summary>
        internal static string StepBackText(LivingWorldComponent comp, War w)
        {
            LivingWorldTuningDef t = Tuning.T;
            Faction side = comp.FactionById(w.playerSide), enemy = comp.FactionById(w.Other(w.playerSide));
            int now = side?.PlayerGoodwill ?? 0, after = side == null ? 0 : After(side, -t.sideBackGoodwill);
            string towns = (enemy?.HostileTo(Faction.OfPlayer) == true ? "LW_Sides_StepBackHostile" : "LW_Sides_StepBackOpen").Translate((enemy?.Name ?? "?").Named("ENEMY")).Resolve();
            return "LW_Sides_StepBackAsk".Translate(SideName(w).Named("SIDE"), (now - after).Named("BACK"), after.Named("BACKAFTER"), HostileText(side, after).Named("HOSTILE"),
                Why.GrudgeWord(t.sideBackGrudge).Named("BACKGRUDGE"), towns.Named("TOWNS")).Resolve();
        }

        /// <summary>The war row's line on the colony's side, or null.</summary>
        internal static string RowText(War w)
        {
            if (w == null || w.playerSide < 0) return null;
            if (w.playerSideUntil >= 0) return "LW_Sides_RowUntil".Translate(SideName(w), FactionProfile.DateAt(w.playerSideUntil)).Resolve();
            return (w.Active ? "LW_Sides_Row" : "LW_Sides_RowEnded").Translate(SideName(w)).Resolve();
        }

        /// <summary>Why the town is shut to the colony's caravans, or null when the side does not shut it.</summary>
        internal static string ShutReason(Settlement town) => ShutReason(town?.Faction);

        /// <summary>Why the people do not deal with the colony, or null when no side stands between them.</summary>
        internal static string ShutReason(Faction f) =>
            ShutTo(f) ? "LW_Sides_ShutReason".Translate(SideName(Current(LivingWorldComponent.Instance))).Resolve() : null;

        /// <summary>A gift dialog is being opened: the town takes gifts through the gate that is shut to trade.</summary>
        internal static bool Gifting;

        /// <summary>The town takes gifts although the side shuts it: vanilla offers the gift command at hostile towns only, and this one is shut to trade without being hostile. Its other conditions stand.</summary>
        internal static bool TakesGifts(Caravan caravan, Settlement town) =>
            caravan != null && town is { Spawned: true, HasMap: false, trader.CanTradeNow: true } && ShutTo(town.Faction) && !town.Faction.def.permanentEnemy
                && !town.Faction.HostileTo(Faction.OfPlayer) && BestCaravanPawnUtility.FindBestNegotiator(caravan) is Pawn p && !p.skills.GetSkill(SkillDefOf.Social).TotallyDisabled;

        /// <summary>The town's inspect line, or null.</summary>
        internal static string InspectLine(Settlement town) =>
            ShutTo(town?.Faction) ? "LW_Sides_Inspect".Translate(SideName(Current(LivingWorldComponent.Instance))).Resolve() : null;
    }

    /// <summary>The declaration's letter (the game's StandardLetter) offers the two sides first; the link from its ID to the war lives on the war, so without the mod the letter is as before.</summary>
    [HarmonyPatch(typeof(StandardLetter), nameof(StandardLetter.Choices), MethodType.Getter)]
    internal static class Patch_StandardLetter_Choices_Sides
    {
        private static void Postfix(StandardLetter __instance, bool __runOriginal, ref IEnumerable<DiaOption> __result)
        {
            if (!__runOriginal || __result == null || __instance == null) return;
            try
            {
                if (Sides.Options(__instance) is IEnumerable<DiaOption> sides) __result = sides.Concat(__result);
            }
            catch (System.Exception e) { LWLog.ErrorOnce("side choice: " + e, 0x4c570f31); }
        }
    }

    /// <summary>The enemy's towns are shut to the colony: no trade there, by caravan, pod or the trade button of a caravan standing at its gate. A hostile town trades
    /// with nobody of the colony anyway, and vanilla's gifts to it need the true answer.</summary>
    [HarmonyPatch(typeof(Settlement), nameof(Settlement.CanTradeNow), MethodType.Getter)]
    internal static class Patch_Settlement_CanTradeNow_Sides
    {
        private static void Postfix(Settlement __instance, ref bool __result)
        {
            if (!__result) return;
            try { if (!Sides.Gifting && Sides.ShutTo(__instance.Faction) && !__instance.Faction.HostileTo(Faction.OfPlayer)) __result = false; }
            catch (System.Exception e) { LWLog.ErrorOnce("side gates: " + e, 0x4c570f32); }
        }
    }

    /// <summary>Gifts still pass: the command and the way there, also at a shut town that is not hostile.</summary>
    [HarmonyPatch(typeof(CaravanArrivalAction_OfferGifts), nameof(CaravanArrivalAction_OfferGifts.CanOfferGiftsTo))]
    internal static class Patch_CaravanArrivalAction_OfferGifts_CanOfferGiftsTo_Sides
    {
        private static void Postfix(Caravan caravan, Settlement settlement, ref FloatMenuAcceptanceReport __result)
        {
            if (__result.Accepted) return;
            try { if (Sides.TakesGifts(caravan, settlement)) __result = true; }
            catch (System.Exception e) { LWLog.ErrorOnce("side gifts: " + e, 0x4c570f36); }
        }
    }

    /// <summary>The game asks the trader whether it trades when the dialog opens: for gifts the shut town does.</summary>
    [HarmonyPatch(typeof(TradeSession), nameof(TradeSession.SetupWith))]
    internal static class Patch_TradeSession_SetupWith_Sides
    {
        private static void Prefix(bool giftMode) => Sides.Gifting = giftMode;

        private static void Finalizer() => Sides.Gifting = false;
    }

    /// <summary>The caravan's trade option names the reason.</summary>
    [HarmonyPatch(typeof(CaravanArrivalAction_Trade), nameof(CaravanArrivalAction_Trade.CanTradeWith))]
    internal static class Patch_CaravanArrivalAction_Trade_CanTradeWith_Sides
    {
        private static void Postfix(Settlement settlement, ref FloatMenuAcceptanceReport __result)
        {
            if (__result.Accepted) return; // CanTradeNow already said no; the reason is added below when it is ours
            try { if (Sides.ShutReason(settlement) is string why) __result = FloatMenuAcceptanceReport.WithFailReason(why); }
            catch (System.Exception e) { LWLog.ErrorOnce("side gates: " + e, 0x4c570f33); }
        }
    }

    /// <summary>Nor a visit: the gate is shut to the colony's caravans.</summary>
    [HarmonyPatch(typeof(CaravanArrivalAction_VisitSettlement), nameof(CaravanArrivalAction_VisitSettlement.CanVisit))]
    internal static class Patch_CaravanArrivalAction_VisitSettlement_CanVisit_Sides
    {
        private static void Postfix(Settlement settlement, ref FloatMenuAcceptanceReport __result)
        {
            if (!__result.Accepted) return;
            try { if (Sides.ShutReason(settlement) is string why) __result = FloatMenuAcceptanceReport.WithFailReason(why); }
            catch (System.Exception e) { LWLog.ErrorOnce("side gates: " + e, 0x4c570f34); }
        }
    }

    /// <summary>Nor by pod or shuttle: the visit from the air, which the trade by pod asks first.</summary>
    [HarmonyPatch(typeof(TransportersArrivalAction_VisitSettlement), nameof(TransportersArrivalAction_VisitSettlement.CanVisit))]
    internal static class Patch_TransportersArrivalAction_VisitSettlement_CanVisit_Sides
    {
        private static void Postfix(Settlement settlement, ref FloatMenuAcceptanceReport __result)
        {
            if (!__result.Accepted) return;
            try { if (Sides.ShutReason(settlement) is string why) __result = FloatMenuAcceptanceReport.WithFailReason(why); }
            catch (System.Exception e) { LWLog.ErrorOnce("side gates: " + e, 0x4c570f37); }
        }
    }

    /// <summary>The enemy's merchants stay away: the storyteller's trader caravan is not theirs while the colony stands against them (a named faction skips this filter: the worker itself refuses it).</summary>
    [HarmonyPatch(typeof(IncidentWorker_TraderCaravanArrival), nameof(IncidentWorker_TraderCaravanArrival.FactionCanBeGroupSource))]
    internal static class Patch_IncidentWorker_TraderCaravanArrival_FactionCanBeGroupSource_Sides
    {
        private static void Postfix(Faction f, ref bool __result)
        {
            if (!__result) return;
            try { if (Sides.ShutTo(f)) __result = false; }
            catch (System.Exception e) { LWLog.ErrorOnce("side merchants: " + e, 0x4c570f35); }
        }
    }
}
