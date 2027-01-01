using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Plan "taken": a kidnapped colonist is held in the town the raid came from, can be bought free for a price that stays, and is one of its people after a day that was named twice.</summary>
    internal static class TakenChecks
    {
        private static readonly List<string> problems = new();
        private static int cases;
        /// <summary>The case that runs, named in every message.</summary>
        private static string running;
        private static bool reloaded;
        private static string saved;
        /// <summary>Everybody a case made, taken out of the game after it.</summary>
        private static readonly List<Pawn> people = new();
        private static HashSet<WorldParty> partiesBefore;
        private static int chronicleBefore;
        /// <summary>What a case changed between a people and the colony, put back after it.</summary>
        private static readonly List<(FactionRelation relation, FactionRelationKind kind, int goodwill)> relations = new();

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static Map Home => Neighbourhood.Home ?? throw new InvalidOperationException("no colony map");

        internal static void Register()
        {
            if (AutoTest.Plan == "takenremoval") AutoTest.Checks.Add(RemovalSaves);
            if (AutoTest.Plan != "taken") return;
            AutoTest.OnBegin.Add(Begin);
            AutoTest.BeforeSave.Insert(0, () => Case("before the save", Stage, clear: false)); // first: a check of the history marks the world as failed just before the save
            AutoTest.AfterReload.Add(() => Case("reload", Reloaded));
            AutoTest.Checks.Add(Finish);
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add($"taken {running}: {message}");
        }

        private static void Case(string name, Action body, bool clear = true)
        {
            cases++;
            running = name;
            partiesBefore = WorldParty.All.ToHashSet();
            chronicleBefore = Comp.chronicle.entries.LastOrDefault()?.id ?? -1;
            try { body(); }
            catch (Exception e) { problems.Add($"taken {name}: {e.GetType().Name}: {e.Message}"); }
            if (!clear) return;
            try { Clear(); }
            catch (Exception e) { problems.Add($"taken {name}, clean-up: {e.GetType().Name}: {e.Message}"); }
        }

        private static void Begin()
        {
            Case("held in the raid's town", HeldInTown);
            Case("without a town", WithoutTown);
            Case("a world without a history", HistoryFailed);
            Case("a quest's lodger", () => QuestPerson(lodger: true));
            Case("a colonist a quest needs", () => QuestPerson(lodger: false));
            Case("release refused", ReleaseRefused);
            Case("home by the game's ransom", HomeByGame);
            Case("home by another way", () => HomeByOthers(caravan: false, _ => Look));
            Case("home by another way, the old letter is answered", () => HomeByOthers(caravan: false, Answer));
            Case("home by another way, the game rolls first", () => HomeByOthers(caravan: false, Roll));
            Case("in a caravan by another way", () => HomeByOthers(caravan: true, _ => Look));
            Case("in a caravan by another way, the old letter is answered", () => HomeByOthers(caravan: true, Answer));
            Case("dead at home after another way", DeadAtHome);
            Case("home by another way without a record", HomeWithoutRecord);
            Case("home by another way and taken again", TakenAgain);
            Case("on the way by another way", OnTheWay);
            Case("on the way, the game rolls", RollOnTheWay);
            Case("on the way, the game's own demand is accepted", DemandOnTheWay);
            Case("handed over on the way home", HandedOver);
            Case("aboard the colony's gravship", AboardGravship);
            Case("a former slave, arrested on the way home", ArrestedSlave);
            Case("removal just after a return", RemovalOnReturn);
            Case("taken twice", Twice);
            Case("dies as a captive", Dies);
            Case("the town falls to an enemy", FallsToEnemy);
            Case("the town falls to a friend", FallsToFriend);
            Case("the captors' last town falls", () => LastTownFalls(left: false));
            Case("the captors have only a settlement out of the simulation left", () => LastTownFalls(left: true));
            Case("inactive town", InactiveTown);
            Case("peace", Peace);
            Case("peace before the next check", PeaceBeforePayment);
            Case("the defence falls", DefenceFalls);
            Case("a slave and a known person", SlaveAndFigure);
            Case("a baby", Baby);
            Case("known people of a town", Former);
            Case("a parent at the figure cap", JoinedParent);
            Case("the town names its price", Priced);
            Case("ransomed, home by pod", () => Ransomed(f => f.def.techLevel >= TechLevel.Industrial));
            Case("ransomed, home on foot", () => Ransomed(f => f.def.techLevel < TechLevel.Industrial));
            Case("ransomed from the open matter", RansomedFromMatter);
            Case("silver moved during the return", ShortPayment);
            Case("not enough silver", NoSilver);
            Case("no way home", NoWay);
            Case("a ship on another people's town", LandedOnTown);
            Case("the silver of a second home", SecondHome);
            Case("the days without a home", DaysWithoutHome);
            Case("free without a home", () => FreeWithoutHome(prepare: false));
            Case("removal while free without a home", () => FreeWithoutHome(prepare: true));
            Case("the game's demand after release", GameDemand);
            Case("the game's ransom was paid first", GamePaidFirst);
            Case("last word and term", Term);
            Case("nobody looked for a year", Unheard);
            Case("the game's dice", Dice);
            Case("home during the roll", HomeDuringRoll);
            Case("taken elsewhere during the roll", TransferDuringRoll);
            Case("the dice were quicker", DiceQuicker);
            Case("silent hook", SilentHook);
            Case("the town is razed", Razed); // last: it takes a town from the world
        }

        private static IEnumerable<string> Finish()
        {
            running = "reload";
            Expect(reloaded, "the reload case did not run");
            Case("removal", Removal);
            Case("removal after the wait", RemovalAfterWait);
            Log.Message($"[LivingWorld:test] taken: {cases} cases, {problems.Count} problems");
            return problems;
        }

        // ---- fixtures ----

        private static void Day() => Taken.DailyCheck(Comp);

        private static void Clear()
        {
            foreach (Pawn p in people)
            {
                foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                    if (f.kidnapped.KidnappedPawnsListForReading.Contains(p)) f.kidnapped.RemoveKidnappedPawn(p);
                if (p.Discarded) continue;
                if (p.SpawnedParentOrMe is Skyfaller pod) pod.Destroy();
                p.Corpse?.Destroy();
                if (!p.Destroyed) p.Destroy();
                if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
                if (!p.Discarded) p.Discard(silentlyRemoveReferences: true);
            }
            people.Clear();
            Comp.lw_taken = null;
            Comp.lw_removalWaits = null;
            for (int i = relations.Count - 1; i >= 0; i--)
                (relations[i].relation.kind, relations[i].relation.baseGoodwill) = (relations[i].kind, relations[i].goodwill);
            relations.Clear();
            foreach (Letter l in Find.LetterStack.LettersListForReading.ToList())
                if (l is ChoiceLetter_TakenRansom) Find.LetterStack.RemoveLetter(l);
            foreach (WorldParty p in WorldParty.All.ToList())
                if (!partiesBefore.Contains(p) && !p.Destroyed) p.Disband();
        }

        private static void Relate(Faction f, FactionRelationKind kind, int goodwill)
        {
            foreach (FactionRelation relation in new[] { f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(f) })
            {
                relations.Add((relation, relation.kind, relation.baseGoodwill));
                (relation.kind, relation.baseGoodwill) = (kind, goodwill);
            }
            foreach (Map map in Find.Maps) map.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, f);
        }

        /// <summary>The town farthest from the colony, of an enemy with as many: a record of the nearest one is then seen to be wrong.</summary>
        private static Settlement Town(int towns = 1, Predicate<Faction> of = null)
        {
            FactionState fs = Comp.factionStates.Where(s => s.faction is { defeated: false, IsPlayer: false } && of?.Invoke(s.faction) != false && s.settlements.Count(t => WorldParty.Owned(t.Settlement, s.faction)) >= towns)
                .OrderBy(s => s.faction.HostileTo(Faction.OfPlayer) ? 0 : 1).FirstOrDefault() ?? throw new InvalidOperationException($"no people with {towns} towns");
            if (!fs.faction.HostileTo(Faction.OfPlayer)) Relate(fs.faction, FactionRelationKind.Hostile, -100);
            return fs.settlements.Select(t => t.Settlement).Where(t => WorldParty.Owned(t, fs.faction)).OrderByDescending(t => Find.WorldGrid.ApproxDistanceInTiles(t.Tile, Home.Tile)).First();
        }

        private static Pawn Spawn(PawnKindDef kind, Faction faction)
        {
            Pawn p = TestPeople.New(kind, faction);
            people.Add(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            return p;
        }

        private static Pawn Colonist() => Spawn(PawnKindDefOf.Colonist, Faction.OfPlayer);

        private static Pawn Raider(Faction foe) => Spawn(foe.def.basicMemberKind ?? foe.RandomPawnKind(), foe);

        /// <summary>The carrier walks off the map with the victim in its arms, as in play.</summary>
        private static void WalkOff(Pawn carrier, Pawn victim)
        {
            victim.DeSpawn();
            carrier.carryTracker.DestroyCarriedThing(); // a raider can hold a dose they are about to take
            if (!carrier.carryTracker.innerContainer.TryAdd(victim)) throw new InvalidOperationException($"the carrier did not take the victim up: hands {carrier.carryTracker.CarriedThing}, spawned {carrier.Spawned}, dead {carrier.Dead}, victim held by {victim.ParentHolder}, spawned {victim.Spawned}, dead {victim.Dead}");
            carrier.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
            if (carrier.Faction?.kidnapped.KidnappedPawnsListForReading.Contains(victim) != true) throw new InvalidOperationException("the game did not count it as a kidnapping: the case proves nothing");
        }

        /// <summary>A raid of one from this town carries the victim off. The carrier is the last of the group, so the group is gone before the kidnapping.</summary>
        private static Pawn CarryOff(Settlement town, Pawn victim = null)
        {
            victim ??= Colonist();
            Faction foe = town.Faction;
            Pawn raider = Raider(foe);
            IncidentContext before = Bridge.Scope;
            Bridge.Scope = new IncidentContext
            {
                id = Comp.NextId(), kind = ContextKind.Raid, originId = town.ID, originName = town.Label, factionId = foe.loadID,
                createdTicks = Find.TickManager.TicksGame, mapLabel = Home.Parent.Label,
            };
            try { LordMaker.MakeNewLord(foe, new LordJob_AssaultColony(foe), Home, new List<Pawn> { raider }); }
            finally { Bridge.Scope = before; }
            WalkOff(raider, victim);
            return victim;
        }

        private static List<string> Messages(Action run)
        {
            Verse.Messages.Clear(); // the game takes no message that already stands on the screen with the same words
            var before = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            run();
            return Find.Archive.ArchivablesListForReading.Where(a => !before.Contains(a)).OfType<Message>().Select(m => m.text).ToList();
        }

        private static string Text(string key, Pawn p, Settlement town, Faction people) =>
            key.Translate(p.Named("PAWN"), town.Label.Named("TOWN"), people.Name.Named("FACTION")).Resolve();

        /// <summary>Only those of this case: two colonists can have the same name.</summary>
        private static int Entries(ChronicleEventDef def, Pawn p) => Comp.chronicle.entries.Count(e => e.id > chronicleBefore && e.def == def && e.text.Contains(p.Name.ToStringFull));

        /// <summary>The game still has them: on the captors' list and among the world's pawns, one of the colony.</summary>
        private static bool Kept(Pawn p, Faction captor) =>
            captor.kidnapped.KidnappedPawnsListForReading.Count(k => k == p) == 1 && Find.WorldPawns.Contains(p) && p.Faction == Faction.OfPlayer && !p.Dead;

        private static List<Matter> Rows(Pawn p) => OpenMatters.Build(Find.TickManager.TicksGame).FindAll(m => m.kind == MatterKind.Taken && m.sortId == p.thingIDNumber);

        // ---- held ----

        private static void HeldInTown()
        {
            Settlement town = Town(2);
            Faction foe = town.Faction;
            Expect(Bridge.NearestSettlement(foe, Home.Tile) != town, "the town of the raid is the nearest one: the case cannot tell them apart");
            Pawn p = Colonist();
            int renown = Legends.Renown(Comp);
            List<string> told = Messages(() => CarryOff(town, p));
            TakenRecord r = Taken.Of(p);
            Expect(Comp.lw_taken?.Count == 1 && r != null, $"{Comp.lw_taken?.Count ?? 0} records, not one");
            Expect(r?.townId == town.ID && r.factionId == foe.loadID && r.townName == town.Label, $"held in {r?.townName ?? "no town"}, not in {town.Label}");
            Expect(Kept(p, foe), "the game does not have them on its list, among the world's pawns and as one of the colony");
            string now = Text("LW_Taken_Now", p, town, foe);
            Expect(told.Count(t => t == now) == 1 && now.Contains(town.Label) && !now.Contains("{"), $"not told once, \"{now}\": " + string.Join(" | ", told));
            Expect(Entries(LWChronicleDefOf.LW_ColonistTaken, p) == 1, "the Chronicle does not tell of it once");
            Expect(Legends.Renown(Comp) <= renown + 2, "the colony is famed for losing a colonist"); // the end of the raid counts, as before
            Expect(!LWChronicleDefOf.LW_ColonistRansomed.renown && !LWChronicleDefOf.LW_ColonistStayed.renown, "the colony is famed for a ransom, or for not paying one");
            List<Matter> rows = Rows(p);
            Expect(rows.Count == 1 && rows[0].what.IndexOf(p.LabelShort, StringComparison.OrdinalIgnoreCase) >= 0 && rows[0].what.Contains(town.Label) && rows[0].target.WorldObject == town, "no open matter names the captive and leads to the town");
            string line = Taken.TownLine(town.GetComponent<CompSettlementLife>()) ?? "";
            Expect(line.Contains(p.LabelShort) && town.GetInspectString().Contains(line), "the town does not say who is held there: " + line);
            Expect(TownTale.Sections(Comp, TownStory.Read(Comp, town.Tile)).Exists(s => s.lines.Exists(l => l.text == line)), "the town's page does not say who is held there");
            told = Messages(Day);
            Expect(Taken.Of(p) == r && !told.Contains(now), "a day later the record is gone, or it is told again");
        }

        /// <summary>No raid of a town: the game's own kidnapping, and nothing beside it.</summary>
        private static void WithoutTown()
        {
            Settlement town = Town();
            Faction foe = town.Faction;
            void None(string how, Pawn p, Faction captor)
            {
                Expect(Comp.lw_taken == null && Rows(p).Count == 0, $"{how}: there is a record");
                Expect(Kept(p, captor), $"{how}: the game does not have them");
            }

            Pawn direct = Colonist();
            foe.kidnapped.Kidnap(direct, Raider(foe));
            None("a raider of no group", direct, foe);
            Pawn alone = Colonist();
            foe.kidnapped.Kidnap(alone, null);
            None("no carrier", alone, foe);
            Pawn stray = Colonist();
            WalkOff(Raider(foe), stray);
            None("a carrier of no group", stray, foe);
            if (Faction.OfInsects is not { } insects) return;
            Pawn eaten = Colonist();
            Pawn insect = Spawn(PawnKindDefOf.Megascarab, insects);
            LordMaker.MakeNewLord(insects, new LordJob_AssaultColony(insects), Home, new List<Pawn> { insect });
            insects.kidnapped.Kidnap(eaten, insect);
            None("insects", eaten, insects);
        }

        /// <summary>No day is counted in a world whose history failed: no record, and the game's dice are thrown for everyone.</summary>
        private static void HistoryFailed()
        {
            Settlement town = Town();
            CarryOff(town);
            bool failed = Comp.historyFailed;
            try
            {
                Comp.historyFailed = true;
                Expect(Taken.KeepOffRoll(town.Faction.kidnapped) == null, "a captive is kept off the dice for good");
                Pawn later = CarryOff(town);
                Expect(Taken.Of(later) == null && Kept(later, town.Faction), "a price is promised that no day will bring");
            }
            finally { Comp.historyFailed = failed; }
        }

        /// <summary>A lodger is the quest's own matter. A colonist whom a quest only needs, for a ceremony say, is held like any other.</summary>
        private static void QuestPerson(bool lodger)
        {
            Settlement town = Town();
            Pawn p = Colonist();
            var quest = new Quest { id = Find.UniqueIDsManager.GetNextQuestID(), appearanceTick = Find.TickManager.TicksGame };
            if (lodger)
                quest.AddPart(new QuestPart_ExtraFaction { affectedPawns = new List<Pawn> { p }, extraFaction = new ExtraFaction(Other(town.Faction, hostile: false), ExtraFactionType.HomeFaction) });
            else quest.AddPart(new QuestPart_ReservePawns { pawns = new List<Pawn> { p } });
            Find.QuestManager.Add(quest);
            quest.SetInitiallyAccepted();
            try
            {
                if (p.IsQuestLodger() != lodger || !lodger && !Invitations.QuestReserved(p)) throw new InvalidOperationException("the quest does not have them as it should: the case proves nothing");
                CarryOff(town, p);
                Expect(Taken.Of(p) == null == lodger, lodger ? "a quest's lodger has a record beside the quest" : "a colonist whom a quest needs has no record");
                Expect(Kept(p, town.Faction), "the game does not have them");
            }
            finally { Find.QuestManager.Remove(quest); }
        }

        // ---- the ends ----

        private static bool SkipCall() => false;

        private static void ReleaseRefused()
        {
            Settlement town = Town();
            TakenRecord r = Asked(town);
            int silver = Silver(r.price);
            Other(town.Faction, hostile: true).kidnapped.RemoveKidnappedPawn(r.pawn);
            StillAsked(r, town, silver);
            var harmony = new Harmony("LivingWorld.Testing.ReleaseRefused");
            var target = AccessTools.Method(typeof(KidnappedPawnsTracker), nameof(KidnappedPawnsTracker.RemoveKidnappedPawn));
            var stop = AccessTools.Method(typeof(TakenChecks), nameof(SkipCall));
            try
            {
                harmony.Patch(target, prefix: new HarmonyMethod(stop));
                town.Faction.kidnapped.RemoveKidnappedPawn(r.pawn);
                StillAsked(r, town, silver);
                Expect(Taken.TryPay(r.pawn, r.sinceTick) == OfferResult.Retry, "the colony paid despite the refusal");
                StillAsked(r, town, silver);
            }
            finally { harmony.Unpatch(target, stop); }
        }

        private static void HomeByGame()
        {
            Settlement town = Town();
            Pawn p = CarryOff(town);
            town.Faction.kidnapped.RemoveKidnappedPawn(p);
            Expect(Comp.lw_taken == null && Rows(p).Count == 0 && Taken.TownLine(town.GetComponent<CompSettlementLife>()) == null, "the game let them go and they are still held");
            Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            p.Kill(null);
            List<string> told = Messages(Day);
            Expect(!told.Contains(Text("LW_Taken_Died", p, town, town.Faction)), "who died at home is said to have died a captive");
        }

        /// <summary>What another mod does that knows nothing of the captors' list: out of the world, and there they stand.</summary>
        private static void Return(Pawn p, Map map = null)
        {
            map ??= Home;
            Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 20), map);
        }

        /// <summary>The choice to pay as an open window has it from before the return.</summary>
        private static Action Answer(TakenRecord r) => Option(LetterOf(r.pawn), "LW_Taken_Pay".Translate(r.price).Resolve()).action;

        /// <summary>The game's dice for the captors, thrown until whoever they are thrown for has joined them.</summary>
        private static Action Roll(TakenRecord r) => () =>
        {
            KidnappedPawnsTracker captors = Comp.FactionById(r.factionId).kidnapped;
            int now = Find.TickManager.TicksGame;
            Rand.PushState(now);
            try
            {
                Find.TickManager.DebugSetTicksGame((now / Taken.RollInterval + 1) * Taken.RollInterval);
                for (int i = 0; i < 5000; i++) captors.KidnappedPawnsTrackerTick();
            }
            finally
            {
                Find.TickManager.DebugSetTicksGame(now);
                Rand.PopState();
            }
        };

        private static bool Shown(Pawn p, Settlement town) =>
            Rows(p).Count > 0 || Taken.TownLine(town.GetComponent<CompSettlementLife>())?.Contains(p.LabelShort) == true;

        /// <summary>No claim on them is left: no record, letter or open matter, and no captors who list them.</summary>
        private static void NoClaim(Pawn p, Settlement town) => Expect(Taken.Of(p) == null && LetterOf(p) == null && !Shown(p, town) && !PawnUtility.IsKidnappedPawn(p),
            $"a claim is left: record {Taken.Of(p) != null}, letter {LetterOf(p) != null}, shown {Shown(p, town)}, listed {PawnUtility.IsKidnappedPawn(p)}");

        /// <summary>The letter is open when another mod brings the captive home. Whatever comes <paramref name="next"/>, the claim is over, unpaid and unsaid, and the other captive's goes on.</summary>
        private static void HomeByOthers(bool caravan, Func<TakenRecord, Action> next)
        {
            Settlement town = Town();
            Faction foe = town.Faction;
            TakenRecord r = Asked(town), stays = Asked(town);
            Pawn p = r.pawn;
            int silver = Silver(r.price), goodwill = foe.PlayerGoodwill;
            float treasury = Comp.StateFor(foe).treasury;
            Action then = next(r), answer = Answer(r);
            Caravan with = null;
            try
            {
                if (caravan) with = RoadChecks.MakeCaravan(Home.Tile, p);
                else Return(p);
                bool There() => p is { Dead: false } && p.Faction == Faction.OfPlayer && (caravan ? p.GetCaravan() == with : p.Spawned && p.Map == Home);
                if (!There() || !PawnUtility.IsKidnappedPawn(p)) throw new InvalidOperationException("not back, or not on the captors' list: the case proves nothing");
                Expect(!Shown(p, town) && LetterOf(p).Choices.Count() == 1, "who is back is shown as held, or can still be paid for");
                List<string> told = Messages(() => { then(); Look(); });
                NoClaim(p, town);
                r.end = Find.TickManager.TicksGame;
                r.told = TakenTold.LastWord;
                told.AddRange(Messages(() => { answer(); Day(); Look(); Roll(r)(); }));
                NoClaim(p, town);
                Expect(told.Count == 0, "something is told: " + string.Join(" | ", told));
                Expect(There(), $"not simply back: {p.Faction?.Name ?? "of nobody"}, at {p.ParentHolder}");
                Expect(Demands.ColonySilver(Home) == silver && foe.PlayerGoodwill == goodwill && Mathf.Abs(Comp.StateFor(foe).treasury - treasury) <= 0.01f, "silver or goodwill changed hands");
                StillAsked(stays, town, silver);
            }
            finally
            {
                if (with != null)
                {
                    with.RemoveAllPawns();
                    if (!with.Destroyed) with.Destroy();
                }
            }
        }

        /// <summary>Back by another way and dead before anyone looked: at the next look the claim is over, and nobody says that they died a captive.</summary>
        private static void DeadAtHome()
        {
            Settlement town = Town();
            Pawn p = Asked(town).pawn;
            Return(p);
            p.Kill(null);
            if (p.Corpse == null) throw new InvalidOperationException("no body: the case proves nothing");
            List<string> told = Messages(Look);
            NoClaim(p, town);
            told.AddRange(Messages(Day));
            Expect(told.Count == 0, "something is told: " + string.Join(" | ", told));
        }

        /// <summary>The game alone holds them, or a save from before this lost the record: the captors' list is cleared all the same.</summary>
        private static void HomeWithoutRecord()
        {
            Settlement town = Town();
            Pawn p = Colonist(), stays = Colonist();
            foreach (Pawn c in new[] { p, stays }) town.Faction.kidnapped.Kidnap(c, null);
            Return(p);
            if (Comp.lw_taken != null || !PawnUtility.IsKidnappedPawn(p)) throw new InvalidOperationException("a record, or not on the list: the case proves nothing");
            Look();
            Expect(!PawnUtility.IsKidnappedPawn(p) && p.Spawned && p.Faction == Faction.OfPlayer, "who stands in the colony is on the captors' list");
            Expect(Kept(stays, town.Faction), "the other captive is not on the list once");
        }

        /// <summary>Carried off again before anyone looked: the game would refuse it for a name that is on the list already.</summary>
        private static void TakenAgain()
        {
            Settlement town = Town();
            TakenRecord old = Asked(town);
            Pawn p = old.pawn;
            Return(p);
            CarryOff(town, p);
            Expect(Comp.lw_taken?.Count == 1 && Taken.Of(p) is { told: TakenTold.Nothing } r && r != old && r.sinceTick == Find.TickManager.TicksGame, "the second captivity goes on with the price and the days of the first");
            Expect(Kept(p, town.Faction) && LetterOf(p) == null, "the game does not have them, or the old letter stands");
        }

        /// <summary>In somebody's pod, neither held nor home: nothing is asked and nobody changes sides, and the claim goes on when they are held again.</summary>
        private static void OnTheWay()
        {
            Settlement town = Town();
            TakenRecord r = Asked(town);
            Pawn p = r.pawn;
            int silver = Silver(r.price);
            r.told = TakenTold.LastWord;
            r.end = Find.TickManager.TicksGame;
            InPod(() =>
            {
                List<string> told = Messages(() => { Look(); Day(); });
                Expect(told.Count == 0 && Taken.Of(p) == r && p.Faction == Faction.OfPlayer, "the days ended for somebody whom the town does not have");
                Expect(!Shown(p, town) && Taken.TryPay(p, r.sinceTick) == OfferResult.Moot && Demands.ColonySilver(Home) == silver, "a passenger is shown as held, or paid for");
            }, p);
            r.told = TakenTold.Price;
            StillAsked(r, town, silver);
        }

        /// <summary>They sit in somebody's pod while the body runs. Whom the world had before, the captors have again after it.</summary>
        private static void InPod(Action body, params Pawn[] passengers)
        {
            var pod = new ActiveTransporterInfo();
            try
            {
                foreach (Pawn p in passengers)
                    if (!pod.innerContainer.TryAdd(p)) throw new InvalidOperationException("the passenger never boarded");
                body();
            }
            finally { foreach (Pawn p in passengers) pod.innerContainer.Remove(p); }
        }

        /// <summary>Nobody joins the captors out of a pod, with a record or without, and the captors' claim outlives the roll.</summary>
        private static void RollOnTheWay()
        {
            Settlement town = Town();
            TakenRecord r = Asked(town);
            Pawn alone = Colonist();
            town.Faction.kidnapped.Kidnap(alone, null);
            int silver = Silver(r.price);
            InPod(() =>
            {
                Roll(r)();
                Expect(Kept(r.pawn, town.Faction), "a passenger joined the captors, or their claim is lost");
                Expect(Kept(alone, town.Faction), "a passenger without a record joined the captors, or the claim is lost");
            }, r.pawn, alone);
            StillAsked(r, town, silver);
            Roll(r)();
            Expect(alone.Faction == town.Faction, "held again, the captive without a record is kept off the game's dice");
        }

        /// <summary>The game alone asks for them, and the demand is open while they sit in a pod: it is not paid then, and can be when they are held again.</summary>
        private static void DemandOnTheWay()
        {
            Settlement town = Town();
            Pawn p = Colonist();
            town.Faction.kidnapped.Kidnap(p, null);
            InPod(() => Expect(PickForDemand() == null, "the game asks for a passenger"), p);
            Expect(PickForDemand() == p, "the game cannot ask for a captive without a record");
            ChoiceLetter_RansomDemand letter = Demand(town, p);
            try
            {
                Action accept = letter.Choices.First().action;
                InPod(() =>
                {
                    accept();
                    Expect(Kept(p, town.Faction) && !letter.ArchivedOnly, "the game's ransom was taken for a passenger");
                }, p);
                if (!Kept(p, town.Faction)) return;
                accept();
                Expect(!PawnUtility.IsKidnappedPawn(p) && p.MapHeld == Home && p.Faction == Faction.OfPlayer, "the game's ransom does not free who is held");
            }
            finally { if (!letter.ArchivedOnly) Find.LetterStack.RemoveLetter(letter); }
        }

        /// <summary>The caravan they travel home with hands them to another people before anyone looked, as the game does it: only those hold them.</summary>
        private static void HandedOver()
        {
            Settlement town = Town();
            Faction other = Other(town.Faction, hostile: true);
            Pawn p = Asked(town).pawn;
            Caravan with = RoadChecks.MakeCaravan(Home.Tile, p);
            try
            {
                with.RemovePawn(p);
                other.kidnapped.Kidnap(p, null);
                Expect(Kept(p, other) && !town.Faction.kidnapped.KidnappedPawnsListForReading.Contains(p), "two peoples hold the same colonist, or the new captors do not");
                Expect(Taken.Of(p) == null && LetterOf(p) == null, "the town still asks for whom it no longer has");
            }
            finally { if (!with.Destroyed) with.Destroy(); }
        }

        /// <summary>A ship under way has its passengers in no holder and on no map. That is home; who is only named in it and still among the world's pawns is held.</summary>
        private static void AboardGravship()
        {
            if (!ModsConfig.OdysseyActive) return;
            Settlement town = Town();
            TakenRecord r = Asked(town), stays = Asked(town);
            Pawn alone = Colonist();
            town.Faction.kidnapped.Kidnap(alone, null);
            int silver = Silver(r.price);
            Gravship before = Find.CurrentGravship;
            var ship = (Gravship)Activator.CreateInstance(typeof(Gravship), true);
            var aboard = (Dictionary<Pawn, PositionData>)AccessTools.Field(typeof(Gravship), "pawns").GetValue(ship);
            foreach (Pawn p in new[] { r.pawn, alone, stays.pawn }) aboard.Add(p, new PositionData(IntVec3.Zero, Rot4.North));
            foreach (Pawn p in new[] { r.pawn, alone }) Find.WorldPawns.RemovePawn(p);
            try
            {
                Current.Game.Gravship = ship;
                Expect(!Shown(r.pawn, town) && Taken.TryPay(r.pawn, r.sinceTick) == OfferResult.Moot && Demands.ColonySilver(Home) == silver, "who is aboard the ship is shown as held, or paid for");
                Look();
                NoClaim(r.pawn, town);
                Expect(!PawnUtility.IsKidnappedPawn(alone), "who is aboard the ship without a record is on the captors' list");
                StillAsked(stays, town, silver);
            }
            finally { Current.Game.Gravship = before; }
        }

        /// <summary>Arrested, a slave is of their old people again, and the colony's all the same. A prisoner whom the town never held is left alone.</summary>
        private static void ArrestedSlave()
        {
            if (!ModsConfig.IdeologyActive) return;
            Settlement town = Town();
            Faction old = Other(town.Faction, hostile: true);
            Pawn slave = Spawn(PawnKindDefOf.Colonist, old), stranger = Spawn(PawnKindDefOf.Colonist, old);
            slave.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
            CarryOff(town, slave);
            town.Faction.kidnapped.Kidnap(stranger, null);
            TakenRecord r = Taken.Of(slave) ?? throw new InvalidOperationException("a slave has no record");
            foreach (Pawn p in new[] { slave, stranger })
            {
                Return(p);
                p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            }
            if (slave.Faction != old || !slave.IsPrisonerOfColony) throw new InvalidOperationException("the arrest gave no faction back: the case proves nothing");
            slave.DeSpawn();
            InPod(() =>
            {
                Day();
                Expect(Taken.Of(slave) == r, "the record is dropped on the way, and the captors keep their claim");
            }, slave);
            GenSpawn.Spawn(slave, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            Look();
            NoClaim(slave, town);
            Expect(slave.IsPrisonerOfColony && slave.Faction == old, "the prisoner is no longer simply that");
            Expect(PawnUtility.IsKidnappedPawn(stranger), "a prisoner without a record was taken off the list");
        }

        /// <summary>Preparing the save asks first who is back. It is refused while anybody is on the way, free or not, for nobody would take them off the list later.</summary>
        private static void RemovalOnReturn()
        {
            Settlement town = Town();
            Faction foe = town.Faction;
            int now = Find.TickManager.TicksGame;
            TakenRecord flies = Asked(town), home = Asked(town), stays = Asked(town), rescued = Asked(town);
            Pawn alone = Colonist(), unknown = Colonist();
            foreach (Pawn p in new[] { alone, unknown }) foe.kidnapped.Kidnap(p, null);
            flies.freed = stays.freed = true; // the second is held, so that nothing is prepared in earnest here
            Return(home.pawn);
            Return(alone);
            // Nobody bought the last two free, and one has no record. If they are overlooked, the message names "flies", who is free and held again, and still nothing is prepared.
            foreach (Pawn p in new[] { flies.pawn, rescued.pawn, unknown })
            {
                Comp.lw_removalWaits = new Dictionary<int, int> { [flies.pawn.thingIDNumber] = now - 1, [stays.pawn.thingIDNumber] = now - 1 };
                if (p == flies.pawn) Comp.lw_removalWaits = null;
                InPod(() =>
                {
                    InTheWorld(p, () => Once(PrepareRefused(), Pending(p, Taken.RemovalWaitTicks)));
                    // Nobody has the pod any more: the preparation waits for "stays" or "flies", not for them.
                    Pawn waiting = Taken.PendingReturn(Comp, out _, out List<Pawn> gone);
                    Expect(waiting != null && waiting != p && gone.Count == 1 && gone[0] == p && Kept(p, foe), $"whose holder is gone is waited for: {waiting?.LabelShort}, given up {gone.Count}");
                }, p);
            }
            NoClaim(home.pawn, town);
            Expect(!PawnUtility.IsKidnappedPawn(alone), "who stands in the colony without a record stays on the captors' list");
            foreach (TakenRecord r in new[] { flies, stays })
                Expect(Taken.Of(r.pawn) == r && r.freed && Kept(r.pawn, foe), "the free return is lost");
            Expect(Taken.Of(rescued.pawn) == rescued && Kept(rescued.pawn, foe) && Kept(unknown, foe), "a refused preparation lost a claim");
        }

        private static string Pending(Pawn p, int ticksLeft) => "LW_Taken_RemovalPending".Translate(p.Named("PAWN"), OpenMatters.Left(ticksLeft).Named("TIME")).Resolve();

        /// <summary>The pod they sit in flies over the world, in the game's own world object.</summary>
        private static void InTheWorld(Pawn p, Action body)
        {
            var flight = (TravellingTransporters)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("TravellingTransporters"));
            flight.Tile = flight.destinationTile = Home.Tile;
            flight.SetFaction(Faction.OfPlayer);
            Find.WorldObjects.Add(flight);
            var pod = (ActiveTransporterInfo)p.ParentHolder;
            try
            {
                flight.AddTransporter(pod, justLeftTheMap: false);
                body();
            }
            finally
            {
                Find.WorldObjects.Remove(flight);
                pod.parent = null;
            }
        }

        /// <summary>Last of the plan, for it prepares the save in earnest: refused for three days, also over a save and a load, and then it goes on and names who is not home.
        /// Whom the captors hold they keep. Who sits in a pod over the world or stands on a map that is not the colony's is theirs no longer, nor asked for.</summary>
        private static void RemovalAfterWait()
        {
            Settlement town = Town();
            TakenRecord r = Asked(town), flies = Asked(town);
            Pawn p = r.pawn, lands = Colonist();
            Map map = Home; // nobody's home while it is another's
            town.Faction.kidnapped.Kidnap(lands, null);
            ChoiceLetter_RansomDemand demand = Demand(town, lands);
            int now = Find.TickManager.TicksGame;
            r.freed = true; // and nothing brings them home before the day ends
            Comp.lw_removalWaits = null;
            try
            {
                InPod(() => InTheWorld(flies.pawn, () => OwnedBy(map, town.Faction, landed: false, () =>
                {
                    Return(lands, map);
                    Once(PrepareRefused(), Pending(flies.pawn, Taken.RemovalWaitTicks));
                    Expect(Comp.lw_removalWaits is { Count: 3 }, "the save does not remember since when it waits");
                    Find.TickManager.DebugSetTicksGame(now + Taken.RemovalWaitTicks - GenDate.TicksPerHour);
                    Once(PrepareRefused(), Pending(flies.pawn, GenDate.TicksPerHour));
                    Find.TickManager.DebugSetTicksGame(now + Taken.RemovalWaitTicks);
                    foreach (WorldParty party in WorldParty.All.ToArray()) party.Destroy();
                    Verse.Messages.Clear();
                    LivingWorldMod.PrepareForRemoval();
                    List<string> told = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Verse.Messages), "liveMessages").Select(m => m.text).ToList(); // the archive does not get them
                    string text = "LW_Taken_RemovalNotHome".Translate(p.LabelShort.Named("NAMES")).Resolve();
                    Expect(Comp.preparedForRemoval, "after three days the save is not prepared: " + string.Join(" | ", told));
                    Expect(MessageLines.Split(text).All(line => told.Count(t => t == line) == 1), "not only who is held is named: " + string.Join(" | ", told));
                    Expect(Kept(p, town.Faction) && Comp.lw_taken == null && Comp.lw_removalWaits == null, "who is held left the captors' list, or a record stays");
                    foreach (Pawn way in new[] { flies.pawn, lands })
                        Expect(!PawnUtility.IsKidnappedPawn(way) && way.Faction == Faction.OfPlayer, $"the captors keep {way.LabelShort}, who is on the way home, in a save that nobody corrects any more");
                    Expect(demand.ArchivedOnly && LetterOf(flies.pawn) == null, "silver is still asked for who is on the way home");
                })), flies.pawn);
            }
            finally
            {
                Find.TickManager.DebugSetTicksGame(now);
                if (Comp.preparedForRemoval) LivingWorldMod.ReEnable(Comp);
                if (!demand.ArchivedOnly) Find.LetterStack.RemoveLetter(demand);
            }
        }

        /// <summary>Another mod can take them off the list without the game's own method: the old record gives way to the new one.</summary>
        private static void Twice()
        {
            Settlement first = Town();
            Pawn p = CarryOff(first);
            first.Faction.kidnapped.KidnappedPawnsListForReading.Remove(p);
            Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            Expect(Rows(p).Count == 0, "who stands in the colony is shown as held");
            Settlement second = Comp.activeSettlements.Select(s => s.Settlement).FirstOrDefault(s => s != first && WorldParty.Owned(s, s.Faction)) ?? throw new InvalidOperationException("no second town");
            CarryOff(second, p);
            Expect(Comp.lw_taken?.Count == 1 && Taken.Of(p)?.townId == second.ID, $"{Comp.lw_taken?.Count ?? 0} records, in {Taken.Of(p)?.townName ?? "no town"}, not one in {second.Label}");
        }

        private static void Dies()
        {
            Settlement town = Town();
            Pawn p = CarryOff(town);
            p.Kill(null);
            Expect(Rows(p).Count == 0, "the dead are shown as held");
            string died = Text("LW_Taken_Died", p, town, town.Faction);
            List<string> told = Messages(() => { Day(); Day(); });
            Expect(told.Count(t => t == died) == 1, "the death was not told once: " + string.Join(" | ", told));
            Expect(Comp.lw_taken == null, "the record outlived the captive");
        }

        // ---- the world moves ----

        private static void Look() => Taken.TickCheck(Comp);

        /// <summary>Another people, for the case an enemy of the colony or not.</summary>
        private static Faction Other(Faction foe, bool hostile)
        {
            Faction other = Comp.livingStates.Select(s => s.faction).FirstOrDefault(f => f != foe && !f.IsPlayer && FactionNews.IsLive(Comp, f)) ?? throw new InvalidOperationException("only one people in the world");
            Relate(other, hostile ? FactionRelationKind.Hostile : FactionRelationKind.Neutral, hostile ? -100 : 0);
            return other;
        }

        private static string Moved(Pawn p, string from, Settlement to) =>
            "LW_Taken_Moved".Translate(p.Named("PAWN"), from.Named("OLDTOWN"), to.Label.Named("TOWN"), to.Faction.Name.Named("FACTION")).Resolve();

        private static void Once(List<string> told, string text) =>
            Expect(told.Count == 1 && told[0] == text && !text.Contains("{") && !text.Contains("LW_"), $"not \"{text}\" and nothing else, but: " + string.Join(" | ", told));

        /// <summary>Home, for nothing, told once, and nobody asks for them any more.</summary>
        private static void CheckFreed(Pawn p, Faction foe, string text, Action look)
        {
            int silver = Demands.ColonySilver(Home), goodwill = foe.PlayerGoodwill, renown = Legends.Renown(Comp);
            float treasury = Comp.StateFor(foe).treasury;
            Once(Messages(look), text);
            Expect(p.SpawnedOrAnyParentSpawned && p.MapHeld == Home && p.Faction == Faction.OfPlayer && !p.Dead, "not home");
            Expect(!PawnUtility.IsKidnappedPawn(p) && !Find.WorldPawns.Contains(p), "home and still held");
            Expect(Demands.ColonySilver(Home) == silver && foe.PlayerGoodwill == goodwill && Mathf.Abs(Comp.StateFor(foe).treasury - treasury) <= 0.01f, "silver or goodwill changed hands");
            Expect(Entries(LWChronicleDefOf.LW_ColonistFreed, p) == 1 && Legends.Renown(Comp) == renown, "the Chronicle does not tell of it once and without fame");
            Expect(Taken.Of(p) == null && LetterOf(p) == null && Rows(p).Count == 0, "the record, the letter or the open matter goes on");
            Expect(Messages(() => { look(); Day(); }).Count == 0, "told a second time");
        }

        /// <summary>The captors take them along, with the price and the days they have.</summary>
        private static void FallsToEnemy()
        {
            Settlement town = Town(2);
            Faction foe = town.Faction, other = Other(foe, hostile: true);
            Settlement next = Kin.NearestOwnTown(town.Tile, town.Tile.Layer, town.ID, foe) ?? throw new InvalidOperationException("no second town");
            Pawn early = CarryOff(town);
            TakenRecord asked = Asked(town);
            ChoiceLetter_TakenRansom letter = LetterOf(asked.pawn);
            (int price, int end, int since) = (asked.price, asked.end, asked.sinceTick);
            int stamp = Taken.Stamp();
            try
            {
                town.SetFaction(other);
                Expect(Rows(early).Count == 0 && Taken.TryPay(asked.pawn, since) == OfferResult.Moot, "a town with other masters still holds them, or takes the ransom");
                Expect(Taken.KeepOffRoll(foe.kidnapped) is { Count: 2 } kept && PutBack(foe, kept), "the game's dice are thrown for them while the town falls");
                var closed = Find.WorldObjects.Settlements.Where(t => t.Faction == foe && t.Tile.Layer == town.Tile.Layer)
                    .Select(t => t.GetComponent<CompSettlementLife>()).Where(t => t?.Active == true).ToList();
                try
                {
                    foreach (var t in closed) (t.sickKind, t.sickSince) = (SickKind.Plague, SimClock.Now - 3 * DayTicks);
                    Look();
                    Expect(asked.townId == town.ID && Kept(asked.pawn, foe) && asked.noHomeSince >= 0 && !asked.freed, "no open refuge lost custody or terms");
                }
                finally { foreach (var t in closed) Sickness.Clear(t); }
                List<string> told = Messages(Look);
                Expect(told.Count == 2 && told.Contains(Moved(early, town.Label, next)) && told.Contains(Moved(asked.pawn, town.Label, next)), "not told once of each: " + string.Join(" | ", told));
                foreach (TakenRecord r in new[] { Taken.Of(early), asked })
                    Expect(r != null && Taken.Of(r.pawn) == r && r.townId == next.ID && r.townName == next.Label && r.tile == next.Tile && Kept(r.pawn, foe), $"held in {r?.townName ?? "no town"}, not in {next.Label}, or the game lost them");
                Expect(asked.price == price && asked.end == end && asked.sinceTick == since && LetterOf(asked.pawn) == letter, "price, days or letter did not stay as they were");
                Expect(letter.Text.Resolve().Contains(next.Label) && !letter.Text.Resolve().Contains(town.Label) && letter.Text.Resolve().Contains(price.ToString()), "the letter still names the fallen town: " + letter.Text.Resolve());
                Expect(Rows(asked.pawn).Single().what.Contains("taken on " + Camps.DateOf(since)), "relocation left the capture date attached to the new town");
                Expect(Rows(asked.pawn).Single().target.WorldObject == next && Taken.Stamp() != stamp, "the open matter does not lead to the new town");
                Expect(Messages(() => { Look(); Look(); }).Count == 0, "told a second time");
                asked.townId = int.MaxValue - 5; // burned down: nothing stands there any more
                asked.tile = next.Tile;
                Look();
                Expect(asked.townId == next.ID && Kept(asked.pawn, foe), "a town that is gone still holds them");
            }
            finally { town.SetFaction(foe); }
        }

        private static bool PutBack(Faction foe, List<(Pawn pawn, TakenRecord record, bool away)> kept)
        {
            Taken.PutBack(foe.kidnapped, kept);
            return true;
        }

        private static void FallsToFriend()
        {
            Settlement town = Town(2);
            Faction foe = town.Faction, other = Other(foe, hostile: false);
            TakenRecord r = Asked(town);
            try
            {
                town.SetFaction(other);
                CheckFreed(r.pawn, foe, Text("LW_Taken_FreedFriend", r.pawn, town, other), Look);
            }
            finally { town.SetFaction(foe); }
        }

        /// <summary><paramref name="left"/>: one settlement stays theirs that takes no part in the simulation, as one in orbit does. Then it was not their last.</summary>
        private static void LastTownFalls(bool left)
        {
            Settlement town = Town(left ? 2 : 1);
            Faction foe = town.Faction, other = Other(foe, hostile: true);
            Pawn p = CarryOff(town);
            List<Settlement> all = Find.WorldObjects.Settlements.FindAll(s => s.Faction == foe);
            CompSettlementLife outside = left ? all.Where(s => s != town).Select(s => s.GetComponent<CompSettlementLife>()).First(c => c is { initialized: true }) : null;
            if (outside != null) all.Remove((Settlement)outside.parent);
            try
            {
                foreach (Settlement s in all) s.SetFaction(other);
                if (outside != null) outside.initialized = false;
                CheckFreed(p, foe, Text(left ? "LW_Taken_FreedNoTown" : "LW_Taken_FreedFall", p, town, foe), Look);
            }
            finally
            {
                if (outside != null) outside.initialized = true;
                foreach (Settlement s in all) s.SetFaction(foe);
            }
        }

        /// <summary>Peace frees both captives of the town, on the daily check as well; without a way home they stay on the game's list until there is one.</summary>
        private static void Peace()
        {
            Settlement town = Town();
            Faction foe = town.Faction;
            Pawn first = CarryOff(town);
            TakenRecord second = Asked(town);
            string line = Taken.TownLine(town.GetComponent<CompSettlementLife>()) ?? "";
            Expect(line.Contains(first.LabelShort) && line.Contains(second.pawn.LabelShort), "the town does not name both: " + line);
            Look();
            Expect(Kept(first, foe) && Kept(second.pawn, foe), "free without a peace");
            Silver(second.price);
            Expect(Taken.TryPay(second.pawn, second.sinceTick) == OfferResult.Done && Taken.Of(first) is { told: TakenTold.Nothing } && Kept(first, foe), "the ransom for one changed something for the other");
            Relate(foe, FactionRelationKind.Neutral, 0);
            try
            {
                Taken.TestNoWay = true;
                Expect(Messages(Look).Count == 0 && Taken.Of(first) != null && Kept(first, foe), "without a way home the captive is lost, or it is told");
            }
            finally { Taken.TestNoWay = false; }
            CheckFreed(first, foe, Text("LW_Taken_FreedPeace", first, town, foe), Day);
        }

        private static void InactiveTown()
        {
            Settlement town = Town(2);
            Faction foe = town.Faction;
            CompSettlementLife life = town.GetComponent<CompSettlementLife>();
            TakenRecord r = Asked(town);
            bool? hidden = foe.hidden;
            try
            {
                life.initialized = false;
                Look();
                Expect(Kept(r.pawn, foe) && r.townId == town.ID, "the town had no time to recover");
                r.inactiveSince -= DayTicks;
                Look();
                Expect(Kept(r.pawn, foe) && r.townId != town.ID && r.inactiveSince == -1, "no move to an active town after a day");
                life.initialized = true;
                foe.hidden = true;
                Look();
                r.inactiveSince -= DayTicks;
                CheckFreed(r.pawn, foe, Text("LW_Taken_Released", r.pawn, town, foe), Look);
                foe.hidden = hidden;
                Pawn second = CarryOff(town);
                Relate(foe, FactionRelationKind.Neutral, 0);
                foe.hidden = true;
                CheckFreed(second, foe, Text("LW_Taken_FreedPeace", second, town, foe), Look);
            }
            finally
            {
                life.initialized = true;
                foe.hidden = hidden;
            }
        }

        private static void PeaceBeforePayment()
        {
            Settlement town = Town();
            TakenRecord r = Asked(town);
            Silver(r.price);
            int stamp = Taken.Stamp();
            Relate(town.Faction, FactionRelationKind.Neutral, 0);
            Expect(Taken.Stamp() != stamp && Rows(r.pawn).Count == 0 && LetterOf(r.pawn).Choices.Count() == 1, "peace left a live offer");
            CheckFreed(r.pawn, town.Faction, Text("LW_Taken_FreedPeace", r.pawn, town, town.Faction),
                () => Expect(Taken.TryPay(r.pawn, r.sinceTick) == OfferResult.Moot, "the old price was accepted after peace"));
        }

        // ---- the colony's own attack ----

        /// <summary>The town's map with a defender on it changes nothing; when none is left both captives stand there once. One leaves; the map closes with the other on it.</summary>
        private static void DefenceFalls()
        {
            Settlement town = Town(1, f => FactionState.IsSimulated(f));
            Faction foe = town.Faction;
            Pawn leaves = CarryOff(town);
            TakenRecord r = Asked(town);
            Pawn p = r.pawn;
            Relate(foe, FactionRelationKind.Hostile, -100); // so that the attack's own change is put back
            TributaryChecks.Assault attack = null;
            try
            {
                attack = TributaryChecks.Attack(town);
                people.Add(attack.colonist);
                Pawn defender = TributaryChecks.SpawnThreat(attack, foe);
                people.Add(defender);
                if (SettlementDefeatUtility.IsDefeated(attack.map, foe)) throw new InvalidOperationException("the defender is no threat: the case proves nothing");
                Ask(town);
                r.end = Find.TickManager.TicksGame;
                r.told = TakenTold.LastWord;
                Day();
                Expect(Kept(p, foe) && Kept(leaves, foe) && Taken.Of(p) == r && !r.found, "with a defender left the captives are free, or stayed for good during the attack");

                defender.Destroy();
                List<string> told = Messages(() => { Ask(town); Ask(town); });
                foreach (Pawn c in new[] { p, leaves })
                {
                    string text = Text("LW_Taken_Found", c, town, foe);
                    Expect(told.Count(t => t == text) == 1 && Entries(LWChronicleDefOf.LW_ColonistFreed, c) == 1, $"not told once, \"{text}\": " + string.Join(" | ", told));
                    Expect(c.Spawned && c.Map == attack.map && attack.map.mapPawns.AllPawnsSpawned.Count(x => x == c) == 1 && c.Faction == Faction.OfPlayer && c.IsFreeColonist, "not a free colonist on the town's map, once");
                    Expect(!PawnUtility.IsKidnappedPawn(c) && !Find.WorldPawns.Contains(c) && Rows(c).Count == 0 && LetterOf(c) == null, "found, and still held or asked for");
                }

                TributaryRecord yielded = Tributaries.Yield(town, attack.map);
                Comp.tributaries.Remove(yielded);
                Expect(yielded.raiders.Contains(attack.colonist) && !yielded.raiders.Contains(p) && !yielded.raiders.Contains(leaves), "the freed captives count as attackers, or the attacker does not");

                leaves.DeSpawn();
                GenSpawn.Spawn(leaves, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
                told = Messages(() => { Look(); Day(); });
                Expect(Taken.Of(leaves) == null && Taken.Of(p) == r && told.Count == 0, "who is home has a record, or who is still on the town's map has none, or it is told again");

                Look();
                Expect(Taken.Of(p) == r && r.found, "on the map of the fallen town the record is gone");
                OwnedBy(attack.map, Faction.OfPlayer, landed: false, () =>
                {
                    Look();
                    Expect(Taken.Of(p) == null, "the colony settled there and the colonist still has a record");
                });
                (Comp.lw_taken ??= new List<TakenRecord>()).Add(r);

                TributaryChecks.Leave(attack);
                attack = null;
                Expect(Comp.lw_taken?.Count == 1 && Taken.Of(p) == r && !r.found && r.townId == town.ID && Kept(p, foe), "the map closed with the captive on it: not the one record, or the game does not have them");
                Expect(Entries(LWChronicleDefOf.LW_ColonistTaken, p) == 1 && Rows(p).Count == 1, "told as carried off again, or no open matter");
                Day();
                Expect(Kept(p, foe) && r.told == TakenTold.LastWord && r.end == Find.TickManager.TicksGame + 15 * DayTicks, $"after that there is no new last word with its 15 days ({r.told})");
            }
            finally
            {
                if (attack != null) TributaryChecks.Leave(attack);
            }
        }

        private static List<Pawn> raidersSeen;

        private static void ObserveRaiders(IEnumerable<Pawn> allRaiders) => raidersSeen = allRaiders.ToList();

        /// <summary>The game destroys the town itself: whom the attack freed is neither a raider nor the one its tale is about.</summary>
        private static void Razed()
        {
            Settlement town = Town(2, f => FactionState.IsSimulated(f));
            Faction foe = town.Faction;
            Pawn first = CarryOff(town), second = CarryOff(town);
            Relate(foe, FactionRelationKind.Hostile, -100); // so that the attack's own change is put back
            var tales = new HashSet<Tale>(Find.TaleManager.AllTalesListForReading);
            var revenge = Comp.revenge.ToList();
            var harmony = new Harmony("LivingWorld.Testing.Raiders");
            var target = AccessTools.Method(typeof(IdeoUtility), nameof(IdeoUtility.Notify_PlayerRaidedSomeone));
            var observe = AccessTools.Method(typeof(TakenChecks), nameof(ObserveRaiders));
            TributaryChecks.Assault attack = null;
            try
            {
                attack = TributaryChecks.Attack(town);
                people.Add(attack.colonist);
                raidersSeen = null;
                harmony.Patch(target, prefix: new HarmonyMethod(observe));
                Tributaries.TestChoice = HoldChoice.Raze; // no dialog, and nothing is held
                try { SettlementDefeatUtility.CheckDefeated(town); }
                finally
                {
                    Tributaries.TestChoice = null;
                    harmony.Unpatch(target, observe);
                }
                Expect(town.Destroyed && first.Map == attack.map && second.Map == attack.map, "the town was not razed with both captives free on its map: the case proves nothing");
                Expect(raidersSeen != null && raidersSeen.Contains(attack.colonist), "the attacker is no raider");
                Expect(raidersSeen?.Contains(first) != true && raidersSeen?.Contains(second) != true, "the freed captives count as raiders of their own prison");
                Tale tale = Find.TaleManager.AllTalesListForReading.FirstOrDefault(t => t.def == TaleDefOf.CaravanAssaultSuccessful && !tales.Contains(t));
                Expect(tale?.Concerns(attack.colonist) == true, "the tale of the assault is not about the attacker");
                foreach (Pawn p in new[] { first, second })
                {
                    p.DeSpawn();
                    GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
                }
                Look();
            }
            finally
            {
                Comp.revenge.RemoveAll(r => !revenge.Contains(r));
                if (attack != null) TributaryChecks.Leave(attack);
            }
        }

        /// <summary>What the game does every tick of an attack, up to the point where it would destroy the town.</summary>
        private static void Ask(Settlement town)
        {
            var before = Tributaries.TestChoice;
            Tributaries.TestChoice = HoldChoice.Raze; // no dialog, and nothing is held
            try { Patch_SettlementDefeatUtility_CheckDefeated.Prefix(town, out _); }
            finally { Tributaries.TestChoice = before; }
        }

        // ---- who it can be ----

        /// <summary>A slave and a known person: free they are what they were, and after the term one of the town like anyone.</summary>
        private static void SlaveAndFigure()
        {
            Settlement town = Town();
            Faction foe = town.Faction;
            Pawn slave = Colonist(), known = Colonist();
            if (ModsConfig.IdeologyActive) slave.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
            Figure figure = Figures.Register(known, FigureRole.Merchant, town) ?? throw new InvalidOperationException("nobody can be registered");
            figure.status = FigureStatus.Joined;
            try
            {
                CarryOff(town, slave);
                TakenRecord r = Taken.Of(slave) ?? throw new InvalidOperationException("a slave has no record");
                Expect(Kept(slave, foe), "the game does not have the slave");
                (r.told, r.price, r.end) = (TakenTold.LastWord, 100, Find.TickManager.TicksGame);
                CheckStayed(slave, town);
                Expect(!slave.IsSlave, "one of the town's people is the colony's slave");
                CarryOff(town, known);
                Expect(Taken.Of(known) != null && Kept(known, foe) && Figures.Of(known) == figure && figure is { status: FigureStatus.Joined, role: FigureRole.Merchant }, $"a known person has no record, or is {figure.role} {figure.status} as a captive");
                Relate(foe, FactionRelationKind.Neutral, 0);
                CheckFreed(known, foe, Text("LW_Taken_FreedPeace", known, town, foe), Look);
                Expect(Figures.Of(known) == figure && figure is { status: FigureStatus.Joined, role: FigureRole.Merchant }, $"who came home is {figure.role} {figure.status}");
            }
            finally
            {
                Comp.figures.Remove(figure);
                Figures.ResetCache();
            }
        }

        private static IntVec3? babyDropSpot;

        private static void ObserveBabyDrop(Map map, IntVec3 __result)
        {
            if (map == Home) babyDropSpot ??= __result;
        }

        /// <summary>Who cannot walk is laid down at the trade drop spot, which may itself be on the edge.</summary>
        private static void Baby()
        {
            if (!ModsConfig.BiotechActive) return;
            Settlement town;
            try { town = Town(1, f => f.def.techLevel < TechLevel.Industrial); }
            catch (InvalidOperationException e)
            {
                Log.Message($"[LivingWorld:test] taken {running}: not run, {e.Message} of that kind");
                return;
            }
            Faction foe = town.Faction;
            Pawn baby = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, allowDowned: true, canGeneratePawnRelations: false, developmentalStages: DevelopmentalStage.Newborn));
            people.Add(baby);
            GenSpawn.Spawn(baby, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            CarryOff(town, baby);
            Expect(Taken.Of(baby) != null && baby.Downed, "a baby has no record, or can walk");
            Relate(foe, FactionRelationKind.Neutral, 0);
            // TradeDropSpot can roll a different cell on a second call. Observe the actual release.
            var harmony = new Harmony("LivingWorld.Testing.BabyDrop");
            var target = AccessTools.Method(typeof(DropCellFinder), nameof(DropCellFinder.TradeDropSpot));
            var observe = AccessTools.Method(typeof(TakenChecks), nameof(ObserveBabyDrop));
            try
            {
                harmony.Patch(target, postfix: new HarmonyMethod(observe));
                CheckFreed(baby, foe, Text("LW_Taken_FreedPeace", baby, town, foe), Look);
                Expect(babyDropSpot is IntVec3 spot && baby.Spawned && baby.Position == spot,
                    $"the baby was placed at {baby.Position}, expected the trade drop spot {babyDropSpot}");
            }
            finally
            {
                babyDropSpot = null;
                harmony.Unpatch(target, observe);
            }
        }

        // ---- those who stay ----

        private static void JoinedParent()
        {
            Settlement town = Town();
            Pawn child = Colonist(), parent = Colonist(), newcomer = Colonist();
            List<Figure> savedFigures = Comp.figures;
            try
            {
                Comp.figures = new List<Figure>();
                Figure kin = Figures.Register(parent, FigureRole.Kin, town);
                kin.kinOfId = child.thingIDNumber;
                kin.status = FigureStatus.Joined;
                kin.deeds.Add(1);
                // No easy deletions. The parent would also be the least remarkable in the second pass.
                while (Comp.figures.Count < Figures.MaxFigures)
                    Comp.figures.Add(new Figure { id = -100 - Comp.figures.Count, visits = 3 });
                Expect(Figures.Register(newcomer, FigureRole.Merchant, town) != null && Comp.figures.Count == Figures.MaxFigures, "the cap was not exercised");
                parent.DeSpawn();
                parent.SetFaction(town.Faction);
                Find.WorldPawns.PassToWorld(parent);
                Expect(Figures.RegisterFormer(parent, town) == kin && kin.role == FigureRole.Kin && Kin.ColonistOf(kin, Home) == child, "the parent lost their family visit");
            }
            finally
            {
                Comp.figures = savedFigures;
                Figures.ResetCache();
            }
        }

        /// <summary>Who lives in a town now is known there and kept, also one who was known before; nobody is with notable people switched off.</summary>
        private static void Former()
        {
            Settlement town = Town();
            Pawn p = Colonist(), former = Colonist(), parent = Colonist();
            Figure old = Figures.Register(former, FigureRole.Merchant, town) ?? throw new InvalidOperationException("nobody can be registered");
            Figure kin = Figures.Register(parent, FigureRole.Kin, town);
            kin.kinOfId = p.thingIDNumber;
            old.status = kin.status = FigureStatus.Joined;
            foreach (Pawn leaver in new[] { p, former, parent })
            {
                leaver.DeSpawn();
                leaver.SetFaction(town.Faction);
                Find.WorldPawns.PassToWorld(leaver);
            }
            bool figures = LivingWorldMod.Settings.figures;
            try
            {
                LivingWorldMod.Settings.figures = false;
                Expect(Figures.RegisterFormer(p, town) == null && Figures.Of(p) == null, "a person is remembered with notable people switched off");
                LivingWorldMod.Settings.figures = true;
                Figure f = Figures.RegisterFormer(p, town);
                Expect(IsFormer(f, p, town), $"not a known person of {town.Label}: {f?.role} {f?.status} of {f?.homeName}");
                Expect(Figures.RegisterFormer(former, town) == old && IsFormer(old, former, town), $"who was known before is not known there now: {old.role} {old.status}");
                Expect(Figures.RegisterFormer(parent, town) == kin && kin is { role: FigureRole.Kin, Available: true } && kin.kinOfId == p.thingIDNumber, $"a colonist's parent is no family any more: {kin.role} {kin.status}");
                Expect(!FriendsInside.InsideOf(town).Contains(f), "who stays in a town weakens its defence like a captive the colony set free");
            }
            finally
            {
                LivingWorldMod.Settings.figures = figures;
                Comp.figures.RemoveAll(k => k.pawn == p || k.pawn == former || k.pawn == parent);
                Figures.ResetCache();
            }
        }

        private static bool IsFormer(Figure f, Pawn p, Settlement town) =>
            f is { role: FigureRole.FormerColonist, Available: true } && f.pawn == p && f.homeId == town.ID && f.factionId == town.Faction.loadID && Figures.ShouldKeep(p)
            && f.RoleLabel.Contains(town.Label) && !f.RoleLabel.Contains("LW_");

        // ---- the ransom ----

        private const int DayTicks = GenDate.TicksPerDay;

        private static ChoiceLetter_TakenRansom LetterOf(Pawn p) => Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_TakenRansom>().SingleOrDefault(l => l.captive == p);

        private static string ReadOffer(ChoiceLetter_TakenRansom letter)
        {
            letter.OpenLetter();
            var window = Find.WindowStack.WindowOfType<Dialog_NodeTreeWithFactionInfo>();
            try { return ((DiaNode)AccessTools.Field(typeof(Dialog_NodeTree), "curNode").GetValue(window)).text.Resolve(); }
            finally { window?.Close(doCloseSound: false); }
        }

        private static DiaOption Option(ChoiceLetter letter, string label) =>
            letter.Choices.FirstOrDefault(o => (string)AccessTools.Field(typeof(DiaOption), "text").GetValue(o) == label) ?? throw new InvalidOperationException($"the letter has no choice \"{label}\"");

        /// <summary>Carried off three days ago, and the town has named its price.</summary>
        private static TakenRecord Asked(Settlement town)
        {
            TakenRecord r = Taken.Of(CarryOff(town)) ?? throw new InvalidOperationException($"no record from {town.Label} of {town.Faction?.Name}: entry {Hostages.EntryAllowed}, ids {Comp.CanAllocate}, "
                + $"history failed {WorldHistory.Failed}/{Comp.historyFailed}, issuer {Commissions.IssuerTown(town.ID, town.Faction)?.Label ?? "none"}, groups {string.Join(", ", Comp.contexts.Where(c => c.originId == town.ID).Select(c => c.kind + " " + c.id))}, "
                + $"home {Neighbourhood.Home?.uniqueID.ToString() ?? "none"} and {Home?.uniqueID.ToString() ?? "none"}, scope {Bridge.Scope != null}");
            r.sinceTick -= 3 * DayTicks;
            Day();
            if (r.told != TakenTold.Price || LetterOf(r.pawn) == null) throw new InvalidOperationException($"no price after three days ({r.told})");
            return r;
        }

        /// <summary>The colony has at least this much silver.</summary>
        private static int Silver(int atLeast, Map map = null)
        {
            map ??= Home;
            int tries = 0;
            for (int have = Demands.ColonySilver(map); have < atLeast; have = Demands.ColonySilver(map))
            {
                if (++tries > 100) throw new InvalidOperationException("the silver merges into forbidden stacks");
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = Mathf.Min(atLeast - have, ThingDefOf.Silver.stackLimit);
                if (!GenPlace.TryPlaceThing(silver, map.Center, map, ThingPlaceMode.Near)) throw new InvalidOperationException("no room for the silver");
                silver.SetForbidden(false, false);
            }
            return Demands.ColonySilver(map);
        }

        private static void Priced()
        {
            Settlement town = Town();
            Pawn p = CarryOff(town);
            TakenRecord r = Taken.Of(p);
            r.sinceTick -= 2 * DayTicks;
            Day();
            Matter row = Rows(p).Single();
            Expect(r.told == TakenTold.Nothing && LetterOf(p) == null && Taken.TryPay(p, r.sinceTick) == OfferResult.Moot, "a price was named before the third day");
            Expect(row.act == null && row.dueTick == r.sinceTick + 3 * DayTicks && row.due.Contains(town.Label), $"the open matter does not wait for the price: {row.due}");
            r.sinceTick -= DayTicks;
            float worth = p.MarketValue;
            Day();
            ChoiceLetter_TakenRansom letter = LetterOf(p);
            Expect(letter != null && r.told == TakenTold.Price, "no letter on the third day");
            Expect(r.price % 50 == 0 && Mathf.Abs(r.price - worth * 1.2f) <= 25.01f, $"the price is {r.price} for somebody worth {worth}");
            Expect(r.end == Find.TickManager.TicksGame + 42 * DayTicks, $"{(r.end - Find.TickManager.TicksGame) / (float)DayTicks} days to pay, not 42");
            string text = letter?.Text.Resolve() ?? "";
            Expect(text.Contains(r.price.ToString()) && text.Contains(town.Label) && text.Contains(CountLabel.Days(42)) && !text.Contains("{"), "the letter does not give town, price and days: " + text);
            row = Rows(p).Single();
            Expect(row.act != null && row.dueTick == r.end && row.due.Contains(r.price.ToString()), $"the open matter does not offer to pay: {row.due}");
            (int price, int end) = (r.price, r.end);
            p.health.AddHediff(HediffDefOf.Carcinoma, p.health.hediffSet.GetNotMissingParts().First(b => b.def == BodyPartDefOf.Heart));
            Day();
            Expect(LetterOf(p) == letter && r.price == price && r.end == end, "a day later there is another letter, price or term");
            r.end -= DayTicks;
            string opened = ReadOffer(letter);
            Expect(opened.Contains(OpenMatters.Left(41 * DayTicks)) && opened.Contains("first home") && opened.Contains("pay in full"), "price and payment terms on opening: " + opened);
            r.end = end;
            Option(letter, "LW_Taken_Later".Translate().Resolve()).action();
            Expect(LetterOf(p) == null && Rows(p).Count == 1 && Rows(p)[0].act != null, "with \"Not now\" the letter stays, or the offer is gone");
        }

        /// <summary>Home once, for the price, and nothing else changes hands.</summary>
        private static void Ransomed(Predicate<Faction> of)
        {
            Settlement town;
            try { town = Town(1, of); }
            catch (InvalidOperationException e)
            {
                Log.Message($"[LivingWorld:test] taken {running}: not run, {e.Message} of that kind");
                return;
            }
            TakenRecord r = Asked(town);
            int silver = Silver(r.price);
            CheckRansomed(r, town, silver, () => Option(LetterOf(r.pawn), "LW_Taken_Pay".Translate(r.price).Resolve()).action());
        }

        private static void RansomedFromMatter()
        {
            Settlement town = Town();
            TakenRecord r = Asked(town);
            int silver = Silver(r.price);
            CheckRansomed(r, town, silver, () =>
            {
                Rows(r.pawn).Single().act();
                Dialog_MessageBox box = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault() ?? throw new InvalidOperationException("the button did not ask first");
                Expect(Kept(r.pawn, town.Faction) && Demands.ColonySilver(Home) == silver, "the button paid without asking");
                box.buttonAAction();
                box.Close(doCloseSound: false);
            });
        }

        private static void CheckRansomed(TakenRecord r, Settlement town, int silver, Action pay)
        {
            Pawn p = r.pawn;
            Faction foe = town.Faction;
            float treasury = Comp.StateFor(foe).treasury;
            int goodwill = foe.PlayerGoodwill;
            List<string> told = Messages(pay);
            Expect(p.SpawnedOrAnyParentSpawned && p.MapHeld == Home && p.Faction == Faction.OfPlayer && !p.Dead, "the captive is not home");
            Expect(!PawnUtility.IsKidnappedPawn(p) && !Find.WorldPawns.Contains(p), "the captive is home and still held");
            Expect(Demands.ColonySilver(Home) == silver - r.price, $"the colony had {silver} silver and has {Demands.ColonySilver(Home)} after paying {r.price}");
            Expect(Mathf.Abs(Comp.StateFor(foe).treasury - treasury - r.price) <= 0.5f, $"the treasury went from {treasury} to {Comp.StateFor(foe).treasury} for {r.price}");
            Expect(foe.PlayerGoodwill == goodwill, "the ransom moved the goodwill");
            string home = "LW_Taken_Home".Translate(p.Named("PAWN"), town.Label.Named("TOWN"), r.price.Named("AMOUNT")).Resolve();
            Expect(told.Count(t => t == home) == 1 && Entries(LWChronicleDefOf.LW_ColonistRansomed, p) == 1, $"not told once, \"{home}\": " + string.Join(" | ", told));
            Expect(Comp.lw_taken == null && LetterOf(p) == null && Rows(p).Count == 0, "the record, the letter or the open matter outlived the ransom");
            Silver(r.price);
            silver = Demands.ColonySilver(Home);
            Expect(Taken.TryPay(p, r.sinceTick) == OfferResult.Moot && Demands.ColonySilver(Home) == silver, "a second ransom was taken");
            told = Messages(Day);
            Expect(told.Count == 0, "a day later something is told: " + string.Join(" | ", told));
        }

        /// <summary>The offer still stands and nothing was paid.</summary>
        private static void StillAsked(TakenRecord r, Settlement town, int silver)
        {
            Expect(Kept(r.pawn, town.Faction), "the game does not have the captive as before");
            Expect(Demands.ColonySilver(Home) == silver, $"the colony had {silver} silver and has {Demands.ColonySilver(Home)}");
            Expect(Taken.Of(r.pawn) == r && r.told == TakenTold.Price && LetterOf(r.pawn) != null, "the record or the letter is gone");
        }

        private static Thing withheld;

        private static void ForbidStack() => withheld.SetForbidden(true, false);

        private static void ShortPayment()
        {
            Settlement town = Town(of: f => f.def.techLevel >= TechLevel.Industrial);
            TakenRecord r = Asked(town);
            r.price = Silver(ThingDefOf.Silver.stackLimit + 1);
            withheld = Home.listerThings.ThingsOfDef(ThingDefOf.Silver).First(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer));
            int paid = r.price - withheld.stackCount;
            float before = Comp.StateFor(town.Faction).treasury;
            var harmony = new Harmony("LivingWorld.Testing.ShortPayment");
            var target = AccessTools.Method(typeof(DropPodUtility), nameof(DropPodUtility.MakeDropPodAt));
            var forbid = AccessTools.Method(typeof(TakenChecks), nameof(ForbidStack));
            try
            {
                harmony.Patch(target, postfix: new HarmonyMethod(forbid));
                List<string> told = Messages(() => Expect(Taken.TryPay(r.pawn, r.sinceTick) == OfferResult.Done, "the return did not finish"));
                Expect(r.pawn.MapHeld == Home && Taken.Of(r.pawn) == null && !withheld.Destroyed && Demands.ColonySilver(Home) == 0, "the return or collection failed");
                Expect(paid > 0 && Mathf.Abs(Comp.StateFor(town.Faction).treasury - before - paid) <= 0.5f, "the treasury received the wrong sum");
                Once(told, "LW_Taken_Home".Translate(r.pawn.Named("PAWN"), town.Label.Named("TOWN"), paid.Named("AMOUNT")).Resolve());
            }
            finally
            {
                harmony.Unpatch(target, forbid);
                if (!withheld.Destroyed) withheld.SetForbidden(false, false);
                withheld = null;
            }
        }

        private static void NoSilver()
        {
            Settlement town = Town();
            TakenRecord r = Asked(town);
            int silver = Demands.ColonySilver(Home);
            r.price = silver + 1;
            Expect(Option(LetterOf(r.pawn), "LW_Taken_Pay".Translate(r.price).Resolve()).disabled, "the letter offers to pay without the silver");
            Expect(Taken.TryPay(r.pawn, r.sinceTick) == OfferResult.Retry, "a ransom was taken without the silver");
            Expect(Taken.WhyNot(r) == "LW_Taken_NoSilver".Translate(r.price.Named("AMOUNT")).Resolve(), "not the true reason: " + Taken.WhyNot(r));
            StillAsked(r, town, silver);
        }

        private static Pawn podPassenger;

        private static bool StopPod(ActiveTransporterInfo info)
        {
            podPassenger = info.SingleContainedThing as Pawn;
            return false;
        }

        private static void NoWay()
        {
            Settlement town = Town(of: f => f.def.techLevel >= TechLevel.Industrial);
            TakenRecord r = Asked(town);
            int silver = Silver(r.price);
            var harmony = new Harmony("LivingWorld.Testing.NoWay");
            var target = AccessTools.Method(typeof(DropPodUtility), nameof(DropPodUtility.MakeDropPodAt));
            var stop = AccessTools.Method(typeof(TakenChecks), nameof(StopPod));
            try
            {
                harmony.Patch(target, prefix: new HarmonyMethod(stop));
                Expect(Taken.TryPay(r.pawn, r.sinceTick) == OfferResult.Retry, "a ransom was taken although nobody came home");
                Expect(podPassenger == r.pawn && r.pawn.holdingOwner == null, "the failed pod never took the passenger or still holds them");
            }
            finally
            {
                harmony.Unpatch(target, stop);
                podPassenger = null;
            }
            StillAsked(r, town, silver);
            Expect(Taken.TryPay(r.pawn, r.sinceTick) == OfferResult.Done && r.pawn.MapHeld == Home, "the second attempt did not bring the captive home");
        }

        /// <summary>The place under this map is another's while the body runs. The game still calls it the colony's home when a gravship landed there.</summary>
        private static void OwnedBy(Map map, Faction owner, bool landed, Action body)
        {
            var field = AccessTools.Field(typeof(WorldObject), "factionInt");
            (Faction faction, bool ship) = (map.Parent.Faction, map.wasSpawnedViaGravShipLanding);
            try
            {
                field.SetValue(map.Parent, owner);
                map.wasSpawnedViaGravShipLanding = landed;
                body();
            }
            finally
            {
                field.SetValue(map.Parent, faction);
                map.wasSpawnedViaGravShipLanding = ship;
            }
        }

        private static string NoHome(Pawn p) => "LW_Taken_NoHome".Translate(p.Named("PAWN")).Resolve();

        /// <summary>The only home is the enemy town a gravship landed on: nobody is sent there, for silver or for nothing.</summary>
        private static void LandedOnTown()
        {
            Settlement town = Town();
            Map home = Home;
            TakenRecord r = Asked(town);
            int silver = Silver(r.price);
            OwnedBy(home, town.Faction, landed: true, () =>
            {
                if (Neighbourhood.Home != home) throw new InvalidOperationException("the game does not call it a home: the case proves nothing");
                Expect(Option(LetterOf(r.pawn), "LW_Taken_Pay".Translate(r.price).Resolve()).disabled, "the letter offers to pay without a home");
                Expect(Taken.TryPay(r.pawn, r.sinceTick) == OfferResult.Retry, "a ransom was taken for a way into an enemy town");
                Expect(Taken.WhyNot(r) == NoHome(r.pawn), "not the true reason: " + Taken.WhyNot(r));
            });
            StillAsked(r, town, silver);
        }

        /// <summary>Fifty days without a home, longer than the term: nothing is asked, and all the days are left after them.</summary>
        private static void DaysWithoutHome()
        {
            Settlement town = Town();
            Faction foe = town.Faction;
            TakenRecord r = Asked(town), early = Taken.Of(CarryOff(town));
            Pawn p = r.pawn;
            int now = Find.TickManager.TicksGame, end = r.end;
            try
            {
                OwnedBy(Home, foe, landed: false, () =>
                {
                    if (Neighbourhood.Home != null) throw new InvalidOperationException("the colony still has a home: the case proves nothing");
                    int stamp = Taken.Stamp();
                    Look();
                    Expect(Taken.Stamp() != stamp, "the open matters are not built again when the days stand still");
                    Expect(Taken.WhyNot(r) == NoHome(p) && Taken.TryPay(p, r.sinceTick) == OfferResult.Retry, "not the true reason: " + Taken.WhyNot(r));
                    Find.TickManager.DebugSetTicksGame(now + 50 * DayTicks);
                    List<string> told = Messages(() => { Look(); Day(); Day(); });
                    Expect(told.Count == 0 && r.told == TakenTold.Price && early.told == TakenTold.Nothing && Kept(p, foe), $"without a home the days went on ({r.told}, {early.told}): " + string.Join(" | ", told));
                    Matter row = Rows(p).Single();
                    string text = ReadOffer(LetterOf(p));
                    Expect(text.Contains(OpenMatters.Left(end - now)) && text.Contains("days stand still"), "the letter kept counting without a home: " + text);
                    Expect(row.dueTick == end + 50 * DayTicks && row.due == "LW_Taken_MatterPriceNoHome".Translate(r.price, OpenMatters.Left(end - now)).Resolve(), "the open matter does not say that the days stand still: " + row.due);
                });
                Day();
                Expect(r.told == TakenTold.Price && r.end == end + 50 * DayTicks && r.noHomeSince < 0 && Kept(p, foe), $"with a home again there are {(r.end - Find.TickManager.TicksGame) / (float)DayTicks} days left, not 42 ({r.told})");
                Expect(early.told == TakenTold.Price, "with a home again no price is named");
            }
            finally { Find.TickManager.DebugSetTicksGame(now); }
        }

        /// <summary>A peace while there is no home: told once, shown as free, and home when there is one.</summary>
        private static void FreeWithoutHome(bool prepare)
        {
            Settlement town = Town();
            Faction foe = town.Faction;
            TakenRecord r = Asked(town);
            Pawn p = r.pawn;
            Relate(foe, FactionRelationKind.Neutral, 0);
            OwnedBy(Home, foe, landed: false, () =>
            {
                Once(Messages(() => { Look(); Look(); Day(); }), "LW_Taken_FreeNoHome".Translate(p.Named("PAWN")).Resolve());
                Expect(Kept(p, foe) && Taken.Of(p) == r && LetterOf(p) == null, "who is free and has no home is lost, or still asked for");
                Expect(Rows(p).Count == 1 && Rows(p)[0].act == null && Rows(p)[0].what == "LW_Taken_MatterFree".Translate(p.LabelShort).Resolve(), "no open matter says that they are free");
                Expect(Taken.TownLine(town.GetComponent<CompSettlementLife>()) == null, "the town still says that it holds them");
                if (prepare) RemovalWhileFree(r, foe);
            });
            Relate(foe, FactionRelationKind.Hostile, -100);
            r.told = TakenTold.LastWord;
            r.end = Find.TickManager.TicksGame;
            CheckFreed(p, foe, Text("LW_Taken_Returned", p, town, foe), Day);
        }

        /// <summary>The first home lacks the silver and the second has it: paid there, and home there.</summary>
        private static void SecondHome()
        {
            Settlement town = Town(2);
            Faction foe = town.Faction;
            Map first = Home;
            Settlement place = Kin.NearestOwnTown(town.Tile, town.Tile.Layer, town.ID, foe) ?? throw new InvalidOperationException("no second town");
            TakenRecord r = Asked(town);
            Pawn p = r.pawn;
            Relate(foe, FactionRelationKind.Hostile, -100); // so that the attack's own change is put back
            TributaryChecks.Assault attack = TributaryChecks.Attack(place);
            people.Add(attack.colonist);
            try
            {
                int before = Demands.ColonySilver(first);
                r.price = before + 50;
                OwnedBy(attack.map, Faction.OfPlayer, landed: false, () =>
                {
                    OwnedBy(first, foe, landed: true, () =>
                        Expect(Neighbourhood.Home == first && PlayerDiplomacy.DeskHome() == attack.map,
                            "a gravship landing hid the second colony from the diplomacy desk"));
                    int silver = Silver(r.price, attack.map);
                    Expect(!Option(LetterOf(p), "LW_Taken_Pay".Translate(r.price).Resolve()).disabled, "the letter does not offer to pay with the silver of the second home");
                    Expect(Taken.TryPay(p, r.sinceTick) == OfferResult.Done && p.MapHeld == attack.map, "not home where the silver was");
                    Expect(Demands.ColonySilver(attack.map) == silver - r.price && Demands.ColonySilver(first) == before, "the silver did not come from the second home alone");
                });
            }
            finally
            {
                if (p.SpawnedParentOrMe is Skyfaller pod) pod.Destroy();
                else if (p.Spawned) p.DeSpawn();
                TributaryChecks.Leave(attack);
            }
        }

        /// <summary>Whom the game would ask a ransom for now.</summary>
        private static Pawn PickForDemand() => (Pawn)AccessTools.Method(typeof(IncidentWorker_RansomDemand), "RandomKidnappedColonist").Invoke(new IncidentWorker_RansomDemand(), null);

        /// <summary>The game's own letter, for no silver.</summary>
        private static ChoiceLetter_RansomDemand Demand(Settlement town, Pawn p)
        {
            var letter = (ChoiceLetter_RansomDemand)LetterMaker.MakeLetter("Ransom", "Ransom", DefDatabase<LetterDef>.GetNamed("RansomDemand"));
            letter.map = Home;
            letter.faction = town.Faction;
            letter.kidnapped = p;
            letter.StartTimeout(DayTicks);
            Find.LetterStack.ReceiveLetter(letter);
            return letter;
        }

        private static void GameDemand()
        {
            Settlement town = Town();
            Pawn p = CarryOff(town);
            Expect(PickForDemand() == null, "the game offered a second ransom before the town named its price");
            TakenRecord record = Taken.Of(p);
            Comp.lw_taken.Remove(record);
            Expect(PickForDemand() == p, "the game cannot ask for an untracked captive");
            ChoiceLetter_RansomDemand letter = Demand(town, p);
            try
            {
                Action accept = letter.Choices.First().action;
                Comp.lw_taken.Add(record);
                record.sinceTick -= 3 * DayTicks;
                Day();
                Expect(letter.ArchivedOnly && LetterOf(p) != null && PickForDemand() == null, "two ransom processes for one person");
                accept();
                Expect(Kept(p, town.Faction), "an earlier demand bypassed the town price");
                Relate(town.Faction, FactionRelationKind.Neutral, 0);
                OwnedBy(Home, town.Faction, landed: false, Look);
                Expect(letter.ArchivedOnly && PickForDemand() == null, "the game can still demand silver after release");
                if (letter.ArchivedOnly) accept();
                Expect(Kept(p, town.Faction) && Taken.Of(p)?.freed == true, "an open demand took the free return");
                Pawn other = CarryOff(Town(of: f => f != town.Faction));
                Comp.lw_taken.Remove(Taken.Of(other));
                Expect(PickForDemand() == other, "the free pawn blocked a ransom for another captive");
            }
            finally { if (!letter.ArchivedOnly) Find.LetterStack.RemoveLetter(letter); }
        }

        private static void GamePaidFirst()
        {
            Settlement town = Town();
            TakenRecord r = Asked(town);
            Pawn p = r.pawn;
            int silver = Silver(r.price);
            town.Faction.kidnapped.RemoveKidnappedPawn(p);
            Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            Expect(LetterOf(p) == null, "the town still asks for somebody who is home");
            Expect(Taken.TryPay(p, r.sinceTick) == OfferResult.Moot && Demands.ColonySilver(Home) == silver, "a ransom was taken for somebody who is home");
            Day();
            Expect(p.Spawned && p.Faction == Faction.OfPlayer && Comp.lw_taken == null, "the day after, the colonist is not simply home");
        }

        // ---- the term and the game's dice ----

        private static void Term()
        {
            Settlement town = Town();
            Faction foe = town.Faction;
            TakenRecord r = Asked(town);
            Pawn p = r.pawn;
            string last = "LW_Taken_LastWord".Translate(p.Named("PAWN"), town.Label.Named("TOWN"), foe.Name.Named("FACTION"), r.price.Named("AMOUNT"), CountLabel.Days(15).Named("DAYS")).Resolve()
                + "\n\n" + "LW_Sign_Free".Translate(town.Label.Named("TOWN"), p.Named("PAWN")).Resolve();
            ChoiceLetter_TakenRansom price = LetterOf(p);
            r.end -= 26 * DayTicks;
            Day();
            Expect(r.told == TakenTold.Price && LetterOf(p) == price, "the last word came a day early");
            r.end -= DayTicks;
            Day();
            ChoiceLetter_TakenRansom word = LetterOf(p); // one letter: the first offer is gone
            Day();
            Expect(word != null && word != price && LetterOf(p) == word && word.Text.Resolve().StripTags() == last.StripTags(), "the last word is not told by one letter in place of the first: " + word?.Text.Resolve());
            Expect(Option(word, "LW_Taken_Pay".Translate(r.price).Resolve()) != null, "the last word does not offer to pay");
            Expect(r.told == TakenTold.LastWord && r.end == Find.TickManager.TicksGame + 15 * DayTicks && Kept(p, foe), $"after the last word there are not 15 days left ({r.told}, {r.end})");
            r.end -= 10 * DayTicks;
            Expect(ReadOffer(word).Contains(OpenMatters.Left(5 * DayTicks)), "the last word kept the original term");
            CompSettlementLife life = town.GetComponent<CompSettlementLife>();
            var prior = (life.sickKind, life.sickSince);
            try
            {
                (life.sickKind, life.sickSince) = (SickKind.Plague, SimClock.Now - 3 * DayTicks);
                Expect(ReadOffer(word).Contains("days stand still") && word.Choices.Count() == 1, "the last word does not explain the closed gates");
            }
            finally { (life.sickKind, life.sickSince) = prior; }
            r.end = Find.TickManager.TicksGame + 1;
            Day();
            Expect(Kept(p, foe), "the captive stayed a tick early");
            r.end = Find.TickManager.TicksGame;
            var harmony = new Harmony("LivingWorld.Testing.StayRefused");
            var target = AccessTools.DeclaredMethod(typeof(Pawn), nameof(Pawn.SetFaction));
            var stop = AccessTools.Method(typeof(TakenChecks), nameof(SkipCall));
            try
            {
                harmony.Patch(target, prefix: new HarmonyMethod(stop));
                Day();
                Expect(Kept(p, foe) && Taken.Of(p) == r && LetterOf(p) == word && Entries(LWChronicleDefOf.LW_ColonistStayed, p) == 0,
                    "the town claimed a colonist whose change of faction was refused");
            }
            finally { harmony.Unpatch(target, stop); }
            CheckStayed(p, town);
        }

        /// <summary>The next daily step makes the captive one of the town's people, as the game's roll does, and says so once.</summary>
        private static void CheckStayed(Pawn p, Settlement town)
        {
            Faction foe = town.Faction;
            string label = "LW_Taken_StayedLabel".Translate(p.Named("PAWN"), town.Label.Named("TOWN")).Resolve();
            var before = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            Day();
            Day();
            List<Letter> letters = Find.LetterStack.LettersListForReading.FindAll(l => !before.Contains(l) && string.Equals(l.Label.Resolve(), label, StringComparison.OrdinalIgnoreCase));
            try
            {
                Expect(letters.Count == 1 && Entries(LWChronicleDefOf.LW_ColonistStayed, p) == 1, $"told by {letters.Count} letters \"{label}\", not one");
                Expect(p.Faction == foe && !PawnUtility.IsKidnappedPawn(p) && Find.WorldPawns.Contains(p) && !p.Dead, $"of {p.Faction?.Name ?? "nobody"}, not one of {foe.Name} in the world");
                Expect(IsFormer(Figures.Of(p), p, town), "not a known person of the town");
                Expect(Comp.lw_taken == null && LetterOf(p) == null && Rows(p).Count == 0, "the record, the letter or the open matter outlived the term");
            }
            finally
            {
                foreach (Letter l in letters) Find.LetterStack.RemoveLetter(l);
                Comp.figures.RemoveAll(f => f.pawn == p);
                Figures.ResetCache();
            }
        }

        /// <summary>After a long time without a daily step the player still hears everything first, with all the days that are promised.</summary>
        private static void Unheard()
        {
            Settlement town = Town();
            TakenRecord r = Taken.Of(CarryOff(town));
            r.sinceTick -= 60 * DayTicks;
            Day();
            Day();
            Expect(r.told == TakenTold.Price && r.end == Find.TickManager.TicksGame + 42 * DayTicks, $"no price with 42 days to pay ({r.told})");
            r.end -= 60 * DayTicks;
            Day();
            Day();
            Expect(r.told == TakenTold.LastWord && r.end == Find.TickManager.TicksGame + 15 * DayTicks && Kept(r.pawn, town.Faction), $"no last word with 15 days to pay ({r.told})");
        }

        /// <summary>The game rolls until it has the captive without a record; the one beside them, who has one, is never asked.</summary>
        private static void Dice()
        {
            Expect(AccessTools.Field(typeof(KidnappedPawnsTracker), "TryRecruitInterval")?.GetRawConstantValue() is Taken.RollInterval, "the game rolls at another interval than the mod believes");
            Settlement town = Town();
            KidnappedPawnsTracker captors = town.Faction.kidnapped;
            Pawn p = CarryOff(town), other = Colonist();
            captors.Kidnap(other, null);
            var kept = Taken.KeepOffRoll(captors);
            Expect(kept?.Count == 1 && !captors.KidnappedPawnsListForReading.Contains(p) && captors.KidnappedPawnsListForReading.Contains(other), "not only the one with a record is kept off the roll");
            if (kept != null) Taken.PutBack(captors, kept);
            Expect(Kept(p, town.Faction), "after the roll the captive is not on the list once");
            int now = Find.TickManager.TicksGame;
            Rand.PushState(now);
            try
            {
                Find.TickManager.DebugSetTicksGame((now / Taken.RollInterval + 1) * Taken.RollInterval);
                for (int i = 0; i < 5000 && captors.KidnappedPawnsListForReading.Contains(other); i++) captors.KidnappedPawnsTrackerTick();
            }
            finally
            {
                Find.TickManager.DebugSetTicksGame(now);
                Rand.PopState();
            }
            Expect(other.Faction == town.Faction, "5000 rolls did not win over the captive without a record: the case proves nothing");
            Expect(Kept(p, town.Faction) && Taken.Of(p) != null, "the game's dice made the captive with a record one of the captors");
        }

        private static void TransferDuringRoll()
        {
            Settlement town = Town();
            Faction other = Other(town.Faction, hostile: true);
            KidnappedPawnsTracker captors = town.Faction.kidnapped;
            Pawn taken = CarryOff(town), flying = CarryOff(town), aboard = CarryOff(town);
            var pod = new ActiveTransporterInfo();
            try
            {
                Expect(pod.innerContainer.TryAdd(aboard), "the first passenger never boarded");
                var kept = Taken.KeepOffRoll(captors);
                Expect(!captors.KidnappedPawnsListForReading.Contains(aboard), "the game rolls for an earlier passenger");
                other.kidnapped.Kidnap(taken, null);
                Expect(pod.innerContainer.TryAdd(flying), "the passenger never boarded");
                Taken.PutBack(captors, kept);
                Expect(Kept(taken, other) && !captors.KidnappedPawnsListForReading.Contains(taken), "two factions hold the same captive");
                Expect(!PawnUtility.IsKidnappedPawn(flying), "the passenger was put back on the list");
                Expect(Kept(aboard, town.Faction), "the claim on the earlier passenger is lost with the roll");
            }
            finally
            {
                pod.innerContainer.Remove(aboard);
                pod.innerContainer.Remove(flying);
            }
        }

        /// <summary>Another mod brings a captive home while the game rolls: they are not put on the captors' list again.</summary>
        private static void HomeDuringRoll()
        {
            Settlement town = Town();
            KidnappedPawnsTracker captors = town.Faction.kidnapped;
            Pawn p = CarryOff(town), stays = CarryOff(town);
            var kept = Taken.KeepOffRoll(captors);
            if (kept?.Count != 2) throw new InvalidOperationException("not both are kept off the roll: the case proves nothing");
            Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            Taken.PutBack(captors, kept);
            Expect(!PawnUtility.IsKidnappedPawn(p) && p.Spawned, "who stands in the colony is on the captors' list");
            Expect(Kept(stays, town.Faction), "the other captive is not on the list once");
        }

        /// <summary>The hook was silent, or another mod won them over: it is told all the same.</summary>
        private static void DiceQuicker()
        {
            Settlement town = Town();
            Pawn p = CarryOff(town);
            p.SetFaction(town.Faction);
            town.Faction.kidnapped.KidnappedPawnsListForReading.Remove(p);
            Expect(Rows(p).Count == 0, "one of the captors is shown as held");
            CheckStayed(p, town);
        }

        private static void SilentHook()
        {
            HookGuard.Hook hook = HookGuard.CaptiveRoll;
            int all = HookGuard.Repairs, own = hook.repairs;
            var harmony = new Harmony(LivingWorldStartup.HarmonyId);
            bool On() => Harmony.GetPatchInfo(hook.Target)?.Prefixes.Count(x => x.PatchMethod == hook.Ours) == 1
                && Harmony.GetPatchInfo(hook.Target).Finalizers.Count(x => x.PatchMethod == hook.Finalizer) == 1;
            try
            {
                hook.repairs = 0;
                HookGuard.AskCaptiveRoll();
                Expect(HookGuard.Repairs == all, "the working hook was put on again");
                harmony.Unpatch(hook.Target, hook.Finalizer);
                int now = Find.TickManager.TicksGame;
                try
                {
                    Settlement town = Town();
                    Pawn p = CarryOff(town);
                    Find.TickManager.DebugSetTicksGame((now / Taken.RollInterval + 1) * Taken.RollInterval);
                    Patch_KidnappedPawnsTracker_KidnappedPawnsTrackerTick_Taken.Prefix(town.Faction.kidnapped, out var kept);
                    Expect(kept == null && Kept(p, town.Faction), "a lone prefix removed the captive");
                }
                finally { Find.TickManager.DebugSetTicksGame(now); }
                HookGuard.AskCaptiveRoll();
                Expect(HookGuard.Repairs == all + 1 && On(), "the lost finalizer was not repaired with its prefix");
                hook.TakeOff(harmony);
                HookGuard.AskCaptiveRoll();
                HookGuard.AskCaptiveRoll();
                Expect(HookGuard.Repairs == all + 2 && On(), "the missing pair did not get one lasting repair");
            }
            finally
            {
                if (!On()) { hook.TakeOff(harmony); hook.PutOn(harmony); }
                (HookGuard.Repairs, hook.repairs) = (all, own);
            }
        }

        // ---- save, load, removal ----

        /// <summary>One who stands free on the map of the town that held them. The colony's own map takes its place, so the next check ends the record.</summary>
        private static TakenRecord Found(Settlement town)
        {
            Pawn p = Colonist();
            var r = new TakenRecord { pawn = p, factionId = town.Faction.loadID, townId = town.ID, townName = town.Label, tile = Home.Tile, sinceTick = Find.TickManager.TicksGame, found = true };
            (Comp.lw_taken ??= new List<TakenRecord>()).Add(r);
            return r;
        }

        /// <summary>Whom another mod brought home just before the save, as in an older save where that happened long ago.</summary>
        private static int homeBefore = -1;

        /// <summary>One who waits for the price, one with a price and the letter, one after the last word, one found. One more is home by another way, and the load sees it.</summary>
        private static void Stage()
        {
            TakenRecord home = Asked(Town());
            CarryOff(Town());
            Asked(Town());
            TakenRecord last = Asked(Town());
            last.end = Find.TickManager.TicksGame;
            Day();
            Found(Town());
            Taken.Of(CarryOff(Town())).freed = true;
            Comp.lw_taken.Remove(home);
            saved = Told();
            Comp.lw_taken.Add(home);
            Return(home.pawn);
            homeBefore = home.pawn.thingIDNumber;
        }

        private static string Told() => Comp.lw_taken == null ? "nothing" : string.Join("; ", Comp.lw_taken.Select(r =>
            $"pawn {r.pawn?.thingIDNumber} of {r.factionId} in {r.townId} {r.townName} since {r.sinceTick}, {r.told}, {r.price} silver, until {r.end}, tile {r.tile}, found {r.found}, no home since {r.noHomeSince}, freed {r.freed}, letter {r.pawn != null && LetterOf(r.pawn) != null}"));

        private static void Reloaded()
        {
            reloaded = true;
            string now = Told();
            Expect(saved != null && Comp.lw_taken?.Count == 5 && now == saved, $"the save held \"{saved}\", the load \"{now}\"");
            people.Clear(); // those of the world before the load
            Pawn home = Home.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == homeBefore);
            Expect(home != null && home.Faction == Faction.OfPlayer && !PawnUtility.IsKidnappedPawn(home) && Taken.Of(home) == null && LetterOf(home) == null,
                "after the load who came home by another way is gone, or still claimed");
            if (home != null) people.Add(home);
            foreach (TakenRecord r in Comp.lw_taken ?? new List<TakenRecord>())
            {
                people.Add(r.pawn);
                if (r.found) Expect(r.pawn.Spawned && r.pawn.Faction == Faction.OfPlayer && Rows(r.pawn).Count == 0, "after the load who was found is not simply there");
                else Expect(Kept(r.pawn, Comp.FactionById(r.factionId)) && Rows(r.pawn).Count == 1, "after the load the game or the open matters do not have the captive");
            }
        }

        private static void RemovalWhileFree(TakenRecord record, Faction foe)
        {
            Pawn p = record.pawn;
            Expect(record.freed && Taken.HomeFor(0) == null, "no pending return to protect");
            Comp.lw_removalWaits = null;
            Once(PrepareRefused(), Pending(p, Taken.RemovalWaitTicks));
            Expect(Taken.Of(p) == record && record.freed && Kept(p, foe), "preparation lost the free return");
        }

        /// <summary>Asks to prepare the save, which somebody free and not yet home must stop. What it says.</summary>
        private static List<string> PrepareRefused()
        {
            var live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Verse.Messages), "liveMessages");
            var savedMessages = live.ToArray();
            int revision = LivingWorldMod.RemovalRevision;
            bool prepared = Comp.preparedForRemoval;
            try
            {
                live.Clear();
                LivingWorldMod.PrepareForRemoval();
                Expect(!Comp.preparedForRemoval && LivingWorldMod.RemovalRevision == revision, "preparation started");
                return live.Select(m => m.text).ToList();
            }
            finally
            {
                Comp.preparedForRemoval = prepared;
                live.Clear();
                live.AddRange(savedMessages);
            }
        }

        /// <summary>Plan "takenremoval": two saves prepared for removal, for tools/removal-probe. LW-taken-baseline has nobody carried off; LW-taken has one who is held and one whom another
        /// mod brought home just before, and a sidecar names both.</summary>
        private static IEnumerable<string> RemovalSaves()
        {
            Case("the saves for the removal probe", () =>
            {
                foreach (WorldParty p in WorldParty.All.ToArray()) p.Destroy();
                LivingWorldMod.PrepareForRemoval();
                Expect(Comp.preparedForRemoval, "the save without captives was not prepared");
                GameDataSaveLoader.SaveGame("LW-taken-baseline");
                LivingWorldMod.ReEnable(Comp);
                Settlement town = Town();
                Pawn held = Asked(town).pawn, home = Asked(town).pawn;
                Return(home);
                LivingWorldMod.PrepareForRemoval();
                Expect(Comp.preparedForRemoval && Comp.lw_taken == null && LetterOf(held) == null, "the save was not prepared, or keeps a record or a letter");
                Expect(Kept(held, town.Faction) && !PawnUtility.IsKidnappedPawn(home), "who is held is not on the captors' list, or who is home is");
                GameDataSaveLoader.SaveGame("LW-taken");
                File.WriteAllText(Path.Combine(GenFilePaths.SavedGamesFolderPath, "LW-taken.info"), $"captive={held.thingIDNumber}\nreturned={home.thingIDNumber}\nfaction={town.Faction.loadID}\n");
            }, clear: false);
            if (Comp.preparedForRemoval) LivingWorldMod.ReEnable(Comp); // the other checks want the world running
            return problems;
        }

        private static void Removal()
        {
            Settlement town = Town();
            Pawn waits = CarryOff(town);
            TakenRecord last = Asked(town), r = Asked(town), found = Found(town);
            last.told = TakenTold.LastWord;
            Pawn p = r.pawn;
            bool prepared = Comp.preparedForRemoval;
            try
            {
                Taken.Notify_PreparedForRemoval(Comp, new List<Pawn>());
                Comp.preparedForRemoval = true;
                Expect(Comp.lw_taken == null && Kept(p, town.Faction) && Kept(waits, town.Faction) && Kept(last.pawn, town.Faction) && found.pawn.Spawned && found.pawn.Faction == Faction.OfPlayer, "removal left the record, or took the captive off the game's list");
                Expect(LetterOf(p).Choices.Count() == 1 && Taken.TryPay(p, r.sinceTick) == OfferResult.Moot, "a save prepared for removal still takes a ransom");
                Pawn later = CarryOff(town);
                Relate(town.Faction, FactionRelationKind.Neutral, 0);
                Day();
                Look();
                Expect(Comp.lw_taken == null && Kept(later, town.Faction), "a save prepared for removal gets a new record");
            }
            finally { Comp.preparedForRemoval = prepared; }
        }
    }
}
