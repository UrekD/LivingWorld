using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>How the colony treated somebody it held, as far as the mod can tell on the day they left. Saved by name, append only.</summary>
    public enum Treatment : byte { Unknown, Well, Badly }

    /// <summary>
    /// The colony's prisoners who left without being set free: sent home for silver or for peace, or escaped. They are known people, but they owe the
    /// colony nothing: no gift and no help inside their town. They may come with visitors; who was treated badly, who escaped and whoever is of a people
    /// that is always an enemy comes with a war band, in the place of one ordinary fighter.
    /// </summary>
    public static partial class Figures
    {
        /// <summary>The places of these people, apart from the <see cref="MaxFigures"/> of the others: a colony with many prisoners forgets no merchant for them.</summary>
        internal const int MaxOnceHeld = 12;
        private const int OnceHeldMinFighters = 3;
        internal static int StatOnceHeldVisits, StatOnceHeldRides;
        /// <summary>Tests: whoever was held comes along when possible.</summary>
        internal static bool TestForceOnceHeld;

        /// <summary>A prisoner leaves for ransom or peace, or has escaped: remembered as that from this day on. Whoever was known as something else before
        /// (a merchant, a warlord, a colonist's parent) stays that, with the day among their deeds.</summary>
        internal static Figure RegisterOnceHeld(PrisonerRecord r, Faction people, FigureRole how, int silver = 0, ChronicleEntry entry = null, Settlement receivingTown = null)
        {
            Pawn p = r?.pawn;
            if (!LivingWorldMod.Settings.figures || p == null || p.Dead || p.Discarded || people == null || p.Faction != people) return null;
            Figure f = Of(p);
            if (f == null)
            {
                Settlement home = Commissions.IssuerTown(r.homeId, people) ?? receivingTown
                    ?? (Neighbourhood.Home is Map colony ? Bridge.NearestSettlement(people, colony.Tile) : null);
                f = Register(p, how, home);
                if (f == null) return null;
                f.visits = 1;
            }
            else if (f.role == FigureRole.Freed || f.OnceHeld)
            {
                if (!f.OnceHeld) PruneOnceHeld(LivingWorldComponent.Instance);
                f.role = how;
                f.sinceTicks = SimClock.Now;
                f.friends.Clear();
            }
            AddDeed(f, entry);
            if (f.OnceHeld)
            {
                f.tradedSilver = silver;
                f.treated = TreatedBadly(p) ? Treatment.Badly : TreatedWell(p) ? Treatment.Well : Treatment.Unknown;
            }
            ResetCache();
            return f;
        }

        /// <summary>What their own body and mind still tell: an organ taken, a botched operation, a colonist's blow or hunger. The game keeps no blow
        /// between enemies, so the wounds of the raid they came with do not count.</summary>
        private static bool TreatedBadly(Pawn p)
        {
            if (p.health?.hediffSet?.GetFirstHediffOfDef(HediffDefOf.Malnutrition) is { Severity: >= 0.2f }) return true;
            if (p.needs?.mood?.thoughts?.memories?.Memories is not { } memories) return false;
            foreach (Thought_Memory m in memories)
                if (m.def == ThoughtDefOf.MyOrganHarvested || m.def == ThoughtDefOf.BotchedMySurgery
                    || m.def == ThoughtDefOf.HarmedMe && m.otherPawn?.Faction == Faction.OfPlayer) return true;
            return false;
        }

        /// <summary>They remember a colonist fondly for what was done and said; a pretty face is no treatment.</summary>
        private static bool TreatedWell(Pawn p) => p.needs?.mood?.thoughts?.memories?.Memories is { } memories
            && memories.OfType<Thought_MemorySocial>().Where(m => m.otherPawn?.Faction == Faction.OfPlayer).GroupBy(m => m.otherPawn).Any(g => g.Sum(m => m.OpinionOffset()) >= 10f);

        /// <summary>The colonists they like. Vanilla counts no liking between enemies: their own thoughts still tell.</summary>
        private static IEnumerable<Pawn> LikedColonists(Pawn p, Map map)
        {
            if (p.relations == null) yield break;
            foreach (Pawn c in new List<Pawn>(map != null ? map.mapPawns.FreeColonists : PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists))
                if (Mathf.Max(p.relations.OpinionOf(c), p.needs?.mood?.thoughts.TotalOpinionOffset(c) ?? 0) >= 10) yield return c;
        }

        /// <summary>Makes room among themselves: the dead and gone first, then who came least, then who left longest ago.</summary>
        private static void PruneOnceHeld(LivingWorldComponent comp)
        {
            while (comp.figures.Count(f => f.OnceHeld) >= MaxOnceHeld)
            {
                Figure least = null;
                foreach (Figure f in comp.figures)
                {
                    if (!f.OnceHeld || f.id == PruneProtectId || FollowedAlive(f) || HeldCaptive(f) || Pending(f) || f.pawn?.Spawned == true) continue;
                    if (least == null || Room(f).CompareTo(Room(least)) < 0) least = f;
                }
                if (least == null) break;
                Forget(comp, least);
            }

            static (bool, int, int) Room(Figure f) => (f.Alive, f.visits, f.sinceTicks);
        }

        /// <summary>Somebody free to come along with a group from this town: of this town, or of one their people have lost. Who came least goes first.</summary>
        private static Figure OnceHeldFrom(Settlement home, Faction people, Predicate<Figure> fits)
        {
            Figure best = null;
            foreach (Figure f in List)
            {
                if (!f.OnceHeld || f.factionId != people.loadID || !f.Available || !fits(f)
                    || f.homeId != home.ID && Commissions.IssuerTown(f.homeId, people) != null) continue;
                if (best == null || (f.visits, f.sinceTicks).CompareTo((best.visits, best.sinceTicks)) < 0) best = f;
            }
            return best;
        }

        /// <summary>Somebody sent home for silver or peace comes along with a visit from their town: one line says who they are. They bring nothing.</summary>
        private static bool OnceHeldVisits(Lord lord, Settlement home)
        {
            if (Commissions.IssuerTown(home.ID, lord.faction) != home) return false;
            Figure f = OnceHeldFrom(home, lord.faction, k => k.role != FigureRole.Escaped && k.treated != Treatment.Badly);
            if (f == null || !(TestForceOnceHeld || Rand.Chance(0.5f))) return false;
            Pawn stand = null;
            foreach (Pawn p in lord.ownedPawns)
                if (p.RaceProps.Humanlike && p.Spawned && !p.mindState.wantsToTradeWithColony && (stand == null || p.ageTracker.AgeBiologicalYears < stand.ageTracker.AgeBiologicalYears)) stand = p;
            if (stand == null || !Swap(lord, stand, f.pawn, asTrader: false)) return false;
            StatOnceHeldVisits++;
            CameBack(f, lord, home, "LW_OnceHeld_Visit", MessageTypeDefOf.NeutralEvent);
            return true;
        }

        /// <summary>Somebody with a score to settle rides with a war band of their town, in the place of an ordinary fighter of like strength: the band is no
        /// bigger for it, and its strongest fighter, its leader and everybody known stay. Certain the first time, then now and then.</summary>
        private static void OnceHeldRides(Lord lord, Settlement home)
        {
            Faction people = lord.faction;
            if (people == null || lord.Map is not { IsPlayerHome: true } || !people.HostileTo(Faction.OfPlayer) || Commissions.IssuerTown(home.ID, people) != home) return;
            Figure f = OnceHeldFrom(home, people, k => (k.role == FigureRole.Escaped || k.treated == Treatment.Badly || people.def.permanentEnemy) && CanRide(k.pawn));
            if (f == null || !(TestForceOnceHeld || f.visits <= 1 || Rand.Chance(0.5f))) return;
            int fighters = 0;
            Pawn strongest = null, stand = null;
            foreach (Pawn p in lord.ownedPawns)
                if (p.RaceProps.Humanlike)
                {
                    fighters++;
                    if (strongest == null || p.kindDef.combatPower > strongest.kindDef.combatPower) strongest = p;
                }
            if (fighters < OnceHeldMinFighters) return;
            float own = f.pawn.kindDef.combatPower;
            foreach (Pawn p in lord.ownedPawns)
            {
                float power = p.kindDef.combatPower;
                if (!p.RaceProps.Humanlike || !p.Spawned || p.Downed || p == strongest || power < own * 0.5f || power > own * 2f || !Ordinary(p)) continue;
                // Do not take an armed fighter out of the band if the escapee cannot use their weapon.
                if (f.pawn.equipment.Primary == null && (p.equipment?.Primary is not { } weapon || !EquipmentUtility.CanEquip(weapon, f.pawn))) continue;
                if (stand == null || Mathf.Abs(power - own) < Mathf.Abs(stand.kindDef.combatPower - own)) stand = p;
            }
            if (stand == null) return;
            var handed = new List<ThingWithComps>();
            HandGear(stand, f.pawn, handed);
            if (!Swap(lord, stand, f.pawn, asTrader: false))
            {
                TakeBack(f.pawn, stand, handed);
                return;
            }
            StatOnceHeldRides++;
            CameBack(f, lord, home, "LW_OnceHeld_Band", MessageTypeDefOf.ThreatSmall);
        }

        private static bool CanRide(Pawn p) => Grown(p) && !p.Downed && p.equipment != null && !p.WorkTagIsDisabled(WorkTags.Violent)
            && p.health.capacities.CapableOf(PawnCapacityDefOf.Moving) && p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation);

        /// <summary>A fighter the band can do without: nobody the world or the colony knows, and not one its plan of attack needs.</summary>
        private static bool Ordinary(Pawn p) => p.Faction?.leader != p && !ShouldKeep(p) && Of(p) == null && !PawnUtility.EverBeenColonistOrTameAnimal(p)
            && p.relations?.RelatedToAnyoneOrAnyoneRelatedToMe != true && !p.kindDef.canBeSapper && !p.kindDef.isGoodBreacher;

        /// <summary>The colony took their weapon when it took them: they carry that of the fighter they replace, and wear what fits over their own.</summary>
        private static void HandGear(Pawn from, Pawn to, List<ThingWithComps> handed)
        {
            if (to.equipment.Primary == null)
            {
                ThingWithComps weapon = from.equipment.Primary; // checked when choosing the fighter
                from.equipment.Remove(weapon);
                to.equipment.AddEquipment(weapon);
                handed.Add(weapon);
            }
            if (from.apparel == null || to.apparel == null) return;
            foreach (Apparel worn in new List<Apparel>(from.apparel.WornApparel))
            {
                if (from.apparel.IsLocked(worn) || !EquipmentUtility.CanEquip(worn, to) || !worn.PawnCanWear(to, ignoreGender: true)
                    || !ApparelUtility.HasPartsToWear(to, worn.def) || !to.apparel.CanWearWithoutDroppingAnything(worn.def)) continue;
                from.apparel.Remove(worn);
                to.apparel.Wear(worn, dropReplacedApparel: false);
                handed.Add(worn);
            }
        }

        private static void TakeBack(Pawn from, Pawn to, List<ThingWithComps> handed)
        {
            foreach (ThingWithComps thing in handed)
                if (thing is Apparel worn)
                {
                    from.apparel.Remove(worn);
                    to.apparel.Wear(worn, dropReplacedApparel: false);
                }
                else
                {
                    from.equipment.Remove(thing);
                    to.equipment.AddEquipment(thing);
                }
        }

        private static void CameBack(Figure f, Lord lord, Settlement home, string key, MessageTypeDef type)
        {
            f.visits++;
            HomeLost(f.pawn, home);
            RecordColonyVisit(f, lord);
            MessageLines.Send(OnceHeldMessage(f, home, key), f.pawn, type);
        }

        /// <summary>How they left the colony, when, and how it treated them (the People page, the export); null for everybody else.</summary>
        internal static string HeldLine(Figure f)
        {
            if (!f.OnceHeld) return null;
            string line = ("LW_People_Held_" + f.role).Translate(Mathf.RoundToInt(f.tradedSilver).Named("SILVER"),
                GenDate.DateFullStringAt(LegendsExport.SimToAbs(f.sinceTicks), Vector2.zero).Named("DATE")).Resolve();
            return f.treated == Treatment.Unknown ? line : line + " " + ("LW_People_Treated_" + f.treated).Translate().Resolve();
        }

        /// <summary>Who they are, what they were to the colony, and how their people take it.</summary>
        internal static TaggedString OnceHeldMessage(Figure f, Settlement home, string key)
        {
            Faction people = f.pawn.Faction;
            bool band = key == "LW_OnceHeld_Band";
            string mood = band && f.treated == Treatment.Badly ? "Badly"
                : band && people.def.permanentEnemy ? "Pirate"
                : HouseRecord.HasTitleOf(f.pawn, people) ? "Noble"
                : people.def.techLevel <= TechLevel.Neolithic ? "Tribe" : "Other";
            return key.Translate(f.pawn.Named("PAWN"), home.Label.Named("HOME"),
                ("LW_OnceHeld_Was_" + f.role).Translate(Mathf.RoundToInt(f.tradedSilver).Named("SILVER")).Named("WAS"),
                (key + "_" + mood).Translate(f.pawn.Named("PAWN")).Named("MOOD"));
        }
    }
}
