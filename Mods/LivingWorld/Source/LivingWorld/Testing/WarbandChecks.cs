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
    /// <summary>A band crowns a warlord only when it meets both warlord knobs, and a town's warlord rides only such a
    /// band; a tiny raid crowns nobody, and below the bars a raid marches as a raiding party.</summary>
    public static class WarbandChecks
    {
        public static void Register()
        {
            AutoTest.Checks.Add(TinyRaidNoCrown);
            AutoTest.Checks.Add(RealWarPartyCrowns);
            AutoTest.Checks.Add(MinorsAreNotCrowned);
            AutoTest.Checks.Add(SmallBandNoWarlordRide);
            AutoTest.Checks.Add(WarPartyIconSets);
            AutoTest.Checks.Add(WarPartyIconRoles);
            AutoTest.Checks.Add(CapturedTownGetsItsOwnWarlord);
            AutoTest.Checks.Add(AvengerLeadsBeforeTheTownsWarlord);
            AutoTest.Checks.Add(ZeroPointRaidsMeasureGroupPower);
            AutoTest.Checks.Add(PartyBandBelowBarReleasesRider);
            AutoTest.Checks.Add(WarlordAlreadyInTheBandHasArrived);
            AutoTest.Checks.Add(SwapSparesWhoSomebodyKnows);
            AutoTest.Checks.Add(SmallRaidIsNotAWarBand);
            AutoTest.Checks.Add(ArrivalReadsRealFightersNotEstimate);
            AutoTest.Checks.Add(InterceptedRaidingPartyNoCrown);
            AutoTest.Checks.Add(MissingRaidKindDefFallsBack);
            AutoTest.Checks.Add(RenownedBonusKindBoundary);
            AutoTest.Checks.Add(InterceptWordingNeverSaysWarBand);
            AutoTest.Checks.Add(InterceptAnnounceWordsByKind);
            AutoTest.Checks.Add(RiderAndFeudWordingsNeverSaysWarBand);
            AutoTest.Checks.Add(RaidMoraleToastOncePerDay);
            AutoTest.Checks.Add(TownSkips);
            // The morale throttle is session state: a load must not carry today's silence into the next world.
            AutoTest.BeforeSave.Add(() => RaidMorale.Test_Say(ReloadProbeFaction));
            AutoTest.AfterReload.Add(() =>
            {
                if (RaidMorale.Test_Said(ReloadProbeFaction)) moraleProbeSurvived = true;
            });
            AutoTest.Checks.Add(RaidMoraleThrottleClearedByLoad);
            if (AutoTest.Plan != "normal") return;
            AutoTest.BeforeSave.Add(MoraleBeforeSave);
            AutoTest.AfterReload.Insert(0, MoraleAfterReload); // before the aid case takes away what came onto the map after its own start
            AutoTest.Checks.Add(RaidMoraleKeptByLoad);
        }

        private static int moraleLordId = -1;
        private static float moraleShare;
        private static string moraleProblem = "the case never ran";

        /// <summary>The share of losses at which the lord's people flee, or -1.</summary>
        private static float FleeShare(Lord lord)
        {
            foreach (Transition t in lord.Graph.transitions)
                if (t.target is LordToil_PanicFlee)
                    foreach (Trigger trigger in t.triggers)
                        if (trigger is Trigger_FractionPawnsLost lost)
                            return AccessTools.FieldRefAccess<Trigger_FractionPawnsLost, float>("fraction")(lost);
            return -1f;
        }

        /// <summary>A weary faction's raid stands on the map while the game is saved.</summary>
        private static void MoraleBeforeSave()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            FactionState fs = comp?.factionStates.FirstOrDefault(s => s.faction is { defeated: false, IsPlayer: false } f && f.def.autoFlee && FactionState.IsSimulated(f)
                && s.goal != RulerGoalKind.Avenge && SettlementOps.CapitalOf(f) != null);
            if (map == null || fs == null)
            {
                moraleProblem = "no colony map or no faction for the fixture";
                return;
            }
            float weariness = fs.warWeariness;
            List<Message> live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            Message[] saved = live.ToArray();
            try
            {
                Faction f = fs.faction;
                Settlement home = SettlementOps.CapitalOf(f);
                fs.warWeariness = 0f;
                Pawn pawn = TestPeople.New(f.def.basicMemberKind ?? f.RandomPawnKind(), f);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                Lord lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, new List<Pawn> { pawn });
                comp.contexts.RemoveAll(c => c.lordId == lord.loadID);
                var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = home.ID, originName = home.Label, factionId = f.loadID,
                    partyId = -1, lordId = lord.loadID, lordRef = lord, createdTicks = Find.TickManager.TicksGame };
                comp.contexts.Add(ctx);
                float plain = FleeShare(lord);
                fs.warWeariness = 0.6f;
                RaidMorale.Notify_RaidLordMade(lord, ctx);
                moraleLordId = lord.loadID;
                moraleShare = FleeShare(lord);
                moraleProblem = plain > 0f && moraleShare < plain - 0.01f ? "the reload never checked it" : $"precondition: weariness left the share at {moraleShare:F2} (from {plain:F2})";
            }
            finally
            {
                fs.warWeariness = weariness;
                live.Clear();
                live.AddRange(saved);
            }
        }

        private static void MoraleAfterReload()
        {
            if (moraleLordId < 0) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Lord lord = Find.Maps.SelectMany(m => m.lordManager.lords).FirstOrDefault(l => l.loadID == moraleLordId);
            if (lord == null)
            {
                moraleProblem = "the raid did not come back with the save";
                return;
            }
            if (moraleProblem == "the reload never checked it")
            {
                List<IncidentContext> all = comp.contexts;
                comp.contexts = all.Where(c => c.lordId == moraleLordId).ToList(); // the other groups are other cases'
                try
                {
                    Bridge.SweepOrphanedContexts(); // the first tick after a load runs it
                    Bridge.SweepOrphanedContexts(); // and every hour again: the share is scaled once
                }
                finally { comp.contexts = all; }
                float share = FleeShare(lord);
                moraleProblem = Mathf.Abs(share - moraleShare) < 0.005f ? null : $"a weary raid fled at {moraleShare:F2} lost before the save and at {share:F2} after the load";
                if (moraleProblem == null) Log.Message($"[LivingWorld:test] raid-morale: the share {share:F2} came through the load (good)");
            }
            comp.contexts.RemoveAll(c => c.lordId == moraleLordId);
            Map map = lord.Map;
            foreach (Pawn p in lord.ownedPawns.ToArray())
            {
                lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                p.Destroy();
                if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
            }
            if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
        }

        private static IEnumerable<string> RaidMoraleKeptByLoad()
        {
            if (moraleProblem != null) yield return "raid-morale load: " + moraleProblem;
        }

        private const int ReloadProbeFaction = -777;
        private static bool moraleProbeSurvived;

        private static IEnumerable<string> RaidMoraleThrottleClearedByLoad()
        {
            if (moraleProbeSurvived)
                yield return "raid-morale: the morale throttle survived the halfway load (the staged faction is still told today)";
        }

        private static int townSkips;

        /// <summary>The cases that found no town even for a fixture, counted for the log (each has its own SKIP line). The red checks run
        /// after this one and say the total again.</summary>
        internal static IEnumerable<string> TownSkips()
        {
            Log.Message($"[LivingWorld:test] war bands: {townSkips} cases skipped for want of a town");
            yield break;
        }

        /// <summary>A hostile town with no warlord of its own, for one case: the world's own when it has one, else a hostile town whose
        /// warlord is moved away (by home id: they stay on the roster), else a town of a faction made hostile (fields only: nothing is
        /// announced). Disposing puts the warlord and the relation back.</summary>
        internal sealed class HostileTown : IDisposable
        {
            internal readonly CompSettlementLife life;
            private readonly List<Figure> parked;
            private readonly CommissionChecks.Standing standing;

            private HostileTown(LivingWorldComponent comp, CompSettlementLife life)
            {
                this.life = life;
                Settlement town = life.Settlement;
                parked = comp.figures.Where(f => f.role == FigureRole.Warlord && f.homeId == town.ID && f.Alive).ToList();
                foreach (Figure f in parked) f.homeId = -1;
                if (town.Faction.HostileTo(Faction.OfPlayer)) return;
                standing = new CommissionChecks.Standing(town.Faction);
                standing.Force(FactionRelationKind.Hostile, -75);
            }

            /// <summary>Null, with the case's SKIP line said and counted: the world has no town that fits.</summary>
            internal static HostileTown Take(string name, LivingWorldComponent comp, bool reachable)
            {
                Map map = Neighbourhood.Home;
                bool Fits(CompSettlementLife x) => x.Active && x.Settlement?.Faction != null
                    && (!reachable || map != null && Find.WorldReachability.CanReach(x.Settlement.Tile, map.Tile));
                // A faction with people on the map is left alone: the map would go on treating them as they came.
                bool CanTurn(Faction f) => !f.IsPlayer && FactionState.IsSimulated(f) && !Tributaries.WasClient(f)
                    && (map == null || map.mapPawns.SpawnedPawnsInFaction(f).Count == 0);
                IEnumerable<CompSettlementLife> hostile = comp.activeSettlements.Where(x => Fits(x) && x.Settlement.Faction.HostileTo(Faction.OfPlayer));
                CompSettlementLife town = hostile.FirstOrDefault(x => Figures.FindFor(x.Settlement.ID, FigureRole.Warlord) == null)
                    ?? hostile.FirstOrDefault()
                    ?? comp.activeSettlements.FirstOrDefault(x => Fits(x) && CanTurn(x.Settlement.Faction));
                if (town != null) return new HostileTown(comp, town);
                townSkips++;
                Log.Message($"[LivingWorld:test] {name}: SKIP no {(reachable ? "reachable " : "")}town that is hostile or could be made so");
                return null;
            }

            public void Dispose()
            {
                foreach (Figure f in parked) f.homeId = life.Settlement.ID;
                standing?.Restore();
            }
        }

        /// <summary>Sends a band of exactly the given fighters (all humanlike) worth the given points from the given town;
        /// returns crowns, the warlord that rode and the failure reason, then undoes everything.</summary>
        internal static int SendBand(LivingWorldComponent comp, Settlement home, int fighters, float points, int seed,
            out Figure led, out string failed, PawnKindDef kind = null, bool marched = true, Func<int, float> age = null, List<float> crownedAges = null)
        {
            led = null;
            failed = null;
            Faction f = home.Faction;
            Map map = Neighbourhood.Home;
            if (map == null) { failed = "no colony map"; return -1; }
            using var random = Rand.Block(seed);
            kind ??= f.def.basicMemberKind ?? f.RandomPawnKind();
            var pawns = new List<Pawn>();
            for (int i = 0; i < fighters; i++)
            {
                Pawn pawn = TestPeople.New(kind, f, age?.Invoke(i));
                if (pawn == null) break;
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                pawns.Add(pawn);
            }
            // A partial band would measure nothing: the bar counts humanlike fighters.
            int humanlike = pawns.Count(p => p.RaceProps.Humanlike);
            if (humanlike != fighters)
            {
                foreach (Pawn p in pawns) p.Destroy();
                failed = $"only {humanlike} of {fighters} pawns were humanlike fighters";
                return -1;
            }
            Lord lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, pawns);
            // Only dispatched bands have a party and can carry a rider.
            var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = home.ID,
                originName = home.Label, factionId = f.loadID, partyId = marched ? comp.NextId() : -1, points = points,
                lw_figureId = marched ? Figures.RaidLeader(home.ID, f.loadID)?.id ?? -1 : -1 };
            HashSet<int> before = comp.figures.Where(x => x.role == FigureRole.Warlord && x.homeId == home.ID).Select(x => x.id).ToHashSet();
            int crowns;
            try
            {
                Figures.Notify_GroupArrived(lord, ctx);
                // Count the crowns now, before the cleanup removes them, so the check sees what arrived.
                List<Figure> crowned = comp.figures.Where(x => x.role == FigureRole.Warlord && x.homeId == home.ID && !before.Contains(x.id)).ToList();
                crowns = crowned.Count;
                crownedAges?.AddRange(crowned.Select(x => x.pawn.ageTracker.AgeBiologicalYearsFloat));
                led = comp.figures.FirstOrDefault(x => x.role == FigureRole.Warlord && x.homeId == home.ID && x.Alive && lord.ownedPawns.Contains(x.pawn));
            }
            finally
            {
                foreach (Figure crowned in comp.figures.Where(x => x.role == FigureRole.Warlord && x.homeId == home.ID && !before.Contains(x.id)).ToList())
                    comp.figures.Remove(crowned);
                foreach (Pawn p in lord.ownedPawns.ToArray())
                {
                    lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                    p.Destroy();
                }
                if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            }
            return crowns;
        }

        private static IEnumerable<string> TinyRaidNoCrown()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            using HostileTown fixture = HostileTown.Take("tiny-raid", comp, reachable: false);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            int crowns = SendBand(comp, life.Settlement, 1, 1f, 4101, out _, out string failed);
            if (failed != null) { yield return $"tiny-raid: {failed}"; yield break; }
            if (crowns > 0)
                yield return $"tiny-raid: a 1-pawn war band from warlord-less town {life.Settlement.Label} crowned a warlord ({crowns})";
            else
                Log.Message($"[LivingWorld:test] tiny-raid: 1-pawn band from {life.Settlement.Label} crowned nobody (good)");
        }

        private static IEnumerable<string> RealWarPartyCrowns()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            using HostileTown fixture = HostileTown.Take("war-party", comp, reachable: false);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            // A band that meets both knobs must still crown, so the gate never blocks a legitimate war party.
            int crowns = SendBand(comp, life.Settlement, Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints, 4102, out _, out string failed);
            if (failed != null) { yield return $"war-party: {failed}"; yield break; }
            if (crowns != 1)
                yield return $"war-party: a {Tuning.T.warlordMinFighters}-fighter / {Tuning.T.warlordMinPoints:F0}-point band from {life.Settlement.Label} crowned {crowns} warlords (expected 1)";
            else
                Log.Message($"[LivingWorld:test] war-party: a real war party from {life.Settlement.Label} crowned its warlord (good)");
        }

        /// <summary>A band crowns only who is grown (the game's own raiders are thirteen and up): another of the band when the first fighter is a minor, nobody in a band of minors.</summary>
        private static IEnumerable<string> MinorsAreNotCrowned()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            using HostileTown fixture = HostileTown.Take("minor-warlord", comp, reachable: false);
            if (fixture == null) yield break;
            Settlement home = fixture.life.Settlement;
            foreach ((string band, Func<int, float> age, int expected) in new (string, Func<int, float>, int)[]
                     { ("whose first fighter is fifteen", i => i == 0 ? 15f : 40f, 1), ("of fifteen-year-olds", _ => 15f, 0) })
            {
                var ages = new List<float>();
                int crowns = SendBand(comp, home, Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints, 4110, out _, out string failed, age: age, crownedAges: ages);
                if (failed != null) { yield return $"minor-warlord: {failed}"; yield break; }
                if (crowns != expected || ages.Any(a => a < 18f))
                    yield return $"minor-warlord: a band {band} from {home.Label} crowned {crowns} warlords (expected {expected}), aged {string.Join(", ", ages.Select(a => a.ToString("F0")))}";
                else
                    Log.Message($"[LivingWorld:test] minor-warlord: a band {band} from {home.Label} crowned {crowns} (good)");
            }
            // Avengers and successors are registered without a band: a minor, and one of twenty whose race is still a child then.
            PawnKindDef kind = home.Faction.def.basicMemberKind ?? home.Faction.RandomPawnKind();
            foreach ((string who, float age, bool late) in new[] { ("fifteen", 15f, false), ("twenty, a child of their race,", 20f, true) })
            {
                Pawn p = TestPeople.New(kind, home.Faction, age);
                if (late) AccessTools.Field(typeof(Pawn_AgeTracker), "cachedLifeStageIndex").SetValue(p.ageTracker, p.RaceProps.lifeStageAges.FindIndex(s => s.def.developmentalStage.Child()));
                bool staged = !late || p.DevelopmentalStage.Child();
                Figure f = Figures.Register(p, FigureRole.Warlord, home);
                if (f != null) comp.figures.Remove(f);
                Figures.ResetCache();
                p.Destroy();
                if (!staged) yield return "minor-warlord: the test's grown child is no child";
                if (f != null) yield return $"minor-warlord: somebody of {who} became the warlord of {home.Label}";
            }
        }

        /// <summary>A free warlord of <paramref name="home"/>, as a town that already has one (of <paramref name="people"/>, its owner by
        /// default); null when none could be made.</summary>
        internal static Figure FixtureWarlord(Settlement home, Faction people = null)
        {
            people ??= home.Faction;
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(people.RandomPawnKind(), people,
                PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false, fixedBiologicalAge: 40f, fixedChronologicalAge: 40f));
            Find.WorldPawns.PassToWorld(pawn);
            Figure f = Figures.Register(pawn, FigureRole.Warlord, home);
            if (f == null) Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
            return f;
        }

        /// <summary>The fixture warlord goes (the figure and their pawn).</summary>
        internal static void DropWarlord(LivingWorldComponent comp, Figure warlord)
        {
            if (warlord == null) return;
            comp.figures.Remove(warlord);
            if (warlord.pawn != null && Find.WorldPawns.Contains(warlord.pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(warlord.pawn);
            Figures.ResetCache();
        }

        private static IEnumerable<string> SmallBandNoWarlordRide()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            using HostileTown fixture = HostileTown.Take("warband-ride", comp, reachable: false);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            Settlement home = life.Settlement;
            int small = Tuning.T.warlordMinFighters - 1;
            if (small < 1) { Log.Message("[LivingWorld:test] warband-ride: the fighter bar leaves no smaller band; skipped"); yield break; }
            // Each band gets its own warlord: one that rode is spent (spawned, then destroyed with its band).
            foreach ((int fighters, float points, int seed, bool expectLed) in new[]
                     { (3, 150f, 4103, false), (small, Tuning.T.warlordMinPoints, 4104, false), (Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints - 1, 4106, false), (Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints, 4105, true),
                       // A three-fighter raid stays below the fighter bar when its context has no points.
                       (3, 0f, 4109, false) })
            {
                Figure warlord = FixtureWarlord(home);
                try
                {
                    if (warlord == null || !warlord.Available)
                    {
                        yield return $"warband-ride: no free warlord could be made for {home.Label}";
                        yield break;
                    }
                    SendBand(comp, home, fighters, points, seed, out Figure led, out string failed);
                    if (failed != null) { yield return $"warband-ride: {failed}"; yield break; }
                    if (led != null && led.lastColonyVisitAbs != SimClock.TicksAbs)
                        yield return "warband-ride: the warlord's visit was not dated on arrival";
                    if (led != null && !expectLed)
                        yield return $"warband-ride: a {fighters}-fighter band of {home.Label} was led by its warlord {warlord.name}";
                    else if (led == null && expectLed)
                        yield return $"warband-ride: a {fighters}-fighter / {points:F0}-point band of {home.Label} arrived without its warlord {warlord.name} (a band at the bar must still be led)";
                    else
                        Log.Message($"[LivingWorld:test] warband-ride: a {fighters}-fighter band of {home.Label} {(expectLed ? "was led by " + led.name : "arrived without its warlord")} (good)");
                }
                finally
                {
                    DropWarlord(comp, warlord);
                }
            }
        }

        private static IEnumerable<string> WarPartyIconSets()
        {
            (string name, FactionDef def, PartyIcons.WarIconSet expected)[] cases =
            {
                ("pirates", FactionDefOf.Pirate, PartyIcons.WarIconSet.Pack),
                ("permanent enemy", new FactionDef { permanentEnemy = true, techLevel = TechLevel.Industrial }, PartyIcons.WarIconSet.Pack),
                ("neolithic", new FactionDef { techLevel = TechLevel.Neolithic }, PartyIcons.WarIconSet.Volley),
                ("medieval", new FactionDef { techLevel = TechLevel.Medieval }, PartyIcons.WarIconSet.Volley),
                ("industrial", new FactionDef { techLevel = TechLevel.Industrial }, PartyIcons.WarIconSet.Iron)
            };
            int bad = 0;
            foreach (var c in cases)
            {
                if (c.def == null)
                {
                    yield return $"war-party-icons: {c.name}: faction def is missing";
                    bad++;
                    continue;
                }
                PartyIcons.WarIconSet actual = PartyIcons.SetFor(c.def);
                if (actual != c.expected)
                {
                    yield return $"war-party-icons: {c.name}: {actual}, expected {c.expected}";
                    bad++;
                }
            }
            if (bad == 0) Log.Message("[LivingWorld:test] war-party-icons: faction sets (good)");
            yield break;
        }

        private static IEnumerable<string> WarPartyIconRoles()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null || !Riders.Active
                || LWPartyDefOf.LW_WarBand == null || LWPartyDefOf.LW_RaidingParty == null || LWPartyDefOf.LW_Raiders == null)
            {
                Log.Message("[LivingWorld:test] war-party-icons: riders or party kinds unavailable; skipped");
                yield break;
            }
            using HostileTown fixture = HostileTown.Take("war-party-icons", comp, reachable: false);
            if (fixture == null) yield break;
            Settlement home = fixture.life.Settlement;
            Figure warlord = FixtureWarlord(home);
            WorldParty band = null, raid = null, raiders = null;
            List<string> problems = new();
            void CheckIcon(WorldParty party, PartyIcons.WarIconRole role, string name)
            {
                if (party == null || party.Destroyed)
                {
                    problems.Add($"war-party-icons: {name}: party could not be launched");
                    return;
                }
                Texture2D expected = PartyIcons.Icon(PartyIcons.SetFor(party.Faction), role);
                if (party.ExpandingIcon != expected) problems.Add($"war-party-icons: {name}: wrong picture for {party.Faction?.def?.defName}");
            }
            try
            {
                if (warlord == null || !warlord.Available) problems.Add("war-party-icons: no free warlord could be made");
                else
                {
                    band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, home.Faction, home, map.Parent);
                    if (band != null && !band.Destroyed)
                    {
                        band.strength = Tuning.T.warlordMinPoints;
                        if (Riders.Assign(band, home)) CheckIcon(band, PartyIcons.WarIconRole.Warlord, "named warlord");
                        else problems.Add("war-party-icons: the fixture warlord did not ride");
                        Riders.Release(warlord);
                        CheckIcon(band, PartyIcons.WarIconRole.WarBand, "released warlord");
                    }
                    else problems.Add("war-party-icons: war band could not be launched");
                }
                raid = WorldParty.Launch(LWPartyDefOf.LW_RaidingParty, home.Faction, home, map.Parent);
                CheckIcon(raid, PartyIcons.WarIconRole.RaidingParty, "small raid");
                raiders = WorldParty.Launch(LWPartyDefOf.LW_Raiders, home.Faction, home, map.Parent);
                CheckIcon(raiders, PartyIcons.WarIconRole.Raiders, "raiders going home");
            }
            finally
            {
                if (band is { Destroyed: false }) band.Disband();
                if (raid is { Destroyed: false }) raid.Disband();
                if (raiders is { Destroyed: false }) raiders.Disband();
                DropWarlord(comp, warlord);
            }
            foreach (string problem in problems) yield return problem;
            if (problems.Count == 0) Log.Message("[LivingWorld:test] war-party-icons: party roles (good)");
        }

        /// <summary>A town that changed hands still has its former owner's warlord on the roster: the new owner's war party crowns its own
        /// (a band below the bar nobody), that one rides with the town's bands, and the old one stays with his people.</summary>
        private static IEnumerable<string> CapturedTownGetsItsOwnWarlord()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            using HostileTown fixture = HostileTown.Take("captured-town", comp, reachable: false);
            if (fixture == null) yield break;
            Settlement home = fixture.life.Settlement;
            Faction former = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != home.Faction && !x.IsPlayer && !x.defeated
                && x.def.humanlikeFaction && FactionState.IsSimulated(x));
            if (former == null) { Log.Message("[LivingWorld:test] captured-town: SKIP no second faction for the former owner"); yield break; }
            Figure old = FixtureWarlord(home, former), own = null;
            WorldParty party = null;
            try
            {
                if (old == null || !old.Available || old.factionId != former.loadID)
                {
                    yield return $"captured-town: no warlord of the former owner could be made for {home.Label}";
                    yield break;
                }
                foreach ((int fighters, float points, int seed, int expected) in new[]
                         { (Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints - 1f, 4115, 0), (Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints, 4116, 1) })
                {
                    int crowns = SendBand(comp, home, fighters, points, seed, out _, out string failed);
                    if (failed != null) { yield return $"captured-town: {failed}"; yield break; }
                    if (crowns != expected)
                        yield return $"captured-town: {fighters} fighters with {points:F0} points from {home.Label}, which has only its former owner's warlord, crowned {crowns} (expected {expected})";
                }
                if (!old.Available || old.factionId != former.loadID || !comp.figures.Contains(old))
                    yield return $"captured-town: the former owner's warlord did not stay with his people ({old.status})";
                if (!Riders.Active) { Log.Message("[LivingWorld:test] captured-town: riders are off in this world; the ride is skipped"); yield break; }
                own = FixtureWarlord(home);
                if (own == null) { yield return $"captured-town: no warlord could be made for {home.Label}"; yield break; }
                party = WorldParty.Launch(LWPartyDefOf.LW_WarBand, home.Faction, home, Neighbourhood.Home.Parent);
                party.strength = Tuning.T.warlordMinPoints;
                party.lw_figureId = -1;
                if (!Riders.Assign(party, home) || party.lw_figureId != own.id)
                    yield return $"captured-town: the band of {home.Label} rides with figure {party.lw_figureId}, expected its warlord {own.id} (the former owner's is {old.id})";
            }
            finally
            {
                if (party is { Destroyed: false }) party.Disband();
                DropWarlord(comp, own);
                DropWarlord(comp, old);
            }
        }

        /// <summary>An avenger who had to move to a town that has a warlord leads its war party: they are the one who swore to come.</summary>
        private static IEnumerable<string> AvengerLeadsBeforeTheTownsWarlord()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            using HostileTown fixture = HostileTown.Take("avenger-leads", comp, reachable: false);
            if (fixture == null) yield break;
            Settlement home = fixture.life.Settlement;
            Pawn slayer = Neighbourhood.Home?.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            if (slayer == null) { Log.Message("[LivingWorld:test] avenger-leads: SKIP no colonist on the map"); yield break; }
            Figure own = FixtureWarlord(home), avenger = FixtureWarlord(home);
            try
            {
                if (own == null || avenger == null)
                {
                    yield return $"avenger-leads: two warlords could not be made for {home.Label}";
                    yield break;
                }
                avenger.nemesis = slayer;
                avenger.nemesisName = slayer.LabelShort;
                avenger.avenges = "the fallen";
                SendBand(comp, home, Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints, 4117, out Figure led, out string failed);
                if (failed != null) { yield return $"avenger-leads: {failed}"; yield break; }
                if (led != avenger)
                    yield return $"avenger-leads: the war party of {home.Label} was led by {led?.name ?? "nobody"}, expected the avenger {avenger.name} (the town's own is {own.name})";
            }
            finally
            {
                if (avenger?.pawn != null) Feuds.Hunters.Remove(avenger.pawn);
                DropWarlord(comp, avenger);
                DropWarlord(comp, own);
            }
        }

        /// <summary>A raid with no marching points is judged by its fighters' combat power, not by the fighter count alone.</summary>
        private static IEnumerable<string> ZeroPointRaidsMeasureGroupPower()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            using HostileTown fixture = HostileTown.Take("zero-point-power", comp, reachable: false);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            Settlement home = life.Settlement;
            foreach ((PawnKindDef kind, bool marched, bool expectLed, int seed) in new[]
                     { (PawnKindDefOf.Colonist, true, false, 4113), (PawnKindDefOf.AncientSoldier, true, true, 4114),
                       (PawnKindDefOf.AncientSoldier, false, false, 4114) })
            {
                Figure warlord = FixtureWarlord(home);
                try
                {
                    if (warlord == null || !warlord.Available)
                    {
                        yield return $"zero-point-power: no free warlord could be made for {home.Label}";
                        yield break;
                    }
                    SendBand(comp, home, 6, 0f, seed, out Figure led, out string failed, kind, marched);
                    if (failed != null) { yield return $"zero-point-power: {failed}"; yield break; }
                    if (expectLed && led == null)
                        yield return $"zero-point-power: six {kind.defName} fighters (over {Tuning.T.warlordMinPoints:F0} power) arrived without its warlord {warlord.name}";
                    else if (!expectLed && led != null)
                        yield return $"zero-point-power: six {kind.defName} fighters (marched={marched}) were led by {warlord.name}";
                    else
                        Log.Message($"[LivingWorld:test] zero-point-power: six {kind.defName} fighters {(expectLed ? "were led by " + led.name : "arrived without a warlord")} (good)");
                }
                finally { DropWarlord(comp, warlord); }
            }
        }

        /// <summary>A dispatched band that draws below the fighter bar releases its rider: he never led it and stays home.</summary>
        private static IEnumerable<string> PartyBandBelowBarReleasesRider()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            if (!Riders.Active) { Log.Message("[LivingWorld:test] warband-rider: riders are off in this world; skipped"); yield break; }
            using HostileTown fixture = HostileTown.Take("warband-rider", comp, reachable: false);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            Settlement home = life.Settlement;
            Map map = Neighbourhood.Home;
            if (map == null) { Log.Message("[LivingWorld:test] warband-rider: no colony map; skipped"); yield break; }
            const int fighters = 3;
            if (fighters >= Tuning.T.warlordMinFighters) { Log.Message("[LivingWorld:test] warband-rider: the fighter bar leaves no smaller band; skipped"); yield break; }
            Figure warlord = FixtureWarlord(home);
            try
            {
                if (warlord == null || !warlord.Available)
                {
                    yield return $"warband-rider: no free warlord could be made for {home.Label}";
                    yield break;
                }
                // A real band on the world map carrying the rider, as a dispatch at the bar assigns one.
                WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_WarBand, home.Faction, home, map.Parent);
                party.strength = Tuning.T.warlordMinPoints;
                party.lw_figureId = warlord.id;
                using var random = Rand.Block(4107);
                PawnKindDef kind = home.Faction.def.basicMemberKind ?? home.Faction.RandomPawnKind();
                var pawns = new List<Pawn>();
                for (int i = 0; i < fighters; i++)
                {
                    Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, home.Faction, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                    if (pawn == null) break;
                    GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                    pawns.Add(pawn);
                }
                if (pawns.Count != fighters)
                {
                    foreach (Pawn p in pawns) p.Destroy();
                    yield return $"warband-rider: only {pawns.Count} of {fighters} pawns were generated";
                    yield break;
                }
                Lord lord = LordMaker.MakeNewLord(home.Faction, new LordJob_DefendPoint(map.Center), map, pawns);
                var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = home.ID,
                    originName = home.Label, factionId = home.Faction.loadID, partyId = party.ID,
                    lw_figureId = party.lw_figureId, points = party.strength };
                try
                {
                    Figures.Notify_GroupArrived(lord, ctx);
                    if (party.lw_figureId != -1)
                        yield return $"warband-rider: a {fighters}-fighter band kept its rider {warlord.name} ({party.lw_figureId})";
                    else if (warlord.pawn.Spawned || lord.ownedPawns.Contains(warlord.pawn))
                        yield return $"warband-rider: the below-bar band was led by its warlord {warlord.name}";
                    else if (!warlord.Available || !Find.WorldPawns.Contains(warlord.pawn))
                        yield return $"warband-rider: the released warlord {warlord.name} is not alive at home ({warlord.status})";
                    else
                        Log.Message($"[LivingWorld:test] warband-rider: a {fighters}-fighter / {party.strength:F0}-point band of {home.Label} released its rider {warlord.name} (good)");
                }
                finally
                {
                    foreach (Pawn p in lord.ownedPawns.ToArray())
                    {
                        lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                        p.Destroy();
                    }
                    if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                    if (!party.Destroyed) party.Disband();
                }
            }
            finally
            {
                DropWarlord(comp, warlord);
            }
        }

        /// <summary>A warlord another mod (They Remember) put into the band himself has come back like one of our swaps: as the band's rider, with a
        /// band that carries nobody, and as the sworn avenger the raid is for.</summary>
        private static IEnumerable<string> WarlordAlreadyInTheBandHasArrived()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null || !LivingWorldMod.Settings.figures) yield break;
            using HostileTown fixture = HostileTown.Take("warband-here", comp, reachable: false);
            if (fixture == null) yield break;
            Settlement home = fixture.life.Settlement;
            Pawn slayer = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            foreach (string how in new[] { "rider", "riderless", "avenger" })
            {
                if (how == "avenger" && slayer == null) { Log.Message("[LivingWorld:test] warband-here: no colonist to avenge; skipped"); continue; }
                Figure warlord = FixtureWarlord(home);
                WorldParty party = null;
                Lord lord = null;
                var pawns = new List<Pawn>();
                using var random = Rand.Block(4121);
                try
                {
                    if (warlord == null || !warlord.Available)
                    {
                        yield return $"warband-here: no free warlord could be made for {home.Label}";
                        yield break;
                    }
                    if (how == "avenger") (warlord.nemesis, warlord.nemesisName, warlord.avenges) = (slayer, slayer.LabelShort, "the fallen");
                    party = WorldParty.Launch(LWPartyDefOf.LW_WarBand, home.Faction, home, map.Parent);
                    party.strength = Tuning.T.warlordMinPoints;
                    party.lw_figureId = how == "rider" ? warlord.id : -1;
                    Find.WorldPawns.RemovePawn(warlord.pawn);
                    pawns.Add(warlord.pawn);
                    while (pawns.Count < Tuning.T.warlordMinFighters && GenerateFighter(home.Faction) is { } fighter) pawns.Add(fighter);
                    foreach (Pawn p in pawns) GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                    lord = LordMaker.MakeNewLord(home.Faction, new LordJob_DefendPoint(map.Center), map, pawns);
                    int visits = warlord.visits;
                    Figures.Notify_GroupArrived(lord, new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = home.ID,
                        originName = home.Label, factionId = home.Faction.loadID, partyId = party.ID, lw_figureId = party.lw_figureId,
                        avengerId = how == "avenger" ? warlord.id : -1, points = party.strength });
                    if (warlord.visits != visits + 1)
                        yield return $"warband-here ({how}): {warlord.name} stood in the band of {home.Label}, visits {visits} -> {warlord.visits}";
                    else if (!pawns.All(p => p.Spawned && lord.ownedPawns.Contains(p)))
                        yield return $"warband-here ({how}): somebody of the band was swapped for a warlord who was there already";
                    else
                        Log.Message($"[LivingWorld:test] warband-here ({how}): {warlord.name} was in the band already and counts as arrived (good)");
                }
                finally
                {
                    if (warlord?.pawn != null) Feuds.Hunters.Remove(warlord.pawn);
                    foreach (Pawn p in pawns)
                    {
                        if (lord?.ownedPawns.Contains(p) == true) lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                        if (!p.Destroyed) p.Destroy();
                    }
                    if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                    if (party is { Destroyed: false }) party.Disband();
                    DropWarlord(comp, warlord);
                }
            }
        }

        /// <summary>A swap destroys a stand-in made for the visit, but nobody a living person is tied to: they go back to the world.</summary>
        private static IEnumerable<string> SwapSparesWhoSomebodyKnows()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null) yield break;
            using HostileTown fixture = HostileTown.Take("swap-known", comp, reachable: false);
            if (fixture == null) yield break;
            Faction f = fixture.life.Settlement.Faction;
            using var random = Rand.Block(4127);
            Pawn friend = GenerateFighter(f);
            Find.WorldPawns.PassToWorld(friend);
            foreach (bool known in new[] { true, false })
            {
                Pawn placeholder = GenerateFighter(f), figure = GenerateFighter(f);
                Find.WorldPawns.PassToWorld(figure);
                if (known) placeholder.relations.AddDirectRelation(PawnRelationDefOf.ExLover, friend);
                GenSpawn.Spawn(placeholder, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                Lord lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, new List<Pawn> { placeholder });
                try
                {
                    if (!Figures.Swap(lord, placeholder, figure, asTrader: false)) yield return "swap-known: the swap was refused";
                    else if (known && (placeholder.Destroyed || !Find.WorldPawns.Contains(placeholder))) yield return $"swap-known: {placeholder.LabelShort}, whom {friend.LabelShort} knows, was destroyed";
                    else if (!known && !placeholder.Destroyed) yield return "swap-known: a stand-in nobody knows was kept";
                    else Log.Message($"[LivingWorld:test] swap-known: known={known}, destroyed={placeholder.Destroyed} (good)");
                }
                finally
                {
                    foreach (Pawn p in new[] { figure, placeholder })
                    {
                        if (lord.ownedPawns.Contains(p)) lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                        if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                        else if (!p.Destroyed) p.Destroy();
                    }
                    if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                }
            }
            if (Find.WorldPawns.Contains(friend)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(friend);
        }

        /// <summary>The raiders' morale message repeats what the faction card already shows: at most once per faction and day. Two raids
        /// of one weary faction on one day say it once.</summary>
        private static IEnumerable<string> RaidMoraleToastOncePerDay()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) yield break;
            using HostileTown fixture = HostileTown.Take("raid-morale", comp, reachable: false);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            Map map = Neighbourhood.Home;
            FactionState fs = comp.StateFor(life.Settlement.Faction);
            if (map == null || fs == null) { Log.Message("[LivingWorld:test] raid-morale: no colony map or faction state; skipped"); yield break; }
            Faction f = life.Settlement.Faction;
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            List<Pawn> pawns = new List<Pawn>();
            List<Lord> lords = new List<Lord>();
            List<Message> live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            Message[] saved = live.ToArray();
            float weariness = fs.warWeariness;
            int CountSaid() => live.Count(m => m.def == MessageTypeDefOf.NeutralEvent && m.text.StripTags().StartsWith("The raiders of"));
            try
            {
                live.Clear();
                for (int i = 0; i < 2; i++)
                {
                    using var random = Rand.Block(4110 + i);
                    Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                    if (pawn == null)
                    {
                        yield return $"raid-morale: could not generate the fighter of raid {i + 1}";
                        yield break;
                    }
                    GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                    pawns.Add(pawn);
                    lords.Add(LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, new List<Pawn> { pawn }));
                }
                foreach (Lord lord in lords)
                {
                    bool hasFleeTrigger = false;
                    foreach (Transition t in lord.Graph.transitions)
                        if (t.target is LordToil_PanicFlee)
                            foreach (Trigger trigger in t.triggers)
                                if (trigger is Trigger_FractionPawnsLost) hasFleeTrigger = true;
                    if (!hasFleeTrigger)
                    {
                        Log.Message($"[LivingWorld:test] raid-morale: SKIP the lord of {f.Name} has no panic-flee trigger; the message cannot fire");
                        yield break;
                    }
                }
                fs.warWeariness = 0.6f;
                // The fixture's own precondition: this faction has not been told today (an organic raid may have been).
                RaidMorale.Reset();
                RaidMorale.Notify_RaidLordMade(lords[0], new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = life.Settlement.ID, originName = life.Settlement.Label, factionId = f.loadID, partyId = -1 });
                int first = CountSaid();
                if (first != 1)
                {
                    yield return $"raid-morale: the first raid of the weary faction said {first} messages, expected 1 (the fixture did not reach the message)";
                    yield break;
                }
                RaidMorale.Notify_RaidLordMade(lords[1], new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = life.Settlement.ID, originName = life.Settlement.Label, factionId = f.loadID, partyId = -1 });
                int total = CountSaid();
                if (total != 1)
                    yield return $"raid-morale: two raids of one faction on one day said {total} messages, expected 1 (the faction card already shows the state)";
                else
                    Log.Message($"[LivingWorld:test] raid-morale: two raids of {f.Name} on one day said the morale message once (good)");
            }
            finally
            {
                fs.warWeariness = weariness;
                foreach (Lord lord in lords)
                {
                    foreach (Pawn p in lord.ownedPawns.ToArray())
                    {
                        lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                        p.Destroy();
                    }
                    if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                }
                live.Clear();
                live.AddRange(saved);
            }
        }

        /// <summary>A raid below either presentation bar marches as the raiding-party kind; at or above both, a war band.</summary>
        private static IEnumerable<string> SmallRaidIsNotAWarBand()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null) yield break;
            if (!LivingWorldMod.Settings.raidsAsWarBands) { Log.Message("[LivingWorld:test] small-raid: raids-as-war-bands is off; skipped"); yield break; }
            float bar = Tuning.T?.smallRaidMaxPoints ?? 0f;
            int fighterBar = Tuning.T?.smallRaidMaxFighters ?? 0;
            if (bar <= 0f && fighterBar <= 0f) { Log.Message("[LivingWorld:test] small-raid: both presentation bars disabled; skipped"); yield break; }
            if (LWPartyDefOf.LW_RaidingParty == null) { Log.Message("[LivingWorld:test] small-raid: no LW_RaidingParty def; skipped"); yield break; }
            // The classification at and around both bars, then the disabled-bars case.
            if (bar > 0f && fighterBar > 0)
            {
                foreach ((float points, int fighters, string expected) in new[]
                         {
                             (bar, fighterBar, "LW_WarBand"),
                             (bar - 1f, fighterBar * 4, "LW_RaidingParty"),
                             (bar + 1f, fighterBar - 1, "LW_RaidingParty"),
                             (bar + 1f, fighterBar, "LW_WarBand"),
                         })
                {
                    string kind = Bridge.RaidKindFor(points, fighters)?.defName;
                    if (kind != expected) yield return $"small-raid: {points:F0} points / {fighters} fighters classified as '{kind}', expected {expected}";
                }
            }
            float savedPoints = Tuning.T.smallRaidMaxPoints;
            int savedFighters = Tuning.T.smallRaidMaxFighters;
            try
            {
                Tuning.T.smallRaidMaxPoints = 0f;
                Tuning.T.smallRaidMaxFighters = 0;
                if (Bridge.RaidKindFor(40f, 1) != LWPartyDefOf.LW_WarBand) yield return "small-raid: disabled bars still march a 40-point raid as a raiding party";
            }
            finally { Tuning.T.smallRaidMaxPoints = savedPoints; Tuning.T.smallRaidMaxFighters = savedFighters; }
            if (bar <= 0f) { Log.Message($"[LivingWorld:test] small-raid: smallRaidMaxPoints={bar:F0} disables the points bar; dispatch cases skipped"); yield break; }
            using HostileTown fixture = HostileTown.Take("small-raid", comp, reachable: true);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            Faction f = life.Settlement.Faction;
            foreach (float points in new[] { Mathf.Min(40f, bar / 2f), bar + 1f })
            {
                bool below = points < bar || (fighterBar > 0 && Bridge.EstimatedFighters(points) < fighterBar);
                string expected = below ? "LW_RaidingParty" : "LW_WarBand";
                WorldParty party = DispatchRaid(map, life, f, points);
                if (party == null) { yield return $"small-raid: a {points:F0}-point raid from {life.Settlement.Label} set out as no party at all"; continue; }
                try
                {
                    string kind = party.kind?.defName;
                    if (kind != expected)
                        yield return $"small-raid: a {points:F0}-point raid from {life.Settlement.Label} set out as '{kind}', expected {expected}";
                    else
                        Log.Message($"[LivingWorld:test] small-raid: a {points:F0}-point raid from {life.Settlement.Label} set out as {kind} (good)");
                }
                finally { BridgeChecks.RetireBand(map, party); }
            }
            // The fighter bar alone decides: raised above any dispatched raid's estimate, an above-points-bar raid marches small.
            if (fighterBar > 0)
            {
                try
                {
                    Tuning.T.smallRaidMaxFighters = 1000;
                    WorldParty party = DispatchRaid(map, life, f, bar + 1f);
                    if (party == null) yield return $"small-raid: the raised fighter bar refused a {bar + 1f:F0}-point raid outright";
                    else
                    {
                        try
                        {
                            string kind = party.kind?.defName;
                            if (kind != "LW_RaidingParty") yield return $"small-raid: a {bar + 1f:F0}-point raid marched as '{kind}' with the fighter bar raised, expected LW_RaidingParty";
                            else Log.Message("[LivingWorld:test] small-raid: the fighter bar alone marches an above-points-bar raid as a raiding party (good)");
                        }
                        finally { BridgeChecks.RetireBand(map, party); }
                    }
                }
                finally { Tuning.T.smallRaidMaxFighters = savedFighters; }
            }
        }

        /// <summary>A raid labelled at dispatch by the points estimate whose arrived group holds fewer fighters than
        /// the bar crowns nobody: the arrival side counts the real pawns, and nothing relabels the march.</summary>
        private static IEnumerable<string> ArrivalReadsRealFightersNotEstimate()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null) yield break;
            if (!LivingWorldMod.Settings.raidsAsWarBands || !LivingWorldMod.Settings.figures) yield break;
            float bar = Tuning.T?.smallRaidMaxPoints ?? 0f;
            if (bar <= 0f) { Log.Message("[LivingWorld:test] real-fighters: the points bar is disabled; skipped"); yield break; }
            using HostileTown fixture = HostileTown.Take("real-fighters", comp, reachable: true);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            // Above the points bar the dispatch label is the estimate's (this feature's assumption): the march keeps whatever it says.
            float points = bar + 1f;
            string labelled = Bridge.RaidKindFor(points, Bridge.EstimatedFighters(points))?.defName;
            WorldParty party = DispatchRaid(map, life, life.Settlement.Faction, points);
            if (party == null) { yield return "real-fighters: the above-bar raid set out as no party at all"; yield break; }
            try
            {
                if (party.kind?.defName != labelled) yield return $"real-fighters: a {points:F0}-point raid set out as '{party.kind?.defName}', the dispatch estimate says '{labelled}'";
            }
            finally { BridgeChecks.RetireBand(map, party); }
            // The group that arrives with two actual fighters (below any enabled fighter bar) crowns nobody.
            var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = life.Settlement.ID,
                originName = life.Settlement.Label, factionId = life.Settlement.Faction.loadID, points = points };
            int crowns = CrownTest(comp, life.Settlement, ctx, 2, 4112);
            if (crowns < 0) yield return "real-fighters: the fixture generated no fighters";
            else if (crowns > 0) yield return $"real-fighters: a group of 2 actual fighters under {points:F0} points crowned {crowns} warlord(s)";
            else Log.Message($"[LivingWorld:test] real-fighters: a group of 2 actual fighters under {points:F0} points crowned nobody (good)");
        }

        /// <summary>An intercepted raiding party crowns nobody: the crowning gate counts the group that arrives.
        /// The entry point runs no-map; the integrated ambush map stays with the war-band interception checks.</summary>
        private static IEnumerable<string> InterceptedRaidingPartyNoCrown()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null || !LivingWorldMod.Settings.figures) yield break;
            if (!LivingWorldMod.Settings.raidsAsWarBands) { Log.Message("[LivingWorld:test] intercept-crown: raids-as-war-bands is off; skipped"); yield break; }
            if (LWPartyDefOf.LW_RaidingParty == null) { Log.Message("[LivingWorld:test] intercept-crown: no LW_RaidingParty def; skipped"); yield break; }
            using HostileTown fixture = HostileTown.Take("intercept-crown", comp, reachable: true);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            // Raise the presentation bar above the sample so the raid marches as a raiding party, then restore it
            // so the same points march as a war band through the same ambush; the sample sits under the crowning gate.
            float gate = Tuning.T.warlordMinPoints, bar = Tuning.T.smallRaidMaxPoints;
            if (gate <= 0f) { Log.Message("[LivingWorld:test] intercept-crown: the warlord points gate is disabled; skipped"); yield break; }
            float points = gate * 0.75f;
            string problem = null;
            Difficulty difficulty = Find.Storyteller.difficulty;
            bool bigThreats = difficulty.allowBigThreats;
            try
            {
                difficulty.allowBigThreats = true; // a Peaceful plan refuses every encounter on the road
                Tuning.T.smallRaidMaxPoints = Mathf.Max(bar, points * 1.25f);
                problem = Ambush(map, life, DispatchRaid(map, life, life.Settlement.Faction, points), points, "LW_RaidingParty", crown: true);
                Tuning.T.smallRaidMaxPoints = bar;
                WorldParty band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, life.Settlement.Faction, life.Settlement, null, map.Tile);
                band.strength = points; // the entry point needs a raid-strength band to intercept
                problem ??= Ambush(map, life, band, points, "LW_WarBand", crown: false);
            }
            finally
            {
                Tuning.T.smallRaidMaxPoints = bar;
                difficulty.allowBigThreats = bigThreats;
            }
            if (problem != null) yield return problem;
            else Log.Message($"[LivingWorld:test] intercept-crown: an intercepted raiding party crowned nobody, both kinds kept their kind (good)");
        }

        /// <summary>Intercept the party through the real entry point (no map): the interception disbands it and its
        /// raid context survives; with <paramref name="crown"/> the arriving group must crown nobody.</summary>
        private static string Ambush(Map map, CompSettlementLife life, WorldParty party, float points, string expectedKind, bool crown)
        {
            if (party == null) return $"intercept-crown: no {expectedKind} to intercept";
            if (party.kind?.defName != expectedKind)
            {
                BridgeChecks.RetireBand(map, party);
                return $"intercept-crown: a {points:F0}-point raid set out as '{party.kind?.defName}', expected {expectedKind}";
            }
            PlanetTile tile = EncounterTile(map);
            if (!tile.Valid) return "intercept-crown: no tile near the colony where a caravan incident can fire";
            party.Tile = tile; // the entry point only meets a party where a caravan incident can fire; a town tile is not one
            Pawn traveller = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            Caravan caravan = CaravanMaker.MakeCaravan(new[] { traveller }, Faction.OfPlayer, tile, addToWorldPawnsIfNotAlready: true);
            bool noMap = Interception.TestNoMap;
            int encounters = Interception.StatEncounters;
            try
            {
                Interception.TestNoMap = true;
                bool met = Interception.TryEncounter(party);
                if (!met || Interception.StatEncounters != encounters + 1)
                    return $"intercept-crown: the {expectedKind} on its tile did not meet the caravan";
                IncidentContext ctx = Interception.LastContext;
                if (ctx == null || ctx.kind != ContextKind.Raid || ctx.partyId != party.ID || ctx.points != points || !party.Destroyed)
                    return $"intercept-crown: the interception lost the {expectedKind} (context {ctx?.kind}, party {ctx?.partyId}, points {ctx?.points}, destroyed {party.Destroyed})";
                Log.Message($"[LivingWorld:test] intercept-crown: {party.Label} intercepted and disbanded, the raid context survives");
                if (!crown) return null;
                int crowns = CrownTest(LivingWorldComponent.Instance, life.Settlement, ctx, Tuning.T.warlordMinFighters, 4110);
                return crowns > 0
                    ? $"intercept-crown: an intercepted {expectedKind} of {Tuning.T.warlordMinFighters} fighters / {points:F0} points crowned {crowns} warlord(s)"
                    : null;
            }
            finally
            {
                Interception.TestNoMap = noMap;
                Interception.LastContext = null;
                if (caravan != null && !caravan.Destroyed)
                {
                    var aboard = new List<Pawn>(caravan.PawnsListForReading);
                    caravan.RemoveAllPawns();
                    caravan.Destroy();
                    foreach (Pawn p in aboard)
                        if (!p.Destroyed) p.Discard(silentlyRemoveReferences: true);
                }
                if (!party.Destroyed) BridgeChecks.RetireBand(map, party);
            }
        }

        /// <summary>A neighbouring tile a caravan incident can fire at (the interception entry's own requirement).</summary>
        private static PlanetTile EncounterTile(Map map)
        {
            var neighbours = new List<PlanetTile>();
            Find.WorldGrid.GetTileNeighbors(map.Tile, neighbours);
            return neighbours.FirstOrDefault(t => Find.World.pathGrid.Passable(t) && CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(t));
        }

        /// <summary>With the raiding-party def gone, no reader calls a below-bar raid a war band: the dispatch
        /// refuses it and the interception wording turns neutral (the return goes home as LW_Raiders, consulting no kind).</summary>
        private static IEnumerable<string> MissingRaidKindDefFallsBack()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            PartyKindDef saved = LWPartyDefOf.LW_RaidingParty;
            var problems = new List<string>();
            try
            {
                LWPartyDefOf.LW_RaidingParty = null;
                if (RaidBands.Is(null)) problems.Add("a null kind counts as a raid band");
                if (RaidBands.Is(LWPartyDefOf.LW_Merchants)) problems.Add("another kind counts as a raid band");
                if (!RaidBands.Is(LWPartyDefOf.LW_WarBand)) problems.Add("a war band is no raid band any more");
                if (Bridge.RaidKindFor(10f, Bridge.EstimatedFighters(10f)) != null) problems.Add("a below-bar raid classifies without the kind, expected no march");
                var words = Interception.Wording(null);
                if (words.Label != "LW_InterceptLabelNeutral" || words.Record != "LW_Audit_EncounterRecordNeutral" || words.Chronicle != LWChronicleDefOf.LW_ArmedPartyIntercepted)
                    problems.Add($"a null kind is worded as '{words.Label}'");
                // The rider clauses stay neutral while the kind is unresolved: a null kind must not pick the raiding-party line.
                if (Bounties.RideKey(null) != "LW_Audit_RidingUnknown") problems.Add($"an unresolved kind is worded as '{Bounties.RideKey(null)}'");
                if (Bounties.BountyRidesKey(null) != "LW_Audit_BountyRidesUnknown") problems.Add($"an unresolved ride is worded as '{Bounties.BountyRidesKey(null)}'");
                if (Bounties.RideKey(LWPartyDefOf.LW_WarBand) != "LW_Audit_Riding") problems.Add($"a war band rider is worded as '{Bounties.RideKey(LWPartyDefOf.LW_WarBand)}'");
                foreach (string key in new[] { "LW_Audit_RidingUnknown", "LW_InterceptLabelNeutral", "LW_InterceptStoppedRaidNeutral", "LW_Audit_EncounterRecordNeutral" })
                {
                    string text = key.Translate().Resolve();
                    if (text.StartsWith("*") || text.Contains("war band", StringComparison.OrdinalIgnoreCase) || text.Contains("raiding party", StringComparison.OrdinalIgnoreCase))
                        problems.Add($"the unresolved-kind wording claims a band ('{key}': '{text}')");
                }
                // End to end: with the def gone a below-bar raid sets out as no party at all (the vanilla raid fires).
                float bar = Tuning.T?.smallRaidMaxPoints ?? 0f;
                int fighterBar = Tuning.T?.smallRaidMaxFighters ?? 0;
                bool below = (bar > 0f && 40f < bar) || (fighterBar > 0 && Bridge.EstimatedFighters(40f) < fighterBar);
                if (comp != null && map != null && LivingWorldMod.Settings.raidsAsWarBands && below)
                {
                    using HostileTown fixture = HostileTown.Take("missing-def", comp, reachable: true);
                    if (fixture != null)
                    {
                        CompSettlementLife life = fixture.life;
                        WorldParty band = DispatchRaid(map, life, life.Settlement.Faction, 40f);
                        if (band != null) { problems.Add($"with the def gone a 40-point raid marched as '{band.kind?.defName}', expected no march"); BridgeChecks.RetireBand(map, band); }
                        else Log.Message("[LivingWorld:test] missing-def: with the def gone the 40-point raid did not march (good)");
                    }
                }
            }
            finally { LWPartyDefOf.LW_RaidingParty = saved; }
            foreach (string problem in problems) yield return $"missing raiding-party def: {problem}";
            if (problems.Count == 0) Log.Message("[LivingWorld:test] missing-def: nothing below-bar marches or is labelled without the kind (good)");
        }

        /// <summary>The renowned-warlord bonus decides the marching kind before the launch: a below-bar raid lifted past
        /// the bar marches as a war band, and with the war-band def gone it refuses the march instead of launching null.</summary>
        private static IEnumerable<string> RenownedBonusKindBoundary()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null) yield break;
            if (!LivingWorldMod.Settings.raidsAsWarBands || !LivingWorldMod.Settings.figures) yield break;
            if (LWPartyDefOf.LW_RaidingParty == null || LWPartyDefOf.LW_WarBand == null) { Log.Message("[LivingWorld:test] bonus-boundary: a kind def is missing; skipped"); yield break; }
            float bar = Tuning.T?.smallRaidMaxPoints ?? 0f;
            if (bar <= 0f) { Log.Message("[LivingWorld:test] bonus-boundary: the points bar is disabled; skipped"); yield break; }
            using HostileTown fixture = HostileTown.Take("bonus-boundary", comp, reachable: true);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            Faction f = life.Settlement.Faction;
            // Below the bar, but over it if the 1.2x renowned bonus landed: it must not, since the warlord rides only from the warlord bar on.
            float points = bar * 0.85f, full = Tuning.T.warlordMinPoints;
            if (points >= full || full * Careers.DreadWarlordPoints < bar) { Log.Message("[LivingWorld:test] bonus-boundary: the two bars are tuned differently; skipped"); yield break; }
            Pawn riderPawn = GenerateFighter(f);
            Figure rider = null;
            WorldParty party = null;
            // The bonus is one of the standard danger; the settings file of a player may say "as vanilla".
            WorldDanger danger = LivingWorldMod.Stored.worldDanger;
            try
            {
                LivingWorldMod.Stored.worldDanger = WorldDanger.Standard;
                if (riderPawn == null) { yield return "bonus-boundary: could not generate a fighter for the town's warlord"; yield break; }
                Find.WorldPawns.PassToWorld(riderPawn);
                rider = Figures.Register(riderPawn, FigureRole.Warlord, life.Settlement);
                if (rider == null) { yield return "bonus-boundary: the town would not seat a warlord"; yield break; }
                rider.visits = Careers.DreadRaids; // renowned: the dispatch adds its bonus
                party = DispatchRaid(map, life, f, points);
                if (party == null) yield return $"bonus-boundary: the {points:F0}-point renowned raid set out as no party at all";
                else if (party.kind != LWPartyDefOf.LW_RaidingParty || Mathf.Abs(party.strength - points) > 1f)
                    yield return $"bonus-boundary: a {points:F0}-point raid without its warlord marched as '{party.kind?.defName}' with {party.strength:F0} points, expected LW_RaidingParty with no bonus";
                if (party != null) BridgeChecks.RetireBand(map, party);
                party = DispatchRaid(map, life, f, full);
                float earned = full * Careers.DreadWarlordPoints;
                if (party == null) yield return $"bonus-boundary: the {full:F0}-point renowned raid set out as no party at all";
                else if (party.kind != LWPartyDefOf.LW_WarBand || Mathf.Abs(party.strength - earned) > 1f)
                    yield return $"bonus-boundary: the {full:F0}-point renowned raid marched as '{party.kind?.defName}' with {party.strength:F0} points, expected LW_WarBand with {earned:F0}";
                else Log.Message($"[LivingWorld:test] bonus-boundary: no bonus without the warlord, {earned:F0} points with him (good)");
                // The first march took the rider with it: he is free again for the next.
                if (party != null) BridgeChecks.RetireBand(map, party);
                // The bonus stops at vanilla's 10,000 points, and takes nothing from a raid that came with more.
                foreach ((float asked, float marched) in new[] { (9000f, 10000f), (14000f, 14000f) })
                {
                    party = DispatchRaid(map, life, f, asked);
                    if (party == null || Mathf.Abs(party.strength - marched) > 1f)
                        yield return $"bonus-boundary: the {asked:F0}-point renowned raid marched with {party?.strength ?? 0f:F0} points, expected {marched:F0}";
                    if (party != null) BridgeChecks.RetireBand(map, party);
                }
                party = null;
                // With the war-band def gone the same march is refused rather than launched with no kind.
                PartyKindDef saved = LWPartyDefOf.LW_WarBand;
                try
                {
                    LWPartyDefOf.LW_WarBand = null;
                    WorldParty refused = DispatchRaid(map, life, f, full);
                    if (refused != null) yield return $"bonus-boundary: with the war-band def gone the raid marched as '{refused.kind?.defName}'; expected no march";
                    else Log.Message("[LivingWorld:test] bonus-boundary: with the war-band def gone the renowned raid refused the march (good)");
                }
                finally { LWPartyDefOf.LW_WarBand = saved; }
            }
            finally
            {
                LivingWorldMod.Stored.worldDanger = danger;
                if (party != null) BridgeChecks.RetireBand(map, party);
                if (rider != null) { comp.figures.Remove(rider); Riders.Release(rider); }
                if (riderPawn != null && !riderPawn.Destroyed) riderPawn.Discard(silentlyRemoveReferences: true);
            }
        }

        /// <summary>An intercepted raiding party's letter and chronicle must not call it a war band (truth rule).</summary>
        private static IEnumerable<string> InterceptWordingNeverSaysWarBand()
        {
            foreach (string key in new[] { "LW_InterceptLabelRaidingParty", "LW_InterceptStoppedRaidingParty", "LW_Audit_EncounterRecordRaidingParty" })
            {
                string text = key.Translate().Resolve();
                if (text.StartsWith("*") || !text.Contains("raiding party", StringComparison.OrdinalIgnoreCase))
                    yield return $"intercept wording: {key} does not name a raiding party ('{text}')";
            }
            if (DefDatabase<ChronicleEventDef>.GetNamedSilentFail("LW_RaidingPartyIntercepted") == null)
                yield return "intercept wording: no LW_RaidingPartyIntercepted chronicle event";
            var raiding = Interception.Wording(LWPartyDefOf.LW_RaidingParty);
            var band = Interception.Wording(LWPartyDefOf.LW_WarBand);
            if (raiding.Chronicle == band.Chronicle || raiding.Label == band.Label || raiding.Record == band.Record)
                yield return "intercept wording: interception shares its wording between the raiding party and the war band";
            string stopped = raiding.StoppedRaid.Translate().Resolve();
            string record = raiding.Record.Translate("a caravan".Named("CARAVAN"), "a faction".Named("FACTION")).Resolve();
            if (stopped.Contains("war band", StringComparison.OrdinalIgnoreCase) || record.Contains("war band", StringComparison.OrdinalIgnoreCase))
                yield return $"intercept wording: raiding-party interception text calls it a war band ('{stopped}' / '{record}')";
            else
                Log.Message("[LivingWorld:test] intercept wording: raiding-party interception keys and chronicle event present (good)");
        }

        /// <summary>The interception announcement for both kinds: the letter and chronicle carry the kind's own wording.</summary>
        private static IEnumerable<string> InterceptAnnounceWordsByKind()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || Find.LetterStack == null) yield break;
            ChronicleLog.State chronicle = comp.chronicle.Snapshot();
            try
            {
                foreach (PartyKindDef kind in new[] { LWPartyDefOf.LW_RaidingParty, LWPartyDefOf.LW_WarBand })
                {
                    if (kind == null) { yield return "intercept announce: no kind to announce"; continue; }
                    var words = Interception.Wording(kind);
                    var known = Find.LetterStack.LettersListForReading.ToHashSet();
                    int entries = comp.chronicle.Count;
                    var ctx = new IncidentContext { kind = ContextKind.Raid, mapLabel = "a caravan", points = 100f };
                    Interception.Announce(Faction.OfPlayer, new List<Pawn>(), ctx, "a band", wasRaid: true, kind);
                    Letter letter = Find.LetterStack.LettersListForReading.FirstOrDefault(l => !known.Contains(l));
                    if (letter == null) { yield return $"intercept announce: the {kind.defName} announcement sent no letter"; continue; }
                    if (letter.Label.Resolve() != words.Label.Translate().Resolve())
                        yield return $"intercept announce: the {kind.defName} letter is labelled '{letter.Label.Resolve()}', expected '{words.Label.Translate().Resolve()}'";
                    else if (comp.chronicle.Count != entries + 1)
                        yield return $"intercept announce: the {kind.defName} announcement wrote {comp.chronicle.Count - entries} chronicle entries, expected 1";
                    else
                        Log.Message($"[LivingWorld:test] intercept announce: the {kind.defName} announcement carried its own wording (good)");
                    Find.LetterStack.RemoveLetter(letter);
                }
            }
            finally { comp.chronicle.Restore(chronicle); }
        }

        /// <summary>A raid at the warlord ride bar that marches as a raiding party (the bar raised over it) with its
        /// seated warlord riding: the bounty letter, open-matters row and feud chronicle never call it a war band.</summary>
        private static IEnumerable<string> RiderAndFeudWordingsNeverSaysWarBand()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null) yield break;
            if (!LivingWorldMod.Settings.raidsAsWarBands) { Log.Message("[LivingWorld:test] rider-wording: raids-as-war-bands is off; skipped"); yield break; }
            if (!Bounties.Active || !Revenge.Live) { Log.Message("[LivingWorld:test] rider-wording: bounties or feuds are off; skipped"); yield break; }
            if (LWPartyDefOf.LW_RaidingParty == null) { Log.Message("[LivingWorld:test] rider-wording: no LW_RaidingParty def; skipped"); yield break; }
            using HostileTown fixture = HostileTown.Take("rider-wording", comp, reachable: true);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            Faction f = life.Settlement.Faction;
            float points = Tuning.T.warlordMinPoints, savedBar = Tuning.T.smallRaidMaxPoints;
            var problems = new List<string>();
            Pawn riderPawn = GenerateFighter(f), colonist = null, avengerPawn = null, killer = null;
            Figure rider = null, avenger = null;
            WorldParty party = null;
            Bounty bounty = null;
            try
            {
                // The dispatch seats a rider only at the warlord points bar; the raised presentation bar keeps the ride small.
                Tuning.T.smallRaidMaxPoints = Mathf.Max(savedBar, points * 1.25f);
                if (riderPawn == null) problems.Add("rider-wording: could not generate a fighter for the town's warlord");
                else
                {
                    Find.WorldPawns.PassToWorld(riderPawn);
                    rider = Figures.Register(riderPawn, FigureRole.Warlord, life.Settlement);
                    if (rider == null) problems.Add("rider-wording: the town would not seat a warlord");
                    else
                    {
                        party = DispatchRaid(map, life, f, points);
                        if (party?.kind?.defName != "LW_RaidingParty") problems.Add($"rider-wording: the {points:F0}-point raid marched as '{party?.kind?.defName}', expected LW_RaidingParty");
                        else if (party.lw_figureId != rider.id) problems.Add($"rider-wording: the seated warlord did not ride the raiding party (carrier {party.lw_figureId})");
                        else
                        {
                            var known = Find.LetterStack.LettersListForReading.ToHashSet();
                            bounty = Bounties.Post(rider, Faction.OfPlayer, 50);
                            Letter letter = bounty == null ? null : Find.LetterStack.LettersListForReading.FirstOrDefault(l => !known.Contains(l));
                            string text = (letter as ChoiceLetter)?.Text.ToString() ?? "";
                            if (!text.Contains("raiding party", StringComparison.OrdinalIgnoreCase)) problems.Add($"rider-wording: the bounty letter does not name a raiding party ('{text}')");
                            if (text.Contains("war band", StringComparison.OrdinalIgnoreCase)) problems.Add($"rider-wording: the bounty letter calls the ride a war band ('{text}')");
                            if (letter != null) Find.LetterStack.RemoveLetter(letter);
                            Matter row = bounty == null ? null : Bounties.Matters(Find.TickManager.TicksGame).FirstOrDefault(m => m.kind == MatterKind.Bounty && m.sortId == bounty.id);
                            if (row == null) problems.Add("rider-wording: no open-matters row for the posted bounty");
                            else if (!row.what.Contains("raiding party", StringComparison.OrdinalIgnoreCase) || row.what.Contains("war band", StringComparison.OrdinalIgnoreCase))
                                problems.Add($"rider-wording: the open-matters row words the ride wrong ('{row.what}')");
                            colonist = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
                            avengerPawn = GenerateFighter(f);
                            killer = GenerateFighter(f);
                            if (colonist == null || avengerPawn == null || killer == null) problems.Add("rider-wording: could not generate the feud's pawns");
                            else
                            {
                                Find.WorldPawns.PassToWorld(colonist);
                                Find.WorldPawns.PassToWorld(avengerPawn);
                                Find.WorldPawns.PassToWorld(killer);
                                avenger = new Figure { id = comp.NextId(), pawn = avengerPawn, role = FigureRole.Warlord, status = FigureStatus.Active,
                                    factionId = f.loadID, homeId = life.Settlement.ID, homeName = life.Settlement.Label,
                                    name = avengerPawn.Name?.ToStringFull ?? avengerPawn.LabelShort, nemesis = colonist,
                                    nemesisName = colonist.Name?.ToStringShort ?? colonist.LabelShort, avenges = "a kin" };
                                comp.figures.Add(avenger);
                                int entries = comp.chronicle.Count;
                                Feuds.Notify_ColonistDied(comp, colonist, new DamageInfo(DamageDefOf.Cut, 999f, instigator: killer));
                                string feudText = comp.chronicle.Count == entries + 1 ? comp.chronicle.entries[^1].text : null;
                                if (feudText == null) problems.Add("rider-wording: the avenged feud wrote no chronicle entry");
                                else if (feudText.Contains("war band", StringComparison.OrdinalIgnoreCase)) problems.Add($"rider-wording: the avenged feud chronicle calls the killers a war band ('{feudText}')");
                                else Log.Message($"[LivingWorld:test] rider-wording: the avenged feud reads '{feudText}'");
                            }
                        }
                    }
                }
            }
            finally
            {
                Tuning.T.smallRaidMaxPoints = savedBar;
                if (bounty != null) Bounties.End(bounty, BountyEnd.Off);
                if (party != null) BridgeChecks.RetireBand(map, party);
                if (avenger != null) comp.figures.Remove(avenger);
                if (rider != null) { comp.figures.Remove(rider); Riders.Release(rider); }
                foreach (Pawn p in new[] { riderPawn, colonist, avengerPawn, killer })
                    if (p != null && !p.Destroyed) p.Discard(silentlyRemoveReferences: true);
            }
            foreach (string problem in problems) yield return $"rider-wording: {problem}";
            if (problems.Count == 0) Log.Message("[LivingWorld:test] rider-wording: the rider's bounty, its open row and the avenged feud never said war band (good)");
        }

        /// <summary>A generated humanlike fighter of <paramref name="f"/>, the kind the crowning cases use.</summary>
        private static Pawn GenerateFighter(Faction f)
        {
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            return kind == null ? null : TestPeople.New(kind, f, 40f); // no minor becomes a warlord
        }

        /// <summary>Send a raid of <paramref name="points"/> points from <paramref name="home"/> the way a storyteller raid
        /// would, and return the party that set out (null: the raid did not march).</summary>
        private static WorldParty DispatchRaid(Map map, CompSettlementLife life, Faction f, float points)
        {
            var parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            parms.faction = f;
            parms.points = points;
            parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            parms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            Bridge.PreferredSource[f.loadID] = life.Settlement.ID;
            bool dispatched;
            try { dispatched = Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, parms); }
            finally { Bridge.PreferredSource.Remove(f.loadID); }
            return dispatched ? WorldParty.All.FirstOrDefault(x => x.deferredParms == parms) : null;
        }

        /// <summary>Put <paramref name="fighters"/> generated fighters of <paramref name="home"/>'s faction in a lord, let
        /// that group arrive under <paramref name="ctx"/>, and return how many new warlords it crowned (then undo everything).</summary>
        private static int CrownTest(LivingWorldComponent comp, Settlement home, IncidentContext ctx, int fighters, int seed)
        {
            Faction f = home.Faction;
            Map map = Neighbourhood.Home;
            if (map == null) return -1;
            using var random = Rand.Block(seed);
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            var pawns = new List<Pawn>();
            for (int i = 0; i < fighters; i++)
            {
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                if (pawn == null) continue;
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                pawns.Add(pawn);
            }
            if (pawns.Count == 0) return -1;
            Lord lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, pawns);
            HashSet<int> before = comp.figures.Where(x => x.role == FigureRole.Warlord && x.homeId == home.ID).Select(x => x.id).ToHashSet();
            int crowns;
            try
            {
                Figures.Notify_GroupArrived(lord, ctx);
                // Count the crowns now, before the cleanup removes them, so the check sees what arrived.
                crowns = comp.figures.Count(x => x.role == FigureRole.Warlord && x.homeId == home.ID && !before.Contains(x.id));
            }
            finally
            {
                foreach (Figure crowned in comp.figures.Where(x => x.role == FigureRole.Warlord && x.homeId == home.ID && !before.Contains(x.id)).ToList())
                    comp.figures.Remove(crowned);
                foreach (Pawn p in lord.ownedPawns.ToArray())
                {
                    lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                    p.Destroy();
                }
                if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            }
            return crowns;
        }
    }
}
