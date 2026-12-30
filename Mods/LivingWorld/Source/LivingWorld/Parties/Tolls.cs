using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The toll of a bandit camp: a caravan of the colony that is about to step onto the camp's tile is stopped one tile before it and asked. It pays, fights (the attack the camp's
    /// command makes) or turns back for free. A caravan with enough fighters and one with nothing worth taking are let pass. Called from <see cref="Camps.Step"/>, so a camp in a fight and
    /// camps switched off ask nothing. What the player reads of it beforehand is in <see cref="TollWarnings"/>. Draws no random number.
    /// </summary>
    public static class Tolls
    {
        internal enum Answer : byte { Ask, Pay, Fight, Back }

        /// <summary>Test counters, never reset: caravans asked, their answers, the silver's worth paid, and those let pass as too strong or with nothing worth taking.</summary>
        public static int StatStopped, StatPaid, StatFought, StatTurnedBack, StatWorth, StatLetBy, StatNothing;

        /// <summary>
        /// Tests: what a stopped caravan answers (<see cref="Answer.Ask"/> opens the real window). Unset, a test run's own caravans are left alone and any other pays at once: nobody is there to
        /// click, and the harness ticks on under an open window.
        /// </summary>
        internal static Answer? TestAnswer;
        /// <summary>Tests: the last message of a caravan let pass.</summary>
        internal static string LastMessage;

        // ---- Passes ----------------------------------------------------------------------------------------------

        /// <summary>
        /// The camp has just set up. A caravan already on its way had its route set when no camp could be seen, so it passes on this walk. Also run for a camp out of a save made before
        /// the toll existed.
        /// </summary>
        internal static void CampSetUp(WorldParty band)
        {
            band.tollPasses = new Dictionary<int, int>();
            band.tollNotices = null;
            band.emptyLoads = null;
            band.tollPaid = null;
            foreach (Caravan c in Find.WorldObjects.Caravans)
                if (c.IsPlayerControlled && c.pather.Moving) band.tollPasses[c.ID] = c.pather.Destination.tileId;
        }

        /// <summary>The passes for one walk whose walk is over (arrived, stopped, sent elsewhere, gone) end.</summary>
        private static void EndWalks(Dictionary<int, int> walks, Dictionary<int, EmptyLoad> loads = null)
        {
            if (walks == null) return;
            List<int> over = null;
            foreach (KeyValuePair<int, int> pass in walks)
                if (!StillWalking(pass.Key, pass.Value)) (over ??= new List<int>()).Add(pass.Key);
            if (over == null) return;
            foreach (int id in over)
            {
                walks.Remove(id);
                loads?.Remove(id);
            }
        }

        private static bool StillWalking(int caravanId, int tileId)
        {
            foreach (Caravan c in Find.WorldObjects.Caravans)
                if (c.ID == caravanId) return c.pather.Moving && c.pather.Destination.tileId == tileId;
            return false;
        }

        /// <summary>At least half the colony people paid here, or it is still on the walk it was let pass for.</summary>
        internal static bool HasPass(WorldParty band, Caravan c) =>
            HasPaid(band, c.PawnsListForReading) || band.tollPasses != null && band.tollPasses.TryGetValue(c.ID, out int goal) && StillWalking(c.ID, goal);

        /// <summary>By people, not by caravan: a map, a split or a merge makes another caravan of them.</summary>
        internal static bool HasPaid(WorldParty band, List<Pawn> people)
        {
            if (band.tollPaid == null) return false;
            int total = 0, paid = 0;
            foreach (Pawn p in people)
            {
                if (!OfColony(p)) continue;
                total++;
                if (band.tollPaid.Contains(p.thingIDNumber)) paid++;
            }
            return total > 0 && paid * 2 >= total;
        }

        private static void PassForAll(WorldParty band, List<Pawn> people)
        {
            band.tollPaid ??= new List<int>();
            foreach (Pawn p in people)
                if (OfColony(p) && !band.tollPaid.Contains(p.thingIDNumber)) band.tollPaid.Add(p.thingIDNumber);
        }

        /// <summary>Whoever attacks the camp has no pass any more.</summary>
        internal static void EndPasses(WorldParty band, List<Pawn> people)
        {
            if (band.tollPaid == null) return;
            foreach (Pawn p in people) band.tollPaid.Remove(p.thingIDNumber);
        }

        /// <summary>The first attackers lose their passes in StartAttack. Reinforcements lose theirs when they enter that lord's map, even if they retreat.</summary>
        [HarmonyPatch(typeof(Pawn), nameof(Pawn.SpawnSetup))]
        private static class Reinforcements
        {
            private static void Postfix(Pawn __instance, Map map, bool respawningAfterLoad)
            {
                if (respawningAfterLoad || !__instance.Spawned || __instance.Faction?.IsPlayer != true || !__instance.RaceProps.Humanlike) return;
                foreach (var lord in map.lordManager.lords)
                    if (Bridge.ContextOf(lord) is { campPartyId: >= 0 } ctx && LivingWorldComponent.WorldObjectById(ctx.campPartyId) is WorldParty band)
                        band.tollPaid?.Remove(__instance.thingIDNumber);
            }
        }

        // ---- The rules -------------------------------------------------------------------------------------------

        /// <summary>A colonist or a slave of the colony: no prisoner, no animal.</summary>
        private static bool OfColony(Pawn p) => (CaravanUtility.IsOwner(p, Faction.OfPlayer) || p.IsSlaveOfColony) && p.RaceProps.Humanlike;

        internal static bool FitToFight(Pawn p) => p.RaceProps.Humanlike && p.DevelopmentalStage.Adult()
            && !p.Downed && !p.InMentalState && !p.WorkTagIsDisabled(WorkTags.Violent);

        /// <summary>Adult colonists and slaves who can stand and fight and are in their right mind (who sleeps too deeply to wake counts as downed in the game).</summary>
        internal static int Fighters(List<Pawn> people)
        {
            int n = 0;
            foreach (Pawn p in people)
                if (OfColony(p) && FitToFight(p)) n++;
            return n;
        }

        internal static int Fighters(Caravan caravan) => Fighters(caravan.PawnsListForReading);

        /// <summary>A camp of this strength (as the colony reads it) does not stop a caravan with so many fighters.</summary>
        internal static bool TooStrong(int fighters, int strength) => fighters * Tuning.T.banditTollPointsPerFighter >= strength;

        /// <summary>The fewest fighters that pass a camp of this strength free: the rule of <see cref="TooStrong"/> as a number to read.</summary>
        internal static int FightersToPass(int strength)
        {
            int n = 1;
            while (n < 1000 && !TooStrong(n, strength)) n++;
            return n;
        }

        /// <summary>What a camp of this strength asks of a caravan that carries so much, to the nearest ten.</summary>
        internal static int Price(float carried, int strength)
        {
            LivingWorldTuningDef t = Tuning.T;
            return Mathf.RoundToInt(Mathf.Clamp(t.banditTollShare * carried, t.banditTollMin, t.banditTollBase + t.banditTollPerStrength * strength) / 10f) * 10;
        }

        /// <summary>Everything in the packs of a caravan, silver included: nothing worn or wielded, no people, no animals.</summary>
        internal static List<ThingCount> Packs(Caravan caravan)
        {
            StatPacks++;
            var packs = new List<ThingCount>();
            foreach (Thing t in CaravanInventoryUtility.AllInventoryItems(caravan)) packs.Add(new ThingCount(t, t.stackCount));
            return packs;
        }

        internal static float Carried(List<ThingCount> packs)
        {
            float value = 0f;
            foreach (ThingCount t in packs) value += t.Thing.MarketValue * t.Count;
            return value;
        }

        internal static float Carried(Caravan caravan) => Carried(Packs(caravan));

        internal sealed class Demand
        {
            internal int price, silver;
            internal readonly List<ThingCount> goods = new List<ThingCount>();
            internal float goodsWorth;
            internal float Worth => silver + goodsWorth;
            /// <summary>What it costs the caravan as the player reads it: the price, or what there is when that is less.</summary>
            internal int Cost => Mathf.Min(price, Mathf.RoundToInt(Worth));
        }

        /// <summary>
        /// Goods a camp takes when the silver runs short: things that come in stacks and have a price. Never food or medicine (also not luciferium and the like: without them a caravan can die
        /// days later), nothing with a quality, nothing a quest waits for, nothing that is to become a person. Worn and wielded things, people and animals are not in the packs at all.
        /// </summary>
        internal static bool Takes(Thing t) =>
            t.def != ThingDefOf.Silver && t.def.stackLimit > 1 && t.MarketValue > 0f && t is not (Pawn or Corpse or HumanOvum or HumanEmbryo)
            && !t.def.IsNutritionGivingIngestible && !t.def.IsMedicine && t.def.ingestible?.drugCategory != DrugCategory.Medical
            && t.TryGetComp<CompQuality>() == null && t.questTags.NullOrEmpty();

        private static bool NeededOnRoad(Thing t, List<Pawn> people)
        {
            if (!t.def.IsDrug || t.TryGetComp<CompDrug>()?.Props.chemical is not ChemicalDef chemical) return false;
            foreach (Pawn p in people)
                foreach (Hediff h in p.health.hediffSet.hediffs)
                    if (h is Hediff_ChemicalDependency dependency && dependency.chemical == chemical) return true;
            return false;
        }

        /// <summary>
        /// What the camp takes out of these packs: silver up to the price, and for what is missing goods worth <see cref="LivingWorldTuningDef.banditTollGoodsFactor"/> times as much, the dearest by
        /// weight first. It takes one piece too many at most, and never one worth more than twice what is still missing (the rule of the game's own demand).
        /// </summary>
        private static Demand DemandOf(List<Pawn> people, List<ThingCount> packs, int strength)
        {
            int silver = 0;
            foreach (ThingCount t in packs)
                if (t.Thing.def == ThingDefOf.Silver) silver += t.Count;
            var demand = new Demand { price = Price(Carried(packs), strength) };
            demand.silver = Mathf.Min(demand.price, silver);
            float missing = (demand.price - demand.silver) * Tuning.T.banditTollGoodsFactor;
            if (missing <= 0f) return demand;
            List<ThingCount> goods = packs.FindAll(t => Takes(t.Thing) && !NeededOnRoad(t.Thing, people));
            goods.Sort((a, b) =>
            {
                int byWorth = PerWeight(b.Thing).CompareTo(PerWeight(a.Thing));
                return byWorth != 0 ? byWorth : a.Thing.thingIDNumber.CompareTo(b.Thing.thingIDNumber);
            });
            void Take(Thing t, int count)
            {
                demand.goods.Add(new ThingCount(t, count));
                demand.goodsWorth += t.MarketValue * count;
                missing -= t.MarketValue * count;
            }
            Thing last = null;
            foreach (ThingCount stack in goods)
            {
                Thing t = stack.Thing;
                int count = Mathf.Min(stack.Count, Mathf.FloorToInt(missing / t.MarketValue));
                if (count > 0) Take(t, count);
                if (count < stack.Count && (last == null || t.MarketValue < last.MarketValue)) last = t;
            }
            if (missing > 0f && last != null && last.MarketValue <= missing * 2f)
            {
                int already = demand.goods.FindIndex(g => g.Thing == last);
                if (already < 0) Take(last, 1);
                else
                {
                    demand.goods[already] = new ThingCount(last, demand.goods[already].Count + 1);
                    demand.goodsWorth += last.MarketValue;
                }
            }
            return demand;
        }

        internal static Demand DemandOf(Caravan caravan, int strength) => DemandOf(caravan.PawnsListForReading, Packs(caravan), strength);

        internal enum Verdict : byte { Stopped, TooStrong, Nothing }

        /// <summary>What a camp of this strength does with these people and packs. The stop, the camp's inspect line and the warnings all ask here, so they cannot disagree.</summary>
        internal static Verdict Judge(List<Pawn> people, List<ThingCount> packs, int strength, out Demand demand)
        {
            demand = null;
            if (TooStrong(Fighters(people), strength)) return Verdict.TooStrong;
            return JudgePacks(people, packs, strength, out demand);
        }

        private static Verdict JudgePacks(List<Pawn> people, List<ThingCount> packs, int strength, out Demand demand)
        {
            demand = DemandOf(people, packs, strength);
            return demand.Worth < Tuning.T.banditTollMin ? Verdict.Nothing : Verdict.Stopped;
        }

        private static float PerWeight(Thing t) => t.MarketValue / Mathf.Max(0.001f, t.GetStatValue(StatDefOf.Mass));

        // ---- The stop --------------------------------------------------------------------------------------------

        internal static int StatPacks;

        // A free passage notice lasts the walk. Its verdict lasts only while the same people carry the same load.
        internal sealed class EmptyLoad
        {
            private readonly List<int> people = new();
            private readonly List<(int id, int count, int hp, RotStage rot, bool protectedGoods)> stacks = new();
            private readonly int strength;

            private static (int, int, int, RotStage, bool) State(Thing t, List<Pawn> pawns) =>
                (t.thingIDNumber, t.stackCount, t.HitPoints, t.GetRotStage(), !t.questTags.NullOrEmpty() || NeededOnRoad(t, pawns));

            internal EmptyLoad(List<Pawn> pawns, List<ThingCount> packs, int strength)
            {
                this.strength = strength;
                foreach (Pawn p in pawns) people.Add(p.thingIDNumber);
                foreach (ThingCount stack in packs) stacks.Add(State(stack.Thing, pawns));
            }

            internal bool Matches(List<Pawn> pawns, int currentStrength)
            {
                if (strength != currentStrength || people.Count != pawns.Count) return false;
                int index = 0;
                for (int i = 0; i < pawns.Count; i++)
                {
                    if (people[i] != pawns[i].thingIDNumber) return false;
                    var items = pawns[i].inventory.innerContainer;
                    for (int j = items.Count - 1; j >= 0; j--)
                        if (index >= stacks.Count || stacks[index++] != State(items[j], pawns)) return false;
                }
                return index == stacks.Count;
            }
        }

        /// <summary>A camp's look at the road (from <see cref="Camps.Step"/> while it stands and no fight is open).</summary>
        internal static void Step(WorldParty band)
        {
            if (band.tollPasses == null) CampSetUp(band);
            EndWalks(band.tollPasses);
            EndWalks(band.tollNotices, band.emptyLoads);
            if (!Asks(band)) return;
            List<Caravan> caravans = Find.WorldObjects.Caravans;
            for (int i = 0; i < caravans.Count; i++)
            {
                Caravan c = caravans[i];
                if (!WalksIn(c, band) || HasPass(band, c)) continue;
                if (LeftAlone(c)) continue;
                if (Sieges.ReliefBlocked || Find.WindowStack.WindowOfType<Dialog_NodeTree>() != null) return; // asked at a later step
                if (Meet(band, c)) return;
            }
        }

        /// <summary>The camp takes a toll at all: camps are on and major threats are allowed.</summary>
        internal static bool Asks(WorldParty band) => WouldAsk(band) && !Neighbourhood.InFirstDays(Find.TickManager.TicksGame);

        /// <summary><see cref="Asks"/>, but for the colony's first days, in which no camp stops anyone.</summary>
        internal static bool WouldAsk(WorldParty band) => Camps.Enabled && band.Camping && Find.Storyteller.difficulty.allowBigThreats;

        /// <summary>Tests: a caravan of another plan's test, which nothing here may touch (see <see cref="TestAnswer"/>).</summary>
        internal static bool LeftAlone(Caravan c) => Testing.AutoTest.Active && TestAnswer == null && Testing.RoadChecks.IsTestCaravan(c);

        /// <summary>The caravan is on the tile beside the camp and its next step is onto the camp's.</summary>
        private static bool WalksIn(Caravan c, WorldParty band) =>
            c.pather.nextTile == band.Tile && c.Tile != band.Tile && c.IsPlayerControlled && c.Spawned && c.pather.MovingNow && Camps.NearCamp(c, band);

        /// <summary>True when the caravan was stopped; false when it was let pass.</summary>
        private static bool Meet(WorldParty band, Caravan c)
        {
            int strength = Camps.Approx(band.strength);
            List<Pawn> people = c.PawnsListForReading;
            Verdict verdict = Verdict.TooStrong;
            Demand demand = null;
            if (!TooStrong(Fighters(people), strength))
            {
                // The pather enters on the update after its cost reaches zero. Always price that last step live.
                if (c.pather.nextTileCostLeft > 0f && band.emptyLoads != null && band.emptyLoads.TryGetValue(c.ID, out EmptyLoad load)
                    && load.Matches(people, strength)) return false;
                List<ThingCount> packs = Packs(c);
                verdict = JudgePacks(people, packs, strength, out demand);
                if (verdict == Verdict.Nothing)
                    (band.emptyLoads ??= new())[c.ID] = new EmptyLoad(people, packs, strength);
            }
            if (verdict != Verdict.Nothing) band.emptyLoads?.Remove(c.ID);
            if (verdict != Verdict.Stopped)
            {
                band.tollNotices ??= new Dictionary<int, int>();
                if (!band.tollNotices.TryAdd(c.ID, c.pather.Destination.tileId)) return false;
                if (verdict == Verdict.TooStrong) StatLetBy++;
                else StatNothing++;
                LetPass(band, c, verdict == Verdict.TooStrong ? "LW_Toll_LetBy" : "LW_Toll_Nothing");
                return false;
            }
            StatStopped++;
            if (Testing.AutoTest.Active && TestAnswer != Answer.Ask) Choose(band, c, TestAnswer ?? Answer.Pay, demand);
            else Ask(band, c, demand, strength);
            return true;
        }

        private static void LetPass(WorldParty band, Caravan c, string key)
        {
            LastMessage = key.Translate(Camps.Place(band.Tile).Named("PLACE"), c.Label.Named("CARAVAN")).Resolve();
            MessageLines.Send(LastMessage, new LookTargets(c), MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>Nothing is written down until an answer is given: a game saved under the open window asks again after the load.</summary>
        private static void Ask(WorldParty band, Caravan c, Demand demand, int strength)
        {
            var node = new DiaNode(Text(band, c, demand, strength));
            void Option(string label, Answer answer, string refusal = null)
            {
                var option = new DiaOption(label) { resolveTree = true, action = () => Choose(band, c, answer, demand) };
                if (refusal != null) option.Disable(refusal);
                node.options.Add(option);
            }
            Option((demand.goods.Count > 0 ? "LW_Toll_PayGoods".Translate() : "LW_Toll_Pay".Translate(demand.silver.Named("TOLL"))).Resolve(), Answer.Pay);
            Option("LW_Toll_Fight".Translate().Resolve(), Answer.Fight, Camps.CannotAttack(c, band));
            Option("LW_Toll_Back".Translate().Resolve(), Answer.Back);
            string title = "LW_Toll_Title".Translate().Resolve();
            if (!Testing.AutoTest.Active) CameraJumper.TryJumpAndSelect(c);
            Find.WindowStack.Add(new Dialog_NodeTreeWithFactionInfo(node, band.Faction, delayInteractivity: true, radioMode: false, title));
            Find.Archive.Add(new ArchivedDialog(node.text.Resolve(), title, band.Faction));
        }

        private static string Text(WorldParty band, Caravan c, Demand demand, int strength)
        {
            string text = "LW_Toll_Text".Translate(band.Faction.Name.Named("FACTION"), c.Label.Named("CARAVAN"), Camps.Place(band.Tile).Named("PLACE"), BandSize.Word(strength).Named("STRENGTH")).Resolve();
            if (Riders.RiderOf(band) is Figure leader) text += " " + "LW_Toll_Leader".Translate(leader.name.Named("NAME")).Resolve();
            text += "\n\n" + (demand.goods.Count > 0 ? (demand.silver > 0 ? "LW_Toll_TextGoods" : "LW_Toll_TextOnlyGoods").Translate(demand.price.Named("TOLL"), demand.silver.Named("SILVER"), GoodsList(demand).Named("GOODS"), Mathf.RoundToInt(demand.goodsWorth).Named("VALUE"))
                : demand.silver >= demand.price ? "LW_Toll_Want".Translate(demand.price.Named("TOLL"))
                : "LW_Toll_WantShort".Translate(demand.price.Named("TOLL"), demand.silver.Named("SILVER"))).Resolve();
            return text + "\n\n" + "LW_Toll_Pass".Translate().Resolve();
        }

        /// <summary>One line for each kind of goods. Not GenLabel.ThingsLabel: for a single piece it names the whole stack the piece comes from.</summary>
        private static string GoodsList(Demand demand)
        {
            var lines = new List<string>();
            for (int i = 0; i < demand.goods.Count; i++)
            {
                ThingDef def = demand.goods[i].Thing.def;
                if (demand.goods.FindIndex(g => g.Thing.def == def) < i) continue;
                int count = 0;
                foreach (ThingCount g in demand.goods)
                    if (g.Thing.def == def) count += g.Count;
                lines.Add("  - " + GenLabel.ThingLabel(def, null, count).CapitalizeFirst());
            }
            return string.Join("\n", lines);
        }

        // ---- The answers -----------------------------------------------------------------------------------------

        /// <summary>The camp still stands beside the caravan and nobody fights there (asked again at the answer: the camp or the caravan can be gone by then).</summary>
        private static bool StillThere(WorldParty band, Caravan c) =>
            Camps.Enabled && band.campEngagedTick < 0 && band.tollPasses != null && Find.WorldObjects.Contains(band) && Find.WorldObjects.Contains(c) && Camps.NearCamp(c, band);

        private static void Choose(WorldParty band, Caravan c, Answer answer, Demand quote)
        {
            bool there = StillThere(band, c);
            if (answer == Answer.Pay)
            {
                if (!there) return;
                int strength = Camps.Approx(band.strength);
                if (Judge(c.PawnsListForReading, Packs(c), strength, out Demand live) != Verdict.Stopped) return;
                // The caravan can use something from its packs later in the tick that opened the question.
                if (live.silver != quote.silver || !live.goods.SequenceEqual(quote.goods)) Ask(band, c, live, strength);
                else Pay(band, c, live);
                return;
            }
            if (answer == Answer.Fight && there && Camps.StartAttack(c, band))
            {
                StatFought++;
                return;
            }
            TurnBack(c); // also when no fight could be set up: the caravan never walks into the camp unasked
        }

        private static void Pay(WorldParty band, Caravan c, Demand demand)
        {
            int left = demand.silver;
            foreach (Thing coins in CaravanInventoryUtility.TakeThings(c, t =>
            {
                if (t.def != ThingDefOf.Silver) return 0;
                int n = Mathf.Min(left, t.stackCount);
                left -= n;
                return n;
            })) coins.Destroy();
            band.silver += demand.silver;
            band.tollSilver += demand.silver;
            foreach (ThingCount g in demand.goods) Credit(band, g.Thing.holdingOwner.Take(g.Thing, g.Count));
            PassForAll(band, c.PawnsListForReading);
            StatPaid++;
            StatWorth += Mathf.RoundToInt(demand.Worth);
            Chronicle(band, demand);
            if (Testing.AutoTest.Active) LWLog.Message($"[tolls] {c.Label} paid {demand.silver} silver and goods worth {demand.goodsWorth:F0} (asked {demand.price}) to {band.Label} on tile {band.Tile.tileId}");
        }

        /// <summary>The goods go into the band's cargo by what they trade as (as silver when they trade as nothing), at their worth: broken, the camp gives back that worth, not the same things.</summary>
        private static void Credit(WorldParty band, Thing t)
        {
            float worth = t.MarketValue * t.stackCount;
            CommodityDef c = Commodities.Of(t.def);
            if (c != null && c.index < band.cargo.Length && c.silverPerUnit > 0f)
            {
                band.tollCargo ??= new float[band.cargo.Length];
                band.cargo[c.index] += worth / c.silverPerUnit;
                band.tollCargo[c.index] += worth / c.silverPerUnit;
            }
            else
            {
                band.silver += worth;
                band.tollSilver += worth;
            }
            t.Destroy();
        }

        /// <summary>One silent line. It earns the colony no renown (<see cref="ChronicleLog"/>).</summary>
        private static void Chronicle(WorldParty band, Demand demand)
        {
            ChronicleEventDef def = LWChronicleDefOf.LW_TollPaid;
            if (def == null) return;
            NamedArgument silver = demand.silver.Named("SILVER"), goods = Mathf.RoundToInt(demand.goodsWorth).Named("GOODS");
            string price = (demand.goods.Count == 0 ? "LW_Toll_PaidSilver".Translate(silver) : demand.silver == 0 ? "LW_Toll_PaidGoods".Translate(goods) : "LW_Toll_PaidBoth".Translate(silver, goods)).Resolve();
            LivingWorldComponent.Instance?.chronicle.RecordIfAvailable(def, def.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), band.Faction.Name.Named("FACTION"), price.Named("PRICE"),
                Camps.Place(band.Tile).Named("PLACE")).Resolve(), Faction.OfPlayer, band.Faction, tile: band.Tile, involvesPlayer: true, silent: true);
        }

        private static void TurnBack(Caravan c)
        {
            if (c == null || c.Destroyed || !c.Spawned) return;
            StatTurnedBack++;
            c.GetComponent<CompRoadBuilder>()?.Cancel(stopOwnMovement: true, "LW_Roads_Cancelled_Stopped"); // a road job would start the same walk again
            if (c.pather.Moving) c.pather.StopDead();
        }

        // ---- Lifecycle -------------------------------------------------------------------------------------------

        internal static void ResetStatics()
        {
            TestAnswer = null;
            LastMessage = null;
            TollWarnings.ResetStatics();
        }

        /// <summary>The end of the camps' daily metrics line.</summary>
        internal static string Metrics() =>
            $"tollStopped={StatStopped} tollPaid={StatPaid} tollWorth={StatWorth} tollFought={StatFought} tollBack={StatTurnedBack} tollLetBy={StatLetBy} tollNothing={StatNothing} tollWarned={TollWarnings.StatWarned}";
    }
}
