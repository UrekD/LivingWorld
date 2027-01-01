using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>A faction's leader is not lost to a stand-in the mod throws away, and a save that lost one gets another on load.</summary>
    public static partial class DiplomacyChecks
    {
        /// <summary>A living faction whose known ruler sits quietly in the world.</summary>
        private static FactionState Ruled(LivingWorldComponent comp, FactionState except = null) =>
            comp.factionStates.FirstOrDefault(s => s != except && FactionState.IsSimulated(s.faction) && !s.faction.defeated
                && s.faction.leader is Pawn l && !l.Dead && !l.Spawned && l.ParentHolder == null && Find.WorldPawns.Contains(l)
                && s.rulerThingId == l.thingIDNumber && Figures.Of(l) == null);

        /// <summary>An oath ends with the ruler who swore it, before the day's step gives the heir a goal; and a people that is no more has no
        /// succession, no vow and no goal to tell.</summary>
        private static IEnumerable<string> DeadRulersOath()
        {
            var bad = new List<string>();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = Ruled(comp), other = Ruled(comp, fs);
            if (fs == null || other == null)
            {
                bad.Add("dead ruler's oath: no two living factions with a ruler in the world");
                return bad;
            }
            Faction f = fs.faction;
            Pawn old = f.leader, heir = TestPeople.New(old.kindDef, f);
            int lastId = comp.chronicle.entries.Count > 0 ? comp.chronicle.entries[^1].id : -1;
            var saved = (fs.rulerThingId, fs.lastLeaderThingId, fs.lastLeaderName, fs.houseLeaderId, fs.pendingNewHouse,
                fs.goal, fs.goalTargetId, fs.goalSince, fs.goalProgress, fs.rulerAgeDays, fs.rulerAgeAnchorTick, fs.rulerRollTick);
            var traits = fs.rulerTraits.ToList();
            var friends = fs.rulerFriends.ToList();
            List<string> Told() => comp.chronicle.entries.Where(e => e.id > lastId && e.factionA == f.loadID).Select(e => e.defName).ToList();
            bool Vow() => Diplomacy.ExplainWar(comp, f, other.faction, WarCauseKind.Ordinary).Facts.Any(w => w.kind == WhyKind.Vow);
            float Chance(RulerGoalKind goal)
            {
                (fs.goal, fs.goalTargetId) = (goal, other.factionId);
                return Diplomacy.WarChance(fs, other, 1f);
            }
            try
            {
                float none = Chance(RulerGoalKind.Hold), sworn = Chance(RulerGoalKind.Conquer);
                string vow = Diplomacy.CauseFor(comp, fs, other, out _);
                if (!fs.GoalAgainst(other.faction) || !Vow() || !vow.Contains(old.Name.ToStringShort)) bad.Add($"dead ruler's oath: the living ruler's vow is no cause of war: {vow}");
                f.leader = heir;
                float after = Diplomacy.WarChance(fs, other, 1f);
                string cause = Diplomacy.CauseFor(comp, fs, other, out _);
                if (after != none) bad.Add($"dead ruler's oath: the chance of war is {after} under the heir, {none} without an oath, {sworn} with it");
                if (fs.GoalAgainst(other.faction) || Vow() || cause.Contains(Rulers.GoalLabel(comp, fs))) bad.Add($"dead ruler's oath: the heir carries it: {cause}");

                // The day after the fall, then the day the goal has run out.
                (fs.lastLeaderThingId, fs.houseLeaderId, fs.pendingNewHouse) = (old.thingIDNumber, heir.thingIDNumber, false);
                f.defeated = true;
                Narrative.FactionDay(fs);
                fs.rulerThingId = heir.thingIDNumber;
                (fs.goal, fs.goalTargetId, fs.goalSince) = (RulerGoalKind.Conquer, other.factionId, SimClock.Now - 3 * GenDate.TicksPerYear);
                Narrative.FactionDay(fs);
                if (Told().Count > 0) bad.Add("dead ruler's oath: a fallen people still tells " + string.Join(", ", Told()));
                f.defeated = false;
                (fs.rulerThingId, fs.lastLeaderThingId, fs.goal, fs.goalTargetId, fs.rulerRollTick) = (heir.thingIDNumber, old.thingIDNumber, RulerGoalKind.Hold, -1, SimClock.Now);
                Narrative.FactionDay(fs);
                if (Told().Count(d => d == LWChronicleDefOf.LW_LeaderChanged.defName) != 1) bad.Add("dead ruler's oath: a living people's succession is not told once: " + string.Join(", ", Told()));
            }
            finally
            {
                f.defeated = false;
                f.leader = old;
                (fs.rulerThingId, fs.lastLeaderThingId, fs.lastLeaderName, fs.houseLeaderId, fs.pendingNewHouse,
                    fs.goal, fs.goalTargetId, fs.goalSince, fs.goalProgress, fs.rulerAgeDays, fs.rulerAgeAnchorTick, fs.rulerRollTick) = saved;
                fs.rulerTraits.Clear();
                fs.rulerTraits.AddRange(traits);
                fs.rulerFriends.Clear();
                fs.rulerFriends.AddRange(friends);
                comp.chronicle.RollbackAfter(lastId);
                if (!heir.Destroyed) heir.Destroy();
                if (!heir.Discarded) heir.Discard(silentlyRemoveReferences: true);
            }
            return bad;
        }

        /// <summary>The load step gives a leaderless faction a leader without a letter, a succession entry or a draw from the shared random
        /// stream; one that never had a ruler and a defeated one stay as they are.</summary>
        private static IEnumerable<string> LostLeader()
        {
            var bad = new List<string>();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = Ruled(comp), other = Ruled(comp, fs);
            if (fs == null || other == null)
            {
                bad.Add("lost leader: no two living factions with a ruler in the world");
                return bad;
            }
            Faction f = fs.faction, g = other.faction;
            Pawn old = f.leader, otherLeader = g.leader;
            int otherRuler = other.rulerThingId, lastId = comp.chronicle.entries.Count > 0 ? comp.chronicle.entries[^1].id : -1;
            var letters = Find.LetterStack.LettersListForReading.ToList();
            int legends = comp.legends.Count, legendId = comp.nextLegendId;
            var saved = (fs.rulerThingId, fs.lastLeaderThingId, fs.lastLeaderName, fs.houseLeaderId, fs.house, fs.houseGenerations,
                fs.pendingNewHouse, fs.pendingOldHouse, fs.pendingOldGenerations, fs.pendingOutgoing, fs.pendingIncoming,
                fs.goal, fs.goalTargetId, fs.goalSince, fs.goalProgress, fs.rulerAgeDays, fs.rulerAgeAnchorTick, fs.rulerRollTick);
            var traits = fs.rulerTraits.ToList();
            var friends = fs.rulerFriends.ToList();
            var made = new List<Pawn>();
            try
            {
                // As such a save loads: the pawn is nowhere and the reference is empty.
                Find.WorldPawns.RemovePawn(old);
                f.leader = null;
                fs.house ??= "Ealding"; // with a house, vanilla's pick would be a succession for the mod
                comp.ReconcileLoadedWorld();
                Pawn heir = f.leader;
                if (heir == null || heir.Dead || !Find.WorldPawns.Contains(heir))
                {
                    bad.Add($"lost leader: after the load step {f.Name} has {(heir == null ? "no leader" : "a leader who is dead or not in the world")}");
                    return bad;
                }
                made.Add(heir);
                if (Find.LetterStack.LettersListForReading.Count != letters.Count) bad.Add("lost leader: the repair sent a letter");
                Rand.PushState(72342);
                try
                {
                    Narrative.FactionDay(fs);
                }
                finally
                {
                    Rand.PopState();
                }
                foreach (ChronicleEntry e in comp.chronicle.entries.Where(x => x.id > lastId))
                    if (e.defName == LWChronicleDefOf.LW_LeaderChanged.defName || e.defName == LWChronicleDefOf.LW_NewHouse.defName || e.defName == LWChronicleDefOf.LW_RulerDied.defName)
                        bad.Add($"lost leader: the day after the repair chronicled {e.defName}: {e.text}");
                if (fs.rulerThingId != heir.thingIDNumber) bad.Add("lost leader: the new leader got no temperament and goal");

                Name name = heir.Name;
                Rand.PushState(72344);
                try
                {
                    heir.Name = null;
                    fs.lastLeaderThingId = old.thingIDNumber;
                    fs.rulerRollTick = SimClock.Now;
                    Narrative.FactionDay(fs);
                    if (fs.lastLeaderThingId != heir.thingIDNumber || fs.lastLeaderName != heir.LabelShort
                        || !Rulers.Line(comp, fs).Contains(heir.LabelShort, System.StringComparison.OrdinalIgnoreCase) || Rulers.HouseLabel(fs) != "") // the game writes a capital after a colon
                        bad.Add($"lost leader: an unnamed successor lost their label or gained a surname: {fs.lastLeaderName} / {heir.LabelShort} / {Rulers.Line(comp, fs)} / {Rulers.HouseLabel(fs)}");
                }
                finally
                {
                    heir.Name = name;
                    Rand.PopState();
                }

                // A house that had one ruler.
                (fs.pendingNewHouse, fs.pendingOldHouse, fs.pendingOldGenerations) = (true, "Ealding", 1);
                Rand.PushState(72345);
                try { Narrative.FactionDay(fs); }
                finally { Rand.PopState(); }
                string ended = comp.chronicle.entries.FindLast(e => e.id > lastId && e.def == LWChronicleDefOf.LW_NewHouse)?.text;
                if (ended?.EndsWith("after 1 ruler.") != true) bad.Add($"lost leader: the end of a house after its first ruler reads: {ended}");

                f.leader = null;
                float plain = NextRandom(null), after = NextRandom(comp);
                if (f.leader == null) bad.Add("lost leader: a second loss was not repaired");
                else made.Add(f.leader);
                if (plain != after) bad.Add("lost leader: the repair moved the shared random stream");

                g.leader = null;
                other.rulerThingId = -1;
                Rulers.RepairMissingLeaders(comp);
                if (g.leader != null) bad.Add("lost leader: a faction that never had a ruler was given one");
                other.rulerThingId = otherRuler;
                g.leader = null;
                g.defeated = true;
                Rulers.RepairMissingLeaders(comp);
                if (g.leader != null) bad.Add("lost leader: a defeated faction was given a leader");
                if (bad.Count == 0) Log.Message($"[LivingWorld:test] lost leader: {f.Name} got {heir.LabelShort} for {old.LabelShort} on load, quietly");
            }
            finally
            {
                g.defeated = false;
                g.leader = otherLeader;
                other.rulerThingId = otherRuler;
                f.leader = old;
                if (!Find.WorldPawns.Contains(old)) Find.WorldPawns.PassToWorld(old, PawnDiscardDecideMode.KeepForever);
                foreach (Pawn p in made) Find.WorldPawns.ForcefullyKeptPawns.Remove(p); // the world's own cleaning takes them
                (fs.rulerThingId, fs.lastLeaderThingId, fs.lastLeaderName, fs.houseLeaderId, fs.house, fs.houseGenerations,
                    fs.pendingNewHouse, fs.pendingOldHouse, fs.pendingOldGenerations, fs.pendingOutgoing, fs.pendingIncoming,
                    fs.goal, fs.goalTargetId, fs.goalSince, fs.goalProgress, fs.rulerAgeDays, fs.rulerAgeAnchorTick, fs.rulerRollTick) = saved;
                fs.rulerTraits.Clear();
                fs.rulerTraits.AddRange(traits);
                fs.rulerFriends.Clear();
                fs.rulerFriends.AddRange(friends);
                comp.chronicle.RollbackAfter(lastId);
                if (comp.legends.Count > legends) comp.legends.RemoveRange(legends, comp.legends.Count - legends);
                comp.nextLegendId = legendId;
                foreach (Letter l in Find.LetterStack.LettersListForReading.Except(letters).ToList()) Find.LetterStack.RemoveLetter(l);
            }
            return bad;
        }

        /// <summary>The first number of a fixed random stream, after the repair ran in it (null: without the repair).</summary>
        private static float NextRandom(LivingWorldComponent repair)
        {
            Rand.PushState(72343);
            try
            {
                if (repair != null) Rulers.RepairMissingLeaders(repair);
                return Rand.Value;
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>A figure takes the place of a group member who is the faction's leader: the leader goes back to the world, alive.</summary>
        private static IEnumerable<string> LeaderReplaced()
        {
            var bad = new List<string>();
            Map map = Neighbourhood.Home;
            FactionState fs = Ruled(LivingWorldComponent.Instance);
            if (map == null || fs == null)
            {
                bad.Add("leader replaced: no colony map or no faction with a ruler");
                return bad;
            }
            Faction f = fs.faction;
            Pawn ruler = f.leader;
            PawnKindDef kind = f.RandomPawnKind();
            Pawn Fresh() => PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            Pawn drawn = Fresh(), figure = Fresh();
            Lord lord = null;
            try
            {
                GenSpawn.Spawn(drawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, new List<Pawn> { drawn });
                f.leader = drawn; // as when vanilla draws the leader for a raid's chief
                if (!Figures.Swap(lord, drawn, figure, asTrader: false)) bad.Add("leader replaced: the swap was refused");
                else if (drawn.Destroyed || !Find.WorldPawns.Contains(drawn)) bad.Add($"leader replaced: the leader of {f.Name} was thrown away (destroyed {drawn.Destroyed})");
                else Log.Message($"[LivingWorld:test] leader replaced: the leader of {f.Name} went back to the world");
            }
            finally
            {
                f.leader = ruler;
                foreach (Pawn p in new[] { drawn, figure })
                {
                    if (p.Destroyed) continue;
                    p.GetLord()?.Notify_PawnLost(p, PawnLostCondition.Vanished);
                    if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                    else p.Destroy();
                }
                if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            }
            return bad;
        }

        /// <summary>A town of this faction no known person lives in: only the figure a case makes can come from there.</summary>
        internal static Settlement UnknownTown(LivingWorldComponent comp, FactionState fs) =>
            fs?.settlements.FirstOrDefault(s => s.Active && s.Settlement?.Faction == fs.faction && !comp.figures.Any(x => x.homeId == s.Settlement.ID))?.Settlement;

        private static Pawn FreshMember(Faction f, PawnKindDef kind) =>
            PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false, fixedBiologicalAge: 40f, fixedChronologicalAge: 40f));

        /// <summary>Takes a case's group apart: no context, figure, pawn or lord of it stays.</summary>
        internal static void DropGroup(LivingWorldComponent comp, Map map, Lord lord, Figure figure, IEnumerable<Pawn> pawns)
        {
            if (lord != null) comp.contexts.RemoveAll(x => x.lordId == lord.loadID);
            if (figure != null) comp.figures.Remove(figure);
            Figures.ResetCache();
            foreach (Pawn p in pawns)
            {
                if (p.Destroyed) continue;
                p.GetLord()?.Notify_PawnLost(p, PawnLostCondition.Vanished);
                if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                else p.Destroy();
            }
            if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
        }

        /// <summary>A town's warlord joins a raid the faction's leader is in: another raider makes room, the leader stays and fights, and the band is as large as before.</summary>
        private static IEnumerable<string> LeaderFightsOn()
        {
            var bad = new List<string>();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            FactionState fs = comp.factionStates.FirstOrDefault(s => Ruled(comp, s) != null && UnknownTown(comp, s) != null && FactionState.IsSimulated(s.faction) && s.faction.leader != null);
            Settlement home = UnknownTown(comp, fs);
            if (map == null || home == null)
            {
                bad.Add("leader fights on: no colony map or no town without known people");
                return bad;
            }
            Faction f = fs.faction;
            Pawn ruler = f.leader;
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            var band = new List<Pawn>();
            Pawn warlord = FreshMember(f, kind);
            Figure figure = null;
            Lord lord = null;
            try
            {
                // All of one kind: the first is the strongest, so the leader is the one the warlord would replace.
                for (int i = 0; i < Tuning.T.warlordMinFighters; i++)
                {
                    Pawn p = FreshMember(f, kind);
                    band.Add(p);
                    GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                }
                Find.WorldPawns.PassToWorld(warlord);
                figure = Figures.Register(warlord, FigureRole.Warlord, home);
                lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, band);
                Pawn drawn = band[0];
                f.leader = drawn; // as when vanilla draws the leader for the raid's chief
                Figures.Notify_GroupArrived(lord, new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = home.ID,
                    originName = home.Label, factionId = f.loadID, partyId = comp.NextId(), lw_figureId = figure.id, points = Tuning.T.warlordMinPoints });
                if (!warlord.Spawned || warlord.GetLord() != lord) bad.Add("leader fights on: the warlord did not come along");
                if (!drawn.Spawned || drawn.GetLord() != lord) bad.Add($"leader fights on: the leader of {f.Name} left the raid that was announced with them");
                if (lord.ownedPawns.Count != band.Count || lord.numPawnsEverGained != band.Count)
                    bad.Add($"leader fights on: {lord.ownedPawns.Count} fighters, {lord.numPawnsEverGained} counted for the flight (expected {band.Count} and {band.Count})");
                if (bad.Count == 0) Log.Message($"[LivingWorld:test] leader fights on: the leader of {f.Name} and {warlord.LabelShort} raid together, {lord.ownedPawns.Count} fighters");
            }
            finally
            {
                f.leader = ruler;
                band.Add(warlord);
                DropGroup(comp, map, lord, figure, band);
            }
            return bad;
        }

        /// <summary>A traveller takes the place of a visitor who is the faction's leader: vanilla's worker, which goes on with its own list, finds the traveller
        /// there and not the leader who left. A trade mark from an earlier visit does not come along.</summary>
        private static IEnumerable<string> VisitorListFollows()
        {
            var bad = new List<string>();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            FactionState fs = comp.factionStates.FirstOrDefault(s => FactionState.IsSimulated(s.faction) && s.faction.leader != null && UnknownTown(comp, s) != null);
            Settlement home = UnknownTown(comp, fs);
            if (map == null || home == null)
            {
                bad.Add("visitor list: no colony map or no town without known people");
                return bad;
            }
            Faction f = fs.faction;
            Pawn ruler = f.leader;
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            var pawns = new List<Pawn>();
            Pawn traveller = FreshMember(f, kind);
            Figure figure = null;
            Lord lord = null;
            IncidentContext scope = Bridge.Scope;
            try
            {
                for (int i = 0; i < 3; i++)
                {
                    Pawn p = FreshMember(f, kind);
                    pawns.Add(p);
                    GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                }
                Find.WorldPawns.PassToWorld(traveller);
                figure = Figures.Register(traveller, FigureRole.Traveller, home);
                traveller.mindState.wantsToTradeWithColony = true;
                // The oldest makes room for a traveller (the first of them, as the mod picks).
                Pawn drawn = pawns[0];
                foreach (Pawn p in pawns)
                    if (p.ageTracker.AgeBiologicalYears > drawn.ageTracker.AgeBiologicalYears) drawn = p;
                int slot = pawns.IndexOf(drawn);
                f.leader = drawn; // as when vanilla draws the leader for a visitor
                var group = new List<Pawn>(pawns); // the worker's list
                Bridge.Scope = new IncidentContext { id = comp.NextId(), kind = ContextKind.Visit, originId = home.ID, originName = home.Label,
                    factionId = f.loadID, partyId = -1, createdTicks = Find.TickManager.TicksGame };
                lord = LordMaker.MakeNewLord(f, new LordJob_VisitColony(f, map.Center), map, group);
                if (!traveller.Spawned || traveller.GetLord() != lord || drawn.Spawned)
                {
                    bad.Add($"visitor list: the traveller did not take the place of the oldest visitor (spawned {traveller.Spawned}, the visitor {drawn.Spawned})");
                    return bad;
                }
                if (group.Count != pawns.Count || group[slot] != traveller) bad.Add($"visitor list: slot {slot} holds {group[slot].LabelShort}, not the traveller");
                if (group.Any(p => p.GetLord() != lord)) bad.Add("visitor list: the worker can still make a small trader of someone who left");
                if (group.Find(x => f.leader == x) != null) bad.Add($"visitor list: the letter would name the leader of {f.Name}, who left");
                if (traveller.mindState.wantsToTradeWithColony || traveller.trader != null) bad.Add("visitor list: the traveller came with the trade of an earlier visit");
                if (bad.Count == 0) Log.Message($"[LivingWorld:test] visitor list: {traveller.LabelShort} holds the slot of the leader of {f.Name}, who went home");
            }
            finally
            {
                Bridge.Scope = scope;
                f.leader = ruler;
                pawns.Add(traveller);
                DropGroup(comp, map, lord, figure, pawns);
            }
            return bad;
        }

        /// <summary>The run's check before the halfway save counts a leader who is destroyed, discarded or in no pawn list, and no other.</summary>
        private static IEnumerable<string> LostLeaderCounts()
        {
            var bad = new List<string>();
            FactionState fs = Ruled(LivingWorldComponent.Instance);
            if (fs == null)
            {
                bad.Add("lost leader counts: no faction with a ruler in the world");
                return bad;
            }
            Faction f = fs.faction;
            Pawn ruler = f.leader;
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            Pawn stray = FreshMember(f, kind), destroyed = FreshMember(f, kind), discarded = FreshMember(f, kind);
            int Gone(Pawn leader, string what)
            {
                f.leader = leader;
                var gone = new List<string>();
                AutoTest.LogLeaders($"in the check ({what})", gone);
                return gone.Count;
            }
            try
            {
                destroyed.Destroy();
                Find.WorldPawns.PassToWorld(discarded, PawnDiscardDecideMode.Discard);
                int before = Gone(ruler, "as it is");
                foreach ((Pawn leader, string what, int more) in new[] { (stray, "in no pawn list", 1), (destroyed, "destroyed", 1), (discarded, "discarded", 1), ((Pawn)null, "none", 0) })
                {
                    int found = Gone(leader, what) - before;
                    if (found != more) bad.Add($"lost leader counts: a leader {what} adds {found} to the run's losses (expected {more})");
                }
            }
            finally
            {
                f.leader = ruler;
                if (!stray.Destroyed) stray.Destroy();
            }
            return bad;
        }
    }
}
