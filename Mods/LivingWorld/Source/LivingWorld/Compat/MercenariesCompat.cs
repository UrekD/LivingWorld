using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Mercenaries For Me has a raid of its own: a people pays for a squad of mercenaries, and it stands at the map's edge. While raids march, the squad
    /// sets out from a town of the people who pay (<see cref="Bridge.TryDispatchHiredRaid"/>), and that mod makes its raid when it arrives.
    /// The mod draws the people, the strategy and the way in while it makes the raid. We draw them before, with the game's own draws, and hold its raid to them:
    /// who marched is who attacks, and a squad that could not march comes at once as the one that was drawn.
    /// By reflection; when a member is missing its raids stay as that mod makes them.
    /// </summary>
    public static class MercenariesCompat
    {
        internal const string PackageId = "mlie.mercenariesforme";
        internal const string RaidName = "MFM_Raid";

        /// <summary>That mod raises the points of its raid by up to this when it makes it.</summary>
        internal const float MostRaise = 1.6f;

        private static AccessTools.FieldRef<bool> raidsOn;
        private static Func<bool> modern;

        internal static Type WorkerType { get; private set; }

        internal static bool Active => WorkerType != null;

        /// <summary>Test-only: the one people who may pay.</summary>
        internal static Faction TestPayer;

        /// <summary>Set while the player answers that mod's letter on a raise: refused, its mercenaries at the colony turn on it. They came from no town.</summary>
        internal static bool Answering { get; private set; }

        internal static bool Handles(IncidentWorker worker) => Active && worker?.GetType() == WorkerType && worker.def?.defName == RaidName;

        /// <summary>The words for a squad on the march: as asked, and what that mod may make of it on arrival when that is another word.</summary>
        internal static string Strength(float points)
        {
            string least = BandSize.Word(points), most = BandSize.Word(points * MostRaise);
            return least == most ? least : "LW_HiredSquadStrength".Translate(least, most).Resolve();
        }

        public static void Init(Harmony harmony)
        {
            if (ModLister.GetActiveModWithIdentifier(PackageId, ignorePostfix: true) == null) return;
            InitContracts(harmony);
            MethodInfo answers = AccessTools.DeclaredPropertyGetter(AccessTools.TypeByName("aRandomKiwi.MFM.ChoiceLetter_CounterOffer"), nameof(ChoiceLetter.Choices));
            if (answers != null) harmony.Patch(answers, postfix: new HarmonyMethod(typeof(MercenariesCompat), nameof(Postfix_Answers)));
            else LWLog.Warning("Mercenaries For Me is active but its letter on a raise has changed; mercenaries you refuse a raise count as a raid from a town");
            Type worker = AccessTools.TypeByName("aRandomKiwi.MFM.IncidentWorker_Raid");
            MethodInfo raid = Resolve(worker, AccessTools.TypeByName("aRandomKiwi.MFM.Settings"), AccessTools.TypeByName("aRandomKiwi.MFM.Utils"), out raidsOn, out modern);
            MethodInfo source = AccessTools.DeclaredMethod(typeof(IncidentWorker_RaidEnemy), nameof(IncidentWorker_RaidEnemy.FactionCanBeGroupSource));
            MethodInfo wayIn = AccessTools.DeclaredMethod(typeof(IncidentWorker_Raid), nameof(IncidentWorker_Raid.ResolveRaidArriveMode));
            if (raid == null || source == null || wayIn == null || DefDatabase<IncidentDef>.GetNamedSilentFail(RaidName)?.workerClass != worker)
            {
                LWLog.Warning("Mercenaries For Me is active but its raid has changed; its hired squads do not march from a town, they come at once as that mod makes them");
                return;
            }
            // What holds its raid to the draw first: a squad that marched must not arrive as another people.
            harmony.Patch(source, postfix: new HarmonyMethod(typeof(MercenariesCompat), nameof(Postfix_Source)));
            harmony.Patch(wayIn, prefix: new HarmonyMethod(typeof(MercenariesCompat), nameof(Prefix_WayIn)));
            ModRaids.Patch(harmony, raid);
            WorkerType = worker;
            LWLog.Message("Mercenaries For Me detected: the squads other peoples hire against you march from a town");
        }

        private static FieldInfo mercenary, hired;

        private static void InitContracts(Harmony harmony)
        {
            Type utils = AccessTools.TypeByName("aRandomKiwi.MFM.Utils");
            MethodInfo rent = utils?.GetMethod("canBeMercenary", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly,
                null, new[] { typeof(Pawn), typeof(string).MakeByRefType() }, null);
            Type comp = utils?.Assembly.GetType("aRandomKiwi.MFM.Comp_USFM");
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            FieldInfo employed = comp?.GetField("isMercenary", flags), byPlayer = comp?.GetField("hiredByPlayer", flags);
            if (rent?.ReturnType != typeof(bool) || !rent.GetParameters()[1].IsOut || !typeof(ThingComp).IsAssignableFrom(comp)
                || employed?.FieldType != typeof(bool) || byPlayer?.FieldType != typeof(bool))
            {
                LWLog.Warning("Mercenaries For Me's rental rules have changed. Rental integration disabled.");
                return;
            }
            harmony.Patch(rent, postfix: new HarmonyMethod(typeof(MercenariesCompat), nameof(CheckGuest)));
            mercenary = employed;
            hired = byPlayer;
        }

        internal static bool HiredByPlayer(Pawn pawn)
        {
            if (mercenary == null) return false;
            foreach (ThingComp comp in pawn.AllComps)
                if (comp.GetType() == mercenary.DeclaringType)
                    return (bool)mercenary.GetValue(comp) && (bool)hired.GetValue(comp);
            return false;
        }

        // The home and caravan menus both ask this before adding someone to the offer.
        private static void CheckGuest(Pawn __0, ref string __1, ref bool __result)
        {
            if (!__result || !Wards.IsGuest(__0)) return;
            __result = false;
            __1 = "LW_Ward_NoRental".Translate().Resolve();
        }

        /// <summary>That mod's raid, its switch and the question whether its mercenaries are modern; null when one of them is not as we know it.</summary>
        internal static MethodInfo Resolve(Type worker, Type settings, Type utils, out AccessTools.FieldRef<bool> on, out Func<bool> isModern)
        {
            on = null;
            isModern = null;
            if (worker == null || settings == null || utils == null || !typeof(IncidentWorker_RaidEnemy).IsAssignableFrom(worker)) return null;
            MethodInfo raid = AccessTools.DeclaredMethod(worker, "TryExecuteWorker", new[] { typeof(IncidentParms) });
            FieldInfo flag = AccessTools.DeclaredField(settings, "enableIncidentRaid");
            MethodInfo epoch = AccessTools.DeclaredMethod(utils, "modernUSFM", Type.EmptyTypes);
            // One of its own would run past the patches that hold its raid to the draw.
            if (AccessTools.Method(worker, nameof(IncidentWorker_RaidEnemy.FactionCanBeGroupSource))?.DeclaringType != typeof(IncidentWorker_RaidEnemy)
                || AccessTools.Method(worker, nameof(IncidentWorker_Raid.ResolveRaidArriveMode))?.DeclaringType != typeof(IncidentWorker_Raid)) return null;
            if (raid?.ReturnType != typeof(bool) || flag is not { IsStatic: true } || flag.FieldType != typeof(bool) || epoch is not { IsStatic: true } || epoch.ReturnType != typeof(bool)) return null;
            on = AccessTools.StaticFieldRefAccess<bool>(flag);
            isModern = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), epoch);
            return raid;
        }

        /// <summary>
        /// Who pays, how they attack and which way they come in. The points stay as asked: that mod raises them itself, by up to 60%, when it makes the raid,
        /// so a people drawn for the points as asked can field the squad then too.
        /// </summary>
        internal static bool Draw(IncidentWorker_RaidEnemy worker, IncidentParms parms)
        {
            if (!raidsOn()) return false;
            IncidentParms p = parms.ShallowCopy();
            if (!modern()) p.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            bool Pays(Faction f, bool desperate) => (TestPayer == null || f == TestPayer) && worker.FactionCanBeGroupSource(f, p, desperate);
            if (!PawnGroupMakerUtility.TryGetRandomFactionForCombatPawnGroup(p.points, out Faction payer, f => Pays(f, false), allowNonHostileToPlayer: true, allowHidden: true, allowDefeated: true)
                && !PawnGroupMakerUtility.TryGetRandomFactionForCombatPawnGroup(p.points, out payer, f => Pays(f, true), allowNonHostileToPlayer: true, allowHidden: true, allowDefeated: true)) return false;
            p.faction = payer;
            worker.ResolveRaidStrategy(p, PawnGroupKindDefOf.Combat);
            if (p.raidArrivalMode == null && !worker.TryResolveRaidArriveMode(p)) return false;
            parms.faction = payer;
            parms.raidStrategy = p.raidStrategy;
            parms.raidArrivalMode = p.raidArrivalMode;
            return true;
        }

        /// <summary>
        /// Who can pay, as for the game's raids (<see cref="IncidentWorker_RaidEnemy_LW.FactionCanBeGroupSource"/>): nobody Combat Extended holds back, and who took tribute keeps the peace.
        /// That mod draws a people anew: only the one who paid is left to draw.
        /// </summary>
        public static void Postfix_Source(IncidentWorker __instance, Faction __0, IncidentParms __1, ref bool __result)
        {
            if (!__result || !Handles(__instance)) return;
            Faction payer = ModRaids.Held(__instance, __1);
            __result = ModRaids.CanSend(__0, __1) && (payer == null || payer == __0);
        }

        /// <summary>The way in is drawn already; the game would log an error and put the squad at a single edge. That mod writes its own over it when its epoch is an
        /// early one, also for a squad that set out before: it comes in as it was drawn.</summary>
        public static bool Prefix_WayIn(IncidentWorker __instance, IncidentParms __0)
        {
            if (ModRaids.WayIn(__instance, __0) is { } drawn) __0.raidArrivalMode = drawn;
            return ModRaids.Held(__instance, __0) == null || __0.raidArrivalMode == null;
        }

        public static IEnumerable<DiaOption> Postfix_Answers(IEnumerable<DiaOption> __result)
        {
            foreach (DiaOption option in __result)
            {
                if (option.action is { } answer)
                    option.action = () =>
                    {
                        Answering = true;
                        try { answer(); }
                        finally { Answering = false; }
                    };
                yield return option;
            }
        }
    }
}
