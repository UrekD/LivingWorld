using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>One person of the colony and a town: the people who hold it, or (null) the year since when it is a ruin.</summary>
    public readonly record struct EndPerson(string Name, string Town, string People, int RuinYear = 0);

    /// <summary>What the lines under the credits read from the game state; tests build it from fixtures.</summary>
    public sealed class EndInput
    {
        public string colony = "?";
        /// <summary>How long the colony stood, as the game words a period.</summary>
        public string stood = "?";
        /// <summary>The colony's first day: what is recorded before it is the older world.</summary>
        public int startYear = int.MinValue, startDay;
        public int renownTier;
        public readonly List<EndPerson> homes = new List<EndPerson>();
        /// <summary>Lines 4 and 5: who has been held in a town the longest, and the first who lives in one as one of its people.</summary>
        public EndPerson? captive, settled;
        public int friends;
        public readonly List<string> towns = new List<string>();
        public int ruins;
        /// <summary>The people of an open blood feud, and the two sides of a war; null when there is none.</summary>
        public string feud, warA, warB;
        /// <summary>The colony leaves the world with this ending.</summary>
        public bool leaves;
    }

    /// <summary>"The world, on this day": at most twelve lines under the game's own text when a game is won. Each is a recorded fact and stands only
    /// when there is something to say; nothing is saved and nothing in the world changes.</summary>
    public static class EndCredits
    {
        public const int MaxLines = 12;
        private const int MaxHomes = 2, MaxTowns = 3;

        public static List<string> Lines(IReadOnlyList<LegendRecord> records, EndInput input)
        {
            var lines = new List<string>();
            int first = int.MaxValue;
            var during = new HashSet<int>();
            var before = new HashSet<int>();
            foreach (LegendRecord r in records ?? Array.Empty<LegendRecord>())
            {
                first = Math.Min(first, r.year);
                if (r.kind != LegendKind.Fall || LegendRecords.IsHome(r)) continue; // the peoples that fell, not a home you left
                bool older = r.year < input.startYear || r.year == input.startYear && r.day < input.startDay;
                (older ? before : during).Add(r.factionA);
            }
            if (first < input.startYear)
                lines.Add("LW_End_Stood".Translate(input.colony.Named("COLONY"), input.stood.Named("PERIOD"), first.Named("YEAR")).Resolve());
            if (input.renownTier > 0) lines.Add(("LW_End_Known_" + input.renownTier).Translate(input.colony.Named("COLONY")).Resolve());
            int secondHome = -1;
            for (int i = 0; i < input.homes.Count && i < MaxHomes; i++)
            {
                if (i > 0) secondHome = lines.Count;
                lines.Add(Home(input.homes[i]));
            }
            if (input.captive is { } held) lines.Add("LW_End_Captive".Translate(held.Name.Named("NAME"), held.Town.Named("TOWN")).Resolve());
            if (input.settled is { } stayed)
                lines.Add("LW_End_Settled".Translate(stayed.Name.Named("NAME"), stayed.Town.Named("TOWN"), stayed.People.Named("PEOPLE")).Resolve());
            if (input.friends > 0) lines.Add(CountLabel.Of("LW_End_Friends", input.friends));
            if (input.towns.Count > 0) lines.Add(Towns(input.towns));
            if (input.ruins > 0) lines.Add(CountLabel.Of("LW_End_Ruins", input.ruins));
            if (input.feud != null) lines.Add("LW_End_Feud".Translate(input.feud.Named("PEOPLE")).Resolve());
            if (input.warA != null && input.warB != null) lines.Add("LW_End_War".Translate(input.warA.Named("A"), input.warB.Named("B")).Resolve());
            if (during.Count + before.Count > 0) lines.Add("LW_End_Fell".Translate(during.Count.Named("DURING"), before.Count.Named("BEFORE")).Resolve());

            if (lines.Count < 2) return new List<string>();
            if (lines.Count >= MaxLines) lines.RemoveAt(secondHome); // everything at once is one line too many, and the last line needs its place
            lines.Add((input.leaves ? "LW_End_GoesOn" : "LW_End_Stays").Translate().Resolve());
            return lines;
        }

        private static string Home(EndPerson p) => p.People != null
            ? "LW_End_HomeStands".Translate(p.Name.Named("NAME"), p.Town.Named("TOWN"), p.People.Named("PEOPLE")).Resolve()
            : "LW_End_HomeRuin".Translate(p.Name.Named("NAME"), p.Town.Named("TOWN"), p.RuinYear.Named("YEAR")).Resolve();

        private static string Towns(List<string> towns)
        {
            int rest = towns.Count - MaxTowns;
            return rest <= 0 ? "LW_End_Towns".Translate(towns.ToCommaList(useAnd: true).Named("TOWNS")).Resolve()
                : "LW_End_TownsMore".Translate(towns.GetRange(0, MaxTowns).ToCommaList().Named("TOWNS"), rest.Named("REST")).Resolve();
        }

        /// <summary>The game's text with the lines under it; unchanged when there are none.</summary>
        internal static string Append(string victoryText, List<string> lines) => lines.Count == 0 ? victoryText
            : (victoryText ?? "").TrimEnd() + "\n\n" + "LW_End_Heading".Translate().Resolve() + "\n\n" + string.Join("\n", lines) + "\n";

        /// <summary>The year a town of this name fell into ruin, no earlier than <paramref name="since"/>; null when nothing tells of it.</summary>
        internal static int? RuinYear(IReadOnlyList<LegendRecord> records, string town, int since)
        {
            if (town.NullOrEmpty()) return null;
            LegendRecord last = null;
            foreach (LegendRecord r in records)
            {
                if (r.kind != LegendKind.Ruin || r.place != town || r.year < since) continue;
                if (r.tile < 0 || r.tile >= Find.WorldGrid.TilesCount || last != null && last.tile != r.tile) return null;
                if (last == null || r.year > last.year) last = r;
            }
            if (last == null || Find.WorldObjects.AnySettlementAt(new PlanetTile(last.tile))) return null;
            return last.year;
        }

        /// <summary>The ship and the Archonexus take the colony away; after the void and the mechhive it lives on. Their songs tell them apart.
        /// Whoever is not aboard the ship lives on as well.</summary>
        internal static bool Leaves(SongDef song) => song != null && (song == SongDefOf.ArchonexusVictorySong
            || song == SongDefOf.EndCreditsSong && GameVictoryUtility.PawnsLeftBehind().NullOrEmpty());

        internal static EndInput Gather(LivingWorldComponent comp)
        {
            int ticks = Find.TickManager.TicksGame;
            long start = (long)SimClock.TicksAbs - ticks;
            var input = new EndInput
            {
                colony = Faction.OfPlayer.Name,
                stood = ticks.ToStringTicksToPeriod(allowSeconds: false, canUseDecimals: false),
                startYear = GenDate.Year(start, 0f),
                startDay = GenDate.DayOfYear(start, 0f),
                renownTier = Legends.Tier(Legends.Renown(comp)),
            };
            var seen = new HashSet<int>();
            foreach (PawnRoot r in comp.roots)
            {
                if (input.homes.Count >= MaxHomes) break;
                if (r.pawn is not { Dead: false, IsSlave: false } p || p.Faction != Faction.OfPlayer || !seen.Add(r.settlementId)) continue;
                if (LivingWorldComponent.WorldObjectById(r.settlementId) is Settlement { Spawned: true, Faction: { } owner } town)
                    input.homes.Add(new EndPerson(p.LabelShort, town.Label, owner.Name));
                else if (RuinYear(comp.legends, r.settlementName, input.startYear) is int year)
                    input.homes.Add(new EndPerson(p.LabelShort, r.settlementName, null, year));
            }

            foreach ((TakenRecord r, Settlement town) in Taken.Held())
            {
                input.captive = new EndPerson(r.pawn.LabelShort, town.Label, null);
                break;
            }

            Figure avenger = null;
            foreach (Figure f in comp.figures)
            {
                if (input.settled == null && f is { role: FigureRole.FormerColonist, Alive: true } && Commissions.IssuerTown(f.homeId, comp.FactionById(f.factionId)) is { } home
                    && f.pawn.Faction == home.Faction) input.settled = new EndPerson(f.pawn.LabelShort, home.Label, home.Faction.Name);
                if (f.friends.Count > 0 && f.status != FigureStatus.Joined) input.friends++;
                if (f.FeudOpen && f.Alive && FactionNews.IsLive(comp, comp.FactionById(f.factionId)) && (avenger == null || f.swornTick < avenger.swornTick)) avenger = f;
            }
            input.feud = comp.FactionById(avenger?.factionId ?? -1)?.Name;

            foreach (TributaryRecord t in comp.tributaries)
                if (t.state == TributaryState.Held) input.towns.Add(LivingWorldComponent.WorldObjectById(t.settlementId)?.Label ?? t.townName ?? "?");

            // Player deeds survive pruning. A later fall may survive only in the current ruin's legend.
            var razed = new Dictionary<PlanetTile, int>();
            foreach (ChronicleEntry e in comp.chronicle.entries)
            {
                if (!e.tile.Valid) continue;
                if (e.defName == "LW_PlayerDestroyedSettlement") razed[e.tile] = e.factionB;
                else if (e.defName is "LW_SettlementRazed" or "LW_TownSilent" or "LW_RuinResettled" or "LW_SettlementFounded")
                    razed.Remove(e.tile);
            }
            foreach (var (tile, victim) in razed)
            {
                if (Find.WorldObjects.AnySettlementAt(tile) || Find.WorldObjects.DestroyedSettlementAt(tile) is not { } ruin
                    || ruin.Faction?.loadID != victim) continue;
                var record = RuinExpeditions.FindRecord(comp, ruin.ID);
                var legend = RuinExpeditions.FindLegend(comp, ruin, record?.legendId ?? -1);
                if (legend == null || !legend.Silent && legend.factionB == Faction.OfPlayer.loadID) input.ruins++;
            }

            War oldest = null;
            foreach (War w in comp.wars)
                if (w.Active && FactionNews.IsLive(comp, comp.FactionById(w.factionA)) && FactionNews.IsLive(comp, comp.FactionById(w.factionB))
                    && (oldest == null || w.startTicks < oldest.startTicks)) oldest = w;
            if (oldest != null) (input.warA, input.warB) = (comp.FactionById(oldest.factionA).Name, comp.FactionById(oldest.factionB).Name);
            return input;
        }

        internal static string Under(string victoryText, SongDef song)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || comp.world != Find.World || comp.preparedForRemoval || LivingWorldMod.PreparingForRemoval) return victoryText;
            EndInput input = Gather(comp);
            input.leaves = Leaves(song);
            return Append(victoryText, Lines(comp.legends, input));
        }
    }

    /// <summary>Every ending of the game passes its text through this one method.</summary>
    [HarmonyPatch(typeof(GameVictoryUtility), nameof(GameVictoryUtility.ShowCredits))]
    public static class Patch_GameVictoryUtility_ShowCredits
    {
        public static void Prefix(ref string victoryText, SongDef endCreditsSong)
        {
            try { victoryText = EndCredits.Under(victoryText, endCreditsSong); }
            catch (Exception e) { LWLog.ErrorOnce("lines under the credits: " + e, 0x4c570f11); }
        }
    }
}
