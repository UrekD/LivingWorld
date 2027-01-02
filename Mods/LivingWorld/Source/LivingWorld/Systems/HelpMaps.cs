using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using RimWorld.BaseGen;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>
    /// How a help map came out. The first that applies stands; only <see cref="Betrayed"/> takes the place of another, and <see cref="Left"/> is open again when one of the colony strikes an attacker
    /// (a second caravan came and fights, or somebody is back on their feet).
    /// </summary>
    public enum HelpResult : byte { Open, Held, Left, Fallen, Betrayed }

    /// <summary>Where a caravan comes in, seen from the town: away from the attackers, along a side, or close to where they strike. What the country does not allow becomes the one before it.</summary>
    public enum HelpSide : byte { Far, Side, Near }

    /// <summary>
    /// The map of a town that the colony entered to help it. The record is the town's protection: while it is there the game cannot make a ruin of the town, whatever
    /// happens on the map. It is written before the map is made and goes only when the map is gone (<see cref="HelpMaps.Tick"/>).
    /// </summary>
    public class HelpMap : IExposable
    {
        public int schemaVersion = 1, id = -1, townId = -1;
        /// <summary>The map's unique ID; -1 while it is being made.</summary>
        public int mapId = -1;
        public int threatId = -1;
        /// <summary>The town's owner at entry (<see cref="Faction.loadID"/>).</summary>
        public int ownerId = -1;
        public TownThreatKind kind;
        /// <summary>The animal of the pack by def name, as in <see cref="TownThreat.animal"/>.</summary>
        public string animal;
        /// <summary>Who takes part, by thing ID. Whoever else fights on this map is not part of the threat.</summary>
        public List<int> attackers = new List<int>(), defenders = new List<int>();
        /// <summary>The power placed on both sides (sums of <see cref="PawnKindDef.combatPower"/>).</summary>
        public float attackPower, defencePower;
        /// <summary>The town's grounds, its buildings in them at entry, and where the attackers came in.</summary>
        public CellRect rect;
        public int buildings;
        public IntVec3 pack = IntVec3.Invalid;
        /// <summary>The town's garrison and both sides of the abstract fight at entry.</summary>
        public float garrison, attack, defence;
        public int entryTick;
        /// <summary>The ticks the abstract fight has left, and how much of it is over: both stand still while the map is open.</summary>
        public int left;
        public float progress;
        /// <summary>The damage done to the attackers by the colony and by the town, and the last tick an attacker hit somebody or was hit.</summary>
        public float damageByColony, damageByTown;
        public int contactTick;
        public HelpResult result;
        /// <summary>The power of all the defenders placed, with the crews of the mortars.</summary>
        public float placedPower;
        /// <summary>The colonists who struck an attacker, by thing ID.</summary>
        public List<int> helpers = new List<int>();
        /// <summary>
        /// The map is about to go, and this is how it stood: what is left of both sides (shares of the power placed; a downed defender counts half) and the scar. The town's own numbers
        /// take it over at the first count without the map (<see cref="HelpMaps.CloseUp"/>), once.
        /// </summary>
        public bool closed;
        public float attackersLeft = 1f, defendersLeft = 1f, scar;
        /// <summary>The town's soldiers fell, or nobody of the colony stood for a while, and the pack has given up on the colony's people who stayed or came later: it is beaten all the same.</summary>
        public bool driven;
        /// <summary>Goodwill the town let go for stray shots, and the explosions that were let go whole, by thing ID (<see cref="HelpMaps.Forgives"/>).</summary>
        public int forgiven;
        public List<int> blasts = new List<int>();
        /// <summary>Those of the defenders who once were of the colony, and the weapons they got from the town for this fight, by thing ID: all else they carry is their own.</summary>
        public List<int> formers = new List<int>(), lent = new List<int>();
        /// <summary>Where the last caravan came in, and how many have: each one's side is rolled from its number.</summary>
        public HelpSide side;
        public int entries;

        public void ExposeData()
        {
            Scribe_Values.Look(ref schemaVersion, "schema", 1);
            Scribe_Values.Look(ref id, "id", -1);
            Scribe_Values.Look(ref townId, "town", -1);
            Scribe_Values.Look(ref mapId, "map", -1);
            Scribe_Values.Look(ref threatId, "threat", -1);
            Scribe_Values.Look(ref ownerId, "owner", -1);
            Scribe_Values.Look(ref kind, "kind");
            Scribe_Values.Look(ref animal, "animal");
            Scribe_Collections.Look(ref attackers, "attackers", LookMode.Value);
            Scribe_Collections.Look(ref defenders, "defenders", LookMode.Value);
            Scribe_Values.Look(ref attackPower, "attackPower");
            Scribe_Values.Look(ref defencePower, "defencePower");
            Scribe_Values.Look(ref rect, "rect");
            Scribe_Values.Look(ref buildings, "buildings");
            Scribe_Values.Look(ref pack, "pack", IntVec3.Invalid);
            Scribe_Values.Look(ref garrison, "garrison");
            Scribe_Values.Look(ref attack, "attack");
            Scribe_Values.Look(ref defence, "defence");
            Scribe_Values.Look(ref entryTick, "entry");
            Scribe_Values.Look(ref left, "left");
            Scribe_Values.Look(ref progress, "progress");
            Scribe_Values.Look(ref damageByColony, "damageByColony");
            Scribe_Values.Look(ref damageByTown, "damageByTown");
            Scribe_Values.Look(ref contactTick, "contact");
            Scribe_Values.Look(ref result, "result");
            Scribe_Values.Look(ref driven, "driven");
            Scribe_Values.Look(ref placedPower, "placedPower");
            Scribe_Collections.Look(ref helpers, "helpers", LookMode.Value);
            Scribe_Values.Look(ref closed, "closed");
            Scribe_Values.Look(ref attackersLeft, "attackersLeft", 1f);
            Scribe_Values.Look(ref defendersLeft, "defendersLeft", 1f);
            Scribe_Values.Look(ref scar, "scar");
            Scribe_Values.Look(ref forgiven, "forgiven");
            Scribe_Collections.Look(ref blasts, "blasts", LookMode.Value);
            Scribe_Collections.Look(ref formers, "formers", LookMode.Value);
            Scribe_Collections.Look(ref lent, "lent", LookMode.Value);
            Scribe_Values.Look(ref side, "side");
            Scribe_Values.Look(ref entries, "entries");
            if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
            helpers ??= new List<int>();
            blasts ??= new List<int>();
            formers ??= new List<int>();
            lent ??= new List<int>();
            attackers ??= new List<int>();
            defenders ??= new List<int>();
        }
    }

    /// <summary>A faction thanked the colony for its help against a threat at one of its towns.</summary>
    public class ThreatCredit : IExposable
    {
        public int factionId = -1, tick;

        public void ExposeData()
        {
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref tick, "tick");
        }
    }

    /// <summary>
    /// The colony fights beside a town that is under threat, on the town's own map (specs/town-threats.md, section 4). The map is made in the middle of the abstract fight:
    /// the garrison that is left, the attackers in the same proportion, the damage and the dead so far. One help map at a time. Live game time only.
    /// </summary>
    public static class HelpMaps
    {
        internal const int CountInterval = 60;
        private const int PlaceSeed = 0x4c570bbd, EntrySeed = 0x4c570bbf;
        private const int MinAttackers = 2, MaxAttackers = 60, MaxBodies = 15;
        /// <summary>Attackers that hit nobody for this long, and were not hit, are driven off.</summary>
        private const int DrivenOffTicks = 4 * GenDate.TicksPerHour;
        /// <summary>After the map closes, the abstract fight has at least this long to go.</summary>
        private const int MinLeft = 6 * GenDate.TicksPerHour;
        /// <summary>How far outside the grounds the attackers stand, in the order tried.</summary>
        private static readonly int[] PackDistances = { 15, 12, 18, 10, 20 };

        /// <summary>The map being made for a record, and what <see cref="TownMaps"/> has to know and tells back. Null at any other time.</summary>
        internal sealed class Entry
        {
            internal HelpMap record;
            internal float scar;
            internal Lord lord;
            /// <summary>Set when the town's step took our full path: without it the map is not ours to use.</summary>
            internal TownMapStats stats;
        }

        private static Entry entering;

        /// <summary>Tests: called on the finished map, before anybody on it is looked at; an exception here is a failed generation.</summary>
        internal static Action<Map> TestPlacing;
        /// <summary>Tests: the side every caravan comes in on, as far as the country allows.</summary>
        internal static HelpSide? TestSide;
        /// <summary>Tests: how many attackers there are and where they strike.</summary>
        internal static (int count, IntVec3 spot)? TestPack;
        /// <summary>Test counters, never reset.</summary>
        internal static int StatEntered, StatFailed, StatClosed;

        // ---- The protection --------------------------------------------------------------------------------------

        /// <summary>
        /// A help map of this town is open or being made: the town cannot be defeated, stormed or taken from it. Asked by both hooks against the ruin
        /// (<see cref="Patch_SettlementDefeatUtility_CheckDefeated"/>, <see cref="Patch_SettlementDefeatUtility_IsDefeated"/>), each enough alone; from the saved list, no cache.
        /// </summary>
        internal static bool Protects(Settlement town)
        {
            if (town == null || LivingWorldComponent.Instance?.lw_helpMaps is not { } list) return false;
            foreach (HelpMap r in list)
                if (r.mapId < 0 ? r.townId == town.ID : town.Map?.uniqueID == r.mapId) return true;
            return false;
        }

        internal static bool Protects(Map map) => Of(map) != null;

        /// <summary>The record of this map, or null.</summary>
        internal static HelpMap Of(Map map)
        {
            if (map == null || LivingWorldComponent.Instance?.lw_helpMaps is not { } list) return null;
            foreach (HelpMap r in list)
                if (r.mapId == map.uniqueID || r.mapId < 0 && map.Parent?.ID == r.townId) return r;
            return null;
        }

        /// <summary>The abstract fight of this threat stands still: its town has a help map.</summary>
        internal static bool Holds(TownThreat threat)
        {
            if (LivingWorldComponent.Instance?.lw_helpMaps is not { } list) return false;
            foreach (HelpMap r in list)
                if (r.threatId == threat.id) return true;
            return false;
        }

        /// <summary>The colony's people are on this threat's map: its record, else null.</summary>
        internal static HelpMap VisitOf(TownThreat threat)
        {
            if (LivingWorldComponent.Instance?.lw_helpMaps is not { } list) return null;
            foreach (HelpMap r in list)
                if (r.threatId == threat.id && MapOf(r) != null) return r;
            return null;
        }

        private static Map MapOf(HelpMap r)
        {
            foreach (Map m in Find.Maps)
                if (r.mapId < 0 ? m.Parent?.ID == r.townId : m.uniqueID == r.mapId) return m;
            return null;
        }

        /// <summary>The town whose help map is open, or null.</summary>
        internal static Settlement OpenTown(LivingWorldComponent comp)
        {
            if (comp?.lw_helpMaps != null)
                foreach (HelpMap r in comp.lw_helpMaps)
                    if (MapOf(r)?.Parent is Settlement town) return town;
            return null;
        }

        // ---- Going in --------------------------------------------------------------------------------------------

        /// <summary>
        /// Why the colony cannot help this town now (null: it can). Words for the log and the tests; the button has its own for each (<see cref="Gizmos"/>). Without
        /// <paramref name="slot"/> it does not matter that the colony's people are in another town.
        /// </summary>
        internal static string Refusal(LivingWorldComponent comp, Settlement town, int now, bool slot = true)
        {
            if (SimClock.InHistory || comp?.CanAllocate != true || comp.preparedForRemoval || LivingWorldMod.PreparingForRemoval) return "off";
            if (town == null || !town.Spawned || TownThreats.Of(comp, town.ID) is not { } threat) return "no threat";
            if (!TownThreats.Enabled || threat.phase == TownThreatPhase.Fight && now >= threat.endTick) return "over";
            if (threat.kind != TownThreatKind.Manhunters) return "kind";
            if (threat.visited) return "visited";
            if (slot && comp.lw_helpMaps is { Count: > 0 }) return "slot";
            Faction owner = town.Faction;
            // A faction without goodwill turns on the colony at the first stray shot.
            if (owner == null || owner.IsPlayer || owner.def.permanentEnemy || owner.HostileTo(Faction.OfPlayer) || !owner.HasGoodwill || owner.factionHostileOnHarmByPlayer) return "hostile";
            if (Sides.ShutTo(owner)) return "shut"; // the colony stands against them in a war
            // The game looks for a map by its tile first, so the one it finds could be somebody else's.
            if (town.HasMap || Current.Game.FindMap(town.Tile) != null || Find.WorldObjects.MapParentAt(town.Tile) != town) return "map";
            if (town.EnterCooldownBlocksEntering()) return "cooldown";
            CompSettlementLife life = town.GetComponent<CompSettlementLife>();
            if (!TownMaps.Eligible(town) || KcsgCompat.Expected && !KcsgCompat.Active) return "town map";
            foreach (WorldParty band in WorldParty.All)
                if (band.Besieging && !band.Destroyed && band.Destination == town) return "siege";
            if (TownMaps.HelpPoints(life, KcsgCompat.Generates(owner) ? KcsgCompat.GroupKind() : null, out bool few) is not float points) return "town map";
            if (few) return "few defenders";
            PawnKindDef kind = AnimalOf(threat.animal);
            if (kind == null || !(kind.combatPower > 0f)) return "no attackers";
            (float attack, float defence) = TownThreats.SidesAt(threat, life, now);
            return Mathf.RoundToInt(points * attack / defence / kind.combatPower) < MinAttackers ? "few attackers" : null;
        }

        private static PawnKindDef AnimalOf(string name) => DefDatabase<PawnKindDef>.GetNamedSilentFail(name ?? "");

        /// <summary>
        /// The caravan joins the fight at the town it stands at: null when it is in, else why it still stands outside. First the record, then the map, then a look at who stands on
        /// it, and only then the caravan. When the map fails, it is closed again and the threat goes on as if nobody had come. A caravan that comes later joins the open map, whatever became
        /// of the fight: the result stands by then.
        /// </summary>
        internal static string TryEnter(Caravan caravan, Settlement town)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (caravan is not { Spawned: true } || town == null || caravan.Tile != town.Tile) return "not here";
            if (Of(town.Map) is { } open)
            {
                if (town.Faction?.HostileTo(Faction.OfPlayer) != false) return "hostile"; // else also after the fight: somebody can lie downed there
                if (!HookGuard.AskHelpMap()) return "no guard";
                return Enter(caravan, town.Map, open);
            }
            int now = Find.TickManager.TicksGame;
            if (Refusal(comp, town, now) is string why) return why;
            if (!HookGuard.AskHelpMap()) return "no guard"; // with both hooks dead the game would make a ruin of the town at the next pawn that falls
            TownThreat threat = TownThreats.Of(comp, town.ID);
            CompSettlementLife life = town.GetComponent<CompSettlementLife>();
            (TownThreatPhase phase, int fight, int end) before = (threat.phase, threat.fightTick, threat.endTick);
            HelpMap r = null;
            List<Pawn> people = caravan.PawnsListForReading.ToList();
            string failed;
            try
            {
                // In the warning the fight starts now, with nothing lost yet; in the fight the losses are written up to now.
                if (threat.phase == TownThreatPhase.Warning) TownThreats.BeginFight(threat, life, now);
                else TownThreats.TakeLosses(threat, life, now);
                if (Refusal(comp, town, now) is string late) // these losses can leave too few to make a fight of
                {
                    (threat.phase, threat.fightTick, threat.endTick) = before;
                    return late;
                }
                r = new HelpMap
                {
                    id = comp.NextId(), townId = town.ID, threatId = threat.id, ownerId = town.Faction.loadID, kind = threat.kind, animal = threat.animal,
                    garrison = life.garrison, attack = threat.AttackAt(now), defence = threat.DefenceAt(now),
                    entryTick = now, contactTick = now, left = Mathf.Max(MinLeft, threat.endTick - now), progress = threat.Progress(now),
                };
                (comp.lw_helpMaps ??= new List<HelpMap>()).Add(r);
                entering = new Entry { record = r, scar = Mathf.Max(life.Scar(), TownThreats.TuningOf(threat.kind).scar * r.progress) };
                Map map = GetOrGenerateMapUtility.GetOrGenerateMap(town.Tile, null);
                if (map?.Parent == town) r.mapId = map.uniqueID;
                failed = r.mapId < 0 ? "map" : Place(r, threat, town.Faction, map);
                if (failed == null)
                {
                    HoldStill(r, map, now);
                    if (!HookGuard.AskHelpMap()) failed = "no guard";
                    else failed = Enter(caravan, map, r);
                }
            }
            catch (Exception e)
            {
                failed = "error";
                LWLog.Error($"help map of {town.Label}: {e}");
            }
            finally
            {
                entering = null;
            }
            // Whatever went wrong: with one of the colony's people on it the map stays.
            if (r != null && AnyOn(people, MapOf(r)))
            {
                threat.visited = true;
                StatEntered++;
                if (Testing.AutoTest.Active)
                    LWLog.Message($"[help] {town.Label}: in at {r.progress:P0} of the fight, {r.attackers.Count} {r.animal} ({r.attackPower:F0}) against {r.defenders.Count} ({r.defencePower:F0}), attack {r.attack:F0}, defence {r.defence:F0}");
                return null;
            }
            StatFailed++;
            (threat.phase, threat.fightTick, threat.endTick) = before;
            if (r != null) Withdraw(comp, r);
            if (Testing.AutoTest.Active) LWLog.Message($"[help] {town.Label}: no map to help on ({failed})");
            return failed;
        }

        // ---- The button ------------------------------------------------------------------------------------------

        /// <summary>
        /// A caravan at a town attacked by animals can join its defence, and a later one those who are already in. When it cannot, the button says why. It attacks nobody: neither relation nor
        /// goodwill changes by it.
        /// </summary>
        internal static IEnumerable<Gizmo> Gizmos(Caravan caravan)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || comp.preparedForRemoval || caravan is not { IsPlayerControlled: true, Spawned: true } || comp.lw_townThreats == null && comp.lw_helpMaps == null) yield break;
            if (Find.WorldObjects.SettlementAt(caravan.Tile) is not { } town) yield break;
            bool open = Protects(town);
            if (!open && !(TownThreats.Enabled && TownThreats.Of(comp, town.ID) is { kind: TownThreatKind.Manhunters })) yield break;
            NamedArgument name = town.Label.Named("TOWN");
            var cmd = new Command_Action
            {
                defaultLabel = (open ? "LW_Help_Gizmo_Open" : "LW_Help_Gizmo").Translate(name),
                defaultDesc = (open ? "LW_Help_GizmoDesc_Open" : "LW_Help_GizmoDesc").Translate(name, Tuning.T.threatThanksShare.ToStringPercent().Named("SHARE")),
                icon = TexCommand.Draft,
                groupable = false,
                action = () => Go(caravan, town),
            };
            if (CannotJoin(comp, caravan, town) is { } why) cmd.Disable(why);
            yield return cmd;
        }

        /// <summary>Why this caravan cannot go in now, in words for the player, or null.</summary>
        internal static string CannotJoin(LivingWorldComponent comp, Caravan caravan, Settlement town)
        {
            if (Sieges.ReliefBlocked) return "LW_Siege_Busy".Translate().Resolve();
            if (Of(town.Map) != null)
            {
                if (town.Faction?.HostileTo(Faction.OfPlayer) != false) return Why("hostile", town);
                return caravan.PawnsListForReading.Exists(p => caravan.IsOwner(p) && !p.Downed) ? null : "LW_Help_NoOneFit".Translate().Resolve(); // to carry somebody out needs no fighter
            }
            if (Refusal(comp, town, Find.TickManager.TicksGame) is { } why) return Why(why, town);
            return caravan.PawnsListForReading.Exists(p => caravan.IsOwner(p) && p.RaceProps.Humanlike && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent)) ? null
                : "LW_Siege_NoFighters".Translate().Resolve();
        }

        /// <summary>A word of <see cref="Refusal"/> or <see cref="TryEnter"/> for the player.</summary>
        private static string Why(string word, Settlement town)
        {
            if (word == "shut" && Sides.InspectLine(town) is { } shut) return shut;
            string key = word switch
            {
                "visited" => "LW_Help_No_Visited",
                "slot" => OpenTown(LivingWorldComponent.Instance) == null ? "LW_Help_No" : "LW_Help_No_Slot",
                "hostile" => town.Faction?.HostileTo(Faction.OfPlayer) == false ? "LW_Help_No_NoGoodwill" : "LW_Help_No_Hostile",
                "map" => "LW_Help_No_Map",
                "cooldown" => "LW_Help_No_Cooldown",
                "siege" => "LW_Help_No_Siege",
                "few defenders" => "LW_Help_No_FewDefenders",
                "few attackers" => "LW_Help_No_FewAttackers",
                "over" or "no threat" => "LW_Help_No_Over",
                "error" or "no guard" or "no room" => "LW_Help_Failed",
                _ => "LW_Help_No",
            };
            return key.Translate(town.Label.Named("TOWN"), (town.Faction?.Name ?? "?").Named("DEFENDER"), (OpenTown(LivingWorldComponent.Instance)?.Label ?? "?").Named("OTHER")).Resolve();
        }

        /// <summary>The button: asked once more, then the map is made in the game's own long event.</summary>
        private static void Go(Caravan caravan, Settlement town)
        {
            if (CannotJoin(LivingWorldComponent.Instance, caravan, town) is { } late)
            {
                MessageLines.Send(late, caravan, MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            List<Pawn> people = caravan.PawnsListForReading.ToList();
            LongEventHandler.QueueLongEvent(() =>
            {
                bool open = Of(town.Map) != null;
                if (TryEnter(caravan, town) is { } why)
                {
                    MessageLines.Send(Why(why, town), town, MessageTypeDefOf.RejectInput, historical: false);
                    return;
                }
                if (!open) Find.TickManager.Notify_GeneratedPotentiallyHostileMap();
                Pawn first = people.Find(p => p.Spawned && p.IsColonist);
                if (Of(town.Map) is { } r && AttackersLeft(town.Map, r).Count > 0)
                    MessageLines.Send(("LW_Help_Enter_" + r.side).Translate(town.Label.Named("TOWN")).Resolve(), first, MessageTypeDefOf.NeutralEvent, historical: false);
                if (first != null) CameraJumper.TryJump(first);
            }, "GeneratingMapForNewEncounter", doAsynchronously: false, null);
        }

        /// <summary>The map is closed with nobody of the colony on it. If that fails too, the record stays with it and protects the town until the game closes it.</summary>
        private static void Withdraw(LivingWorldComponent comp, HelpMap r)
        {
            try
            {
                if (MapOf(r) is { } map)
                {
                    r.mapId = map.uniqueID;
                    r.result = HelpResult.Left;
                    Current.Game.DeinitAndRemoveMap(map, false);
                }
            }
            catch (Exception e)
            {
                LWLog.Error("closing a help map nobody entered: " + e);
            }
            if (MapOf(r) != null) return;
            TownThreats.Town(r.townId)?.Settlement.GetComponent<EnterCooldownComp>()?.Stop(); // nobody was in: there was none before, and closing the map started it
            Forget(comp, r);
        }

        private static void Forget(LivingWorldComponent comp, HelpMap r)
        {
            comp.lw_helpMaps.Remove(r);
            if (comp.lw_helpMaps.Count == 0) comp.lw_helpMaps = null;
            TownThreats.DropIfOff(comp);
        }

        private static bool AnyOn(List<Pawn> people, Map map) => map != null && people.Exists(p => p.MapHeld == map);

        /// <summary>
        /// The caravan comes in on the side rolled for it (<see cref="Roll"/>), each of them at a cell settled before anybody moves. The game moves its people one by one: when that breaks off, those who went in go back to the others, with all
        /// they carry. When the game is through and has left one of them or the shuttle out, the shuttle and its load go to who carried it before, and whoever is outside is a caravan there.
        /// Null when somebody is in, else a word for why the caravan stands outside as before.
        /// </summary>
        private static string Enter(Caravan caravan, Map map, HelpMap r)
        {
            List<Pawn> people = caravan.PawnsListForReading.ToList();
            if (EntryCells(r, map, people.Count, out HelpSide side) is not { } cells) return "no room";
            Dictionary<Pawn, IntVec3> places = people.Zip(cells, (p, x) => (p, x)).ToDictionary(e => e.p, e => e.x);
            Building_PassengerShuttle shuttle = caravan.Shuttle;
            ThingOwner owner = shuttle?.holdingOwner;
            try
            {
                CaravanEnterMapUtility.Enter(caravan, map, p => places[p], CaravanDropInventoryMode.DoNotDrop, draftColonists: true);
                (r.side, r.entries) = (side, r.entries + 1);
                if (shuttle is { Spawned: false } || people.Exists(p => !p.Destroyed && p.MapHeld != map)) throw new InvalidOperationException("not all of it is in");
            }
            catch (Exception e)
            {
                LWLog.Error("a caravan on its way onto a help map: " + e);
                if (shuttle is { Spawned: false, Destroyed: false } && owner != null) shuttle.TransporterComp?.innerContainer.TryTransferAllToContainer(owner);
                RuinExpeditions.BringBack(caravan, map, people, shuttle, owner);
                if (caravan.Destroyed && people.Where(p => !p.Destroyed && !p.Dead && !p.Spawned && p.holdingOwner == null).ToList() is { Count: > 0 } outside)
                    CaravanMaker.MakeCaravan(outside, Faction.OfPlayer, map.Tile, addToWorldPawnsIfNotAlready: true);
            }
            return AnyOn(people, map) ? null : "error";
        }

        /// <summary>Cells between every attacker and everybody of a caravan that comes in.</summary>
        private const int EntryDistance = 45;

        /// <summary>The side for the next caravan of this record: half of them come in close to the fight, a third along a side, the rest on the far side. Settled by the threat and the caravan's number, so a load changes nothing.</summary>
        internal static HelpSide Roll(HelpMap r) => TestSide ?? Rand.ValueSeeded(EntryRoll(r)) switch { < 1f / 2f => HelpSide.Near, < 5f / 6f => HelpSide.Side, _ => HelpSide.Far };

        private static int EntryRoll(HelpMap r) => Gen.HashCombineInt(Gen.HashCombineInt(Camps.Salted(EntrySeed), r.threatId), r.entries);

        private static List<Pawn> AttackersLeft(Map map, HelpMap r) => map.mapPawns.AllPawnsSpawned.Where(p => !p.Dead && !p.Downed && r.attackers.Contains(p.thingIDNumber)).ToList();

        /// <summary>1: seen from the middle of the town this cell lies where the attackers came from; -1: on the other side.</summary>
        private static float Towards(HelpMap r, IntVec3 x) => Vector3.Dot((x - r.rect.CenterCell).ToVector3().normalized, (r.pack - r.rect.CenterCell).ToVector3().normalized);

        /// <summary>
        /// The side this caravan comes in on, and a cell for each of them. Never near the attackers, wherever they stand by now. When the country (a river, a mountain) or the attackers leave no
        /// place on the side rolled, the next farther one is taken, and for the far side the one beside it. Null: no side has room for all of them, and nobody goes in.
        /// </summary>
        private static List<IntVec3> EntryCells(HelpMap r, Map map, int people, out HelpSide side)
        {
            List<Pawn> attackers = AttackersLeft(map, r);
            List<IntVec3> cells = null;
            HelpSide rolled = Roll(r);
            Rand.PushState(EntryRoll(r));
            try
            {
                side = HelpSide.Near;
                if (rolled == HelpSide.Near && NearCells(r, map, people, Clear, out cells)) return cells;
                // From some edges there is no way into the town: one of them is taken when no other has room.
                foreach (bool way in new[] { true, false })
                    foreach (HelpSide on in rolled == HelpSide.Far ? new[] { HelpSide.Far, HelpSide.Side } : new[] { HelpSide.Side, HelpSide.Far })
                    {
                        side = on;
                        if (CellFinder.TryFindRandomEdgeCellWith(x => (on == HelpSide.Far ? Towards(r, x) < 0f : Mathf.Abs(Towards(r, x)) < 0.5f) && Clear(x)
                            && (!way || map.reachability.CanReachFactionBase(x, map.ParentFaction)) && (cells = Around(map, x, people, Clear)).Count == people, map, CellFinder.EdgeRoadChance_Neutral, out _)) return cells;
                    }
                return null;
            }
            finally
            {
                Rand.PopState();
            }

            bool Clear(IntVec3 x) => x.Standable(map) && !x.Fogged(map) && !x.GetTerrain(map).dangerous && !attackers.Exists(p => p.Position.InHorDistOf(x, EntryDistance));
        }

        /// <summary>So many cells that fit, the nearest to this one that hang together with it; fewer when there are no more.</summary>
        private static List<IntVec3> Around(Map map, IntVec3 spot, int count, Predicate<IntVec3> fits)
        {
            var cells = new List<IntVec3>();
            map.floodFiller.FloodFill(spot, x => x.GetDoor(map) == null && fits(x), x =>
            {
                cells.Add(x);
                return cells.Count >= count;
            });
            return cells;
        }

        /// <summary>Places in the open on the attackers' half, off their own way to the town and as few steps from where they struck as their distance allows; some steps more are as good.</summary>
        private static bool NearCells(HelpMap r, Map map, int people, Predicate<IntVec3> clear, out List<IntVec3> cells)
        {
            const int more = 20;
            cells = null;
            if (!map.reachability.CanReachMapEdge(r.pack, TraverseParms.For(TraverseMode.PassDoors))) return false; // who comes in must get out again
            CellRect grounds = r.rect.ExpandedBy(3);
            var spots = new List<IntVec3>();
            int nearest = int.MaxValue;
            map.floodFiller.FloodFill(r.pack, x => x.Walkable(map) && x.GetDoor(map) == null, (x, steps) =>
            {
                if (spots.Count > 0 && steps > nearest + more) return true;
                if (Towards(r, x) is <= 0f or > 0.9f || !Open(x)) return false;
                if (spots.Count == 0) nearest = steps;
                spots.Add(x);
                return false;
            });
            while (spots.TryRandomElement(out IntVec3 spot))
            {
                List<IntVec3> found = cells = Around(map, spot, people, Open);
                if (found.Count == people) return true;
                spots.RemoveAll(found.Contains); // a pocket too small for them
            }
            return false;

            bool Open(IntVec3 x) => !grounds.Contains(x) && !x.Roofed(map) && clear(x);
        }

        // ---- The map in the middle of the fight ------------------------------------------------------------------

        /// <summary>What <see cref="TownMaps"/> makes this map for, or null: the usual map of a town.</summary>
        internal static Entry EntryOf(Settlement town) => entering is { } e && town != null && e.record.townId == town.ID ? e : null;

        /// <summary>
        /// The defenders hold their town and never turn on the colony. The game's own <see cref="LordJob_DefendBase"/> goes over to an assault on the player, and a lord with a toil for
        /// fleeing gives way to panic. The radius takes in the corners of the grounds and the ground the attackers start on. A wider stroll than one region the game warns of at every step.
        /// </summary>
        internal static Lord MakeLord(Faction faction, CellRect rect, Map map)
        {
            float size = Mathf.Max(rect.Width, rect.Height);
            return LordMaker.MakeNewLord(faction, new LordJob_DefendPoint(rect.CenterCell, wanderRadius: Mathf.Min(size * 0.5f, Region.GridSize), defendRadius: size * 0.75f + PackDistances[0], addFleeToil: false), map);
        }

        /// <summary>
        /// The finished map gets its fight: every defender under our lord, the attackers outside the grounds, the dead of both sides. Null when it is the fight that was planned: the town was
        /// made for our points, every defender holds it or serves a mortar, and every attacker stands there as a manhunter. Another mod can come between any of these.
        /// </summary>
        private static string Place(HelpMap r, TownThreat threat, Faction faction, Map map)
        {
            TestPlacing?.Invoke(map);
            if (entering.stats is not { points: > 0f } st) return "not our map";
            r.rect = st.rect;
            foreach (Building b in map.listerThings.GetThingsOfType<Building>())
                if (b.Faction == faction && r.rect.Contains(b.Position)) r.buildings++;
            List<Pawn> defenders = map.mapPawns.AllPawnsSpawned.Where(p => TownMaps.IsDefender(p, faction) && !p.Downed).ToList();
            TakeOver(defenders, faction, r.rect, map);
            Formers(defenders, map);
            foreach (Pawn p in defenders)
            {
                r.defenders.Add(p.thingIDNumber);
                r.placedPower += PowerOf(p);
                // The crews of the mortars keep the lord of their own and come on top of the points: they count as standing, but bring no more attackers.
                if (p.GetLord() is { } lord && lord == entering.lord) r.defencePower += PowerOf(p);
                else if (p.GetLord()?.LordJob is not LordJob_ManTurrets) return "not our fight";
            }
            if (r.defencePower <= 0f) return "no defenders";
            Rand.PushState(Gen.HashCombineInt(Camps.Salted(PlaceSeed), r.id));
            try
            {
                PawnKindDef kind = AnimalOf(threat.animal);
                int count = Mathf.Min(Mathf.RoundToInt(r.defencePower * r.attack / r.defence / kind.combatPower), MaxAttackers);
                if (count < MinAttackers) return "few attackers"; // never more than the fight has left
                if (!PackSpot(r.rect, faction, map, out r.pack)) return "no way in";
                if (TestPack is { } asked) (count, r.pack) = asked;
                foreach (Pawn animal in AggressiveAnimalIncidentUtility.GenerateAnimals(kind, map.Tile, count * kind.combatPower, count))
                {
                    GenSpawn.Spawn(animal, CellFinder.RandomClosewalkCellNear(r.pack, map, 6), map, Rot4.Random);
                    animal.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.ManhunterPermanent, forced: true);
                    if (!animal.Spawned || animal.Downed || animal.MentalStateDef != MentalStateDefOf.ManhunterPermanent) return "no attackers";
                    r.attackers.Add(animal.thingIDNumber);
                    r.attackPower += animal.kindDef.combatPower;
                }
                Bodies(r, threat, kind, faction, map);
            }
            finally
            {
                Rand.PopState();
            }
            return r.attackers.Count >= MinAttackers ? null : "few attackers";
        }

        /// <summary>What the game took for a person from the points of the town: a xenotype can cost more or less than its kind.</summary>
        internal static float PowerOf(Pawn p) => p.kindDef.combatPower * (p.genes?.Xenotype?.combatPowerFactor ?? 1f);

        /// <summary>A town whose generator makes a lord of its own (KCSG) gets ours after it.</summary>
        private static void TakeOver(List<Pawn> defenders, Faction faction, CellRect rect, Map map)
        {
            foreach (Pawn p in defenders)
            {
                Lord theirs = p.GetLord();
                if (theirs != null && theirs.LordJob is not LordJob_DefendBase) continue;
                theirs?.RemovePawn(p);
                (entering.lord ??= MakeLord(faction, rect, map)).AddPawn(p);
                if (theirs is { ownedPawns: { Count: 0 }, ownedBuildings: { Count: 0 } }) map.lordManager.RemoveLord(theirs);
            }
        }

        /// <summary>Those who once were of the colony and live in this town stand among its defenders, each in the place of a stranger. Whoever cannot fight stays indoors; whoever lives goes back to the town with the map.</summary>
        private static void Formers(List<Pawn> defenders, Map map)
        {
            foreach (Pawn former in Figures.FormersOf(map.Parent as Settlement))
            {
                if (former.Downed || !former.DevelopmentalStage.Adult() || former.WorkTagIsDisabled(WorkTags.Violent)) continue;
                bool Stranger(Pawn p) => entering.lord != null && p.GetLord() == entering.lord && p.RaceProps.Humanlike && p.Faction.leader != p && Figures.Of(p) == null
                    && !RememberMeCompat.Returned(p);
                // Who went home with empty hands gets the weapon of the one they stand in for: of one whose weapon is not bound to them, else one like it.
                bool unarmed = former.equipment is { Primary: null };
                int i = unarmed ? defenders.FindIndex(p => Stranger(p) && p.equipment?.Primary is { } w && !CompBiocodable.IsBiocoded(w)) : -1;
                if (i < 0 && unarmed) i = defenders.FindIndex(p => Stranger(p) && p.equipment?.Primary is { } w && w.TryGetComp<CompBladelinkWeapon>() == null);
                if (i < 0) i = defenders.FindIndex(Stranger);
                if (i < 0) return;
                Pawn stranger = defenders[i];
                ThingWithComps theirs = unarmed ? stranger.equipment?.Primary : null;
                bool bound = theirs != null && CompBiocodable.IsBiocoded(theirs);
                ThingWithComps arms = bound ? Like(theirs, stranger) : theirs; // loaded as the stranger's: a former colonist's kind has no loadout in Combat Extended
                if (arms != null && !bound) stranger.equipment.Remove(arms);
                bool there = Figures.Swap(entering.lord, stranger, former, asTrader: false);
                if (arms != null && (there || !bound)) (there ? former : stranger).equipment.AddEquipment(arms);
                else arms?.Destroy();
                if (!there) continue;
                if (bound && arms != null) CeCompat.AfterWeaponSwap(former, arms);
                defenders[i] = former;
                entering.record.formers.Add(former.thingIDNumber);
                if (arms != null) entering.record.lent.Add(arms.thingIDNumber);
            }
        }

        /// <summary>A new weapon of the same make, bound to nobody. Null for a persona weapon, and when Combat Extended cannot load it.</summary>
        private static ThingWithComps Like(ThingWithComps weapon, Pawn bearer)
        {
            if (weapon.TryGetComp<CompBladelinkWeapon>() != null) return null;
            var like = (ThingWithComps)ThingMaker.MakeThing(weapon.def, weapon.Stuff);
            if (CeCompat.PrepareWeapon(bearer, like)) return like;
            like.Destroy();
            return null;
        }

        private static bool PackSpot(CellRect rect, Faction faction, Map map, out IntVec3 spot)
        {
            foreach (int distance in PackDistances)
                if (rect.ExpandedBy(distance).EdgeCells.Where(x => x.InBounds(map) && x.Standable(map) && !x.Roofed(map) && map.reachability.CanReachFactionBase(x, faction))
                    .TryRandomElement(out spot)) return true;
            spot = IntVec3.Invalid;
            return false;
        }

        /// <summary>
        /// The dead so far, in the proportions of the abstract fight: the town's inside its grounds, the attackers' between the grounds and the pack. They bear no gear, so nothing of
        /// the town's lies about. A body that cannot be made is left out.
        /// </summary>
        private static void Bodies(HelpMap r, TownThreat threat, PawnKindDef animal, Faction faction, Map map)
        {
            float ours = r.defenders.Count * Mathf.Max(0f, threat.defence - r.defence) / r.defence, theirs = r.attackers.Count * Mathf.Max(0f, threat.attack - r.attack) / r.attack;
            float scale = Mathf.Min(1f, MaxBodies / Mathf.Max(1f, ours + theirs));
            int townsfolk = Mathf.FloorToInt(ours * scale), beasts = Mathf.FloorToInt(theirs * scale);
            for (int i = 0; i < townsfolk + beasts; i++)
            {
                try
                {
                    PawnKindDef kind = i < townsfolk ? faction.RandomPawnKind() : animal;
                    if (kind?.RaceProps?.IsFlesh != true || i < townsfolk && !kind.RaceProps.Humanlike) continue;
                    CellRect field = i < townsfolk ? r.rect : r.rect.ExpandedBy(PackDistances[0]);
                    if (!field.ClipInsideMap(map).Cells.Where(x => x.Standable(map) && x.GetFirstItem(map) == null && (i < townsfolk || !r.rect.Contains(x))).TryRandomElement(out IntVec3 cell)) continue;
                    Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, i < townsfolk ? faction : null, PawnGenerationContext.NonPlayer, map.Tile, forceGenerateNewPawn: true,
                        canGeneratePawnRelations: false, forbidAnyTitle: true, forceNoGear: true) { ForceNoIdeoGear = true }); // what a belief wants worn comes on top of "no gear"
                    pawn.Kill(null);
                    if (pawn.Corpse is { } body) GenSpawn.Spawn(body, cell, map);
                }
                catch (Exception e)
                {
                    LWLog.ErrorOnce("a body on a help map: " + e, 0x4c570bbe);
                }
            }
        }

        // ---- While it is open ------------------------------------------------------------------------------------

        /// <summary>
        /// Every 60 ticks while a record is there: who still stands, no raid on the people inside, and the abstract fight held where it was. A record whose map is gone is used up now.
        /// </summary>
        internal static void Tick(LivingWorldComponent comp, int ticks)
        {
            if (comp.lw_helpMaps == null || SimClock.InHistory) return;
            for (int i = comp.lw_helpMaps.Count - 1; i >= 0; i--)
            {
                HelpMap r = comp.lw_helpMaps[i];
                if (MapOf(r) is not { } map)
                {
                    CloseUp(comp, r, ticks);
                    if (comp.lw_helpMaps == null) return;
                    continue;
                }
                r.mapId = map.uniqueID;
                HoldStill(r, map, ticks);
                Feed(r, map);
                FetchMechs(map);
                if (r.result == HelpResult.Open)
                {
                    Judge(r, map, ticks);
                    if (r.result != HelpResult.Open && map.mapPawns.AnyPawnBlockingMapRemoval) ThreatNews.Notify_HelpJudged(r, map);
                }
                if (!r.driven && r.result is HelpResult.Fallen or HelpResult.Left) Outlast(r, map, ticks);
                if (r.result == HelpResult.Held || r.driven) SendOff(r, map, ticks);
            }
        }

        /// <summary>
        /// The game keeps a map open for a mech under control that stands, and with nobody else of the colony there no caravan can form: its mechs go as the animals do when the map closes,
        /// and then it closes. Not while a ship or a pod of the colony is there or on its way.
        /// </summary>
        private static void FetchMechs(Map map)
        {
            if (!ModsConfig.BiotechActive || map.Parent is not Settlement town || !map.mapPawns.AllPawnsSpawned.Any(p => p.IsColonyMechPlayerControlled && !p.Downed)) return;
            if (map.mapPawns.AllPawns.Exists(p => p.Faction == Faction.OfPlayer && p.RaceProps.Humanlike && !p.Dead) || map.AnyBuildingBlockingMapRemoval || TransporterUtility.IncomingTransporterPreventingMapRemoval(map)) return;
            AnimalsHome.Fetch(town);
        }

        /// <summary>
        /// The town's soldiers are dead and the colony's people stand alone, or somebody came for one who lies there while the town fights on: a pack that reaches nobody for as long as it takes
        /// to be driven off (<see cref="Judge"/>) gives up on them too. The time counts only while one of them stands.
        /// </summary>
        private static void Outlast(HelpMap r, Map map, int now)
        {
            if (!ColonyStands(map)) r.contactTick = now;
            if (now - r.contactTick < DrivenOffTicks || Standing(r, map).attackers == 0) return;
            r.driven = true;
            ThreatNews.Notify_HelpJudged(r, map);
        }

        private static bool ColonyStands(Map map) => map.mapPawns.AllPawns.Exists(p => p.Faction == Faction.OfPlayer && p.RaceProps.Humanlike && !p.Dead && !p.Downed);

        /// <summary>
        /// The map is gone: what it left behind goes into the abstract fight, and the record goes, whatever happens. Without a snapshot (the map went in a way the game does not announce)
        /// the threat goes on as it was. The game takes no goodwill while the map is there, so the thanks wait for this too.
        /// </summary>
        private static void CloseUp(LivingWorldComponent comp, HelpMap r, int now)
        {
            StatClosed++;
            try
            {
                if (r.closed) TownThreats.CarryBack(comp, r, now);
            }
            finally
            {
                Forget(comp, r);
            }
        }

        /// <summary>Before the save is prepared for the removal of the mod: maps that closed a moment ago are used up now, for no later tick will do it.</summary>
        internal static void CloseUpAll(LivingWorldComponent comp)
        {
            for (int i = (comp?.lw_helpMaps?.Count ?? 0) - 1; i >= 0; i--)
                if (MapOf(comp.lw_helpMaps[i]) == null) CloseUp(comp, comp.lw_helpMaps[i], Find.TickManager.TicksGame);
        }

        /// <summary>
        /// The town is safe, so what is left of the attackers really gives up: they are manhunters no more and leave the map. Asked at every count, for one that is shot at can turn again.
        /// </summary>
        private static void SendOff(HelpMap r, Map map, int now)
        {
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.Where(p => !p.Dead && !p.RaceProps.Humanlike && r.attackers.Contains(p.thingIDNumber)).ToList())
            {
                if (p.InAggroMentalState) p.MentalState.RecoverFromState();
                if (p.mindState.exitMapAfterTick < 0) p.mindState.exitMapAfterTick = now;
            }
            // The game lets nobody forget a target he still engages, and an animal that is struck turns again.
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.Where(p => p.mindState?.enemyTarget is Pawn prey && r.defenders.Contains(p.thingIDNumber) && r.attackers.Contains(prey.thingIDNumber)).ToList())
            {
                Thing prey = p.mindState.enemyTarget;
                p.mindState.enemyTarget = null;
                if (p.CurJob?.AnyTargetIs(prey) == true) p.jobs.EndCurrentJob(JobCondition.InterruptForced);
            }
        }

        /// <summary>
        /// No raid comes for the people inside, also after the fight: somebody can lie downed there for days. And the abstract fight has as long to go as it had at entry (at least six
        /// hours), with the same share of it over, so what it still costs the town stays right when it runs on.
        /// </summary>
        private static void HoldStill(HelpMap r, Map map, int now)
        {
            map.Parent?.GetComponent<TimedDetectionRaids>()?.ResetCountdown();
            if (TownThreats.Of(LivingWorldComponent.Instance, r.townId) is not { phase: TownThreatPhase.Fight } threat || threat.id != r.threatId) return;
            threat.endTick = now + r.left;
            threat.fightTick = threat.endTick - Mathf.RoundToInt(r.left / Mathf.Max(0.001f, 1f - r.progress));
        }

        /// <summary>
        /// A help map has no stores, so the town's defenders find nothing to eat on it, and it can stay open for days. They eat from the town's stores unseen: else they would starve, go berserk
        /// among the colony's people, and the town would pay for them as for the fallen.
        /// </summary>
        private static void Feed(HelpMap r, Map map)
        {
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                if (!p.Dead && p.needs?.food is { } food && food.CurLevelPercentage < 0.5f && r.defenders.Contains(p.thingIDNumber)) food.CurLevel = food.MaxLevel;
        }

        /// <summary>The people on the map who take part and still stand.</summary>
        internal static (int attackers, int defenders) Standing(HelpMap r, Map map)
        {
            int attackers = 0, defenders = 0;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p.Dead || p.Downed) continue;
                if (r.attackers.Contains(p.thingIDNumber)) attackers++;
                else if (r.defenders.Contains(p.thingIDNumber)) defenders++;
            }
            return (attackers, defenders);
        }

        /// <summary>The attackers of this open map are beaten or driven off, whatever became of the town's soldiers and the colony's people.</summary>
        internal static bool Safe(HelpMap r) =>
            r.result == HelpResult.Held || r.driven || r.result is HelpResult.Fallen or HelpResult.Left && MapOf(r) is { } map && Standing(r, map).attackers == 0;

        private static void Judge(HelpMap r, Map map, int now)
        {
            (int attackers, int defenders) = Standing(r, map);
            if (defenders == 0) Decide(r, HelpResult.Fallen);
            else if (attackers == 0) Decide(r, HelpResult.Held);
            else if (!ColonyStands(map)) Decide(r, HelpResult.Left); // the rest is the town's own fight
            else if (now - r.contactTick >= DrivenOffTicks) Decide(r, HelpResult.Held);
        }

        private static void Decide(HelpMap r, HelpResult result)
        {
            if (r.result != HelpResult.Open && (result != HelpResult.Betrayed || r.result == HelpResult.Betrayed)) return;
            r.result = result;
            if (Testing.AutoTest.Active)
                LWLog.Message($"[help] {TownThreats.Town(r.townId)?.Settlement.Label}: {result} after {Find.TickManager.TicksGame - r.entryTick} ticks, damage to the attackers {r.damageByColony:F0} by the colony, {r.damageByTown:F0} by the town");
        }

        /// <summary>
        /// The map of this town is about to be removed, with the pawns still on it. True for a help map: the last count is taken and the picture of both sides with it, and the garrison
        /// record of the town's map is spent without a charge, for the colony raided nobody. A town that was betrayed gets the usual aftermath.
        /// </summary>
        internal static bool Notify_MapClosing(Settlement town)
        {
            if (Of(town.Map) is not { } r) return false;
            try
            {
                if (r.result == HelpResult.Open) Judge(r, town.Map, Find.TickManager.TicksGame);
                Decide(r, HelpResult.Left); // attackers still stand
                Snapshot(r, town.Map);
            }
            finally
            {
                if (r.result == HelpResult.Betrayed) TownMaps.Aftermath(town);
                else if (town.GetComponent<CompSettlementLife>() is { } life) life.mapGarrison = -1f;
            }
            return true;
        }

        private static void Snapshot(HelpMap r, Map map)
        {
            float attack = 0f, defence = 0f;
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p.Dead) continue;
                if (r.attackers.Contains(p.thingIDNumber)) attack += p.Downed ? 0f : p.kindDef.combatPower;
                else if (r.defenders.Contains(p.thingIDNumber)) defence += p.Downed ? 0.5f * PowerOf(p) : PowerOf(p);
            }
            int standing = 0;
            foreach (Building b in map.listerThings.GetThingsOfType<Building>())
                if (b.Faction?.loadID == r.ownerId && r.rect.Contains(b.Position)) standing++;
            r.attackersLeft = r.result == HelpResult.Held || r.driven || r.attackPower <= 0f ? 0f : Mathf.Clamp01(attack / r.attackPower);
            r.defendersLeft = r.placedPower <= 0f ? 1f : Mathf.Clamp01(defence / r.placedPower);
            r.scar = r.buildings <= 0 ? 0f : Mathf.Min(TownThreats.TuningOf(r.kind).scar, Mathf.Clamp01(1f - standing / (float)r.buildings));
            r.closed = true;
        }

        /// <summary>The town turned on the colony for what it did on this map, or the colony attacked it here.</summary>
        internal static void Notify_Betrayed(Map map)
        {
            if (Of(map) is { } r) Decide(r, HelpResult.Betrayed);
        }

        /// <summary>A harm that the game charges to a faction without a word of where (<see cref="Patch_HarmWithoutPlace"/>): the map it is done on, and the reasons the game gives for it.</summary>
        public readonly struct Harm(Map map, HistoryEventDef reason, HistoryEventDef other = null)
        {
            /// <summary>The place of a charge with this reason. Null for any other: a quest that fails over the same deed is a matter of its own.</summary>
            internal Map Of(HistoryEventDef why) => why != null && (why == reason || why == other) ? map : null;
        }

        /// <summary>What the colony is doing right now; empty at any other time.</summary>
        internal static Harm HarmAt;

        internal static bool AnyOpen => LivingWorldComponent.Instance?.lw_helpMaps != null;

        /// <summary>Whom the blow that is being dealt right now found on the ground already. Null at any other time.</summary>
        internal static Thing lying;

        internal static void Notify_Damaged(Pawn victim, Pawn by, Faction side, float amount)
        {
            if (Of(victim.MapHeld ?? by?.MapHeld) is not { result: HelpResult.Open or HelpResult.Left or HelpResult.Fallen, driven: false } r) return; // a held or betrayed town has its result, and attackers driven off only leave
            bool hit = r.attackers.Contains(victim.thingIDNumber);
            if (hit && victim == lying) return; // one that lay there had no part in the fight any more; the blow that brings one down counts
            if (!hit && (by == null || !r.attackers.Contains(by.thingIDNumber))) return;
            r.contactTick = Find.TickManager.TicksGame;
            if (!hit || side == null) return;
            if (side.IsPlayer)
            {
                r.damageByColony += amount;
                // Whoever left the town to fight alone is back in the fight: only a blow says so, not the fire that somebody set before they fell.
                if (r.result == HelpResult.Left && by is { Spawned: true, Downed: false, Dead: false } && by.RaceProps.Humanlike) r.result = HelpResult.Open;
                if (by?.IsColonist == true && !r.helpers.Contains(by.thingIDNumber)) r.helpers.Add(by.thingIDNumber);
            }
            else if (side.loadID == r.ownerId) r.damageByTown += amount;
        }

        // ---- Stray shots and the gear of the fallen --------------------------------------------------------------

        /// <summary>What of a faction is being struck right now, and the explosion that does it with all it has hit so far. Null at any other time.</summary>
        internal static Thing struck;
        internal static (Explosion shell, List<Thing> hit) blast;

        /// <summary>The last hit that was let go, by whom and on what, and the one that does its harm right now: other mods make a second blow of a shot (of what armor holds back, for example), inside the shot's own harm.</summary>
        internal static (Thing hit, Thing by) pardoned, within;

        /// <summary>The shot that is landing right now. Null at any other time.</summary>
        internal static Projectile flying;

        /// <summary>
        /// One of the colony's people trains on this thing right now: nobody drafted them, and what they do about it is a pastime or work that takes shooting or melee skill. An attack the player
        /// ordered is none, whatever the job calls itself, and a job that is neither pastime nor such work is none either.
        /// </summary>
        private static bool Trains(Pawn by, Thing on)
        {
            if (by.Drafted || by.InMentalState || by.CurJob is not { ability: null } job || !job.AnyTargetIs(on)) return false;
            if (job.playerForced && (job.verbToUse != null || by.jobs.curDriver is JobDriver_AttackMelee or JobDriver_AttackStatic or JobDriver_CastVerbOnce or JobDriver_Ignite)) return false;
            return job.def.joyKind != null || job.workGiverDef?.workType?.relevantSkills.Exists(s => s == SkillDefOf.Shooting || s == SkillDefOf.Melee) == true;
        }

        /// <summary>This building belongs to the town on whose map it stands, and the colony helps that town or is there in peace.</summary>
        private static bool OfTown(Building b) => b.MapHeld is { Parent: Settlement { Faction: { IsPlayer: false } owner } } map && b.Faction == owner && !owner.HostileTo(Faction.OfPlayer)
            && (Of(map)?.ownerId ?? owner.loadID) == owner.loadID;

        /// <summary>A shot leaves the gun: whether it is training is settled here and stays with it (<see cref="LivingWorldComponent.lw_trainingShots"/>), whatever its shooter does when it lands. What a shot sets free as it lands is what the shot was.</summary>
        internal static void Notify_Launched(Projectile shot, Thing by, LocalTargetInfo meant)
        {
            if (flying != null ? !Training(flying) : by is not Pawn { Faction.IsPlayer: true } shooter || meant.Thing is not Building on || !OfTown(on) || !Trains(shooter, on)) return;
            if (LivingWorldComponent.Instance is { } comp && !Training(shot)) (comp.lw_trainingShots ??= new List<int>()).Add(shot.thingIDNumber);
        }

        private static bool Training(Projectile shot) => LivingWorldComponent.Instance?.lw_trainingShots?.Contains(shot.thingIDNumber) == true;

        /// <summary>The training shot has landed.</summary>
        internal static void Notify_Landed(Projectile shot)
        {
            if (LivingWorldComponent.Instance is not { lw_trainingShots: { } shots } comp || !shots.Remove(shot.thingIDNumber)) return;
            if (shots.Count == 0) comp.lw_trainingShots = null;
        }

        /// <summary>Before a save: shots that are no longer in the air (their map was closed) are forgotten.</summary>
        internal static void DropLostShots(LivingWorldComponent comp)
        {
            if (comp.lw_trainingShots == null) return;
            var flies = new HashSet<int>(Find.Maps.SelectMany(m => m.listerThings.ThingsInGroup(ThingRequestGroup.Projectile)).Select(t => t.thingIDNumber));
            comp.lw_trainingShots.RemoveAll(x => !flies.Contains(x));
            if (comp.lw_trainingShots.Count == 0) comp.lw_trainingShots = null;
        }

        /// <summary>
        /// Training on a building of a town is no harm, on a help map and on a visit in peace alike, and uses nothing up: a shot that was training when it left the gun, also where it strikes
        /// something beside its target, and a blow of somebody who trains (<see cref="Trains"/>). An explosion is never training. And the town lets a stray shot go: one of the colony's people hit something of it with a shot or a shell that was meant for a recorded attacker (alive or not), or for nobody while one
        /// stood close by; one that the same explosion has just struck down counts. Only so much goodwill is let go on one visit: a shot only when its whole price still fits, an explosion with all it hits as one accident while anything is left.
        /// A blow that comes out of a shot already let go goes with it: the price of the shot was counted before any armor. Everything else keeps the game's price.
        /// </summary>
        internal static bool Forgives(Faction faction, DamageInfo dinfo)
        {
            if (struck is not { } hit || dinfo.Instigator is not Pawn { Faction.IsPlayer: true } by) return false;
            if (hit is Building building && building.Faction == faction && blast.shell == null && OfTown(building)
                && (flying != null ? Training(flying) : !dinfo.Def.isRanged && !dinfo.Def.isExplosive && Trains(by, building))) return true;
            if (Of(hit.MapHeld) is not { } r || r.ownerId != faction.loadID) return false;
            if (within.hit == hit && within.by == by) return true;
            if (!(dinfo.Def.isRanged || dinfo.Def.isExplosive)) return false;
            if (dinfo.IntendedTarget is { } meant)
            {
                if (((meant as Corpse)?.InnerPawn ?? meant as Pawn) is not { } prey || !r.attackers.Contains(prey.thingIDNumber)) return false;
            }
            else if (!Swept(r) && !hit.MapHeld.mapPawns.AllPawnsSpawned.Any(p => !p.Dead && !p.Downed && r.attackers.Contains(p.thingIDNumber) && p.Position.InHorDistOf(hit.PositionHeld, Tuning.T.threatForgivenRange))) return false;
            int price = (int)((hit is Pawn ? 1.3f : 1f) * Mathf.Min(100f, dinfo.Amount)), rest = Tuning.T.threatForgiven - r.forgiven; // as the game counts it
            if (blast.shell is { } shell)
            {
                if (!r.blasts.Contains(shell.thingIDNumber))
                {
                    if (rest <= 0) return false;
                    r.blasts.Add(shell.thingIDNumber);
                }
                price = Mathf.Min(price, Mathf.Max(0, rest));
            }
            else if (price > rest) return false;
            r.forgiven += price;
            return true;

            static bool Swept(HelpMap map) => blast.shell != null && (map.blasts.Contains(blast.shell.thingIDNumber) || blast.hit.Exists(t => t is Pawn && map.attackers.Contains(t.thingIDNumber)));
        }

        /// <summary>This pawn was placed on its help map as one of the town's defenders.</summary>
        internal static bool Defends(Pawn p) => Of(p.MapHeld)?.defenders.Contains(p.thingIDNumber) == true;

        // ---- Thanks ----------------------------------------------------------------------------------------------

        /// <summary>
        /// The town was held, or its soldiers fell and the attackers were beaten all the same (asked only then), and the colony did a good share of the damage to the attackers. Exact at the edge:
        /// the share itself is enough.
        /// </summary>
        internal static bool Earned(HelpMap r) =>
            r is { result: HelpResult.Held or HelpResult.Fallen, damageByColony: > 0f } && r.damageByColony >= Tuning.T.threatThanksShare * (r.damageByColony + r.damageByTown);

        /// <summary>
        /// The town thanks the colony: goodwill with its faction and fame in the town, at most so many times for each faction in so many days; a deed for those who fought, every time. One letter
        /// tells of it, with the goodwill the game really gave. Whoever stayed when the town's soldiers were dead gets the same, in warmer words.
        /// </summary>
        internal static void Thank(HelpMap r, TownThreat threat, CompSettlementLife life, string attackers)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            LivingWorldTuningDef t = Tuning.T;
            Settlement town = life.Settlement;
            Faction defender = town.Faction;
            int gained = 0, now = Find.TickManager.TicksGame;
            comp.lw_threatCredits?.RemoveAll(c => now - c.tick >= t.threatThanksDays * GenDate.TicksPerDay || c.tick > now);
            bool paid = (comp.lw_threatCredits?.Count(c => c.factionId == defender.loadID) ?? 0) < t.threatThanksMax;
            if (paid)
            {
                (comp.lw_threatCredits ??= new List<ThreatCredit>()).Add(new ThreatCredit { factionId = defender.loadID, tick = now }); // first: what fails below must not pay again
                int before = defender.GoodwillWith(Faction.OfPlayer);
                defender.TryAffectGoodwillWith(Faction.OfPlayer, t.threatThanksGoodwill, canSendMessage: false, canSendHostilityLetter: false, reason: LWHistoryDefOf.LW_DefendedOurTown, lookTarget: town);
                gained = defender.GoodwillWith(Faction.OfPlayer) - before;
                life.fame = Mathf.Clamp(life.fame + t.threatThanksFame, -1f, 1f);
            }
            if (comp.lw_threatCredits is { Count: 0 }) comp.lw_threatCredits = null;
            Legends.AddEvent(PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Where(p => r.helpers.Contains(p.thingIDNumber)), "LW_Deed_SavedTown".Translate(town.Label).Resolve());
            string thanks = (!paid ? "LW_Help_Thanks_Enough" : gained > 0 ? "LW_Help_Thanks_Goodwill" : "LW_Help_Thanks_Full").Translate(defender.Name.Named("DEFENDER"),
                gained.ToStringWithSign().Named("GOODWILL"), t.threatThanksMax.Named("COUNT"), t.threatThanksDays.Named("DAYS")).Resolve();
            bool fallen = r.result == HelpResult.Fallen;
            string cost = !fallen ? ThreatNews.Result(threat, life, won: true) : ThreatNews.Losses(threat) is { } losses ? "LW_Help_Thanks_Cost".Translate(losses.Named("LOSSES")).Resolve() : null;
            Find.LetterStack.ReceiveLetter("LW_Help_Thanks_Label".Translate(town.Label.Named("TOWN")).Resolve(), (fallen ? "LW_Help_Thanks_Text_Fallen" : "LW_Help_Thanks_Text").Translate(
                town.Label.Named("TOWN"), attackers.Named("ATTACKERS"), (r.damageByColony / (r.damageByColony + r.damageByTown)).ToStringPercent().Named("SHARE")).Resolve()
                + (cost == null ? "" : "\n\n" + cost) + "\n\n" + thanks, LetterDefOf.PositiveEvent, town, defender);
        }

        // ---- Those who once were of the colony -------------------------------------------------------------------

        /// <summary>One of the colony's former people falls as the town's defender: the weapon it lent them is gone, like the strangers'. True when the game drops the rest: a dead one's things lie where
        /// they fell. The living keep what is theirs on them, and it goes back into the town with them.</summary>
        internal static bool FormerFalls(HelpMap r, Pawn p)
        {
            foreach (ThingOwner of in new[] { p.equipment?.GetDirectlyHeldThings(), p.inventory?.innerContainer })
                for (int i = (of?.Count ?? 0) - 1; i >= 0; i--)
                    if (r.lent.Contains(of[i].thingIDNumber)) of[i].Destroy();
            if (p.Dead) return true;
            if (p.SpawnedOrAnyParentSpawned && p.carryTracker?.CarriedThing != null) p.carryTracker.TryDropCarriedThing(p.PositionHeld, ThingPlaceMode.Near, out _);
            return false;
        }

        // ---- Lifecycle -------------------------------------------------------------------------------------------

        /// <summary>
        /// The map this loaded record speaks of: that of another's town for which most of it speaks. One ID alone can be damaged and name a town or a map that has nothing to do with it, so the
        /// IDs of map, town and threat are weighed against each other, and heaviest are the people on the map who take part. The owner only decides between two alike.
        /// </summary>
        private static Map MapFor(LivingWorldComponent comp, HelpMap r)
        {
            Map best = null;
            int most = 0;
            foreach (Map map in Find.Maps)
            {
                if (map.Parent is not Settlement { Faction: { IsPlayer: false } } town) continue;
                int speaks = (map.uniqueID == r.mapId ? 2 : 0) + (town.ID == r.townId ? 2 : 0) + (r.threatId >= 0 && TownThreats.Of(comp, town.ID)?.id == r.threatId ? 2 : 0)
                    + (map.mapPawns.AllPawnsSpawned.Any(p => r.attackers.Contains(p.thingIDNumber) || r.defenders.Contains(p.thingIDNumber)) ? 4 : 0);
                if (speaks > 0 && town.Faction.loadID == r.ownerId) speaks++;
                if (speaks > most) (best, most) = (map, speaks);
            }
            return best;
        }

        /// <summary>
        /// After a load, when every world object is there. A record with a damaged ID still protects the map or the town it names: the rest is read from that map, and as nobody can say what
        /// else is wrong with it, the help counts for nothing. A record without a map goes, and so does one whose map belongs to the colony or to nobody. One
        /// that was closed just before the save waits for its tick.
        /// </summary>
        internal static void ReconcileLoadedWorld(LivingWorldComponent comp)
        {
            for (int i = (comp.lw_helpMaps?.Count ?? 0) - 1; i >= 0; i--)
            {
                HelpMap r = comp.lw_helpMaps[i];
                if (r.closed && MapOf(r) == null) continue;
                Map map = MapFor(comp, r);
                if (map?.Parent is not Settlement town)
                {
                    StatClosed++;
                    Forget(comp, r);
                    continue;
                }
                if (r.id >= 0 && r.threatId >= 0 && r.ownerId >= 0 && r.mapId == map.uniqueID && r.townId == town.ID) continue;
                LWLog.Warning($"a help map was loaded with damaged IDs (record {r.id}, town {r.townId}, map {r.mapId}, threat {r.threatId}, owner {r.ownerId}); it keeps {town.Label} safe and counts for nothing");
                (r.mapId, r.townId) = (map.uniqueID, town.ID);
                if (r.id < 0) r.id = comp.NextId();
                if (r.ownerId < 0) r.ownerId = town.Faction.loadID;
                r.threatId = TownThreats.Of(comp, town.ID)?.id ?? -1;
                if (r.result != HelpResult.Betrayed) r.result = HelpResult.Left;
            }
        }

        public static void ResetStatics()
        {
            entering = null;
            TestPlacing = null;
            TestSide = null;
            TestPack = null;
            HarmAt = default;
            struck = null;
            flying = null;
            blast = default;
            pardoned = within = default;
            lying = null;
        }

        /// <summary>No map is open (else the preparation was refused): a record left without one goes, and what was thanked for.</summary>
        public static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            comp.lw_helpMaps = null;
            comp.lw_threatCredits = null;
            comp.lw_trainingShots = null;
            ResetStatics();
        }

        /// <summary>For testing by hand: the selected caravan joins the fight at the town it stands at; a town without a threat gets a pack of mad animals first.</summary>
        [DebugAction("Living World", "Help town against animals", allowedGameStates = AllowedGameStates.PlayingOnWorld)]
        private static void DebugHelp()
        {
            var caravan = Find.WorldSelector.SingleSelectedObject as Caravan;
            Settlement town = caravan == null ? null : Find.WorldObjects.SettlementAt(caravan.Tile);
            if (town?.GetComponent<CompSettlementLife>() is not { Active: true } life)
            {
                MessageLines.Send("Select a caravan that stands at a town.", MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            LongEventHandler.QueueLongEvent(() =>
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                if (TownThreats.Of(comp, town.ID) == null && comp?.CanAllocate == true && TownThreats.Enabled)
                    TownThreats.Start(comp, life, TownThreatKind.Manhunters, Find.TickManager.TicksGame, TownThreats.NearColony(town.Tile));
                if (TryEnter(caravan, town) is string why)
                {
                    MessageLines.Send("No help map: " + why, MessageTypeDefOf.RejectInput, historical: false);
                    return;
                }
                Find.TickManager.Notify_GeneratedPotentiallyHostileMap();
                if (town.Map?.mapPawns.FreeColonistsSpawned.FirstOrDefault() is Pawn first) CameraJumper.TryJump(first);
            }, "GeneratingMapForNewEncounter", doAsynchronously: false, null);
        }
    }

    /// <summary>
    /// The second hook against the ruin of a town the colony helps: the game counts only those who threaten the player, and in a friendly town nobody does. The first is our prefix on
    /// <see cref="SettlementDefeatUtility.CheckDefeated"/>.
    /// </summary>
    [HarmonyPatch(typeof(SettlementDefeatUtility), nameof(SettlementDefeatUtility.IsDefeated))]
    public static class Patch_SettlementDefeatUtility_IsDefeated
    {
        public static bool Prefix(Map map, ref bool __result)
        {
            if (!HookGuard.Asked(typeof(Patch_SettlementDefeatUtility_IsDefeated)) && !HelpMaps.Protects(map)) return true;
            __result = false;
            return false;
        }
    }

    /// <summary>
    /// What the storyteller may send to a help map: never what is meant for the colony's home. A town the game calls defeated counts as one, so without the hook above a colonist who lies
    /// downed there would draw raids and sieges. This one asks the record alone.
    /// </summary>
    [HarmonyPatch(typeof(Settlement), nameof(Settlement.IncidentTargetTags))]
    public static class Patch_Settlement_IncidentTargetTags_Help
    {
        public static void Postfix(Settlement __instance, ref IEnumerable<IncidentTargetTagDef> __result)
        {
            if (HelpMaps.AnyOpen && HelpMaps.Protects(__instance))
                __result = __result.Select(tag => tag == IncidentTargetTagDefOf.Map_PlayerHome ? IncidentTargetTagDefOf.Map_Misc : tag);
        }
    }

    /// <summary>
    /// The colony's gravship takes off from the help map. The game gives such a map up with everybody left on it and destroys its town; here only the ship leaves, and the map closes
    /// like after any other visit, when nobody of the colony is on it any more.
    /// </summary>
    [HarmonyPatch(typeof(GravshipUtility), nameof(GravshipUtility.AbandonMap))]
    public static class Patch_GravshipUtility_AbandonMap
    {
        public static bool Prefix(Map map)
        {
            if (!HelpMaps.Protects(map)) return true;
            GravshipUtility.UpdateBillDestinations(map); // what the game does when the ship leaves a map that stays
            return false;
        }
    }

    /// <summary>A harm done on the help map turned its town's faction hostile. A relation gone bad for a reason elsewhere has no place on this map.</summary>
    [HarmonyPatch(typeof(Faction), nameof(Faction.TryAffectGoodwillWith))]
    public static class Patch_Faction_TryAffectGoodwillWith_Help
    {
        public static void Prefix(Faction __instance, Faction other, out bool __state) => __state = HelpMaps.AnyOpen && other != null && !__instance.HostileTo(other);

        public static void Postfix(Faction __instance, Faction other, HistoryEventDef reason, GlobalTargetInfo? lookTarget, bool __state)
        {
            if (!__state || !__instance.HostileTo(other) || (lookTarget?.Map ?? HelpMaps.HarmAt.Of(reason)) is not { } map) return;
            Faction town = __instance.IsPlayer ? other : other.IsPlayer ? __instance : null;
            if (town != null && HelpMaps.Of(map)?.ownerId == town.loadID) HelpMaps.Notify_Betrayed(map);
        }
    }

    /// <summary>
    /// The harms the game charges without a place: abilities, lances, surgery, psychic rituals, and those who are carried off on a gravship. The map is that of the harm itself, for the
    /// relation can go bad for a reason elsewhere in the same tick.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_HarmWithoutPlace
    {
        public static IEnumerable<MethodBase> TargetMethods() =>
        [
            AccessTools.Method(typeof(Ability), nameof(Ability.Activate), [typeof(LocalTargetInfo), typeof(LocalTargetInfo)]),
            AccessTools.Method(typeof(Ability), nameof(Ability.Activate), [typeof(GlobalTargetInfo)]),
            AccessTools.Method(typeof(CompTargetEffect_GoodwillImpact), nameof(CompTargetEffect_GoodwillImpact.DoEffectOn)),
            AccessTools.Method(typeof(RecipeWorker), "ReportViolation"),
            AccessTools.Method(typeof(PsychicRitualToil_TargetCleanup), nameof(PsychicRitualToil_TargetCleanup.Start)),
            AccessTools.Method(typeof(Gravship), "CheckAffectedGoodwill"),
        ];

        public static void Prefix(object __instance, object[] __args, out HelpMaps.Harm __state)
        {
            __state = HelpMaps.HarmAt;
            if (!HelpMaps.AnyOpen) return;
            Map Near() => (__args[0] as Pawn)?.MapHeld ?? (__args[1] as Thing)?.MapHeld;
            HelpMaps.HarmAt = __instance switch
            {
                Ability ability => new HelpMaps.Harm(__args[0] is GlobalTargetInfo far ? far.Map : ability.pawn?.MapHeld, HistoryEventDefOf.UsedHarmfulAbility, HistoryEventDefOf.MemberKilled),
                CompTargetEffect_GoodwillImpact => new HelpMaps.Harm(Near(), HistoryEventDefOf.UsedHarmfulItem),
                RecipeWorker => new HelpMaps.Harm(Near(), __args[4] as HistoryEventDef ?? HistoryEventDefOf.PerformedHarmfulSurgery),
                PsychicRitualToil_TargetCleanup => new HelpMaps.Harm((__args[0] as PsychicRitual)?.Map, HistoryEventDefOf.WasPsychicRitualTarget),
                Gravship ship => new HelpMaps.Harm(ship.Engine?.Map, HistoryEventDefOf.PawnKidnappedOnGravShip),
                _ => default,
            };
        }

        public static void Finalizer(HelpMaps.Harm __state) => HelpMaps.HarmAt = __state;
    }

    /// <summary>The same for the xenogerm taken from one of the town: the game charges it in the middle of the job.</summary>
    [HarmonyPatch(typeof(JobDriver_AbsorbXenogerm), "MakeNewToils")]
    public static class Patch_JobDriver_AbsorbXenogerm_MakeNewToils
    {
        public static IEnumerable<Toil> Postfix(IEnumerable<Toil> toils, JobDriver_AbsorbXenogerm __instance)
        {
            foreach (Toil toil in toils)
            {
                if (toil.initAction is { } act)
                    toil.initAction = () =>
                    {
                        HelpMaps.Harm before = HelpMaps.HarmAt;
                        HelpMaps.HarmAt = HelpMaps.AnyOpen ? new HelpMaps.Harm(__instance.pawn.MapHeld, HistoryEventDefOf.AbsorbedXenogerm) : default;
                        try { act(); }
                        finally { HelpMaps.HarmAt = before; }
                    };
                yield return toil;
            }
        }
    }

    /// <summary>A caravan that comes to attack the town while its help map is open.</summary>
    [HarmonyPatch(typeof(SettlementUtility), nameof(SettlementUtility.AffectRelationsOnAttacked))]
    public static class Patch_SettlementUtility_AffectRelationsOnAttacked_Help
    {
        public static void Postfix(MapParent mapParent)
        {
            if (HelpMaps.AnyOpen) HelpMaps.Notify_Betrayed(mapParent?.Map);
        }
    }

    /// <summary>Who does the damage on a help map. Leaves at once when there is none.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.PostApplyDamage))]
    public static class Patch_Pawn_PostApplyDamage_Help
    {
        public static void Postfix(Pawn __instance, DamageInfo dinfo, float totalDamageDealt)
        {
            if (HelpMaps.AnyOpen && dinfo.Instigator is { } by) HelpMaps.Notify_Damaged(__instance, by as Pawn, by.Faction, totalDamageDealt);
        }
    }

    /// <summary>What of a faction is struck while the game counts the price of it: the game's own question about stray shots (below) does not say it.</summary>
    [HarmonyPatch]
    public static class Patch_Faction_TookDamage_Help
    {
        public static IEnumerable<MethodBase> TargetMethods() =>
        [
            AccessTools.Method(typeof(Faction), nameof(Faction.Notify_MemberTookDamage)),
            AccessTools.Method(typeof(Faction), nameof(Faction.Notify_BuildingTookDamage)),
        ];

        public static void Prefix(Thing __0, out Thing __state)
        {
            __state = HelpMaps.struck;
            HelpMaps.struck = HelpMaps.AnyOpen || __0 is Building { MapHeld: { Parent: Settlement { Faction: { IsPlayer: false } } } } ? __0 : null;
        }

        public static void Finalizer(Thing __state) => HelpMaps.struck = __state;
    }

    /// <summary>The explosion that strikes: all it hits is one accident.</summary>
    [HarmonyPatch(typeof(DamageWorker), "ExplosionDamageThing")]
    public static class Patch_DamageWorker_ExplosionDamageThing_Help
    {
        public static void Prefix(Explosion explosion, List<Thing> damagedThings, out (Explosion, List<Thing>) __state)
        {
            __state = HelpMaps.blast;
            HelpMaps.blast = (explosion, damagedThings);
        }

        public static void Finalizer((Explosion, List<Thing>) __state) => HelpMaps.blast = __state;
    }

    /// <summary>What a shot was when it left the gun (<see cref="HelpMaps.Notify_Launched"/>).</summary>
    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Launch), typeof(Thing), typeof(Vector3), typeof(LocalTargetInfo), typeof(LocalTargetInfo), typeof(ProjectileHitFlags), typeof(bool), typeof(Thing), typeof(ThingDef))]
    public static class Patch_Projectile_Launch_Help
    {
        public static void Postfix(Projectile __instance, Thing launcher, LocalTargetInfo intendedTarget) => HelpMaps.Notify_Launched(__instance, launcher, intendedTarget);
    }

    /// <summary>The shot whose harm is being done: every shot lands in its own tick, a beam as it is launched.</summary>
    [HarmonyPatch]
    public static class Patch_Projectile_Lands_Help
    {
        public static IEnumerable<MethodBase> TargetMethods() =>
        [
            AccessTools.Method(typeof(Projectile), "TickInterval"),
            AccessTools.Method(typeof(Bullet), "Impact"),
        ];

        public static void Prefix(Projectile __instance, out Projectile __state)
        {
            __state = HelpMaps.flying;
            HelpMaps.flying = __instance;
        }

        public static void Finalizer(Projectile __instance, Projectile __state)
        {
            HelpMaps.flying = __state;
            if (__instance.Destroyed && __state != __instance) HelpMaps.Notify_Landed(__instance);
        }
    }

    /// <summary>The game lets a shot go that was meant for an enemy of both; on a help map a few more (<see cref="HelpMaps.Forgives"/>).</summary>
    [HarmonyPatch(typeof(Faction), "IsMutuallyHostileCrossfire")]
    public static class Patch_Faction_IsMutuallyHostileCrossfire_Help
    {
        public static void Postfix(Faction __instance, DamageInfo dinfo, ref bool __result)
        {
            if (HelpMaps.struck == null) return;
            if (!__result) __result = HelpMaps.Forgives(__instance, dinfo);
            HelpMaps.pardoned = __result ? (HelpMaps.struck, dinfo.Instigator) : default;
        }
    }

    /// <summary>
    /// A blow from inside the harm of a hit that was let go belongs to it (Combat Extended turns what armor holds back of a bullet into a blunt one), whatever the kind of the damage and whoever
    /// works it out. What was let go is over with the hit. And whether the one who is hit lay there before.
    /// </summary>
    [HarmonyPatch(typeof(Thing), nameof(Thing.TakeDamage))]
    public static class Patch_Thing_TakeDamage_Help
    {
        public static void Prefix(Thing __instance, DamageInfo dinfo, out ((Thing, Thing) within, (Thing, Thing) pardoned, Thing lying) __state)
        {
            __state = (HelpMaps.within, HelpMaps.pardoned, HelpMaps.lying);
            HelpMaps.lying = __instance is Pawn { Downed: true } ? __instance : null;
            HelpMaps.within = HelpMaps.pardoned.hit == __instance && HelpMaps.pardoned.by == dinfo.Instigator ? HelpMaps.pardoned : default;
            HelpMaps.pardoned = default;
        }

        public static void Finalizer(((Thing, Thing) within, (Thing, Thing) pardoned, Thing lying) __state) => (HelpMaps.within, HelpMaps.pardoned, HelpMaps.lying) = __state;
    }

    /// <summary>
    /// The town's fallen leave nothing to take: the game asks no price for a dead body's things. Weapon and pack go when a defender goes down, the clothes when the defender dies. A body or a
    /// person carried in the arms stays. Those who once were of the colony lose only what the town lent them (<see cref="HelpMaps.FormerFalls"/>).
    /// </summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.DropAndForbidEverything))]
    public static class Patch_Pawn_DropAndForbidEverything_Help
    {
        public static bool Prefix(Pawn __instance)
        {
            if (!HelpMaps.AnyOpen || !HelpMaps.Defends(__instance)) return true;
            if (HelpMaps.Of(__instance.MapHeld) is { } r && r.formers.Contains(__instance.thingIDNumber)) return HelpMaps.FormerFalls(r, __instance);
            if (__instance.carryTracker?.CarriedThing is { } held and not (Pawn or Corpse)) __instance.carryTracker.DestroyCarriedThing();
            __instance.equipment?.DestroyAllEquipment();
            __instance.inventory?.DestroyAll();
            if (__instance.Dead) __instance.apparel?.DestroyAll();
            return true;
        }
    }

    /// <summary>The same for a weapon that falls from a hand that can hold it no more, before its owner goes down.</summary>
    [HarmonyPatch(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.TryDropEquipment))]
    public static class Patch_Pawn_EquipmentTracker_TryDropEquipment_Help
    {
        public static void Postfix(Pawn_EquipmentTracker __instance, ref ThingWithComps resultingEq)
        {
            if (resultingEq == null || !HelpMaps.AnyOpen || !HelpMaps.Defends(__instance.pawn)
                || !__instance.pawn.Dead && !__instance.pawn.Downed && __instance.pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)) return;
            if (HelpMaps.Of(__instance.pawn.MapHeld) is { } r && r.formers.Contains(__instance.pawn.thingIDNumber) && !r.lent.Contains(resultingEq.thingIDNumber))
            {
                if (__instance.pawn.Dead || __instance.pawn.inventory == null) return; // it lies where it fell
                resultingEq.DeSpawn();
                __instance.pawn.inventory.innerContainer.TryAdd(resultingEq);
                resultingEq = null;
                return;
            }
            resultingEq.Destroy();
            resultingEq = null;
        }
    }
}
