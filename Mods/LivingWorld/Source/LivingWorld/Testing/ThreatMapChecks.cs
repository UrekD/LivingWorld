using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using static System.FormattableString;

namespace LivingWorld.Testing;

/// <summary>
/// Plan threats-map (specs/town-threats.md, slice 2): the colony on the map of a town under threat. Each scene enters by <see cref="HelpMaps.TryEnter"/>, plays tick by tick (a yield
/// is the ticks to wait, or a save with a load) and leaves; after each the town must stand. The last scene keeps a downed colonist there for five days and prepares the mod for its
/// removal. <c>-livingworld-threats-map=baseline</c> only prepares and saves, to compare the load of both saves without the mod, <c>=last-town</c> does so after the help at the last town of a faction; <c>=name,name</c> plays only these scenes.
/// Plan threats-join (slice 3, the other file) plays its scenes on the same stage, with <c>-livingworld-threats-join=name,name</c>.
/// </summary>
internal static partial class ThreatMapChecks
{
    internal const string MapPlan = "threats-map", JoinPlan = "threats-join";
    private static string plan = MapPlan;
    private static string T => $"[LivingWorld:{plan}] ";
    private const int Hour = GenDate.TicksPerHour, Save = -1, GuardOff = 1000;
    internal const string VisitedSave = "lw-help-visited", LastTownSave = "lw-help-lasttown", BaselineSave = "lw-help-baseline";

    private static readonly List<string> problems = new List<string>();
    private static readonly Queue<(string id, Func<IEnumerable<int>> play)> scenes = new Queue<(string, Func<IEnumerable<int>>)>();
    private static IEnumerator<int> playing;
    /// <summary><see cref="loaded"/>: what the next load is to come back with, when that is not what was saved.</summary>
    private static string id = "start", counted, loaded;
    private static int wake, played, expected, saves, loads;

    internal static bool Done { get; private set; }

    internal static void Register(string name)
    {
        plan = name;
        AutoTest.DailyMetrics.Add(TownThreats.MetricsLine);
        AutoTest.AfterReload.Add(CheckLoad);
        AutoTest.Checks.Add(() =>
        {
            if (!Done) problems.Add($"{plan}: the days ran out in scene '{id}'");
            if (played != expected) problems.Add($"{plan}: {played} scenes were played, {expected} were expected");
            if (saves != loads) problems.Add($"{plan}: {saves} saves and {loads} loads");
            Log.Message($"{T}scenes={played} saves={saves} entered={HelpMaps.StatEntered} failed={HelpMaps.StatFailed} closed={HelpMaps.StatClosed} problems={problems.Count}");
            return problems;
        });
        if (!GenCommandLine.TryGetCommandLineArg("livingworld-" + plan, out string only) || only.NullOrEmpty()) only = null;
        if (only == "baseline") scenes.Enqueue((only, () => Prepare(BaselineSave)));
        else if (only == "last-town") scenes.Enqueue((only, LastTown)); // it takes the faction's other towns away: nothing can be played after it
        else
        {
            string[] names = only?.Split(',');
            void Scene(string name, Func<IEnumerable<int>> play)
            {
                if (names?.Contains(name) != false) scenes.Enqueue((name, play));
            }
            if (plan == JoinPlan) JoinScenes(Scene);
            else MapScenes(Scene);
            if (names != null && scenes.Count != names.Length) problems.Add($"{plan}: of the scenes {only} only {scenes.Count} exist");
        }
        expected = scenes.Count;
    }

    private static void MapScenes(Action<string, Func<IEnumerable<int>>> Scene)
    {
        Scene("refusals", Refusals);
        Scene("foreign-map", ForeignMap);
        Scene("partial", Partial);
        Scene("unplanned", Unplanned);
        Scene("warning", Warning);
        Scene("without-check", () => WithoutHook(HookGuard.HelpCheck, 0.1f));
        Scene("without-verdict", () => WithoutHook(HookGuard.HelpVerdict, 0.9f));
        Scene("silent", Silent);
        Scene("fight", FightCase);
        Scene("over", Over);
        Scene("damaged", Damaged);
        Scene("gravship", Gravship);
        Scene("kidnapped", Kidnapped);
        Scene("driven-off", () => DrivenOff(fallen: false));
        Scene("driven-off-fallen", () => DrivenOff(fallen: true));
        Scene("rescue", Rescue);
        Scene("switched-off", SwitchedOff);
        Scene("fallen", Fallen);
        Scene("fallen-won", () => PackDead(HelpResult.Fallen));
        Scene("left-won", () => PackDead(HelpResult.Left));
        Scene("betrayed", Betrayed);
        Scene("harm", Harm);
        Scene("door", Door);
        Scene("largest", Largest);
        Scene("clock", Clock);
        Scene("animals", Animals);
        Scene("idle", Idle);
        Scene("removal", Removal);
    }

    // ---- The runner ----------------------------------------------------------------------------------------------

    /// <summary>After every tick. True: save and load now.</summary>
    internal static bool Step(int elapsed)
    {
        if (Done || elapsed < 10) return false;
        try
        {
            HelpMaps.TestSide = side; // a load clears it
            Watch();
            if (Now < wake) return false;
            if (playing == null)
            {
                if (scenes.Count == 0)
                {
                    Done = true;
                    return false;
                }
                (id, Func<IEnumerable<int>> play) = scenes.Dequeue();
                Log.Message($"{T}{id}: starts at tick {Now}");
                AutoTest.Heartbeat(plan + " " + id);
                playing = play().GetEnumerator();
            }
            AutoTest.Heartbeat(plan + " " + id);
            bool more = playing.MoveNext();
            if (more && playing.Current == Save)
            {
                LongEventDrain.Drain(plan);
                (counted, loaded) = (loaded ?? Counts(), null);
                saves++;
                Log.Message($"{T}{id}: saved with {counted}");
                return true;
            }
            if (more) wake = Now + playing.Current;
            else
            {
                played++;
                playing = null;
            }
        }
        catch (Exception e)
        {
            Expect(false, "threw " + e);
            Done = true; // the next scene would start on the ruins of this one
        }
        finally
        {
            AutoTest.EndCase();
        }
        return false;
    }

    /// <summary>The loaded game before its first tick.</summary>
    private static void CheckLoad()
    {
        if (counted == null) return;
        string now = Counts();
        Expect(now == counted, $"saved with [{counted}], loaded with [{now}]");
        counted = null;
        loads++;
    }

    private static int Now => Find.TickManager.TicksGame;
    private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
    private static HelpMap Rec => Comp.lw_helpMaps?[0];
    private static Map HelpedMap => Rec is { } r ? Find.Maps.Find(m => m.uniqueID == r.mapId) : null;
    private static CompSettlementLife Life => TownThreats.Town(townId);
    private static Settlement Town => Life?.Settlement;
    private static TownThreat Threat => TownThreats.Of(Comp, townId);

    private static void Expect(bool ok, string message)
    {
        if (ok) return;
        problems.Add($"{id}: {message}");
        Log.Message($"{T}{id}: PROBLEM {message}");
    }

    // ---- The town and the colony's people ------------------------------------------------------------------------

    private static int townId = -1, turn, lame = -1, aims, raided, entries;
    private static readonly List<int> colonists = new List<int>();
    /// <summary>The side the next caravan comes in on; far from the pack in every scene that asks for no other.</summary>
    private static HelpSide? side = HelpSide.Far;

    private static void ComeIn(HelpSide? on) => HelpMaps.TestSide = side = on;

    private static readonly SettlementTierDef TopTier = DefDatabase<SettlementTierDef>.AllDefsListForReading.MaxBy(d => d.order);

    /// <summary>Another town for each scene, all of them fit for help: whole, at peace with the colony, without a threat.</summary>
    private static void StageTown(bool largest = false, Predicate<Faction> of = null, Predicate<Settlement> at = null)
    {
        Comp.lw_townThreats = null;
        ComeIn(HelpSide.Far);
        List<CompSettlementLife> fits = Comp.activeSettlements.Where(s =>
        {
            Settlement town = s.Settlement;
            Faction owner = town.Faction;
            return s.Active && owner is { IsPlayer: false, temporary: false, factionHostileOnHarmByPlayer: false } && owner != Faction.OfEmpire && owner.def.humanlikeFaction && !SettlementOps.Protected(town)
                && !town.HasMap && Comp.ExistingStateFor(owner) != null && owner.CanChangeGoodwillFor(Faction.OfPlayer, -1) && (of?.Invoke(owner) ?? !TownMapChecks.ReplacedTown(owner))
                && !Comp.roots.Exists(r => r.settlementId == town.ID) && TownMaps.Eligible(town) && TownMaps.PlannedPoints(s) != null
                && !WorldParty.All.Any(p => p.Destination == town) && at?.Invoke(town) != false;
        }).OrderBy(s => s.Settlement.Faction.HostileTo(Faction.OfPlayer)).ThenByDescending(s => largest ? s.Tier.order : 0).ThenBy(s => s.Settlement.ID).ToList();
        if (fits.Count == 0) throw new InvalidOperationException("no town to help");
        CompSettlementLife life = fits[largest ? 0 : turn++ % Mathf.Min(fits.Count, 5)];
        townId = life.parent.ID;
        life.population = largest ? Mathf.Max(life.population, TopTier.minPopulation * 1.05f) : 200f;
        life.garrison = TownMaps.GarrisonGoal(life);
        life.Settlement.GetComponent<EnterCooldownComp>()?.Stop(); // left behind by the scene before
        life.prosperity = 0.5f;
        life.sackSeverity = 0f;
        life.stock[LWDefOf.LW_Food.index] = 1000f;
        if (KcsgCompat.Generates(life.Settlement.Faction)) Find.World.info.initialMapSize = new IntVec3(200, 1, 200); // on the harness's small maps KCSG looks for building sites past the edge
        SetGoodwill(life.Settlement.Faction, 60);
        Find.GoodwillSituationManager.RecalculateAll(canSendHostilityChangedLetter: false); // the game holds a faction whose town was attacked at -80 for up to 1000 ticks after its map is gone
        (aims, raided) = (0, Raids());
    }

    /// <summary>A pack at the staged town: in its warning (below 0), or so far into its fight. The same <paramref name="number"/> rolls the same strengths.</summary>
    private static TownThreat Pack(float share, int number = -1)
    {
        CompSettlementLife life = Life;
        TownThreat r = TownThreats.Start(Comp, life, TownThreatKind.Manhunters, Now, near: false) ?? throw new InvalidOperationException("the game has no pack for this town");
        if (number >= 0) r.id = number;
        if (share >= 0f)
        {
            TownThreats.BeginFight(r, life, Now);
            int length = r.endTick - r.fightTick;
            r.fightTick = r.begunTick = Now - Mathf.RoundToInt(length * share);
            r.endTick = r.fightTick + length;
        }
        // Late in the fight not even two of a strong animal are left; of a weak one there are.
        if (Planned(r) < 4f) r.animal = "Rat";
        return r;
    }

    /// <summary>Goodwill and a neutral relation field by field, both ways, without the game's effects of a changed relation.</summary>
    private static void SetGoodwill(Faction f, int goodwill, FactionRelationKind kind = FactionRelationKind.Neutral)
    {
        foreach (FactionRelation rel in new[] { f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(f) }) (rel.baseGoodwill, rel.kind) = (goodwill, kind);
    }

