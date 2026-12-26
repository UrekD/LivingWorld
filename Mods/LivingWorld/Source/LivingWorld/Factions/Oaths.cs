using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>How a person of the colony is tied to a ruling house. Saved by name; the last two are not made yet.</summary>
    public enum HouseTieKind : byte { Sworn, Friend, Raised, MarriedIn, MarriedOut }

    /// <summary>One person of the colony and one ruling house. It binds nobody: the person stays the player's own. Raised: an heir who lived with the colony and went home.</summary>
    public class HouseTie : IExposable
    {
        public int id = -1;
        public HouseTieKind kind;
        public Pawn pawn;
        public int pawnId = -1;
        /// <summary>The person's short name when last seen.</summary>
        public string name;
        /// <summary>The house: its record, its surname (the record goes when the house falls) and the people it rules.</summary>
        public int houseId = -1;
        public string house;
        public int factionId = -1;

        /// <summary>The person lives and is of the colony, wherever they are: at home, travelling or held by an enemy.</summary>
        internal bool Ours => pawn is { Dead: false, Destroyed: false } && pawn.Faction == Faction.OfPlayer;

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id", -1);
            Scribe_Values.Look(ref kind, "kind");
            Scribe_References.Look(ref pawn, "pawn");
            Scribe_Values.Look(ref pawnId, "pawnId", -1);
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref houseId, "houseId", -1);
            Scribe_Values.Look(ref house, "house");
            Scribe_Values.Look(ref factionId, "faction", -1);
        }
    }

    /// <summary>
    /// The colonists' ties to the ruling houses, read once a day from what is there anyway: a title of a people makes its holder sworn to the house
    /// that rules it, an acquaintance of the ruler makes a friend of the house. Nothing is owed for either, and no title or permit is touched.
    /// </summary>
    public static class Oaths
    {
        /// <summary>How many colonists a line names.</summary>
        private const int MaxNames = 4;

        /// <summary>Off with the known people: the ties are kept, but not shown and not kept up.</summary>
        internal static bool Active => LivingWorldMod.Settings.figures;

        internal static void Reconcile(LivingWorldComponent comp)
        {
            if (comp == null || comp.preparedForRemoval || !Active || SimClock.InHistory || Tuning.Inert
                || !LivingWorldStartup.SimulationReady) return;
            bool first = comp.lw_ties == null; // an old save, or the first day of a world: what is found then is no news
            comp.lw_ties ??= new List<HouseTie>();
            var released = new List<HouseTie>();
            comp.lw_ties.RemoveAll(t =>
            {
                if (Stays(comp, t)) return false;
                if (t is { Ours: true, kind: HouseTieKind.Sworn } && ModsConfig.RoyaltyActive) released.Add(t);
                return true;
            });
            foreach (IGrouping<int, HouseTie> g in released.GroupBy(t => t.houseId))
                MessageLines.Send((g.Count() == 1 ? "LW_Oath_Ended" : "LW_Oath_EndedMany").Translate(Names(g), g.First().house).Resolve(),
                    new LookTargets(g.Select(t => t.pawn)), MessageTypeDefOf.NeutralEvent);
            var colonists = new List<Pawn>(PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists_NoLodgers);
            foreach (FactionState fs in comp.factionStates)
            {
                // A house just deposed may still split away tomorrow, so the new one waits a day.
                if (Houses.For(fs) is not { } record || !record.Alive(comp) || fs.pendingNewHouse || Houses.SeatTown(comp, record) is not { } seat) continue;
                var sworn = new List<HouseTie>();
                foreach (Pawn p in colonists)
                {
                    if (Wards.IsHeirOf(comp, p, record)) continue; // he is of the house itself
                    if (HouseRecord.HasTitleOf(p, fs.faction) && Make(comp, HouseTieKind.Sworn, p, record) is { } oath) sworn.Add(oath);
                    if (KnowsRuler(fs, p)) Make(comp, HouseTieKind.Friend, p, record);
                }
                if (first || sworn.Count == 0) continue;
                Find.LetterStack.ReceiveLetter("LW_Oath_Label".Translate(record.house.Named("HOUSE")),
                    (sworn.Count == 1 ? "LW_Oath_Text" : "LW_Oath_TextMany").Translate(Names(sworn).Named(sworn.Count == 1 ? "PAWN" : "PAWNS"),
                        fs.faction.Name.Named("FACTION"), record.Lord(comp).Named("LORD"), seat.Label.Named("SEAT")),
                    LetterDefOf.NeutralEvent, new LookTargets(sworn.Select(t => t.pawn)), fs.faction);
            }
        }

        private static string Names(IEnumerable<HouseTie> ties)
        {
            List<string> names = ties.Select(t => t.name).ToList();
            int rest = names.Count - MaxNames;
            string shown = names.Take(MaxNames).ToCommaList(useAnd: rest <= 0);
            return rest <= 0 ? shown : "LW_Oath_AndMore".Translate(shown, rest).Resolve();
        }

        /// <summary>Brings the tie up to date; false when it is over.</summary>
        private static bool Stays(LivingWorldComponent comp, HouseTie t)
        {
            if (t == null || !(t.kind == HouseTieKind.Raised ? t.pawn is { Dead: false, Discarded: false } : t.Ours)) return false;
            t.name = t.pawn.LabelShort;
            if (Houses.ById(comp, t.houseId, deposed: true) is { } record) t.factionId = record.factionId; // a house that split away took its record along
            else
            {
                FactionState fs = comp.ExistingStateFor(comp.FactionById(t.factionId));
                if (fs?.faction is not { defeated: false } || fs.house != t.house) return false;
                // The same house without a town for a while, or with one again under a new record.
                if (Houses.For(fs) is { } again) t.houseId = again.id;
            }
            return t.kind != HouseTieKind.Sworn || HouseRecord.HasTitleOf(t.pawn, comp.FactionById(t.factionId));
        }

        /// <summary>The colonist met this ruler. A ruler who was the heir keeps their acquaintances as a known person does; those of the ruler before are gone.</summary>
        private static bool KnowsRuler(FactionState fs, Pawn p)
        {
            Pawn ruler = fs.faction.leader;
            if (ruler == null || fs.rulerThingId != ruler.thingIDNumber) return false;
            return fs.rulerFriends.Contains(p.thingIDNumber) || Figures.Of(ruler)?.friends.Contains(p.thingIDNumber) == true;
        }

        private static HouseTie Make(LivingWorldComponent comp, HouseTieKind kind, Pawn p, HouseRecord record)
        {
            if (!comp.HasIds(1) || comp.lw_ties.Exists(t => t.kind == kind && t.pawnId == p.thingIDNumber && t.houseId == record.id)) return null;
            var tie = new HouseTie
            {
                id = comp.NextId(), kind = kind, pawn = p, pawnId = p.thingIDNumber, name = p.LabelShort,
                houseId = record.id, house = record.house, factionId = record.factionId,
            };
            comp.lw_ties.Add(tie);
            return tie;
        }

        /// <summary>The heir who lived with the colony goes home: his house is tied to it from now on.</summary>
        internal static void Raise(LivingWorldComponent comp, Pawn p, HouseRecord record)
        {
            comp.lw_ties ??= new List<HouseTie>();
            Make(comp, HouseTieKind.Raised, p, record);
        }

        /// <summary>The ruler of this people is an heir who lived with the colony once.</summary>
        internal static bool RaisedRuler(LivingWorldComponent comp, FactionState fs) =>
            Shown(comp) && fs?.faction?.leader is { } ruler && comp.lw_ties.Exists(t => t.kind == HouseTieKind.Raised && t.pawn == ruler);

        private static bool Shown(LivingWorldComponent comp) => Active && comp is { preparedForRemoval: false, lw_ties: not null };

        /// <summary>The lines on the colonist, null without a tie to a house that rules now.</summary>
        internal static string PawnLines(LivingWorldComponent comp, Pawn p)
        {
            if (!Shown(comp)) return null;
            var lines = new List<string>();
            var friends = new List<string>();
            foreach (HouseTie t in comp.lw_ties)
            {
                if (t.pawn != p || !t.Ours || Houses.ById(comp, t.houseId) is not { } record || Houses.SeatTown(comp, record) is not { } seat) continue;
                if (t.kind == HouseTieKind.Sworn) lines.Add("LW_Oath_Sworn".Translate(record.Lord(comp), seat.Label).Resolve());
                else if (t.kind == HouseTieKind.Friend) friends.Add("LW_Oath_HouseOf".Translate(record.house, seat.Label).Resolve());
            }
            if (friends.Count > 0) lines.Add("LW_Oath_Friend".Translate(friends.ToCommaList(useAnd: true)).Resolve());
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        /// <summary>Who of yours is tied to the house that has its seat in this town; whoever is sworn is not named again among the friends.</summary>
        internal static List<string> SeatLines(LivingWorldComponent comp, Settlement town)
        {
            var lines = new List<string>();
            if (!Shown(comp) || town?.Faction == null || Houses.For(comp.ExistingStateFor(town.Faction)) is not { } record || record.seatId != town.ID) return lines;
            List<HouseTie> here = comp.lw_ties.FindAll(t => t.houseId == record.id && t.Ours);
            List<HouseTie> sworn = here.FindAll(t => t.kind == HouseTieKind.Sworn);
            List<HouseTie> friends = here.FindAll(t => t.kind == HouseTieKind.Friend && !sworn.Exists(s => s.pawn == t.pawn));
            if (sworn.Count > 0) lines.Add("LW_Oath_SeatSworn".Translate(record.house, Names(sworn)).Resolve());
            if (friends.Count > 0) lines.Add("LW_Oath_SeatFriends".Translate(record.house, Names(friends)).Resolve());
            return lines;
        }

        /// <summary>A permit was used. Told only when it called fighters and its holder is sworn; the game marks it as used after they were sent.</summary>
        internal static void Notify_PermitUsed(FactionPermit permit)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!Shown(comp) || permit?.Faction == null || permit.Permit?.Worker is not RoyalTitlePermitWorker_CallAid
                || permit.Permit.royalAid?.pawnKindDef is { RaceProps.Humanlike: false }) return;
            HouseTie tie = comp.lw_ties.Find(t => t.kind == HouseTieKind.Sworn && t.Ours && t.factionId == permit.Faction.loadID
                && t.pawn.royalty?.AllFactionPermits.Contains(permit) == true);
            if (tie == null || Houses.ById(comp, tie.houseId) is not { } record) return;
            MessageLines.Send("LW_Oath_Call".Translate(record.Lord(comp), tie.pawn.LabelShort).Resolve(), tie.pawn, MessageTypeDefOf.NeutralEvent);
        }

        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp != null) comp.lw_ties = null;
        }
    }

    /// <summary>Reads only: the permit worker, its cost and whom it sends stay the game's.</summary>
    [HarmonyPatch(typeof(FactionPermit), nameof(FactionPermit.Notify_Used))]
    public static class Patch_FactionPermit_Notify_Used_Oaths
    {
        public static void Postfix(FactionPermit __instance)
        {
            try { Oaths.Notify_PermitUsed(__instance); }
            catch (System.Exception e) { LWLog.ErrorOnce("permit used: " + e, 0x4c570e07); }
        }
    }
}
