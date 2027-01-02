using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Xml;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "seats": old-save reconstruction, the town line, succession, secession, clean-up and removal.</summary>
    internal static class SeatChecks
    {
        private static readonly List<string> problems = new();
        private static Harmony oldSaveHook;
        private static MethodInfo expose;
        private static bool oldSaveArmed, reloaded;
        private static int cases, pageFactionId = -1;
        private static string pageHouse;
        private static readonly HashSet<int> successionFactions = new();
        private static Pawn realPick;
        private static bool realPickKnown, captureRealPick;
        private static int realDeaths, realHeirs;
        private static Faction failingFaction;
        private static Harmony failureHook, carryHook;
        private static bool carryCalled;

        internal static void Register()
        {
            if (AutoTest.Plan != "seats") return;
            AutoTest.OnBegin.Add(() => Case("initial", Initial));
            AutoTest.BeforeSave.Add(ArmOldSave);
            AutoTest.AfterReload.Add(() => Case("old-save reload", Reloaded));
            AutoTest.Checks.Add(Finish);
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add("seats: " + message);
        }

        private static void Case(string name, Action body)
        {
            cases++;
            try { body(); }
            catch (Exception e) { problems.Add($"seats {name}: {e.GetType().Name}: {e.Message}"); }
        }

        private static void ArmOldSave()
        {
            try
            {
                expose = AccessTools.Method(typeof(LivingWorldComponent), nameof(LivingWorldComponent.ExposeData));
                oldSaveHook = new Harmony("urekd.livingworld.test.seats.old");
                oldSaveHook.Patch(expose, prefix: new HarmonyMethod(typeof(SeatChecks), nameof(StripHousesOnLoad)));
                oldSaveArmed = true;
            }
            catch (Exception e)
            {
                oldSaveHook = null;
                problems.Add($"seats old-save hook: {e.GetType().Name}: {e.Message}");
            }
        }

        private static void StripHousesOnLoad()
        {
            if (Scribe.mode != LoadSaveMode.LoadingVars) return;
            foreach (string key in new[] { "lw_houses", "lw_heirDay", "lw_heirAttempts", "lw_nextHeirIndex" })
                if (Scribe.loader?.curXmlParent?[key] is XmlElement node) node.ParentNode.RemoveChild(node);
        }

        // Some fixtures use up several generations without advancing the game clock.
        internal static void PrepareHeirs(LivingWorldComponent comp)
        {
            for (int day = 0; day <= comp.factionStates.Count; day++)
            {
                comp.heirDay = int.MinValue;
                Houses.Reconcile(comp);
                if (comp.heirAttempts < 2) break;
            }
        }

        /// <summary>An heir who has just taken the seat is often too young for a grown heir of their own, and an earlier case leaves such rulers: they age until
        /// the house can have one. True when somebody did.</summary>
        internal static bool OldEnough(LivingWorldComponent comp, string who)
        {
            bool aged = false;
            foreach (FactionState fs in comp.factionStates)
            {
                if (fs.faction is not { defeated: false, IsPlayer: false, leader: { } ruler } || Houses.For(fs) is not { } house || Houses.HeirAlive(comp, house)) continue;
                float age = ruler.ageTracker.AgeBiologicalYearsFloat, needed = age;
                bool Enough() => Houses.HeirLimits(ruler.kindDef, needed, fs.faction.ideos?.PrimaryIdeo?.SupremeGender, out _, out _);
                while (!Enough() && needed < 100f) needed++;
                if (needed <= age || !Enough()) continue;
                ruler.ageTracker.AgeBiologicalTicks = (long)(needed * GenDate.TicksPerYear);
                Log.Message($"[LivingWorld:test] {who}: {ruler.LabelShort} of {fs.faction.Name} is now {needed:F0} years old, not {age:F0}");
                aged = true;
            }
            return aged;
        }

        private static void HeirLimits()
        {
            var race = new RaceProperties();
            race.lifeStageAges.Add(new LifeStageAge { def = new LifeStageDef { developmentalStage = DevelopmentalStage.Child } });
            race.lifeStageAges.Add(new LifeStageAge { minAge = 30, def = new LifeStageDef { developmentalStage = DevelopmentalStage.Adult } });
            var kind = new PawnKindDef { race = new ThingDef { race = race }, fixedGender = Gender.Female, maxGenerationAge = 36 };
            Expect(!Houses.HeirLimits(kind, 35, Gender.Male, out _, out _), "a young ruler could have a child heir");
            Expect(Houses.HeirLimits(kind, 60, Gender.Male, out var ages, out var gender)
                && ages.min == 30 && ages.max == 36 && gender == Gender.Female, "heir age or kind gender ignored");
            kind.fixedGender = null;
            kind.minGenerationAge = 33;
            race.hasGenders = false;
            Expect(Houses.HeirLimits(kind, 60, Gender.Male, out ages, out gender)
                && ages.min == 33 && gender == Gender.None, "a genderless heir took the ideology's preference");
            race.hasGenders = true;
            race.forceGender = Gender.Female;
            Expect(Houses.HeirLimits(kind, 60, Gender.Male, out _, out gender) && gender == Gender.Female, "forced race gender ignored");
        }

        private static void Initial()
        {
            HeirLimits();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null)
            {
                Expect(false, "no world component");
                return;
            }
            Houses.Reconcile(comp);
            int count = comp.lw_houses?.Count ?? -1;
            Houses.Reconcile(comp);
            Expect(comp.heirAttempts <= 2 && comp.lw_houses.Count(r => r.HeirFigure(comp) != null) <= 2, "more than two heirs on the first day");
            Expect(comp.lw_houses?.Count == count, "reconciliation made a house more than once");
            FactionState fs = comp.factionStates.FirstOrDefault(s =>
                s?.faction?.leader?.Name is NameTriple { IsValid: true } && !string.IsNullOrEmpty(s.house)
                && Houses.For(s)?.HeirFigure(comp) != null);
            if (fs == null)
            {
                Expect(false, "no named ruler with a known heir and a seat");
                return;
            }
            pageFactionId = fs.factionId;
            pageHouse = fs.house;
            HouseRecord record = Houses.For(fs);
            CheckPage(comp, fs, record);
            CheckSingleName(comp, fs, record);
            if (!ModsConfig.RoyaltyActive) Expect(HouseRecord.TitleOf(fs.faction.leader) == "", "a title was read without Royalty");
            else Log.Message($"[LivingWorld:test] seats royalty title: {HouseRecord.TitleOf(fs.faction.leader)}");
            CheckUnavailableHeirLines(comp);
        }

        private static void Reloaded()
        {
            bool armed = oldSaveArmed;
            if (oldSaveHook != null) oldSaveHook.Unpatch(expose, HarmonyPatchType.Prefix, oldSaveHook.Id);
            oldSaveHook = null;
            oldSaveArmed = false;
            Expect(armed, "the old-save load hook was not armed");
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null)
            {
                Expect(false, "no world component after reload");
                return;
            }
            Houses.Reconcile(comp);
            Expect(comp.heirAttempts <= 2, "old-save heir catch-up exceeded two attempts in one day");
            int count = comp.lw_houses?.Count ?? -1;
            int used = comp.heirAttempts;
            Houses.Reconcile(comp);
            Expect(comp.heirAttempts == used, "old-save heir catch-up ran twice in one day");
            Expect(comp.lw_houses?.Count == count, "an old save made duplicate houses");
            Expect(comp.lw_houses?.GroupBy(r => r.id).Count() == comp.lw_houses?.Count, "house ids are not unique");
            FactionState fs = comp.ExistingStateFor(comp.FactionById(pageFactionId));
            HouseRecord record = fs == null ? null : Houses.For(fs);
            Expect(record != null && record.house == pageHouse, "the old save did not recover its named house once");
            if (record != null) CheckPage(comp, fs, record);
            CheckUnavailableHeirLines(comp);
            reloaded = true;
        }

        private static void CheckUnavailableHeirLines(LivingWorldComponent comp)
        {
            if (comp.lw_houses == null) return;
            foreach (HouseRecord record in comp.lw_houses)
            {
                Figure heir = record?.HeirFigure(comp);
                if (heir?.pawn == null || heir.name.NullOrEmpty()) continue;
                if (!HeirAvailable(comp, record, heir)) Expect(!(record.SeatLine(comp) ?? "").Contains(heir.name),
                    $"the seat named unavailable heir {heir.name}");
            }
        }

        private static bool HeirAvailable(LivingWorldComponent comp, HouseRecord record, Figure heir) =>
            heir?.role == FigureRole.Heir && heir.Alive && heir.pawn.Faction != null
            && heir.pawn.Faction.loadID == record.factionId && (heir.pawn.Spawned || Find.WorldPawns.Contains(heir.pawn))
            && heir.pawn.Name is NameTriple { IsValid: true } name && name.Last == record.house;

        private static void CheckPage(LivingWorldComponent comp, FactionState fs, HouseRecord record)
        {
            if (record == null || LivingWorldComponent.WorldObjectById(record.seatId) is not Settlement seat)
            {
                Expect(false, "the record has no seat town");
                return;
            }
            TownStory story = TownStory.Read(comp, seat.Tile);
            if (story == null)
            {
                Expect(false, "the seat has no town story");
                return;
            }
            List<string> lines = TownTale.Sections(comp, story).SelectMany(s => s.lines).Select(l => l.text).ToList();
            string line = lines.FirstOrDefault(t => t != null && t.Contains("Seat of", StringComparison.OrdinalIgnoreCase));
            Figure heir = record.HeirFigure(comp);
            bool available = HeirAvailable(comp, record, heir);
            if (available)
            {
                CheckHeirName(comp, record);
                Page_People.RulerRow row = new Page_People().RulerRows(comp).FirstOrDefault(r => r.State == fs);
                Expect(row != null && row.Heir == heir, $"the People page names {row?.Heir?.name ?? "nobody"} beside the ruler, not the heir {heir.name}");
            }
            Expect(line != null && line.Contains(record.house)
                && (!available || heir.name.NullOrEmpty() || line.Contains(heir.name)),
                "the town page lacks the house or its known heir: " + string.Join(" | ", lines));
            if (heir != null && !available && !heir.name.NullOrEmpty())
                Expect(line == null || !line.Contains(heir.name), $"the town page named unavailable heir {heir.name}");
        }

        private static void CheckSingleName(LivingWorldComponent comp, FactionState fs, HouseRecord record)
        {
            Pawn leader = fs.faction.leader;
            var oldName = leader.Name;
            try
            {
                leader.Name = new NameSingle("Single");
                Expect(record.SeatLine(comp) == "", "a single-named ruler produced seat text");
            }
            finally
            {
                leader.Name = oldName;
            }
        }

        private static IEnumerable<string> Finish()
        {
            Expect(reloaded, "the reload case did not run");
            PrepareHeirs(LivingWorldComponent.Instance);
            Case("heir and usurper", SuccessionCases);
            Case("real child", RealChild);
            Case("Empire heir", EmpireKind);
            Case("figure cap", FigureCap);
            Case("followed at the cap", FollowedAtCap);
            Case("seat fall", SeatFall);
            Case("secession", Secession);
            Case("retired heir death", RetiredHeirDeath);
            Case("ten years of clean-ups", Cleanup);
            Case("known people off", KnownPeopleOff);
            Case("people failure", FigureFailure);
            Case("ordinary rebellion", OrdinaryRebellionDoesNotCarry);
            Case("colony kin", KinOfColonist); // it uses up a ruler
            Case("real deaths", RealDeathCases); // last but one: it uses up the rulers of every people
            Case("removal", Removal);
            Log.Message($"[LivingWorld:test] seats: {cases} cases, {problems.Count} problems");
            return problems;
        }

        private static string StageFailure(FactionState fs)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (fs?.faction?.leader == null) return "no ruler";
            Pawn ruler = fs.faction.leader;
            if (ruler.Name is not NameTriple { IsValid: true }) return "name is no NameTriple";
            if (fs.faction.defeated) return "defeated";
            if (HeirMap(fs) == null) return "HeirMap null";
            if (fs.rulerThingId != ruler.thingIDNumber) return "ruler id mismatch";
            if (!Rulers.Mortal(ruler)) return "not Mortal";
            Figure heir = Houses.For(fs)?.HeirFigure(comp);
            return heir?.pawn != null && !heir.pawn.Dead && !heir.pawn.Discarded && Find.WorldPawns.Contains(heir.pawn)
                ? null : "no heir";
        }

        private static bool CanStage(FactionState fs) => StageFailure(fs) == null;

        private static void SuccessionCases()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            List<FactionState> fixtures = comp.factionStates.Where(CanStage).Take(2).ToList();
            Expect(fixtures.Count == 2, "two staged factions are unavailable");
            if (fixtures.Count < 2) return;
            successionFactions.Add(fixtures[0].factionId);
            successionFactions.Add(fixtures[1].factionId);
            PendingCarry(fixtures[0]);
            DefeatedHeir(fixtures[1]);
        }

        private static void EmpireKind()
        {
            if (!ModsConfig.RoyaltyActive)
            {
                Log.Message("[LivingWorld:test] seats Empire heir: SKIP Royalty unavailable");
                return;
            }
            PawnKindDef stellarch = DefDatabase<PawnKindDef>.GetNamedSilentFail("Empire_Royal_Stellarch");
            if (stellarch == null)
            {
                Log.Message("[LivingWorld:test] seats Empire heir: SKIP stellarch unavailable");
                return;
            }
            if (Find.FactionManager.RandomRoyalFaction() == null)
            {
                Log.Message("[LivingWorld:test] seats Empire heir: SKIP no people left that gives titles, the game cannot make a stellarch");
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = comp.factionStates.FirstOrDefault(s => CanStage(s) && !successionFactions.Contains(s.factionId));
            Pawn ruler = fs?.faction?.leader;
            HouseRecord record = Houses.For(fs);
            if (ruler == null || record == null)
            {
                Expect(false, "no ruler and record for the Empire-heir case");
                return;
            }
            PawnKindDef oldKind = ruler.kindDef, oldBasic = fs.faction.def.basicMemberKind;
            Figure oldHeir = record.HeirFigure(comp);
            Pawn titleRuler = null;
            Figure made = null;
            try
            {
                ruler.kindDef = stellarch;
                fs.faction.def.basicMemberKind = oldKind;
                if (oldHeir != null) oldHeir.status = FigureStatus.Retired;
                record.heirId = -1;
                PrepareHeirs(comp);
                made = record.HeirFigure(comp);
                Expect(made?.pawn?.kindDef == stellarch, "the Empire heir did not keep the ruler's stellarch kind");
                Expect(made?.pawn?.royalty?.MostSeniorTitle == null, "forbidAnyTitle gave the Empire heir a title");
                if (made?.pawn == null) return;
                titleRuler = TestPeople.New(stellarch, fs.faction);
                if (titleRuler == ruler || titleRuler == made.pawn)
                {
                    titleRuler = null;
                    Expect(false, "the title fixture reused an existing pawn");
                    return;
                }
                RoyalTitleDef title = stellarch.titleRequired
                    ?? DefDatabase<RoyalTitleDef>.AllDefs.FirstOrDefault(d =>
                        d.defName.Contains("Stellarch", StringComparison.OrdinalIgnoreCase)
                        || d.GetLabelFor(titleRuler) == "Stellarch");
                if (titleRuler?.royalty == null || title == null)
                {
                    Expect(false, "no Stellarch title for the succession case");
                    return;
                }
                titleRuler.royalty.SetTitle(fs.faction, title, grantRewards: false, sendLetter: false);
                titleRuler.Name = titleRuler.Name is NameTriple oldName
                    ? new NameTriple(oldName.First, oldName.Nick, fs.house)
                    : new NameTriple(titleRuler.Name?.ToStringFull ?? "Stellarch", null, fs.house);
                Pawn oldLeader = fs.faction.leader;
                Pawn oldDeathLeader = Rulers.DeathLeader;
                try
                {
                    fs.faction.leader = titleRuler;
                    Rulers.DeathLeader = ruler;
                    bool? preferred = Houses.PreferHeir(fs.faction, fs, knownBefore: false);
                    Expect(preferred == true, "the Stellarch pick did not yield to the Empire heir");
                    Expect(made.pawn.royalty?.GetCurrentTitle(fs.faction) == title,
                        "the succession title was not inherited through PreferHeir");
                    Expect(titleRuler.royalty.GetCurrentTitle(fs.faction) == null,
                        "the passed-over Stellarch kept his title");
                }
                finally
                {
                    fs.faction.leader = oldLeader;
                    Rulers.DeathLeader = oldDeathLeader;
                }
            }
            finally
            {
                ruler.kindDef = oldKind;
                fs.faction.def.basicMemberKind = oldBasic;
                if (made?.pawn?.royalty?.MostSeniorTitle?.def != null)
                    made.pawn.royalty.SetTitle(fs.faction, null, grantRewards: false, sendLetter: false);
                if (made != null) made.status = FigureStatus.Retired;
                record.heirId = -1;
                if (titleRuler?.royalty?.MostSeniorTitle?.def != null)
                    titleRuler.royalty.SetTitle(fs.faction, null, grantRewards: false, sendLetter: false);
                if (titleRuler != null && !titleRuler.Discarded) titleRuler.Discard(silentlyRemoveReferences: true);
                Houses.Reconcile(comp);
            }
        }

        private static void FigureCap()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState template = comp.factionStates.FirstOrDefault(s => s.faction?.leader?.kindDef != null);
            Pawn clean = template == null ? null : TestPeople.New(template.faction.leader.kindDef, template.faction);
            if (clean == null || clean.Dead || clean.Discarded || clean == template.faction.leader)
            {
                Expect(false, "no clean pawn for the figure-cap case");
                return;
            }
            List<Figure> saved = comp.figures;
            Pawn added = null;
            bool figures = LivingWorldMod.Settings.figures;
            try
            {
                added = TestPeople.New(template.faction.leader.kindDef, template.faction);
                if (added == template.faction.leader || added == clean)
                {
                    if (added == template.faction.leader) added = null;
                    Expect(false, "the figure-cap generator reused an existing pawn");
                    return;
                }
                Settlement home = Find.WorldObjects?.Settlements?.FirstOrDefault();
                if (added == null || home == null)
                {
                    Expect(false, "no pawn and town for the figure-cap registration");
                    return;
                }
                var staged = new List<Figure>();
                for (int i = 0; i < 60; i++)
                    staged.Add(new Figure
                    {
                        id = -10000 - i,
                        pawn = clean,
                        role = i < 55 ? FigureRole.Merchant : FigureRole.Heir,
                        status = FigureStatus.Active,
                        factionId = -2000 - i % 30,
                        deeds = new List<int>(),
                        friends = new List<int>()
                    });
                comp.figures = staged;
                LivingWorldMod.Settings.figures = true;
                Figures.ResetCache();
                Figure registered = Figures.Register(added, FigureRole.Merchant, home);
                Expect(registered != null && comp.figures.Count == 61
                    && staged.Take(55).Count(f => comp.figures.Contains(f)) == 55,
                    "five heirs pushed ordinary figures past the cap");
            }
            finally
            {
                comp.figures = saved;
                LivingWorldMod.Settings.figures = figures;
                Figures.ResetCache();
                if (added != null && !added.Discarded) added.Discard(silentlyRemoveReferences: true);
                if (!clean.Discarded) clean.Discard(silentlyRemoveReferences: true);
            }
        }

        private static void FollowedAtCap()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Settlement home = Find.WorldObjects.Settlements.First();
            Pawn[] people = comp.factionStates.Select(s => s.faction?.leader)
                .Where(p => p is { Dead: false, Discarded: false }).Distinct().Take(3).ToArray();
            var saved = (comp.figures, comp.followed, comp.IdHighWater, enabled: LivingWorldMod.Settings.figures);
            try
            {
                LivingWorldMod.Settings.figures = true;
                var merchant = new Figure { id = comp.NextId(), pawn = people[0], role = FigureRole.Merchant };
                var retired = new Figure { id = comp.NextId(), pawn = people[1], status = FigureStatus.Retired };
                var spare = new Figure { id = comp.NextId(), visits = 1 };
                comp.figures = new List<Figure> { merchant, retired, spare };
                comp.followed = new List<FollowKey>
                {
                    new FollowKey { kind = FollowKind.Figure, id = merchant.id },
                    new FollowKey { kind = FollowKind.Figure, id = retired.id }
                };
                while (comp.figures.Count < Figures.MaxFigures)
                    comp.figures.Add(new Figure { id = comp.NextId(), visits = 10 });
                Figure heir = Figures.Register(people[2], FigureRole.Heir, home);
                Expect(heir != null && comp.figures.Count == Figures.MaxFigures + 1, "an heir cost a slot");
                comp.figures.Remove(heir);
                Figure added = Figures.Register(people[2], FigureRole.Merchant, home);
                Expect(added != null && comp.figures.Count == Figures.MaxFigures && !comp.figures.Contains(spare)
                    && comp.figures.Contains(merchant) && comp.figures.Contains(retired), "pruning lost a living follow");
            }
            finally
            {
                comp.figures = saved.figures;
                comp.followed = saved.followed;
                LivingWorldMod.Settings.figures = saved.enabled;
                AccessTools.Field(typeof(LivingWorldComponent), "nextId").SetValue(comp, saved.IdHighWater);
                Figures.ResetCache();
            }
        }

        private static void RealDeathCases()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            realDeaths = 0;
            realHeirs = 0;
            int peoples = 0;
            foreach (FactionState fs in comp.factionStates.Where(x => x?.faction?.IsPlayer != true))
            {
                Pawn ruler = fs?.faction?.leader;
                if (ruler == null || ruler.Dead || ruler.ageTracker == null || !Rulers.Mortal(ruler)
                    || StageFailure(fs) != "no heir") continue;
                float age = ruler.ageTracker.AgeBiologicalYearsFloat;
                if (age >= 50f) continue;
                Gender? preferred = fs.faction.ideos?.PrimaryIdeo?.SupremeGender;
                if (Houses.HeirLimits(ruler.kindDef, age, preferred, out _, out _)
                    || !Houses.HeirLimits(ruler.kindDef, 50f, preferred, out _, out _)) continue;
                ruler.ageTracker.AgeBiologicalTicks = 50L * GenDate.TicksPerYear;
            }
            PrepareHeirs(comp);
            List<string> staging = new();
            // Few worlds have twelve peoples: they lose their rulers in turn, each time by another cause. A ruler with ties to the colony is passed over.
            for (int round = 0; round < 12 && realDeaths < 12; round++)
                foreach (FactionState fs in comp.factionStates.Where(x => !x.faction.IsPlayer).ToList())
                {
                    if (realDeaths >= 12) break;
                    PrepareHeirs(comp);
                    bool staged = CanStage(fs);
                    string failure = staged ? null : StageFailure(fs);
                    if (round == 0) staging.Add($"{fs.Name}: {failure ?? "staged"}");
                    if (!staged) continue;
                    if (round == 0) peoples++;
                    switch ((realDeaths + round) % 4)
                    {
                        case 0: RealAge(fs); break;
                        case 1: RealWar(fs); break;
                        case 2: RealColony(fs); break;
                        default: RealJoin(fs); break;
                    }
                }
            if (peoples < 4)
                Expect(false, $"only {peoples} peoples can lose a ruler here: {string.Join(" | ", staging)}");
            // Up to twelve; a small world has fewer rulers without ties to the colony. The roll keeps the house in 65%.
            Expect(realDeaths >= 4, $"only {realDeaths} deaths reached a real pick");
            Expect(realHeirs * 4 >= realDeaths, $"only {realHeirs} of {realDeaths} real deaths brought the heir");
            Log.Message($"[LivingWorld:test] seats real deaths: {realDeaths}, heirs {realHeirs}");
        }

        private static void RealAge(FactionState fs)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Pawn old = fs.faction.leader;
            Figure heir = Houses.For(fs)?.HeirFigure(comp);
            bool original = fs.faction.def.generateNewLeaderFromMapMembersOnly;
            realPick = null;
            captureRealPick = true;
            try
            {
                fs.faction.def.generateNewLeaderFromMapMembersOnly = false;
                old.ageTracker.AgeBiologicalTicks = 120L * GenDate.TicksPerYear;
                for (int i = 0; i < 12 && !old.Dead && fs.faction.leader == old; i++)
                {
                    fs.rulerAgeDays = -1;
                    fs.rulerAgeAnchorTick = FactionState.Never;
                    fs.rulerRollTick = SimClock.Now - 2 * GenDate.TicksPerYear;
                    Rulers.AgeStep(comp, fs);
                }
            }
            finally
            {
                captureRealPick = false;
                fs.faction.def.generateNewLeaderFromMapMembersOnly = original;
            }
            CheckRealOutcome(fs, old, heir, "age");
        }

        /// <summary>A colonist, made when the unattended colony of this world did not live to the end of the plan.</summary>
        private static Pawn Colonist()
        {
            if (PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.FirstOrDefault() is { } alive) return alive;
            Map map = Find.AnyPlayerHomeMap;
            Pawn made = map == null ? null : TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            if (made != null) GenSpawn.Spawn(made, CellFinder.RandomClosewalkCellNear(map.Center, map, 20), map);
            return made;
        }

        private static void RealWar(FactionState fs)
        {
            Pawn old = fs.faction.leader;
            Pawn instigator = Find.WorldPawns.AllPawnsAlive.FirstOrDefault(p => p != old && p.Faction != null
                && p.Faction != fs.faction && !p.Faction.IsPlayer && p.RaceProps.Humanlike);
            if (instigator == null)
            {
                Expect(false, "no other faction pawn for the real war-death case");
                return;
            }
            RealNonAge(fs, instigator, "war");
        }

        private static void RealColony(FactionState fs)
        {
            Pawn instigator = Colonist();
            if (instigator == null)
            {
                Expect(false, "no colonist for the real colony-death case");
                return;
            }
            RealNonAge(fs, instigator, "colony hand");
        }

        private static void RealNonAge(FactionState fs, Pawn instigator, string cause)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Pawn old = fs.faction.leader;
            Figure heir = Houses.For(fs)?.HeirFigure(comp);
            bool original = fs.faction.def.generateNewLeaderFromMapMembersOnly;
            realPick = null;
            captureRealPick = true;
            try
            {
                fs.faction.def.generateNewLeaderFromMapMembersOnly = false;
                old.Kill(new DamageInfo(DamageDefOf.Cut, 999f, instigator: instigator));
            }
            finally
            {
                captureRealPick = false;
                fs.faction.def.generateNewLeaderFromMapMembersOnly = original;
            }
            CheckRealOutcome(fs, old, heir, cause);
        }

        private static void RealJoin(FactionState fs)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Pawn old = fs.faction.leader;
            Figure heir = Houses.For(fs)?.HeirFigure(comp);
            bool original = fs.faction.def.generateNewLeaderFromMapMembersOnly;
            realPick = null;
            captureRealPick = true;
            try
            {
                fs.faction.def.generateNewLeaderFromMapMembersOnly = false;
                // Whoever joins stands in the colony: a ruler still far away could be picked again by the game itself.
                Map map = Find.AnyPlayerHomeMap;
                if (Find.WorldPawns.Contains(old)) Find.WorldPawns.RemovePawn(old);
                GenSpawn.Spawn(old, CellFinder.RandomClosewalkCellNear(map.Center, map, 20), map);
                old.SetFaction(Faction.OfPlayer);
            }
            finally
            {
                captureRealPick = false;
                fs.faction.def.generateNewLeaderFromMapMembersOnly = original;
            }
            CheckRealOutcome(fs, old, heir, "joined the colony", joined: true);
        }

        private static void CheckRealOutcome(FactionState fs, Pawn old, Figure heir, string cause, bool joined = false)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Pawn successor = fs.faction.leader;
            string house = (heir?.pawn?.Name as NameTriple)?.Last;
            bool removed = old.Dead || joined && old.Faction != fs.faction;
            Expect(removed, $"the real {cause} succession did not remove the old ruler");
            if (removed) realDeaths++;
            bool followed = heir?.pawn != null && successor == heir.pawn;
            if (removed && followed) realHeirs++;
            Expect(successor != null && successor != old, $"the real {cause} succession made no replacement ruler");
            if (followed)
            {
                Expect(house != null && fs.house == house, $"the real {cause} succession changed the heir's house");
                if (realPick != null && realPick != heir.pawn)
                {
                    Expect(!Find.WorldPawns.ForcefullyKeptPawns.Contains(realPick),
                        $"the real {cause} succession kept the game-picked stranger");
                    Expect(realPick.relations == null || !realPick.relations.everSeenByPlayer,
                        $"the real {cause} succession left the game-picked stranger known");
                }
                Houses.Reconcile(comp);
                Figure next = Houses.For(fs)?.HeirFigure(comp);
                Expect(next?.pawn == null || next.pawn != heir.pawn,
                    $"the real {cause} succession left the former heir as the next heir");
                Page_People.RulerRow row = new Page_People().RulerRows(comp).FirstOrDefault(r => r.State == fs);
                Expect(row != null && row.Person == successor && row.Heir?.pawn != successor,
                    $"the real {cause} succession left the new ruler as their own heir on the People page");
            }
            else
            {
                // A failed house roll is allowed to choose a different house; inspect the real pick.
                if (realPick != null && !realPickKnown && house != null && fs.house == house)
                    Expect(false, $"the real {cause} succession kept house {house} with unknown pick {realPick.Name?.ToStringFull}");
                Houses.Reconcile(comp);
                Log.Message($"[LivingWorld:test] seats real {cause}: game pick {realPick?.Name?.ToStringFull ?? "none"}, successor {successor?.Name?.ToStringFull ?? "none"}");
            }
        }

        private static void PendingCarry(FactionState fs)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            HouseRecord record = Houses.For(fs);
            Figure heir = record?.HeirFigure(comp);
            Settlement town = fs.settlements.FirstOrDefault(s => Rebellion.OwnedTown(s, fs.faction))?.Settlement;
            if (record == null || heir?.pawn == null || town == null)
            {
                Expect(false, "no record, heir and town for the pending-carry case");
                return;
            }
            string oldHouse = record.house;
            fs.pendingNewHouse = true;
            fs.pendingOldHouse = oldHouse;
            fs.pendingOldGenerations = Math.Max(1, fs.houseGenerations);
            fs.house = oldHouse + "_pending";
            fs.lw_houseId = -1;
            Houses.Reconcile(comp);
            Expect(comp.lw_houses.Any(r => r.factionId == fs.factionId && r.house == oldHouse),
                "the pending deposed house was discarded before the next day's split");
            Expect(heir.status == FigureStatus.Retired, $"the deposed heir is {heir.status}, not Retired");
            var before = new HashSet<int>(comp.factionStates.Select(s => s.factionId));
            Rebellion.Secede(comp, town.GetComponent<CompSettlementLife>(), fs.faction, "Seats test", oldHouse, fs.pendingOldGenerations);
            FactionState next = comp.factionStates.LastOrDefault(s => !before.Contains(s.factionId) && s.house == oldHouse);
            HouseRecord carried = comp.lw_houses.FirstOrDefault(r => r.factionId == next?.factionId && r.house == oldHouse);
            Expect(next != null && next.lw_houseId >= 0 && carried != null && carried.id == next.lw_houseId,
                "the next-day split did not carry the deposed house record");
        }

        private static void CheckHeirName(LivingWorldComponent comp, HouseRecord record)
        {
            Figure heir = record?.HeirFigure(comp);
            if (record == null || heir?.pawn?.Name is not NameTriple { IsValid: true } name || name.Last != record.house)
            {
                Expect(false, $"the heir has no house surname: {heir?.name}");
                return;
            }
            string full = heir.pawn.Name.ToStringFull;
            Expect(heir.name == full, $"the People page name lost the house surname: {heir.name}");
            string seat = record.SeatLine(comp);
            Expect(seat != null && seat.Contains(record.house) && seat.Contains(full), "the seat line lacks the heir's house name: " + seat);
        }

        private static void RealChild()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = comp.factionStates.FirstOrDefault(s => CanStage(s) && !successionFactions.Contains(s.factionId));
            Pawn ruler = fs?.faction?.leader;
            HouseRecord record = Houses.For(fs);
            if (ruler == null || record == null)
            {
                Expect(false, "no ruler and record for the real-child case");
                return;
            }
            Pawn child = TestPeople.New(ruler.kindDef, fs.faction);
            if (child == null || child == ruler)
            {
                Expect(false, "the real-child generator returned null or the ruler");
                return;
            }
            Figure oldHeir = record.HeirFigure(comp);
            try
            {
                child.Name = child.Name is NameTriple nt
                    ? new NameTriple(nt.First, nt.Nick, fs.house)
                    : new NameTriple(child.Name?.ToStringFull ?? "Child", null, fs.house);
                child.relations.AddDirectRelation(PawnRelationDefOf.Parent, ruler);
                if (!Find.WorldPawns.Contains(child)) Find.WorldPawns.PassToWorld(child);
                if (oldHeir != null) oldHeir.status = FigureStatus.Retired;
                record.heirId = -1;
                PrepareHeirs(comp);
                Figure made = record.HeirFigure(comp);
                Expect(made?.Alive == true && made.pawn != child, "the ruler's real child was adopted as the heir");
            }
            finally
            {
                child.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, ruler);
                if (!child.Discarded && Find.WorldPawns.Contains(child)) Find.WorldPawns.RemovePawn(child);
                if (!child.Discarded) child.Discard(silentlyRemoveReferences: true);
            }
        }

        /// <summary>The head of a recorded house dies of age although a colonist is their child, and the colony is told once.</summary>
        private static void KinOfColonist()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Houses.Reconcile(comp);
            FactionState fs = comp.factionStates.FirstOrDefault(s => CanStage(s) && Houses.For(s)?.leaderId == s.faction.leader.thingIDNumber);
            Pawn ruler = fs?.faction?.leader;
            Pawn colonist = Colonist();
            if (fs == null || ruler == null || colonist == null)
            {
                Expect(false, "no staged ruler and colonist for the colony-tie case");
                return;
            }
            int deaths = DeepTotals.RulerDeaths;
            string name = ruler.Name.ToStringFull;
            var before = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            bool mapOnly = fs.faction.def.generateNewLeaderFromMapMembersOnly;
            colonist.relations.AddDirectRelation(PawnRelationDefOf.Parent, ruler);
            try
            {
                fs.faction.def.generateNewLeaderFromMapMembersOnly = false;
                Expect(!Rulers.Mortal(ruler), "a colonist's parent has no tie to the colony: the case proves nothing");
                Expect(!Rulers.Mortal(ruler, true, fs), "a colonist's parent may die in the history before the landing");
                ruler.ageTracker.AgeBiologicalTicks = 120L * GenDate.TicksPerYear;
                for (int i = 0; i < 12 && !ruler.Dead; i++)
                {
                    fs.rulerRollTick = SimClock.Now - 2 * GenDate.TicksPerYear;
                    Rulers.AgeStep(comp, fs);
                }
                Expect(ruler.Dead && DeepTotals.RulerDeaths == deaths + 1, "the head of a house who is kin of a colonist did not die of age");
                Expect(fs.faction.leader != null && fs.faction.leader != ruler, "nobody followed the ruler who was kin of a colonist");
                Narrative.FactionDay(fs);
                int told = Find.Archive.ArchivablesListForReading.Count(a => !before.Contains(a) && (a is Message m && m.text.Contains(name) || a is ChoiceLetter l && l.Text.Resolve().Contains(name)));
                Expect(told == 1, $"the death of a ruler with ties to the colony was told {told} times, not once");
            }
            finally
            {
                colonist.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, ruler);
                fs.faction.def.generateNewLeaderFromMapMembersOnly = mapOnly;
                Houses.Reconcile(comp);
            }
        }

        private static void KnownPeopleOff()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            HouseRecord record = comp.lw_houses?.FirstOrDefault(r => r?.HeirFigure(comp) is { } h && h.Alive
                && !h.name.NullOrEmpty() && (r.SeatLine(comp) ?? "").Contains(h.name));
            if (record == null)
            {
                Expect(false, "no seat with a known heir for the known-people-off case");
                return;
            }
            Figure heir = record.HeirFigure(comp);
            string heirName = heir?.name, withHeir = record.SeatLine(comp);
            bool figures = LivingWorldMod.Settings.figures;
            int errors = AutoTest.ErrorCount;
            try
            {
                LivingWorldMod.Settings.figures = false;
                Houses.Reconcile(comp);
                string without = record.SeatLine(comp);
                Expect(!without.NullOrEmpty() && without != withHeir && (heirName.NullOrEmpty() || !without.Contains(heirName)),
                    "the seat kept its heir with known people switched off: " + without);
                Expect(AutoTest.ErrorCount == errors, "the known-people-off seat logged an error");
            }
            finally
            {
                LivingWorldMod.Settings.figures = figures;
                Houses.Reconcile(comp);
            }
        }

        private static void DefeatedHeir(FactionState fs)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            HouseRecord record = Houses.For(fs);
            Figure heir = record?.HeirFigure(comp);
            if (record == null || heir?.pawn == null)
            {
                Expect(false, "no record and heir for the defeated-house case");
                return;
            }
            fs.faction.defeated = true;
            Houses.Reconcile(comp);
            Expect(heir.status == FigureStatus.Retired || heir.status == FigureStatus.Dead,
                $"the defeated house's heir is {heir.status}, not Retired");
            Expect(!comp.lw_houses.Any(r => r.id == record.id), "the defeated house kept its record");
        }

        // The map-member picker takes the last match; exclude unspawned pawns of this faction on the last map.
        private static Map HeirMap(FactionState fs)
        {
            Faction f = fs?.faction;
            Pawn leader = f?.leader;
            if (f?.def == null || leader == null || leader.Dead || leader.Spawned || leader.kindDef == null
                || !Find.WorldPawns.Contains(leader)) return null;
            Map map = Find.Maps.LastOrDefault();
            if (map == null) return null;
            foreach (Pawn p in map.mapPawns.AllPawnsUnspawned) if (p.HomeFaction == f) return null;
            return map;
        }

        private static void SeatFall()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (FactionState fs in comp.factionStates)
            {
                HouseRecord record = Houses.For(fs);
                if (record == null || LivingWorldComponent.WorldObjectById(record.seatId) is not Settlement seat) continue;
                List<CompSettlementLife> owned = fs.settlements.Where(s => s.Active && s.Settlement.Faction == fs.faction).ToList();
                if (owned.Count < 2 || owned.All(s => s.Settlement != seat)) continue;
                Faction foe = comp.factionStates.Select(s => s.faction).FirstOrDefault(f => f != fs.faction && f != null && !f.IsPlayer && !f.defeated);
                if (foe == null) continue;
                Faction oldOwner = seat.Faction;
                try
                {
                    seat.SetFaction(foe);
                    comp.RebuildIndexes(seedMissing: false);
                    Houses.Reconcile(comp);
                    Expect(record.seatId != seat.ID && LivingWorldComponent.WorldObjectById(record.seatId) is Settlement moved
                        && moved.Faction == fs.faction, "the fallen seat did not move to another town of the people");
                    Figure heir = record.HeirFigure(comp);
                    Expect(heir == null || heir.homeId == record.seatId, $"the heir still lives in {heir?.homeName}, not at the new seat");
                }
                finally
                {
                    seat.SetFaction(oldOwner);
                    comp.RebuildIndexes(seedMissing: false);
                    Houses.Reconcile(comp);
                }
                return;
            }
            Expect(false, "no seat with another town of the same people");
        }

        private static void Secession()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (FactionState fs in comp.factionStates)
            {
                HouseRecord record = Houses.For(fs);
                CompSettlementLife town = fs.settlements.FirstOrDefault(s => Rebellion.OwnedTown(s, fs.faction));
                if (record == null || town == null) continue;
                var before = new HashSet<int>(comp.factionStates.Select(s => s.factionId));
                int id = record.id;
                string house = record.house;
                Figure heir = record.HeirFigure(comp);
                Rebellion.Secede(comp, town, fs.faction, "seats test", house, fs.houseGenerations);
                FactionState rs = comp.factionStates.LastOrDefault(s => !before.Contains(s.factionId) && s.house == house);
                Expect(rs != null, "the secession did not make the named people");
                if (heir != null) Expect(heir.status == FigureStatus.Retired || heir.status == FigureStatus.Dead,
                    $"the seceded house's heir is {heir.status}, not Retired");
                if (rs != null)
                {
                    Expect(rs.lw_houseId == id, "the seceding people lost the house identity");
                    Expect(comp.lw_houses.Count(r => r.id == id && r.factionId == rs.factionId) == 1,
                        "the seceding people did not carry the record");
                    Houses.Reconcile(comp); // the seats of the same day, before the lists know the new people
                    Expect(rs.lw_houseId == id && Houses.For(rs) is { } kept && kept.seatId == town.Settlement.ID,
                        $"on the day it split away the house lost its record (id {rs.lw_houseId}, was {id})");
                }
                return;
            }
            Expect(false, "no town can stage a secession");
        }

        private static void RetiredHeirDeath()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = null;
            Figure heir = null;
            foreach (FactionState candidate in comp.factionStates)
            {
                if (!CanStage(candidate) || successionFactions.Contains(candidate.factionId)) continue;
                Figure figure = Houses.For(candidate)?.HeirFigure(comp);
                if (figure?.pawn == null || figure.pawn == candidate.faction.leader) continue;
                fs = candidate;
                heir = figure;
                break;
            }
            if (fs == null || heir?.pawn == null)
            {
                Expect(false, "no retired-heir death fixture");
                return;
            }
            Pawn pawn = heir.pawn;
            heir.status = FigureStatus.Retired;
            pawn.Kill(null);
            Figures.Notify_Died(pawn, null);
            Expect(heir.status == FigureStatus.Dead, $"a retired heir who died stayed {heir.status}");
        }

        private static void Cleanup()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Houses.Reconcile(comp);
            Figure found = null;
            foreach (HouseRecord record in comp.lw_houses)
            {
                Figure heir = record.HeirFigure(comp);
                if (heir?.Alive != true || heir.pawn.Faction?.loadID != record.factionId || !Find.WorldPawns.Contains(heir.pawn)) continue;
                if (heir.pawn.Name is NameTriple nt && nt.IsValid && nt.Last == record.house)
                {
                    found = heir;
                    break;
                }
            }
            if (found?.pawn == null)
            {
                Expect(false, "no living heir is available for the clean-up case");
                return;
            }
            Pawn pawn = found.pawn;
            int tick = Find.TickManager.TicksGame;
            try
            {
                for (int year = 1; year <= 10; year++)
                {
                    Find.TickManager.DebugSetTicksGame(tick + year * GenDate.TicksPerYear);
                    Find.WorldPawns.gc.RunGC();
                    Expect(!pawn.Dead && !pawn.Discarded && Find.WorldPawns.Contains(pawn), $"the heir vanished in clean-up year {year}");
                }
            }
            finally
            {
                Find.TickManager.DebugSetTicksGame(tick);
                Figures.ResetCache();
            }
            Expect(comp.figures.Contains(found) && found.Alive, "the clean-up removed the heir figure");
        }

        private static void FigureFailure()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            List<FactionState> fixtures = comp.factionStates
                .Where(fs => CanStage(fs) && !successionFactions.Contains(fs.factionId)).Take(2).ToList();
            Expect(fixtures.Count == 2, "two people-failure fixtures are unavailable");
            if (fixtures.Count < 2) return;
            FactionState bad = fixtures[0], good = fixtures[1];
            HouseRecord badRecord = Houses.For(bad), goodRecord = Houses.For(good);
            Figure badHeir = badRecord?.HeirFigure(comp), goodHeir = goodRecord?.HeirFigure(comp);
            if (badRecord == null || goodRecord == null || badHeir?.pawn == null || goodHeir?.pawn == null)
            {
                Expect(false, "no records and heirs for the people-failure case");
                return;
            }
            badRecord.heirId = -1;
            goodRecord.heirId = -1;
            badHeir.status = FigureStatus.Retired;
            goodHeir.status = FigureStatus.Retired;
            int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            MethodInfo generate = AccessTools.Method(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn),
                new[] { typeof(PawnGenerationRequest) });
            try
            {
                if (generate == null)
                {
                    Expect(false, "the pawn generator was not found");
                    return;
                }
                failingFaction = bad.faction;
                failureHook = new Harmony("urekd.livingworld.test.seats.failure");
                failureHook.Patch(generate, prefix: new HarmonyMethod(typeof(SeatChecks), nameof(ThrowForFailingPeople)));
                comp.heirDay = int.MinValue;
                comp.nextHeirIndex = comp.factionStates.IndexOf(bad);
                Houses.Reconcile(comp);
                Expect(comp.heirAttempts == 2, "the failed pawn generation did not cost an attempt");
                Expect(badRecord.HeirFigure(comp) == null, "the faulty people unexpectedly made an heir");
                Expect(goodRecord.HeirFigure(comp)?.Alive == true, "one faulty people stopped the next people");
            }
            finally
            {
                failingFaction = null;
                if (failureHook != null && generate != null)
                    failureHook.Unpatch(generate, HarmonyPatchType.Prefix, failureHook.Id);
                failureHook = null;
                AutoTest.ErrorCount = errors;
                if (AutoTest.FirstErrors.Count > first) AutoTest.FirstErrors.RemoveRange(first, AutoTest.FirstErrors.Count - first);
            }
        }

        private static void OrdinaryRebellionDoesNotCarry()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = null;
            CompSettlementLife town = null;
            foreach (FactionState candidate in comp.factionStates)
            {
                if (Houses.For(candidate) == null) continue;
                town = candidate.settlements.FirstOrDefault(s => Rebellion.OwnedTown(s, candidate.faction));
                if (town != null)
                {
                    fs = candidate;
                    break;
                }
            }
            if (fs == null || town == null)
            {
                Expect(false, "no ordinary rebellion fixture");
                return;
            }
            MethodInfo carry = AccessTools.Method(typeof(Houses), "Carry",
                new[] { typeof(FactionState), typeof(FactionState), typeof(string) });
            try
            {
                if (carry == null)
                {
                    Expect(false, "the house-carry method was not found");
                    return;
                }
                carryCalled = false;
                carryHook = new Harmony("urekd.livingworld.test.seats.carry");
                carryHook.Patch(carry, prefix: new HarmonyMethod(typeof(SeatChecks), nameof(ObserveCarry)));
                Rebellion.Secede(comp, town, fs.faction, "seats test");
                Expect(!carryCalled, "an ordinary rebellion carried a house without a claimant");
            }
            finally
            {
                if (carryHook != null && carry != null) carryHook.Unpatch(carry, HarmonyPatchType.Prefix, carryHook.Id);
                carryHook = null;
            }
        }

        private static void ObserveCarry(FactionState from, FactionState to, string house) => carryCalled = true;

        private static void ThrowForFailingPeople(PawnGenerationRequest request)
        {
            if (request.Faction == failingFaction) throw new InvalidOperationException("deliberate people-maker failure");
        }

        [HarmonyPatch(typeof(Houses), nameof(Houses.PreferHeir))]
        private static class CaptureRealPick
        {
            private static void Prefix(Faction faction, bool knownBefore)
            {
                if (!captureRealPick) return;
                realPick = faction.leader;
                realPickKnown = knownBefore;
            }
        }

        private static void Removal()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null)
            {
                Expect(false, "no world component for removal");
                return;
            }
            Houses.Notify_PreparedForRemoval(comp);
            Expect(comp.lw_houses == null, "removal left house records");
            Expect(comp.figures.All(f => f == null || f.role != FigureRole.Heir), "removal left heir figures");
        }
    }
}
