using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>Mercenary contracts: a town at war hires one of the colony's fighters, who travels with a colony party,
    /// fights a few days and walks home, usually paid and loaded with plunder.</summary>
    public static class Mercenaries
    {
        public static int StatContracts, StatFights;
        /// <summary>Tests: force the outcome (0 = paid, 1 = wounded, 2 = killed); -1 = roll.</summary>
        public static int TestOutcome = -1;

        public static bool CanGo(Pawn p) => TravelBlocker(p, true) == null;
        public static bool CanTravel(Pawn p) => TravelBlocker(p, false) == null;

        // Return a key so scanning candidates and explaining a refusal use exactly the same rules.
        internal static string TravelBlocker(Pawn p, bool fight)
        {
            if (p == null || p.Dead || p.Destroyed || p.Faction != Faction.OfPlayer) return "LW_Travel_Gone";
            if (!p.Spawned) return p.MapHeld == null ? "LW_Travel_Away" : "LW_Travel_Inside";
            if (p.Downed) return "LW_Travel_Downed";
            if (p.Drafted) return "LW_Travel_Drafted";
            if (p.InMentalState) return "LW_Travel_Mental";
            if (p.GetLord() != null) return "LW_Travel_Busy";
            if (p.IsQuestLodger() || p.IsBorrowedByAnyFaction() || MercenariesCompat.HiredByPlayer(p)) return "LW_Travel_Guest";
            if (p.health.summaryHealth.SummaryHealthPercent <= 0.9f) return "LW_Travel_Health";
            if (!fight) return null;
            if (HealthAIUtility.ShouldSeekMedicalRest(p)) return "LW_Travel_Rest";
            if (PregnancyUtility.GetPregnancyHediff(p) != null) return "LW_Travel_Pregnant";
            return p.WorkTagIsDisabled(WorkTags.Violent) ? "LW_Travel_Pacifist" : null;
        }

        /// <summary>The colony's best fighter who can be spared (see CanGo; never the last colonist).</summary>
        public static Pawn BestFighter(Map map)
        {
            // Someone grown must stay behind (a baby does not count).
            List<Pawn> colonists = map.mapPawns.FreeAdultColonistsSpawned.ToList();
            if (colonists.Count < 2) return null;
            return colonists.Where(CanGo)
                .OrderByDescending(p => FighterRisk.For(p).Unhurt).FirstOrDefault();
        }

        public static int PayFor(Map map) => Mathf.RoundToInt(Mathf.Clamp(StorytellerUtility.DefaultThreatPointsNow(map) * 0.8f, 250f, 1200f) / 10f) * 10;

        // The list and the eventual hire both require a member of the same pool as BestFighter.
        internal static string HireBlocker(Pawn fighter, ICollection<Pawn> adults) =>
            TravelBlocker(fighter, true) ?? (adults?.Contains(fighter) != true ? "LW_Travel_Adult"
                : adults.Count < 2 ? "LW_Travel_Last" : null);

        /// <summary>The colony agreed: the fighter sets out with a party of the colony to the town.</summary>
        public static WorldParty Hire(Pawn fighter, Faction employer, Settlement town, int pay)
        {
            if (PartyBudget.PlayerBlocker() is string reason)
            {
                MessageLines.Send(reason, MessageTypeDefOf.RejectInput, historical: false);
                return null;
            }
            Map map = fighter?.MapHeld;
            // Rechecked at acceptance: someone grown must still stay behind (the letter may have waited a day).
            string blocker = HireBlocker(fighter, map?.mapPawns.FreeAdultColonistsSpawned);
            blocker ??= map?.Parent is not Settlement ? "LW_Travel_Away"
                : !WorldParty.Owned(town, employer) ? "LW_Travel_Town" : null;
            if (blocker != null)
            {
                MessageLines.Send(blocker.Translate(fighter?.LabelShort ?? "?"), fighter, MessageTypeDefOf.RejectInput, historical: false);
                return null;
            }
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, (Settlement)map.Parent, town);
            p.targetFactionId = employer.loadID;
            p.mission = (byte)EnvoyMission.PlayerMercenary;
            p.pay = pay;
            p.scaleMercenaryHelp = true;
            p.strength = 30f;
            if (!p.Board(fighter))
            {
                p.Disband();
                return null;
            }
            StatContracts++;
            MessageLines.Send("LW_Merc_SetOut".Translate(fighter.Named("PAWN"), town.Label.Named("TOWN"), p.TicksToArrive().ToStringTicksToPeriod().Named("ETA")), new LookTargets(p), MessageTypeDefOf.NeutralEvent);
            return p;
        }

        /// <summary>Arrived: the fighting, and what comes of it.</summary>
        public static void Fight(LivingWorldComponent comp, WorldParty p, Faction employer)
        {
            Pawn fighter = p.Passengers.FirstOrDefault();
            if (fighter == null) return;
            // Days on the road: the employer may have turned on the colony or lost the town. No fight; they come home unpaid.
            if (employer == null || employer.HostileTo(Faction.OfPlayer) || (p.Destination as Settlement)?.Faction != employer)
            {
                TellTurnedBack(p, "LW_Merc_TurnedBack");
                return;
            }
            StatFights++;
            var risk = FighterRisk.For(fighter);
            int roll = risk.Roll();
            CompSettlementLife town = (p.Destination as Settlement)?.GetComponent<CompSettlementLife>();
            float help = 0f;
            if (town != null)
            {
                help = p.scaleMercenaryHelp ? risk.GarrisonHelp : 40f;
                town.garrison += help;
                town.fame = Mathf.Clamp(town.fame + 0.2f, -1f, 1f);
            }
            employer?.TryAffectGoodwillWith(Faction.OfPlayer, 8, canSendMessage: false, reason: LWHistoryDefOf.LW_FoughtOurEnemies);
            string key;
            if (roll == 2)
            {
                fighter.Kill(null);
                key = "LW_Merc_Killed";
                p.silver += p.pay / 2; // they send half the pay home with the body
            }
            else if (roll == 1)
            {
                Wound(fighter);
                key = "LW_Merc_Wounded";
                p.silver += p.pay;
            }
            else
            {
                key = "LW_Merc_Paid";
                p.silver += p.pay + Mathf.RoundToInt(Rand.Range(100f, 400f) / 10f) * 10;
            }
            Legends.Add(fighter, (roll == 2 ? "LW_Deed_MercFell" : "LW_Deed_Merc").Translate(p.Destination?.Label ?? "?").Resolve());
            TaggedString text = key.Translate(fighter.Named("PAWN"), (p.Destination?.Label ?? "?").Named("TOWN"), Mathf.RoundToInt(p.silver).Named("SILVER"));
            if (town != null) text += " " + "LW_Merc_Garrison".Translate(fighter.Named("PAWN"), Mathf.RoundToInt(help).Named("COUNT"));
            Find.LetterStack.ReceiveLetter((roll == 2 ? "LW_Merc_LabelDied" : "LW_Merc_Label").Translate(fighter.LabelShort), text, roll == 0 ? LetterDefOf.PositiveEvent : LetterDefOf.NegativeEvent, new LookTargets(p), employer);
        }

        /// <summary>No fight: the fighter comes home unpaid, and the colony hears why.</summary>
        internal static void TellTurnedBack(WorldParty p, string key)
        {
            if (p.Passengers.FirstOrDefault() is Pawn fighter)
                MessageLines.Send(key.Translate(fighter.Named("PAWN"), (p.Destination?.Label ?? "?").Named("TOWN")), new LookTargets(p), MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>A few wounds of battle on limbs and torso (never the head), dressed in the field: the held pawn is not
        /// ticked on the road, so untended wounds would only start bleeding when they walk back in.</summary>
        internal static void Wound(Pawn p)
        {
            HediffDef shot = DefDatabase<HediffDef>.GetNamedSilentFail("Gunshot") ?? HediffDefOf.Cut;
            int wounds = Rand.RangeInclusive(2, 3);
            for (int i = 0; i < wounds; i++)
            {
                // Parts as they are now, and never a wound that takes the part off (no fresh stump to bleed on the road).
                List<BodyPartRecord> parts = p.health.hediffSet.GetNotMissingParts(BodyPartHeight.Undefined, BodyPartDepth.Outside)
                    .Where(b => b.coverageAbs > 0f && !b.IsInGroup(BodyPartGroupDefOf.FullHead) && !b.IsInGroup(BodyPartGroupDefOf.UpperHead)
                                && p.health.hediffSet.GetPartHealth(b) > 4f).ToList();
                if (parts.Count == 0) break;
                BodyPartRecord part = parts.RandomElement();
                Hediff h = HediffMaker.MakeHediff(Rand.Bool ? shot : HediffDefOf.Cut, p, part);
                h.Severity = Mathf.Min(Rand.Range(3f, 7f), p.health.hediffSet.GetPartHealth(part) - 1f);
                p.health.AddHediff(h);
            }
            // Dressed in the field: every untended wound they carry home.
            foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
                if (h.TendableNow()) h.Tended(Rand.Range(0.3f, 0.6f), 1f);
        }
    }
}
