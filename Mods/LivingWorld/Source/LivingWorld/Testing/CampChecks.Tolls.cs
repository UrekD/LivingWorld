using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "bandits", the toll of a camp (Parties/Tolls.cs): c14 the stop and its answers, c15 a toll in goods and what becomes of it, c16 what the player reads before the first stop (Parties/TollWarnings.cs). The caravans walk by their own pather, the camp looks through its own step, the window is the real one.</summary>
    internal static partial class CampChecks
    {
        private static Dialog_NodeTreeWithFactionInfo Question() => Find.WindowStack.WindowOfType<Dialog_NodeTreeWithFactionInfo>();

        private static DiaNode NodeOf(Dialog_NodeTree window) => (DiaNode)AccessTools.Field(typeof(Dialog_NodeTree), "curNode").GetValue(window);

        /// <summary>Clicks an answer of the open question (0 pay, 1 fight, 2 back): the window closes first, as in the game.</summary>
        private static void Click(string id, int answer)
        {
            Dialog_NodeTreeWithFactionInfo window = Question();
            if (window == null)
            {
                Expect(id, false, $"no question is open to give answer {answer}");
                return;
            }
            DiaOption option = NodeOf(window).options[answer];
            Find.WindowStack.TryRemove(window, doCloseSound: false);
            option.action();
        }

        /// <summary>No window of a question or of the game's start stays open, and none of these questions stays in the history tab.</summary>
        private static void CloseQuestions()
        {
            for (Window w = Find.WindowStack.WindowOfType<Dialog_NodeTree>(); w != null; w = Find.WindowStack.WindowOfType<Dialog_NodeTree>()) Find.WindowStack.TryRemove(w, doCloseSound: false);
            string title = "LW_Toll_Title".Translate().Resolve();
            foreach (IArchivable a in Find.Archive.ArchivablesListForReading.ToArray())
                if (a is ArchivedDialog d && d.title == title) Find.Archive.Remove(a);
        }

        /// <summary>A free tile beside the fixture's crossing, from which a caravan walks onto it.</summary>
        private static PlanetTile Beside(X x)
        {
            PlanetLayer layer = x.cross.Layer;
            var around = new List<PlanetTile>();
            layer.GetTileNeighbors(x.cross, around);
            foreach (PlanetTile n in around)
            {
                var tile = new PlanetTile(n.tileId, layer);
                if (Sieges.CampOk(tile, layer) && Find.WorldReachability.CanReach(tile, x.cross)) return tile;
            }
            throw new InvalidOperationException("precondition: no free tile beside the camp's");
        }

        private static Pawn Colonist(X x, bool fights)
        {
            for (int i = 0; i < 20; i++)
            {
                Pawn p = RoadChecks.TempColonist();
                if (p == null) continue;
                if (!fights && !p.WorkTagIsDisabled(WorkTags.Violent))
                {
                    p.story.Adulthood = DefDatabase<BackstoryDef>.AllDefs.First(b => b.slot == BackstorySlot.Adulthood && (b.workDisables & WorkTags.Violent) != 0);
                    p.Notify_DisabledWorkTypesChanged();
                }
                if (p.WorkTagIsDisabled(WorkTags.Violent) == !fights)
                {
                    if (p.needs?.rest != null)
                    {
                        p.needs.AllNeeds.Remove(p.needs.rest); // it walks at any hour
                        p.needs.rest = null;
                    }
                    return p;
                }
                x.pawns.Add(p);
            }
            throw new InvalidOperationException($"precondition: no colonist who {(fights ? "can" : "cannot")} fight");
        }

        /// <summary>A caravan with so many fighters (none: one colonist who cannot fight) and this much silver in the packs, resting on the tile.</summary>
        private static Caravan Travellers(X x, PlanetTile at, int fighters, int silver = 0)
        {
            var people = new List<Pawn>();
            for (int i = 0; i < Math.Max(1, fighters); i++) people.Add(Colonist(x, fighters > 0));
            foreach (Pawn p in people)
                foreach (Thing t in p.inventory.innerContainer.ToList())
                    if (t.def != ThingDefOf.MealSimple) t.Destroy(); // what the colonist was made with
            if (silver > 0) RoadChecks.Give(people[0], ThingDefOf.Silver, silver);
            Caravan c = RoadChecks.MakeCaravan(at, people.ToArray());
            x.caravans.Add(c);
            return c;
        }

        private static int SilverOf(Caravan c) => CommissionChecks.CaravanSilver(c);

        /// <summary>Orders the caravan onto the camp's tile, the player's way.</summary>
        private static void WalkIn(string id, X x, Caravan c)
        {
            c.pather.StartPath(x.cross, null, repathImmediately: true);
            Expect(id, c.pather.MovingNow && c.pather.nextTile == x.cross && c.Tile != x.cross,
                $"precondition: the caravan does not walk onto the camp's tile (moving {c.pather.Moving}, now {c.pather.MovingNow}, next {c.pather.nextTile}, on {c.Tile}, camp {x.cross})");
        }

        /// <summary>A look of the camp: whether a question opened by it (none may be open before).</summary>
        private static bool Asked(WorldParty camp)
        {
            int stops = Tolls.StatStopped;
            Camps.Step(camp, Now);
            return Tolls.StatStopped == stops + 1 && Question() != null;
        }

        /// <summary>c14: who is stopped, where, when not, and what the three answers do.</summary>
        private static void C14(X x)
        {
            Difficulty difficulty = Find.Storyteller.difficulty;
            bool bigThreats = difficulty.allowBigThreats;
            if (LongEventHandler.AnyEventNowOrWaiting) throw new InvalidOperationException("precondition: a long event waits");
            try
            {
                difficulty.allowBigThreats = true;
                Tolls.TestAnswer = Tolls.Answer.Ask;
                TollNumbers();
                PlanetTile edge = Beside(x);
                TollQuestion(x, edge);
                TollNotAsked(x, edge, difficulty);
                TollLetPass(x, edge);
                TollUnderWay(x, edge);
                TollPeople(x, edge);
                TollHeldUp(x, edge);
                TollTwoCamps(x, edge);
                TollPaidPeople(x, edge);
            }
            finally
            {
                difficulty.allowBigThreats = bigThreats;
            }
        }

        /// <summary>The tables of the plan: the price by what is carried and the camp's strength, and the fighters that pass free.</summary>
        private static void TollNumbers()
        {
            foreach ((float carried, int strength, int price) in new[]
            {
                (600f, 60, 50), (600f, 160, 50), (2000f, 60, 160), (2000f, 160, 160), (5000f, 60, 340), (5000f, 100, 400), (5000f, 160, 400),
                (10000f, 60, 340), (10000f, 100, 500), (10000f, 160, 740), (40000f, 60, 340), (40000f, 100, 500), (40000f, 160, 740),
            })
                Expect("c14", Tolls.Price(carried, strength) == price, $"a camp of {strength} asks {Tolls.Price(carried, strength)} of a caravan with {carried}, expected {price}");
            foreach ((int strength, int free) in new[] { (60, 2), (100, 4), (160, 6) })
                Expect("c14", !Tolls.TooStrong(free - 1, strength) && Tolls.TooStrong(free, strength), $"a camp of {strength} should stop {free - 1} fighters and let {free} pass");
        }

        private static void TollQuestion(X x, PlanetTile edge)
        {
            WorldParty camp = Camp(x, x.cross, 100f);
            Caravan car = Travellers(x, edge, 1, silver: 1000);
            Expect("c14", !Asked(camp) && Question() == null, "a caravan at rest beside the camp was asked");
            // The attack command speaks of loot only where there is some.
            float held = camp.silver;
            foreach (float purse in new[] { held, held + 100f })
            {
                camp.silver = purse;
                Command attack = Camps.AttackGizmos(car).OfType<Command>().FirstOrDefault();
                Expect("c14", attack != null && attack.defaultDesc.Contains(Camps.LootLine(true)) == Camps.PlanLoot(camp).Any, $"the attack command of a camp with {purse} silver reads: {attack?.defaultDesc}");
            }
            camp.silver = held;
            WalkIn("c14", x, car);
            Neighbourhood.TestSettledIn = false;
            if (Neighbourhood.InFirstDays(Find.TickManager.TicksGame))
            {
                Expect("c14", !Asked(camp) && !Tolls.Asks(camp), "a camp asked during the quiet days");
                string later = TollWarnings.Line(camp);
                Expect("c14", later == "LW_Toll_Later".Translate(CountLabel.Days(Mathf.CeilToInt(Neighbourhood.FirstDays - (float)Find.TickManager.TicksGame / GenDate.TicksPerDay)).Named("DAYS")).Resolve(), $"in the quiet days the camp's line reads '{later}'");
                Expect("c14", !NestedTags.In(later), "a colour inside the same colour: " + later);
            }
            Neighbourhood.TestSettledIn = true;
            Expect("c14", Asked(camp), "a caravan about to step into the camp was not asked");
            if (Question() == null) return;
            int price = Tolls.Price(Tolls.Carried(car), 100);
            DiaNode node = NodeOf(Question());
            string text = node.text.Resolve();
            Expect("c14", price >= 80 && node.options.Count == 3 && node.options.All(o => !o.disabled) && text.Contains(price.ToString()) && text.Contains(camp.Faction.Name) && text.Contains(Camps.Place(camp.Tile)),
                $"the question: {node.options.Count} answers, disabled {node.options.Count(o => o.disabled)}, price {price}, text: {text}");
            Expect("c14", Traverse.Create(node.options[2]).Field("text").GetValue<string>() == "Stop here" && text.Contains("cancels any road job") && text.Contains("loses their pass"),
                "the toll does not explain stopping or attacking: " + text);
            // One question, not one at every step; and nothing is kept while it is open, so a game saved now asks again after the load (the window is gone then).
            int stops = Tolls.StatStopped;
            Camps.Step(camp, Now);
            Expect("c14", Tolls.StatStopped == stops && Find.WindowStack.Windows.Count(w => w is Dialog_NodeTree) == 1, $"asked again while the question is open: stops {stops} -> {Tolls.StatStopped}");
            Expect("c14", !Tolls.HasPass(camp, car) && SilverOf(car) == 1000, "an open question already changed something");
            CloseQuestions();
            Expect("c14", Asked(camp), "a question lost with its window (save and load) was not asked again");
            // Back: it stops where it is, for free, and stays unasked until it is ordered in again.
            int back = Tolls.StatTurnedBack;
            Click("c14", 2);
            Expect("c14", !car.pather.Moving && car.Tile == edge && SilverOf(car) == 1000 && camp.silver == 0f && Tolls.StatTurnedBack == back + 1,
                $"turned back: moving {car.pather.Moving}, tile {car.Tile}, silver {SilverOf(car)}, the camp's {camp.silver}, counted {back} -> {Tolls.StatTurnedBack}");
            Expect("c14", !Asked(camp), "a caravan that turned back was asked again at rest");
            WalkIn("c14", x, car);
            Expect("c14", Asked(camp), "a caravan ordered in again was not asked");
            // Pay: the silver changes hands, the walk goes on, and the pass holds for later walks too.
            int paid = Tolls.StatPaid, worth = Tolls.StatWorth;
            var random = RandState();
            Click("c14", 0);
            Expect("c14", RandState() == random, "paying drew a random number");
            Expect("c14", SilverOf(car) == 1000 - price && Mathf.Abs(camp.silver - price) < 0.01f, $"paid {price}: the caravan has {SilverOf(car)} of 1000, the camp {camp.silver}");
            Expect("c14", Tolls.StatPaid == paid + 1 && Tolls.StatWorth == worth + price, $"payments counted {paid} -> {Tolls.StatPaid}, worth {worth} -> {Tolls.StatWorth}");
            Expect("c14", car.pather.MovingNow && car.pather.nextTile == x.cross && !Asked(camp), "a caravan that paid does not walk on, or was asked again on the same walk");
            car.pather.StopDead();
            Camps.Step(camp, Now);
            WalkIn("c14", x, car);
            Expect("c14", !Asked(camp), "a caravan that paid was asked again on a later walk");
            // Each caravan pays for itself; the fight is the attack the camp's command makes.
            Caravan second = Travellers(x, edge, 1, silver: 1000);
            WalkIn("c14", x, second);
            Expect("c14", Asked(camp), "a second caravan went in on the first one's pass");
            Interception.TestNoMap = true;
            int attacks = Camps.StatAttacks, fought = Tolls.StatFought;
            Click("c14", 1);
            Expect("c14", Camps.StatAttacks == attacks + 1 && camp.campEngagedTick >= 0 && Tolls.StatFought == fought + 1, $"the fight: attacks {attacks} -> {Camps.StatAttacks}, engaged {camp.campEngagedTick}");
            Expect("c14", !Asked(camp), "a camp in a fight asked a caravan");
            camp.campEngagedTick = -1;
            Expect("c14", Camps.StartAttack(car, camp) && !Tolls.HasPass(camp, car), "a caravan that attacked the camp kept its pass");
            camp.campEngagedTick = -1;
            Interception.TestNoMap = false;
            CloseQuestions();
            // A fight that cannot be set up is a turn back, never a free way in.
            car.pather.StopDead();
            Expect("c14", second.pather.Moving && Asked(camp), "the second caravan was not asked after the fight");
            Sieges.TestEventPending = true;
            Click("c14", 1);
            Sieges.TestEventPending = false;
            Expect("c14", !second.pather.Moving && camp.campEngagedTick < 0, "a fight that could not be set up let the caravan walk in");
            // The camp goes while the question is open: paying costs nothing.
            WalkIn("c14", x, second);
            Expect("c14", Asked(camp), "the second caravan was not asked again");
            int silver = SilverOf(second);
            camp.Destroy();
            Click("c14", 0);
            Expect("c14", SilverOf(second) == silver, "a caravan paid a camp that is gone");
        }

        private static void TollNotAsked(X x, PlanetTile edge, Difficulty difficulty)
        {
            WorldParty camp = Camp(x, x.cross, 100f);
            Caravan car = Travellers(x, edge, 1, silver: 1000);
            WalkIn("c14", x, car);
            difficulty.allowBigThreats = false;
            Expect("c14", !Asked(camp), "asked with major threats off");
            difficulty.allowBigThreats = true;
            Sieges.TestEventPending = true;
            Expect("c14", !Asked(camp), "asked while a long event waits");
            Sieges.TestEventPending = false;
            Expect("c14", Asked(camp), "the question that had to wait never came");
            CloseQuestions();
            float frequency = LivingWorldMod.Stored.banditCampFrequency;
            LivingWorldMod.Stored.banditCampFrequency = 0f;
            Expect("c14", !Asked(camp) && !camp.Camping, "asked with the camps switched off");
            LivingWorldMod.Stored.banditCampFrequency = frequency;
            if (!camp.Destroyed) camp.Destroy();
            // On the camp's own tile, walking out.
            camp = Camp(x, x.cross, 100f);
            car.pather.StopDead();
            car.Tile = x.cross;
            car.pather.StopDead();
            car.pather.StartPath(edge, null, repathImmediately: true);
            Expect("c14", car.pather.Moving && !Asked(camp), "a caravan that walks out of the camp was asked");
            car.pather.StopDead();
            car.Tile = edge; // the next camp needs its tile free
            car.pather.StopDead();
            camp.Destroy();
        }

        /// <summary>Too strong, or with nothing worth taking: let pass with one message, for that walk.</summary>
        private static void TollLetPass(X x, PlanetTile edge)
        {
            WorldParty camp = Camp(x, x.cross, 60f);
            Caravan strong = Travellers(x, edge, 2, silver: 1000);
            WalkIn("c14", x, strong);
            int letBy = Tolls.StatLetBy, packs = Tolls.StatPacks;
            Expect("c14", !Asked(camp) && Tolls.StatLetBy == letBy + 1 && Tolls.LastMessage == "LW_Toll_LetBy".Translate(Camps.Place(camp.Tile).Named("PLACE"), strong.Label.Named("CARAVAN")).Resolve(),
                $"two fighters before a camp of 60: let by {letBy} -> {Tolls.StatLetBy}, message {Tolls.LastMessage}");
            Camps.Step(camp, Now);
            Expect("c14", Tolls.StatLetBy == letBy + 1 && SilverOf(strong) == 1000 && strong.pather.Moving, "a strong caravan was told twice, paid or was held up");
            Expect("c14", Tolls.StatPacks == packs, "priced the packs of a strong caravan");
            Pawn leaving = strong.PawnsListForReading[1];
            strong.RemovePawn(leaving);
            x.caravans.Add(RoadChecks.MakeCaravan(edge, leaving));
            Expect("c14", Asked(camp), "one fighter kept the free passage of two after a split");
            CloseQuestions();
            strong.pather.StopDead();
            Caravan empty = Travellers(x, edge, 1);
            WalkIn("c14", x, empty);
            int nothing = Tolls.StatNothing;
            Expect("c14", !Asked(camp) && Tolls.StatNothing == nothing + 1 && empty.pather.Moving, $"a caravan with only its food: counted {nothing} -> {Tolls.StatNothing}");
            packs = Tolls.StatPacks;
            float left = empty.pather.nextTileCostLeft;
            empty.pather.nextTileCostLeft = 100f;
            Expect("c14", !Asked(camp) && Tolls.StatPacks == packs, "priced the same empty packs again");
            empty.pather.nextTileCostLeft = 0f;
            Expect("c14", !Asked(camp) && Tolls.StatPacks == packs + 1, "did not check the packs at the crossing");
            empty.pather.nextTileCostLeft = left;
            RoadChecks.Give(empty.PawnsListForReading[0], ThingDefOf.Silver, 500);
            Expect("c14", Asked(camp), "a caravan loaded with silver on the same walk still passed for empty");
            CloseQuestions();
            // The way home with silver is another walk.
            empty.pather.StopDead();
            Camps.Step(camp, Now);
            WalkIn("c14", x, empty);
            Expect("c14", Asked(camp), "a caravan that once had nothing walks free with 500 silver");
            CloseQuestions();
            camp.Destroy();
        }

        /// <summary>A camp nobody could see when the route was set asks nothing on that walk; the next order is given with the camp in sight.</summary>
        private static void TollUnderWay(X x, PlanetTile edge)
        {
            Caravan car = Travellers(x, edge, 1, silver: 1000);
            WalkIn("c14", x, car);
            WorldParty camp = Camp(x, x.cross, 100f);
            Expect("c14", !Asked(camp) && car.pather.Moving, "a caravan was asked by a camp that set up after its route was set");
            car.pather.StopDead();
            Camps.Step(camp, Now);
            WalkIn("c14", x, car);
            Expect("c14", Asked(camp), "a route set with the camp in sight was not asked");
            CloseQuestions();
            // A camp out of a save made before the toll: the same, from its first look on.
            camp.tollPasses = null;
            Expect("c14", !Asked(camp) && camp.tollPasses != null, "a camp of an old save asked a caravan already on its way");
            car.pather.StopDead();
            Camps.Step(camp, Now);
            WalkIn("c14", x, car);
            Expect("c14", Asked(camp), "a camp of an old save never asks");
            CloseQuestions();
            camp.Destroy();
        }

        /// <summary>Children, prisoners and people who cannot fight are no fighters; a caravan without any can still pay or turn back.</summary>
        private static void TollPeople(X x, PlanetTile edge)
        {
            WorldParty camp = Camp(x, x.cross, 60f);
            Caravan peaceful = Travellers(x, edge, 0, silver: 1000);
            Expect("c14", Tolls.Fighters(peaceful) == 0, "someone who cannot fight counts as a fighter");
            WalkIn("c14", x, peaceful);
            Expect("c14", Asked(camp), "a caravan with nobody to fight was not asked");
            if (Question() != null)
            {
                List<DiaOption> options = NodeOf(Question()).options;
                Expect("c14", !options[0].disabled && options[1].disabled && options[1].disabledReason == "LW_Camp_NoFighters".Translate().Resolve() && !options[2].disabled,
                    $"nobody can fight: pay {!options[0].disabled}, fight {!options[1].disabled} ({options[1].disabledReason}), back {!options[2].disabled}");
            }
            CloseQuestions();
            Caravan mixed = Travellers(x, edge, 1, silver: 1000);
            void Aboard(Pawn p)
            {
                mixed.AddPawn(p, addCarriedPawnToWorldPawnsIfAny: true);
                if (!p.IsWorldPawn()) Find.WorldPawns.PassToWorld(p);
            }
            Pawn prisoner = TestPeople.New(PawnKindDefOf.Colonist, x.pirate);
            prisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            Aboard(prisoner);
            Expect("c14", mixed.ContainsPawn(prisoner) && Tolls.Fighters(mixed) == 1, $"with a prisoner aboard {Tolls.Fighters(mixed)} fighters are counted, expected 1");
            if (ModsConfig.BiotechActive)
            {
                Pawn child = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false, developmentalStages: DevelopmentalStage.Child));
                Aboard(child);
                Expect("c14", mixed.ContainsPawn(child) && Tolls.Fighters(mixed) == 1, $"with a child aboard {Tolls.Fighters(mixed)} fighters are counted, expected 1");
            }
            else SkipNote($"{T}c14: SKIP (children: Biotech is off)");
            camp.Destroy();
        }

        private static Caravan resting;

        /// <summary>The game's night, for one caravan of a test.</summary>
        private static void Rest(Caravan __instance, ref bool __result) => __result |= __instance == resting;

        /// <summary>Who cannot walk is not asked until they can: a night's rest, a mental break, animals alone. Who is not in their right mind is no fighter.</summary>
        private static void TollHeldUp(X x, PlanetTile edge)
        {
            WorldParty camp = Camp(x, x.cross, 60f);
            Caravan car = Travellers(x, edge, 2, silver: 1000);
            Pawn one = car.PawnsListForReading[0], other = car.PawnsListForReading[1];
            WalkIn("c14", x, car);
            var probe = new Harmony(LivingWorldStartup.HarmonyId + ".c14");
            int asked = Tolls.StatStopped, letBy = Tolls.StatLetBy;
            resting = car;
            try
            {
                probe.Patch(AccessTools.PropertyGetter(typeof(Caravan), nameof(Caravan.NightResting)), postfix: new HarmonyMethod(typeof(CampChecks), nameof(Rest)));
                if (!car.NightResting || car.pather.MovingNow) throw new InvalidOperationException("precondition: the caravan does not rest");
                Camps.Step(camp, Now);
                Expect("c14", Tolls.StatStopped == asked && Tolls.StatLetBy == letBy && Question() == null && car.pather.Moving, "a caravan was met in its sleep");
            }
            finally
            {
                resting = null;
                probe.UnpatchAll(probe.Id);
            }
            // One of the two loses their mind: the other is alone against a camp two fighters would pass.
            Expect("c14", one.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.Wander_Sad, forced: true, forceWake: true) && Tolls.Fighters(car) == 1, $"with one of two in a mental break {Tolls.Fighters(car)} fighters are counted, expected 1");
            Expect("c14", Asked(camp), "a caravan with one of two people in a mental break was let pass as too strong");
            CloseQuestions();
            Expect("c14", other.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.Wander_Sad, forced: true, forceWake: true) && car.AllOwnersHaveMentalBreak && !Asked(camp), "a caravan that cannot go on for mental breaks was asked");
            Expect("c14", Camps.CannotAttack(car, camp) == "LW_Camp_NoFighters".Translate().Resolve()
                && !Camps.StartAttack(car, camp), "a caravan in mental breaks could attack the camp");
            one.MentalState?.RecoverFromState();
            other.MentalState?.RecoverFromState();
            Expect("c14", !Asked(camp) && Tolls.StatLetBy == letBy + 1, $"two people in their right mind again: let by {letBy} -> {Tolls.StatLetBy}, expected one more");
            CloseQuestions();
            Caravan herd = RoadChecks.MakeCaravan(edge, TestPeople.New(PawnKindDefOf.Muffalo, Faction.OfPlayer));
            x.caravans.Add(herd);
            herd.pather.StartPath(x.cross, null, repathImmediately: true);
            Expect("c14", Tolls.Fighters(herd) == 0 && !herd.pather.MovingNow && !Asked(camp), "a caravan of animals alone was asked");
            CloseQuestions();
            camp.Destroy();
        }

        /// <summary>Two camps side by side: each asks for itself, at its own edge, and a pass for one is none for the other.</summary>
        private static void TollTwoCamps(X x, PlanetTile edge)
        {
            var around = new List<PlanetTile>();
            x.cross.Layer.GetTileNeighbors(x.cross, around);
            List<PlanetTile> free = around.Select(n => new PlanetTile(n.tileId, x.cross.Layer)).Where(n => n != edge && Camps.TileOk(n)).ToList();
            if (free.Count == 0)
            {
                SkipNote($"{T}c14: SKIP (two camps side by side: no second free tile beside the camp's)");
                return;
            }
            PlanetTile beyond = free[0];
            WorldParty first = Camp(x, x.cross, 100f), second = Camp(x, beyond, 100f);
            Caravan car = Travellers(x, edge, 1, silver: 1000);
            WalkIn("c14", x, car);
            Expect("c14", !Asked(second) && Asked(first), "of two camps side by side the wrong one asked");
            Click("c14", 0);
            car.pather.StopDead();
            car.Tile = x.cross;
            car.pather.StopDead();
            car.pather.StartPath(beyond, null, repathImmediately: true);
            if (car.pather.nextTile != beyond) throw new InvalidOperationException($"precondition: the way from tile {x.cross.tileId} to the one beside it leads over {car.pather.nextTile}");
            Expect("c14", !Asked(first) && Asked(second), "the camp behind the first one did not ask for itself");
            int silver = SilverOf(car);
            Click("c14", 2);
            Expect("c14", !car.pather.Moving && car.Tile == x.cross && SilverOf(car) == silver && !Asked(first) && !Asked(second), "a caravan that turned back between two camps moved on, paid or was asked again");
            car.Tile = edge;
            car.pather.StopDead();
            first.Destroy();
            second.Destroy();
        }

        /// <summary>The same people as a new caravan on the tile, as after a map: the game empties and destroys the old one.</summary>
        private static Caravan FormedAnew(X x, Caravan old, PlanetTile at)
        {
            Pawn[] people = old.PawnsListForReading.ToArray();
            old.RemoveAllPawns();
            if (!old.Destroyed) old.Destroy();
            Caravan c = RoadChecks.MakeCaravan(at, people);
            x.caravans.Add(c);
            return c;
        }

        /// <summary>The pass goes with the people who paid: over a map, a split and a merge, while at least half the colony people have passes.</summary>
        private static void TollPaidPeople(X x, PlanetTile edge)
        {
            bool Stopped(WorldParty by, Caravan c)
            {
                c.pather.StopDead();
                Camps.Step(by, Now);
                WalkIn("c14", x, c);
                bool asked = Asked(by);
                CloseQuestions();
                c.pather.StopDead();
                return asked;
            }
            WorldParty camp = Camp(x, x.cross, 100f);
            Caravan car = Travellers(x, edge, 2, silver: 1000);
            Pawn one = car.PawnsListForReading[0], other = car.PawnsListForReading[1];
            RoadChecks.Give(other, ThingDefOf.Silver, 500);
            WalkIn("c14", x, car);
            Expect("c14", camp.tollPaid == null && Asked(camp), "two people with silver were not asked, or somebody counts as having paid before");
            Click("c14", 0);
            // Over a map.
            int id = car.ID;
            car = FormedAnew(x, car, edge);
            Expect("c14", car.ID != id && !Stopped(camp, car), "people who paid were asked again after a map");
            // Split: both parts pass.
            car.RemovePawn(other);
            Caravan part = RoadChecks.MakeCaravan(edge, other);
            x.caravans.Add(part);
            Expect("c14", SilverOf(part) >= 300 && SilverOf(car) >= 300 && !Stopped(camp, part) && !Stopped(camp, car), $"a part of a caravan that paid was asked again after the split (silver {SilverOf(car)} and {SilverOf(part)})");
            // Merged into a bigger caravan that did not pay, which keeps its own id; without the one who paid it is asked again.
            Caravan bigger = Travellers(x, edge, 2, silver: 1000);
            Expect("c14", Stopped(camp, bigger), "a caravan with nobody who paid was not asked");
            AccessTools.Method(typeof(CaravanMergeUtility), "MergeCaravans").Invoke(null, new object[] { new List<Caravan> { part, bigger } });
            Expect("c14", part.Destroyed && bigger.ContainsPawn(other) && Stopped(camp, bigger), "one pass covered three people");
            Expect("c14", Tolls.HasPaid(camp, new List<Pawn> { other, bigger.PawnsListForReading.First(p => p != other) }), "one pass failed to cover two people");
            bigger.RemovePawn(other);
            part = RoadChecks.MakeCaravan(edge, other);
            x.caravans.Add(part);
            Expect("c14", Stopped(camp, bigger) && !Stopped(camp, part), "the pass stayed with the caravan, not with the one who paid");
            // Whoever attacks has no pass any more, also as a new caravan; the others keep theirs.
            Interception.TestNoMap = true;
            Expect("c14", Camps.StartAttack(car, camp), "precondition: the attack was refused");
            Interception.TestNoMap = false;
            camp.campEngagedTick = -1;
            car = FormedAnew(x, car, edge);
            Expect("c14", car.ContainsPawn(one) && Stopped(camp, car) && !Stopped(camp, part), "somebody who attacked the camp kept the pass, or somebody else lost it");
            // The band sets up its next camp: nobody has paid there.
            Tolls.CampSetUp(camp);
            Expect("c14", Stopped(camp, part), "somebody who paid a camp passes the band's next one free");
            camp.Destroy();
        }

        /// <summary>c15: silver first, then goods; what is never taken; what is paid lies in the camp, and is won back or carried off once.</summary>
        private static void C15(X x)
        {
            Difficulty difficulty = Find.Storyteller.difficulty;
            bool bigThreats = difficulty.allowBigThreats;
            try
            {
                difficulty.allowBigThreats = true;
                Tolls.TestAnswer = Tolls.Answer.Ask;
                PlanetTile edge = Beside(x);
                TollTakes();
                TollChangedPacks(x, edge);
                TollGoods(x, edge);
                TollWonBack(x, edge);
                TollWholeWorth(x);
            }
            finally
            {
                difficulty.allowBigThreats = bigThreats;
            }
        }

        private static void TollTakes()
        {
            void Case(string name, ThingDef def, bool taken)
            {
                if (def == null)
                {
                    SkipNote($"{T}c15: SKIP ({name} is not in this game)");
                    return;
                }
                Thing t = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
                Expect("c15", Tolls.Takes(t) == taken, $"{def.defName} ({name}) is {(taken ? "not " : "")}taken");
                t.Destroy();
            }
            Case("cloth", ThingDefOf.Cloth, true);
            Case("plasteel", ThingDefOf.Plasteel, true);
            Case("flake", ThingDefOf.Flake, true);
            Case("a meal", ThingDefOf.MealSimple, false);
            Case("animal feed", ThingDefOf.Kibble, false);
            Case("medicine", ThingDefOf.MedicineIndustrial, false);
            Case("herbal medicine", ThingDefOf.MedicineHerbal, false);
            Case("luciferium", ThingDefOf.Luciferium, false);
            Case("a coat", DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_Parka"), false);
            Case("a rifle", DefDatabase<ThingDef>.GetNamedSilentFail("Gun_BoltActionRifle"), false);
            Case("an ovum", DefDatabase<ThingDef>.GetNamedSilentFail("HumanOvum"), false);
            Thing wanted = ThingMaker.MakeThing(ThingDefOf.Cloth);
            wanted.questTags = new List<string> { "test" };
            Expect("c15", !Tolls.Takes(wanted), "goods a quest waits for are taken");
            wanted.Destroy();
        }

        private static int CountOf(Caravan c, ThingDef def) => CaravanInventoryUtility.AllInventoryItems(c).Where(t => t.def == def).Sum(t => t.stackCount);

        private static void TollChangedPacks(X x, PlanetTile edge)
        {
            WorldParty camp = Camp(x, x.cross, 100f);
            Caravan car = Travellers(x, edge, 1);
            Pawn carrier = car.PawnsListForReading[0];
            RoadChecks.Give(carrier, ThingDefOf.GoJuice, 1);
            RoadChecks.Give(carrier, ThingDefOf.Plasteel, 10);
            WalkIn("c15", x, car);
            Expect("c15", Asked(camp) && Tolls.DemandOf(car, 100).goods.Any(g => g.Thing.def == ThingDefOf.GoJuice), "the first question did not ask for the dose");
            carrier.inventory.innerContainer.First(t => t.def == ThingDefOf.GoJuice).Destroy();
            int pieces = Tolls.DemandOf(car, 100).goods.Sum(g => g.Count);
            int paid = Tolls.StatPaid;
            Click("c15", 0);
            Expect("c15", CountOf(car, ThingDefOf.Plasteel) == 10 && Tolls.StatPaid == paid && !Tolls.HasPass(camp, car), "Pay took other goods or granted a pass after the dose was used");
            Expect("c15", Question() != null && NodeOf(Question()).text.Resolve().Contains(GenLabel.ThingLabel(ThingDefOf.Plasteel, null, pieces), StringComparison.OrdinalIgnoreCase),
                $"the camp did not ask again for {pieces} plasteel");
            Click("c15", 0);
            Expect("c15", CountOf(car, ThingDefOf.Plasteel) == 10 - pieces && Tolls.StatPaid == paid + 1, "the revised demand was not paid once");
            car.pather.StopDead();
            camp.Destroy();
        }

        private static void TollGoods(X x, PlanetTile edge)
        {
            float factor = Tuning.T.banditTollGoodsFactor;
            WorldParty camp = Camp(x, x.cross, 100f);
            Caravan car = Travellers(x, edge, 1, silver: 30);
            Pawn carrier = car.PawnsListForReading[0];
            RoadChecks.Give(carrier, ThingDefOf.Plasteel, 40);
            RoadChecks.Give(carrier, ThingDefOf.MedicineIndustrial, 5);
            float each = ThingDefOf.Plasteel.BaseMarketValue;
            int price = Tolls.Price(Tolls.Carried(car), 100);
            Tolls.Demand demand = Tolls.DemandOf(car, 100);
            float need = (price - 30) * factor;
            Expect("c15", price > 30 && demand.price == price && demand.silver == 30 && demand.goods.Count > 0 && demand.goods.All(g => g.Thing.def == ThingDefOf.Plasteel),
                $"asked {price}: {demand.silver} silver and {string.Join(", ", demand.goods.Select(g => g.Count + " " + g.Thing.def.defName))}");
            Expect("c15", demand.goodsWorth > need - each / 2f - 0.01f && demand.goodsWorth < need + each + 0.01f, $"for {price - 30} missing silver goods worth {demand.goodsWorth} are taken, expected {need}, half a piece less to one more");
            string warning = TollWarnings.Text(TollWarnings.Of(car), new List<WorldParty> { camp });
            Expect("c15", warning.Contains((factor - 1f).ToStringPercent()), "the toll estimate omits the extra cost of goods: " + warning);
            WalkIn("c15", x, car);
            Expect("c15", Asked(camp), "a caravan with goods and little silver was not asked");
            if (Question() == null) return;
            string text = NodeOf(Question()).text.Resolve();
            Expect("c15", text.Contains("all 30 silver") && text.Contains("worth about " + Mathf.RoundToInt(demand.goodsWorth)), "the question omits silver or goods value: " + text);
            int pieces = demand.goods.Sum(g => g.Count), chronicle = x.comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_TollPaid), renown = Legends.Renown(x.comp);
            Expect("c15", text.Contains(GenLabel.ThingLabel(ThingDefOf.Plasteel, null, pieces), StringComparison.OrdinalIgnoreCase), $"the question does not name the goods ({pieces} plasteel): {text}");
            int people = car.PawnsListForReading.Count, meals = CountOf(car, ThingDefOf.MealSimple), worn = carrier.apparel.WornApparelCount;
            int commodity = Commodities.Of(ThingDefOf.Plasteel).index;
            float units = camp.cargo[commodity], ledger = camp.CargoValue;
            Click("c15", 0);
            Expect("c15", SilverOf(car) == 0 && CountOf(car, ThingDefOf.Plasteel) == 40 - pieces, $"after paying: {SilverOf(car)} silver, {CountOf(car, ThingDefOf.Plasteel)} of 40 plasteel, {pieces} were asked");
            Expect("c15", car.PawnsListForReading.Count == people && CountOf(car, ThingDefOf.MealSimple) == meals && CountOf(car, ThingDefOf.MedicineIndustrial) == 5 && carrier.apparel.WornApparelCount == worn,
                "people, food, medicine or worn gear were taken");
            Expect("c15", Mathf.Abs(camp.CargoValue - ledger - demand.Worth) < 0.1f && camp.cargo[commodity] > units && Mathf.Abs(camp.silver - 30f) < 0.01f,
                $"the camp's ledger went from {ledger} to {camp.CargoValue}, paid {demand.Worth}; its silver {camp.silver}");
            Expect("c15", x.comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_TollPaid) == chronicle + 1 && Legends.Renown(x.comp) == renown, $"the chronicle has no line for the toll, or the colony's fame moved ({renown} -> {Legends.Renown(x.comp)})");
            Expect("c15", Camps.PlanLoot(camp).value <= demand.Worth + ledger + 0.1f, $"the camp would give {Camps.PlanLoot(camp).value} for {demand.Worth} paid and {ledger} of its own");
            camp.silver += 2f * Tuning.T.banditLootMax;
            Camps.LootPlan capped = Camps.PlanLoot(camp);
            Expect("c15", Mathf.Abs(capped.value - Tuning.T.banditLootMax - demand.Worth) < 0.1f && capped.units[commodity] == camp.cargo[commodity],
                $"the loot limit cut into the toll of {demand.Worth} in silver and goods, leaving {capped.value} in all");
            // Enough silver: no goods.
            Caravan rich = Travellers(x, edge, 1, silver: 800);
            RoadChecks.Give(rich.PawnsListForReading[0], ThingDefOf.Plasteel, 10);
            demand = Tolls.DemandOf(rich, 100);
            Expect("c15", demand.silver == demand.price && demand.goods.Count == 0, $"with silver enough the camp still takes {demand.goods.Count} kinds of goods");
            // Only food and medicine: nothing worth taking, however much it is worth.
            Caravan healers = Travellers(x, edge, 1);
            RoadChecks.Give(healers.PawnsListForReading[0], ThingDefOf.MedicineIndustrial, 20);
            RoadChecks.Give(healers.PawnsListForReading[0], ThingDefOf.Luciferium, 5);
            WalkIn("c15", x, healers);
            int nothing = Tolls.StatNothing;
            Expect("c15", !Asked(camp) && Tolls.StatNothing == nothing + 1 && CountOf(healers, ThingDefOf.MedicineIndustrial) == 20, "a caravan with only food and medicine was not let pass");
            if (ModsConfig.BiotechActive)
            {
                Caravan pair = Travellers(x, edge, 2);
                RoadChecks.Give(pair.PawnsListForReading[0], ThingDefOf.GoJuice, 1);
                Expect("c15", Tolls.DemandOf(pair, 100).goods.Count == 1, "the camp did not want go-juice before anyone needed it");
                pair.PawnsListForReading[1].genes.AddGene(DefDatabase<GeneDef>.GetNamed("ChemicalDependency_GoJuice"), xenogene: true);
                WalkIn("c15", x, pair);
                Expect("c15", Tolls.DemandOf(pair, 100).goods.Count == 0 && !Asked(camp) && CountOf(pair, ThingDefOf.GoJuice) == 1,
                    "the camp asked for a dose carried for another traveller");
                CloseQuestions();
            }
            else SkipNote($"{T}c15: SKIP (chemical dependency: Biotech is off)");
            camp.Destroy();
        }

        /// <summary>What was paid exists once: on the ground after an attack, or with the town's band that clears the camp.</summary>
        private static void TollWonBack(X x, PlanetTile edge)
        {
            int Paid(WorldParty to)
            {
                Caravan car = Travellers(x, edge, 1, silver: 1000);
                WalkIn("c15", x, car);
                Expect("c15", Asked(to), "the caravan was not asked");
                Click("c15", 0);
                car.pather.StopDead();
                return 1000 - SilverOf(car);
            }
            WorldParty camp = Camp(x, x.cross, 100f);
            int paid = Paid(camp);
            camp.silver = camp.tollSilver = 4 * Tolls.Price(10000f, 160);
            Expect("c15", camp.silver > Tuning.T.banditLootMax && Camps.PlanLoot(camp).silver == camp.silver, "four large payments were cut to the loot limit");
            camp.silver = camp.tollSilver = paid;
            IntVec3 spot = GenRadial.RadialCellsAround(x.map.Center, 12, true).First(c =>
                c.Standable(x.map) && !c.Fogged(x.map) && c.GetItemCount(x.map) == 0 && c.GetEdifice(x.map) == null);
            using (var drop = new PackedDrop(x.map, spot))
            {
                int start = drop.Silver;
                Camps.MoveLootToMap(camp, x.map, spot);
                Expect("c15", drop.Silver == start + 1 && camp.silver == paid - 1 && camp.tollSilver == paid - 1,
                    $"only one coin fit, but the map gained {drop.Silver - start} and the camp kept {camp.silver} of {paid}");
            }
            Thing stack = ThingMaker.MakeThing(ThingDefOf.Silver);
            GenSpawn.Spawn(stack, spot, x.map);
            x.things.Add(stack);
            int before = x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount);
            Camps.MoveLootToMap(camp, x.map, spot);
            int first = x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount) - before;
            Camps.MoveLootToMap(camp, x.map, spot);
            int second = x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount) - before;
            Expect("c15", paid >= 50 && stack.stackCount == paid && first == paid - 1 && second == first && camp.silver == 0f && camp.tollSilver == 0f,
                $"of {paid - 1} left to merge, {first} reached the map, {second} after another look, {camp.silver} stayed in the ledger");
            stack.Destroy();
            camp.Destroy();
            camp = Camp(x, x.cross, 40f);
            paid = Paid(camp);
            WorldParty clearer = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.npc, x.h.Settlement, null, x.cross);
            x.made.Add(clearer);
            clearer.mission = Camps.ClearCamp;
            clearer.strength = clearer.strengthPaid = 300f;
            clearer.Tile = x.cross;
            Camps.TestRoll = 0f;
            clearer.kind.Worker.ArrivedAtDestination(clearer);
            Expect("c15", paid >= 50 && Mathf.Abs(clearer.silver - paid) < 0.01f && camp.silver == 0f, $"a town's band cleared the camp: it carries {clearer.silver} of the {paid} paid, the camp kept {camp.silver}");
        }

        /// <summary>Loot is laid out in whole pieces of one kind for each kind of goods; what does not make a whole piece lies there as silver.</summary>
        private static void TollWholeWorth(X x)
        {
            foreach (CommodityDef c in Commodities.All)
                foreach (float worth in new[] { 9f, 137f, 1111f })
                {
                    var plan = new Camps.LootPlan { silver = 20, units = new float[Commodities.Count], value = 20f + worth };
                    plan.units[c.index] = worth / c.silverPerUnit;
                    var things = new List<Thing>();
                    Camps.LootPlan moved = Camps.PlaceLoot(plan, x.pirate, t => { things.Add(t); return t.stackCount; });
                    float made = TributeGoods.Plan(c, worth, KnowHow.Effective(x.pirate)).madeValue + things.Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount);
                    Expect("c15", made > plan.value - 1.01f && made < plan.value + 0.1f && Mathf.Abs(moved.silver + moved.units[c.index] * c.silverPerUnit - made) < 0.01f,
                        $"{c.defName} worth {worth} and 20 silver come back as {made}: {string.Join(", ", things.Select(t => t.stackCount + " " + t.def.defName))}");
                    foreach (Thing t in things) t.Destroy();
                }
        }

        /// <summary>c16: the warning of an order, the camp's own lines and the question at the Send button, all with the numbers of the stop itself.</summary>
        private static void C16(X x)
        {
            Difficulty difficulty = Find.Storyteller.difficulty;
            bool bigThreats = difficulty.allowBigThreats, icons = Find.PlaySettings.showImportantExpandingIcons;
            try
            {
                difficulty.allowBigThreats = true;
                Find.PlaySettings.showImportantExpandingIcons = true;
                Tolls.TestAnswer = Tolls.Answer.Ask;
                for (int strength = 10; strength <= 300; strength += 10)
                {
                    int free = Tolls.FightersToPass(strength);
                    Expect("c16", Tolls.TooStrong(free, strength) && (free == 1 || !Tolls.TooStrong(free - 1, strength)), $"a camp of {strength} is said to let {free} fighters pass, the rule says otherwise");
                }
                PlanetTile edge = Beside(x);
                WarnedOrders(x, edge, difficulty);
                WarnedLeaving(x, edge);
                WarnedLines(x, edge, difficulty);
                WarnedSend(x);
            }
            finally
            {
                difficulty.allowBigThreats = bigThreats;
                Find.PlaySettings.showImportantExpandingIcons = icons;
                Find.WorldSelector.ClearSelection();
            }
        }

        /// <summary>How many warnings an order to walk there gives.</summary>
        private static int WarningsOf(Caravan c, PlanetTile goal)
        {
            int before = TollWarnings.StatWarned;
            c.pather.StartPath(goal, null, repathImmediately: true);
            return TollWarnings.StatWarned - before;
        }

        private static void WarnedOrders(X x, PlanetTile edge, Difficulty difficulty)
        {
            WorldParty camp = Camp(x, x.cross, 100f);
            Caravan car = Travellers(x, edge, 1, silver: 1000);
            string price = Tolls.Price(Tolls.Carried(car), 100).ToString();
            int first = WarningsOf(car, x.cross);
            string text = TollWarnings.LastWarning ?? "";
            Expect("c16", first == 1 && text.Contains(car.Label) && text.Contains(Camps.Place(camp.Tile)) && text.Contains(price), $"an order into the camp gave {first} warnings, expected one with the price {price}: {text}");
            Expect("c16", car.pather.Moving && WarningsOf(car, x.cross) == 0, "the same order given twice warned twice, or the warning held the caravan up");
            Expect("c16", Asked(camp) && NodeOf(Question()).text.Resolve().Contains(price), $"the camp does not ask the {price} silver of the warning");
            CloseQuestions();
            car.pather.StopDead();
            Expect("c16", WarningsOf(car, x.cross) == 1, "a new order after a stop gave no warning");
            // Who is not stopped is not warned.
            Expect("c16", Asked(camp), "the caravan was not asked");
            Click("c16", 0);
            car.pather.StopDead();
            Expect("c16", WarningsOf(car, x.cross) == 0, "a caravan that has paid was warned");
            car.pather.StopDead();
            Caravan strong = Travellers(x, edge, 4, silver: 1000), empty = Travellers(x, edge, 1), other = Travellers(x, edge, 1, silver: 1000);
            Expect("c16", WarningsOf(strong, x.cross) == 0 && WarningsOf(empty, x.cross) == 0, "a caravan too strong for the camp, or with nothing to take, was warned");
            strong.pather.StopDead();
            empty.pather.StopDead();
            // What the player cannot see is not told, and without major threats there is no toll.
            Find.PlaySettings.showImportantExpandingIcons = false;
            Expect("c16", WarningsOf(other, x.cross) == 0, "a warning told of a camp whose icon is hidden");
            Find.PlaySettings.showImportantExpandingIcons = true;
            other.pather.StopDead();
            difficulty.allowBigThreats = false;
            Expect("c16", WarningsOf(other, x.cross) == 0, "a warning came with major threats off");
            difficulty.allowBigThreats = true;
            other.pather.StopDead();
            other.Tile = x.cross;
            other.pather.StopDead();
            Expect("c16", WarningsOf(other, edge) == 0, "a caravan that walks out of the camp was warned");
            other.pather.StopDead();
            other.Tile = edge;
            other.pather.StopDead();
            int road = TollWarnings.StatWarned;
            TollWarnings.OrderedRoad(other, new List<int> { edge.tileId, x.cross.tileId });
            Expect("c16", TollWarnings.StatWarned == road + 1, "a road to build through the camp gave no warning");
            camp.Destroy();
            Expect("c16", WarningsOf(other, x.cross) == 0, "a warning told of a camp that is gone");
            other.pather.StopDead();
        }

        /// <summary>What was confirmed at the Send button is not told again when the caravan leaves: once, and not days later, when that packing was cancelled.</summary>
        private static void WarnedLeaving(X x, PlanetTile edge)
        {
            WorldParty camp = Camp(x, x.cross, 100f);
            Caravan car = Travellers(x, edge, 1, silver: 1000);
            WalkIn("c16", x, car);
            List<PlanetTile> way = TollWarnings.Ahead(car.pather.curPath, car.Tile);
            int Left(int? confirmed)
            {
                if (confirmed is int tick) TollWarnings.agreed[(camp.ID, car.pather.Destination)] = tick;
                int before = TollWarnings.StatWarned;
                TollWarnings.Ordered(car, way, leaving: true);
                return TollWarnings.StatWarned - before;
            }
            Expect("c16", Left(Now - GenDate.TicksPerDay) == 0, "a caravan that took a day to pack was warned again when it left");
            Expect("c16", Left(null) == 1, "one confirmation kept two caravans from being warned");
            Expect("c16", Left(Now - 3 * GenDate.TicksPerDay) == 1, "a confirmation of three days ago swallowed the warning");
            TollWarnings.agreed[(camp.ID, edge)] = Now - 2 * GenDate.TicksPerDay;
            TollWarnings.ConfirmPacking(new List<WorldParty> { camp }, x.cross);
            Expect("c16", !TollWarnings.agreed.ContainsKey((camp.ID, edge)) && TollWarnings.agreed.ContainsKey((camp.ID, x.cross)),
                "confirming a new route kept an expired confirmation or lost the new one");
            car.pather.StopDead();
            camp.Destroy();
            Expect("c16", !TollWarnings.agreed.ContainsKey((camp.ID, x.cross)), "a disbanded camp kept its confirmation");
        }

        private static void WarnedLines(X x, PlanetTile edge, Difficulty difficulty)
        {
            WorldParty camp = Camp(x, x.cross, 100f);
            Caravan car = Travellers(x, edge, 1, silver: 1000);
            TollWarnings.ResetStatics();
            string stops = "LW_Toll_Stops".Translate(4.Named("COUNT")).Resolve(), line = Camps.InspectLine(camp);
            Expect("c16", line.Contains(stops) && !line.Contains(car.Label), $"the camp's line with no caravan selected yet: {line}");
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(car, playSound: false);
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(camp, playSound: false);
            string quote = "LW_Toll_Quote".Translate(car.Label.Named("CARAVAN"), Tolls.DemandOf(car, 100).silver.Named("TOLL")).Resolve();
            line = Camps.InspectLine(camp);
            Expect("c16", line.Contains(stops) && line.Contains(quote), $"the camp's line for the caravan selected before it: {line}, expected: {quote}");
            if (Camps.Relevant(camp))
            {
                Sieges.ResetStatics();
                camp.campMsgTick = -1;
                Camps.Announce(camp, Now + 5 * GenDate.TicksPerDay);
                Expect("c16", Camps.LastMessage != null && Camps.LastMessage.Contains(stops) && Camps.LastMessage.Contains(quote), $"the camp's message says nothing of the toll: {Camps.LastMessage}");
            }
            else SkipNote($"{T}c16: SKIP (the camp's message: the fixture's tile is not near the colony)");
            // Asked for on every drawn frame: the line is kept for a moment, but another caravan has its own at once.
            line = Camps.InspectLine(camp);
            RoadChecks.Give(car.PawnsListForReading[0], ThingDefOf.Silver, 1000);
            string next = Camps.InspectLine(camp);
            Expect("c16", next == line, $"the camp's line was worked out again for the next frame: {next}");
            TollWarnings.drawnUntil = 0f;
            quote = "LW_Toll_Quote".Translate(car.Label.Named("CARAVAN"), Tolls.DemandOf(car, 100).silver.Named("TOLL")).Resolve();
            next = Camps.InspectLine(camp);
            Expect("c16", next != line && next.Contains(quote), $"the camp's line half a second later: {next}, expected: {quote}");
            Caravan empty = Travellers(x, edge, 1);
            Find.WorldSelector.Select(empty, playSound: false);
            next = Camps.InspectLine(camp);
            Expect("c16", next.Contains("LW_Toll_QuoteNothing".Translate(empty.Label.Named("CARAVAN")).Resolve()), $"the camp's line for another caravan selected: {next}");
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(car, playSound: false);
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(camp, playSound: false);
            camp.tollPaid = new List<int> { car.PawnsListForReading[0].thingIDNumber };
            TollWarnings.drawnUntil = 0f;
            line = Camps.InspectLine(camp);
            Expect("c16", line.Contains("LW_Toll_QuotePass".Translate(car.Label.Named("CARAVAN")).Resolve()), $"the camp's line for a caravan that has paid: {line}");
            difficulty.allowBigThreats = false;
            TollWarnings.drawnUntil = 0f;
            line = Camps.InspectLine(camp);
            difficulty.allowBigThreats = true;
            Expect("c16", !line.Contains(stops), $"the camp's line tells of a toll with major threats off: {line}");
            Find.WorldSelector.ClearSelection();
            camp.Destroy();
        }

        /// <summary>A language pack from before 0.21 has no word for "it": the price is told with the caravan's name, not with English in the middle of the sentence.</summary>
        private static void OlderWords(Dialog_FormCaravan dialog)
        {
            var words = LanguageDatabase.activeLanguage.keyedReplacements;
            var it = words["LW_Toll_It"];
            string name = "LW_Toll_Packing".Translate().Resolve(), told;
            words.Remove("LW_Toll_It");
            try { told = TollWarnings.SendQuestion(dialog, out _) ?? ""; }
            finally { words["LW_Toll_It"] = it; }
            Expect("c16", Regex.Matches(told, Regex.Escape(name), RegexOptions.IgnoreCase).Count >= 2, $"without a word for \"it\" the price does not name '{name}': {told}");
        }

        /// <summary>The real packing window, its own check behind the Send button, up to the question (nothing is sent).</summary>
        private static void WarnedSend(X x)
        {
            if (!Find.WorldReachability.CanReach(x.map.Tile, x.cross))
            {
                SkipNote($"{T}c16: SKIP (the packing window: no way from the colony to the camp's tile)");
                return;
            }
            WorldParty camp = Camp(x, x.cross, 100f);
            Pawn colonist = Colonist(x, fights: true);
            x.pawns.Add(colonist);
            foreach (Thing t in colonist.inventory.innerContainer.ToList())
                if (t.def != ThingDefOf.MealSimple) t.Destroy();
            var people = new TransferableOneWay();
            people.things.Add(colonist);
            people.AdjustTo(1);
            var coins = new TransferableOneWay();
            for (int i = 0; i < 2; i++)
            {
                Thing stack = ThingMaker.MakeThing(ThingDefOf.Silver);
                stack.stackCount = 500;
                x.things.Add(stack);
                coins.things.Add(stack);
            }
            coins.AdjustTo(700);
            var dialog = new Dialog_FormCaravan(x.map) { transferables = new List<TransferableOneWay> { people, coins } };
            CaravanPackingAdvice.DestinationTile(dialog) = x.cross;
            AccessTools.Field(typeof(Dialog_FormCaravan), "startingTile").SetValue(dialog, CaravanExitMapUtility.BestExitTileToGoTo(x.cross, x.map));
            TollWarnings.Travellers who = TollWarnings.Of(dialog);
            float meals = colonist.inventory.innerContainer.Sum(t => t.MarketValue * t.stackCount);
            Expect("c16", who.people.Count == 1 && who.packs.Where(t => t.Thing.def == ThingDefOf.Silver).Sum(t => t.Count) == 700 && Mathf.Abs(Tolls.Carried(who.packs) - 700f - meals) < 0.1f,
                $"packed are {who.people.Count} people and {Tolls.Carried(who.packs)} in value, expected 1 and 700 silver with food worth {meals}");
            // The whole sentence: the camp's place is the first stop's.
            string warning = TollWarnings.SendQuestion(dialog, out List<WorldParty> met) == null ? "no warning"
                : "LW_Toll_Warn".Translate("LW_Toll_Packing".Translate().Resolve().Named("CARAVAN"), Camps.Place(met[0].Tile).Named("PLACE")).Resolve().CapitalizeFirst();
            OlderWords(dialog);
            int warned = TollWarnings.StatWarned;
            bool sent = (bool)AccessTools.Method(typeof(Dialog_FormCaravan), "TryFormAndSendCaravan").Invoke(dialog, null);
            Dialog_MessageBox box = Find.WindowStack.WindowOfType<Dialog_MessageBox>();
            string text = box?.text.Resolve() ?? "";
            if (box != null) Find.WindowStack.TryRemove(box, doCloseSound: false);
            Expect("c16", !sent && TollWarnings.StatWarned == warned + 1 && text.Contains(warning) && text.Contains("CaravanAreYouSure".Translate().Resolve()),
                $"a caravan packed for a way through the camp: sent {sent}, warnings {TollWarnings.StatWarned - warned}, question: {text}");
            if (Camps.Camped().Count() == 1) Expect("c16", text.Contains(Tolls.Price(Tolls.Carried(who.packs), 100).ToString()), $"the question does not name the price {Tolls.Price(Tolls.Carried(who.packs), 100)}: {text}");
            var reform = new Dialog_FormCaravan(x.map, reform: true) { transferables = new List<TransferableOneWay> { people, coins } };
            Expect("c16", TollWarnings.SendQuestion(reform, out _) == null, "reforming without a destination gave a toll warning");
            CaravanPackingAdvice.DestinationTile(reform) = x.cross;
            var send = AccessTools.Method(typeof(Dialog_FormCaravan), "TryReformCaravan");
            warned = TollWarnings.StatWarned;
            // Never run an unpatched reform on the colony map.
            if (Harmony.GetPatchInfo(send)?.Prefixes.Any(p => p.owner == LivingWorldStartup.HarmonyId) == true && TollWarnings.SendQuestion(reform, out _) != null)
            {
                bool left = (bool)send.Invoke(reform, null);
                box = Find.WindowStack.WindowOfType<Dialog_MessageBox>();
                Expect("c16", !left && box != null && TollWarnings.StatWarned == warned + 1 && reform.transferables.Contains(people),
                    "reforming did not ask about the toll before unpacking the list");
                if (box != null) Find.WindowStack.TryRemove(box, doCloseSound: false);
            }
            else Expect("c16", false, "the reform button lacks the toll check for a chosen route");
            camp.tollPaid = new List<int> { colonist.thingIDNumber };
            TollWarnings.SendQuestion(dialog, out List<WorldParty> paid);
            Expect("c16", !paid.Contains(camp), "somebody who paid the camp is packed, and the question still tells of its toll");
            camp.Destroy();
            string question = TollWarnings.SendQuestion(dialog, out List<WorldParty> stops);
            Expect("c16", question == null || !stops.Contains(camp), $"a question told of a camp that is gone: {question}");
        }
    }
}
