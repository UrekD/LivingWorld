using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Plan "ward": the heir of a ruling house lives with the colony for a season and goes home as the heir.</summary>
    internal static class WardChecks
    {
        private static readonly List<string> problems = new();
        private static int cases;
        /// <summary>The case that runs, named in every message.</summary>
        private static string running;
        private static bool reloaded;
        private static string saved;
        /// <summary>Peoples whose house a case changed for good: later cases take others while there are any.</summary>
        private static readonly HashSet<int> used = new();
        private static readonly MethodInfo arrive = AccessTools.Method(typeof(WorldParty), "Arrive");
        /// <summary>Relations a case changed, put back after it.</summary>
        private static readonly List<(FactionRelation relation, FactionRelationKind kind, int goodwill)> relations = new();

        /// <summary>The rule's own distance: as far as a seat may lie from the colony.</summary>
        private static readonly float MaxTiles = (float)AccessTools.Field(typeof(Wards), "MaxTiles").GetRawConstantValue();

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static Map Home => Neighbourhood.Home ?? throw new InvalidOperationException("no colony map");

        internal static void Register()
        {
            if (AutoTest.Plan != "ward") return;
            AutoTest.OnBegin.Add(Begin);
            AutoTest.BeforeSave.Add(() => Case("before the save", Stage, clear: false));
            AutoTest.AfterReload.Add(() => Case("reload", Reloaded));
            AutoTest.Checks.Add(Finish);
        }

        /// <summary>Plan "ward-reach": how many houses have their seat in reach of a colony. It counts and never fails.</summary>
        internal static void RegisterReach() => AutoTest.OnBegin.Add(Reach);

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add($"ward {running}: {message}");
        }

        private static void Case(string name, Action body, bool clear = true)
        {
            cases++;
            running = name;
            try { body(); }
            catch (Exception e) { problems.Add($"ward {name}: {e.GetType().Name}: {e.Message}"); }
            if (!clear) return;
            try { Clear(); }
            catch (Exception e) { problems.Add($"ward {name}, clean-up: {e.GetType().Name}: {e.Message}"); }
        }

        /// <summary>The cases at the colony's door run first, while its people live and no raid stands on the map.</summary>
        private static void Begin()
        {
            Case("not replaced", NotReplaced);
            Case("no", No);
            Case("distance", OutOfReach);
            Case("offer withdrawn", Withdrawn);
            Case("arrives", Arrives);
            Case("turns back", TurnsBack);
            Case("fetched", Fetched);
            Case("changed before pickup", ChangedBeforePickup);
            Case("early", Early);
            Case("siege", Siege);
            Case("labour", Labour);
            Case("held", Held);
            Case("carried off and ransomed", Ransomed);
            Case("ruler dies during the offer", RulerDiesOffered);
            Case("ruler dies on the road", RulerDiesOnRoad);
            Case("ruler dies during the stay", RulerDies);
        }

        private static IEnumerable<string> Finish()
        {
            running = "reload";
            Expect(reloaded, "the reload case did not run");
            Case("goes home", GoesHome);
            Case("rules later", RulesLater);
            Case("dies", Dies);
            Case("banished", Banished);
            Case("executed", () => Death(true, (w, killer) => ExecutionUtility.DoExecutionByCut(killer, w.pawn)));
            Case("shot", () => Death(true, (w, killer) => w.pawn.Kill(Shot(killer, w.pawn))));
            Case("beaten", () => Death(true, (w, killer) => w.pawn.Kill(new DamageInfo(DamageDefOf.Cut, 50f, 999f, -1f, killer))));
            Case("bled out", () => Death(true, (w, killer) => DieAfterDowning(w, Shot(killer, w.pawn))));
            Case("infection after a blow", () => Death(false, (w, killer) =>
                DieAfterDowning(w, Shot(killer, w.pawn), HediffDefOf.WoundInfection)));
            Case("blood loss after a blow", () => Death(true, (w, killer) =>
                DieAfterDowning(w, Shot(killer, w.pawn), HediffDefOf.BloodLoss)));
            Case("fatal downing injury", () => Death(true, (w, killer) =>
                DieAfterDowning(w, Shot(killer, w.pawn), HediffDefOf.Cut)));
            Case("harvested", () => Death(true, (w, _) =>
            {
                CureHeart(w.pawn); // the house's own heir may be born with a sick one, and that is the case of a sick part
                Operate(w.pawn);
            }));
            Case("starved in a cell", () => Death(true, (w, _) =>
            {
                w.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                Starve(w.pawn);
            }));
            Case("starved in freedom", () => Death(false, (w, _) => Starve(w.pawn)));
            Case("ill in a cell", () => Death(false, (w, _) =>
            {
                w.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                w.pawn.Kill(null);
            }));
            Case("stray shot", () => Death(false, (w, killer) => w.pawn.Kill(Shot(killer, killer))));
            Case("bled out from a stray shot", () => Death(false, (w, killer) => DieAfterDowning(w, Shot(killer, killer))));
            Case("in a rage", () => Death(false, (w, killer) =>
            {
                if (!w.pawn.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.Berserk, forced: true, forceWake: true)) throw new InvalidOperationException("he does not rage");
                w.pawn.Kill(Shot(killer, w.pawn));
            }));
            Case("raid", () => Death(false, (w, _) =>
            {
                Pawn raider = Foe(w).leader;
                w.pawn.Kill(Shot(raider, w.pawn));
            }));
            Case("surgery on a sick part", () => Death(false, (w, _) =>
            {
                w.pawn.health.AddHediff(HediffDefOf.Cut, Heart(w.pawn));
                Operate(w.pawn);
            }));
            Case("carried off for good", TakenForGood);
            Case("sold", Sold);
            Case("carried off by his own", TakenHome);
            Case("ran off", () => RanOff(false));
            Case("ran off after a wedding", () => RanOff(true));
            Case("changed", Changed);
            Case("title of his own house", Titled);
            Case("dies when called", DiesCalled);
            Case("steward keeps their name", StewardName);
            Case("house splits away", SplitsAway);
            Case("house loses its seat", LosesSeat);
            Case("removal", Removal);
            Log.Message($"[LivingWorld:test] ward: {cases} cases, {problems.Count} problems");
            return problems;
        }

        // ---- fixtures ----

        private static void Day()
        {
            Houses.Reconcile(Comp);
            Oaths.Reconcile(Comp);
            Wards.DailyStep(Comp);
        }

        /// <summary>The next case begins without a guest: whoever is here goes home, and no house has raised anybody.</summary>
        internal static void Clear()
        {
            foreach (WardRecord w in Comp.lw_ward?.ToArray() ?? Array.Empty<WardRecord>())
            {
                if (w.state == WardState.Staying) GoHome(w);
                Wards.Decline(w.id);
                Comp.lw_ward?.Remove(w);
            }
            foreach (WorldParty p in WorldParty.All.Where(Wards.Is).ToList()) p.Disband();
            PutBack(0);
            Comp.lw_ties?.RemoveAll(t => t.kind == HouseTieKind.Raised);
            Houses.Reconcile(Comp);
        }

        /// <summary>A people with a ruling house, a seat and an heir at home.</summary>
        internal static FactionState People(int towns = 1, bool friendly = false, bool foeFirst = false)
        {
            SeatChecks.PrepareHeirs(Comp);
            return Comp.factionStates.Where(s => s.faction is { defeated: false, IsPlayer: false, leader: not null } && !s.pendingNewHouse
                    && Houses.For(s) is { } r && Houses.SeatTown(Comp, r) != null && Houses.HeirAlive(Comp, r) && r.HeirFigure(Comp).Available
                    && (!friendly || s.faction.HasGoodwill && !s.faction.def.permanentEnemy)
                    && s.settlements.Count(t => Rebellion.OwnedTown(t, s.faction)) >= towns)
                .OrderBy(s => foeFirst && !s.faction.def.permanentEnemy ? 1 : 0).ThenBy(s => used.Contains(s.factionId) ? 1 : 0).FirstOrDefault()
                ?? throw new InvalidOperationException($"no people with a ruling house, an heir at home and {towns} towns");
        }

        internal static void Relate(Faction f, FactionRelationKind kind, int goodwill)
        {
            foreach (FactionRelation relation in new[] { f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(f) })
            {
                relations.Add((relation, relation.kind, relation.baseGoodwill));
                (relation.kind, relation.baseGoodwill) = (kind, goodwill);
            }
            foreach (Map map in Find.Maps) map.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, f);
        }

        /// <summary>The relations as they were when the list held this many.</summary>
        private static void PutBack(int count)
        {
            for (int i = relations.Count - 1; i >= count; i--)
                (relations[i].relation.kind, relations[i].relation.baseGoodwill) = (relations[i].kind, relations[i].goodwill);
            relations.RemoveRange(count, relations.Count - count);
        }

        /// <summary>A people whose house may ask, at peace with the colony for the case. Where the world put its seat out of reach, the seat moves
        /// to another of its towns, or to a new one.</summary>
        private static FactionState Asker(ICollection<int> except = null)
        {
            SeatChecks.PrepareHeirs(Comp);
            if (OldEnough()) SeatChecks.PrepareHeirs(Comp);
            var not = new List<string>();
            foreach (FactionState fs in Comp.factionStates.OrderBy(s => used.Contains(s.factionId) ? 1 : 0).ToList())
            {
                if (fs.faction is not { defeated: false, IsPlayer: false, leader: not null } || except?.Contains(fs.factionId) == true || Houses.For(fs) is not { } house) continue;
                int before = relations.Count;
                Relate(fs.faction, FactionRelationKind.Neutral, 50);
                if (Wards.CanAsk(Comp, house)) return fs;
                if (MayAsk(fs, house) && Town(fs, 0f, MaxTiles) is { } town)
                {
                    MoveSeat(fs, town);
                    if (Wards.CanAsk(Comp, house)) return fs;
                }
                Figure heir = house.HeirFigure(Comp);
                not.Add($"{fs.faction.Name} (peace {!fs.faction.def.permanentEnemy && fs.faction.HasGoodwill}, new house {fs.pendingNewHouse}, heir {heir?.name ?? "none"}, "
                    + $"alive {Houses.HeirAlive(Comp, house)}, at home {heir?.Available == true}, downed {heir?.pawn?.Downed == true}, ruler {fs.faction.leader.ageTracker.AgeBiologicalYears})");
                PutBack(before);
            }
            throw new InvalidOperationException("no house can ask for its heir, wherever its seat is: " + string.Join("; ", not));
        }

        /// <summary>An heir who has just taken the seat is often too young for a grown heir of their own, and an earlier case leaves such rulers: they age until
        /// the house can have one. True when somebody did.</summary>
        private static bool OldEnough()
        {
            bool aged = false;
            foreach (FactionState fs in Comp.factionStates)
            {
                if (fs.faction is not { defeated: false, IsPlayer: false, leader: { } ruler } || Houses.For(fs) is not { } house || Houses.HeirAlive(Comp, house)) continue;
                float age = ruler.ageTracker.AgeBiologicalYearsFloat, needed = age;
                bool Enough() => Houses.HeirLimits(ruler.kindDef, needed, fs.faction.ideos?.PrimaryIdeo?.SupremeGender, out _, out _);
                while (!Enough() && needed < 100f) needed++;
                if (needed <= age || !Enough()) continue;
                ruler.ageTracker.AgeBiologicalTicks = (long)(needed * GenDate.TicksPerYear);
                Log.Message($"[LivingWorld:test] ward {running}: {ruler.LabelShort} of {fs.faction.Name} is now {needed:F0} years old, not {age:F0}");
                aged = true;
            }
            return aged;
        }

        /// <summary>A people that can be at peace with the colony, with the heir at home: only the seat is left to look at.</summary>
        private static bool MayAsk(FactionState fs, HouseRecord house) =>
            !fs.faction.def.permanentEnemy && fs.faction.HasGoodwill && !fs.pendingNewHouse && Houses.HeirAlive(Comp, house) && house.HeirFigure(Comp).Available;

        /// <summary>How far a town lies by the rule's measure; nobody can walk an infinite distance.</summary>
        private static float Distance(PlanetTile from, PlanetTile to) =>
            to.Layer == from.Layer && Find.WorldReachability.CanReach(from, to) ? Find.WorldGrid.ApproxDistanceInTiles(from, to) : float.PositiveInfinity;

        /// <summary>The people's nearest town more than <paramref name="over"/> and at most <paramref name="most"/> tiles from the colony, else a new one there, else null.</summary>
        private static Settlement Town(FactionState fs, float over, float most)
        {
            bool Fits(PlanetTile tile) => Distance(Home.Tile, tile) is var tiles && tiles > over && tiles <= most;
            CompSettlementLife own = fs.settlements.Where(t => Rebellion.OwnedTown(t, fs.faction) && !Sickness.Shut(t) && Fits(t.Settlement.Tile))
                .OrderBy(t => Distance(Home.Tile, t.Settlement.Tile)).FirstOrDefault();
            if (own != null) return own.Settlement;
            var around = new List<PlanetTile>();
            Territory.PassableWithin(Home.Tile, Mathf.CeilToInt(most) + 10, around);
            foreach (PlanetTile tile in around)
            {
                if (Find.WorldObjects.AnyWorldObjectAt(tile) || !TileFinder.IsValidTileForNewSettlement(tile) || !Fits(tile)) continue;
                Settlement made = SettlementOps.Found(fs.faction, tile, 300f);
                CompSettlementLife life = made.GetComponent<CompSettlementLife>();
                if (!fs.settlements.Contains(life)) fs.settlements.Add(life); // the daily lists would have it tomorrow
                Log.Message($"[LivingWorld:test] ward {running}: {fs.faction.Name} founded {made.Label}");
                return made;
            }
            return null;
        }

        /// <summary>The house rules from this town, also after the next daily steps: its ruler lives there, or it is the largest town (Houses.SeatOf).</summary>
        private static void MoveSeat(FactionState fs, Settlement town)
        {
            if (Figures.Of(fs.faction.leader) is { } ruler) (ruler.homeId, ruler.homeName) = (town.ID, town.Label);
            else town.GetComponent<CompSettlementLife>().population = fs.settlements.Max(t => t.population) + 1f;
            Houses.Reconcile(Comp);
            if (Houses.SeatTown(Comp, Houses.For(fs)) != town) throw new InvalidOperationException($"the seat of {fs.faction.Name} did not move to {town.Label}");
            Log.Message($"[LivingWorld:test] ward {running}: the seat of {fs.faction.Name} is now {town.Label}, {Distance(Home.Tile, town.Tile):F0} tiles from the colony");
        }

        private static ChoiceLetter_WardOffer LetterOf(WardRecord w) =>
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_WardOffer>().FirstOrDefault(l => l.wardId == w.id);

        private static WorldParty PartyOf(WardRecord w) => WorldParty.All.FirstOrDefault(p => Wards.Is(p) && !p.Destroyed && p.ID == w.partyId);

        /// <summary>The group reaches the end of its road: the colony's door, or its own town on the way home.</summary>
        private static void Arrive(WorldParty p)
        {
            if (p.holdState != ArrivalHold.Waiting)
            {
                p.Tile = p.GoalTile;
                p.ResumeCrossing();
            }
            p.holdCheckTick = -1; // the hour between two looks is over
            arrive.Invoke(p, null);
        }

        /// <summary>The heir of a people that may ask, accepted by the letter's own choice and on the road.</summary>
        private static WardRecord Accepted(FactionState fs)
        {
            WardRecord w = Wards.Ask(Comp, Houses.For(fs));
            string label = "LW_Ward_Accept".Translate(w.pawn.LabelShort.Named("HEIR")).Resolve();
            DiaOption welcome = LetterOf(w).Choices.First(o => (string)AccessTools.Field(typeof(DiaOption), "text").GetValue(o) == label);
            welcome.action();
            if (w.state != WardState.Coming || PartyOf(w)?.Passengers.Contains(w.pawn) != true) throw new InvalidOperationException($"the accepted heir is not on the road ({w.state})");
            return w;
        }

        private static List<string> Messages(Action run)
        {
            Verse.Messages.Clear(); // the game takes no message that already stands on the screen with the same words, as when the same heir comes home in two cases
            var before = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            run();
            return Find.Archive.ArchivablesListForReading.Where(a => !before.Contains(a)).OfType<Message>().Select(m => m.text).ToList();
        }

        private static string Text(string key, WardRecord w, string seat) =>
            key.Translate(w.pawn.LabelShort.Named("HEIR"), w.house.Named("HOUSE"), seat.Named("SEAT")).Resolve();

        /// <summary>The heir stands on the colony's map and joins, without the road there.</summary>
        internal static WardRecord Place(FactionState fs)
        {
            HouseRecord house = Houses.For(fs);
            Figure heir = house.HeirFigure(Comp);
            Find.WorldPawns.RemovePawn(heir.pawn);
            GenSpawn.Spawn(heir.pawn, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            var w = new WardRecord
            {
                id = Comp.NextId(), houseId = house.id, house = house.house, factionId = fs.factionId, figureId = heir.id, pawn = heir.pawn, state = WardState.Coming,
            };
            (Comp.lw_ward ??= new List<WardRecord>()).Add(w);
            if (!Wards.Join(w)) throw new InvalidOperationException("the heir did not join");
            return w;
        }

        private static void GoHome(WardRecord w)
        {
            Wards.HandBack(Comp, w);
            if (w.pawn.Spawned) w.pawn.DeSpawn();
            if (!Find.WorldPawns.Contains(w.pawn)) Find.WorldPawns.PassToWorld(w.pawn);
            Wards.End(Comp, w);
        }

        /// <summary>He is a free colonist and still the living heir of the house, after two more days.</summary>
        private static void StillHeir(WardRecord w, string when)
        {
            Day();
            Day();
            HouseRecord house = Houses.ById(Comp, w.houseId);
            Figure heir = Figures.ById(w.figureId);
            Expect(w.pawn.Faction == Faction.OfPlayer && w.pawn.IsFreeColonist, $"{when}: the guest is of {w.pawn.Faction?.Name ?? "nobody"}, no free colonist");
            Expect(house?.heirId == w.figureId, $"{when}: the house has another heir, {house?.HeirFigure(Comp)?.name ?? "nobody"}");
            Expect(heir?.status == FigureStatus.Active, $"{when}: the heir's figure is {heir?.status.ToString() ?? "gone"}, not Active");
            string line = house?.SeatLine(Comp) ?? "";
            Expect(line == "" || heir != null && line.Contains(heir.name), $"{when}: the seat does not name its heir: {line}");
        }

        /// <summary>He is home: of his people, among the world's people, the living heir, with one tie to the house.</summary>
        private static void IsHome(WardRecord w)
        {
            Day();
            Day();
            Pawn p = w.pawn;
            HouseRecord house = Houses.ById(Comp, w.houseId);
            Figure heir = Figures.ById(w.figureId);
            Expect(Comp.lw_ward.Count == 0, "the record outlived his way home");
            Expect(p.Faction?.loadID == w.factionId && Find.WorldPawns.Contains(p) && !p.Spawned, $"he is of {p.Faction?.Name ?? "nobody"}, not at home with his people");
            Expect(heir?.status == FigureStatus.Active && house?.heirId == w.figureId && Houses.HeirAlive(Comp, house), $"he is not the active heir any more ({heir?.status})");
            Expect(p.kindDef == p.Faction?.leader?.kindDef, $"he went home as {p.kindDef?.defName}, not as one of the ruler's kind");
            List<HouseTie> raised = Comp.lw_ties?.FindAll(t => t.kind == HouseTieKind.Raised && t.pawnId == p.thingIDNumber) ?? new List<HouseTie>();
            Expect(raised.Count == 1 && raised[0].houseId == w.houseId, $"{raised.Count} ties with the house that raised him here, not one");
        }

        private static bool Recorded(ChronicleEventDef def, Figure f) => Comp.chronicle.entries.Exists(e => e.def == def && e.figures?.Contains(f.id) == true);

        // ---- the record and the two exceptions ----

        private static void NotReplaced()
        {
            WardRecord w = Place(People());
            Figure heir = Figures.ById(w.figureId);
            StillHeir(w, "after two days");
            Expect(!Recorded(LWChronicleDefOf.LW_FigureJoined, heir), "the Chronicle says he joined the colony for good");
            Expect(Roots.Of(w.pawn) == null, "a home town and maybe a parent were made for a guest");
            w.pawn.Name = new NameTriple("Guest", null, "Married");
            StillHeir(w, "after a wedding");
        }

        private static void GoesHome()
        {
            FactionState fs = People();
            WardRecord w = Place(fs);
            int goodwill = fs.faction.PlayerGoodwill;
            w.pawn.Name = new NameTriple("Guest", null, "Married");
            GoHome(w);
            Expect(w.pawn.Name is NameTriple n && n.Last == w.house, $"he went home as {w.pawn.Name}, without the name of the house");
            Expect(fs.faction.PlayerGoodwill == goodwill, "his way home moved the goodwill");
            IsHome(w);
        }

        private static void Dies()
        {
            FactionState fs = People();
            WardRecord w = Place(fs);
            Figure heir = Figures.ById(w.figureId);
            int goodwill = fs.faction.PlayerGoodwill;
            float grudge = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
            bool armed = WarDead.Armed;
            try
            {
                WarDead.Armed = true;
                w.pawn.Kill(null);
            }
            finally { WarDead.Armed = armed; }
            Expect(Comp.lw_ward.Count == 0 && heir.status == FigureStatus.Dead, $"the record outlived the guest, or his figure is {heir.status}");
            Expect(fs.faction.PlayerGoodwill == goodwill && Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer) == grudge, "a death nobody caused cost something");
            Expect(Recorded(LWChronicleDefOf.LW_GuestHeirDied, heir) && !Recorded(LWChronicleDefOf.LW_GuestHeirKilled, heir), "the Chronicle does not mourn him, or blames the colony");
            Expect(WarDead.For(w.pawn) == null && !Recorded(LWChronicleDefOf.LW_FigureDied, heir), "he was treated as a foreigner who died at the colony");
            Day();
            Expect(Houses.For(fs) is { } house && house.heirId != w.figureId && Houses.HeirAlive(Comp, house), "the house named no new heir");
            w.pawn.Corpse?.Destroy();
        }

        private static void Banished()
        {
            FactionState fs = People();
            WardRecord w = Place(fs);
            int goodwill = fs.faction.PlayerGoodwill;
            float grudge = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
            w.pawn.SetFaction(null);
            List<string> told = Messages(Day);
            Expect(told.Count(t => t == Text("LW_Ward_Lost", w, "")) == 1, "nobody said once that the house takes another heir: " + string.Join(" | ", told));
            Expect(fs.faction.PlayerGoodwill == goodwill && Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer) == grudge, "sending him away cost something");
            Expect(Comp.lw_ward.Count == 0, "the record outlived his banishment");
            Expect(Houses.For(fs) is { } house && house.heirId != w.figureId && Houses.HeirAlive(Comp, house), "the house waits for an heir the colony sent away");
            w.pawn.Destroy();
        }

        // ---- whose hand it was ----

        private static DamageInfo Shot(Thing by, Thing meant) =>
            new DamageInfo(DamageDefOf.Bullet, 50f, 999f, -1f, by, null, null, DamageInfo.SourceCategory.ThingOrUnknown, meant);

        private static Faction Foe(WardRecord w) => Comp.factionStates.Select(s => s.faction)
            .First(f => f is { defeated: false, IsPlayer: false, leader: not null } && f.loadID != w.factionId);

        private static BodyPartRecord Heart(Pawn p) => p.health.hediffSet.GetNotMissingParts().First(r => r.def == BodyPartDefOf.Heart);

        private static void CureHeart(Pawn p)
        {
            foreach (Hediff sick in p.health.hediffSet.hediffs.Where(h => h.Part?.def == BodyPartDefOf.Heart).ToList())
            {
                Log.Message($"[LivingWorld:test] ward {running}: the heart of {p.LabelShort} is cured of {sick.def.defName}");
                p.health.RemoveHediff(sick);
            }
        }

        private static void Operate(Pawn p) => RecipeDefOf.RemoveBodyPart.Worker.ApplyOnPawn(p, Heart(p), null, null, null);

        private static void Starve(Pawn p)
        {
            Hediff hunger = HediffMaker.MakeHediff(HediffDefOf.Malnutrition, p);
            hunger.Severity = 1f;
            p.health.AddHediff(hunger);
        }

        /// <summary>A shot downs the guest. They die later without a further blow.</summary>
        private static void DieAfterDowning(WardRecord w, DamageInfo shot, HediffDef cause = null)
        {
            Hediff injury = HediffMaker.MakeHediff(HediffDefOf.Cut, w.pawn, Heart(w.pawn));
            AccessTools.Method(typeof(Pawn_HealthTracker), "MakeDowned").Invoke(w.pawn.health, new object[] { shot, injury });
            w.pawn.Kill(null, cause == null ? null : cause == injury.def ? injury : HediffMaker.MakeHediff(cause, w.pawn));
        }

        /// <summary>He dies this way while he lives with the colony: blamed once with goodwill, a grudge and the Chronicle, or mourned for nothing.</summary>
        private static void Death(bool blamed, Action<WardRecord, Pawn> kill)
        {
            FactionState fs = People(friendly: true);
            Relate(fs.faction, FactionRelationKind.Neutral, 50);
            WardRecord w = Place(fs);
            if (ModsConfig.BiotechActive && w.pawn.genes?.GetGene(GeneDefOf.Deathless) is { } deathless) w.pawn.genes.RemoveGene(deathless); // hunger and surgery would not kill them
            Figure heir = Figures.ById(w.figureId);
            Pawn killer = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(killer, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            int goodwill = fs.faction.PlayerGoodwill;
            float grudge = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
            bool armed = WarDead.Armed;
            try
            {
                WarDead.Armed = true;
                List<string> told = Messages(() => kill(w, killer));
                if (!w.pawn.Dead) throw new InvalidOperationException("he lives");
                int after = fs.faction.PlayerGoodwill;
                float held = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
                Expect(blamed ? after < goodwill && Mathf.Abs(held - grudge - Wards.BlameGrudge) <= 0.01f : after == goodwill && Mathf.Abs(held - grudge) <= 0.01f,
                    $"blamed should be {blamed}: goodwill {goodwill} to {after}, grudge {grudge} to {held}");
                int killed = Entries(LWChronicleDefOf.LW_GuestHeirKilled, heir), died = Entries(LWChronicleDefOf.LW_GuestHeirDied, heir);
                Expect(killed == (blamed ? 1 : 0) && died == (blamed ? 0 : 1), $"blamed should be {blamed}: the Chronicle blames {killed} times and mourns {died} times");
                Expect(told.Contains(Text("LW_Ward_Mourned", w, "")) != blamed, $"blamed should be {blamed}: " + string.Join(" | ", told));
                Expect(Comp.lw_ward.Count == 0 && heir.status == FigureStatus.Dead && WarDead.For(w.pawn) == null, "the record outlived him, or he was treated as a foreigner");
                Day();
                Expect(fs.faction.PlayerGoodwill == after && Mathf.Abs(Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer) - held) <= 0.01f, "his death was charged twice");
                Expect(Houses.For(fs) is { } house && house.heirId != w.figureId && Houses.HeirAlive(Comp, house), "the house named no new heir");
            }
            finally
            {
                WarDead.Armed = armed;
                Diplomacy.AddGrudge(fs, Faction.OfPlayer, grudge - Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer), "ward test");
                w.pawn.Corpse?.Destroy();
                if (!killer.Destroyed) killer.Destroy();
            }
        }

        private static int Entries(ChronicleEventDef def, Figure f) => Comp.chronicle.entries.Count(e => e.def == def && e.figures?.Contains(f.id) == true);

        // ---- lost, or home by another way ----

        /// <summary>The house has let him go for one sentence and nothing else.</summary>
        private static void IsLost(FactionState fs, WardRecord w, int goodwill, string how)
        {
            List<string> told = Messages(Day);
            Expect(Comp.lw_ward.Count == 0 && told.Count(t => t == Text("LW_Ward_Lost", w, "")) == 1, $"{how}: the record stands, or it was not told once: " + string.Join(" | ", told));
            Expect(fs.faction.PlayerGoodwill == goodwill, $"{how}: it cost goodwill");
            Day();
            Expect(Houses.For(fs) is { } house && house.heirId != w.figureId && Houses.HeirAlive(Comp, house), $"{how}: the house named no new heir");
        }

        private static void TakenForGood()
        {
            FactionState fs = People();
            WardRecord w = Place(fs);
            Faction foe = Foe(w);
            int goodwill = fs.faction.PlayerGoodwill;
            foe.kidnapped.Kidnap(w.pawn, null);
            Day();
            Expect(Comp.lw_ward.Contains(w), "the house gave him up on the first day");
            foe.kidnapped.RemoveKidnappedPawn(w.pawn);
            w.pawn.SetFaction(foe); // as when they win him over
            IsLost(fs, w, goodwill, "won over by raiders");
        }

        private static void Sold()
        {
            FactionState fs = People(friendly: true);
            Relate(fs.faction, FactionRelationKind.Neutral, 20);
            WardRecord w = Place(fs);
            int goodwill = fs.faction.PlayerGoodwill;
            Wards.Notify_Sold(w.pawn, fs.faction);
            Expect(Comp.lw_ward.Contains(w) && fs.faction.PlayerGoodwill == goodwill, "blamed for handing the heir to their own people");
            List<string> told = Messages(() => Wards.Notify_Sold(w.pawn, null));
            Expect(!Comp.lw_ward.Contains(w) && told.Count(t => t == Text("LW_Ward_Sold", w, "")) == 1, "a sold heir was not told of once: " + string.Join(" | ", told));
            Expect(fs.faction.PlayerGoodwill <= Mathf.Max(-100, goodwill - 40), $"selling the heir moved goodwill from {goodwill} to {fs.faction.PlayerGoodwill}");
            told = Messages(Day);
            Expect(!told.Any(t => t == Text("LW_Ward_Lost", w, "")), "a sold heir was let go without blame as well");
        }

        private static void TakenHome()
        {
            FactionState fs = People();
            WardRecord w = Place(fs);
            fs.faction.kidnapped.Kidnap(w.pawn, null);
            List<string> told = Messages(Day);
            Expect(!fs.faction.kidnapped.KidnappedPawnsListForReading.Contains(w.pawn), "his own people hold him for ransom");
            Expect(told.Contains(Text("LW_Ward_Back", w, Houses.SeatTown(Comp, Houses.For(fs)).Label)), "nobody said that he is home: " + string.Join(" | ", told));
            IsHome(w);
        }

        /// <summary>The game gives whoever leaves so a random people, by chance their own; under another surname even that is not home.</summary>
        private static void RanOff(bool married)
        {
            FactionState fs = People();
            WardRecord w = Place(fs);
            if (married) w.pawn.Name = new NameTriple("Guest", null, "Married");
            w.pawn.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
            Expect(w.pawn.Faction == fs.faction, $"off the map the guest is of {w.pawn.Faction?.Name ?? "nobody"}, not of {fs.faction.Name}");
            List<string> told = Messages(Day);
            Expect(told.Contains(Text("LW_Ward_Back", w, Houses.SeatTown(Comp, Houses.For(fs)).Label)), "nobody said that he is home: " + string.Join(" | ", told));
            IsHome(w);
        }

        private static void ChangedBeforePickup()
        {
            if (!ModsConfig.AnomalyActive) return;
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            Arrive(PartyOf(w));
            w.untilTick = Find.TickManager.TicksGame;
            Day();
            WorldParty riders = PartyOf(w);
            MutantUtility.SetPawnAsMutantInstantly(w.pawn, MutantDefOf.Ghoul);
            float treasury = fs.treasury;
            Arrive(riders);
            Expect(riders.phase == PartyPhase.Returning && !riders.Passengers.Any() && w.pawn.Spawned && !Comp.lw_ward.Contains(w),
                "riders kept a claim on a ghoul or took them home");
            Expect(fs.treasury == treasury && Comp.lw_ties?.Exists(t => t.kind == HouseTieKind.Raised) != true,
                "a failed pickup paid a gift or raised a tie");
            w.pawn.Destroy();
        }

        private static void Changed()
        {
            if (!ModsConfig.AnomalyActive) return;
            FactionState fs = People();
            WardRecord w = Place(fs);
            int goodwill = fs.faction.PlayerGoodwill;
            MutantUtility.SetPawnAsMutantInstantly(w.pawn, MutantDefOf.Ghoul);
            IsLost(fs, w, goodwill, "made a ghoul");
            Expect(w.pawn.Spawned && w.pawn.Faction == Faction.OfPlayer, "the house took a ghoul away");
            w.pawn.Destroy();
        }

        private static void Titled()
        {
            if (!ModsConfig.RoyaltyActive || Comp.ExistingStateFor(Faction.OfEmpire) is not { } fs || Houses.For(fs) is not { } house || !Houses.HeirAlive(Comp, house)) return;
            WardRecord w = Place(fs);
            w.pawn.royalty.SetTitle(Faction.OfEmpire, Faction.OfEmpire.def.RoyalTitlesAwardableInSeniorityOrderForReading.First(), grantRewards: false, sendLetter: false);
            StillHeir(w, "with a title");
            Expect(Comp.lw_ties?.Exists(t => t.pawn == w.pawn) != true, "he is sworn to his own house");
            GoHome(w);
            IsHome(w);
        }

        // ---- the ruler dies ----

        /// <summary>The ruler dies of age while the heir is away; another holds the seat for him.</summary>
        private static Pawn RulerDead(FactionState fs, WardRecord w)
        {
            used.Add(fs.factionId);
            Rulers.Die(Comp, fs, fs.faction.leader);
            Pawn steward = fs.faction.leader;
            Expect(steward != null && steward != w.pawn && w.called, "nobody holds the seat for the heir");
            Narrative.FactionDay(fs);
            Expect(Houses.ById(Comp, w.houseId)?.heirId == w.figureId && fs.house == w.house && !fs.pendingNewHouse, $"the house lost the rule while its heir was away, to {fs.house}");
            Expect(Rulers.HouseLabel(fs) == "", "whoever holds the seat is called one of the house");
            return steward;
        }

        private static void Rules(FactionState fs, WardRecord w)
        {
            List<string> told = Messages(Day);
            Expect(fs.faction.leader == w.pawn, $"{fs.faction.leader?.Name} rules, not the heir who came home");
            Expect(Comp.lw_ward.Count == 0 && fs.lw_houseId == w.houseId && fs.house == w.house, "the record outlived his way to the seat, or the house changed");
            Expect(told.Contains(Text("LW_Ward_Rules", w, Houses.SeatTown(Comp, Houses.For(fs)).Label)), "nobody said that he rules: " + string.Join(" | ", told));
            string name = w.pawn.Name.ToStringFull;
            string seat = Houses.For(fs).SeatLine(Comp);
            Expect(seat.Contains(name) && seat.IndexOf(name, StringComparison.Ordinal) == seat.LastIndexOf(name, StringComparison.Ordinal),
                "the new ruler should appear once at their seat: " + seat);
            var row = new Page_People().RulerRows(Comp).Single(r => r.State == fs);
            Expect(row.Heir == null && row.Since?.def == LWChronicleDefOf.LW_GuestHeirRules && row.Since.figures?.Contains(w.figureId) == true,
                "the People page missed the returning heir's coronation");
            Expect(Recorded(LWChronicleDefOf.LW_GuestHeirRules, Figures.ById(w.figureId)), "the Chronicle does not say that he rules");
            var page = new Page_Factions();
            AccessTools.Method(typeof(Page_Factions), "RefreshRulerGoals").Invoke(page, new object[] { Comp.chronicle });
            var goals = Traverse.Create(page).Field("rulerGoals").GetValue<Dictionary<int, (ChronicleEntry outcome, ChronicleEntry succession)>>();
            Expect(goals.TryGetValue(fs.factionId, out var history) && history.succession == row.Since, "the Factions page names an older succession than the returning heir's: " + history.succession?.text);
            Expect(row.Since != null && FactionProfile.Build(Comp, fs.faction).Leaders.Exists(l => l.text.Contains(row.Since.text)), "the faction's profile leaves out that the returning heir rules");
            Expect(!Messages(() =>
            {
                Narrative.FactionDay(fs);
                Day();
            }).Contains("LW_Ward_RulesLater".Translate(w.pawn.LabelShort.Named("HEIR"), fs.faction.Name.Named("FACTION")).Resolve()), "the accession was told twice");
            Expect(fs.faction.leader == w.pawn && fs.rulerThingId == w.pawn.thingIDNumber && Houses.For(fs) is { } house && house.heirId != w.figureId, "a day later he is no ruler, or still his own heir");
        }

        /// <summary>They went home as the heir and later follow the ruler from there: told once, and the ruler's row says so, also after the house has a new heir.</summary>
        private static void RulesLater()
        {
            FactionState fs = People();
            WardRecord w = Place(fs);
            GoHome(w);
            IsHome(w);
            Narrative.FactionDay(fs); // whatever this people had to tell before
            string raised = "LW_Ruler_Raised".Translate().Resolve(), line = "LW_Ward_RulesLater".Translate(w.pawn.LabelShort.Named("HEIR"), fs.faction.Name.Named("FACTION")).Resolve();
            Expect(Rulers.Line(Comp, fs)?.Contains(raised) == false, "the row says that the old ruler was raised here: " + Rulers.Line(Comp, fs));
            used.Add(fs.factionId);
            Houses.Crown(fs.faction, w.pawn);
            List<string> told = Messages(() =>
            {
                Narrative.FactionDay(fs);
                Day();
                Narrative.FactionDay(fs);
                Day();
            });
            Expect(fs.faction.leader == w.pawn && fs.house == w.house && !fs.pendingNewHouse, "the heir did not follow as the head of the house: the case proves nothing");
            Expect(told.Count(t => t == line) == 1, $"want once \"{line}\", got " + string.Join(" | ", told));
            Expect(Rulers.Line(Comp, fs)?.Contains(raised) == true, "the ruler's row does not say where they were raised: " + Rulers.Line(Comp, fs));
        }

        private static void RulerDiesOffered()
        {
            FactionState fs = Asker();
            used.Add(fs.factionId);
            WardRecord w = Wards.Ask(Comp, Houses.For(fs));
            Rulers.Die(Comp, fs, fs.faction.leader);
            Narrative.FactionDay(fs);
            Day();
            Expect(Comp.lw_ward.Count == 0 && LetterOf(w) == null && !w.called, "the offer outlived the ruler who made it");
        }

        private static void RulerDiesOnRoad()
        {
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            WorldParty p = PartyOf(w);
            RulerDead(fs, w);
            List<string> told = Messages(() => Arrive(p)); // before the next daily check
            Expect(w.state == WardState.GoingHome && p.phase == PartyPhase.Returning && p.Passengers.Contains(w.pawn)
                && !w.pawn.Spawned && !told.Contains(Text("LW_Ward_Arrived", w, p.originName)),
                $"a recalled heir entered the colony ({w.state})");
            Arrive(p);
            Rules(fs, w);
        }

        private static void RulerDies()
        {
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            Arrive(PartyOf(w));
            RulerDead(fs, w);
            List<string> told = Messages(Day);
            WorldParty riders = PartyOf(w) ?? throw new InvalidOperationException("no riders set out for the heir who is to rule");
            Expect(told.Count(t => t == Text("LW_Ward_Called", w, riders.originName)) == 1, "it was not told once why the riders come: " + string.Join(" | ", told));
            StillHeir(w, "after the ruler's death");
            Arrive(riders);
            Expect(w.state == WardState.GoingHome, "the riders did not take him along");
            Arrive(riders);
            Pawn steward = fs.faction.leader;
            Quest hosting = Quest.MakeRaw();
            var lodgers = new QuestPart_ExtraFaction { extraFaction = new ExtraFaction(fs.faction, ExtraFactionType.HomeFaction) };
            lodgers.affectedPawns.Add(steward);
            hosting.AddPart(lodgers);
            hosting.SetInitiallyAccepted();
            Find.QuestManager.Add(hosting);
            try
            {
                Day();
                Expect(w.called && fs.faction.leader == steward && Comp.lw_ward.Contains(w), "the steward lost the seat during a hosting quest");
            }
            finally { Find.QuestManager.Remove(hosting); }

            Quest offer = Quest.MakeRaw();
            string tag = $"Quest{offer.id}.asker";
            var pending = new QuestPart_ExtraFaction { extraFaction = new ExtraFaction(fs.faction, ExtraFactionType.HomeFaction) };
            pending.affectedPawns.Add(steward);
            offer.AddPart(pending);
            offer.AddPart(new QuestPart_ReplaceLostLeaderReferences { inSignal = tag + ".NoLongerFactionLeader",
                signalListenMode = QuestPart.SignalListenMode.NotYetAcceptedOnly });
            (steward.questTags ??= new()).Add(tag);
            Find.QuestManager.Add(offer);
            try
            {
                Rules(fs, w);
                Expect(pending.affectedPawns.Single() == w.pawn, "the pending quest kept the former steward as lodger");
            }
            finally
            {
                Find.QuestManager.Remove(offer);
                steward.questTags.Remove(tag);
                w.pawn.questTags?.Remove(tag);
            }
        }

        private static void StewardName()
        {
            FactionState fs = People();
            WardRecord w = Place(fs);
            Pawn steward = RulerDead(fs, w);
            steward.Name = new NameTriple("Alex", null, fs.house + "son");
            Narrative.FactionDay(fs);
            string announced = fs.lastLeaderName;
            w.pawn.SetFaction(null);
            Rand.PushState(Enumerable.Range(1, 100).First(seed => Rand.ChanceSeeded(0.65f, seed)));
            try { Wards.DailyStep(Comp); }
            finally { Rand.PopState(); }
            Expect(!Comp.lw_ward.Contains(w) && fs.faction.leader == steward && steward.Name.ToStringFull == announced,
                "confirming the steward changed their announced name");
            Narrative.FactionDay(fs);
            w.pawn.Destroy();
        }

        private static void DiesCalled()
        {
            FactionState fs = People();
            WardRecord w = Place(fs);
            Pawn steward = RulerDead(fs, w);
            w.pawn.Kill(null);
            Expect(Comp.lw_ward.Count == 0 && fs.houseLeaderId == steward.thingIDNumber, "nobody decided who follows now");
            Expect(fs.pendingNewHouse || (steward.Name as NameTriple)?.Last == fs.house || steward.Name is not NameTriple { IsValid: true }, "the seat is held for a dead heir");
            Narrative.FactionDay(fs);
            Day();
            Expect(!fs.pendingNewHouse && fs.faction.leader == steward, "a day later the succession is still open");
            w.pawn.Corpse?.Destroy();
        }

        // ---- fetched all the same ----

        private static void Labour()
        {
            if (!ModsConfig.BiotechActive) return;
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            Arrive(PartyOf(w));
            Hediff labour = w.pawn.health.AddHediff(HediffDefOf.PregnancyLabor);
            Wards.SendHome(w);
            Expect(w.state == WardState.Staying, "sent on the road in labour");
            w.pawn.health.hediffSet.hediffs.Remove(labour); // RemoveHediff would begin the birth
            w.pawn.health.Notify_HediffChanged(null);
            Wards.SendHome(w);
            Expect(w.state == WardState.GoingHome, $"cannot leave after it ({w.state})");
        }

        /// <summary>A slave, or without Ideology a prisoner: the riders take him home, free, and leave nothing.</summary>
        private static void Held()
        {
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            Arrive(PartyOf(w));
            w.pawn.guest.SetGuestStatus(Faction.OfPlayer, ModsConfig.IdeologyActive ? GuestStatus.Slave : GuestStatus.Prisoner);
            w.untilTick = Find.TickManager.TicksGame;
            fs.treasury = 1000f;
            int goodwill = fs.faction.PlayerGoodwill;
            Day();
            WorldParty riders = PartyOf(w) ?? throw new InvalidOperationException("no riders set out after the season");
            List<string> told = Messages(() => Arrive(riders));
            Expect(w.state == WardState.GoingHome && !w.pawn.IsSlave && !w.pawn.IsPrisoner, $"he did not go home free ({w.state})");
            Expect(told.Contains(Text("LW_Ward_HomeHeld", w, riders.originName)) && fs.treasury == 1000f, "the house thanked the colony for his chains: " + string.Join(" | ", told));
            Arrive(riders);
            Expect(fs.faction.PlayerGoodwill == goodwill, "his chains cost goodwill");
            IsHome(w);
        }

        /// <summary>Raiders hold him over the day the riders were due; he is ransomed as the game does it, and then they come.</summary>
        private static void Ransomed()
        {
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            Arrive(PartyOf(w));
            Faction foe = Foe(w);
            int goodwill = fs.faction.PlayerGoodwill;
            var hooks = Harmony.GetPatchInfo(AccessTools.DeclaredMethod(typeof(KidnappedPawnsTracker), nameof(KidnappedPawnsTracker.Kidnap)));
            Expect(hooks?.Postfixes.Count(p => p.owner == LivingWorldStartup.HarmonyId) == 1, "expected one kidnapping notification patch");
            List<string> told = Messages(() => foe.kidnapped.Kidnap(w.pawn, null));
            Expect(Taken.Of(w.pawn) == null, "a guest heir also received a colonist ransom record");
            Expect(told.Count(t => t == Text("LW_Ward_Taken", w, "")) == 1, "the house said nothing about the loss: " + string.Join(" | ", told));
            w.untilTick = Find.TickManager.TicksGame;
            Day();
            Day();
            Expect(Comp.lw_ward.Contains(w) && PartyOf(w) == null && Houses.For(fs)?.heirId == w.figureId, "riders set out for a captive, or the house gave him up");
            foe.kidnapped.RemoveKidnappedPawn(w.pawn);
            Find.WorldPawns.RemovePawn(w.pawn);
            GenSpawn.Spawn(w.pawn, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            Day();
            WorldParty riders = PartyOf(w) ?? throw new InvalidOperationException("no riders set out after he came back");
            Arrive(riders);
            Arrive(riders);
            Expect(fs.faction.PlayerGoodwill == goodwill, "his capture cost goodwill");
            IsHome(w);
        }

        private static void SplitsAway()
        {
            FactionState fs = People(2);
            used.Add(fs.factionId);
            WardRecord w = Place(fs);
            var before = new HashSet<int>(Comp.factionStates.Select(s => s.factionId));
            Rebellion.Secede(Comp, fs.settlements.First(s => Rebellion.OwnedTown(s, fs.faction)), fs.faction, "ward test", fs.house, fs.houseGenerations);
            FactionState rebels = Comp.factionStates.LastOrDefault(s => !before.Contains(s.factionId));
            if (rebels == null || rebels.lw_houseId != w.houseId) throw new InvalidOperationException("the seceding people did not take the house along");
            used.Add(rebels.factionId);
            StillHeir(w, "after the house split away");
            Expect(w.factionId == rebels.factionId && Figures.ById(w.figureId).factionId == rebels.factionId, "the guest is still the heir of the people his house left");
            GoHome(w);
            IsHome(w);
        }

        private static void LosesSeat()
        {
            FactionState fs = People();
            used.Add(fs.factionId);
            WardRecord w = Place(fs);
            string house = fs.house, pendingHouse = fs.pendingOldHouse;
            int id = fs.lw_houseId;
            try
            {
                fs.house = house + "_usurper";
                fs.lw_houseId = -1;
                fs.pendingNewHouse = true;
                fs.pendingOldHouse = house;
                Day();
                Expect(Comp.lw_ward.Contains(w), "he was let go before the old house could split away");
                fs.pendingNewHouse = false;
                Day();
                Expect(Comp.lw_ward.Count == 0 && w.pawn.Faction == Faction.OfPlayer && Figures.ById(w.figureId).status == FigureStatus.Joined,
                    "with no house to go back to he did not stay as a colonist");
            }
            finally
            {
                int made = fs.lw_houseId;
                fs.house = house;
                fs.lw_houseId = id;
                fs.pendingNewHouse = false;
                fs.pendingOldHouse = pendingHouse;
                if (made != id) Comp.lw_houses.RemoveAll(r => r.id == made);
                if (w.pawn.Spawned) w.pawn.Destroy();
            }
        }

        // ---- the offer, the road and the way home ----

        /// <summary>The same house at peace asks from a seat in reach, and not from one its riders could walk from but that lies too far.</summary>
        private static void OutOfReach()
        {
            FactionState fs = Asker();
            HouseRecord house = Houses.For(fs);
            Settlement near = Houses.SeatTown(Comp, house);
            Expect(Distance(Home.Tile, near.Tile) <= MaxTiles, $"a house asks from {near.Label}, {Distance(Home.Tile, near.Tile):F0} tiles away");
            Settlement far = Town(fs, MaxTiles, MaxTiles + 20f) ?? throw new InvalidOperationException("no town and no site just out of reach on the colony's land");
            MoveSeat(fs, far);
            Expect(!Wards.CanAsk(Comp, house), $"a house may ask from {far.Label}, {Distance(Home.Tile, far.Tile):F0} tiles away");
            MoveSeat(fs, near);
            Expect(Wards.CanAsk(Comp, house), "the house may not ask from its old seat in reach any more");
        }

        /// <summary>The houses of this world: which could ask the colony, were they at peace with it, and which in reach of 200 other places to land.</summary>
        private static void Reach()
        {
            running = "reach";
            SeatChecks.PrepareHeirs(Comp);
            var seats = new List<Settlement>();
            int all = 0, friendly = 0, inReach = 0, asking = 0, notHostile = 0;
            foreach (FactionState fs in Comp.factionStates.ToList())
            {
                if (fs.faction is not { defeated: false, IsPlayer: false, leader: not null } || Houses.For(fs) is not { } house || Houses.SeatTown(Comp, house) is not { } seat) continue;
                float tiles = Distance(Home.Tile, seat.Tile);
                bool may = MayAsk(fs, house), hostile = fs.faction.HostileTo(Faction.OfPlayer);
                int before = relations.Count;
                if (may) Relate(fs.faction, FactionRelationKind.Neutral, 50);
                bool asks = Wards.CanAsk(Comp, house);
                PutBack(before);
                all++;
                if (may) { friendly++; seats.Add(seat); }
                if (tiles <= MaxTiles) inReach++;
                if (asks) { asking++; if (!hostile) notHostile++; }
                Log.Message($"[LivingWorld:test] ward-reach house {house.house} of {fs.faction.Name} ({fs.faction.def.defName}): seat {seat.Label}, "
                    + $"{(float.IsInfinity(tiles) ? "no way by land" : $"{tiles:F0} tiles")}, may be at peace {may}, hostile now {hostile}, asks at peace {asks}");
            }
            var places = new List<int>();
            Rand.PushState(20261230);
            try
            {
                for (int i = 0; i < 200; i++)
                {
                    PlanetTile tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, mustBeAutoChoosable: true);
                    if (tile.Valid) places.Add(seats.Count(s => Distance(tile, s.Tile) <= MaxTiles));
                }
            }
            finally { Rand.PopState(); }
            Log.Message($"[LivingWorld:test] ward-reach world {Find.World.info.seedString}: {all} houses, {friendly} may be at peace; from the colony {inReach} in reach, {asking} ask at peace, "
                + $"{notHostile} of them not hostile now; {places.Count} random places: {places.Count(n => n == 0)} with none, {places.Count(n => n == 1)} with one, "
                + $"{places.Count(n => n > 1)} with more, {(places.Count > 0 ? places.Average() : 0):F2} on average");
        }

        private static void No()
        {
            FactionState fs = Asker();
            int goodwill = fs.faction.PlayerGoodwill;
            WardRecord w = Wards.Ask(Comp, Houses.For(fs));
            Expect(LetterOf(w) != null && Comp.lw_ward.Contains(w), "no letter, or no record of the offer");
            string text = (LetterOf(w)?.Text.Resolve() ?? "").StripTags();
            Expect(text.Contains("3 days") && text.Contains("one of your colonists for 15 days") && text.Contains("sooner"), "the offer omits the terms of the stay: " + text);
            Expect(text.Contains("starve in captivity") && text.Contains("50 goodwill") && text.Contains("no blame"), "the offer omits the consequences of a death: " + text);
            Expect(!text.Contains("{") && text.Contains(w.pawn.Name.ToStringFull) && text.Contains(w.house), "the offer does not name the heir and the house: " + text);
            Wards.DailyStep(Comp);
            Expect(Comp.lw_ward.Contains(w) && LetterOf(w) != null, "the offer was gone before its time");
            w.untilTick = Find.TickManager.TicksGame;
            Wards.DailyStep(Comp);
            Expect(Comp.lw_ward.Count == 0 && LetterOf(w) == null, "an offer without an answer did not end");
            Expect(fs.faction.PlayerGoodwill == goodwill, "no answer cost goodwill");
            WardRecord second = Wards.Ask(Comp, Houses.For(fs));
            Wards.Decline(second.id);
            Expect(Comp.lw_ward.Count == 0 && LetterOf(second) == null && fs.faction.PlayerGoodwill == goodwill, "\"Not now\" did not end the offer for nothing");
            Expect(w.pawn.Faction == fs.faction && Find.WorldPawns.Contains(w.pawn) && Houses.HeirAlive(Comp, Houses.For(fs)), "the heir who was not invited is not at home");
        }

        private static void Withdrawn()
        {
            FactionState fs = Asker();
            WardRecord w = Wards.Ask(Comp, Houses.For(fs));
            Relate(fs.faction, FactionRelationKind.Hostile, -80);
            Expect(!Wards.CanAsk(Comp, Houses.For(fs)), "a house at war with the colony may ask");
            Wards.Accept(w.id);
            Expect(Comp.lw_ward.Count == 0 && LetterOf(w) == null && !WorldParty.All.Any(Wards.Is), "an enemy's heir set out");
            Expect(Find.WorldPawns.Contains(w.pawn), "the heir of a withdrawn offer is not at home");
        }

        private static void Arrives()
        {
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            Expect(LetterOf(w) == null, "the answered letter is still there");
            Day();
            Expect(w.state == WardState.Coming && Houses.For(fs)?.heirId == w.figureId, "the house replaced its heir while he was on the road");
            WorldParty p = PartyOf(w);
            string line = Text("LW_Ward_RoadComing", w, p.originName);
            Expect(p.GetInspectString().Contains(line), "the group does not say whom it brings: " + p.GetInspectString());
            List<string> told = Messages(() => Arrive(p));
            Expect(w.state == WardState.Staying && w.pawn.Spawned && w.pawn.Map == Home && w.pawn.GetLord() == null, $"he did not come in ({w.state})");
            Expect(told.Contains(Text("LW_Ward_Arrived", w, p.originName)), "his arrival was not told: " + string.Join(" | ", told));
            Expect(!p.Destroyed && p.phase == PartyPhase.Returning && !p.Passengers.Any(), "the riders who brought him did not turn home");
            StillHeir(w, "after his arrival");
            var comp = Comp;
            HouseRecord house = Houses.For(fs);
            bool matches = Wards.IsHeirOf(comp, w.pawn, house);
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) matches &= Wards.IsHeirOf(comp, w.pawn, house);
            Expect(matches && System.GC.GetAllocatedBytesForCurrentThread() == before, "the ward lookup missed the heir or allocated on repeated reads");
            string pane = w.pawn.GetInspectString(), guest = Text("LW_Ward_Pawn", w, Houses.SeatTown(Comp, Houses.For(fs)).Label);
            Expect(pane.Contains(guest), $"his pane lacks \"{guest}\": {pane}");
            Expect(w.pawn.GetGizmos().OfType<Command_Action>().Count(c => c.defaultLabel == "LW_Ward_Send".Translate(w.pawn.LabelShort.Named("HEIR")).Resolve()) == 1, "no command to send him home");
        }

        private static void TurnsBack()
        {
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            WorldParty p = PartyOf(w);
            Relate(fs.faction, FactionRelationKind.Hostile, -80);
            List<string> told = Messages(Day);
            Expect(w.state == WardState.GoingHome && p.phase == PartyPhase.Returning, $"the heir of a new enemy goes on to the colony ({w.state})");
            Expect(told.Contains(Text("LW_Ward_TurnedBack", w, "")), "nobody said that he turned back: " + string.Join(" | ", told));
            Arrive(p);
            Day();
            Expect(p.Destroyed && Comp.lw_ward.Count == 0 && Find.WorldPawns.Contains(w.pawn) && Houses.For(fs)?.heirId == w.figureId, "he is not home again as the heir");
            Expect(Comp.lw_ties?.Exists(t => t.kind == HouseTieKind.Raised) != true, "a house is tied to the colony that never had its heir");
        }

        private static void Fetched()
        {
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            Arrive(PartyOf(w));
            Day();
            Expect(PartyOf(w) == null, "riders came for him before the season was over");
            w.untilTick = Find.TickManager.TicksGame;
            fs.treasury = 1000f;
            int goodwill = fs.faction.PlayerGoodwill;
            var seat = Houses.SeatTown(Comp, Houses.For(fs)).GetComponent<CompSettlementLife>();
            (seat.sickKind, seat.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
            try
            {
                List<string> none = Messages(Day);
                Expect(PartyOf(w) == null && w.pawn.Spawned, "riders left a shut seat");
                Expect(none.Contains(Text("LW_Ward_NoRiders", w, "")), "nobody said that no riders can come for now: " + string.Join(" | ", none));
                none = Messages(Day);
                Expect(!none.Contains(Text("LW_Ward_NoRiders", w, "")), "it was said again the next day that no riders can come");
            }
            finally { Sickness.Clear(seat); }
            List<string> told = Messages(Day);
            WorldParty riders = PartyOf(w);
            if (riders == null) throw new InvalidOperationException("no riders set out after the season");
            Expect(told.Contains(Text("LW_Ward_RidersOut", w, riders.originName)), "nobody said that riders are on their way: " + string.Join(" | ", told));
            Day();
            Expect(PartyOf(w) == riders, "a second group set out for him");
            int silver = Home.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(t => t.stackCount);
            Arrive(riders);
            Expect(w.state == WardState.GoingHome && !w.pawn.Spawned && riders.Passengers.Contains(w.pawn) && riders.phase == PartyPhase.Returning, $"the riders did not take him along ({w.state})");
            Expect(Home.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(t => t.stackCount) == silver + 200 && fs.treasury == 800f, $"the gift did not come out of the treasury, which holds {fs.treasury}");
            Day();
            Expect(Houses.For(fs)?.heirId == w.figureId, "the house replaced its heir on his way home");
            Arrive(riders);
            Expect(riders.Destroyed && Comp.lw_ward.Count == 0, "the record outlived his way home");
            Expect(fs.faction.PlayerGoodwill == goodwill, "the way home moved the goodwill");
            IsHome(w);
            Expect(!Wards.CanAsk(Comp, Houses.For(fs)), "the house asks again for an heir who has lived here");
            Expect(!Survivors.SnapshotKnown(Houses.SeatTown(Comp, Houses.For(fs)), fs.faction).Contains(w.figureId),
                "a returned heir can leave their seat as a recruitable survivor");
        }

        private static void Early()
        {
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            Arrive(PartyOf(w));
            int goodwill = fs.faction.PlayerGoodwill;
            float grudge = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
            ((Command_Action)Wards.Button(w.pawn)).action();
            var confirm = Find.WindowStack.WindowOfType<Dialog_MessageBox>();
            try
            {
                string text = confirm.text.Resolve();
                Expect(text.Contains("wear and carry") && text.Contains("no gift"), "the early return omits the equipment or gift: " + text);
            }
            finally { confirm?.Close(doCloseSound: false); }
            Wards.SendHome(w);
            WorldParty p = PartyOf(w);
            Expect(w.state == WardState.GoingHome && p?.phase == PartyPhase.Returning && p.Tile == Home.Tile && p.Passengers.Contains(w.pawn), $"he did not set out for home ({w.state})");
            if (p != null) Arrive(p);
            Expect(fs.faction.PlayerGoodwill == goodwill && Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer) == grudge, "sending him home early cost something");
            IsHome(w);
        }

        /// <summary>Enemies at the colony on the day the riders come: they wait, go home after a day and come again; he stays all the while.</summary>
        private static void Siege()
        {
            FactionState fs = Asker();
            WardRecord w = Accepted(fs);
            Arrive(PartyOf(w));
            Faction foe = Comp.factionStates.Select(s => s.faction).First(f => f is { defeated: false, IsPlayer: false } && f != fs.faction);
            Relate(foe, FactionRelationKind.Hostile, -80);
            Pawn raider = TestPeople.New(foe.def.basicMemberKind ?? foe.RandomPawnKind(), foe);
            GenSpawn.Spawn(raider, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            Lord lord = LordMaker.MakeNewLord(foe, new LordJob_AssaultColony(foe, canKidnap: false), Home, new List<Pawn> { raider });
            try
            {
                Expect(GenHostility.AnyHostileActiveThreatToPlayer(Home), "the raider is no threat: the case proves nothing");
                w.untilTick = Find.TickManager.TicksGame;
                Day();
                WorldParty riders = PartyOf(w) ?? throw new InvalidOperationException("no riders set out after the season");
                List<string> told = Messages(() =>
                {
                    Arrive(riders);
                    Arrive(riders);
                });
                Expect(riders.holdState == ArrivalHold.Waiting && w.state == WardState.Staying && w.pawn.Spawned, "the riders did not wait for the danger to pass");
                Expect(told.Count(t => t == Text("LW_Ward_Waiting", w, riders.originName)) == 1, "the wait was not told once: " + string.Join(" | ", told));
                Wards.SendHome(w);
                Expect(w.state == WardState.Staying, "he was sent home through the enemies");
                riders.holdUntilTick = Find.TickManager.TicksGame;
                Arrive(riders);
                Expect(riders.phase == PartyPhase.Returning && w.state == WardState.Staying && w.partyId < 0 && w.untilTick > Find.TickManager.TicksGame, "after a day the riders did not go home to come again");
                StillHeir(w, "after riders left without him");
                Home.lordManager.RemoveLord(lord);
                raider.Destroy();
                w.untilTick = Find.TickManager.TicksGame;
                Day();
                if (PartyOf(w) is { } again) Arrive(again);
                Expect(w.state == WardState.GoingHome, "the second riders did not take him along");
            }
            finally
            {
                if (Home.lordManager.lords.Contains(lord)) Home.lordManager.RemoveLord(lord);
                if (!raider.Destroyed) raider.Destroy();
            }
        }

        /// <summary>One guest in each state, of as many houses: more than play ever has at a time, but each record stands for itself.</summary>
        private static void Stage()
        {
            try
            {
                FactionState stays = People(foeFirst: true); // any people will do here, the three others need peace
                var taken = new HashSet<int> { stays.factionId };
                Place(stays).called = true; // the record alone: nobody died
                FactionState Next()
                {
                    FactionState fs = Asker(taken);
                    taken.Add(fs.factionId);
                    return fs;
                }
                Accepted(Next());
                Wards.CannotGoOn(PartyOf(Accepted(Next())));
                Wards.Ask(Comp, Houses.For(Next()));
            }
            finally { saved = string.Join("; ", Comp.lw_ward?.OrderBy(w => w.id).Select(Told) ?? Array.Empty<string>()); }
        }

        private static string Told(WardRecord w) => $"{w.id} {w.state} house {w.houseId} {w.house} of {w.factionId}, figure {w.figureId}, pawn {w.pawn?.thingIDNumber}, party {w.partyId}, until {w.untilTick}, called {w.called}";

        private static void Reloaded()
        {
            reloaded = true;
            string now = Comp.lw_ward == null ? "nothing" : string.Join("; ", Comp.lw_ward.OrderBy(w => w.id).Select(Told));
            Expect(saved != null && now == saved, $"the save held \"{saved}\", the load \"{now}\"");
            foreach (WardRecord w in Comp.lw_ward)
            {
                if (w.state == WardState.Offered) Expect(LetterOf(w) != null, "the offer lost its letter in the save");
                else if (w.state != WardState.Staying) Expect(PartyOf(w)?.Passengers.Contains(w.pawn) == true, $"the heir ({w.state}) is not with his group after the load");
            }
            foreach (WardRecord w in Comp.lw_ward.Where(w => w.state == WardState.Staying).ToList()) StillHeir(w, "after a reload");
        }

        private static void Removal()
        {
            WardRecord w = Place(People());
            bool prepared = Comp.preparedForRemoval;
            try
            {
                Wards.Notify_PreparedForRemoval(Comp);
                Comp.preparedForRemoval = true;
                Wards.DailyStep(Comp);
                Expect(Comp.lw_ward == null, "removal left the record of a guest");
                Expect(w.pawn.Spawned && w.pawn.Faction == Faction.OfPlayer, "removal took a colonist away");
            }
            finally
            {
                Comp.preparedForRemoval = prepared;
                w.pawn.Destroy();
            }
        }
    }
}
