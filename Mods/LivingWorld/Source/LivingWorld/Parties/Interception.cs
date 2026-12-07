using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>
    /// A hostile war band that meets a player caravan on the world map fights it there (vanilla caravan ambush map)
    /// instead of marching on. A raid stopped this way never reaches the colony.
    /// </summary>
    public static class Interception
    {
        public static int StatEncounters;

        /// <summary>Called when a party enters a tile (and before it moves on).</summary>
        public static bool TryEncounter(WorldParty p)
        {
            if (p.kind != LWPartyDefOf.LW_WarBand || p.Faction == null || !p.Faction.HostileTo(Faction.OfPlayer) || p.strength < 30f || Camps.IsCamp(p)) return false; // a camp never intercepts
            Caravan caravan = null;
            foreach (Caravan c in Find.WorldObjects.Caravans)
            {
                if (!c.IsPlayerControlled || c.Tile != p.Tile) continue;
                if (Testing.AutoTest.Active && Testing.RoadChecks.IsTestCaravan(c)) continue; // the road job tests' caravans are not ambushed
                foreach (Pawn x in c.PawnsListForReading)
                    if (x.RaceProps.Humanlike && !x.Downed) caravan = c;
            }
            if (caravan == null || !CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(caravan.Tile)) return false;
            return Encounter(p, caravan);
        }

        /// <summary>Tries at a group before an encounter gives up (a draw can come up empty).</summary>
        private const int GroupDraws = 5;

        /// <summary>Tests: the first this many draws count as empty (none is made), and <see cref="LastDraws"/> reads how many the last encounter tried.</summary>
        internal static int TestEmptyDraws, LastDraws;

        /// <summary>Tests: an encounter that got its group does not queue its map (its pawns are discarded): the case ends with nothing pending.</summary>
        internal static bool TestNoMap;

        /// <summary>Tests: the context of the last encounter (not saved).</summary>
        internal static IncidentContext LastContext;

        /// <summary>
        /// The one encounter entry point: the band's pawns meet the caravan on a vanilla ambush map. An interception (<paramref name="relieved"/> null) disbands the party;
        /// the colony's attack on a siege camp (the town it besieges) leaves it standing, and its outcome is the siege's (<see cref="Sieges.Notify_ReliefEnded"/>); the colony's attack on a
        /// bandit camp (<paramref name="camp"/>) leaves it standing too, with its own letter and outcome (<see cref="Camps.Notify_AttackEnded"/>).
        /// </summary>
        internal static bool Encounter(WorldParty p, Caravan caravan, Settlement relieved = null, bool camp = false)
        {
            Faction f = p.Faction;
            var parms = new PawnGroupMakerParms
            {
                groupKind = PawnGroupKindDefOf.Combat,
                faction = f,
                points = System.Math.Max(p.strength, f.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat)),
                tile = p.Tile,
                generateFightersOnly = true,
            };
            // A draw can come up empty with no error (a group maker whose options all weigh nothing for these parms): draw again before giving up.
            List<Pawn> enemies = null;
            int draw = 0;
            while (draw < GroupDraws && (enemies == null || enemies.Count == 0))
            {
                enemies = TestEmptyDraws > 0 ? new List<Pawn>() : PawnGroupMakerUtility.GeneratePawns(parms).ToList();
                if (TestEmptyDraws > 0) TestEmptyDraws--;
                draw++;
            }
            LastDraws = draw;
            if (draw > 1 && Testing.AutoTest.Active) LWLog.Message($"[encounter] group of {f.Name}: {draw - 1} empty draw(s) before {enemies.Count} pawns");
            if (enemies.Count == 0) return false;
            bool wasRaid = p.deferredParms != null;
            var ctx = new IncidentContext
            {
                kind = ContextKind.Raid,
                originId = p.originId,
                originName = p.originName,
                factionId = f.loadID,
                partyId = p.ID,
                strengthPaid = p.strengthPaid,
                points = p.strength,
                createdTicks = Find.TickManager.TicksGame,
                mapLabel = caravan.Label,
                defendedTownId = relieved?.ID ?? -1,
                lw_figureId = p.lw_figureId,
                campPartyId = camp ? p.ID : -1,
            };
            string partyLabel = p.Label;
            int strength = Mathf.RoundToInt(p.strength), line = Mathf.RoundToInt(Sieges.BrokenLine(p.strength));
            if (camp)
            {
                p.campEngagedTick = Find.TickManager.TicksGame;
                Camps.StatAttacks++;
            }
            else if (relieved == null)
            {
                p.deferredParms = null;
                p.Disband();
                StatEncounters++;
            }
            else
            {
                p.siegeEngagedTick = Find.TickManager.TicksGame;
                Sieges.StatReliefs++;
            }
            LastContext = ctx;
            if (TestNoMap)
            {
                foreach (Pawn x in enemies) Find.WorldPawns.PassToWorld(x, PawnDiscardDecideMode.Discard);
                return true;
            }
            LongEventHandler.QueueLongEvent(() =>
            {
                Map map = CaravanIncidentUtility.SetupCaravanAttackMap(caravan, enemies, sendLetterIfRelatedPawns: false);
                MakeEncounterLord(f, map, enemies, ctx);
                Find.TickManager.Notify_GeneratedPotentiallyHostileMap();
                if (camp)
                {
                    Camps.Notify_AttackMapMade(p, map, enemies, caravan, strength);
                    return; // no chronicle entry for an attack: only its outcome is written down
                }
                if (relieved != null)
                {
                    Find.LetterStack.ReceiveLetter("LW_SiegeAttack_Label".Translate(), "LW_SiegeAttack_Text".Translate(caravan.Label.Named("CARAVAN"), f.Name.Named("FACTION"),
                        relieved.Label.Named("TOWN"), strength.Named("STRENGTH"), line.Named("LINE")), LetterDefOf.ThreatBig, enemies, f);
                    return; // no chronicle entry for an attack: only its outcome is written down
                }
                TaggedString text = "LW_InterceptText".Translate(caravan.Label.Named("CARAVAN"), partyLabel.Named("PARTY"), (ctx.originName ?? "?").Named("ORIGIN"));
                if (wasRaid) text += "\n\n" + "LW_InterceptStoppedRaid".Translate();
                Find.LetterStack.ReceiveLetter("LW_InterceptLabel".Translate(), text, LetterDefOf.ThreatBig, enemies, f);
                ChronicleEventDef def = LWChronicleDefOf.LW_WarBandIntercepted;
                LivingWorldComponent.Instance.chronicle.Record(def, def.text.Formatted(caravan.Label.Named("CARAVAN"), f.Name.Named("FACTION"),
                    (ctx.originName ?? "?").Named("ORIGIN")).Resolve(), Faction.OfPlayer, f, silent: true);
            }, "GeneratingMapForNewEncounter", doAsynchronously: false, null);
            return true;
        }

        /// <summary>The assault lord of an encounter's group, made under the context's scope (the bridge ties the lord to it) and measured: the combat power the group was made with.</summary>
        internal static Lord MakeEncounterLord(Faction f, Map map, List<Pawn> enemies, IncidentContext ctx)
        {
            Lord lord;
            Bridge.Scope = ctx;
            try
            {
                lord = LordMaker.MakeNewLord(f, new LordJob_AssaultColony(f, canKidnap: true, canTimeoutOrFlee: true), map, enemies);
            }
            finally
            {
                Bridge.Scope = null;
            }
            if (Bridge.ContextOf(lord) is IncidentContext made)
            {
                float sum = 0f;
                foreach (Pawn x in lord.ownedPawns) sum += x.kindDef?.combatPower ?? 40f; // after a warlord swap, with Notify_PawnExited's metric
                made.generatedPower = sum;
            }
            else if (ctx.defendedTownId >= 0) LWLog.ErrorOnce("encounter: no context for the lord of a relief", 0x4c570b01); // its outcome is lost (the siege resumes by itself)
            else if (ctx.campPartyId >= 0) LWLog.ErrorOnce("encounter: no context for the lord of a camp attack", 0x4c570b04); // its outcome is lost (the camp's engaged marker times out)
            else LWLog.Warning("encounter: no context for the lord (a faction the simulation does not track): the interception's raid-ended is not sent"); // only LW_RaidEnded is lost
            return lord;
        }
    }
}
