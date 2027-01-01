using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class NewsChecks
    {
        /// <summary>The Region page's state of the world block, on fixtures given back in a finally: a fabricated war
        /// placed in the list, one staged famine day on a town that had none, and one faction's dark-age stamp. The
        /// war earns its name from a town entry at a chronicle id no case uses; the chronicle is snapshotted and
        /// restored around the read.</summary>
        private static void WorldState()
        {
            LivingWorldComponent comp = Comp;
            List<War> savedWars = comp.wars;
            var savedHunger = comp.activeSettlements.Where(s => s.famineDays > 0).ToDictionary(s => s, s => s.famineDays);
            var savedDark = comp.livingStates.ToDictionary(fs => fs, fs => fs.darkAgeUntilTick);
            var page = new Page_Region();
            const int fakeWarId = 2000000021, fakeCauseId = 2000000022, fakeEntryId = 2000000023;
            ChronicleLog log = Chronicle;
            ChronicleLog.State logState = log.Snapshot();
            var real = towns.Select(s => s.Faction).First(f => f != null && !f.defeated && !f.IsPlayer);
            var other = towns.Select(s => s.Faction).First(f => f != null && f != real && !f.defeated);
            var cap = new ChronicleEntry { id = fakeEntryId, defName = "LW_SettlementCaptured", causeId = fakeCauseId, ticksAbs = SimClock.TicksAbs, factionA = real.loadID, factionB = other.loadID, placeName = Mark + " Silverbrook" };
            var old = new War { id = fakeWarId, factionA = real.loadID, factionB = other.loadID, nameA = real.Name,
                nameB = other.Name, chronicleId = fakeCauseId, battles = 3, startTicks = SimClock.Now - 2 * GenDate.TicksPerYear };
            int year = GenDate.Year((long)SimClock.TicksAbs - SimClock.Now + old.startTicks, 0f);
            CompSettlementLife pick = comp.activeSettlements[0];
            try
            {
                // One town goes hungry, one war is fought, and the chronicle tells of the town it took.
                foreach (CompSettlementLife s in comp.activeSettlements) s.famineDays = 0;
                foreach (FactionState fs in savedDark.Keys) fs.darkAgeUntilTick = FactionState.Never;
                pick.famineDays = 1;
                comp.wars = new List<War> { old };
                log.entries.Add(cap);
                log.Revision++;
                float real0 = UnityEngine.Time.realtimeSinceStartup;
                page.RefreshWorldState(log, real0);
                string expected = "1 town goes hungry · 1 war is being fought · the longest: The War for "
                    + Mark + " Silverbrook (" + year + ").";
                Expect(Page_Region.WarLine(comp) == expected, $"world state: the first line reads '{Page_Region.WarLine(comp)}', expected '{expected}'");
                Expect(page.stateLines.Count == 1 && page.stateLines[0] == expected, "world state: the block did not hold the line it built");
                Expect(Page_Region.AgeLine(comp) == null, "world state: a dark age was named where none was set");

                // A town razed today stays on the list until the day turns: it goes hungry no more and is in nobody's reach.
                try
                {
                    pick.initialized = false;
                    Expect(Page_Region.WarLine(comp).StartsWith("No town goes hungry"), $"world state: a town that is gone still goes hungry ('{Page_Region.WarLine(comp)}')");
                    Expect(!Reeve.TryReach(comp, pick.Settlement.Tile, 1f, out List<CompSettlementLife> reach) || !reach.Contains(pick), "world state: a town that is gone is still in reach");
                }
                finally { pick.initialized = true; }

                // Same read inside the throttle: kept, not rebuilt.
                page.RefreshWorldState(log, real0 + 0.1f);
                Expect(page.stateLines.Count == 1 && page.stateLines[0] == expected, "world state: the throttle rebuilt the block");

                // One faction in a dark age: the block gains its second line.
                FactionState dark = comp.livingStates.First(fs => fs.settlements.Count > 0);
                dark.darkAgeUntilTick = SimClock.Now + GenDate.TicksPerYear;
                page.stateRevision = -1; // force the rebuild without waiting for the throttle
                page.RefreshWorldState(log, real0 + 1f);
                Expect(Page_Region.AgeLine(comp) == dark.faction.Name + " is in a dark age",
                    $"world state: the dark age line reads '{Page_Region.AgeLine(comp)}'");
                Expect(page.stateLines.Count == 2 && page.stateLines[1] == Page_Region.AgeLine(comp), "world state: the dark age did not join the block");

                // A quiet world: one line that says so, and no dark-age line.
                comp.wars = new List<War>();
                dark.darkAgeUntilTick = FactionState.Never;
                pick.famineDays = 0;
                page.stateRevision = -1;
                page.RefreshWorldState(log, real0 + 2f);
                Expect(page.stateLines.Count == 1 && page.stateLines[0] == "The world is quiet: no town goes hungry and no war is fought.",
                    $"world state: the quiet line reads '{(page.stateLines.Count > 0 ? page.stateLines[0] : "<empty>")}'");
            }
            finally
            {
                comp.wars = savedWars;
                foreach (CompSettlementLife s in comp.activeSettlements) s.famineDays = savedHunger.TryGetValue(s, out var days) ? days : 0;
                foreach (var pair in savedDark) pair.Key.darkAgeUntilTick = pair.Value;
                log.Restore(logState); // entries back in place, revision moved
                Expect(log.entries.SequenceEqual(logState.entries), "world state: the chronicle was not put back");
            }
        }

        /// <summary>News about a colonist's home town names them; three of them are two names and a count; a town nobody comes from adds nothing.</summary>
        private static void HomeTown()
        {
            LivingWorldComponent comp = Comp;
            const int town = 2000000024;
            List<Pawn> people = PawnsFinder.AllMaps_FreeColonists.Where(p => !p.Dead).Take(3).ToList();
            var entry = new ChronicleEntry { defName = "LW_Famine", text = Mark + " famine.", worldObjectId = town };
            Expect(people.Count == 3, $"home town: {people.Count} colonists, the case needs 3");
            Expect(Roots.Display(entry) == entry.text, "home town: a town nobody comes from got an ending");
            var added = new List<PawnRoot>();
            try
            {
                for (int i = 0; i < people.Count; i++)
                {
                    var root = new PawnRoot { pawn = people[i], settlementId = town, settlementName = Mark };
                    comp.roots.Add(root);
                    added.Add(root);
                    string names = string.Join(i == 2 ? ", " : " and ", people.Take(2).Take(i + 1).Select(p => p.LabelShort));
                    string expected = entry.text + " (home of " + names + (i == 2 ? " and 1 more)" : ")");
                    Expect(Roots.Display(entry) == expected, $"home town: reads '{Roots.Display(entry)}', expected '{expected}'");
                }
            }
            finally { comp.roots.RemoveAll(added.Contains); }
        }
    }
}
