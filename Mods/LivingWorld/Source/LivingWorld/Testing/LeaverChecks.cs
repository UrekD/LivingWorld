using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "leavers": a colonist with a home town who is banished, gives up or is left behind goes home; anyone else gets the game's random people.
    /// Whoever leaves over the map's edge walks there (Story/Homeward.cs, plan homeward): these cases play the walk to its end and look at the home.</summary>
    internal static class LeaverChecks
    {
        private static readonly List<string> problems = new();
        private static int cases;
        private static string running;
        /// <summary>The people of the case under way; the next case takes them out of the game.</summary>
        private static readonly List<Pawn> mine = new();
        private static int banishedId = -1, homeId = -1, offeredId = -1, parentId = -1;
        private static int relativeId = -1, childId = -1;
        private static bool reloaded;

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static Map Home => Neighbourhood.Home ?? throw new InvalidOperationException("no colony map");

        internal static void Register()
        {
            if (AutoTest.Plan != "leavers") return;
            AutoTest.OnBegin.Add(Begin);
            AutoTest.BeforeSave.Add(() =>
            {
                Case("before the save", Stage, clear: false);
                Case("offered as a slave", Offered, clear: false);
                Case("unused relative", UnusedRelative, clear: false);
            });
            AutoTest.AfterReload.Add(() =>
            {
                mine.Clear(); // these are people of the game that was left
                Case("reload", Reloaded);
                Case("offered as a slave, reload", OfferedReloaded);
                Case("unused relative, reload", UnusedRelativeReloaded);
            });
            AutoTest.Checks.Add(Finish);
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add($"leavers {running}: {message}");
        }

        private static void Case(string name, Action body, bool clear = true)
        {
            cases++;
            running = name;
            try { body(); }
            catch (Exception e) { problems.Add($"leavers {name}: {e.GetType().Name}: {e.Message}"); }
            if (!clear) return;
            foreach (Pawn p in mine)
            {
                Comp.figures.RemoveAll(f => f.pawn == p);
                Comp.roots.RemoveAll(r => r.pawn == p);
                if (!p.Destroyed) p.Destroy();
            }
            Figures.ResetCache();
            mine.Clear();
        }

        private static void Begin()
        {
            Case("gave up", GaveUp);
            Case("banished at home", BanishedAtHome);
            Case("banished from a caravan", BanishedFromCaravan);
            Case("told by visitors", Told);
            Case("banished and taken back", TakenBack);
            Case("known before", KnownBefore);
            Case("known people off", KnownPeopleOff);
            Case("no home", NoHome);
            Case("home town of another people", TownLost);
            Case("sold", Sold);
            Case("banished, then sold", BanishedThenSold);
            Case("carried off", CarriedOff);
            Case("ghoul", Ghoul);
        }

        private static IEnumerable<string> Finish()
        {
            running = "reload";
            Expect(reloaded, "the reload case did not run");
            Case("one hook", OneHook);
            Case("removal", Removal);
            Log.Message($"[LivingWorld:test] leavers: {cases} cases, {problems.Count} problems");
            return problems;
        }

        // ---- fixtures ----

        private static List<Settlement> Towns() => Comp.livingStates.Where(s => FactionNews.IsLive(Comp, s.faction))
            .Select(s => s.settlements.FirstOrDefault(t => Commissions.IssuerTown(t.Settlement.ID, s.faction) == t.Settlement)?.Settlement).Where(t => t != null).ToList();

        private static Settlement Town() => Towns().FirstOrDefault() ?? throw new InvalidOperationException("no people with a town");

        private static CompSettlementLife Life(Settlement town) => town.GetComponent<CompSettlementLife>();

        /// <summary>A colonist on the colony's map, from this town (null: from nowhere).</summary>
        private static Pawn Colonist(Settlement from)
        {
            Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            mine.Add(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            if (from != null) Comp.roots.Add(new PawnRoot { pawn = p, settlementId = from.ID, settlementName = from.Label, factionId = from.Faction.loadID });
            return p;
        }

        private static void WalkOff(Pawn p) => p.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);

        private static List<string> Messages(Action run)
        {
            Verse.Messages.Clear(); // the game takes no message that already stands on the screen with the same words
            var before = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            run();
            return Find.Archive.ArchivablesListForReading.Where(a => !before.Contains(a)).OfType<Message>().Select(m => m.text).ToList();
        }

        private static string Text(string key, Pawn p, Settlement town) => key.Translate(p.Named("PAWN"), town.Label.Named("TOWN")).Resolve().CapitalizeFirst();

        private static int Entries(Figure f) => Comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonistWentHome && f != null && e.figures?.Contains(f.id) == true);

        /// <summary>What must hold of whoever went home, and that it was said once in the right words. Runs <paramref name="leave"/>, and the walk
        /// home when one set out (its words are the arrival's then).</summary>
        private static void GoesHome(Pawn p, Settlement town, bool banished, Action leave)
        {
            CompSettlementLife life = Life(town);
            (life.captiveNews, life.captiveNewsTick) = (CaptiveNews.None, FactionState.Never);
            int renown = Legends.Renown(Comp);
            bool walked = false;
            List<string> told = Messages(() =>
            {
                leave();
                walked = HomewardChecks.Walk(p);
            });
            string home = Text(walked ? "LW_Homeward_Arrived" : "LW_Left_Home", p, town), cast = Text(walked ? "LW_Homeward_ArrivedBanished" : "LW_Left_Banished", p, town);
            Expect(Homeward.TripOf(p) == null, "a trip home remains");
            Expect(p.Faction == town.Faction, $"of {p.Faction?.Name ?? "nobody"}, not of {town.Faction.Name}");
            Expect(Find.WorldPawns.Contains(p) && !p.Spawned && !p.Dead, "not among the world's people");
            Expect(told.Count(t => t == home) == (banished ? 0 : 1) && told.Count(t => t == cast) == (banished ? 1 : 0), "not told once in the right words: " + string.Join(" | ", told));
            Expect(life.captiveNews == (banished ? CaptiveNews.CastOut : CaptiveNews.None), $"the town heard {life.captiveNews}");
            Expect(Roots.Of(p) is { castOut: false }, "the home town is forgotten, or the banishing still stands");
            Figure f = Figures.Of(p);
            Expect(f is { role: FigureRole.FormerColonist, status: FigureStatus.Active } && f.homeId == town.ID && f.factionId == town.Faction.loadID && f.Available,
                $"no known person of the town: {f?.role} {f?.status}, home {f?.homeId}");
            Expect(Comp.figures.Count(x => x.pawn == p) == 1 && Entries(f) == 1, $"{Comp.figures.Count(x => x.pawn == p)} figures and {Entries(f)} lines in the Chronicle, not one each");
            Expect(Legends.Renown(Comp) == renown, "the colony gained renown by it");
            Expect(f == null || Figures.ShouldKeep(p) && !FriendsInside.IsInside(f, town), "the game may throw them away, or they weaken the town's defence like a freed captive");
        }

        /// <summary>The game's own result: some people, and not a word of ours.</summary>
        private static void StaysVanilla(Pawn p, Action leave)
        {
            int entries = Comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonistWentHome);
            List<string> told = Messages(leave);
            Expect(Find.WorldPawns.Contains(p) && p.Faction is { IsPlayer: false }, $"not what the game does: of {p.Faction?.Name ?? "nobody"}");
            Expect(!told.Any(t => Towns().Any(town => t == Text("LW_Left_Home", p, town) || t == Text("LW_Left_Banished", p, town))), "told as gone home: " + string.Join(" | ", told));
            Expect(Figures.Of(p) == null && Comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonistWentHome) == entries, "a known person, or a line in the Chronicle");
        }

        // ---- who goes home ----

        private static void GaveUp()
        {
            Settlement town = Town();
            Pawn p = Colonist(town);
            GoesHome(p, town, false, () => WalkOff(p));
        }

        private static void BanishedAtHome()
        {
            Settlement town = Town();
            Pawn p = Colonist(town);
            p.Name = new NameTriple("Felix", "von Schild", "von Schild"); // the game's messages begin with a capital all the same
            List<string> told = Messages(() => PawnBanishUtility.Banish(p, giveThoughts: false));
            Expect(p.Spawned && p.Faction == null && Figures.Of(p) == null && !told.Contains(Text("LW_Left_Banished", p, town)), "gone home while they still stand on the map");
            var life = Life(town);
            (life.sickKind, life.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
            bool walking = false;
            try
            {
                WalkOff(p);
                // On the road the shut town is still the destination: they wait before its gates, in the party's stock.
                walking = HomewardChecks.Walk(p, toGate: true);
                if (walking) Expect(Figures.Of(p) == null && !Find.WorldPawns.Contains(p) && Roots.Of(p) is { waiting: false }, "reported home behind shut gates, or left the party");
                else Expect(Figures.Of(p) == null && Roots.Of(p).waiting, "reported home behind shut gates");
            }
            finally { Sickness.Clear(life); }
            GoesHome(p, town, true, () => { if (!walking) Leavers.RetryHomes(Comp); });
        }

        private static void BanishedFromCaravan()
        {
            Settlement town = Town();
            Pawn p = Colonist(town), other = Colonist(null);
            Settlement mild = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Tile.Layer.IsRootSurface && !PawnBanishUtility.WouldBeLeftToDie(p, s.Tile))
                ?? throw new InvalidOperationException("every town lies where the banished would die"); // the game rolls dice then
            foreach (Pawn x in new[] { p, other }) x.DeSpawn();
            Caravan caravan = CaravanMaker.MakeCaravan(new[] { p, other }, Faction.OfPlayer, mild.Tile, addToWorldPawnsIfNotAlready: true);
            try
            {
                Expect(p.Faction == Faction.OfPlayer && Figures.Of(p) == null, "setting out with a caravan counts as leaving");
                GoesHome(p, town, true, () => PawnBanishUtility.Banish(p, giveThoughts: false));
                Expect(!p.IsCaravanMember() && other.IsCaravanMember() && other.Faction == Faction.OfPlayer, "the others of the caravan did not stay as they were");
            }
            finally
            {
                if (!caravan.Destroyed)
                {
                    caravan.RemoveAllPawns();
                    caravan.Destroy();
                }
            }
        }

        private static void Told()
        {
            Settlement town = Town();
            CompSettlementLife life = Life(town);
            Pawn p = Colonist(town);
            PawnBanishUtility.Banish(p, giveThoughts: false);
            WalkOff(p);
            Expect(VisitorStories.StoryOf(Comp, town) == HomeStory.KinCastOut, $"its visitors tell {VisitorStories.StoryOf(Comp, town)}");
            life.captiveNewsTick = Find.TickManager.TicksGame - GenDate.TicksPerDay * 30;
            Expect(VisitorStories.StoryOf(Comp, town) != HomeStory.KinCastOut, "its visitors still tell of it after thirty days");
            (life.captiveNews, life.captiveNewsTick) = (CaptiveNews.None, FactionState.Never);

            Pawn visitor = TestPeople.New(PawnKindDefOf.Colonist, town.Faction);
            mine.Add(visitor);
            VisitorStories.ApplyArrivalStory(visitor, (byte)HomeStory.KinCastOut);
            Expect(visitor.needs.mood.thoughts.memories.GetFirstMemoryOfDef(LWThoughtDefOf.LW_Visitor_KinCastOut) != null, "the visitors carry no thought of it");
            Expect(LWThoughtDefOf.LW_Visitor_KinCastOut.stages[0].description.Contains("someone from my town"), "the thought does not explain who was sent away");
            Expect("LW_Inspect_Story_KinCastOut".CanTranslate() && "LW_KnownVoices_StoryKinCastOut".CanTranslate() && "LW_FigureRole_FormerColonist".CanTranslate(), "the story or the role has no words");
            Expect(LWInteractionDefOf.LW_VisitorNewsKinCastOut != null, "visitors have no words for it when they talk");
        }

        private static void TakenBack()
        {
            Settlement town = Town();
            Pawn p = Colonist(town);
            PawnBanishUtility.Banish(p, giveThoughts: false);
            Expect(Roots.Of(p) is { castOut: true }, "the banishing is not kept until they are gone");
            p.SetFaction(Faction.OfPlayer);
            GoesHome(p, town, false, () => WalkOff(p));
        }

        private static void KnownBefore()
        {
            Settlement town = Town();
            Pawn p = TestPeople.New(PawnKindDefOf.Colonist, town.Faction);
            mine.Add(p);
            Figure f = Figures.Register(p, FigureRole.Merchant, town);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            p.SetFaction(Faction.OfPlayer);
            Expect(f.status == FigureStatus.Joined, $"precondition: a merchant who joined is {f.status}");
            Comp.roots.RemoveAll(r => r.pawn == p);
            Comp.roots.Add(new PawnRoot { pawn = p, settlementId = town.ID, settlementName = town.Label, factionId = town.Faction.loadID });
            GoesHome(p, town, false, () => WalkOff(p));
            Expect(Figures.Of(p) == f, "another figure for the same person");
        }

        private static void KnownPeopleOff()
        {
            Settlement town = Town();
            Pawn p = Colonist(town);
            bool on = LivingWorldMod.Settings.figures;
            LivingWorldMod.Settings.figures = false;
            try
            {
                bool walked = false;
                List<string> told = Messages(() =>
                {
                    WalkOff(p);
                    walked = HomewardChecks.Walk(p);
                });
                Expect(p.Faction == town.Faction && told.Count(t => t == Text(walked ? "LW_Homeward_Arrived" : "LW_Left_Home", p, town)) == 1, "without known people nobody goes home: " + string.Join(" | ", told));
                Expect(Figures.Of(p) == null, "a known person although the setting is off");
            }
            finally { LivingWorldMod.Settings.figures = on; }
        }

        // ---- who does not ----

        private static void NoHome()
        {
            Pawn p = Colonist(null);
            StaysVanilla(p, () => WalkOff(p));
            Pawn banished = Colonist(null);
            PawnBanishUtility.Banish(banished, giveThoughts: false);
            StaysVanilla(banished, () => WalkOff(banished));
        }

        private static void TownLost()
        {
            Settlement town = Town();
            Pawn p = Colonist(town);
            Roots.Of(p).factionId = Comp.livingStates.First(s => FactionNews.IsLive(Comp, s.faction) && s.faction != town.Faction).factionId;
            StaysVanilla(p, () => WalkOff(p));
            Pawn homeless = Colonist(town);
            Roots.Of(homeless).settlementId = int.MaxValue - 5;
            StaysVanilla(homeless, () => WalkOff(homeless));
        }

        /// <summary>The game takes whoever is sold out of every people, as it does with the banished, and a trade ship passes them to the world like that.</summary>
        private static void Sold()
        {
            Settlement town = Town();
            Pawn p = Colonist(town);
            p.PreTraded(TradeAction.PlayerSells, Home.mapPawns.FreeColonistsSpawned.First(c => c != p), town);
            Expect(p.Faction == null, "precondition: whoever is sold has no people");
            if (p.Spawned) p.DeSpawn();
            StaysVanilla(p, () => Find.WorldPawns.PassToWorld(p));
        }

        private static void BanishedThenSold()
        {
            Settlement town = Town();
            Pawn p = Colonist(town);
            PawnBanishUtility.Banish(p, giveThoughts: false);
            p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            p.PreTraded(TradeAction.PlayerSells, Home.mapPawns.FreeColonistsSpawned.First(c => c != p), town);
            if (p.Spawned) p.DeSpawn();
            StaysVanilla(p, () => Find.WorldPawns.PassToWorld(p));
        }

        private static void CarriedOff()
        {
            Settlement town = Town();
            Pawn p = Colonist(town);
            Faction foe = Towns().Select(t => t.Faction).First(f => f != town.Faction);
            List<string> told = Messages(() => foe.kidnapped.Kidnap(p, null));
            Expect(p.Faction == Faction.OfPlayer && foe.kidnapped.KidnappedPawnsListForReading.Contains(p) && Figures.Of(p) == null && !told.Contains(Text("LW_Left_Home", p, town)),
                "whoever raiders carried off went home");
            foe.kidnapped.RemoveKidnappedPawn(p);
        }

        private static void Ghoul()
        {
            if (!ModsConfig.AnomalyActive) return;
            Settlement town = Town();
            Pawn p = Colonist(town);
            MutantUtility.SetPawnAsMutantInstantly(p, MutantDefOf.Ghoul);
            List<string> told = Messages(() => WalkOff(p));
            Expect(Figures.Of(p) == null && !told.Contains(Text("LW_Left_Home", p, town)), "a town took a ghoul back");
        }

        // ---- the save ----

        private static void Stage()
        {
            Settlement town = Town();
            Pawn home = Colonist(town), banished = Colonist(town);
            WalkOff(home);
            HomewardChecks.Walk(home); // home before the save: the walk itself across a save is the homeward plan's case
            PawnBanishUtility.Banish(banished, giveThoughts: false);
            (homeId, banishedId) = (home.thingIDNumber, banished.thingIDNumber);
        }

        /// <summary>Banished before the save, off the map after it: it is still a banishing. Who was home is still known there.</summary>
        private static void Reloaded()
        {
            reloaded = true;
            Pawn home = Comp.figures.Find(f => f.pawn?.thingIDNumber == homeId)?.pawn;
            Pawn banished = Home.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == banishedId);
            if (home != null) mine.Add(home);
            Expect(home != null && Figures.Of(home) is { role: FigureRole.FormerColonist, Available: true }, "whoever went home before the save is no known person after it");
            if (banished == null) throw new InvalidOperationException("the banished colonist is not on the map after the reload");
            mine.Add(banished);
            Settlement town = LivingWorldComponent.WorldObjectById(Roots.Of(banished).settlementId) as Settlement;
            GoesHome(banished, town, true, () => WalkOff(banished));
        }

        /// <summary>Merchants on the road whose goods the game fills with a former colonist nobody has a home for. The trade is opened and nothing bought: they live on in the world with their family.</summary>
        private static void Offered()
        {
            Settlement town = Towns().FirstOrDefault(t => !t.Faction.HostileTo(Faction.OfPlayer)) ?? throw new InvalidOperationException("no town that trades with the colony");
            Pawn p = Colonist(null), parent = Colonist(null);
            p.relations.AddDirectRelation(PawnRelationDefOf.Parent, parent);
            p.records.RecordsTickMothballed(GenDate.TicksPerDay); // a day in the colony
            (offeredId, parentId) = (p.thingIDNumber, parent.thingIDNumber);
            WalkOff(p);
            p.SetFaction(town.Faction);
            Expect(PawnUtility.EverBeenColonistOrTameAnimal(p) && !Figures.ShouldKeep(p) && Find.WorldPawns.GetSituation(p) == WorldPawnSituation.Free,
                "precondition: no former colonist whom the game may hand out again");
            var slaves = new OneSlave { wanted = p };
            WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_Merchants, town.Faction, town, null);
            party.SetTraderKind(new TraderKindDef { defName = "LW_Test_Slaver", label = "slaver", stockGenerators = { slaves } });
            try
            {
                Expect(party.CanTradeNow, "precondition: the merchants do not trade");
                TradeSession.SetupWith(party, parent, false);
                Expect(slaves.drawn == p, $"precondition: the game picked {slaves.drawn?.LabelShort ?? "nobody"}, not the former colonist");
                Expect(!party.Goods.OfType<Pawn>().Any(), "people are for sale on the road");
            }
            finally
            {
                TradeSession.Close();
                party.Disband();
            }
            Expect(!p.Discarded && !p.Destroyed && Find.WorldPawns.Contains(p), "a former colonist whom nobody bought is gone for good");
            Expect(p.relations.DirectRelationExists(PawnRelationDefOf.Parent, parent), "a former colonist whom nobody bought has lost their family");
        }

        private static void UnusedRelative()
        {
            Pawn child = Colonist(null);
            Faction faction = Town().Faction;
            Pawn parent = TestPeople.New(PawnKindDefOf.Colonist, faction);
            Pawn stranger = TestPeople.New(PawnKindDefOf.Colonist, faction);
            child.relations.AddDirectRelation(PawnRelationDefOf.Parent, parent);
            (relativeId, childId) = (parent.thingIDNumber, child.thingIDNumber);
            Expect(!PawnUtility.EverBeenColonistOrTameAnimal(parent) && !Figures.ShouldKeep(parent), "the parent already has protection");
            WorldPawns world = Find.WorldPawns;
            int before = world.ForcefullyKeptPawns.Count;
            foreach (Pawn p in new[] { parent, stranger }) world.PassToWorld(p, Interception.Unused(p));
            Expect(world.Contains(parent) && child.relations.DirectRelationExists(PawnRelationDefOf.Parent, parent),
                "the parent did not return to the world with their family tie");
            Expect(stranger.Discarded && !world.Contains(stranger), "the unrelated stranger stayed too");
            // A colonist on the map need not be among the world pawns whose relatives the game protects.
            string Reason() => world.gc.AccumulatePawnGCDataImmediate().TryGetValue(parent, out string why) ? why : "discard";
            string kept = Reason();
            Expect(kept != "discard" && kept != "RandomlyKept", $"the next world pawn cleanup can lose the parent ({kept})");
            bool pinned = world.ForcefullyKeptPawns.Remove(parent);
            string ordinary;
            try { ordinary = Reason(); }
            finally { if (pinned) world.ForcefullyKeptPawns.Add(parent); }
            Log.Message($"[LivingWorld:test] unused parent and stranger: {world.ForcefullyKeptPawns.Count - before} extra kept, parent {kept}, without protection {ordinary}");
        }

        private static void UnusedRelativeReloaded()
        {
            Pawn parent = Find.WorldPawns.AllPawnsAlive.FirstOrDefault(x => x.thingIDNumber == relativeId);
            Pawn child = Home.mapPawns.AllPawnsSpawned.FirstOrDefault(x => x.thingIDNumber == childId);
            if (parent != null)
            {
                Find.WorldPawns.RemovePawn(parent);
                mine.Add(parent);
            }
            if (child != null) mine.Add(child);
            Expect(parent != null && child != null && child.relations.DirectRelationExists(PawnRelationDefOf.Parent, parent),
                "the colonist lost their parent over a load");
        }

        private static void OfferedReloaded()
        {
            Pawn p = Find.WorldPawns.AllPawnsAlive.FirstOrDefault(x => x.thingIDNumber == offeredId);
            Pawn parent = Home.mapPawns.AllPawnsSpawned.FirstOrDefault(x => x.thingIDNumber == parentId);
            if (p != null) mine.Add(p);
            if (parent != null) mine.Add(parent);
            Expect(p != null, "the former colonist is not among the world's people after the reload");
            Expect(parent != null, "the parent is not on the colony's map after the reload");
            Expect(p != null && parent != null && p.relations.DirectRelationExists(PawnRelationDefOf.Parent, parent), "the family tie is gone after the reload");
        }

        /// <summary>One slave asked for as the game's own slavers do (StockGenerator_Slaves), only that the game is sure to pick the one <see cref="wanted"/>.</summary>
        private sealed class OneSlave : StockGenerator
        {
            internal Pawn wanted, drawn;

            public override IEnumerable<Thing> GenerateThings(PlanetTile forTile, Faction faction = null)
            {
                yield return drawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Slave, wanted.Faction, PawnGenerationContext.NonPlayer, forTile,
                    forceGenerateNewPawn: false, canGeneratePawnRelations: true, validatorPreGear: x => x == wanted, minChanceToRedressWorldPawn: 1f));
            }

            public override bool HandlesThingDef(ThingDef thingDef) => thingDef.category == ThingCategory.Pawn && thingDef.race.Humanlike;
        }

        private static void OneHook()
        {
            int prefixes = Harmony.GetPatchInfo(AccessTools.Method(typeof(Pawn), nameof(Pawn.Notify_PassedToWorld)))?.Prefixes.Count(p => p.owner == LivingWorldStartup.HarmonyId) ?? 0;
            Expect(prefixes == 1, $"{prefixes} prefixes of ours where the game picks a people, not one for the guest heir and the leavers together");
        }

        private static void Removal()
        {
            Settlement town = Town();
            Pawn p = Colonist(town), banished = Colonist(town);
            Comp.preparedForRemoval = true;
            try
            {
                StaysVanilla(p, () => WalkOff(p));
                PawnBanishUtility.Banish(banished, giveThoughts: false);
                StaysVanilla(banished, () => WalkOff(banished));
            }
            finally { Comp.preparedForRemoval = false; }
        }
    }
}