    private static Caravan MakeCaravan(int count)
    {
        var people = new List<Pawn>();
        ThingDef rifle = DefDatabase<ThingDef>.GetNamed("Gun_BoltActionRifle");
        for (int i = 0; i < 60 && people.Count < count; i++)
        {
            Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            if (p.WorkTagIsDisabled(WorkTags.Violent) || p.Downed) continue;
            p.equipment.DestroyAllEquipment();
            p.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(rifle, rifle.MadeFromStuff ? GenStuff.DefaultStuffFor(rifle) : null));
            people.Add(p);
        }
        if (people.Count < count) throw new InvalidOperationException("no colonists who fight");
        colonists.AddRange(people.Select(p => p.thingIDNumber));
        return RoadChecks.MakeCaravan(Town.Tile, people.ToArray());
    }

    /// <summary>A caravan goes in at this share of the fight (below 0: in the warning), and what stands there is measured against the abstract fight.</summary>
    private static Map Enter(float share, bool largest = false, string animal = null)
    {
        StageTown(largest);
        return GoIn(share, animal);
    }

    private static Map GoIn(float share, string animal = null)
    {
        TownThreat threat = Pack(share);
        if (animal != null) threat.animal = animal;
        return Enter(threat, MakeCaravan(3), Life.garrison, share);
    }

    /// <summary>The animals the town's points stand for at this moment of the fight.</summary>
    private static float Planned(TownThreat threat)
    {
        (float attack, float defence) = TownThreats.SidesAt(threat, Life, Now);
        Faction faction = Town.Faction;
        return (TownMaps.HelpPoints(Life, KcsgCompat.Generates(faction) ? KcsgCompat.GroupKind() : null, out _) ?? 0f) * attack / defence / DefDatabase<PawnKindDef>.GetNamed(threat.animal).combatPower;
    }

    private static Map Enter(TownThreat threat, Caravan caravan, float full, float share)
    {
        CompSettlementLife life = Life;
        Faction faction = Town.Faction;
        int formers = Figures.FormersOf(Town).Count; // those who stand on the map are not at home any more
        bool layout = KcsgCompat.Generates(faction);
        if (HelpMaps.TryEnter(caravan, Town) is string why) throw new InvalidOperationException("the caravan stands outside: " + why);
        LongEventDrain.Drain(plan);
        entries++;
        HelpMap r = Rec;
        Map map = HelpedMap;
        List<Pawn> all = map.mapPawns.AllPawnsSpawned.ToList(), attackers = all.Where(Attacks).ToList(), defenders = all.Where(Defends).ToList();
        float done = Mathf.Max(0f, share), points = (TownMaps.HelpPoints(life, layout ? KcsgCompat.GroupKind() : null, out _) ?? 0f) * TownMaps.Last.pointsFactor;
        float dearest = defenders.Where(Lorded).Max(HelpMaps.PowerOf), beast = attackers.Max(p => p.kindDef.combatPower), wanted = r.defencePower * threat.AttackAt(Now) / threat.DefenceAt(Now);
        Expect(threat.phase == TownThreatPhase.Fight && Mathf.Abs(threat.Progress(Now) - done) < 0.01f, Invariant($"in at {threat.Progress(Now):F2} of the fight, not {done:F2}"));
        Expect(Mathf.Abs(life.garrison - (full - threat.loseGarrison * done)) < 0.5f, Invariant($"the garrison is {life.garrison:F1}, not {full - threat.loseGarrison * done:F1}"));
        // A former colonist stands in the place of a stranger and may be worth less. KCSG's buildings can bring guards of their own on top of the points.
        Expect(Mathf.Abs(r.defencePower - points) <= dearest * (1 + formers) + (layout ? 0.25f * points : 0f), Invariant($"defenders of {r.defencePower:F0} stand for {points:F0} points, more than one person ({dearest:F0}) off"));
        Expect(HelpMaps.TestPack != null || attackers.Count == 60 || Mathf.Abs(r.attackPower - wanted) <= beast, Invariant($"a pack of {r.attackPower:F0} for {wanted:F0} points, more than one animal ({beast:F0}) off"));
        Expect(defenders.All(p => Lorded(p) || p.GetLord()?.LordJob is LordJob_ManTurrets), "a defender is neither under the lord that holds the town nor at a mortar");
        Expect(defenders.All(p => p.mindState.duty is not { wanderRadius: > Region.GridSize }), "a defender strolls farther than the game can handle");
        Expect(all.All(p => Defends(p) || p.Downed || !TownMaps.IsDefender(p, faction)), "one of the town stands on the map and is not in the record");
        Expect(attackers.All(p => p.MentalStateDef == MentalStateDefOf.ManhunterPermanent), "an animal of the pack is not a manhunter");
        Expect(attackers.All(p => !r.rect.Contains(p.Position)), "an animal of the pack starts among the buildings");
        List<Corpse> bodies = map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>().Where(c => c.InnerPawn.Faction == faction || c.InnerPawn.kindDef.defName == r.animal).ToList();
        Expect(bodies.Count <= 15 || layout, $"{bodies.Count} bodies"); // some of KCSG's buildings have a dead one of their own
        List<string> gear = bodies.SelectMany(c => (c.InnerPawn.apparel?.WornApparel ?? new List<Apparel>()).Concat(c.InnerPawn.equipment?.AllEquipmentListForReading ?? new List<ThingWithComps>())).Select(t => t.def.defName).ToList();
        Expect(gear.Count == 0, "the bodies bear gear: " + string.Join(", ", gear));
        Expect(done < 0.5f || bodies.Count > 0, "half the fight is over and nobody lies there");
        Pawn[] ours = Colonists(map).ToArray();
        Expect(ours.Length == colonists.Count && (r.side != HelpSide.Far || ours.All(p => p.Position.DistanceTo(r.pack) > p.Position.DistanceTo(r.rect.CenterCell))), "the colony's people came in on the side of the pack, or not all");
        foreach (Pawn p in ours) p.drafter.FireAtWill = false; // the stray shots are played in threats-join
        Log.Message(Invariant($"{T}{id}: {Town.Label} ({faction.def.defName}, {life.Tier.defName}), grounds {r.rect.Width}x{r.rect.Height} on {map.Size.x}, {defenders.Count} defenders ({defenders.Count(p => !Lorded(p))} at mortars) {r.defencePower:F0} of {points:F0}, {attackers.Count} {r.animal} {r.attackPower:F0} of {wanted:F0}, {bodies.Count} bodies, {map.listerThings.GetThingsOfType<Building_Door>().Count(d => d.Faction == faction)} doors"));
        return map;
    }

    // ---- Who is there --------------------------------------------------------------------------------------------

    private static bool Attacks(Pawn p) => Rec?.attackers.Contains(p.thingIDNumber) == true;
    private static bool Defends(Pawn p) => Rec?.defenders.Contains(p.thingIDNumber) == true;
    private static bool Ours(Pawn p) => colonists.Contains(p.thingIDNumber);
    private static bool Lorded(Pawn p) => p.GetLord()?.LordJob is LordJob_DefendPoint;
    private static IEnumerable<Pawn> Colonists(Map map) => map.mapPawns.AllPawnsSpawned.Where(p => !p.Dead && Ours(p));
    private static List<Pawn> Standing(Map map, Func<Pawn, bool> side) => map.mapPawns.AllPawnsSpawned.Where(p => !p.Dead && !p.Downed && side(p)).ToList();
    private static bool Hurt(Pawn p) => p.Dead || p.Downed || p.health.hediffSet.hediffs.Any(h => h is Hediff_Injury && !h.IsPermanent());

    private static void Kill(Map map, Func<Pawn, bool> side, int leave = 0)
    {
        foreach (Pawn p in Standing(map, side).Skip(leave)) p.Kill(null);
    }

    private static bool AimsAtUs(Pawn p) =>
        p.mindState.enemyTarget is Pawn enemy && Ours(enemy)
        || p.CurJob is { } job && (job.def == JobDefOf.AttackMelee || job.def == JobDefOf.AttackStatic) && job.targetA.Thing is Pawn target && Ours(target);

    private static int Raids() => Comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyRaidedTown);

    /// <summary>Every 60 ticks of an open map: the town stands, no defender turns on the colony, no raid was sent; and the test keeps its colonists alive.</summary>
    private static void Watch()
    {
        if (Now % HelpMaps.CountInterval != 0 || HelpedMap is not { } map) return;
        if (Town is not { Destroyed: false, Spawned: true }) throw new InvalidOperationException("the town is gone with the colony on its map");
        if (Rec.result != HelpResult.Betrayed) aims += map.mapPawns.AllPawnsSpawned.Count(p => Defends(p) && !p.Downed && AimsAtUs(p));
        int sent = Town.GetComponent<TimedDetectionRaids>()?.RaidsSentCount ?? 0;
        if (sent > 0) throw new InvalidOperationException("a raid was sent to the help map");
        foreach (Pawn p in Colonists(map).ToArray())
        {
            if (p.needs?.food != null) p.needs.food.CurLevel = p.needs.food.MaxLevel;
            if (p.thingIDNumber != lame && !p.Downed && p.health.summaryHealth.SummaryHealthPercent >= 0.7f) continue;
            foreach (Hediff h in p.health.hediffSet.hediffs.Where(h => h.def.isBad && h is not Hediff_MissingPart).ToArray()) p.health.RemoveHediff(h);
        }
    }

    /// <summary>What a save must bring back.</summary>
    private static string Counts()
    {
        if (Rec is not { } r) return "no help map";
        Map map = HelpedMap;
        if (map == null) return Invariant($"a record without a map, threat {r.threatId} {r.result}, closed {r.closed}, left {r.attackersLeft:F3} and {r.defendersLeft:F3}, scar {r.scar:F3}");
        int Down(Func<Pawn, bool> side) => map.mapPawns.AllPawnsSpawned.Count(p => p.Downed && side(p));
        TownThreat t = Threat;
        return Invariant($"map {r.mapId} threat {r.threatId} {r.kind} {r.animal} {r.result} driven={r.driven}, attackers {Standing(map, Attacks).Count}+{Down(Attacks)} of {r.attackers.Count} ({r.attackPower:F1}), defenders {Standing(map, Defends).Count}+{Down(Defends)} of {r.defenders.Count} ({r.defencePower:F1}), under the lord {map.mapPawns.AllPawnsSpawned.Count(p => Defends(p) && Lorded(p))}, colonists {Colonists(map).Count()}, buildings {r.buildings}, grounds {r.rect}, pack {r.pack}, garrison {Life.garrison:F2}/{r.garrison:F2}/{Life.mapGarrison:F2}, goodwill {Town.Faction.PlayerGoodwill}, sides {r.attack:F2}/{r.defence:F2}, damage {r.damageByColony:F1}/{r.damageByTown:F1}, contact {r.contactTick}, left {r.left} of {r.progress:F3}, threat {t?.phase} {t?.fightTick}-{t?.endTick} since {t?.begunTick} visited={t?.visited}, let go {r.forgiven} in {r.blasts.Count} explosions, {r.helpers.Count} helpers, {r.entries} came in, the last {r.side}");
    }

    /// <summary>One of the colony's people loses their legs and lies there; <see cref="Watch"/> lets them lie.</summary>
    private static Pawn LayDown(Map map)
    {
        Pawn lying = Colonists(map).First();
        lame = lying.thingIDNumber;
        foreach (BodyPartRecord leg in lying.RaceProps.body.GetPartsWithTag(BodyPartTagDefOf.MovingLimbCore).ToArray())
            if (!lying.health.hediffSet.PartIsMissing(leg)) lying.health.AddHediff(HediffDefOf.MissingBodyPart, leg);
        foreach (Hediff_MissingPart gone in lying.health.hediffSet.hediffs.OfType<Hediff_MissingPart>()) gone.IsFresh = false;
        Expect(lying.Downed, "a colonist without legs stands");
        return lying;
    }

    // ---- Going home ----------------------------------------------------------------------------------------------

    private static void Leave(Map map, int stays = -1)
    {
        List<Pawn> people = Colonists(map).Where(p => p.thingIDNumber != stays).ToList();
        if (people.Count == 0) return;
        CaravanExitMapUtility.ExitMapAndCreateCaravan(people, Faction.OfPlayer, map.Tile, CaravanExitMapUtility.RandomBestExitTileFrom(map), PlanetTile.Invalid, sendMessage: false);
    }

    /// <summary>
    /// Everybody leaves, the game closes the map, and the town must stand: charged once for those who fell there, not named in the colony's deeds, free for the next. The abstract fight has
    /// taken over what the map left, and ends or goes on by it. <paramref name="then"/> is told how it ended (null: it goes on) while all is still as the visit left it. With
    /// <paramref name="save"/> the game is saved and loaded in between, after the map went and before its record is used up.
    /// </summary>
    private static IEnumerable<int> GoHome(HelpResult wanted, bool leave = true, Action<string> then = null, bool save = false)
    {
        if (save) while (Now % HelpMaps.CountInterval != 20) yield return 1; // the count is far off
        HelpMap r = Rec;
        TownThreat threat = Threat;
        int closed = HelpMaps.StatClosed;
        float garrison = Life.garrison, uncharged = -1f;
        string ended = null;
        void Listen() => TownThreats.TestEnded = (t, _, why) => ended = t == threat ? why : ended;
        Listen();
        if (leave) Leave(HelpedMap);
        for (int i = 0; i <= Hour && Rec != null; i++)
        {
            // The game logs an error of its own when somebody who burned as a map closed dies later: the fire they carry is long gone.
            foreach (Fire fire in HelpedMap?.listerThings.GetThingsOfType<Fire>().ToArray() ?? Array.Empty<Fire>()) fire.Destroy();
            yield return 1;
            if (Rec == null || HelpedMap != null || uncharged >= 0f) continue;
            uncharged = Life.garrison;
            Expect(Rec.closed, "the map is gone and left no picture of itself");
            if (!save) continue;
            save = false;
            yield return Save;
            (r, threat) = (Rec ?? r, Threat ?? threat);
            Listen();
        }
        TownThreats.TestEnded = null;
        Expect(!save, "the record was used up before the game could be saved");
        Expect(Rec == null && HelpMaps.StatClosed == closed + 1, "the map was not closed within an hour of leaving");
        Expect(r.result == wanted, $"it came out as {r.result}, not {wanted}");
        Expect(Town is { Destroyed: false, Spawned: true, HasMap: false }, "the town is gone after the help");
        Expect(aims == 0, $"defenders aimed at the colony's people {aims} times");
        Expect(Life.mapGarrison < 0f, "the record of the town's map was not spent");
        if (wanted == HelpResult.Betrayed) Expect(uncharged < 0f || Mathf.Abs(Life.garrison - uncharged) < 2f, Invariant($"after the usual aftermath the town was charged again, from {uncharged:F1} to {Life.garrison:F1}"));
        else
        {
            float due = Mathf.Max(0f, garrison - r.garrison * (1f - r.defendersLeft));
            Expect(uncharged < 0f || Mathf.Abs(uncharged - garrison) < 2f, Invariant($"the garrison went from {garrison:F1} to {uncharged:F1} when the map closed, before the count"));
            Expect(Mathf.Abs(Life.garrison - due) < 2f, Invariant($"the garrison went from {garrison:F1} to {Life.garrison:F1}, not {due:F1}, with {r.defendersLeft:P0} of the defenders left"));
            Expect(Raids() == raided, "the chronicle says the colony raided the town");
        }
        string end = r.result == HelpResult.Betrayed ? "betrayed" : r.attackersLeft <= 0f ? "won" : r.result == HelpResult.Fallen ? "lost" : null;
        Expect(threat == null || ended == end && (Threat == null) == (end != null), Invariant($"{r.result} with {r.attackersLeft:P0} of the attackers left, and the fight ended as '{ended}', not '{end}'"));
        if (Threat is { } still)
        {
            string why = HelpMaps.Refusal(Comp, Town, Now);
            Expect(still.visited && why is "visited" or "hostile" or "over", $"a second visit for the same threat: '{why}'");
            int length = still.endTick - Now;
            Expect(length <= r.left && length >= r.left - 2 * HelpMaps.CountInterval, $"the fight has {length} ticks to go after the map, not {r.left}");
        }
        then?.Invoke(ended);
        Tidy();
    }

    private static void Tidy()
    {
        Comp.lw_townThreats = null;
        Comp.lw_threatCredits = null;
        Disband();
        colonists.Clear();
        lame = -1;
        if (Town is { } town) SetGoodwill(town.Faction, 0);
    }

    /// <summary>The colony's people on the road are gone, so nothing meets them there.</summary>
    private static void Disband()
    {
        foreach (Caravan c in Find.WorldObjects.Caravans.Where(c => c.PawnsListForReading.Any(Ours)).ToArray())
        {
            Pawn[] people = c.PawnsListForReading.ToArray();
            c.RemoveAllPawns();
            if (!c.Destroyed) c.Destroy();
            foreach (Pawn p in people)
                if (!p.Destroyed) p.Destroy();
        }
    }

    // ---- The scenes ----------------------------------------------------------------------------------------------

    /// <summary>The caravan is turned away with this word, and it and the town are as before.</summary>
    private static void Turned(Caravan caravan, string wanted, Action set, Action back)
    {
        set();
        try
        {
            string why = HelpMaps.TryEnter(caravan, Town);
            Expect(why == wanted, $"turned away with '{why}', not '{wanted}'");
            Expect(caravan is { Destroyed: false, Spawned: true } && !Town.HasMap, $"'{wanted}': the caravan or the town is not as before");
        }
        finally
        {
            back();
        }
    }

    /// <summary>A fault of the scene's own: exactly one error is logged for it, and that is taken off the run's count.</summary>
    private static void OneError(Action fault)
    {
        int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
        fault();
        LongEventDrain.Drain(plan);
        Expect(AutoTest.ErrorCount == errors + 1, $"the fault logged {AutoTest.ErrorCount - errors} errors, not 1");
        while (AutoTest.FirstErrors.Count > first) AutoTest.FirstErrors.RemoveAt(AutoTest.FirstErrors.Count - 1);
        AutoTest.ErrorCount = errors;
    }

    /// <summary>Who is turned away, with the caravan left where it stands and nothing written; and a map that fails, in the warning and in the fight.</summary>
    private static IEnumerable<int> Refusals()
    {
        StageTown();
        CompSettlementLife life = Life;
        Caravan caravan = MakeCaravan(3);
        float full = life.garrison;
        void Turned(string wanted, Action set, Action back) => ThreatMapChecks.Turned(caravan, wanted, set, back);
        void Nothing() { }
        Turned("no threat", Nothing, Nothing);
        TownThreat threat = Pack(-1f);
        string animal = threat.animal;
        Expect(HelpMaps.Refusal(Comp, Town, Now) == null, $"a town in its warning cannot be helped: '{HelpMaps.Refusal(Comp, Town, Now)}'");
        bool on = LivingWorldMod.Stored.townThreats;
        Turned("over", () => LivingWorldMod.Stored.townThreats = false, () => LivingWorldMod.Stored.townThreats = on);
        Turned("kind", () => threat.kind = TownThreatKind.Insects, () => threat.kind = TownThreatKind.Manhunters);
        Turned("visited", () => threat.visited = true, () => threat.visited = false);
        Turned("slot", () => Comp.lw_helpMaps = [new HelpMap { townId = -5, mapId = -5 }], () => Comp.lw_helpMaps = null);
        Turned("hostile", () => SetGoodwill(Town.Faction, -80, FactionRelationKind.Hostile), () => SetGoodwill(Town.Faction, 60));
        Expect(HelpMaps.CannotJoin(Comp, caravan, Town) == null, $"the caravan cannot join: '{HelpMaps.CannotJoin(Comp, caravan, Town)}'");
        War war = null;
        Turned("shut", () =>
        {
            war = SidesChecks.StandAgainst(Comp, Town.Faction);
            Expect(HelpMaps.CannotJoin(Comp, caravan, Town) is { } said && said == Sides.InspectLine(Town), $"the button at a town that is shut by the side taken says '{HelpMaps.CannotJoin(Comp, caravan, Town)}'");
        }, () => Comp.wars.Remove(war));
        Expect(HelpMaps.CannotJoin(Comp, caravan, Town) == null, "after the step back the caravan cannot join");
        Turned("few defenders", () => life.garrison = 0f, () => life.garrison = full);
        Turned("no attackers", () => threat.animal = "LW_NoSuchBeast", () => threat.animal = animal);
        WorldParty band = null;
        Turned("siege", () => band = Camp(life), () => band?.Destroy());
        life.garrison = full;
        foreach (bool fight in new[] { false, true })
        {
            if (fight)
            {
                Comp.lw_townThreats = null;
                threat = Pack(0.5f);
                float attack = threat.attack;
                Turned("few attackers", () => threat.attack = 0.01f, () => threat.attack = attack);
            }
            float garrison = full - (fight ? threat.loseGarrison * 0.5f : 0f);
            (TownThreatPhase, int, int) was = (threat.phase, threat.fightTick, threat.endTick);
            int maps = Find.Maps.Count;
            OneError(() => Turned("error", () => HelpMaps.TestPlacing = _ => throw new InvalidOperationException("help map fixture fault"), () => HelpMaps.TestPlacing = null));
            Expect(Rec == null && Find.Maps.Count == maps, "a map that failed is still there, or its record");
            Expect((threat.phase, threat.fightTick, threat.endTick) == was && !threat.visited && Threat == threat, "a map that failed changed the threat");
            Expect(Mathf.Abs(life.garrison - garrison) < 0.5f && life.mapGarrison < 0f, Invariant($"a map that failed left a garrison of {life.garrison:F1}, not {garrison:F1}, or a record of it"));
            Expect(HelpMaps.Refusal(Comp, Town, Now) == null && !Town.EnterCooldownBlocksEntering(), "after a map that failed nobody can try again");
        }
        EnterCooldownComp cooldown = Town.GetComponent<EnterCooldownComp>();
        Turned("cooldown", () => cooldown.Start(1f), () =>
        {
            Expect(cooldown.TicksLeft == GenDate.TicksPerDay, $"of a cooldown of a day {cooldown.TicksLeft} ticks are left at once");
            cooldown.Stop();
        });
        yield return HelpMaps.CountInterval;
        // The caravan that was turned away goes in after all.
        life.garrison = full;
        Comp.lw_townThreats = null;
        Enter(Pack(0.5f), caravan, full, 0.5f);
        yield return HelpMaps.CountInterval;
        foreach (int w in GoHome(HelpResult.Left)) yield return w;
    }

    /// <summary>Another map of the colony stands on the town's tile: nobody goes in, and that map stays as it is.</summary>
    private static IEnumerable<int> ForeignMap()
    {
        StageTown();
        Caravan caravan = MakeCaravan(3);
        Pack(0.5f);
        var camp = (MapParent)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Camp);
        camp.Tile = Town.Tile;
        camp.SetFaction(Faction.OfPlayer);
        Find.WorldObjects.Add(camp);
        try
        {
            Map map = MapGenerator.GenerateMap(new IntVec3(80, 1, 80), camp, new MapGeneratorDef { genSteps = new List<GenStepDef>() }, extraInitBeforeContentGen: m =>
            {
                foreach (IntVec3 cell in m.AllCells) m.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
            });
            LongEventDrain.Drain(plan);
            Turned(caravan, "map", () => { }, () => { });
            Expect(Find.Maps.Contains(map) && camp.Spawned && camp.Map == map && Rec == null, "the camp's map is gone, or it is taken for the town's");
        }
        finally
        {
            if (camp.HasMap) Current.Game.DeinitAndRemoveMap(camp.Map, notifyPlayer: false);
            if (camp.Spawned) camp.Destroy();
        }
        Tidy();
        yield return HelpMaps.CountInterval;
    }

    /// <summary>
    /// The way onto the map breaks off: at the second of the colony's people everybody is back in the caravan with all they carry, at the first entry and when a caravan joins; when they all
    /// stand on the map already, they are in.
    /// </summary>
    private static IEnumerable<int> Partial()
    {
        StageTown();
        Caravan first = MakeCaravan(3);
        TownThreat threat = Pack(0.5f);
        Load(first);
        OneError(() => Broken(typeof(Pawn), nameof(Pawn.SpawnSetup), 2, () => Turned(first, "error", () => { }, () => { })));
        Expect(Rec == null && !threat.visited, "a record or a visit is left of an entry that broke off");
        Back(first, 3);
        OneError(() => Broken(typeof(CaravanEnterMapUtility), "DraftColonists", 1, () => Expect(HelpMaps.TryEnter(first, Town) == null, "the caravan is not in, and all its people stand on the map")));
        Map map = HelpedMap;
        if (map == null || !Find.Maps.Contains(map)) throw new InvalidOperationException("the map was closed over the colony's people");
        Expect(threat.visited && first.Destroyed && Colonists(map).Count() == 3, "not all of the first caravan are in");
        Caravan second = MakeCaravan(2);
        Load(second);
        string why = null;
        OneError(() => Broken(typeof(Pawn), nameof(Pawn.SpawnSetup), 2, () => why = HelpMaps.TryEnter(second, Town)));
        Expect(why == "error" && second is { Destroyed: false, Spawned: true } && HelpedMap == map && Colonists(map).Count() == 3, $"a caravan that broke off while joining: '{why}', {Colonists(map).Count()} on the map");
        Back(second, 2);
        Expect(HelpMaps.TryEnter(second, Town) == null, "the second caravan cannot join after all");
        // The game says nothing, and one of them is outside: they are a caravan there, and come in after the others.
        Caravan third = MakeCaravan(2);
        Load(third);
        Pawn left = third.PawnsListForReading[1];
        OneError(() => AtTheEnd(() => left.DeSpawn(), () => why = HelpMaps.TryEnter(third, Town)));
        Expect(why == null && Colonists(map).Count() == 6 && left.GetCaravan() is { Spawned: true } alone && alone.Tile == Town.Tile, $"one who was left outside: '{why}', {Colonists(map).Count()} on the map, caravan {left.GetCaravan()?.Label ?? "none"}");
        Back(left.GetCaravan(), 1);
        Expect(HelpMaps.TryEnter(left.GetCaravan(), Town) == null, "who was left outside cannot join after all");
        int people = 7;
        if (ModsConfig.OdysseyActive)
        {
            Caravan flown = MakeCaravan(1);
            Load(flown);
            people++;
            Pawn pilot = flown.PawnsListForReading[0];
            Thing shuttle = ThingMaker.MakeThing(ThingDefOf.PassengerShuttle);
            shuttle.SetFaction(Faction.OfPlayer);
            pilot.inventory.innerContainer.TryAdd(shuttle);
            flown.hasShuttleDirty = true;
            // Its load stays in it, as in one that never got a place.
            OneError(() => AtTheEnd(() => shuttle.DeSpawn(DestroyMode.WillReplace), () => why = HelpMaps.TryEnter(flown, Town)));
            Expect(why == null && pilot.Spawned && !shuttle.Destroyed && shuttle.holdingOwner == pilot.inventory.innerContainer && Silver(pilot) == 50, $"a shuttle that found no place: '{why}', destroyed {shuttle.Destroyed}, {Silver(pilot)} silver with its pilot");
        }
        List<Pawn> all = Colonists(map).ToList();
        Expect(all.Count == people && all.Sum(Silver) == people * 50, $"{all.Count} people with {all.Sum(Silver)} silver are in, not {people} with {people * 50}");
        foreach (Pawn p in all) p.drafter.FireAtWill = false;
        yield return HelpMaps.CountInterval;
        foreach (int w in GoHome(HelpResult.Left)) yield return w;

        void Load(Caravan caravan)
        {
            foreach (Pawn p in caravan.PawnsListForReading)
            {
                foreach (Thing t in p.inventory.innerContainer.Where(t => t.def == ThingDefOf.Silver).ToArray()) t.Destroy();
                RoadChecks.Give(p, ThingDefOf.Silver, 50);
            }
        }
        int Silver(Pawn p) => p.inventory.innerContainer.TotalStackCountOfDef(ThingDefOf.Silver);
        void Back(Caravan caravan, int count) => Expect(caravan.PawnsListForReading.Count == count && caravan.PawnsListForReading.All(p => !p.Spawned && !p.Dead && Find.WorldPawns.Contains(p) && Silver(p) == 50),
            $"{caravan.PawnsListForReading.Count} of {count} are back in the caravan, or not with all they had");
    }

    /// <summary>A map without the fight that was planned: the town was not made for our points, a defender follows somebody else, the animals stay calm, or one side is down to nothing. The caravan stays outside.</summary>
    private static IEnumerable<int> Unplanned()
    {
        void Case(string wanted, Action<Map> spoil, Action<TownThreat> set = null)
        {
            StageTown();
            Caravan caravan = MakeCaravan(3);
            TownThreat threat = Pack(0.5f);
            set?.Invoke(threat);
            Turned(caravan, wanted, () => HelpMaps.TestPlacing = spoil, () => HelpMaps.TestPlacing = null);
            LongEventDrain.Drain(plan);
            Expect(Rec == null && !threat.visited, $"'{wanted}': a record or a visit is left");
            if (HelpedMap is { } map) Current.Game.DeinitAndRemoveMap(map, false);
            Comp.lw_helpMaps = null;
            Tidy();
        }
        Case("not our map", _ => HelpMaps.EntryOf(Town).stats.points = 0f);
        Case("not our fight", map =>
        {
            Pawn p = map.mapPawns.AllPawnsSpawned.First(p => TownMaps.IsDefender(p, Town.Faction) && Lorded(p));
            p.GetLord().RemovePawn(p);
            LordMaker.MakeNewLord(p.Faction, new LordJob_DefendPoint(p.Position), map, [p]);
        });
        var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".threatsmap");
        System.Reflection.MethodInfo rage = AccessTools.Method(typeof(MentalStateHandler), nameof(MentalStateHandler.TryStartMentalState));
        harmony.Patch(rage, prefix: new HarmonyMethod(typeof(ThreatMapChecks), nameof(Calm)));
        try
        {
            Case("no attackers", _ => { });
        }
        finally
        {
            harmony.Unpatch(rage, HarmonyPatchType.Prefix, harmony.Id);
        }
        // The garrison is just enough, until the losses up to now are written.
        Case("few defenders", _ => { }, threat =>
        {
            CompSettlementLife life = Life;
            threat.loseGarrison = life.garrison * 0.5f;
            while (life.garrison > 1f && HelpMaps.Refusal(Comp, Town, Now) == null) life.garrison *= 0.95f;
            life.garrison /= 0.95f;
            Expect(HelpMaps.Refusal(Comp, Town, Now) == null, $"no garrison is just enough: '{HelpMaps.Refusal(Comp, Town, Now)}'");
        });
        PawnKindDef rat = DefDatabase<PawnKindDef>.GetNamed("Rat");
        float power = rat.combatPower;
        try
        {
            Case("few attackers", _ => rat.combatPower = 100000f, threat => threat.animal = "Rat");
        }
        finally
        {
            rat.combatPower = power;
        }
        yield return HelpMaps.CountInterval;
    }

    private static bool Calm(ref bool __result) => __result = false;

    private static int faultAt;

    /// <summary>The game's method breaks at this call (for a pawn only the colony's people count) while this is done.</summary>
    private static void Broken(Type type, string method, int call, Action play)
    {
        var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".threatsmap");
        System.Reflection.MethodInfo target = AccessTools.Method(type, method);
        faultAt = call;
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(ThreatMapChecks), type == typeof(Pawn) ? nameof(BreakPawn) : nameof(BreakCall)));
        try
        {
            play();
        }
        finally
        {
            harmony.Unpatch(target, HarmonyPatchType.Prefix, harmony.Id);
        }
    }

    private static Action atTheEnd;

    /// <summary>The game's way onto the map is through but for its last steps when this is done to it, without an exception.</summary>
    private static void AtTheEnd(Action what, Action play)
    {
        var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".threatsmap");
        System.Reflection.MethodInfo target = AccessTools.Method(typeof(CaravanEnterMapUtility), "DraftColonists");
        atTheEnd = what;
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(ThreatMapChecks), nameof(EndStep)));
        try
        {
            play();
        }
        finally
        {
            harmony.Unpatch(target, HarmonyPatchType.Postfix, harmony.Id);
        }
    }

    private static void EndStep() => atTheEnd();

    private static void BreakPawn(Pawn __instance)
    {
        if (Ours(__instance)) BreakCall();
    }

    private static void BreakCall()
    {
        if (--faultAt == 0) throw new InvalidOperationException("help map fixture fault");
    }

    /// <summary>A war band in its camp before the town, as the storm waits for it.</summary>
    private static WorldParty Camp(CompSettlementLife town)
    {
        foreach (CompSettlementLife from in Comp.activeSettlements)
        {
            Faction f = from.Settlement.Faction;
            if (from == town || Comp.ExistingStateFor(f) is not { } state || !Military.CanLaunchBand(f, from, town)) continue;
            float garrison = from.garrison;
            from.garrison = 5000f;
            WorldParty band = Military.LaunchBand(Comp, state, from, town, 150f).party;
            from.garrison = garrison;
            if (band == null) continue;
            (band.siegeUntilTick, band.siegeFactionId) = (Now + Hour, town.Settlement.Faction.loadID);
            return band;
        }
        throw new InvalidOperationException("no band for a camp");
    }

    /// <summary>In during the warning: the fight starts at that moment and stands still while the colony is there. It goes on when the colony leaves, to its own end.</summary>
    private static IEnumerable<int> Warning()
    {
        Enter(-1f);
        TownThreat threat = Threat;
        int length = threat.endTick - Now;
        yield return 3 * Hour;
        Expect(Rec is { } r && Mathf.Abs(threat.endTick - Now - length) <= HelpMaps.CountInterval && threat.Progress(Now) < 0.01f, $"three hours on the map moved the fight: {threat.endTick - Now} of {length} ticks to go");
        Expect(TownThreats.HoldsBattle(Town), "a band could storm the town meanwhile");
        if (Rec.result != HelpResult.Open) Log.Message($"{T}{id}: the fight was over in three hours ({Rec.result})");
        HelpResult result = Rec.result;
        int left = Rec.left;
        Leave(HelpedMap);
        if (result == HelpResult.Open) result = HelpResult.Left;
        foreach (int w in GoHome(result, leave: false, then: over =>
        {
            if (over != null) return; // decided on the map
            Expect(Threat == threat && threat.endTick - Now <= left, "the fight does not go on after the colony left");
            string ended = null;
            TownThreats.TestEnded = (t, _, why) => ended = t == threat ? why : ended;
            TownThreats.HourlyStep(Comp, threat.endTick);
            TownThreats.TestEnded = null;
            Expect(ended == (threat.Won ? "won" : "lost"), $"after the help the fight ended as '{ended}'");
        })) yield return w;
    }

    /// <summary>
    /// With one of the two hooks gone, and the guard kept from putting it back, the other holds the town for five hours, also in a loaded game. Then a colonist lies there downed, and still
    /// the map draws nothing that is meant for the colony's home.
    /// </summary>
    private static IEnumerable<int> WithoutHook(HookGuard.Hook gone, float share)
    {
        var harmony = new Harmony(LivingWorldStartup.HarmonyId);
        gone.TakeOff(harmony);
        gone.repairs += GuardOff;
        try
        {
            Map map = Enter(share);
            if (gone == HookGuard.HelpVerdict)
            {
                // The control: the game's own verdict on a friendly town is a defeat, from the first tick.
                Expect(Defeated(map), "without our hook the game does not call the town defeated: the hooks prove nothing");
            }
            else Expect(!Defeated(map), "the verdict's hook does not answer");
            SettlementDefeatUtility.CheckDefeated(Town);
            NoHome(map);
            yield return 2 * Hour;
            yield return Save;
            yield return 3 * Hour;
            map = HelpedMap;
            Log.Message($"{T}{id}: five hours without {gone.Name}, {Rec.result}, defenders {Standing(map, Defends).Count}, attackers {Standing(map, Attacks).Count}");
            Kill(map, Attacks);
            yield return 2 * HelpMaps.CountInterval;
            LayDown(map);
            Leave(map, stays: lame);
            Disband();
            yield return Save;
            NoHome(HelpedMap);
            yield return Hour;
            foreach (int w in GoHome(Rec.result)) yield return w;
        }
        finally
        {
            gone.repairs -= GuardOff;
            gone.PutOn(harmony);
        }
    }

    /// <summary>The storyteller takes the map for a place away from home: by its tags, by the raid, and by what it comes up with in a thousand tries.</summary>
    private static void NoHome(Map map)
    {
        List<IncidentTargetTagDef> tags = map.IncidentTargetTags().ToList();
        Expect(tags.Contains(IncidentTargetTagDefOf.Map_Misc) && !tags.Contains(IncidentTargetTagDefOf.Map_PlayerHome), "the storyteller takes the map for " + string.Join(", ", tags.Select(t => t.defName)));
        Expect(!IncidentDefOf.RaidEnemy.TargetAllowed(map), "the storyteller could send a raid to the map");
        var drawn = new List<IncidentDef>();
        Rand.PushState(Now);
        try
        {
            for (int i = 0; i < 1000; i++)
                foreach (StorytellerComp comp in Find.Storyteller.storytellerComps) drawn.AddRange(Find.Storyteller.MakeIncidentsForInterval(comp, [map]).Select(f => f.def));
        }
        finally
        {
            Rand.PopState();
        }
        List<string> home = drawn.Where(d => d.targetTags.Contains(IncidentTargetTagDefOf.Map_PlayerHome) && !d.targetTags.Contains(IncidentTargetTagDefOf.Map_Misc)).Select(d => d.defName).Distinct().ToList();
        Expect(home.Count == 0, "the storyteller came up with " + string.Join(", ", home));
        Log.Message($"{T}{id}: tags {string.Join(", ", tags.Select(t => t.defName))}, {drawn.Count} incidents in 1000 tries ({string.Join(", ", drawn.Select(d => d.defName).Distinct())})");
    }

    /// <summary>With both hooks gone for good nobody goes in, not even to a map that is open, also in a loaded game; and the guard's own question does not end the town.</summary>
    private static IEnumerable<int> Silent()
    {
        StageTown();
        Caravan first = MakeCaravan(3);
        TownThreat threat = Pack(0.5f);
        float garrison = Life.garrison;
        WithoutBoth(repairable: false, () => Turned(first, "no guard", () => { }, () => { }));
        Expect(!threat.visited && Rec == null && Life.garrison == garrison, "an entry without a guard left a trace");
        Enter(threat, first, garrison, 0.5f);
        foreach (bool reload in new[] { false, true })
        {
            yield return HelpMaps.CountInterval;
            if (reload) yield return Save;
            Caravan second = MakeCaravan(1);
            WithoutBoth(repairable: false, () => Expect(HelpMaps.TryEnter(second, Town) == "no guard" && second is { Destroyed: false, Spawned: true }, $"a caravan could join without a guard (reload {reload})"));
            WithoutBoth(repairable: true, () => HookGuard.Tick(Comp, 249));
            if (Town is not { Destroyed: false, HasMap: true }) throw new InvalidOperationException("the guard's question made a ruin of the town");
            Disband();
        }
        foreach (int w in GoHome(HelpResult.Left)) yield return w;
    }

    /// <summary>Both hooks are off while this is done, within one tick; the guard may put the check's back, or neither.</summary>
    private static void WithoutBoth(bool repairable, Action play)
    {
        var harmony = new Harmony(LivingWorldStartup.HarmonyId);
        HookGuard.Hook[] both = [HookGuard.HelpVerdict, HookGuard.HelpCheck];
        int all = HookGuard.Repairs;
        int[] own = both.Select(h => h.repairs).ToArray();
        foreach (HookGuard.Hook hook in both)
        {
            hook.TakeOff(harmony);
            if (!repairable || hook == HookGuard.HelpVerdict) hook.repairs = GuardOff;
        }
        try
        {
            play();
        }
        finally
        {
            HookGuard.Repairs = all;
            for (int i = 0; i < both.Length; i++)
            {
                both[i].TakeOff(harmony);
                both[i].PutOn(harmony);
                both[i].repairs = own[i];
            }
        }
    }

    private static bool Defeated(Map map) => (bool)HookGuard.HelpVerdict.Target.Invoke(null, [map, map.ParentFaction]);

    /// <summary>The fight itself, with nothing done by the test: both sides hurt each other, nobody turns on the colony, and it comes to an end. Saved as soon as both have drawn blood.</summary>
    private static IEnumerable<int> FightCase()
    {
        Map map = Enter(0.5f);
        int start = Now, hurt = 0;
        while (Rec.result == HelpResult.Open && !(Rec.damageByTown > 0f && (hurt = map.mapPawns.AllPawnsSpawned.Count(p => Defends(p) && Hurt(p))) > 0) && Now - start < 5 * Hour) yield return 10;
        Expect(Rec.result == HelpResult.Open && Rec.damageByTown > 0f && hurt > 0, Invariant($"no fight: damage by the town {Rec.damageByTown:F0}, {hurt} defenders hurt, {Rec.result}"));
        yield return Save;
        map = HelpedMap;
        float before = Rec.damageByColony;
        if (Standing(map, Attacks).FirstOrDefault() is { } animal) animal.TakeDamage(new DamageInfo(DamageDefOf.Bullet, 2f, 1f, -1f, Colonists(map).First()));
        Expect(Rec.damageByColony > before, "the colony's own damage was not counted");
        while (Rec.result == HelpResult.Open && Now - start < 8 * Hour) yield return 10;
        (int attackers, int defenders) = (Standing(map, Attacks).Count, Standing(map, Defends).Count);
        Log.Message(Invariant($"{T}{id}: {Rec.result} after {Now - start} ticks, attackers {attackers}, defenders {defenders}, damage {Rec.damageByTown:F0} by the town"));
        Expect(Rec.result == HelpResult.Fallen && defenders == 0 || Rec.result == HelpResult.Held && defenders > 0, $"{Rec.result} with {attackers} attackers and {defenders} defenders");
        foreach (int w in GoHome(Rec.result)) yield return w;
    }

    /// <summary>Saved after the last attacker fell, and once more when the colony has left and the game has not closed the map yet.</summary>
    private static IEnumerable<int> Over()
    {
        Map map = Enter(0.5f);
        // A second caravan joins the open map.
        Expect(HelpMaps.TryEnter(MakeCaravan(2), Town) == null && Colonists(map).Count() == 5, "a second caravan could not join");
        yield return 30;
        Kill(map, Attacks);
        yield return 2 * HelpMaps.CountInterval;
        Expect(Rec.result == HelpResult.Held, $"with the pack dead it is {Rec.result}");
        Expect(HelpMaps.TryEnter(MakeCaravan(1), Town) == null && Colonists(map).Count() == 6, "nobody can come to those who are still there after the fight");
        yield return Save;
        yield return Hour;
        while (Now % HelpMaps.CountInterval != 20) yield return 1; // the count is far off
        Leave(HelpedMap);
        yield return Save;
        foreach (int w in GoHome(HelpResult.Held, leave: false)) yield return w;
    }

    /// <summary>
    /// A pack that reaches nobody for four hours is driven off: the colony can go home at once, and the animals, on their feet again, leave without another bite. The same when the town's
    /// soldiers are dead and only the colony's people stand there (<paramref name="fallen"/>).
    /// </summary>
    private static IEnumerable<int> DrivenOff(bool fallen)
    {
        Map map = Enter(0.1f);
        NoGuns(map); // their shots are blows too
        foreach (Pawn p in Standing(map, p => Attacks(p) || Defends(p))) p.stances.stunner.StunFor(GenDate.TicksPerDay, null, addBattleLog: false, showMote: false);
        yield return HelpMaps.CountInterval;
        if (fallen)
        {
            Kill(map, Defends);
            yield return HelpMaps.CountInterval;
            Expect(Rec.result == HelpResult.Fallen && !Rec.driven, $"with the defenders dead it is {Rec.result}, driven off {Rec.driven}");
        }
        int since = Rec.contactTick, told = Listen();
        while ((fallen ? !Rec.driven : Rec.result == HelpResult.Open) && Now - since < 5 * Hour) yield return 10;
        Expect(Told(told, "LW_Help_Held"), $"nobody says that the pack is gone: {Show(told)}");
        Expect(Rec.result == (fallen ? HelpResult.Fallen : HelpResult.Held) && Standing(map, Attacks).Count > 0 && Mathf.Abs(Now - since - 4 * Hour) <= 2 * HelpMaps.CountInterval, $"{Rec.result} after {Now - since} ticks without a blow");
        List<Pawn> pack = Standing(map, Attacks);
        Expect(pack.All(p => !p.InAggroMentalState), $"{pack.Count(p => p.InAggroMentalState)} of {pack.Count} animals driven off are still manhunters");
        Expect(Town.GetComponent<FormCaravanComp>().CanReformNow(), "with the pack driven off the caravan cannot go home");
        foreach (Pawn p in Standing(map, _ => true)) p.stances.stunner.StopStun();
        if (fallen)
        {
            // The fight is over: a shot at one that leaves earns nothing.
            Expect(Speaks(ThreatNews.Headline(Threat, Town), "LW_Threat_Safe".Translate().RawText), $"with the pack driven off the town reads '{ThreatNews.Headline(Threat, Town)}'");
            (Rec.damageByColony, Rec.damageByTown) = (19f, 81f);
            int helpers = Rec.helpers.Count;
            Pawn hunter = Colonists(map).First(p => !p.Downed && !Rec.helpers.Contains(p.thingIDNumber)), hit = pack.MaxBy(p => p.HealthScale);
            // A bruise on the trunk: a small animal loses a leg to any cut, which leaves no wound, or dies of it, now or while it walks home.
            BodyPartRecord trunk = hit.RaceProps.body.corePart;
            var blow = new DamageInfo(DamageDefOf.Blunt, Mathf.Min(5f, hit.health.hediffSet.GetPartHealth(trunk) / 2f), 999f, -1f, hunter, trunk);
            blow.SetAllowDamagePropagation(false);
            hit.TakeDamage(blow);
            hit.mindState.mentalStateHandler.Reset(); // the game lets some animals turn on whoever shoots them
            Expect(!hit.Dead && !hit.Downed && hit.health.hediffSet.hediffs.Any(h => h is Hediff_Injury), "the shot did not wound the animal: the case shows nothing");
            Expect(Mathf.Approximately(Rec.damageByColony, 19f) && Rec.helpers.Count == helpers, $"a shot at an animal that leaves counts: {Rec.damageByColony} damage, {Rec.helpers.Count - helpers} new helpers");
        }
        int freed = Now;
        // Told by who bit: wild animals of the same kind live on the map too.
        bites = 0;
        var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".threatsmap");
        System.Reflection.MethodInfo struck = AccessTools.Method(typeof(Pawn), nameof(Pawn.PostApplyDamage));
        harmony.Patch(struck, postfix: new HarmonyMethod(typeof(ThreatMapChecks), nameof(CountBite)));
        try
        {
            while (Now - freed < 12 * Hour && pack.Any(p => p.Spawned)) yield return 10;
            Log.Message($"{T}{id}: {pack.Count} animals driven off, {pack.Count(p => p.Dead)} of them dead, {pack.Count(p => p.Spawned)} still there after {Now - freed} ticks, {bites} bites");
            Expect(bites == 0, $"the pack bit {bites} times after it was driven off");
            // The control: the count sees a bite of one that is in the record.
            if (Standing(map, fallen ? Ours : Defends).FirstOrDefault() is { } bait) bait.TakeDamage(new DamageInfo(DamageDefOf.Bite, 1f, 0f, -1f, pack[0]));
            Expect(bites > 0, "a bite of the pack is not counted: the case shows nothing");
        }
        finally
        {
            harmony.Unpatch(struck, HarmonyPatchType.Postfix, harmony.Id);
        }
        Expect(pack.All(p => !p.Spawned && !p.Dead), "the animals driven off did not leave");
        told = Listen();
        foreach (int w in GoHome(fallen ? HelpResult.Fallen : HelpResult.Held, then: ended => Expect(ended == "won", $"with the pack driven off it ended as '{ended}'"))) yield return w;
        Expect(!fallen || !Told(told, "LW_Help_Thanks_Label"), $"the town thanks for a shot at animals that were leaving: {Show(told)}");
    }

    /// <summary>
    /// One of the colony's people lies there, the others have left, and one animal still stands somewhere when two come to carry them home. Reaching nobody it is driven off after four hours, over a
    /// load too, and they can leave. They struck no blow, so the fight stays the town's own and nobody thanks them.
    /// </summary>
    private static IEnumerable<int> Rescue()
    {
        Map map = Still(0.1f, "Rat"); // A boomrat's death blast could kill the one we leave standing.
        Kill(map, Attacks, leave: 1);
        int lying = LayDown(map).thingIDNumber;
        Leave(map, stays: lame);
        Disband();
        yield return 2 * HelpMaps.CountInterval;
        Expect(Rec.result == HelpResult.Left && !Rec.driven, $"with nobody on their feet it is {Rec.result}, driven off {Rec.driven}");
        Expect(HelpMaps.TryEnter(MakeCaravan(2), Town) == null, "nobody can come for the colonist who lies there");
        LongEventDrain.Drain(plan);
        foreach (Pawn p in Colonists(map)) (p.drafter.FireAtWill, p.playerSettings.hostilityResponse) = (false, HostilityResponseMode.Ignore);
        (Rec.damageByColony, Rec.damageByTown) = (50f, 50f); // with a victory of the colony's this would be thanked
        int since = Now, told = Listen(), goodwill = Town.Faction.PlayerGoodwill;
        yield return 2 * HelpMaps.CountInterval;
        Wild();
        Expect(!Town.GetComponent<FormCaravanComp>().CanReformNow(), "they can leave while the animal stands there: the case shows nothing");
        yield return 2 * Hour;
        Expect(!Rec.driven, $"driven off {Now - since} ticks after they came");
        yield return Save;
        while (!Rec.driven && Now - since < 5 * Hour) yield return 10;
        Wild();
        Expect(Rec.driven && Mathf.Abs(Now - since - 4 * Hour) <= 2 * HelpMaps.CountInterval, $"driven off {Rec.driven} after {Now - since} ticks without a blow");
        Expect(Rec.result == HelpResult.Left && Standing(HelpedMap, Attacks).Count == 1, $"it is {Rec.result} with {Standing(HelpedMap, Attacks).Count} animals on their feet");
        Expect(Town.GetComponent<FormCaravanComp>().CanReformNow(), $"after {Now - since} ticks without a blow those who came for the colonist cannot leave");
        Expect(Told(told, "LW_Help_Held"), $"nobody says that the pack is gone: {Show(told)}");
        foreach (int w in GoHome(HelpResult.Left, then: ended =>
        {
            Expect(ended == "won", $"with the last animal driven off it ended as '{ended}'");
            Expect(Find.WorldObjects.Caravans.Any(c => c.PawnsListForReading.Count == 3 && c.PawnsListForReading.Any(p => p.thingIDNumber == lying && !p.Dead)), "the colonist who lay there is not on the way home with the others");
            Expect(Town.Faction.PlayerGoodwill == goodwill && !Told(told, "LW_Help_Thanks_Label"), $"a rescue was thanked, goodwill {goodwill} is {Town.Faction.PlayerGoodwill}: {Show(told)}");
        })) yield return w;

        // A wild animal that hunts who lies there is the game's own danger: while it does, no caravan forms.
        static void Wild()
        {
            foreach (Pawn p in HelpedMap.mapPawns.AllPawnsSpawned.Where(p => p.Faction == null && p.RaceProps.Animal && !Attacks(p)).ToList()) p.Destroy();
        }
    }

    private static int bites;

    private static void CountBite(Pawn __instance, DamageInfo dinfo)
    {
        if (dinfo.Instigator is Pawn by && Attacks(by) && (Ours(__instance) || Defends(__instance))) bites++;
    }

    /// <summary>The setting is turned off while the colony is on the map: the fight ends with that map, or with a record that has none, and turning it on again at once revives nothing.</summary>
    private static IEnumerable<int> SwitchedOff()
    {
        Enter(0.5f);
        yield return HelpMaps.CountInterval;
        bool on = LivingWorldMod.Stored.townThreats;
        void Switch(bool to)
        {
            LivingWorldMod.Stored.townThreats = to;
            TownThreats.DropIfOff(Comp); // as when the settings are written
        }
        try
        {
            Switch(false);
            Expect(HelpMaps.Holds(Threat), "the setting took the fight from under the open map");
            yield return Save;
            Leave(HelpedMap);
            for (int i = 0; i <= Hour && Rec != null; i++) yield return 1;
            Switch(on);
            Expect(HelpedMap == null && Threat == null, "turned on again after the map closed, the fight goes on");
            yield return 2 * HelpMaps.CountInterval;
            Expect(Rec == null && Town is { Destroyed: false, HasMap: false }, "the record is still there, or the town is not");
            foreach (bool reload in new[] { false, true })
            {
                TownThreat threat = Pack(0.5f);
                Comp.lw_helpMaps = [new HelpMap { id = Comp.NextId(), townId = townId, mapId = 987654, threatId = threat.id, ownerId = Town.Faction.loadID }];
                Switch(false);
                loaded = "no help map";
                if (reload) yield return Save;
                else HelpMaps.Tick(Comp, Now);
                loaded = null;
                Switch(on);
                Expect(Rec == null && Threat == null, $"turned on again after a record without a map went (reload {reload}), the fight goes on");
                Comp.lw_townThreats = null;
            }
        }
        finally
        {
            LivingWorldMod.Stored.townThreats = on;
        }
        Tidy();
    }

    /// <summary>The last defender and the last attacker fall in the same count: the town fell, and stands on the world map all the same.</summary>
    private static IEnumerable<int> Fallen()
    {
        Map map = Enter(0.5f);
        yield return 30;
        Kill(map, p => Attacks(p) || Defends(p));
        yield return 2 * HelpMaps.CountInterval;
        Expect(Rec.result == HelpResult.Fallen, $"with both sides dead it is {Rec.result}");
        yield return Hour;
        foreach (int w in GoHome(HelpResult.Fallen)) yield return w;
    }

    /// <summary>
    /// The defenders fall and then the colony's people finish the pack, or the last of the colony's people on the map lies there and the town finishes it alone: the tab and an open Region page
    /// say so at once and after a load, and the result is still that the town fell, or that the colony left.
    /// </summary>
    private static IEnumerable<int> PackDead(HelpResult result)
    {
        Map map = Still(0.5f);
        int max = Tuning.T.regionMattersMax;
        bool follow = !Follows.Is(FollowKind.Town, townId);
        if (follow && !Follows.Toggle(FollowKind.Town, townId, Town.Label)) throw new InvalidOperationException("no more can be followed");
        var page = new Page_Region();
        int revision = Comp.chronicle.Revision;
        try
        {
            Tuning.T.regionMattersMax = 1000; // one page holds all
            if (result == HelpResult.Left)
            {
                LayDown(map);
                Leave(map, stays: lame);
                Disband();
            }
            else Kill(map, Defends);
            yield return 2 * HelpMaps.CountInterval;
            Expect(Rec.result == result && Standing(map, Attacks).Count > 0, $"with one side out of the fight it is {Rec.result} with {Standing(map, Attacks).Count} animals on their feet");
            Says(safe: false, "with the pack on its feet");
            Kill(map, Attacks);
            Says(safe: true, "with the pack dead");
            yield return 2 * HelpMaps.CountInterval;
            Expect(Rec.result == result && !Rec.driven, $"with the pack dead it is {Rec.result}, driven off {Rec.driven}");
            yield return Save;
            page = new Page_Region();
            Says(safe: true, "after the load");
        }
        finally
        {
            Tuning.T.regionMattersMax = max;
            if (follow) Follows.Toggle(FollowKind.Town, townId, Town.Label);
        }
        foreach (int w in GoHome(result, then: ended => Expect(ended == "won", $"with the pack dead it ended as '{ended}'"))) yield return w;

        void Says(bool safe, string when)
        {
            page.RefreshMatters(Now, 0f, false, revision);
            string tab = ThreatNews.TownLine(Life), rows = string.Join(" / ", page.matters.Where(m => m.kind == MatterKind.Threat).Select(m => m.what)), raw = (safe ? "LW_Threat_Safe" : "LW_Threat_Attack").Translate().RawText;
            Expect(Speaks(tab ?? "", raw), $"{when} the town's tab says '{tab}'");
            Expect(Speaks(rows, raw), $"{when} the Region page says '{rows}'");
        }
    }

    /// <summary>The colony makes an enemy of the town on its map: the usual aftermath, but no ruin while the map is open.</summary>
    private static IEnumerable<int> Betrayed()
    {
        Map map = Enter(0.1f);
        yield return 30;
        Faction faction = Town.Faction;
        faction.TryAffectGoodwillWith(Faction.OfPlayer, -200, canSendMessage: false, canSendHostilityLetter: false, lookTarget: Standing(map, Defends).First());
        Expect(faction.HostileTo(Faction.OfPlayer) && Rec.result == HelpResult.Betrayed, $"an enemy made on the map is {Rec.result}");
        Kill(map, Attacks);
        Kill(map, Defends);
        yield return 3 * HelpMaps.CountInterval;
        Expect(Rec.result == HelpResult.Betrayed, $"later it is {Rec.result}");
        Expect(HelpMaps.TryEnter(MakeCaravan(1), Town) == "hostile", "a caravan could join after the betrayal");
        float garrison = Life.garrison;
        foreach (int w in GoHome(HelpResult.Betrayed)) yield return w;
        Expect(TownMaps.LastAftermath is { skip: null, lost: > 0.9f } a && a.town == townId && Life.garrison < garrison, $"the usual aftermath did not come: {TownMaps.LastAftermath}");
        Expect(Raids() == raided + 1, "the chronicle does not say that the colony raided the town");
    }

    /// <summary>
    /// The colony harms one of the town in the ways the game charges without a place: each is a betrayal, and the usual aftermath comes. The same relation gone bad elsewhere is none.
    /// </summary>
    private static IEnumerable<int> Harm()
    {
        Map map = Enter(0.1f);
        yield return 30;
        Faction faction = Town.Faction;
        Pawn ours = Colonists(map).First(), away = MakeCaravan(1).PawnsListForReading[0];
        Pawn victim = Standing(map, Defends).First(p => p.GetStatValue(StatDefOf.PsychicSensitivity) > 0f);
        Pawn stranger = TestPeople.New(victim.kindDef, faction);
        void Lance(Pawn user, Pawn at) => ((ThingWithComps)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Apparel_PsychicShockLance"))).GetComp<CompTargetEffect_GoodwillImpact>().DoEffectOn(user, at);
        Neutral();
        Case("a quarrel without a place", HelpResult.Open, () => faction.TryAffectGoodwillWith(Faction.OfPlayer, -200, canSendMessage: false, canSendHostilityLetter: false));
        yield return 10; // a tick for each: every quarrel sends the whole town to new jobs
        Case("a lance far from the map", HelpResult.Open, () => Lance(away, stranger));
        yield return 10;
        Case("a quest that failed in the middle of a surgery", HelpResult.Open, () =>
        {
            HelpMaps.HarmAt = new HelpMaps.Harm(map, HistoryEventDefOf.PerformedHarmfulSurgery);
            faction.TryAffectGoodwillWith(Faction.OfPlayer, -200, canSendMessage: false, canSendHostilityLetter: false, reason: HistoryEventDefOf.QuestGoodwillReward);
            HelpMaps.HarmAt = default;
        });
        yield return 10;
        Case("surgery", HelpResult.Betrayed, () => AccessTools.Method(typeof(RecipeWorker), "ReportViolation").Invoke(new RecipeWorker(), [victim, ours, faction, -50, null]));
        yield return 10;
        if (ModsConfig.RoyaltyActive)
        {
            ours.ChangePsylinkLevel(1, sendLetter: false);
            ours.psychicEntropy.OffsetPsyfocusDirectly(1f);
            AbilityDef stun = DefDatabase<AbilityDef>.GetNamed("Stun");
            ours.abilities.GainAbility(stun);
            Case("a psycast", HelpResult.Betrayed, () => ours.abilities.GetAbility(stun).Activate(victim, LocalTargetInfo.Invalid));
            yield return 10;
        }
        Case("a lance", HelpResult.Betrayed, () => Lance(ours, victim));
        yield return 10;
        Rec.result = HelpResult.Open;
        Lance(ours, victim);
        Neutral(); // nobody shoots at those who leave
        aims = 0; // the test took each betrayal back, the town's people had already turned on the colony, rightly
        foreach (int w in GoHome(HelpResult.Betrayed)) yield return w;
        Expect(TownMaps.LastAftermath is { } a && a.town == townId, "the usual aftermath did not come");

        void Neutral()
        {
            SetGoodwill(faction, -70);
            map.attackTargetsCache.Notify_FactionHostilityChanged(faction, Faction.OfPlayer);
        }
        void Case(string what, HelpResult wanted, Action harm)
        {
            harm();
            Expect(faction.HostileTo(Faction.OfPlayer), $"{what} did not make an enemy of the town: the case shows nothing");
            Expect(Rec.result == wanted, $"after {what} it is {Rec.result}, not {wanted}");
            Rec.result = HelpResult.Open;
            Neutral();
        }
    }

    /// <summary>
    /// The animals and a door. An animal opens none, and the game sends it through an open one only while that cannot close: held open, or somebody stands or lies in it. So a defender behind
    /// a door is safe until (1) one of the town falls on the threshold, or (2) the pack breaks it, which it tries only when its prey slips away behind it. Before that a defender just walks
    /// in with the pack at the heels: now and then an animal slips in too, so that is only told. Everybody else is out of the way and nobody hits back; the animals act on their own.
    /// </summary>
    private static IEnumerable<int> Door()
    {
        Map map = Enter(0.1f, animal: "Wolf_Timber"); // strong enough to break a door
        yield return 10;
        NoGuns(map); // they would shoot the few animals before they are at the door
        if (!FindRoom(map, out Building_Door door, out IntVec3 outside, out List<IntVec3> inside)) throw new InvalidOperationException("no closed room with a door to the open");
        List<Pawn> two = Standing(map, Defends).Where(Lorded).Take(2).ToList();
        Pawn prey = two[0], guard = two[1];
        foreach (Pawn p in Standing(map, p => Defends(p) && !two.Contains(p))) p.Kill(null);
        Kill(map, Attacks, leave: 4);
        List<Pawn> pack = Standing(map, Attacks);
        // The colony's people wait at the far end: the animals go for the nearest, and that is to be the defender.
        inside.SortBy(c => c.DistanceToSquared(door.Position));
        IntVec3 near = inside.First(c => c.DistanceTo(door.Position) >= 2f), next = inside.First(c => c != near && c.DistanceTo(door.Position) >= 2f);
        List<Pawn> ours = Colonists(map).ToList();
        for (int i = 0; i < ours.Count; i++) Put(ours[i], inside[inside.Count - 1 - i]);
        Put(guard, next);
        foreach (Pawn p in ours.Concat(two)) Hold(p);
        bool In(Pawn p) => inside.Contains(p.Position);
        void Hold(Pawn p) => p.stances.stunner.StunFor(10 * GenDate.TicksPerDay, null, addBattleLog: false, showMote: false);
        void Walk(Pawn p, IntVec3 to)
        {
            p.stances.stunner.StopStun();
            p.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Goto, to), JobCondition.InterruptForced);
        }
        int bitten = 0;
        bool sound = true;
        void Care()
        {
            if (sound && !door.Destroyed) door.HitPoints = door.MaxHitPoints;
            if (In(prey) && Hurt(prey) && pack.Any(a => a.CurJob?.targetA.Thing == prey)) bitten++;
            foreach (Pawn p in pack.Concat(ours).Concat(two).Where(p => !p.Dead).ToArray())
                foreach (Hediff h in p.health.hediffSet.hediffs.Where(h => h.def.isBad && h is not Hediff_MissingPart && h is not Hediff_Addiction).ToArray()) p.health.RemoveHediff(h);
            if (prey.Dead) throw new InvalidOperationException("the prey died, the case shows nothing");
            if (pack.All(a => a.Dead)) throw new InvalidOperationException("the pack died, the case shows nothing");
        }
        void Clear()
        {
            foreach (Thing t in door.Position.GetThingList(map).Where(t => t.def.category == ThingCategory.Item).ToArray()) t.Destroy();
        }
        bool AtHeels() => pack.Any(a => !a.Dead && a.CurJob is { } j && j.def == JobDefOf.AttackMelee && j.targetA.Thing == prey && a.Position.DistanceTo(prey.Position) <= 2.9f);
        void PackOut()
        {
            foreach (Pawn a in pack.Where(a => !a.Dead)) Put(a, CellFinder.RandomClosewalkCellNear(outside, map, 5, c => c.GetRoom(map) == outside.GetRoom(map)));
        }

        // Only told: the door closes behind the prey, with or without an animal inside.
        PackOut();
        Put(prey, outside);
        for (int i = 0; i < 600 && !AtHeels(); i++) { Care(); yield return 1; }
        Walk(prey, near);
        for (int i = 0; i < 400 && !In(prey); i++) { Care(); yield return 1; }
        bool through = In(prey);
        Put(prey, near);
        Hold(prey);
        int slipped = 0;
        for (int i = 0; i < 1000; i++)
        {
            Care();
            yield return 1;
            if (pack.Any(a => !a.Dead && In(a))) slipped++;
        }
        Log.Message($"{T}{id}: {door.def.defName} of {door.HitPoints}/{door.MaxHitPoints} at {door.Position}: the prey {(through ? "walked in" : "did not get in by itself")}, an animal inside for {slipped} of 1000 ticks, bitten inside {bitten}");

        // (1) The guard goes out and falls on the threshold.
        bitten = 0;
        Clear(); // who was bitten down on the threshold dropped their weapon there
        for (int i = 0; i < 600 && (i == 0 || door.Open); i++) { PackOut(); Care(); yield return 1; }
        Expect(!door.Open, $"the door does not close: {string.Join(", ", door.Position.GetThingList(map).Select(t => t.def.defName))}");
        Walk(guard, outside);
        for (int i = 0; i < 600 && !(guard.Position == door.Position && door.Open); i++) { Care(); yield return 1; }
        Expect(guard.Position == door.Position, $"the guard did not get to the door, but to {guard.Position}");
        guard.Kill(null);
        int start = Now, first = -1;
        for (int i = 0; i < 2 * Hour && bitten == 0; i++)
        {
            Care();
            yield return 1;
            if (first < 0 && pack.Any(a => !a.Dead && In(a))) first = Now - start;
        }
        Log.Message($"{T}{id}: a defender fell on the threshold: the door is {(door.Open ? "open" : "closed")}, the first animal inside after {first} ticks, bitten inside {bitten} after {Now - start}");
        Expect(door.Open && first >= 0 && bitten > 0, "no attacker came through the open door to a defender");

        // (2) Through the closed door.
        Clear();
        for (int i = 0; i < 600 && (i == 0 || door.Open); i++) { PackOut(); Care(); yield return 1; }
        Expect(!door.Open, "the door does not close again");
        start = Now;
        sound = false;
        int rounds = 0, blows = 0;
        while (!door.Destroyed && rounds++ < 80)
        {
            PackOut();
            Put(prey, outside);
            for (int i = 0; i < 600 && !AtHeels(); i++) { Care(); yield return 1; }
            Put(prey, near);
            int points = door.HitPoints;
            for (int i = 0; i < 400 && !door.Destroyed; i++)
            {
                Care();
                yield return 1;
                if (i > 120 && !pack.Any(a => a.CurJob?.targetA.Thing == door)) break;
            }
            if (door.Destroyed || door.HitPoints < points) blows++;
        }
        bool broken = door.Destroyed;
        int brokenAfter = Now - start;
        bitten = 0;
        for (int i = 0; i < 2 * Hour && broken && bitten == 0; i++) { Care(); yield return 1; }
        Log.Message($"{T}{id}: the closed door {(broken ? "broken" : $"stands with {door.HitPoints}/{door.MaxHitPoints}")} after {rounds} rounds ({blows} with damage) and {brokenAfter} ticks, bitten inside {bitten} after {Now - start}");
        Expect(blows > 0, "the pack never struck the door its prey went behind");
        Expect(broken && bitten > 0, "no attacker came through the broken door to a defender");
        Kill(map, Attacks);
        yield return 2 * HelpMaps.CountInterval;
        foreach (int w in GoHome(HelpResult.Held)) yield return w;
    }

    private static void NoGuns(Map map)
    {
        foreach (Building_Turret gun in map.listerThings.GetThingsOfType<Building_Turret>().ToList()) gun.Destroy();
    }

    private static void Put(Pawn p, IntVec3 cell)
    {
        p.Position = cell;
        p.Notify_Teleported();
    }

    /// <summary>A room of the town that is closed on all sides, with a door to the open the pack can reach.</summary>
    private static bool FindRoom(Map map, out Building_Door door, out IntVec3 outside, out List<IntVec3> inside)
    {
        foreach (Building_Door d in map.listerThings.GetThingsOfType<Building_Door>().Where(d => d.Faction == map.ParentFaction && !d.Open).OrderBy(d => d.HitPoints).ToList())
            foreach (IntVec3 side in GenAdj.CardinalDirections)
            {
                IntVec3 a = d.Position + side, b = d.Position - side;
                if (!a.InBounds(map) || !b.InBounds(map) || !a.Standable(map) || !b.Standable(map)) continue;
                if (a.GetRoom(map) is not { TouchesMapEdge: false, IsDoorway: false } room || b.GetRoom(map) is not { TouchesMapEdge: true }) continue;
                List<IntVec3> cells = room.Cells.Where(c => c.Standable(map)).ToList();
                if (cells.Count < 8 || !map.reachability.CanReach(Rec.pack, b, PathEndMode.OnCell, TraverseMode.NoPassClosedDoors)) continue;
                (door, outside, inside) = (d, b, cells);
                return true;
            }
        (door, outside, inside) = (null, IntVec3.Invalid, null);
        return false;
    }

    /// <summary>The largest town: its lord reaches every corner, and the guard puts a hook back that went silent before the entry.</summary>
    private static IEnumerable<int> Largest()
    {
        HookGuard.Hook hook = HookGuard.HelpVerdict;
        int all = HookGuard.Repairs, own = hook.repairs;
        hook.TakeOff(new Harmony(LivingWorldStartup.HarmonyId));
        Map map = Enter(0.1f, largest: true);
        Expect(HookGuard.Repairs == all + 1 && !Defeated(map), "the guard did not put the missing hook back at the entry");
        (HookGuard.Repairs, hook.repairs) = (all, own);
        yield return 10;
        HelpMap r = Rec;
        float reach = Standing(map, p => Defends(p) && Lorded(p)).Min(p => p.mindState.duty?.radius ?? -1f), corner = r.rect.CenterCell.DistanceTo(r.rect.Min);
        Expect(Life.Tier == TopTier, $"the largest town is only a {Life.Tier.defName}");
        Expect(reach >= corner, Invariant($"a defender goes {reach:F0} cells from the middle, the corner is {corner:F0} away"));
        int start = Now, inside = 0;
        while (r.result == HelpResult.Open && Now - start < 5 * Hour)
        {
            yield return 30;
            inside = Mathf.Max(inside, Standing(map, Attacks).Count(p => r.rect.Contains(p.Position)));
        }
        int hurt = map.mapPawns.AllPawnsSpawned.Count(p => Defends(p) && Hurt(p));
        Log.Message(Invariant($"{T}{id}: {r.result} after {Now - start} ticks, reach {reach:F0} for a corner {corner:F0} away, at most {inside} attackers among the buildings, damage {r.damageByTown:F0} by the town, {hurt} defenders hurt, {Standing(map, Defends).Count} of {r.defenders.Count} stand"));
        Expect(r.damageByTown > 0f && (hurt > 0 || Standing(map, Defends).Count < r.defenders.Count), "both sides did not hurt each other");
        foreach (int w in GoHome(r.result == HelpResult.Open ? HelpResult.Left : r.result)) yield return w;
    }

    /// <summary>The colony's gravship lands on the help map and takes off again after a load, with two aboard and the third left behind: the town stands and the third walks home.</summary>
    private static IEnumerable<int> Gravship()
    {
        if (!ModsConfig.OdysseyActive)
        {
            Log.Message($"{T}{id}: no Odyssey, nothing to play");
            yield break;
        }
        Map map = Enter(0.1f);
        yield return 30;
        Kill(map, Attacks);
        yield return 2 * HelpMaps.CountInterval;
        CellRect hull = Hull(map);
        List<Pawn> ours = Colonists(map).ToList();
        Put(ours[0], hull.Min);
        Put(ours[1], hull.Max);
        int behind = ours[2].thingIDNumber;
        if (hull.Contains(ours[2].Position)) Put(ours[2], hull.ExpandedBy(3).EdgeCells.First(c => c.Standable(map)));
        Gravship ship = TakeOff(map);
        GravshipPlacementUtility.PlaceGravshipInMap(ship, hull.CenterCell, map, out _);
        Current.Game.Gravship = null;
        yield return 10; // the game looks for the engine once a tick
        Expect(GravshipUtility.PlayerHasGravEngine(map) && Colonists(map).Count() == 3, "the gravship did not land with its people");
        yield return Save;
        yield return 10;
        map = HelpedMap;
        ship = TakeOff(map);
        Expect(ship.Pawns.Count(Ours) == 2, $"{ship.Pawns.Count(Ours)} colonists are aboard, not 2");
        Gone(ship, map);
        yield return 2 * HelpMaps.CountInterval;
        Expect(Town is { Destroyed: false, Spawned: true, HasMap: true } && Rec != null, "the take-off took the town or its map along");
        Expect(Find.Maps.Contains(map) && Colonists(map).Select(p => p.thingIDNumber).SequenceEqual([behind]), "the colonist left behind is not on the map any more");
        foreach (int w in GoHome(HelpResult.Held)) yield return w;
    }

    /// <summary>The colony's gravship takes off with one of the town aboard: the goodwill the game takes for it makes an enemy of the town, and that is a betrayal, for all that was won before.</summary>
    private static IEnumerable<int> Kidnapped()
    {
        if (!ModsConfig.OdysseyActive)
        {
            Log.Message($"{T}{id}: no Odyssey, nothing to play");
            yield break;
        }
        Map map = Enter(0.1f);
        yield return 30;
        Kill(map, Attacks);
        yield return 2 * HelpMaps.CountInterval;
        CellRect hull = Hull(map);
        Put(Colonists(map).First(), hull.Min);
        Put(Standing(map, Defends).First(Lorded), hull.Max);
        SetGoodwill(Town.Faction, -70);
        Expect(Rec.result == HelpResult.Held, $"before the take-off it is {Rec.result}");
        Gravship ship = TakeOff(map);
        Expect(ship.Pawns.Count(Defends) == 1 && Town.Faction.HostileTo(Faction.OfPlayer), $"{ship.Pawns.Count(Defends)} of the town are aboard, goodwill {Town.Faction.PlayerGoodwill}: the case shows nothing");
        Expect(Rec.result == HelpResult.Betrayed, $"after the kidnapping it is {Rec.result}");
        Gone(ship, map);
        SetGoodwill(Town.Faction, -70); // nobody shoots at those who leave
        map.attackTargetsCache.Notify_FactionHostilityChanged(Town.Faction, Faction.OfPlayer);
        yield return 10;
        aims = 0;
        foreach (int w in GoHome(HelpResult.Betrayed)) yield return w;
    }

    /// <summary>A gravship of the colony stands on the map, with nobody aboard.</summary>
    private static CellRect Hull(Map map)
    {
        // The game lays no substructure over a floor, such as a road or an old ruin's. Trees and boulders are cleared: a wooded map has no bare spot of this size.
        CellRect hull = map.AllCells.Where(c => c.DistanceToEdge(map) > 12).Select(c => CellRect.CenteredOn(c, 4)).First(rect => !rect.Overlaps(Rec.rect) && rect.All(c => c.GetEdifice(map) == null && c.GetTerrain(map) is { IsWater: false, passability: not Traversability.Impassable } && map.terrainGrid.UnderTerrainAt(c) == null));
        foreach (Thing t in hull.SelectMany(c => c.GetThingList(map)).Where(t => t.def.category is ThingCategory.Plant or ThingCategory.Item).Distinct().ToArray()) t.Destroy();
        foreach (IntVec3 c in hull) map.terrainGrid.SetFoundation(c, TerrainDefOf.Substructure);
        foreach ((ThingDef def, int north) in new[] { (ThingDefOf.GravEngine, 0), (ThingDefOf.PilotConsole, 3) })
        {
            Thing part = ThingMaker.MakeThing(def);
            part.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(part, hull.CenterCell + new IntVec3(0, 0, north), map);
        }
        return hull;
    }

    private static Gravship TakeOff(Map map) => GravshipUtility.GenerateGravship(map.listerThings.GetThingsOfType<Building_GravEngine>().Single(e => e.Faction == Faction.OfPlayer));

    /// <summary>The end of the game's take-off, and the ship with all aboard is out of the test.</summary>
    private static void Gone(Gravship ship, Map map)
    {
        GravshipUtility.AbandonMap(map);
        Current.Game.Gravship = null;
        foreach (Thing t in ship.Pawns.Concat(ship.Things).ToArray())
            if (!t.Destroyed) t.Destroy();
    }

    /// <summary>
    /// A save with a damaged ID in the record: the town is as safe as before, and a help that was a victory counts for nothing. A damaged ID can also name something that is there, the
    /// colony's home or another town with an open map. A record without a map is something else: it goes at the load.
    /// </summary>
    private static IEnumerable<int> Damaged()
    {
        Enter(0.1f);
        yield return HelpMaps.CountInterval;
        foreach ((string what, Action damage) in new (string, Action)[]
        {
            ("record and threat", () => Rec.id = Rec.threatId = -1),
            ("town", () => Rec.townId = -1),
            ("map", () => Rec.mapId = 987654),
            ("town, which names the colony's home", () => Rec.townId = Home().Parent.ID),
            ("map, which names the colony's home", () => Rec.mapId = Home().uniqueID),
        })
        {
            Rec.result = HelpResult.Left;
            loaded = Counts();
            Rec.result = HelpResult.Held;
            damage();
            yield return Save;
            if (Rec is not { id: >= 0 } r || r.townId != townId) throw new InvalidOperationException($"no whole record after a load with a damaged ID of the {what}");
            Expect(HelpMaps.Protects(Town) && HelpMaps.Protects(Town.Map) && HelpMaps.Holds(Threat), $"after a load with a damaged ID of the {what} the town is not protected, or its fight goes on");
            SettlementDefeatUtility.CheckDefeated(Town);
            Expect(Town is { Destroyed: false, HasMap: true }, $"with a damaged ID of the {what} the town could be defeated");
            r.result = HelpResult.Open;
            yield return HelpMaps.CountInterval;
        }
        // Another town with a map of its own, for this one moment: at its next tick the game would close it.
        Settlement other = Comp.activeSettlements.First(s => s.Active && s.Settlement is { HasMap: false, Faction: { IsPlayer: false } } && s.Settlement != Town && TownMaps.Eligible(s.Settlement)).Settlement;
        Map foreign = GetOrGenerateMapUtility.GetOrGenerateMap(other.Tile, null);
        LongEventDrain.Drain(plan);
        foreach ((string what, Action damage) in new (string, Action)[] { ("town", () => Rec.townId = other.ID), ("map", () => Rec.mapId = foreign.uniqueID) })
        {
            HelpMap r = Rec;
            int map = r.mapId;
            damage();
            HelpMaps.ReconcileLoadedWorld(Comp);
            Expect(Rec == r && r.townId == townId && r.mapId == map && HelpMaps.Protects(Town) && !HelpMaps.Protects(other), $"a damaged ID of the {what} that names {other.Label} took the protection from {Town.Label}");
            r.result = HelpResult.Open;
        }
        Current.Game.DeinitAndRemoveMap(foreign, false);
        other.GetComponent<EnterCooldownComp>()?.Stop();
        foreach (int w in GoHome(HelpResult.Left)) yield return w;
        Comp.lw_helpMaps = [new HelpMap { id = Comp.NextId(), townId = townId, mapId = 987654, threatId = 1, ownerId = Town.Faction.loadID }];
        loaded = "no help map";
        yield return Save;
        Expect(Rec == null && !HelpMaps.Protects(Town), "a record without a map is still there after the load");

        static Map Home() => Find.Maps.First(m => m.IsPlayerHome);
    }

    /// <summary>The fight is over and one of the colony's people lies there with no legs: for five days no raid comes for them.</summary>
    private static IEnumerable<int> Clock()
    {
        Map map = Enter(0.5f);
        yield return 30;
        Kill(map, Attacks);
        yield return 2 * HelpMaps.CountInterval;
        Pawn lying = LayDown(map);
        Leave(map, stays: lame);
        Disband(); // an ambush would wait for a window that is never drawn here
        int start = Now;
        while (Now - start < 5 * GenDate.TicksPerDay)
        {
            yield return Hour;
            if (HelpedMap == null || !lying.Spawned || lying.Dead) throw new InvalidOperationException($"the map closed over the colonist who lies there, or they died, after {Now - start} ticks");
            Expect(HelpMaps.Protects(Town), "the town is not protected after the fight");
            Expect(!map.mapPawns.AllPawnsSpawned.Any(p => Defends(p) && p.needs?.food is { Starving: true }), "the town's defenders starve on the map");
            // A wild animal that hunts who lies there is the game's own danger: while it does, no caravan forms.
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == null && p.RaceProps.Animal).ToList()) p.Destroy();
        }
        Expect(Town.GetComponent<TimedDetectionRaids>()?.RaidsSentCount == 0, "a raid was sent");
        // Somebody comes and carries them home.
        Expect(HelpMaps.TryEnter(MakeCaravan(2), Town) == null, "nobody can come for the colonist who lies there");
        LongEventDrain.Drain(plan);
        yield return 10;
        GenHostility.AnyHostileActiveThreatTo(map, Faction.OfPlayer, out IAttackTarget threat);
        Expect(Town.GetComponent<FormCaravanComp>().CanReformNow(), $"those who came for the colonist cannot form a caravan: {threat?.Thing.LabelShort ?? "no threat"} {(threat?.Thing as Pawn)?.MentalStateDef?.defName}");
        foreach (int w in GoHome(HelpResult.Held, then: _ => Expect(!lying.Dead && lying.GetCaravan() is { Spawned: true } home && home.PawnsListForReading.Count == 3, "the colonist who lay there is not on the way home with the others"))) yield return w;
    }

    /// <summary>
    /// The colony's people are gone and two animals are still there, one with a pack and one that lies, and with Biotech a mech under control, for which the game would keep the map: it closes and they are safe. They join the caravan that has just left, or walk home,
    /// over a load, or wait at the town when nobody can walk.
    /// </summary>
    private static IEnumerable<int> Animals()
    {
        bool parties = LivingWorldMod.Stored.worldParties;
        PlanetTile colony = Find.Maps.Find(m => m.IsPlayerHome).Tile;
        Log.Message($"{T}{id}: no way home by land from {string.Join(", ", Comp.activeSettlements.Select(s => s.Settlement).Where(s => !Find.WorldReachability.CanReach(s.Tile, colony)).Take(8).Select(s => s.Label))}");
        foreach (string key in new[] { "LW_HelpAnimals_Joined", "LW_HelpAnimals_Walking", "LW_HelpAnimals_Waiting" })
        {
            StageTown(at: town => key != "LW_HelpAnimals_Walking" || Find.WorldReachability.CanReach(town.Tile, colony)); // some towns lie across the sea
            Map map = GoIn(0.1f);
            Quiet(map);
            yield return HelpMaps.CountInterval;
            var animals = new List<Pawn>();
            for (int i = 0; i < 2; i++)
            {
                Pawn p = TestPeople.New(PawnKindDefOf.Muffalo, Faction.OfPlayer);
                GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Colonists(map).First().Position, map, 4), map);
                animals.Add(p);
            }
            Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = 120;
            animals[0].inventory.innerContainer.TryAdd(silver);
            animals[1].health.AddHediff(HediffDefOf.Anesthetic);
            Expect(animals[1].Downed, "the second animal stands");
            Pawn boss = null;
            if (ModsConfig.BiotechActive)
            {
                // Whoever controls it has stayed at home.
                Map at = Find.Maps.Find(m => m.IsPlayerHome);
                boss = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
                GenSpawn.Spawn(boss, CellFinder.RandomClosewalkCellNear(at.Center, at, 10), at);
                boss.health.AddHediff(HediffDefOf.MechlinkImplant, boss.health.hediffSet.GetBrain());
                Pawn mech = TestPeople.New(DefDatabase<PawnKindDef>.GetNamed("Mech_Lifter"), Faction.OfPlayer);
                GenSpawn.Spawn(mech, CellFinder.RandomClosewalkCellNear(Colonists(map).First().Position, map, 4), map);
                boss.relations.AddDirectRelation(PawnRelationDefOf.Overseer, mech);
                animals.Add(mech);
                Expect(mech.IsColonyMechPlayerControlled && !mech.Downed && mech.GetOverseer() == boss, "the mech is not under control: the case shows nothing");
            }
            int[] ids = animals.Select(p => p.thingIDNumber).ToArray();
            bool Whole(IEnumerable<Pawn> there) => ids.All(i => there.Any(p => p.thingIDNumber == i && !p.Dead && !p.Destroyed))
                && there.Where(p => ids.Contains(p.thingIDNumber)).Sum(p => p.inventory.innerContainer.TotalStackCountOfDef(ThingDefOf.Silver)) == 120;
            int since = Listen();
            if (key == "LW_HelpAnimals_Walking") while (Now % HelpMaps.CountInterval != 20) yield return 1; // the map must be there still when GoHome begins
            Leave(map);
            if (key != "LW_HelpAnimals_Joined") Disband();
            if (key == "LW_HelpAnimals_Waiting")
            {
                try
                {
                    LivingWorldMod.Stored.worldParties = false;
                    HelpMaps.Tick(Comp, Now);
                    Town.CheckRemoveMapNow();
                }
                finally
                {
                    LivingWorldMod.Stored.worldParties = parties;
                }
            }
            foreach (int w in GoHome(HelpResult.Left, leave: false, save: key == "LW_HelpAnimals_Walking", then: _ =>
            {
                Expect(Told(since, key) && (boss == null || News(since).Exists(n => n.Contains("LW_HelpAnimals_CountMechs_One".Translate()))), $"{key} was not told, or not of the mech: {Show(since)}");
                WorldParty party = WorldParty.All.Find(p => !p.Destroyed && AnimalsHome.Is(p));
                Caravan caravan = Find.WorldObjects.Caravans.Find(c => c.PawnsListForReading.Any(p => ids.Contains(p.thingIDNumber)));
                if (key != "LW_HelpAnimals_Walking")
                {
                    Expect(party == null && caravan != null && Whole(caravan.PawnsListForReading) && caravan.PawnsListForReading.Any(Ours) == (key == "LW_HelpAnimals_Joined"), $"{key}: the animals are not all in the caravan {caravan?.Label}, or not in the right one");
                    foreach (Pawn p in caravan?.PawnsListForReading.Where(p => ids.Contains(p.thingIDNumber)).ToArray() ?? Array.Empty<Pawn>()) p.Destroy();
                    if (caravan is { Destroyed: false } && !caravan.PawnsListForReading.Any()) caravan.Destroy();
                    return;
                }
                Expect(caravan == null && party != null && Whole(party.Passengers), $"{key}: the animals are not all on their way home, party {party?.Label}");
                if (party == null) return;
                foreach (string text in new[] { party.Label, party.GetInspectString(), PlayerDiplomacy.EnvoyStatus(party, openMatters: true) }) Expect(!text.NullOrEmpty() && !text.Contains("LW_") && !text.Contains("{"), $"the animals' party says '{text}'");
                Expect(Speaks(PlayerDiplomacy.EnvoyStatus(party), "LW_HelpAnimals_Status_ETA".Translate().RawText), $"nobody knows when the animals are home: '{PlayerDiplomacy.EnvoyStatus(party)}'");
                Named(party, animals: true, mechs: boss != null);
                since = Listen();
                party.Tile = party.Origin.Tile;
                party.kind.Worker.ArrivedHome(party);
                party.Disband();
                Map home = Find.Maps.Find(m => m.IsPlayerHome);
                Expect(party.Destroyed && Whole(home.mapPawns.AllPawnsSpawned) && Told(since, "LW_HelpAnimals_Home"), $"the animals are not at home: {Show(since)}");
                Pawn[] back = home.mapPawns.AllPawnsSpawned.Where(p => ids.Contains(p.thingIDNumber)).ToArray();
                Stranded(back);
                if (boss != null) Stranded(back.Where(p => p.RaceProps.IsMechanoid).ToArray());
                foreach (Pawn p in back) p.Destroy();
            })) yield return w;
            foreach (Pawn p in Find.Maps.Where(m => m.IsPlayerHome).SelectMany(m => m.mapPawns.AllPawnsSpawned).Where(p => p.thingIDNumber == boss?.thingIDNumber).ToArray()) p.Destroy();
        }
    }

    /// <summary>Whatever names those who walk home says what they are.</summary>
    private static void Named(WorldParty party, bool animals, bool mechs)
    {
        foreach (string text in new[] { party.Label, party.GetInspectString(), PlayerDiplomacy.EnvoyStatus(party, openMatters: true) }) Named(text, animals, mechs);
    }

    private static void Named(string text, bool animals, bool mechs) =>
        Expect(text.IndexOf("animals", StringComparison.OrdinalIgnoreCase) >= 0 == animals && text.IndexOf("mechs", StringComparison.OrdinalIgnoreCase) >= 0 == mechs, $"with animals {animals} and mechs {mechs} it says '{text}'");

    /// <summary>They set out again, and their party goes before it is home: a letter says who waits there.</summary>
    private static void Stranded(Pawn[] who)
    {
        bool mechs = who.Any(p => p.RaceProps.IsMechanoid), animals = who.Any(p => !p.RaceProps.IsMechanoid);
        WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, (Settlement)Find.Maps.Find(m => m.IsPlayerHome).Parent, Town, null, p =>
        {
            p.Tile = Town.Tile;
            p.phase = PartyPhase.Returning;
            p.mission = (byte)EnvoyMission.PlayerAnimals;
        });
        foreach (Pawn p in who) Expect(party.Board(p), $"{p.LabelShort} did not set out again");
        Named(party, animals, mechs);
        HashSet<Letter> letters = Find.LetterStack.LettersListForReading.ToHashSet();
        party.Destroy();
        List<ChoiceLetter> told = Find.LetterStack.LettersListForReading.Where(l => !letters.Contains(l)).OfType<ChoiceLetter>().ToList();
        Caravan caravan = Find.WorldObjects.Caravans.Find(c => who.All(c.ContainsPawn));
        Expect(told.Count == 1 && caravan != null, $"{told.Count} letters about {who.Length} who are stranded, caravan {caravan?.Label}");
        foreach (ChoiceLetter letter in told)
        {
            Named(letter.Label.Resolve(), animals, mechs);
            Named(letter.Text.Resolve(), animals, mechs);
        }
        // Back to the colony, for the next.
        Map home = Find.Maps.Find(m => m.IsPlayerHome);
        foreach (Pawn p in who)
        {
            caravan?.RemovePawn(p);
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            if (!p.Spawned) GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(home.Center, home, 10), home);
        }
        if (caravan is { Destroyed: false }) caravan.Destroy();
    }

    /// <summary>Without a help map the world's tick makes nothing for the garbage collector: no closure in the method, and nothing measured.</summary>
    private static IEnumerable<int> Idle()
    {
        Tidy();
        while (Now % GenDate.TicksPerHour != 101) yield return 1; // nothing by the hour, the 250 or the 60 ticks is due
        List<string> closures = AccessTools.Method(typeof(LivingWorldComponent), nameof(LivingWorldComponent.WorldComponentTick)).GetMethodBody().LocalVariables.Select(v => v.LocalType.Name).Where(n => n.Contains("DisplayClass")).ToList();
        Expect(closures.Count == 0, "the tick makes a closure: " + string.Join(", ", closures));
        const int calls = 200;
        long bytes = 0;
        for (int round = 0; round < 3; round++) // the first warm up
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < calls; i++) Comp.WorldComponentTick();
            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Log.Message($"{T}{id}: {bytes} bytes in {calls} idle ticks");
        Expect(Comp.lw_helpMaps == null && bytes < calls * 24, $"{bytes} bytes in {calls} idle ticks"); // the smallest object takes 24
    }

    /// <summary>The mod does not let itself be removed while the map is open; afterwards it does, and that save must load without it.</summary>
    private static IEnumerable<int> Removal()
    {
        Map map = Enter(0.5f);
        yield return HelpMaps.CountInterval;
        LivingWorldMod.PrepareForRemoval();
        Expect(!Comp.preparedForRemoval && Rec != null && HelpedMap == map, "the mod was prepared for its removal with the colony on a help map");
        if (Comp.preparedForRemoval) yield break;
        // One lies there and the others are gone: still not, until somebody has fetched them.
        Pawn lying = LayDown(map);
        Kill(map, Attacks);
        Kill(map, Defends, leave: Standing(map, Defends).Count / 2);
        Leave(map, stays: lame);
        Disband();
        yield return 2 * HelpMaps.CountInterval;
        LivingWorldMod.PrepareForRemoval();
        Expect(!Comp.preparedForRemoval && HelpedMap == map && lying.Spawned, "the mod was prepared for its removal with a colonist who lies on a help map");
        if (Comp.preparedForRemoval) yield break;
        Expect(HelpMaps.TryEnter(MakeCaravan(2), Town) == null, "nobody can come for the colonist who lies there");
        while (Now % HelpMaps.CountInterval != 20) yield return 1;
        Leave(map);
        for (int i = 0; i < 30 && HelpedMap != null; i++) yield return 1;
        // The map is gone and its record is not used up yet: the preparation does it, once.
        HelpMap r = Rec;
        Expect(r is { closed: true, result: HelpResult.Held } && HelpedMap == null, "the map did not close before the next count: the case shows nothing");
        float garrison = Life.garrison, due = garrison - r.garrison * (1f - r.defendersLeft);
        Disband();
        foreach (int w in Prepare(VisitedSave)) yield return w;
        Expect(due < garrison - 1f && Mathf.Abs(Life.garrison - due) < 0.5f && Threat == null, Invariant($"prepared right after the map closed, the garrison went from {garrison:F1} to {Life.garrison:F1}, not {due:F1}"));
    }

    /// <summary>
    /// Both sides fall at the last town its faction has. There the game would strike the faction out and give the colony the thanks of its enemies; after the help the town, its faction and all
    /// goodwill are as before, and the save prepared then says the same without the mod.
    /// </summary>
    private static IEnumerable<int> LastTown()
    {
        StageTown();
        Faction faction = Town.Faction, heir = Find.FactionManager.AllFactionsListForReading.First(f => f != faction && f is { IsPlayer: false, Hidden: false, temporary: false, defeated: false } && f.def.humanlikeFaction);
        foreach (Settlement other in Find.WorldObjects.Settlements.Where(s => s.Faction == faction && s != Town).ToArray()) other.SetFaction(heir);
        Map map = GoIn(0.5f);
        yield return 30;
        Dictionary<Faction, int> enemies = Find.FactionManager.AllFactionsListForReading.Where(f => f != faction && !f.IsPlayer && f.HostileTo(faction)).ToDictionary(f => f, f => f.PlayerGoodwill);
        Expect(enemies.Count > 0, "the faction has no enemy: the case shows nothing");
        Kill(map, p => Attacks(p) || Defends(p));
        yield return 2 * HelpMaps.CountInterval;
        foreach (int w in GoHome(HelpResult.Fallen)) yield return w;
        Expect(Town.Faction == faction && !faction.defeated && faction.leader is { Dead: false }, $"after the fall of its last town's defenders the faction is defeated ({faction.defeated}) or has no leader");
        Expect(enemies.All(e => e.Key.PlayerGoodwill == e.Value), "its enemies thanked the colony: " + string.Join(", ", enemies.Select(e => $"{e.Key.Name} {e.Value} -> {e.Key.PlayerGoodwill}")));
        foreach (int w in Prepare(LastTownSave)) yield return w;
    }

    /// <summary>The save, and beside it for <c>tools/removal-probe</c> what must be the same without the mod: the helped town's owner and the goodwill of every faction.</summary>
    private static IEnumerable<int> Prepare(string save)
    {
        LongEventDrain.Drain(plan);
        LivingWorldMod.PrepareForRemoval();
        Expect(Comp.preparedForRemoval && Comp.lw_helpMaps == null, "the mod could not be prepared for its removal");
        GameDataSaveLoader.SaveGame(save);
        if (Town is { } town)
            File.WriteAllLines(Path.Combine(GenFilePaths.SavedGamesFolderPath, save + ".info"), new[] { $"helpTown={town.ID}", $"helpFaction={town.Faction.loadID}" }
                .Concat(Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer).Select(f => $"helpGoodwill{f.loadID}={f.RelationWith(Faction.OfPlayer).baseGoodwill}")));
        Log.Message($"{T}{id}: prepared save '{save}'");
        yield break;
    }
}
