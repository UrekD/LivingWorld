using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>Where a colonist comes from: the settlement they lived in before joining the colony.</summary>
    public class PawnRoot : IExposable
    {
        public Pawn pawn;
        public int settlementId = -1;
        public string settlementName;
        public int factionId = -1;
        /// <summary>The colony banished them and they have not left its map yet (<see cref="Leavers"/>).</summary>
        public bool castOut;
        internal bool waiting;
        /// <summary>They broke out as a prisoner or a slave, and are kept from home by its shut gates.</summary>
        internal bool fled;
        // Keep the faith at capture or purchase until they reach home.
        internal string arrivalFaith;
        internal int capturedTick = -1;

        // For a slave in an older save we can only count conversions from the day of loading.
        internal void RecordSlaveArrival()
        {
            if (capturedTick >= 0 || waiting || pawn?.Faction == null || !pawn.IsSlaveOfColony) return;
            arrivalFaith = Faiths.KeyOf(pawn.Ideo);
            capturedTick = Find.TickManager.TicksGame;
        }

        public void ExposeData()
        {
            Scribe_References.Look(ref pawn, "pawn");
            Scribe_Values.Look(ref settlementId, "settlement", -1);
            Scribe_Values.Look(ref settlementName, "settlementName");
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref castOut, "castOut");
            Scribe_Values.Look(ref waiting, "lw_waiting");
            Scribe_Values.Look(ref fled, "lw_fled");
            Scribe_Values.Look(ref arrivalFaith, "lw_arrivalFaith");
            Scribe_Values.Look(ref capturedTick, "lw_capturedTick", -1);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) RecordSlaveArrival();
        }
    }

    public enum HomeNews : byte { Razed, Conquered, Plundered, Helped, Hooked, Silent, GreyHeld, GreySilent }

    /// <summary>
    /// Colonists recruited from a faction remember their home settlement; what happens to it reaches them as
    /// memories (razed, conquered, plundered, helped or hooked on drugs by the colony).
    /// </summary>
    public static class Roots
    {
        public static PawnRoot Of(Pawn p)
        {
            foreach (PawnRoot r in LivingWorldComponent.Instance.roots)
                if (r.pawn == p) return r;
            return null;
        }

        // A visitor can lose their lord before accepting. A nested faction change must never inherit this hint.
        private static (Pawn pawn, Settlement town) refugee;

        internal static void JoinRefugee(Pawn pawn, Settlement home)
        {
            if (pawn == null || !Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval ||
                home == null || Commissions.IssuerTown(home.ID, pawn.Faction) != home) return;
            var prior = refugee;
            try
            {
                refugee = (pawn, home);
                pawn.SetFaction(Faction.OfPlayer);
            }
            finally { refugee = prior; }
        }

        private static Pawn survivor;

        /// <summary>Recruits a survivor who has stepped onto the map; <see cref="RecordSurvivor"/> then names their home, which is not the nearest town.</summary>
        internal static void RecruitSurvivor(Pawn pawn)
        {
            Pawn prior = survivor;
            try
            {
                survivor = pawn;
                RecruitUtility.Recruit(pawn, Faction.OfPlayer);
            }
            finally { survivor = prior; }
        }

        /// <summary>Record the fallen home explicitly after vanilla recruitment, even when its old faction is already gone.</summary>
        internal static void RecordSurvivor(Pawn p, int homeId, string homeName, int factionId)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (p == null || p.Faction != Faction.OfPlayer || homeId < 0 || comp == null) return;
            PawnRoot root = Of(p);
            if (root == null)
            {
                root = new PawnRoot { pawn = p };
                comp.roots.Add(root);
            }
            root.settlementId = homeId;
            root.settlementName = homeName;
            root.factionId = factionId;
        }

        public static void Notify_Joined(Pawn p, Faction oldFaction, Lord oldLord)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FaithSpread.StopPreaching(p);
            if (!Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval || p == null || !p.RaceProps.Humanlike || oldFaction == null || !FactionState.IsSimulated(oldFaction) || p == survivor || Of(p) != null) return;
            Settlement home = null;
            IncidentContext ctx = Bridge.ContextOf(oldLord);
            if (ctx != null && oldLord.faction == oldFaction && ctx.factionId == oldFaction.loadID)
                home = LivingWorldComponent.WorldObjectById(ctx.originId) as Settlement;
            if (home == null && refugee.pawn == p) home = refugee.town;
            if (oldFaction.defeated || comp.FactionById(oldFaction.loadID) != oldFaction) return;
            // A captive comes from the town the colony was told of when they were taken, not from the nearest one.
            if (home == null && ctx == null && Prisoners.RecordOf(p) is PrisonerRecord held && held.factionId == oldFaction.loadID)
                home = LivingWorldComponent.WorldObjectById(held.homeId) as Settlement;
            else if (home == null && ctx == null && p.MapHeld != null) home = Bridge.NearestSettlement(oldFaction, p.MapHeld.Tile);
            if (home == null || Commissions.IssuerTown(home.ID, oldFaction) != home) return;
            comp.roots.Add(new PawnRoot { pawn = p, settlementId = home.ID, settlementName = home.Label, factionId = oldFaction.loadID });
            Kin.CreateFor(p, home); // maybe a parent stays behind there
        }

        /// <summary>The colonists of the colony who came from <paramref name="settlementId"/>: up to two of them by name (null:
        /// none; in the order their roots were made) and the count of the rest.</summary>
        public static List<string> HomesOf(int settlementId, out int rest)
        {
            rest = 0;
            List<string> named = null; // rows ask on every GUI event: nothing is made for the many towns nobody comes from
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (settlementId < 0 || comp == null) return null;
            const int max = 2;
            foreach (PawnRoot r in comp.roots)
            {
                Pawn p = r.pawn;
                if (r.settlementId != settlementId || p == null || p.Dead || p.Faction != Faction.OfPlayer) continue;
                named ??= new List<string>();
                if (named.Count < max) named.Add(p.LabelShort);
                else rest++;
            }
            return named;
        }

        /// <summary>"(home of Ann and Bob)" for a town a colonist came from, null for any other: at most two names, then "and N
        /// more". Only a living member of the colony counts.</summary>
        public static string Ending(ChronicleEntry e)
        {
            if (e == null || e.worldObjectId < 0) return null;
            List<string> names = HomesOf(e.worldObjectId, out int rest);
            if (names == null) return null;
            string list = names.ToCommaList(useAnd: rest == 0);
            return rest == 0 ? "LW_NewsHomeOf".Translate(list).Resolve() : "LW_NewsHomeOfMore".Translate(list, rest).Resolve();
        }

        /// <summary>The text of an entry as the player reads it: its recorded text and, when a colonist of the colony came from
        /// the town it is about, the home ending.</summary>
        internal static string Display(ChronicleEntry e) =>
            Ending(e) is string home ? e.text + " " + home : e?.text;

        /// <summary>Something happened to a settlement: tell the colonists who came from there.</summary>
        public static void Notify(Settlement s, HomeNews news) => Notify(s, news, colonyDidIt: true);

        public static void Notify(Settlement s, HomeNews news, bool colonyDidIt, IEnumerable<int> survivorIds = null)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || comp.preparedForRemoval || LivingWorldMod.PreparingForRemoval || s == null || SimClock.InHistory) return; // a prepared save gains no memory of the mod (nor loses a parent to it)
            if (news is HomeNews.Razed or HomeNews.Silent or HomeNews.GreySilent) Kin.Notify_HomeRazed(s, survivorIds, news != HomeNews.Razed);
            ThoughtDef def = news switch
            {
                HomeNews.Razed => LWThoughtDefOf.LW_HomeRazed,
                HomeNews.Silent => LWThoughtDefOf.LW_HomeSilent,
                HomeNews.GreyHeld => LWThoughtDefOf.LW_HomeGreyHeld,
                HomeNews.GreySilent => LWThoughtDefOf.LW_HomeGreySilent,
                HomeNews.Conquered => LWThoughtDefOf.LW_HomeConquered,
                HomeNews.Plundered => LWThoughtDefOf.LW_HomePlundered,
                HomeNews.Hooked => LWThoughtDefOf.LW_HomeHookedByUs,
                _ => LWThoughtDefOf.LW_HomeHelped,
            };
            foreach (PawnRoot r in comp.roots)
            {
                Pawn p = r.pawn;
                if (r.settlementId != s.ID || p == null || p.Dead || p.Faction != Faction.OfPlayer || p.needs?.mood == null) continue;
                if (news == HomeNews.Helped && !colonyDidIt)
                {
                    MessageLines.Send("LW_HomeNews_Free".Translate(p.Named("PAWN"), r.settlementName.Named("HOME")), p, MessageTypeDefOf.NeutralEvent);
                    continue;
                }
                p.needs.mood.thoughts.memories.TryGainMemory(def);
                MessageLines.Send(("LW_HomeNews_" + news).Translate(p.Named("PAWN"), r.settlementName.Named("HOME")), p, news == HomeNews.Helped ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.NegativeEvent);
            }
        }
    }

    [DefOf]
    public static class LWThoughtDefOf
    {
        public static ThoughtDef LW_HomeRazed;
        public static ThoughtDef LW_HomeSilent;
        public static ThoughtDef LW_HomeGreyHeld, LW_HomeGreySilent;
        public static ThoughtDef LW_HomeConquered;
        public static ThoughtDef LW_HomePlundered;
        public static ThoughtDef LW_HomeHelped;
        public static ThoughtDef LW_HomeHookedByUs;
        // Visitors' news from home (VisitorStories).
        public static ThoughtDef LW_Visitor_HomeSacked;
        public static ThoughtDef LW_Visitor_HomeStarving;
        public static ThoughtDef LW_Visitor_HomeAtWar;
        public static ThoughtDef LW_Visitor_WarAtTown;
        public static ThoughtDef LW_Visitor_HomeFair;
        public static ThoughtDef LW_Visitor_HomeThriving;
        public static ThoughtDef LW_Visitor_KinReleased;
        public static ThoughtDef LW_Visitor_KinExecuted;
        public static ThoughtDef LW_Visitor_ColonyRaided;
        public static ThoughtDef LW_Visitor_HomeHooked;
        public static ThoughtDef LW_Visitor_HomeSick;
        public static ThoughtDef LW_Visitor_ColonyHelped;
        public static ThoughtDef LW_Visitor_KinCastOut;
        public static ThoughtDef LW_HostedRuler;
        public static ThoughtDef LW_BetrayedHome;
        public static ThoughtDef LW_StoodUpForHome;
        public static ThoughtDef LW_PactWithHome;
        public static ThoughtDef LW_FamilyVisit;
        public static ThoughtDef LW_MarkedForVengeance;
        public static ThoughtDef LW_FeudOver;
        public static ThoughtDef LW_AttackedMyHome;
        public static ThoughtDef LW_AttackedKinHome;
        public static ThoughtDef LW_KinFellInOurAttack;
        public static ThoughtDef LW_CallHomeRefused;

        static LWThoughtDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWThoughtDefOf));
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.SetFaction))]
    public static class Patch_Pawn_SetFaction_Roots
    {
        public static void Prefix(Pawn __instance, Faction newFaction, out (Pawn pawn, Faction prior, Lord lord) __state)
        {
            __state = default;
            if (!Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval || Current.ProgramState != ProgramState.Playing || newFaction == null || newFaction != Faction.OfPlayerSilentFail) return;
            Faction prior = __instance?.Faction;
            if (prior == null || prior.IsPlayer || !FactionState.IsSimulated(prior)) return;
            __state = (__instance, prior, __instance.GetLord());
        }

        public static void Postfix(Pawn __instance, Faction newFaction, (Pawn pawn, Faction prior, Lord lord) __state)
        {
            Leavers.Notify_OtherFate(__instance);
            if (Current.ProgramState != ProgramState.Playing || __instance == null || __instance != __state.pawn
                || newFaction == null || newFaction != Faction.OfPlayerSilentFail || __instance.Faction != newFaction
                || __state.prior == null || __state.prior.IsPlayer || !FactionState.IsSimulated(__state.prior)) return;
            try
            {
                Roots.Notify_Joined(__instance, __state.prior, __state.lord);
                if (!__instance.IsPrisonerOfColony && Prisoners.RecordOf(__instance) is { } held && held.factionId == __state.prior.loadID)
                    Prisoners.Drop(LivingWorldComponent.Instance, held, __state.prior, held.enslaving || __instance.IsSlave ? HostageEnd.Enslaved : HostageEnd.Joined);
            }
            catch (System.Exception e)
            {
                LWLog.Error("roots: " + e);
            }
        }
    }
}
