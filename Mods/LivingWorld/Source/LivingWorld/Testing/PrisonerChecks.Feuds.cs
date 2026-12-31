using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class PrisonerChecks
    {
        // ---- Blood feuds: one letter per feud, two open avengers per colonist ----

        /// <summary>A staged two-kill feud: each sworn feud sends one letter; a third oath is refused; ending a feud
        /// is a chronicle line, never a letter.</summary>
        private static void FeudLetterPileChecks(LivingWorldComponent comp, Map map, Faction f)
        {
            const string check = "feud letters";
            List<Settlement> towns = comp.StateFor(f)?.settlements.Where(s => s.Active && s.Settlement.Spawned && s.Settlement.Faction == f && !Feuds.RecentlyEnded(comp, s.Settlement.ID)).Select(s => s.Settlement).ToList();
            if (towns == null || towns.Count == 0)
            {
                FixtureSkip(check, "the faction has no spawned town free of a feud cooldown");
                return;
            }
            if (comp.figures.Count > Figures.MaxFigures - 4)
            {
                FixtureSkip(check, $"the figure roster leaves no room ({comp.figures.Count}/{Figures.MaxFigures})");
                return;
            }
            Settlement home = towns[0];
            Pawn colonist = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map), out IntVec3 cell)) cell = map.Center;
            GenSpawn.Spawn(colonist, cell, map);
            var made = new List<Figure>();
            var pawns = new List<Pawn> { colonist };
            var feudEnded = new Dictionary<int, int>(comp.feudEnded);
            try
            {
                var seen = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                // Kill one: the town's heir swears, and the feud's one letter goes out with the oath.
                Figure fallen1 = SlayWarlord(home, colonist, made, pawns);
                Figure avenger1 = OpenAvenger(comp, colonist, null);
                int letters1 = AllLettersSince(seen);
                int fellId1 = LastEntryId(comp, "LW_WarlordFell"), swornId1 = LastEntryId(comp, "LW_FeudSworn");
                Log.Message($"[LivingWorld:test] {check}: kill 1 ({fallen1?.name}): avenger {avenger1?.name}, letters {letters1}, open {OpenAvengers(comp, colonist)}, fell #{fellId1} sworn #{swornId1}");
                if (letters1 != 1 || avenger1 == null || OpenAvengers(comp, colonist) != 1) problems.Add($"{check}: the first kill sent {letters1} letters and left {OpenAvengers(comp, colonist)} open avengers");
                if (fellId1 < 0 || swornId1 <= fellId1) problems.Add($"{check}: the fall entry #{fellId1} does not precede the oath it causes #{swornId1}");
                made.Add(avenger1);
                if (avenger1 != null) pawns.Add(avenger1.pawn);
                // Kill two on the same colonist: the second oath is allowed and sends its own one letter.
                seen = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                Figure fallen2 = SlayWarlord(home, colonist, made, pawns);
                Figure avenger2 = OpenAvenger(comp, colonist, avenger1);
                int letters2 = AllLettersSince(seen);
                Log.Message($"[LivingWorld:test] {check}: kill 2 ({fallen2?.name}): avenger {avenger2?.name}, letters {letters2}, open {OpenAvengers(comp, colonist)}");
                if (letters2 != 1 || avenger2 == null || OpenAvengers(comp, colonist) != 2) problems.Add($"{check}: the second kill sent {letters2} letters and left {OpenAvengers(comp, colonist)} open avengers");
                made.Add(avenger2);
                if (avenger2 != null) pawns.Add(avenger2.pawn);
                // Kill three on the same colonist: two oaths already hunt them, so a third is refused, and with no feud
                // the death keeps the warlord-fell letter it would send anyway.
                seen = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                Figure fallen3 = SlayWarlord(home, colonist, made, pawns);
                Figure avenger3 = OpenAvenger(comp, colonist, null, avenger1, avenger2);
                List<Letter> fresh3 = Find.LetterStack.LettersListForReading.Where(l => !seen.Contains(l)).ToList();
                bool fellLetter = fresh3.Count == 1 && fresh3[0].Label.Resolve() == LWChronicleDefOf.LW_WarlordFell.LabelCap.Resolve();
                Log.Message($"[LivingWorld:test] {check}: kill 3 ({fallen3?.name}): avenger {avenger3?.name}, letters {fresh3.Count} (fell letter {fellLetter}), open {OpenAvengers(comp, colonist)}");
                if (!fellLetter || avenger3 != null || OpenAvengers(comp, colonist) != 2) problems.Add($"{check}: a refused third oath against the same colonist sent {fresh3.Count} letters and left {OpenAvengers(comp, colonist)} open avengers");
                if (avenger3 != null) { made.Add(avenger3); pawns.Add(avenger3.pawn); }
                // End the first feud by slaying its avenger: the chronicle carries it, the mailbox does not.
                if (avenger1 == null)
                {
                    problems.Add($"{check}: no avenger to end the first feud with");
                }
                else
                {
                    seen = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                    int ended = HChronicle(comp, "LW_FeudEnded");
                    int fellBefore = LastEntryId(comp, "LW_WarlordFell");
                    avenger1.pawn.Kill(new DamageInfo(DamageDefOf.Cut, 500f, instigator: colonist));
                    int endedLetters = AllLettersSince(seen);
                    int fellAfter = LastEntryId(comp, "LW_WarlordFell"), endedNow = LastEntryId(comp, "LW_FeudEnded");
                    Log.Message($"[LivingWorld:test] {check}: end 1 ({avenger1.name} slain): letters {endedLetters}, chronicle {HChronicle(comp, "LW_FeudEnded") - ended}, fell #{fellAfter} ended #{endedNow}");
                    if (endedLetters != 0) problems.Add($"{check}: ending a feud sent {endedLetters} letters of its own");
                    if (HChronicle(comp, "LW_FeudEnded") != ended + 1) problems.Add($"{check}: the ending was not chronicled");
                    if (fellAfter <= fellBefore || endedNow <= fellAfter) problems.Add($"{check}: the avenger's fall #{fellAfter} does not precede the ending #{endedNow} it causes");
                }
            }
            finally
            {
                HPurgeAllRevenge(comp);
                foreach (Figure fig in made.Where(x => x != null))
                {
                    comp.figures.Remove(fig);
                    if (fig.pawn != null && Find.WorldPawns.Contains(fig.pawn)) Find.WorldPawns.RemovePawn(fig.pawn);
                }
                foreach (Pawn p in pawns)
                {
                    if (p.Destroyed) continue; // a kill already destroyed the pawn
                    if (p.Spawned) p.DeSpawn();
                    p.Destroy();
                }
                comp.feudEnded.Clear();
                foreach (KeyValuePair<int, int> kv in feudEnded) comp.feudEnded[kv.Key] = kv.Value;
            }
        }

        /// <summary>A fresh warlord of the town, slain by the colonist (queued vendettas cleared first); on a map, the
        /// warlord is spawned first, so the kill leaves a corpse for the body request.</summary>
        private static Figure SlayWarlord(Settlement home, Pawn by, List<Figure> made, List<Pawn> pawns, Map map = null)
        {
            HPurgeAllRevenge(LivingWorldComponent.Instance);
            var request = new PawnGenerationRequest(home.Faction.RandomPawnKind(), home.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedBiologicalAge: 52f, fixedChronologicalAge: 52f);
            Pawn fallen = PawnGenerator.GeneratePawn(request);
            pawns.Add(fallen);
            Find.WorldPawns.PassToWorld(fallen);
            Figure fig = Figures.Register(fallen, FigureRole.Warlord, home);
            if (fig != null) made.Add(fig);
            if (map != null)
            {
                if (Find.WorldPawns.Contains(fallen)) Find.WorldPawns.RemovePawn(fallen);
                if (!CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map), out IntVec3 cell)) cell = map.Center;
                GenSpawn.Spawn(fallen, cell, map);
            }
            fallen.Kill(new DamageInfo(DamageDefOf.Cut, 500f, instigator: by));
            return fig;
        }

        private static int OpenAvengers(LivingWorldComponent comp, Pawn nemesis) =>
            comp.figures.Count(a => a.FeudOpen && a.Alive && a.nemesis == nemesis);

        private static Figure OpenAvenger(LivingWorldComponent comp, Pawn nemesis, params Figure[] not) =>
            comp.figures.FirstOrDefault(a => a.FeudOpen && a.Alive && a.nemesis == nemesis && (not == null || !not.Contains(a)));

        private static int AllLettersSince(HashSet<Letter> before) =>
            Find.LetterStack.LettersListForReading.Count(l => !before.Contains(l));

        private static int LastEntryId(LivingWorldComponent comp, string defName) =>
            comp.chronicle.entries.LastOrDefault(e => e.defName == defName)?.id ?? -1;

        /// <summary>A closed feud adds no letter of its own: the body request and the returned body are wardead's
        /// letters, counted as theirs and not as the feud's.</summary>
        private static void FeudClosedFeudChecks(LivingWorldComponent comp, Map map, Faction f)
        {
            const string check = "feud closed";
            if (!WarDead.Active)
            {
                FixtureSkip(check, "war dead is off");
                return;
            }
            List<Settlement> towns = comp.StateFor(f)?.settlements.Where(s => s.Active && s.Settlement.Spawned && s.Settlement.Faction == f && !Feuds.RecentlyEnded(comp, s.Settlement.ID)).Select(s => s.Settlement).ToList();
            if (towns == null || towns.Count == 0)
            {
                FixtureSkip(check, "the faction has no spawned town free of a feud cooldown");
                return;
            }
            if (comp.figures.Count > Figures.MaxFigures - 3)
            {
                FixtureSkip(check, $"the figure roster leaves no room ({comp.figures.Count}/{Figures.MaxFigures})");
                return;
            }
            if (comp.warDead.Count > 0)
            {
                FixtureSkip(check, $"the world already has {comp.warDead.Count} body requests");
                return;
            }
            Settlement home = towns[0];
            Pawn colonist = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map), out IntVec3 cell)) cell = map.Center;
            GenSpawn.Spawn(colonist, cell, map);
            var made = new List<Figure>();
            var pawns = new List<Pawn> { colonist };
            var caravans = new List<Caravan>();
            var feudEnded = new Dictionary<int, int>(comp.feudEnded);
            CompSettlementLife homeLife = home.GetComponent<CompSettlementLife>();
            float fame = homeLife?.fame ?? 0f;
            Figure fallen = null;
            WarDeadRecord record = null;
            bool armed = WarDead.Armed;
            try
            {
                // Stage a feud, then close it by slaying the avenger; the fallen's request is made once the part is armed.
                fallen = SlayWarlord(home, colonist, made, pawns, map);
                Figure avenger = OpenAvenger(comp, colonist, null);
                if (fallen == null || avenger == null)
                {
                    problems.Add($"{check}: no fallen warlord or no avenger sworn after the first kill");
                    return;
                }
                made.Add(avenger);
                if (avenger.pawn != null) pawns.Add(avenger.pawn);
                avenger.pawn.Kill(new DamageInfo(DamageDefOf.Cut, 500f, instigator: colonist));
                if (avenger.FeudOpen) problems.Add($"{check}: slaying the avenger did not close the feud");
                WarDead.Armed = true;
                WarDead.Notify_Died(fallen.pawn, fallen.pawn.Corpse, null, fallen, deathGrudge: false, vendettaCause: -1);
                record = WarDead.For(fallen.pawn);
                if (record == null)
                {
                    problems.Add($"{check}: the armed death notification made no request");
                    return;
                }
                // The ask inside the closed feud: wardead's own letter, and none of the feud's.
                var seen = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                WarDead.DailyCheck(comp);
                List<Letter> askLetters = Find.LetterStack.LettersListForReading.Where(l => !seen.Contains(l)).ToList();
                string askLabel = DAskLabel(record.name);
                bool askIsWarDead = askLetters.Count == 1 && askLetters[0].Label.Resolve() == askLabel;
                Log.Message($"[LivingWorld:test] {check}: ask letters {askLetters.Count}, wardead's own {askIsWarDead}");
                if (!askIsWarDead) problems.Add($"{check}: the ask is not wardead's one letter ({askLetters.Count})");
                if (!record.asked) problems.Add($"{check}: the ask did not mark the request asked");
                // The return inside the closed feud: wardead's own letter, and none of the feud's.
                if (WarDead.BodyOf(record) == null)
                {
                    problems.Add($"{check}: the fallen's body is gone before the return");
                    return;
                }
                Pawn carrier = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                Caravan car = RoadChecks.MakeCaravan(home.Tile, carrier);
                caravans.Add(car);
                DPut(WarDead.BodyOf(record), car);
                seen = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                bool returned = WarDead.Return(record.id, car, home);
                List<Letter> returnLetters = Find.LetterStack.LettersListForReading.Where(l => !seen.Contains(l)).ToList();
                string returnLabel = DReturnedLabel(record.name);
                bool returnIsWarDead = returnLetters.Count == 1 && returnLetters[0].Label.Resolve() == returnLabel;
                Log.Message($"[LivingWorld:test] {check}: return {returned}, letters {returnLetters.Count}, wardead's own {returnIsWarDead}, rest {WarDead.LastFeudRest}");
                if (!returned) problems.Add($"{check}: the return was refused");
                if (!returnIsWarDead) problems.Add($"{check}: the return is not wardead's one letter ({returnLetters.Count})");
                if (WarDead.LastFeudRest != FeudRest.None) problems.Add($"{check}: LastFeudRest is {WarDead.LastFeudRest}");
            }
            finally
            {
                WarDead.Armed = armed;
                HPurgeAllRevenge(comp);
                foreach (Caravan c in caravans) RoadChecks.DisposeCaravan(c);
                if (record != null) comp.warDead.Remove(record);
                if (homeLife != null) homeLife.fame = fame;
                foreach (Figure fig in made.Where(x => x != null))
                {
                    comp.figures.Remove(fig);
                    if (fig.pawn != null && Find.WorldPawns.Contains(fig.pawn)) Find.WorldPawns.RemovePawn(fig.pawn);
                }
                foreach (Pawn p in pawns)
                {
                    if (p.Destroyed) continue;
                    if (p.Spawned) p.DeSpawn();
                    p.Destroy();
                }
                comp.feudEnded.Clear();
                foreach (KeyValuePair<int, int> kv in feudEnded) comp.feudEnded[kv.Key] = kv.Value;
            }
        }

        /// <summary>At the roster cap the slain warlord keeps its place: its death deed lands before the avenger's
        /// registration prunes, so the fallen stays registered with both deeds.</summary>
        private static void FeudRosterCapChecks(LivingWorldComponent comp, Map map, Faction f)
        {
            const string check = "feud roster cap";
            List<Settlement> towns = comp.StateFor(f)?.settlements.Where(s => s.Active && s.Settlement.Spawned && s.Settlement.Faction == f && !Feuds.RecentlyEnded(comp, s.Settlement.ID)).Select(s => s.Settlement).ToList();
            if (towns == null || towns.Count == 0)
            {
                FixtureSkip(check, "the faction has no spawned town free of a feud cooldown");
                return;
            }
            Settlement home = towns[0];
            Pawn colonist = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map), out IntVec3 cell)) cell = map.Center;
            GenSpawn.Spawn(colonist, cell, map);
            var pawns = new List<Pawn> { colonist };
            var feudEnded = new Dictionary<int, int>(comp.feudEnded);
            List<Figure> saved = comp.figures.ToList();
            Figure fallen = null, avenger = null;
            try
            {
                // The list of look-alikes and no others, one short of the cap: the avenger's registration is what prunes.
                comp.figures.Clear();
                while (comp.figures.Count < Figures.MaxFigures - 1)
                    comp.figures.Add(new Figure { id = comp.NextId(), role = FigureRole.Traveller, status = FigureStatus.Active, name = "filler", deeds = new List<int> { 1 } });
                HPurgeAllRevenge(comp);
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(home.Faction.RandomPawnKind(), home.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedBiologicalAge: 52f, fixedChronologicalAge: 52f));
                pawns.Add(pawn);
                Find.WorldPawns.PassToWorld(pawn);
                fallen = Figures.Register(pawn, FigureRole.Warlord, home);
                if (fallen == null)
                {
                    problems.Add($"{check}: the warlord did not register");
                    return;
                }
                Figures.AddDeed(fallen, comp.chronicle.Record(LWChronicleDefOf.LW_FigureRenowned, "an earlier deed", silent: true));
                pawn.Kill(new DamageInfo(DamageDefOf.Cut, 500f, instigator: colonist));
                avenger = OpenAvenger(comp, colonist, null);
                bool kept = comp.figures.Contains(fallen);
                int deeds = fallen.deeds.Count;
                Log.Message($"[LivingWorld:test] {check}: kept {kept}, deeds {deeds}, avenger {avenger?.name ?? "?"}, roster {comp.figures.Count}/{Figures.MaxFigures}");
                if (avenger == null) problems.Add($"{check}: no avenger registered at the cap, the prune path was not exercised");
                if (!kept) problems.Add($"{check}: the cap prune removed the slain warlord");
                if (deeds != 2) problems.Add($"{check}: the fallen kept {deeds} deeds, not 2");
            }
            finally
            {
                HPurgeAllRevenge(comp);
                comp.figures.Clear();
                comp.figures.AddRange(saved);
                Figures.ResetCache();
                if (avenger?.pawn != null)
                {
                    if (Find.WorldPawns.Contains(avenger.pawn)) Find.WorldPawns.RemovePawn(avenger.pawn);
                    pawns.Add(avenger.pawn);
                }
                foreach (Pawn p in pawns)
                {
                    if (p.Destroyed) continue;
                    if (p.Spawned) p.DeSpawn();
                    p.Destroy();
                }
                comp.feudEnded.Clear();
                foreach (KeyValuePair<int, int> kv in feudEnded) comp.feudEnded[kv.Key] = kv.Value;
            }
        }

        /// <summary>A closed association of the same faction and name registered before an open feud must not shadow
        /// it: the body return matches the open oath first and closes it.</summary>
        private static void FeudDuplicateNameChecks(LivingWorldComponent comp, Map map, Faction f)
        {
            const string check = "feud duplicate name";
            List<Settlement> towns = comp.StateFor(f)?.settlements.Where(s => s.Active && s.Settlement.Spawned && s.Settlement.Faction == f && !Feuds.RecentlyEnded(comp, s.Settlement.ID)).Select(s => s.Settlement).ToList();
            if (towns == null || towns.Count == 0)
            {
                FixtureSkip(check, "the faction has no spawned town free of a feud cooldown");
                return;
            }
            if (comp.figures.Count > Figures.MaxFigures - 4)
            {
                FixtureSkip(check, $"the figure roster leaves no room ({comp.figures.Count}/{Figures.MaxFigures})");
                return;
            }
            Settlement home = towns[0];
            Pawn colonist = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map), out IntVec3 cell)) cell = map.Center;
            GenSpawn.Spawn(colonist, cell, map);
            var made = new List<Figure>();
            var pawns = new List<Pawn> { colonist };
            var feudEnded = new Dictionary<int, int>(comp.feudEnded);
            Figure dup = null, fallen = null, avenger = null;
            try
            {
                // The closed look-alike joins the roster first, so a first-match scan would hit it before the open oath.
                Pawn look = PawnGenerator.GeneratePawn(new PawnGenerationRequest(home.Faction.RandomPawnKind(), home.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                    fixedBiologicalAge: 40f, fixedChronologicalAge: 40f));
                Find.WorldPawns.PassToWorld(look);
                dup = Figures.Register(look, FigureRole.Warlord, home);
                fallen = SlayWarlord(home, colonist, made, pawns);
                avenger = OpenAvenger(comp, colonist, null);
                if (dup == null || fallen == null || avenger == null)
                {
                    problems.Add($"{check}: no duplicate, no fallen warlord or no avenger sworn");
                    return;
                }
                made.Add(dup);
                made.Add(avenger);
                pawns.Add(look);
                dup.avenges = fallen.name;
                var seen = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                FeudRest rest = Feuds.Notify_BodyReturned(comp, home.Faction.loadID, fallen.name, out Figure matched);
                int letters = AllLettersSince(seen);
                Log.Message($"[LivingWorld:test] {check}: rest {rest}, matched the open oath {matched == avenger}, open after {avenger.FeudOpen}, letters {letters}");
                if (rest != FeudRest.Ended) problems.Add($"{check}: the return reported {rest} instead of Ended for the open oath");
                if (matched != avenger) problems.Add($"{check}: the closed duplicate shadowed the open feud");
                if (avenger.FeudOpen) problems.Add($"{check}: the body return left the open feud open");
                if (letters != 0) problems.Add($"{check}: the body return sent {letters} letters");
            }
            finally
            {
                HPurgeAllRevenge(comp);
                foreach (Figure fig in made.Where(x => x != null))
                {
                    comp.figures.Remove(fig);
                    if (fig.pawn != null && Find.WorldPawns.Contains(fig.pawn)) Find.WorldPawns.RemovePawn(fig.pawn);
                }
                foreach (Pawn p in pawns)
                {
                    if (p.Destroyed) continue;
                    if (p.Spawned) p.DeSpawn();
                    p.Destroy();
                }
                comp.feudEnded.Clear();
                foreach (KeyValuePair<int, int> kv in feudEnded) comp.feudEnded[kv.Key] = kv.Value;
            }
        }
    }
}