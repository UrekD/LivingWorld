using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    public static partial class BridgeChecks
    {
        /// <summary>Designates one merchant figure of a gated run as the returning figure: shields it, dismisses its trader after the probe and recalls it early.</summary>
        private static int returnFigureId = -1;
        private static int protectedPawnId;
        private static long designateTick = -1;
        private static bool traderSentHome;
        private static bool earlyRecalled;
        private static int merchantRetries;
        private static long lastMerchantTry = -1;
        private static int recallTries;
        private static long lastRecallTry = -1;

        /// <summary>The plans whose end check demands a returning figure.</summary>
        internal static bool ReturningGate => AutoTest.Plan is "normal" or "hospitality" or "spaceports";

        internal static int ProtectedPawnId => protectedPawnId;

        /// <summary>Makes a figure the fixture's returning figure; every per-figure latch belongs to the designation and resets with it.</summary>
        private static void Designate(Figure f)
        {
            returnFigureId = f.id;
            protectedPawnId = f.pawn.thingIDNumber;
            designateTick = Find.TickManager.TicksGame;
            traderSentHome = false;
            earlyRecalled = false;
            recallTries = 0;
            lastRecallTry = -1;
            Log.Message($"[LivingWorld:test] recurring-figures fixture: {f.name} ({f.role}, {f.homeName}) is the designated returning figure, shielded from damage (thingID {protectedPawnId})");
        }

        /// <summary>Designates the first merchant figure of a gated run; when the designated one dies, the next registration takes over.</summary>
        internal static void NotifyFigureRegistered(Figure f, FigureRole role)
        {
            if (checkingMerchant || !ReturningGate || f == null || f.pawn == null || role != FigureRole.Merchant || !f.Alive) return;
            Figure old = returnFigureId >= 0 ? Figures.ById(returnFigureId) : null;
            if (old != null && old.Alive) return;
            Designate(f);
        }

        private static void ReturningFigureHourly()
        {
            if (!ReturningGate) return;
            Figure designated = returnFigureId >= 0 ? Figures.ById(returnFigureId) : null;
            if (designated == null || !designated.Alive)
            {
                // The designated figure died: adopt another living merchant figure (every latch resets with it), or, when none
                // exists, re-fire the trade caravan while no merchant party is in flight. At most two re-fires, 12 h apart.
                Figure replacement = LivingWorldComponent.Instance.figures
                    .Where(f => f.role == FigureRole.Merchant && f.Alive && f.pawn != null)
                    .OrderBy(f => f.id).FirstOrDefault();
                if (replacement == null)
                {
                    if (!fired || WorldParty.All.Any(p => p.kind == LWPartyDefOf.LW_Merchants)) return;
                    long now0 = Find.TickManager.TicksGame;
                    if (merchantRetries >= 2 || now0 >= GenDate.TicksPerDay * 5 / 2) return;
                    if (lastMerchantTry >= 0 && now0 - lastMerchantTry < GenDate.TicksPerHour * 12) return;
                    lastMerchantTry = now0;
                    merchantRetries++;
                    Faction friend = Find.FactionManager.AllFactionsListForReading
                        .FirstOrDefault(f => FactionState.IsSimulated(f) && !f.HostileTo(Faction.OfPlayer) && !f.def.caravanTraderKinds.NullOrEmpty()
                                             && LivingWorldComponent.Instance.StateFor(f)?.settlements.Count > 0);
                    if (friend == null) return;
                    IncidentParms trade = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, Find.AnyPlayerHomeMap);
                    trade.faction = friend;
                    Log.Message($"[LivingWorld:test] recurring-figures fixture: no merchant figure yet, re-firing the trade caravan by {friend.Name} (try {merchantRetries}): {IncidentDefOf.TraderCaravanArrival.Worker.TryExecute(trade)}");
                    return;
                }
                Designate(replacement);
                designated = replacement;
            }
            long tick = Find.TickManager.TicksGame;
            // Send the caravan home once the probe resolved: the vanilla dismiss-trader switch moves it through its own exit toil.
            if (!traderSentHome && probed && designated.pawn.Spawned && !designated.pawn.Dead)
            {
                traderSentHome = true;
                Lord lord = designated.pawn.GetLord();
                Pawn trader = lord != null ? TraderCaravanUtility.FindTrader(lord) : null;
                Pawn dismissTarget = trader ?? designated.pawn;
                if (dismissTarget.mindState != null) dismissTarget.mindState.traderDismissed = true;
                Log.Message($"[LivingWorld:test] recurring-figures fixture: dismissed {designated.name}'s trader after the probe so the caravan heads home and the second caravan can be called early");
            }
            // Recall as soon as the figure is free: the latch and the refired mark are set only after the caravan actually fires.
            if (!earlyRecalled && designated.Available && !refired.Contains(protectedPawnId) && designateTick >= 0
                && tick - designateTick >= GenDate.TicksPerHour * 12 && Find.AnyPlayerHomeMap != null
                && recallTries < 12 && (lastRecallTry < 0 || tick - lastRecallTry >= GenDate.TicksPerHour))
            {
                Faction fac = designated.pawn.Faction;
                Bridge.PreferredSource[fac.loadID] = designated.homeId;
                Bridge.PreferredTradeSource[fac.loadID] = designated.homeId;
                IncidentParms trade = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, Find.AnyPlayerHomeMap);
                trade.faction = fac;
                Log.Message($"[LivingWorld:test] figure {designated.name} ({designated.role}, {designated.homeName}) status={designated.status} visits={designated.visits}: calling back (designated, early)");
                bool ok = IncidentDefOf.TraderCaravanArrival.Worker.TryExecute(trade);
                Log.Message($"[LivingWorld:test] second trade caravan from {designated.homeName}: {ok}");
                if (ok)
                {
                    earlyRecalled = true;
                    refired.Add(protectedPawnId);
                }
                else
                {
                    recallTries++;
                    lastRecallTry = tick;
                }
            }
        }
    }

    /// <summary>Designates the first merchant figure of a gated run as the fixture's returning figure.</summary>
    [HarmonyPatch(typeof(Figures), nameof(Figures.Register))]
    public static class Patch_Figures_Register_ReturnFigure
    {
        public static void Postfix(FigureRole role, Figure __result) => BridgeChecks.NotifyFigureRegistered(__result, role);
    }

    /// <summary>Skips AddHediff for the designated figure, and for the normal plan's tracked raiders, when a DamageInfo is present,
    /// so raid injuries cannot kill them before they withdraw; keyed on thingIDNumber, which survives the reload.</summary>
    [HarmonyPatch(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.AddHediff), new[] { typeof(Hediff), typeof(BodyPartRecord), typeof(DamageInfo?), typeof(DamageWorker.DamageResult) })]
    public static class Patch_PawnHealthTracker_ShieldReturnFigure
    {
        private static readonly System.Reflection.FieldInfo PawnField = AccessTools.Field(typeof(Pawn_HealthTracker), "pawn");

        public static bool Prefix(Pawn_HealthTracker __instance, DamageInfo? dinfo)
        {
            if (!dinfo.HasValue || PawnField.GetValue(__instance) is not Pawn p) return true;
            int id = p.thingIDNumber;
            bool designated = BridgeChecks.ProtectedPawnId > 0 && id == BridgeChecks.ProtectedPawnId;
            return !(designated || BridgeChecks.IsNormalRaidRaider(id));
        }
    }
}