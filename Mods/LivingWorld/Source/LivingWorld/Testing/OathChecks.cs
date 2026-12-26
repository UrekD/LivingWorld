using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Xml;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Plan "oath": a former heir dies of age as a ruler, and the ties of colonists to ruling houses.</summary>
    internal static class OathChecks
    {
        private static readonly List<string> problems = new();
        private static int cases;
        private static Harmony oldSaveHook;
        private static MethodInfo expose;
        private static int savedSworn = -1, savedFriend = -1;
        private static bool reloaded;
        /// <summary>The colonists of the case under way. The next case takes them off the map: a line names four at most.</summary>
        private static readonly List<Pawn> mine = new();

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static FactionState Empire => ModsConfig.RoyaltyActive ? Comp.ExistingStateFor(Faction.OfEmpire) : null;

        internal static void Register()
        {
            if (AutoTest.Plan != "oath") return;
            AutoTest.OnBegin.Add(() => Case("gained", Gained));
            AutoTest.BeforeSave.Add(() => Case("arm old save", ArmOldSave));
            AutoTest.AfterReload.Add(() =>
            {
                mine.Clear(); // these are people of the game that was left
                Case("old save", OldSave);
            });
            AutoTest.Checks.Add(Finish);
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add("oath: " + message);
        }

        private static void Case(string name, Action body)
        {
            cases++;
            try
            {
                foreach (Pawn p in mine)
                    if (p.Spawned) p.Destroy();
                mine.Clear();
                body();
            }
            catch (Exception e) { problems.Add($"oath {name}: {e.GetType().Name}: {e.Message}"); }
        }

        private static IEnumerable<string> Finish()
        {
            Expect(reloaded, "the old-save case did not run");
            Case("lost", Lost);
            Case("holder", Holder);
            Case("new ruler", NewRuler);
            Case("seat falls", SeatFalls);
            Case("permit", Permit);
            Case("no Royalty", NoRoyalty);
            Case("known people off", KnownPeopleOff);
            Case("usurped", Usurped);
            Case("secession", Secession);
            Case("defeated", Defeated);
            Case("second death", SecondDeath); // last but one: it uses up rulers
            Case("removal", Removal);
            Log.Message($"[LivingWorld:test] oath: {cases} cases, {problems.Count} problems");
            return problems;
        }

        // ---- fixtures ----

        /// <summary>A new colonist for each case, so no case leans on another or on who lived through the days.</summary>
        private static Pawn Fresh()
        {
            Map map = Find.AnyPlayerHomeMap ?? throw new InvalidOperationException("no colony map");
            Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 20), map);
            mine.Add(p);
            return p;
        }

        private static void GiveTitle(Pawn p, bool title = true) => p.royalty.SetTitle(Faction.OfEmpire,
            title ? Faction.OfEmpire.def.RoyalTitlesAwardableInSeniorityOrderForReading.First() : null, grantRewards: false, sendLetter: false);

        private static void Day()
        {
            Houses.Reconcile(Comp);
            Oaths.Reconcile(Comp);
        }

        /// <summary>The letters and messages that came while this ran.</summary>
        private static List<IArchivable> News(Action run)
        {
            var before = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            run();
            return Find.Archive.ArchivablesListForReading.Where(a => !before.Contains(a)).ToList();
        }

        private static int Letters(List<IArchivable> news, string house)
        {
            string label = "LW_Oath_Label".Translate(house.Named("HOUSE")).Resolve();
            return news.OfType<Letter>().Count(l => l.Label.Resolve() == label);
        }

        /// <summary>The colonist's own line and the seat's story name house, town and colonist.</summary>
        private static void CheckLines(Pawn p, HouseRecord record, HouseTieKind kind)
        {
            Settlement seat = Houses.SeatTown(Comp, record);
            string line = kind == HouseTieKind.Sworn
                ? "LW_Oath_Sworn".Translate(record.Lord(Comp), seat.Label).Resolve()
                : "LW_Oath_HouseOf".Translate(record.house, seat.Label).Resolve();
            string pane = p.GetInspectString();
            Expect(pane.Contains(line), $"the colonist's pane lacks \"{line}\": {pane}");
            Expect(Told(seat, p), $"the story of {seat.Label} does not name {p.LabelShort}");
        }

        private static bool Told(Settlement town, Pawn p) => TownStory.Read(Comp, town.Tile) is { } story
            && Oaths.SeatLines(Comp, town).Exists(l => l.Contains(p.LabelShort, StringComparison.OrdinalIgnoreCase) && TownTale.Sections(Comp, story).Exists(s => s.lines.Exists(t => t.text == l)));

        private static List<HouseTie> TiesOf(Pawn p, HouseTieKind kind) =>
            Comp.lw_ties?.FindAll(t => t.pawnId == p.thingIDNumber && t.kind == kind) ?? new List<HouseTie>();

        /// <summary>The peoples a colonist can befriend now: a house with a record and a seat, and a ruler of more than a day.</summary>
        private static List<FactionState> Peoples()
        {
            Houses.Reconcile(Comp);
            return Comp.factionStates.Where(s => s.faction is { defeated: false, leader: not null } && s.faction != Faction.OfEmpire && !s.pendingNewHouse
                && s.rulerThingId == s.faction.leader.thingIDNumber && Houses.For(s) is { } r && Houses.SeatTown(Comp, r) != null).ToList();
        }

        private static FactionState People(int towns = 1) =>
            Peoples().FirstOrDefault(s => s.settlements.Count(t => t.Active && t.Settlement.Faction == s.faction) >= towns)
            ?? throw new InvalidOperationException($"no people with a ruling house and {towns} towns");

        private static Pawn FriendOf(FactionState fs)
        {
            Pawn p = Fresh();
            fs.rulerFriends.Add(p.thingIDNumber);
            Day();
            Expect(TiesOf(p, HouseTieKind.Friend).Count == 1, $"an acquaintance of the ruler of {fs.Name} has {TiesOf(p, HouseTieKind.Friend).Count} ties of friendship, not one");
            CheckLines(p, Houses.For(fs), HouseTieKind.Friend);
            return p;
        }

        /// <summary>A sworn colonist, or null without Royalty.</summary>
        private static Pawn Sworn()
        {
            if (!ModsConfig.RoyaltyActive) return null;
            if (Empire == null) throw new InvalidOperationException("no Empire in this world");
            Pawn p = Fresh();
            Day();
            GiveTitle(p);
            List<IArchivable> news = News(() =>
            {
                Day();
                Day();
            });
            Expect(TiesOf(p, HouseTieKind.Sworn).Count == 1, $"a titled colonist has {TiesOf(p, HouseTieKind.Sworn).Count} oaths, not one");
            HouseRecord record = Houses.For(Empire) ?? throw new InvalidOperationException("the Empire has no ruling house");
            Expect(Letters(news, record.house) == 1, $"a new title brought {Letters(news, record.house)} letters about the oath, not one");
            CheckLines(p, record, HouseTieKind.Sworn);
            return p;
        }

        // ---- cases ----

        private static void Gained()
        {
            if (Sworn() is not { } p) return;
            Day();
            List<HouseTie> ties = TiesOf(p, HouseTieKind.Sworn);
            Expect(ties.Count == 1 && ties[0].houseId == Houses.For(Empire)?.id && ties[0].factionId == Faction.OfEmpire.loadID,
                "a second day made another oath, or it is not to the ruling house of the title's people");
        }

        private static void ArmOldSave()
        {
            savedFriend = FriendOf(People()).thingIDNumber;
            if (Sworn() is { } p) savedSworn = p.thingIDNumber;
            expose = AccessTools.Method(typeof(LivingWorldComponent), nameof(LivingWorldComponent.ExposeData));
            oldSaveHook = new Harmony("urekd.livingworld.test.oath.old");
            oldSaveHook.Patch(expose, prefix: new HarmonyMethod(typeof(OathChecks), nameof(StripTiesOnLoad)));
        }

        private static void StripTiesOnLoad()
        {
            if (Scribe.mode != LoadSaveMode.LoadingVars) return;
            if (Scribe.loader?.curXmlParent?["lw_ties"] is XmlElement list) list.ParentNode.RemoveChild(list);
        }

        private static void OldSave()
        {
            reloaded = true;
            if (oldSaveHook == null)
            {
                Expect(false, "the old-save hook was not armed");
                return;
            }
            oldSaveHook.Unpatch(expose, HarmonyPatchType.Prefix, oldSaveHook.Id);
            oldSaveHook = null;
            Expect(Comp.lw_ties == null, "a save without ties did not load as one");
            List<IArchivable> news = News(() =>
            {
                Day();
                Day();
            });
            mine.AddRange(PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.Where(p => p.thingIDNumber == savedFriend || p.thingIDNumber == savedSworn));
            int friends = Comp.lw_ties.Count(t => t.pawnId == savedFriend && t.kind == HouseTieKind.Friend);
            Expect(friends == 1, $"an old save gave the ruler's acquaintance {friends} ties, not one");
            if (!ModsConfig.RoyaltyActive) return;
            int sworn = Comp.lw_ties.Count(t => t.pawnId == savedSworn && t.kind == HouseTieKind.Sworn);
            Expect(sworn == 1, $"an old save gave the titled colonist {sworn} oaths, not one");
            Expect(Letters(news, Houses.For(Empire)?.house ?? "") == 0, "an old save sent a letter about an oath of long ago");
        }

        private static void Lost()
        {
            if (Sworn() is not { } p) return;
            string house = Houses.For(Empire).house;
            GiveTitle(p, false);
            List<IArchivable> news = News(() =>
            {
                Day();
                Day();
            });
            Expect(TiesOf(p, HouseTieKind.Sworn).Count == 0, "the oath outlived the title");
            string line = "LW_Oath_Ended".Translate(p.LabelShort, house).Resolve();
            int told = news.OfType<Message>().Count(m => m.text == line);
            Expect(told == 1, $"the end of the oath was told {told} times, not once");
            Expect(PawnInspect.ExtraLines(p) == null, "the pane still tells of the oath: " + PawnInspect.ExtraLines(p));
        }

        private static void Holder()
        {
            FactionState fs = People();
            Pawn away = FriendOf(fs), banished = FriendOf(fs), dead = FriendOf(fs);
            // Held by an enemy: a colonist who is merely put among the people of the world is given to another faction by the game.
            fs.faction.kidnapped.Kidnap(away, fs.faction.leader);
            banished.SetFaction(null);
            dead.Kill(null);
            Day();
            Expect(TiesOf(away, HouseTieKind.Friend).Count == 1, "a colonist who is away or held lost the tie");
            fs.faction.kidnapped.RemoveKidnappedPawn(away);
            Expect(TiesOf(banished, HouseTieKind.Friend).Count == 0, "a banished colonist kept the tie");
            Expect(TiesOf(dead, HouseTieKind.Friend).Count == 0, "a dead colonist kept the tie");
        }

        private static void NewRuler()
        {
            FactionState fs = People();
            Pawn p = FriendOf(fs);
            fs.rulerFriends.Clear(); // what a new ruler does
            Day();
            Expect(TiesOf(p, HouseTieKind.Friend).Count == 1, "the friendship with the house ended with the ruler");
        }

        private static void SeatFalls()
        {
            FactionState fs = Empire is { } empire && empire.settlements.Count(t => t.Active && t.Settlement.Faction == empire.faction) >= 2 ? empire : People(2);
            Pawn p = fs == Empire ? Sworn() : FriendOf(fs);
            HouseTieKind kind = fs == Empire ? HouseTieKind.Sworn : HouseTieKind.Friend;
            HouseRecord record = Houses.For(fs);
            Settlement old = Houses.SeatTown(Comp, record);
            Faction owner = old.Faction, foe = Peoples().Select(s => s.faction).First(f => f != owner);
            try
            {
                old.SetFaction(foe);
                Comp.RebuildIndexes(seedMissing: false);
                Expect(Houses.SeatTown(Comp, record) is { } now && now != old && now.Faction == owner, "the seat is still the fallen town before the next day");
                Day();
                List<HouseTie> ties = TiesOf(p, kind);
                Expect(ties.Count == 1 && ties[0].houseId == record.id, "the tie did not outlive the fall of the seat");
                Settlement seat = Houses.SeatTown(Comp, record);
                Expect(seat != null && seat != old && record.seatId == seat.ID, "no new seat after the fall");
                CheckLines(p, record, kind);
                Expect(!Told(old, p), "the fallen town still tells of the oath");
            }
            finally
            {
                old.SetFaction(owner);
                Comp.RebuildIndexes(seedMissing: false);
                Day();
            }
        }

        /// <summary>The same troops at the same cost with and without the oath, told only with it.</summary>
        private static void Permit()
        {
            if (Sworn() is not { } p) return;
            Faction empire = Faction.OfEmpire;
            RoyalTitlePermitDef def = DefDatabase<RoyalTitlePermitDef>.AllDefs.First(d => d.workerClass == typeof(RoyalTitlePermitWorker_CallAid)
                && d.royalAid is { pawnKindDef: not null, favorCost: > 0 } && (d.faction == null || d.faction == empire.def));
            p.royalty.AddPermit(def, empire);
            string line = "LW_Oath_Call".Translate(Houses.For(Empire).Lord(Comp), p.LabelShort).Resolve();
            Expect(line.StartsWith("Fighters of "), "the call should include all fighters: " + line);
            Comp.lw_ties.RemoveAll(t => t.pawn == p);
            (string group, int cost) plain = default, sworn = default;
            List<IArchivable> before = News(() => plain = CallAid(p, def, empire));
            Oaths.Reconcile(Comp);
            Expect(TiesOf(p, HouseTieKind.Sworn).Count == 1, "no oath for the second call: the case proves nothing");
            List<IArchivable> after = News(() => sworn = CallAid(p, def, empire));
            Expect(!plain.group.NullOrEmpty() && plain.cost == def.royalAid.favorCost, $"the call without an oath brought \"{plain.group}\" for {plain.cost}: the case proves nothing");
            Expect(sworn == plain, $"the oath changed the call: \"{sworn.group}\" for {sworn.cost}, not \"{plain.group}\" for {plain.cost}");
            Expect(before.OfType<Message>().All(m => m.text != line), "the men answered a colonist who is not sworn");
            Expect(after.OfType<Message>().Count(m => m.text == line) == 1, "the call of a sworn colonist was not told once: " + line);
        }

        /// <summary>Runs the game's own permit worker; gives the kinds it sent and the honour it took.</summary>
        private static (string group, int cost) CallAid(Pawn caller, RoyalTitlePermitDef def, Faction empire)
        {
            const int Honour = 100;
            Map map = caller.Map;
            caller.royalty.SetFavor(empire, Honour, notifyOnFavorChanged: false);
            caller.royalty.GetPermit(def, empire).ResetCooldown();
            var before = new HashSet<Lord>(map.lordManager.lords);
            AccessTools.Method(typeof(RoyalTitlePermitWorker_CallAid), "CallAid")
                .Invoke(def.Worker, new object[] { caller, map, DropCellFinder.TradeDropSpot(map), empire, false, 1f });
            IEnumerable<string> kinds = map.lordManager.lords.Where(l => !before.Contains(l) && l.faction == empire).SelectMany(l => l.ownedPawns).Select(x => x.kindDef.defName);
            return (string.Join(", ", kinds.OrderBy(k => k)), Honour - caller.royalty.GetFavor(empire));
        }

        private static void NoRoyalty()
        {
            if (ModsConfig.RoyaltyActive) return;
            Pawn p = FriendOf(People());
            Expect(Comp.factionStates.All(s => !HouseRecord.HasTitleOf(p, s.faction)), "a title was read without Royalty");
            Expect(Comp.lw_ties.All(t => t.kind != HouseTieKind.Sworn), "somebody is sworn without Royalty");
        }

        private static void KnownPeopleOff()
        {
            FactionState fs = People();
            Pawn p = FriendOf(fs), late = Fresh();
            bool figures = LivingWorldMod.Settings.figures;
            try
            {
                LivingWorldMod.Settings.figures = false;
                fs.rulerFriends.Add(late.thingIDNumber);
                Oaths.Reconcile(Comp);
                Expect(TiesOf(p, HouseTieKind.Friend).Count == 1, "switching the known people off dropped a tie");
                Expect(PawnInspect.ExtraLines(p) == null && Oaths.SeatLines(Comp, Houses.SeatTown(Comp, Houses.For(fs))).Count == 0, "a tie shows with the known people switched off");
                Expect(TiesOf(late, HouseTieKind.Friend).Count == 0, "a tie was made with the known people switched off");
            }
            finally
            {
                LivingWorldMod.Settings.figures = figures;
                fs.rulerFriends.Remove(late.thingIDNumber);
            }
        }

        /// <summary>The rule goes to another house: nothing moves on the day itself, since the old house may split away; the next day the friend is let go and the title's holder is sworn to the new house.</summary>
        private static void Usurped()
        {
            FactionState fs = Empire ?? People();
            Pawn friend = FriendOf(fs), sworn = Sworn();
            string house = fs.house, pendingHouse = fs.pendingOldHouse;
            int id = fs.lw_houseId;
            bool pending = fs.pendingNewHouse;
            try
            {
                fs.house = house + "_usurper";
                fs.lw_houseId = -1;
                fs.pendingNewHouse = true;
                fs.pendingOldHouse = house;
                Day();
                Expect(TiesOf(friend, HouseTieKind.Friend) is { Count: 1 } kept && kept[0].houseId == id, "the friend was let go before the old house could split away");
                if (sworn != null) Expect(TiesOf(sworn, HouseTieKind.Sworn) is { Count: 1 } first && first[0].houseId == id, "the oath moved before the old house could split away");
                fs.pendingNewHouse = false;
                Day();
                Expect(TiesOf(friend, HouseTieKind.Friend).All(t => t.houseId != id), "the friend of a deposed house is still its friend");
                if (sworn != null) Expect(TiesOf(sworn, HouseTieKind.Sworn) is { Count: 1 } next && next[0].houseId == Houses.For(fs)?.id && next[0].houseId != id,
                    "the title's holder is not sworn to the house that rules now");
            }
            finally
            {
                int made = fs.lw_houseId;
                fs.house = house;
                fs.lw_houseId = id;
                fs.pendingNewHouse = pending;
                fs.pendingOldHouse = pendingHouse;
                if (made != id) Comp.lw_houses.RemoveAll(r => r.id == made);
                Day();
            }
        }

        private static void Secession()
        {
            FactionState fs = People(2);
            Pawn p = FriendOf(fs);
            int id = fs.lw_houseId;
            var before = new HashSet<int>(Comp.factionStates.Select(s => s.factionId));
            CompSettlementLife town = fs.settlements.First(s => Rebellion.OwnedTown(s, fs.faction));
            Rebellion.Secede(Comp, town, fs.faction, "oath test", fs.house, fs.houseGenerations);
            FactionState rebels = Comp.factionStates.LastOrDefault(s => !before.Contains(s.factionId));
            Expect(rebels?.lw_houseId == id, "the seceding people did not take the house along: the case proves nothing");
            Day();
            Expect(TiesOf(p, HouseTieKind.Friend) is { } ties && ties.Exists(t => t.houseId == id && t.factionId == rebels?.factionId), "the friendship did not follow the house that split away");
        }

        private static void Defeated()
        {
            FactionState fs = People();
            Pawn p = FriendOf(fs);
            try
            {
                fs.faction.defeated = true;
                Day();
                Expect(TiesOf(p, HouseTieKind.Friend).Count == 0, "the tie outlived the people");
            }
            finally
            {
                fs.faction.defeated = false;
                Houses.Reconcile(Comp);
            }
        }

        private static void Removal()
        {
            FriendOf(People());
            bool prepared = Comp.preparedForRemoval;
            try
            {
                Oaths.Notify_PreparedForRemoval(Comp);
                Comp.preparedForRemoval = true;
                Oaths.Reconcile(Comp);
                Expect(Comp.lw_ties == null, "removal left ties, or they were made again");
            }
            finally
            {
                Comp.preparedForRemoval = prepared;
            }
        }

        /// <summary>An heir comes to rule by the game's own pick and the house roll, grows old and dies of age through the yearly step.</summary>
        private static void SecondDeath()
        {
            for (int round = 0; round < 4; round++)
                foreach (FactionState fs in Comp.factionStates.ToList())
                {
                    SeatChecks.PrepareHeirs(Comp);
                    Pawn first = fs.faction?.leader;
                    if (first == null || fs.faction.defeated || !Rulers.Mortal(first, false, fs)
                        || Houses.For(fs) is not { } record || !Houses.HeirAlive(Comp, record)) continue;
                    Pawn heir = record.HeirFigure(Comp).pawn;
                    FactionDef def = fs.faction.def;
                    bool mapOnly = def.generateNewLeaderFromMapMembersOnly;
                    try
                    {
                        def.generateNewLeaderFromMapMembersOnly = false;
                        Rulers.Die(Comp, fs, first);
                        if (fs.faction.leader != heir) continue; // the roll brought another house
                        Narrative.FactionDay(fs);
                        Houses.Reconcile(Comp);
                        Expect(Figures.Of(heir) != null, "the heir who came to rule is no known person: the case proves nothing");
                        heir.ageTracker.AgeBiologicalTicks = 120L * GenDate.TicksPerYear;
                        for (int i = 0; i < 12 && !heir.Dead; i++)
                        {
                            fs.rulerRollTick = SimClock.Now - 2 * GenDate.TicksPerYear;
                            Rulers.AgeStep(Comp, fs);
                        }
                    }
                    finally
                    {
                        def.generateNewLeaderFromMapMembersOnly = mapOnly;
                    }
                    Expect(heir.Dead, "a ruler who was the heir did not die of age");
                    Expect(fs.faction.leader != null && fs.faction.leader != heir, "nobody followed the ruler who was the heir");
                    return;
                }
            Expect(false, "no heir came to rule in four rounds");
        }
    }
}
