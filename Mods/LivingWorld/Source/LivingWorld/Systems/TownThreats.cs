using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public enum TownThreatKind : byte { Manhunters, Insects, Mechanoids }

    public enum TownThreatPhase : byte { Warning, Fight }

    /// <summary>What one kind of threat does to a town (<see cref="TownThreats"/>): the hours of warning and of fight, and what a lost fight costs: shares of people, garrison and food, points of prosperity, and the scar.</summary>
    public class TownThreatTuning
    {
        public float warnHours = 24f, fightHours = 24f, people, garrison, food, prosperity, scar;
    }

    /// <summary>One threat to one town, from its first sign to the end of the fight. The fight is judged when it starts; from then on only losses are written (see <see cref="TownThreats.Step"/>).</summary>
    public class TownThreat : IExposable
    {
        public int schemaVersion = 1, id = -1, townId = -1;
        public TownThreatKind kind;
        /// <summary>The animal of a manhunter pack by def name (null for the other kinds): text, so that a removed mod gives no error on load.</summary>
        public string animal;
        public TownThreatPhase phase;
        public int startTick, fightTick, endTick, begunTick = -1;
        /// <summary>The colony was told of the first sign: it is told the end too, whoever holds the town by then (<see cref="ThreatNews.Notify_Ended"/>).</summary>
        public bool told;
        /// <summary>The colony was on the town's map to help against it (<see cref="HelpMaps"/>): once for each threat.</summary>
        public bool visited;
        /// <summary>Both sides and their rolls when the fight started, and the garrison of that moment.</summary>
        public float attack, defence, attackRoll, defenceRoll, garrison;
        /// <summary>What the whole fight costs the town, and what it took so far.</summary>
        public float losePeople, loseGarrison, loseFood, tookPeople, tookGarrison, tookFood;
        /// <summary>
        /// The fight was judged a second time, after the colony's visit (<see cref="TownThreats.CarryBack"/>): how much of a whole fight was still ahead then, and what was lost up to then:
        /// people and food in numbers, soldiers, food and defence as shares of what the town had when the fight began.
        /// </summary>
        public float open = 1f, wentPeople, wentFood, wentGarrison, wentFoodShare, wentDefence;

        /// <summary>What the town lost since the fight began.</summary>
        public float LostPeople => wentPeople + tookPeople;

        public float LostFood => wentFood + tookFood;

        /// <summary>When the fight really began: a visit of the colony moves <see cref="fightTick"/> to keep the share of it that is over. Saves of the first test build of 0.21 do not have it.</summary>
        public int Begun => begunTick >= 0 ? begunTick : fightTick;

        public float LostGarrisonShare => 1f - (1f - wentGarrison) * (1f - (garrison > 0f ? Mathf.Clamp01(tookGarrison / garrison) : 0f));

        public float LostFoodShare => 1f - (1f - wentFoodShare) * (1f - (loseFood > 0f ? tookFood / loseFood * TownThreats.TuningOf(kind).food * open : 0f));

        public bool Won => attack <= defence;

        /// <summary>How much of the fight is over at this tick (0..1).</summary>
        public float Progress(int now) => phase == TownThreatPhase.Warning ? 0f : endTick <= fightTick ? 1f : Mathf.Clamp01((now - fightTick) / (float)(endTick - fightTick));

        /// <summary>The strength of the defence the town loses in the whole fight.</summary>
        public float DefenceLost => defence * loseGarrison / (garrison + 10f);

        /// <summary>The attackers and the defence that stand at this tick, each on a straight line from the start of the fight to its end.</summary>
        public float AttackAt(int now) => attack - Progress(now) * (Won ? attack : 0.5f * DefenceLost);

        public float DefenceAt(int now) => defence - Progress(now) * DefenceLost;

        public void ExposeData()
        {
            Scribe_Values.Look(ref schemaVersion, "schema", 1);
            Scribe_Values.Look(ref id, "id", -1);
            Scribe_Values.Look(ref townId, "town", -1);
            Scribe_Values.Look(ref kind, "kind");
            Scribe_Values.Look(ref animal, "animal");
            Scribe_Values.Look(ref phase, "phase");
            Scribe_Values.Look(ref startTick, "start");
            Scribe_Values.Look(ref fightTick, "fight");
            Scribe_Values.Look(ref begunTick, "begun", -1);
            Scribe_Values.Look(ref endTick, "end");
            Scribe_Values.Look(ref told, "told");
            Scribe_Values.Look(ref visited, "visited");
            Scribe_Values.Look(ref attack, "attack");
            Scribe_Values.Look(ref defence, "defence");
            Scribe_Values.Look(ref attackRoll, "attackRoll");
            Scribe_Values.Look(ref defenceRoll, "defenceRoll");
            Scribe_Values.Look(ref garrison, "garrison");
            Scribe_Values.Look(ref losePeople, "losePeople");
            Scribe_Values.Look(ref loseGarrison, "loseGarrison");
            Scribe_Values.Look(ref loseFood, "loseFood");
            Scribe_Values.Look(ref tookPeople, "tookPeople");
            Scribe_Values.Look(ref tookGarrison, "tookGarrison");
            Scribe_Values.Look(ref tookFood, "tookFood");
            Scribe_Values.Look(ref open, "open", 1f);
            Scribe_Values.Look(ref wentPeople, "wentPeople");
            Scribe_Values.Look(ref wentFood, "wentFood");
            Scribe_Values.Look(ref wentGarrison, "wentGarrison");
            Scribe_Values.Look(ref wentFoodShare, "wentFoodShare");
            Scribe_Values.Look(ref wentDefence, "wentDefence");
        }
    }

    /// <summary>What a day's rolls see of the world. The rate bench of the plan threats-world gives them towns of its own (<see cref="TownThreats.RollDay"/>).</summary>
    internal abstract class ThreatField
    {
        internal abstract int Towns { get; }
        internal abstract int Open { get; }
        /// <summary>The open threats outside the neighbourhood of the colony.</summary>
        internal abstract int OpenFar { get; }
        internal abstract int Id(int town);
        internal abstract bool Near(int town);
        /// <summary>Why no threat may start at this town now (null: one may).</summary>
        internal abstract string Blocked(int town);
        /// <summary>The weight of this kind at this town a day, 0 when it cannot come.</summary>
        internal abstract float Weight(int town, TownThreatKind kind);
        /// <summary>The threat was rolled: false when the game has nothing to send.</summary>
        internal abstract bool Start(int town, TownThreatKind kind, bool near);
        /// <summary>Tests: a roll that hit came to nothing, and why.</summary>
        internal virtual void Refused(bool near, string why) { }
    }

    /// <summary>
    /// Towns are attacked by what attacks a colony: manhunting animals, insects and mechanoids. A threat has some hours of warning and some of fight, and a lost
    /// fight costs the town people, garrison and goods, never the town itself. Live game time only: nothing here runs, or draws, in history. Every roll is seeded, so the
    /// game's own random numbers do not move (specs/town-threats.md).
    /// </summary>
    public static class TownThreats
    {
        private const int NearSeed = 0x4c570bb1, PickSeed = 0x4c570bb2, OrderSeed = 0x4c570bb3, FarSeed = 0x4c570bb4, MakerSeed = 0x4c570bb5, AttackSeed = 0x4c570bb6, DefenceSeed = 0x4c570bb7;
        /// <summary>The coldest an infestation of the game comes (InfestationCellFinder).</summary>
        private const float InsectMinTemperature = -17f;
        /// <summary>In the order of the running sums. Insects last: their temperature is only looked up when the roll gets that far.</summary>
        private static readonly TownThreatKind[] Kinds = { TownThreatKind.Manhunters, TownThreatKind.Mechanoids, TownThreatKind.Insects };

        /// <summary>Test counters, never reset.</summary>
        public static int StatStarted, StatStartedNear, StatWon, StatLost, StatDropped, StatSettled;
        /// <summary>Tests: called in place of the game's makers, inside their random scope (null: the game's).</summary>
        internal static Func<TownThreatKind, bool> TestMaker;
        /// <summary>Tests: a roll that hit came to nothing (near, why), and a threat ended (the threat, the town, why).</summary>
        internal static Action<bool, string> TestRefused;
        internal static Action<TownThreat, CompSettlementLife, string> TestEnded;
        /// <summary>Tests: a town lost people to a threat just now (the town, how many, the tick).</summary>
        internal static Action<CompSettlementLife, float, int> TestPeopleLost;

        private static readonly List<(int town, TownThreatKind kind, float weight)> pairs = new List<(int, TownThreatKind, float)>();

        public static bool Enabled => LivingWorldMod.Settings.townThreats && Tuning.T != null;

        // ---- The rolls -------------------------------------------------------------------------------------------

        /// <summary>The last step of a live day. The fights themselves go by the hour (<see cref="HourlyStep"/>).</summary>
        internal static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (SimClock.InHistory || !Enabled || comp == null || !comp.CanAllocate) return;
            DailyStep(comp, pace, Find.TickManager.TicksGame);
        }

        internal static void DailyStep(LivingWorldComponent comp, float pace, int now)
        {
            if (comp.threatClockStartTick < 0) comp.threatClockStartTick = now;
            if (now - comp.threatClockStartTick < Tuning.T.threatFreeDays * GenDate.TicksPerDay) return;
            System.Diagnostics.Stopwatch watch = Testing.AutoTest.Active ? System.Diagnostics.Stopwatch.StartNew() : null;
            RollDay(new WorldField(comp, now), now / GenDate.TicksPerDay, Camps.Salted(0), pace, LivingWorldMod.Settings.TownThreatFrequency);
            if (watch != null && watch.Elapsed.TotalMilliseconds > 1.0) LWLog.Message($"[threats] daily step {watch.Elapsed.TotalMilliseconds:F2} ms");
        }

        /// <summary>
        /// One day: first one roll for the whole neighbourhood of the colony, then one for every other town, from a place in the list that changes by the day. A hit is
        /// thrown away when the caps or the town do not allow it. <paramref name="often"/> is the player's choice (1: the numbers of the tuning).
        /// </summary>
        internal static void RollDay(ThreatField field, int day, int world, float pace, float often)
        {
            LivingWorldTuningDef t = Tuning.T;
            float rate = pace * often;
            int most = MaxOpen(often);
            int seed = MurmurHash.GetInt((uint)world, (uint)day);
            if (Rand.ValueSeeded(Gen.HashCombineInt(seed, NearSeed)) < t.threatNearChance * rate)
            {
                if (field.Open >= most) field.Refused(true, "cap");
                else RollNear(field, Rand.ValueSeeded(Gen.HashCombineInt(seed, PickSeed)));
            }
            int towns = field.Towns;
            if (towns == 0) return;
            float highest = HighestWeight * rate;
            int first = Mathf.Min(towns - 1, Mathf.FloorToInt(Rand.ValueSeeded(Gen.HashCombineInt(seed, OrderSeed)) * towns));
            int far = Gen.HashCombineInt(seed, FarSeed);
            for (int k = 0; k < towns; k++)
            {
                int i = (first + k) % towns;
                float roll = Rand.ValueSeeded(Gen.HashCombineInt(far, field.Id(i)));
                if (roll >= highest || field.Near(i)) continue; // the first alone ends it for nearly every town
                float sum = 0f;
                foreach (TownThreatKind kind in Kinds)
                {
                    sum += field.Weight(i, kind) * rate;
                    if (roll >= sum) continue;
                    if (field.Open >= most || field.OpenFar >= t.threatMaxOpenFar) field.Refused(false, "cap");
                    else if (field.Blocked(i) is string why) field.Refused(false, why);
                    else if (!field.Start(i, kind, false)) field.Refused(false, "maker");
                    break;
                }
            }
        }

        /// <summary>The neighbourhood's roll hit: <paramref name="pick"/> (0..1) chooses a town and a kind by weight among what can happen today, so what cannot leaves its share to the rest.</summary>
        private static void RollNear(ThreatField field, float pick)
        {
            pairs.Clear();
            float total = 0f;
            string blocked = null;
            for (int i = 0; i < field.Towns; i++)
            {
                if (!field.Near(i)) continue;
                if (field.Blocked(i) is string why)
                {
                    blocked = why;
                    continue;
                }
                foreach (TownThreatKind kind in Kinds)
                {
                    float w = field.Weight(i, kind);
                    if (!(w > 0f)) continue;
                    pairs.Add((i, kind, w));
                    total += w;
                }
            }
            if (pairs.Count == 0)
            {
                field.Refused(true, blocked ?? "nothing near");
                return;
            }
            float left = pick * total;
            int at = 0;
            while (at < pairs.Count - 1 && left >= pairs[at].weight) left -= pairs[at++].weight;
            (int town, TownThreatKind kind, float weight) hit = pairs[at];
            if (!field.Start(hit.town, hit.kind, true)) field.Refused(true, "maker");
        }

        /// <summary>The weight of a kind at a town with such land and such riches, a day; also the chance of a town far from the colony at pace 1.</summary>
        internal static float Weight(TownThreatKind kind, float animalDensity, Hilliness hills, float prosperity, int order)
        {
            LivingWorldTuningDef t = Tuning.T;
            return kind switch
            {
                TownThreatKind.Manhunters => t.threatManhunterChance * Mathf.Clamp(animalDensity, 0.3f, 1.5f),
                TownThreatKind.Insects => t.threatInsectChance * hills switch
                {
                    Hilliness.SmallHills => 0.3f,
                    Hilliness.LargeHills => 1f,
                    Hilliness.Mountainous => 1.3f,
                    _ => 0f,
                },
                _ => t.threatMechanoidChance * (0.5f + Mathf.Clamp01(prosperity) + order),
            };
        }

        /// <summary>No town has more than this: a roll above it needs no look at the town.</summary>
        internal static float HighestWeight
        {
            get
            {
                int order = 0;
                foreach (SettlementTierDef d in DefDatabase<SettlementTierDef>.AllDefsListForReading) order = Mathf.Max(order, d.order);
                return Weight(TownThreatKind.Manhunters, float.MaxValue, Hilliness.Flat, 0f, 0) + Weight(TownThreatKind.Insects, 0f, Hilliness.Mountainous, 0f, 0)
                    + Weight(TownThreatKind.Mechanoids, 0f, Hilliness.Flat, 1f, order);
            }
        }

        /// <summary>The days from one threat to the next at the same town. Above 1x they shrink with the frequency: a few towns at rest would otherwise use up what the rolls add.</summary>
        internal static int RestDays(float often) => Mathf.RoundToInt(Tuning.T.threatRestDays / Mathf.Max(1f, often));

        /// <summary>The most threats open at once: above 2x one more, for the neighbourhood. What far towns may hold stays, it bounds what the factions lose.</summary>
        internal static int MaxOpen(float often) => Tuning.T.threatMaxOpen + Mathf.CeilToInt(Mathf.Max(1f, often) / 2f) - 1;

        internal static bool Rested(int last, int now, float often) => last < 0 || now - last >= RestDays(often) * GenDate.TicksPerDay;

        /// <summary>
        /// The threats a year among so many towns near the colony, at pace 1: the days on which the roll hits, less those on which every town is still at rest (the loss
        /// formula of Erlang). The settings window shows it and the bench of the plan threats-world holds the rolls to it.
        /// </summary>
        internal static float NearAYear(int towns, float often)
        {
            float chance = Mathf.Min(1f, Tuning.T.threatNearChance * often), load = chance * (RestDays(often) - 1), allRest = 1f;
            for (int n = 1; n <= towns; n++) allRest = load * allRest / (n + load * allRest);
            return GenDate.DaysPerYear * chance * (1f - allRest);
        }

        /// <summary>Within reach of a colony on the ground: its neighbourhood has a roll of its own.</summary>
        internal static bool NearColony(PlanetTile tile)
        {
            foreach (Map m in Find.Maps)
                if (Neighbourhood.OnSurface(m) && m.Tile.Layer == tile.Layer && Find.WorldGrid.ApproxDistanceInTiles(m.Tile, tile) <= Tuning.T.threatNearRange) return true;
            return false;
        }

        /// <summary>The world as it is on this day. The costly answers are looked up only after a hit, and once.</summary>
        private sealed class WorldField : ThreatField
        {
            private readonly LivingWorldComponent comp;
            private readonly int now;
            private readonly bool?[] gates = new bool?[3];
            private HashSet<int> marched;

            internal WorldField(LivingWorldComponent comp, int now)
            {
                this.comp = comp;
                this.now = now;
            }

            internal override int Towns => comp.activeSettlements.Count;
            internal override int Open => comp.lw_townThreats?.Count ?? 0;

            internal override int OpenFar
            {
                get
                {
                    int n = 0;
                    if (comp.lw_townThreats != null)
                        foreach (TownThreat r in comp.lw_townThreats)
                            if (Town(r.townId) is { } life && !NearColony(life.Settlement.Tile)) n++;
                    return n;
                }
            }

            internal override int Id(int town) => comp.activeSettlements[town].parent.ID;
            internal override bool Near(int town) => NearColony(comp.activeSettlements[town].parent.Tile);
            internal override string Blocked(int town) => BlockedWhy(comp, comp.activeSettlements[town], now, marched ??= MarchedOn());

            internal override float Weight(int town, TownThreatKind kind)
            {
                CompSettlementLife life = comp.activeSettlements[town];
                if (!life.Active || !(gates[(int)kind] ??= GateOpen(kind))) return 0f;
                PlanetTile at = life.Settlement.Tile;
                Tile tile = at.Tile;
                float w = TownThreats.Weight(kind, tile.PrimaryBiome?.animalDensity ?? 0f, tile.hilliness, life.prosperity, life.Tier.order);
                return kind == TownThreatKind.Insects && w > 0f && Find.World.tileTemperatures.GetOutdoorTemp(at) < InsectMinTemperature ? 0f : w;
            }

            internal override bool Start(int town, TownThreatKind kind, bool near) => TownThreats.Start(comp, comp.activeSettlements[town], kind, now, near) != null;
            internal override void Refused(bool near, string why) => TestRefused?.Invoke(near, why);
        }

        /// <summary>The towns a war band is camped at or on its way to.</summary>
        internal static HashSet<int> MarchedOn()
        {
            var set = new HashSet<int>();
            foreach (WorldParty p in WorldParty.All)
                if (!p.Destroyed && p.kind == LWPartyDefOf.LW_WarBand && p.phase == PartyPhase.Outbound && p.Destination is Settlement town) set.Add(town.ID);
            return set;
        }

        /// <summary>Why no threat may start at this town now, or null. A town the colony holds can be hit like any other.</summary>
        internal static string BlockedWhy(LivingWorldComponent comp, CompSettlementLife life, int now, HashSet<int> marched)
        {
            if (!life.Active) return "gone"; // the list is of this morning
            Settlement town = life.Settlement;
            if (!Rested(life.lastThreatTicks, now, LivingWorldMod.Settings.TownThreatFrequency) || Of(comp, town.ID) != null) return "rest";
            if (town.HasMap) return "map";
            if (SettlementOps.QuestRelated(town)) return "quest";
            if (Sickness.Sick(life) || Sickness.Shut(life)) return "sick";
            if (Rising.Backed(life)) return "uprising";
            return marched.Contains(town.ID) ? "war" : null;
        }

        // ---- The gates -------------------------------------------------------------------------------------------

        /// <summary>
        /// The game lets such a thing happen to the colony: this storyteller difficulty and scenario, this day, and the faction it needs. The incident's own CanFireNow
        /// is not asked, it wants a map.
        /// </summary>
        internal static bool GateOpen(TownThreatKind kind)
        {
            IncidentDef def = kind switch
            {
                TownThreatKind.Manhunters => IncidentDefOf.ManhunterPack,
                TownThreatKind.Insects => IncidentDefOf.Infestation,
                _ => IncidentDefOf.RaidEnemy,
            };
            Difficulty difficulty = Find.Storyteller?.difficulty;
            if (def?.Worker == null || difficulty == null || !(def.Worker.BaseChanceThisGame > 0f)) return false;
            if (!difficulty.allowBigThreats || !difficulty.AllowedBy(def.disabledWhen) || GenDate.DaysPassedSinceSettle < def.earliestDay) return false;
            if (Find.Scenario != null)
                foreach (ScenPart part in Find.Scenario.AllParts)
                    if (part is ScenPart_DisableIncident off && off.Incident == def) return false;
            return FactionReady(kind) && (kind != TownThreatKind.Mechanoids || GenDate.DaysPassedSinceSettle >= Faction.OfMechanoids.def.earliestRaidDays);
        }

        /// <summary>The faction this kind comes from is in the world and awake (animals need none).</summary>
        private static bool FactionReady(TownThreatKind kind)
        {
            if (kind == TownThreatKind.Manhunters) return true;
            Faction f = kind == TownThreatKind.Insects ? Faction.OfInsects : Faction.OfMechanoids;
            return f != null && !f.deactivated;
        }

        /// <summary>
        /// The game has something of this kind to send here. Its makers draw in a scope of their own, and one that throws (another mod's animal) means no threat that day.
        /// No pawn is made.
        /// </summary>
        private static bool Ask(CompSettlementLife life, TownThreatKind kind, int now, out string animal)
        {
            animal = null;
            PlanetTile tile = life.Settlement.Tile;
            float points = Mathf.Max(AggressiveAnimalIncidentUtility.MinPoints, 0.85f * (TownMaps.GarrisonGoal(life) + 10f) * life.Tier.fortification);
            Rand.PushState(Gen.HashCombineInt(Gen.HashCombineInt(now, Camps.Salted(MakerSeed)), life.parent.ID));
            try
            {
                if (TestMaker != null && !TestMaker(kind)) return false;
                switch (kind)
                {
                    case TownThreatKind.Manhunters:
                        if (!AggressiveAnimalIncidentUtility.TryFindAggressiveAnimalKind(points, tile, out PawnKindDef found) || found == null) return false;
                        animal = found.defName;
                        return true;
                    case TownThreatKind.Insects:
                        return Hive.spawnablePawnKinds.Count > 0;
                    default:
                        Faction f = Faction.OfMechanoids;
                        if (f.def.pawnGroupMakers.NullOrEmpty()) return false;
                        var parms = new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Combat, tile = tile, faction = f };
                        parms.points = Mathf.Max(points, f.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat, parms));
                        return PawnGroupMakerUtility.TryGetRandomPawnGroupMaker(parms, out _);
                }
            }
            catch (Exception e)
            {
                Log.WarningOnce("[LivingWorld] no town threat today, the game could not choose one: " + e, 0x4c570bb8);
                return false;
            }
            finally
            {
                Rand.PopState();
            }
        }

        // ---- A threat, from sign to end --------------------------------------------------------------------------

        /// <summary>The first sign of a threat at this town, or null when the game has nothing to send there.</summary>
        internal static TownThreat Start(LivingWorldComponent comp, CompSettlementLife life, TownThreatKind kind, int now, bool near)
        {
            if (!Ask(life, kind, now, out string animal)) return null;
            TownThreatTuning t = TuningOf(kind);
            int fight = now + Mathf.RoundToInt(t.warnHours * GenDate.TicksPerHour);
            var r = new TownThreat
            {
                id = comp.NextId(), townId = life.parent.ID, kind = kind, animal = animal,
                startTick = now, fightTick = fight, endTick = fight + Mathf.RoundToInt(t.fightHours * GenDate.TicksPerHour),
            };
            (comp.lw_townThreats ??= new List<TownThreat>()).Add(r);
            life.lastThreatTicks = now;
            StatStarted++;
            if (near) StatStartedNear++;
            if (Testing.AutoTest.Active) LWLog.Message($"[threats] {kind} {animal} near {life.Settlement.Label}{(near ? " (near the colony)" : "")}");
            ThreatNews.Notify_Started(r, life);
            Abroad.Notify_Threat(r, life);
            return r;
        }

        internal static TownThreatTuning TuningOf(TownThreatKind kind) => kind switch
        {
            TownThreatKind.Manhunters => Tuning.T.threatManhunters,
            TownThreatKind.Insects => Tuning.T.threatInsects,
            _ => Tuning.T.threatMechanoids,
        };

        internal static CompSettlementLife Town(int id) => (LivingWorldComponent.WorldObjectById(id) as Settlement)?.GetComponent<CompSettlementLife>();

        internal static TownThreat Of(LivingWorldComponent comp, int townId)
        {
            if (comp?.lw_townThreats != null)
                foreach (TownThreat r in comp.lw_townThreats)
                    if (r.townId == townId) return r;
            return null;
        }

        /// <summary>Every hour of the live game, while a threat is open.</summary>
        internal static void HourlyStep(LivingWorldComponent comp)
        {
            if (SimClock.InHistory || comp?.lw_townThreats == null) return;
            HourlyStep(comp, Find.TickManager.TicksGame);
        }

        internal static void HourlyStep(LivingWorldComponent comp, int now)
        {
            DropIfOff(comp);
            if (comp.lw_townThreats is not { } list) return;
            for (int i = list.Count - 1; i >= 0; i--)
                if (Step(list[i], now) is string end) Drop(list, i, end);
            if (list.Count == 0) comp.lw_townThreats = null;
        }

        /// <summary>
        /// With the setting off, open threats end without a result; what a town lost so far stays lost. Also asked when the settings are written and after a load: the
        /// war bands are free at once, so no fight may be left that turning it on again would revive. The one the colony fights on a town's own map ends when the record of that map goes.
        /// </summary>
        internal static void DropIfOff(LivingWorldComponent comp)
        {
            if (Enabled || comp?.lw_townThreats is not { } list) return;
            for (int i = list.Count - 1; i >= 0; i--)
                if (!HelpMaps.Holds(list[i])) Drop(list, i, "off");
            if (list.Count == 0) comp.lw_townThreats = null;
        }

        /// <param name="visit">The colony's visit that ended it, if one did.</param>
        private static void Drop(List<TownThreat> list, int i, string why, HelpMap visit = null)
        {
            TownThreat r = list[i];
            list.RemoveAt(i);
            if (why == "won") StatWon++;
            else if (why == "lost") StatLost++;
            else if (why == "attacked") StatSettled++;
            else StatDropped++;
            TestEnded?.Invoke(r, Town(r.townId), why);
            if (Testing.AutoTest.Active) LWLog.Message($"[threats] {r.kind} at {Town(r.townId)?.Settlement.Label ?? r.townId.ToString()}: {why} (attack {r.attack:F0}, defence {r.defence:F0})");
            if (why is "won" or "lost") Abroad.Notify_ThreatEnded(r, why == "won", ThreatNews.Attackers(r));
            ThreatNews.Notify_Ended(r, Town(r.townId), why, visit);
        }

        /// <summary>
        /// One threat up to this tick: what ended it, or null while it goes on. The threat belongs to the town, whoever owns it and whatever else happens there.
        /// Losses due by now, less what was taken already, come off what the town has at this moment, so regrowth and troops that leave or return stay as they are.
        /// </summary>
        private static string Step(TownThreat r, int now)
        {
            CompSettlementLife life = Town(r.townId);
            if (life == null || !life.Active) return "gone";
            if (HelpMaps.Holds(r)) return null; // it is fought on the town's map
            if (!AttackersExist(r)) return "no attackers";
            if (life.Settlement.HasMap) return "map"; // made in some way that does not pass Notify_Attacked
            if (r.phase == TownThreatPhase.Warning)
            {
                if (now < r.fightTick) return null;
                BeginFight(r, life, now);
            }
            TakeLosses(r, life, now);
            if (now < r.endTick) return null;
            if (r.Won) return "won";
            Defeat(life, TuningOf(r.kind));
            return "lost";
        }

        private static void Defeat(CompSettlementLife life, TownThreatTuning t)
        {
            life.prosperity = Mathf.Max(0f, life.prosperity - t.prosperity);
            life.Notify_Sacked(t.scar);
        }

        /// <summary>The faction of the insects or mechanoids, or the animal of the pack, is in the game (a mod can be removed between two sessions).</summary>
        internal static bool AttackersExist(TownThreat r) =>
            FactionReady(r.kind) && (r.kind != TownThreatKind.Manhunters || DefDatabase<PawnKindDef>.GetNamedSilentFail(r.animal ?? "") != null);

        /// <summary>The threat reaches the town: both rolls are drawn, once, and the fight is judged. A town far below its full garrison is in danger, the threat does not shrink with it.</summary>
        internal static void BeginFight(TownThreat r, CompSettlementLife life, int now)
        {
            r.phase = TownThreatPhase.Fight;
            r.fightTick = r.begunTick = now;
            r.endTick = now + Mathf.RoundToInt(TuningOf(r.kind).fightHours * GenDate.TicksPerHour);
            r.garrison = Mathf.Max(0f, life.garrison);
            (r.attackRoll, r.defenceRoll) = Rolls(Camps.Salted(r.id));
            (r.attack, r.defence) = Sides(life, r.garrison, r.attackRoll, r.defenceRoll);
            Judge(r, life);
        }

        /// <summary>What the fight still costs the town, both sides being what they are: the usual shares, for the part of a whole fight that is open. With what the colony's visit saw, never more people than one lost fight takes.</summary>
        private static void Judge(TownThreat r, CompSettlementLife life)
        {
            TownThreatTuning t = TuningOf(r.kind);
            float people = Mathf.Max(0f, life.population), left = r.Won ? r.attack / r.defence : 1f;
            r.losePeople = Mathf.Min(people * (r.Won ? Tuning.T.threatWonPeople * left : t.people) * r.open, Mathf.Max(0f, people - Tuning.T.minPopulation));
            if (r.wentPeople > 0f) r.losePeople = Mathf.Min(r.losePeople, Mathf.Max(0f, (people + r.wentPeople) * t.people - r.wentPeople));
            r.loseGarrison = r.garrison * (r.Won ? Tuning.T.threatWonGarrison * left : t.garrison) * r.open;
            r.loseFood = r.Won ? 0f : Mathf.Max(0f, life.Stock(LWDefOf.LW_Food)) * t.food * r.open;
        }

        /// <summary>
        /// The colony's visit is over and its map is gone: what the map left behind goes into the abstract fight, once. The town pays for its fallen (a share of the garrison at entry, off what
        /// it has now, and the people such a loss stands for), and what is left of both sides goes on for the time that was open at entry. Without attackers the fight is over at once; when the
        /// defenders fell before them, it is lost there and then. If nobody fell and nothing broke, everything stays as it was judged.
        /// </summary>
        internal static void CarryBack(LivingWorldComponent comp, HelpMap map, int now)
        {
            int i = comp.lw_townThreats?.FindIndex(x => x.id == map.threatId) ?? -1;
            if (i < 0 || comp.lw_townThreats[i] is not { visited: true, phase: TownThreatPhase.Fight } r || Town(r.townId) is not { Active: true } life) return;
            string end = map.result == HelpResult.Betrayed ? "betrayed" : null; // the town had the usual aftermath of an attack
            if (end == null && (map.attackersLeft < 1f || map.defendersLeft < 1f || map.scar > 0f))
            {
                TownThreatTuning t = TuningOf(r.kind);
                float lost = 1f - map.defendersLeft, whole = (Mathf.Max(0f, life.population) + r.tookPeople) * t.people, people = r.tookPeople, before = r.defence;
                Take(ref life.population, Mathf.Min(whole, r.tookPeople + whole * (t.garrison > 0f ? Mathf.Clamp01(lost / t.garrison) : 1f)), ref r.tookPeople, Tuning.T.minPopulation);
                if (r.tookPeople > people) TestPeopleLost?.Invoke(life, r.tookPeople - people, now);
                Take(ref life.garrison, r.tookGarrison + map.garrison * lost, ref r.tookGarrison, 0f);
                if (map.scar > 0f) life.Notify_Sacked(map.scar);
                (r.wentPeople, r.wentFood, r.wentGarrison, r.wentFoodShare) = (r.LostPeople, r.LostFood, r.LostGarrisonShare, r.LostFoodShare);
                r.tookPeople = r.tookGarrison = r.tookFood = 0f;
                r.garrison = Mathf.Max(0f, life.garrison);
                r.open = 1f - map.progress;
                r.attack = map.attack * map.attackersLeft;
                r.defence = Sides(life, r.garrison, 0f, r.defenceRoll).defence;
                r.wentDefence = before > 0f ? 1f - Mathf.Clamp01(r.defence / before) : 0f;
                r.fightTick = now;
                r.endTick = now + map.left;
                Judge(r, life);
                if (map.attackersLeft <= 0f) end = "won";
                else if (map.result == HelpResult.Fallen)
                {
                    r.endTick = now;
                    r.losePeople = r.loseGarrison = 0f; // the map took them
                    r.loseFood = Mathf.Max(0f, life.Stock(LWDefOf.LW_Food)) * t.food * r.open;
                    TakeLosses(r, life, now);
                    Defeat(life, t);
                    end = "lost";
                }
                if (Testing.AutoTest.Active)
                    LWLog.Message($"[help] {life.Settlement.Label}: {map.result}, {map.attackersLeft:P0} of the attackers and {map.defendersLeft:P0} of the defenders left, scar {map.scar:F2}: attack {r.attack:F0}, defence {r.defence:F0}, garrison {r.garrison:F1}, {end ?? "the fight goes on"}");
            }
            if (end == null) return;
            Drop(comp.lw_townThreats, i, end, map);
            if (comp.lw_townThreats.Count == 0) comp.lw_townThreats = null;
        }

        /// <summary>The two rolls of a fight, for the attackers and for the defence.</summary>
        internal static (float attack, float defence) Rolls(int seed) =>
            (Mathf.Lerp(0.5f, 1.2f, Rand.ValueSeeded(Gen.HashCombineInt(seed, AttackSeed))), Mathf.Lerp(0.75f, 1.25f, Rand.ValueSeeded(Gen.HashCombineInt(seed, DefenceSeed))));

        /// <summary>Both sides at this tick; in the warning those the fight will start with if it starts now.</summary>
        internal static (float attack, float defence) SidesAt(TownThreat r, CompSettlementLife life, int now)
        {
            if (r.phase == TownThreatPhase.Fight) return (r.AttackAt(now), r.DefenceAt(now));
            (float attack, float defence) = Rolls(Camps.Salted(r.id));
            return Sides(life, Mathf.Max(0f, life.garrison), attack, defence);
        }

        /// <summary>The two sides at this town. Colonists who came home to defend it (<see cref="Abroad"/>) make its defence as much stronger as against a war band.</summary>
        private static (float attack, float defence) Sides(CompSettlementLife life, float garrison, float attackRoll, float defenceRoll)
        {
            (float attack, float defence) = Sides(TownMaps.GarrisonGoal(life), garrison, life.Tier.fortification, attackRoll, defenceRoll);
            return (attack, defence * Abroad.DefenceFactor(life));
        }

        /// <summary>The attackers go by the full garrison of the town (<paramref name="goal"/>), the defence by the one it has.</summary>
        internal static (float attack, float defence) Sides(float goal, float garrison, float fortification, float attackRoll, float defenceRoll) =>
            ((goal + 10f) * fortification * attackRoll, (garrison + 10f) * fortification * defenceRoll);

        internal static void TakeLosses(TownThreat r, CompSettlementLife life, int now)
        {
            float x = r.Progress(now), people = r.tookPeople;
            Take(ref life.population, r.losePeople * x, ref r.tookPeople, Tuning.T.minPopulation);
            if (r.tookPeople > people) TestPeopleLost?.Invoke(life, r.tookPeople - people, now);
            Take(ref life.garrison, r.loseGarrison * x, ref r.tookGarrison, 0f);
            int food = LWDefOf.LW_Food.index;
            if (food >= 0 && food < life.stock.Length) Take(ref life.stock[food], r.loseFood * x, ref r.tookFood, 0f);
        }

        private static void Take(ref float value, float due, ref float took, float floor)
        {
            float loss = Mathf.Min(due - took, value - floor);
            if (!(loss > 0f)) return;
            value -= loss;
            took += loss;
        }

        // ---- Battles and attacks at the same time ----------------------------------------------------------------

        /// <summary>
        /// A threat's fight is under way at this town, or the colony is on its map to help: nobody storms it meanwhile (the warning holds nobody back). False at once in history.
        /// </summary>
        public static bool HoldsBattle(Settlement town) =>
            !SimClock.InHistory && town != null && (HelpMaps.Protects(town)
                || LivingWorldComponent.Instance is { lw_townThreats: not null } comp && Enabled && Of(comp, town.ID) is { phase: TownThreatPhase.Fight });

        /// <summary>The tick the fight at this town ends (0: there is none): a storm waits at least until then.</summary>
        public static int HeldUntil(Settlement town) =>
            !HoldsBattle(town) ? 0 : Of(LivingWorldComponent.Instance, town.ID)?.endTick ?? Find.TickManager.TicksGame + GenDate.TicksPerHour; // a map whose threat is over

        /// <summary>
        /// A map of this town is about to be made for an attack: the threat ends first, at its state of this moment (losses so far, no scar), so the map shows the town
        /// that is left. A map made to help the town is none. Never throws.
        /// </summary>
        internal static void Notify_Attacked(Map map)
        {
            if (SimClock.InHistory || map?.Parent is not Settlement town || LivingWorldComponent.Instance is not { lw_townThreats: not null } comp || HelpMaps.Protects(map)) return;
            try
            {
                Settle(comp, town, Find.TickManager.TicksGame);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("town threat before an attack: " + e, 0x4c570bb9);
            }
        }

        internal static void Settle(LivingWorldComponent comp, Settlement town, int now)
        {
            TownThreat r = Of(comp, town.ID);
            if (r == null) return;
            if (Enabled && r.phase == TownThreatPhase.Fight && town.GetComponent<CompSettlementLife>() is { Active: true } life) TakeLosses(r, life, now);
            Drop(comp.lw_townThreats, comp.lw_townThreats.IndexOf(r), "attacked");
            if (comp.lw_townThreats.Count == 0) comp.lw_townThreats = null;
        }

        // ---- Lifecycle -------------------------------------------------------------------------------------------

        /// <summary>After a load, when every world object is there: a threat without its town or its attackers is dropped, and every one when the setting is off.</summary>
        internal static void ReconcileLoadedWorld(LivingWorldComponent comp)
        {
            comp.lw_townThreats?.RemoveAll(r => !HelpMaps.Holds(r) && (Town(r.townId) == null || !AttackersExist(r)));
            if (comp.lw_townThreats is { Count: 0 }) comp.lw_townThreats = null;
            DropIfOff(comp);
        }

        public static void ResetStatics()
        {
            pairs.Clear();
            TestMaker = null;
            TestRefused = null;
            TestEnded = null;
            TestPeopleLost = null;
            ThreatNews.TestSign = null;
        }

        /// <summary>Open threats end without a result.</summary>
        public static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            comp.lw_townThreats = null;
            ResetStatics();
        }

        /// <summary>The daily metrics line of the test runs.</summary>
        public static string MetricsLine() =>
            $"threats open={LivingWorldComponent.Instance?.lw_townThreats?.Count ?? 0} started={StatStarted} near={StatStartedNear} won={StatWon} lost={StatLost} dropped={StatDropped} settled={StatSettled}";
    }
}
