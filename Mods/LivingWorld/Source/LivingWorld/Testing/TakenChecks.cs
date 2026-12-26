using System;
using System.Collections.Generic;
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
        /// <summary>What a case changed between a people and the colony, put back after it.</summary>
        private static readonly List<(FactionRelation relation, FactionRelationKind kind, int goodwill)> relations = new();

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static Map Home => Neighbourhood.Home ?? throw new InvalidOperationException("no colony map");

        internal static void Register()
        {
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
            Case("free without a home", FreeWithoutHome);
            Case("the game's demand after release", GameDemand);
            Case("the game's ransom was paid first", GamePaidFirst);
            Case("last word and term", Term);
            Case("nobody looked for a year", Unheard);
            Case("the game's dice", Dice);
            Case("home during the roll", HomeDuringRoll);
            Case("taken elsewhere during the roll", TransferDuringRoll);
            Case("the dice were quicker", DiceQuicker);
            Case("silent hook", SilentHook);
        }

        private static IEnumerable<string> Finish()
        {
            running = "reload";
            Expect(reloaded, "the reload case did not run");
            Case("removal", Removal);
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

        private static int Entries(ChronicleEventDef def, Pawn p) => Comp.chronicle.entries.Count(e => e.def == def && e.text.Contains(p.Name.ToStringFull));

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

        private static bool PutBack(Faction foe, List<TakenRecord> kept)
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

        /// <summary>Who cannot walk is not laid down at the edge of the map.</summary>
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
            CheckFreed(baby, foe, Text("LW_Taken_FreedPeace", baby, town, foe), Look);
            Expect(!baby.Spawned || baby.Position.DistanceToEdge(Home) > 1, "a baby lies at the edge of the map");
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
        private static void FreeWithoutHome()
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

        private static void GameDemand()
        {
            Settlement town = Town();
            Pawn p = CarryOff(town);
            var pick = AccessTools.Method(typeof(IncidentWorker_RansomDemand), "RandomKidnappedColonist");
            Pawn Pick() => (Pawn)pick.Invoke(new IncidentWorker_RansomDemand(), null);
            Expect(Pick() == null, "the game offered a second ransom before the town named its price");
            TakenRecord record = Taken.Of(p);
            Comp.lw_taken.Remove(record);
            Expect(Pick() == p, "the game cannot ask for an untracked captive");
            var letter = (ChoiceLetter_RansomDemand)LetterMaker.MakeLetter("Ransom", "Ransom", DefDatabase<LetterDef>.GetNamed("RansomDemand"));
            letter.map = Home;
            letter.faction = town.Faction;
            letter.kidnapped = p;
            letter.StartTimeout(DayTicks);
            Find.LetterStack.ReceiveLetter(letter);
            try
            {
                Action accept = letter.Choices.First().action;
                Comp.lw_taken.Add(record);
                record.sinceTick -= 3 * DayTicks;
                Day();
                Expect(letter.ArchivedOnly && LetterOf(p) != null && Pick() == null, "two ransom processes for one person");
                accept();
                Expect(Kept(p, town.Faction), "an earlier demand bypassed the town price");
                Relate(town.Faction, FactionRelationKind.Neutral, 0);
                OwnedBy(Home, town.Faction, landed: false, Look);
                Expect(letter.ArchivedOnly && Pick() == null, "the game can still demand silver after release");
                if (letter.ArchivedOnly) accept();
                Expect(Kept(p, town.Faction) && Taken.Of(p)?.freed == true, "an open demand took the free return");
                Pawn other = CarryOff(Town(of: f => f != town.Faction));
                Comp.lw_taken.Remove(Taken.Of(other));
                Expect(Pick() == other, "the free pawn blocked a ransom for another captive");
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
            string last = "LW_Taken_LastWord".Translate(p.Named("PAWN"), town.Label.Named("TOWN"), foe.Name.Named("FACTION"), r.price.Named("AMOUNT"), CountLabel.Days(15).Named("DAYS")).Resolve();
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
            List<TakenRecord> kept = Taken.KeepOffRoll(captors);
            Expect(kept?.Count == 1 && kept[0] == Taken.Of(p) && !captors.KidnappedPawnsListForReading.Contains(p) && captors.KidnappedPawnsListForReading.Contains(other), "not only the one with a record is kept off the roll");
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
                Expect(captors.KidnappedPawnsListForReading.Contains(aboard), "an earlier passenger was taken off the list");
                other.kidnapped.Kidnap(taken, null);
                Expect(pod.innerContainer.TryAdd(flying), "the passenger never boarded");
                Taken.PutBack(captors, kept);
                Expect(Kept(taken, other) && !captors.KidnappedPawnsListForReading.Contains(taken), "two factions hold the same captive");
                Expect(!PawnUtility.IsKidnappedPawn(flying), "the passenger was put back on the list");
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
            List<TakenRecord> kept = Taken.KeepOffRoll(captors);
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

        /// <summary>One who waits for the price, one with a price and the letter, one after the last word, one found.</summary>
        private static void Stage()
        {
            CarryOff(Town());
            Asked(Town());
            TakenRecord last = Asked(Town());
            last.end = Find.TickManager.TicksGame;
            Day();
            Found(Town());
            Taken.Of(CarryOff(Town())).freed = true;
            saved = Told();
        }

        private static string Told() => Comp.lw_taken == null ? "nothing" : string.Join("; ", Comp.lw_taken.Select(r =>
            $"pawn {r.pawn?.thingIDNumber} of {r.factionId} in {r.townId} {r.townName} since {r.sinceTick}, {r.told}, {r.price} silver, until {r.end}, tile {r.tile}, found {r.found}, no home since {r.noHomeSince}, freed {r.freed}, letter {r.pawn != null && LetterOf(r.pawn) != null}"));

        private static void Reloaded()
        {
            reloaded = true;
            string now = Told();
            Expect(saved != null && Comp.lw_taken?.Count == 5 && now == saved, $"the save held \"{saved}\", the load \"{now}\"");
            people.Clear(); // those of the world before the load
            foreach (TakenRecord r in Comp.lw_taken ?? new List<TakenRecord>())
            {
                people.Add(r.pawn);
                if (r.found) Expect(r.pawn.Spawned && r.pawn.Faction == Faction.OfPlayer && Rows(r.pawn).Count == 0, "after the load who was found is not simply there");
                else Expect(Kept(r.pawn, Comp.FactionById(r.factionId)) && Rows(r.pawn).Count == 1, "after the load the game or the open matters do not have the captive");
            }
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
                Taken.Notify_PreparedForRemoval(Comp);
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
