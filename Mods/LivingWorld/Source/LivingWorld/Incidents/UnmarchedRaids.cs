using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>Why a raid on the colony came at once instead of marching from a town.</summary>
    internal enum RaidRefusal { None, SettingOff, WorkerNotReady, Forced, Quest, NoHomeMap, NotOnFoot, NoPeople, PartyCap, NoTown, AvengerAway, NoPartyKind, NoRoute, Defeated, CombatExtended, OtherIncident, Warrant }

    /// <summary>
    /// Raids that do not march: one line in the log with the reason, and one sentence in the letter when a people the player knows comes on
    /// foot. Other mods without a march adapter get only the log line.
    /// </summary>
    internal static class UnmarchedRaids
    {
        private static System.Type protectionFee;

        // Both Settlers fee incidents open a dialogue. Refusing queues a separate RaidEnemy.
        internal static void InitSettlers()
        {
            if (ModLister.GetActiveModWithIdentifier("oskarpotocki.vanillafactionsexpanded.settlersmodule", ignorePostfix: true) == null) return;
            var worker = AccessTools.TypeByName("VFE_Settlers.Workers.IncidentWorker_ProtectionFee");
            if (worker?.BaseType == typeof(IncidentWorker_RaidEnemy)
                && AccessTools.DeclaredMethod(worker, "TryExecuteWorker", new[] { typeof(IncidentParms) })?.ReturnType == typeof(bool))
                protectionFee = worker;
            else LWLog.Warning("VFE Settlers' protection demand has changed. Its raid logging is unchanged.");
        }

        /// <summary>Why <see cref="Bridge.TryDispatchRaid"/> last said no (set each time it does).</summary>
        internal static RaidRefusal Refusal;

        /// <summary>The raid our own worker runs at once now: its letter is written meanwhile.</summary>
        internal static RaidRefusal Running;

        /// <summary>Test-only: the last line written.</summary>
        internal static string LastLine;

        internal static bool Refuse(RaidRefusal why)
        {
            Refusal = why;
            return false;
        }

        internal static void Report(IncidentWorker worker, IncidentParms parms, RaidRefusal why)
        {
            string points = parms.points.ToString("F0", System.Globalization.CultureInfo.InvariantCulture);
            LastLine = $"day {GenDate.DaysPassed}: a raid of {parms.faction?.Name ?? "nobody"} came without marching: {Reason(worker, parms, why)} "
                + $"({worker.def?.defName}, {parms.raidStrategy?.defName ?? "no strategy"}, {parms.raidArrivalMode?.defName ?? "no arrival mode"}, {points} points)";
            LWLog.Message(LastLine);
        }

        private static string Reason(IncidentWorker worker, IncidentParms parms, RaidRefusal why) => why switch
        {
            RaidRefusal.SettingOff => "raids as war bands or parties on the world map are off in the settings",
            RaidRefusal.WorkerNotReady => "Living World's raid worker is not in use",
            RaidRefusal.Forced => "it was forced (a site, a scenario, another mod or the debug tools)",
            RaidRefusal.Quest => "it belongs to a quest",
            RaidRefusal.Warrant => "Simple Warrants sent hunters for a named target",
            RaidRefusal.NoHomeMap => "the target is not a colony on the surface",
            RaidRefusal.NotOnFoot => "it does not arrive on foot",
            RaidRefusal.NoPeople => "its faction has no simulated towns",
            RaidRefusal.PartyCap => $"no room for another party ({WorldParty.All.Count} of {PartyBudget.PlayerCap(LivingWorldMod.Settings.maxParties)})",
            RaidRefusal.NoTown => "no town can send it: " + Towns(parms),
            RaidRefusal.AvengerAway => "the avenger it was meant for cannot lead it",
            RaidRefusal.NoPartyKind => "the war band kind cannot be used",
            RaidRefusal.NoRoute => "the war band found no way",
            RaidRefusal.Defeated => "its faction is defeated",
            RaidRefusal.CombatExtended => "Combat Extended holds its faction back",
            RaidRefusal.OtherIncident => $"another incident's own raid ({worker.GetType().FullName}, {worker.def?.modContentPack?.Name ?? "no mod"})",
            _ => "no reason noted",
        };

        private static string Towns(IncidentParms parms)
        {
            int all = 0, shut = 0, cut = 0;
            if (parms.target is Map map && parms.faction != null && LivingWorldComponent.Instance?.StateFor(parms.faction) is { } state)
                foreach (CompSettlementLife s in state.settlements)
                {
                    if (!WorldParty.Owned(s.Settlement, parms.faction)) continue;
                    all++;
                    if (Sickness.Shut(s)) shut++;
                    else if (!Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile)) cut++;
                }
            return $"{all} towns, {shut} shut by sickness, {cut} without a way over land";
        }

        /// <summary>The sentence for the letter, or null: only for a people on foot at a colony, and not while the player has the marches switched off.</summary>
        internal static string Sentence(IncidentParms parms, RaidRefusal why)
        {
            LivingWorldSettings s = LivingWorldMod.Settings;
            if (why is RaidRefusal.None or RaidRefusal.SettingOff or RaidRefusal.WorkerNotReady || !s.raidsAsWarBands || !s.worldParties) return null;
            if (parms.quest != null || (!parms.questTag.NullOrEmpty() && parms.questTag != Revenge.QuestTag)) return null;
            if (parms.raidArrivalMode?.walkIn != true || Bridge.TravelTarget(parms) == null || parms.faction == null || !FactionState.IsSimulated(parms.faction)) return null;
            return why switch
            {
                RaidRefusal.NoTown or RaidRefusal.NoRoute or RaidRefusal.Defeated => "LW_RaidUnseenNoTown".Translate(parms.faction.NameColored.Named("FACTION")).Resolve(),
                RaidRefusal.PartyCap => "LW_RaidUnseenNoRoom".Translate().Resolve(),
                _ => "LW_RaidUnseen".Translate().Resolve(),
            };
        }

        /// <summary>The raids of other incidents never reach our worker: the log names them, and the raid stays as it is.</summary>
        [HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
        private static class Patch_OtherIncidents
        {
            private static void Postfix(IncidentWorker __instance, IncidentParms parms, bool __result)
            {
                if (__result && __instance is IncidentWorker_RaidEnemy and not IncidentWorker_RaidEnemy_LW && !Bridge.BypassesDispatch(__instance, parms)
                    && __instance.GetType() != protectionFee && !ModRaids.Handles(__instance))
                    Report(__instance, parms, RaidRefusal.OtherIncident);
            }
        }
    }
}
