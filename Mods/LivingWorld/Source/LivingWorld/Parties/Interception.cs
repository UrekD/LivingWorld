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

        /// <summary>Kinds a road encounter can stop: the two marching raid bands and the returning raiders.</summary>
        internal static bool StopsOnRoad(PartyKindDef kind) => RaidBands.Is(kind) || kind == LWPartyDefOf.LW_Raiders;

        /// <summary>Called when a party enters a tile (and before it moves on).</summary>
        public static bool TryEncounter(WorldParty p)
        {
            if (p == null || p.encounterPending || LongEventHandler.AnyEventNowOrWaiting
                || !Find.Storyteller.difficulty.allowBigThreats || !StopsOnRoad(p.kind)
                || p.strength < 30f || Camps.IsCamp(p)) return false;
            World world = Find.World;
            foreach (Caravan c in world.worldObjects.Caravans)
            {
                if (c.Tile != p.Tile || !c.IsPlayerControlled) continue;
                if (Testing.AutoTest.Active && Testing.RoadChecks.IsTestCaravan(c)) continue;
                var crossing = new Crossing(world, p, p.Faction, c, p.Tile, p.phase, p.originId, p.destinationId,
                    p.destinationTile, p.mission, p.recordId, p.contextId, p.deferredDef, p.deferredParms, p.strengthPaid, p.strength);
                if (!crossing.Valid()) continue;
                if (TestNoMap) return Encounter(p, c);
                p.encounterPending = true;
                bool queued = false;
                try
                {
                    LongEventHandler.QueueLongEvent(crossing.Run, "GeneratingMapForNewEncounter", doAsynchronously: false, null);
                    queued = true;
                    return true;
                }
                finally
                {
                    if (!queued)
                    {
                        p.encounterPending = false;
                        p.ResumeCrossing();
                    }
                }
            }
            return false;
        }

        private sealed record Crossing(World World, WorldParty Band, Faction Sender, Caravan Caravan, PlanetTile Tile,
            PartyPhase Phase, int Origin, int Destination, PlanetTile Target, byte Mission, int Contract, int ContextId,
            IncidentDef Incident, IncidentParms Parms, float Paid, float Strength)
        {
            internal bool Valid() => World == Find.World && Find.Storyteller.difficulty.allowBigThreats
                && Sender is { defeated: false } && Band.Faction == Sender && Find.FactionManager.AllFactionsListForReading.Contains(Sender)
                && Sender.HostileTo(Faction.OfPlayer) && World.worldObjects.Contains(Band) && !Band.Destroyed
                && WorldParty.All.Contains(Band) && StopsOnRoad(Band.kind) && !Camps.IsCamp(Band)
                && Band.strength == Strength && Strength >= 30 && Band.strengthPaid == Paid && Band.Tile == Tile
                && Band.phase == Phase && Band.originId == Origin && Band.destinationId == Destination && Band.destinationTile == Target
                && Band.mission == Mission && Band.recordId == Contract && Band.contextId == ContextId
                && Band.deferredDef == Incident && ReferenceEquals(Band.deferredParms, Parms)
                && World.worldObjects.Contains(Caravan) && !Caravan.Destroyed && Caravan.Tile == Tile && Caravan.IsPlayerControlled
                && Caravan.PawnsListForReading.Any(x => !x.Dead && !x.Downed && x.RaceProps.Humanlike)
                && Tile.Valid && CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(Tile);

            internal void Run()
            {
                List<Pawn> enemies = new();
                bool committed = false;
                int avengerId = -1;
                Map map = null;
                IncidentContext ctx = null;
                try
                {
                    if (!Valid()) return;
                    Draw(Band, enemies);
                    if (enemies.Count == 0 || !Valid()) return;
                    ctx = Context(Band, Caravan, null, false);
                    string name = Band.Label;
                    if (!Valid()) return;
                    map = CaravanIncidentUtility.SetupCaravanAttackMap(Caravan, enemies, sendLetterIfRelatedPawns: false);
                    if (World != Find.World || !enemies.Any(x => x.Spawned && x.Map == map)) return;
                    committed = true;
                    avengerId = Commit(Band, ctx);
                    if (MakeEncounterLord(Sender, map, enemies, ctx) == null)
                        throw new System.InvalidOperationException("Encounter lord missing after entry");
                    Find.TickManager.Notify_GeneratedPotentiallyHostileMap();
                    Announce(Sender, enemies, ctx, name, Parms != null, Band.kind);
                }
                catch (System.Exception ex)
                {
                    LWLog.Warning($"Encounter setup interrupted for band {Band.ID}: {ex}");
                }
                finally
                {
                    try
                    {
                        if (World == Find.World)
                        {
                            if (!committed && enemies.Any(x => x.Spawned))
                            {
                                committed = true;
                                avengerId = Commit(Band, ctx);
                            }
                            Revenge.SettleReturn(avengerId, map);
                            if (!committed && Band.Spawned && !Band.Destroyed) Band.ResumeCrossing();
                            Release(World, enemies);
                        }
                    }
                    finally { Band.encounterPending = false; }
                }
            }
        }

        private static void Draw(WorldParty p, List<Pawn> enemies)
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
            int draw = 0;
            while (draw < GroupDraws && enemies.Count == 0)
            {
                if (TestEmptyDraws <= 0) enemies.AddRange(PawnGroupMakerUtility.GeneratePawns(parms));
                if (TestEmptyDraws > 0) TestEmptyDraws--;
                draw++;
            }
            LastDraws = draw;
            if (draw > 1 && Testing.AutoTest.Active) LWLog.Message($"[encounter] group of {f.Name}: {draw - 1} empty draw(s) before {enemies.Count} pawns");
        }

        private static IncidentContext Context(WorldParty p, Caravan caravan, Settlement relieved, bool camp)
        {
            return new IncidentContext
            {
                kind = ContextKind.Raid,
                originId = p.originId,
                originName = p.originName,
                factionId = p.Faction.loadID,
                partyId = p.ID,
                strengthPaid = !camp && relieved == null ? Bridge.InterceptionCredit(p) : p.strengthPaid,
                raidShareAssigned = !camp && relieved == null,
                points = p.strength,
                createdTicks = Find.TickManager.TicksGame,
                mapLabel = caravan.Label,
                defendedTownId = relieved?.ID ?? -1,
                lw_figureId = p.lw_figureId,
                campPartyId = camp ? p.ID : -1,
            };
        }

        /// <summary>Unused fighters and stock. World pawn GC protects former colonists, but can miss a family tie
        /// to a colonist on a map. Keep that relative until the game takes them out of the world pool again.</summary>
        internal static PawnDiscardDecideMode Unused(Pawn p)
        {
            if (p.Faction?.leader == p) return PawnDiscardDecideMode.KeepForever;
            if (PawnUtility.EverBeenColonistOrTameAnimal(p)) return PawnDiscardDecideMode.Decide;
            if (!p.Dead && p.relations?.RelatedPawns.Any(kin => !kin.Dead && kin.IsColonist) == true)
                return PawnDiscardDecideMode.KeepForever;
            return PawnDiscardDecideMode.Discard;
        }

        /// <summary>The drawn fighters no map took leave the encounter: nobody stays in no pawn list, where the save would lose them.</summary>
        private static void Release(World world, List<Pawn> enemies)
        {
            foreach (Pawn x in enemies)
                if (!x.Spawned && !x.Destroyed && x.holdingOwner == null && !world.worldPawns.Contains(x))
                    world.worldPawns.PassToWorld(x, Unused(x));
        }

        /// <summary>The band is spent on the encounter. Returns whose feud return it was (figure id, to settle once the lord is made), or -1.</summary>
        private static int Commit(WorldParty p, IncidentContext ctx)
        {
            LastContext = ctx;
            int avengerId = Revenge.TakeReturn(p.deferredParms);
            if (ctx != null) ctx.avengerId = avengerId;
            p.deferredParms = null;
            StatEncounters++;
            p.Disband();
            return avengerId;
        }

        /// <summary>The interception letter and chronicle wording for a party kind: by the marching kind, and an
        /// unresolved one reads as an armed party, never as a war band.</summary>
        internal static (string Label, string StoppedRaid, ChronicleEventDef Chronicle, string Record) Wording(PartyKindDef kind) =>
            kind != null && kind == LWPartyDefOf.LW_RaidingParty
                ? ("LW_InterceptLabelRaidingParty", "LW_InterceptStoppedRaidingParty", LWChronicleDefOf.LW_RaidingPartyIntercepted, "LW_Audit_EncounterRecordRaidingParty")
                : kind != null && kind == LWPartyDefOf.LW_WarBand
                    ? ("LW_InterceptLabel", "LW_InterceptStoppedRaid", LWChronicleDefOf.LW_WarBandIntercepted, "LW_Audit_EncounterRecord")
                    : ("LW_InterceptLabelNeutral", "LW_InterceptStoppedRaidNeutral", LWChronicleDefOf.LW_ArmedPartyIntercepted, "LW_Audit_EncounterRecordNeutral");

        internal static void Announce(Faction f, List<Pawn> enemies, IncidentContext ctx, string partyLabel, bool wasRaid, PartyKindDef bandKind)
        {
            var words = Wording(bandKind);
            TaggedString text = "LW_Audit_Encounter".Translate(ctx.mapLabel.Named("CARAVAN"), partyLabel.Named("PARTY"));
            if (wasRaid) text += "\n\n" + words.StoppedRaid.Translate();
            Find.LetterStack.ReceiveLetter(words.Label.Translate(), text, LetterDefOf.ThreatBig, enemies, f);
            LivingWorldComponent.Instance.chronicle.Record(words.Chronicle, words.Record.Translate(ctx.mapLabel.Named("CARAVAN"), f.Name.Named("FACTION")).Resolve(), Faction.OfPlayer, f, silent: true);
        }

        /// <summary>Tries at a group before an encounter gives up (a draw can come up empty).</summary>
        private const int GroupDraws = 5;

        /// <summary>Tests: the first this many draws count as empty (none is made), and <see cref="LastDraws"/> reads how many the last encounter tried.</summary>
        internal static int TestEmptyDraws, LastDraws;

        /// <summary>Tests: an encounter that got its group does not queue its map (its pawns are discarded): the case ends with nothing pending.</summary>
        internal static bool TestNoMap;

        /// <summary>Tests: runs with the drawn group just before its map is made, and the event runs at once instead of being queued. It throws, so that no map comes.</summary>
        internal static System.Action<List<Pawn>> TestBeforeMap;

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
            var enemies = new List<Pawn>();
            Draw(p, enemies);
            if (enemies.Count == 0) return false;
            bool wasRaid = p.deferredParms != null;
            var ctx = Context(p, caravan, relieved, camp);
            string partyLabel = p.Label;
            int avengerId = -1;
            int strength = Mathf.RoundToInt(p.strength);
            string line = BandSize.Share(Sieges.BrokenLine(p.strength), p.strength);
            if (camp)
            {
                p.campEngagedTick = Find.TickManager.TicksGame;
                Camps.StatAttacks++;
            }
            else if (relieved == null)
            {
                avengerId = Commit(p, ctx);
            }
            else
            {
                p.siegeEngagedTick = Find.TickManager.TicksGame;
                Sieges.StatReliefs++;
            }
            LastContext = ctx;
            if (TestNoMap)
            {
                foreach (Pawn x in enemies) Find.WorldPawns.PassToWorld(x, Unused(x));
                Revenge.SettleReturn(avengerId, null);
                return true;
            }
            World world = Find.World;
            System.Action meet = () =>
            {
                Map map = null;
                try
                {
                    TestBeforeMap?.Invoke(enemies);
                    map = CaravanIncidentUtility.SetupCaravanAttackMap(caravan, enemies, sendLetterIfRelatedPawns: false);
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
                            relieved.Label.Named("TOWN"), BandSize.Word(strength).Named("STRENGTH"), line.Named("LINE")), LetterDefOf.ThreatBig, enemies, f);
                        return; // no chronicle entry for an attack: only its outcome is written down
                    }
                    Announce(f, enemies, ctx, partyLabel, wasRaid, p.kind);
                }
                catch (System.Exception ex)
                {
                    LWLog.Warning($"Encounter setup interrupted for band {p.ID}: {ex}");
                }
                finally
                {
                    Revenge.SettleReturn(avengerId, map);
                    if (world == Find.World) Release(world, enemies);
                }
            };
            if (TestBeforeMap != null) meet();
            else LongEventHandler.QueueLongEvent(meet, "GeneratingMapForNewEncounter", doAsynchronously: false, null);
            return true;
        }

        /// <summary>The assault lord of an encounter's group, made under the context's scope (the bridge ties the lord to it) and measured: the combat power the group was made with.</summary>
        internal static Lord MakeEncounterLord(Faction f, Map map, List<Pawn> enemies, IncidentContext ctx)
        {
            Lord lord;
            var previous = Bridge.Scope;
            Bridge.Scope = ctx;
            try
            {
                lord = LordMaker.MakeNewLord(f, new LordJob_AssaultColony(f, canKidnap: true, canTimeoutOrFlee: true), map, enemies);
            }
            finally
            {
                Bridge.Scope = previous;
            }
            if (Bridge.ContextOf(lord) is IncidentContext made)
            {
                float sum = 0f;
                foreach (Pawn x in lord.ownedPawns) sum += x.kindDef?.combatPower ?? 40f; // after a warlord swap, with Notify_PawnExited's metric
                made.generatedPower = sum + made.exitedPower;
            }
            else if (ctx.defendedTownId >= 0) LWLog.ErrorOnce("encounter: no context for the lord of a relief", 0x4c570b01); // its outcome is lost (the siege resumes by itself)
            else if (ctx.campPartyId >= 0) LWLog.ErrorOnce("encounter: no context for the lord of a camp attack", 0x4c570b04); // its outcome is lost (the camp's engaged marker times out)
            else LWLog.Warning("encounter: no context for the lord (a faction the simulation does not track): the interception's raid-ended is not sent"); // only LW_RaidEnded is lost
            return lord;
        }
    }
}
