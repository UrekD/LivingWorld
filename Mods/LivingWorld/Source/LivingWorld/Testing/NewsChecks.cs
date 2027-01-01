using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "news": isolated cases for relevance, follow, retention, the Region page and the save round-trip, each restoring the
    /// chronicle, follow list, letters and archive; the razing case runs last.</summary>
    public static partial class NewsChecks
    {
        private const string Tag = "[LivingWorld:test] news: ";
        private const string Mark = "NEWSTEST";
        /// <summary>Cases that run in a full plan: 23 hourly, 1 before the save, 3 after the reload, 4 at the end.</summary>
        private const int Expected = 32;
        /// <summary>A vanished town key for the isolated Region page case.</summary>
        private const int GhostTownId = 2000000011;
        private const string GhostLabel = Mark + " vanished town";

        private static readonly List<string> problems = new List<string>();
        private static int cases, serial;
        private static bool ran;
        private static List<Settlement> towns;
        private static PlanetTile home;
        // A faction followed across the save, whose quota ran out just before it.
        private static int followedFactionId = -1;
        private static string fixturePawnId;
        private static List<(FollowKind kind, int id, string label)> savedKeys;
        private static int savedDay = -1, savedLettersToday, savedScanned;

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static ChronicleLog Chronicle => Comp.chronicle;
        private static LivingWorldTuningDef T => Tuning.T;
        private static string DigestLabel => "LW_DigestLabel".Translate().Resolve();

        public static void Register()
        {
            if (AutoTest.Plan != "news") return;
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            AutoTest.Hourly.Add(Hourly);
            // Inserted first: WorldChecks takes its round-trip snapshot in its own BeforeSave hook.
            AutoTest.BeforeSave.Insert(0, BeforeSave);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.AfterReload.Add(() => Run("caravan return", CaravanReturn));
            AutoTest.AfterReload.Add(() => Run("12 landing anniversary", Anniversary));
            AutoTest.Checks.Add(Final);
        }

        private static void Expect(bool ok, string what)
        {
            if (!ok) problems.Add("news: " + what);
        }

        /// <summary>A case, alone: everything it changes is put back and the restore is checked.</summary>
        private static void Isolated(string name, Action body)
        {
            LivingWorldComponent comp = Comp;
            ChronicleLog log = comp.chronicle;
            ChronicleLog.State saved = log.Snapshot();
            string fingerprint = Fingerprint(log);
            var followed = new List<FollowKey>(comp.followed);
            int minor = T.maxMinorEntries, major = T.maxMajorEntries, protectDays = T.newsProtectDays, rows = T.regionMaxRows;
            towns.RemoveAll(s => s.Destroyed); // a case before this one may have razed one
            LetterPolicy policy = LivingWorldMod.Stored.letterPolicy;
            Action restoreDeliveries = PreserveDeliveries(name);
            comp.followed.Clear();
            Follows.Revision++;
            Run(name, body, () =>
            {
                T.maxMinorEntries = minor;
                T.maxMajorEntries = major;
                T.newsProtectDays = protectDays;
                T.regionMaxRows = rows;
                LivingWorldMod.Stored.letterPolicy = policy;
                comp.followed.Clear();
                comp.followed.AddRange(followed);
                Follows.Revision++;
                restoreDeliveries();
                log.Restore(saved);
                Expect(Fingerprint(log) == fingerprint && log.entries.SequenceEqual(saved.entries), $"{name}: the chronicle was not put back (before {fingerprint}, after {Fingerprint(log)})");
            });
        }

        private static Action PreserveDeliveries(string name)
        {
            LetterStack stack = Find.LetterStack;
            var letters = new HashSet<Letter>(stack.LettersListForReading);
            Archive archive = Find.Archive;
            List<IArchivable> list = archive.ArchivablesListForReading;
            var archived = new List<IArchivable>(list);
            var pinned = new HashSet<IArchivable>(archived.Where(archive.IsPinned));
            return () =>
            {
                foreach (Letter letter in stack.LettersListForReading.Where(l => !letters.Contains(l)).ToList()) stack.RemoveLetter(letter);
                var archivedSet = new HashSet<IArchivable>(archived);
                foreach (IArchivable entry in list.Where(a => !archivedSet.Contains(a)).ToList()) archive.Remove(entry);
                // A received letter can evict an older archive entry too.
                if (!list.SequenceEqual(archived))
                {
                    list.Clear();
                    list.AddRange(archived);
                }
                foreach (IArchivable entry in archived)
                {
                    if (pinned.Contains(entry) && !archive.IsPinned(entry)) archive.Pin(entry);
                    else if (!pinned.Contains(entry) && archive.IsPinned(entry)) archive.Unpin(entry);
                }
                Expect(stack.LettersListForReading.Count == letters.Count && stack.LettersListForReading.All(letters.Contains),
                    $"{name}: the letter stack was not put back");
                Expect(list.SequenceEqual(archived) && archived.All(a => archive.IsPinned(a) == pinned.Contains(a)),
                    $"{name}: the archive was not put back");
            };
        }

        /// <summary>Cheap picture of a log: counts, ends, queues and follow fields, so a failed <see cref="ChronicleLog.Restore"/> shows
        /// in it.</summary>
        private static string Fingerprint(ChronicleLog log) =>
            $"{log.Count}:{(log.Count > 0 ? log.entries[0].id : -1)}:{(log.Count > 0 ? log.entries[log.Count - 1].id : -1)}:{log.MinorCount}:{log.MajorCount}:[{string.Join(",", log.PendingDigest)}]:[{string.Join(",", log.FollowCandidates)}]:{log.followScannedId}:{log.followDay}:{log.followLettersToday}:{log.minorRetryAbove}:{log.majorRetryAbove}";

        private static void Run(string name, Action body, Action finish = null)
        {
            int before = problems.Count;
            cases++;
            try
            {
                body();
            }
            catch (Exception e)
            {
                problems.Add($"news {name}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                finish?.Invoke();
            }
            Log.Message($"{Tag}case {name}: {(problems.Count == before ? "PASS" : "FAIL")}");
        }

        /// <summary>A real entry recorded the way the systems do, with a text that names the test.</summary>
        private static ChronicleEntry Rec(ChronicleEventDef def, string text, Faction a = null, Settlement town = null, PlanetTile? tile = null, bool silent = false, bool player = false) =>
            Chronicle.Record(def, $"{Mark} {text} [{++serial}]", a, null, town, tile, involvesPlayer: player, silent: silent);

        private static void ResetQuota()
        {
            Chronicle.followDay = GenDate.DaysPassed;
            Chronicle.followLettersToday = 0;
        }

        private static void WithQuotaFixture(Action<ChronicleLog> check)
        {
            LivingWorldComponent comp = Comp;
            ChronicleLog live = comp.chronicle;
            var log = new ChronicleLog
            {
                followScannedId = live.followScannedId,
                followDay = live.followDay,
                followLettersToday = live.followLettersToday,
            };
            int nextId = comp.IdHighWater;
            Action restore = PreserveDeliveries("quota");
            comp.chronicle = log;
            try { check(log); }
            finally
            {
                comp.chronicle = live;
                try { restore(); }
                finally { AccessTools.Field(typeof(LivingWorldComponent), "nextId").SetValue(comp, nextId); }
            }
        }

        private static List<Letter> LettersAbout(ChronicleEntry e, bool digest) =>
            Find.LetterStack.LettersListForReading.Where(l => l is ChoiceLetter c && c.Text.Resolve().Contains(e.text) && (l.Label.Resolve() == DigestLabel) == digest).ToList();

        private static string TextOf(Letter l) => l is ChoiceLetter c ? c.Text.Resolve() : "";

        /// <summary>The digest letter the last forced digest sent (null: none).</summary>
        private static Letter Digest() => Find.LetterStack.LettersListForReading.LastOrDefault(l => l.Label.Resolve() == DigestLabel);

        /// <summary>A figure that holds every entry the log has now as a deed: the prune keeps them all, so a case can look at its own
        /// entries alone.</summary>
        private static Figure ProtectEverything(ChronicleLog log)
        {
            var fake = new Figure { id = -777001, name = Mark };
            fake.deeds.AddRange(log.entries.Select(e => e.id));
            Comp.figures.Add(fake);
            return fake;
        }

        private static Faction FarFaction() => towns[towns.Count - 1].Faction;

        private static void Hourly()
        {
            LivingWorldComponent comp = Comp;
            if (ran || comp == null || !comp.historyDone) return;
            ran = true;
            comp.RebuildIndexes(seedMissing: true);
            Map map = Neighbourhood.Home;
            if (map == null)
            {
                problems.Add("news: no colony on the surface (no case ran)");
                return;
            }
            home = map.Tile;
            towns = comp.activeSettlements.Select(c => c.Settlement)
                .Where(s => s.Faction != null && !s.Faction.IsPlayer && s.Tile.Layer == home.Layer && s.Spawned)
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(home, s.Tile)).ToList();
            if (towns.Count < 6 || towns.Select(s => s.Faction).Distinct().Count() < 3)
            {
                problems.Add($"news: the world has {towns.Count} towns of {towns.Select(s => s.Faction).Distinct().Count()} factions, too few to run the cases");
                return;
            }
            Isolated("1 digest relevance", DigestRelevance);
            Isolated("1b cause first", CauseFirst);
            Isolated("2 touch", Touch);
            Isolated("3 no home", NoHome);
            Isolated("3b proximity", Proximity);
            Isolated("4a follow letter", FollowLetter);
            Isolated("4c unfollow", Unfollow);
            Isolated("4d follow a figure", FollowFigure);
            Isolated("4e letter policies", Policies);
            Isolated("4f follow silent news", FollowSilent);
            Isolated("4g digest, nothing followed", DigestUnfollowed);
            Isolated("6 follow cap", FollowCap);
            Isolated("7 renown count", RenownCount);
            Isolated("7 source without a town", SourceWithoutTown);
            Isolated("7a minor retention", MinorRetention);
            Isolated("7b major retention", MajorRetention);
            Isolated("7c in flight", InFlight);
            Isolated("7c young", Young);
            Isolated("7d protected sources", ProtectedSources);
            Isolated("8 region page", RegionPage);
            Isolated("8c world state", WorldState);
            Isolated("8d home town", HomeTown);
            Isolated("8b repel group days", RepelGroupDays);
            Isolated("11 retained site events", RetainedSiteEvents);
        }

        /// <summary>The repulse group key is the calendar date the row shows: quadrum, day of year and year at the entry's
        /// longitude, from the same GenDate calls DateFullStringAt renders.</summary>
        private static void RepelGroupDays()
        {
            Faction f = towns[0].Faction;
            PlanetTile surface = towns[0].Tile;
            ChronicleEntry Repel(int ticks, PlanetTile tile) => new ChronicleEntry
            {
                id = 1,
                defName = "LW_AttackRepelled",
                factionB = f.loadID,
                ticksAbs = ticks,
                tile = tile,
            };
            static bool Keyed(ChronicleEntry e, out (int faction, Quadrum quadrum, int dayOfYear, int year) key) =>
                Page_News.RepelGroupKey(e, out key);
            // History can hold negative ticks: -1 and 0 render different calendar days, so they must not share a key.
            ChronicleEntry eve = Repel(-1, PlanetTile.Invalid), dawn = Repel(0, PlanetTile.Invalid);
            bool okEve = Keyed(eve, out var keyEve), okDawn = Keyed(dawn, out var keyDawn);
            Expect(okEve && okDawn && keyEve != keyDawn && eve.DateStringAt(eve.ticksAbs) != dawn.DateStringAt(dawn.ticksAbs),
                $"repel days: ticks -1 and 0 render different days but keyed {keyEve} and {keyDawn}");
            // The same rendered day across the boundary: -60000 and -1 are the last local day before day 0.
            ChronicleEntry early = Repel(-60000, PlanetTile.Invalid);
            bool okEarly = Keyed(early, out var keyEarly);
            Expect(okEarly && keyEarly == keyEve && early.DateStringAt(early.ticksAbs) == eve.DateStringAt(eve.ticksAbs),
                $"repel days: ticks -60000 and -1 render the same day but keyed {keyEarly} and {keyEve}");
            // The tile's longitude shifts the day the way DateStringAt renders it: local midnight and the tick before it.
            float lon = Find.WorldGrid.LongLatOf(surface).x;
            long off = GenDate.LocalTicksOffsetFromLongitude(lon);
            ChronicleEntry midnight = Repel(unchecked((int)(-off)), surface), lastTick = Repel(unchecked((int)(-off + GenDate.TicksPerDay - 1)), surface);
            bool okMid = Keyed(midnight, out var keyMid), okLast = Keyed(lastTick, out var keyLast);
            Expect(okMid && okLast && keyMid == keyLast && midnight.DateStringAt(midnight.ticksAbs) == lastTick.DateStringAt(lastTick.ticksAbs),
                $"repel days: at longitude {lon}, local midnight and its last tick of the day keyed {keyMid} and {keyLast}");
            ChronicleEntry before = Repel(unchecked((int)(-off - 1)), surface);
            bool okBefore = Keyed(before, out var keyBefore);
            Expect(okBefore && keyBefore != keyMid && before.DateStringAt(before.ticksAbs) != midnight.DateStringAt(midnight.ticksAbs),
                $"repel days: at longitude {lon}, the tick before local midnight keyed {keyBefore}, the same as midnight {keyMid}");
            // GenDate.Year casts the shifted tick to float: deep history can render one floored day under two years, and one
            // rendered year across days a year apart; the key must follow the rendered date, not the tick floor.
            ChronicleEntry deep = Repel(-1980001000, PlanetTile.Invalid), deepNext = Repel(-1980000064, PlanetTile.Invalid);
            bool okDeep = Keyed(deep, out var keyDeep), okDeepNext = Keyed(deepNext, out var keyDeepNext);
            Expect(okDeep && okDeepNext && keyDeep != keyDeepNext && deep.DateStringAt(deep.ticksAbs) != deepNext.DateStringAt(deepNext.ticksAbs),
                $"repel days: ticks -1980001000 and -1980000064 render different years but keyed {keyDeep} and {keyDeepNext}");
            ChronicleEntry yearApart = Repel(-1976400192, PlanetTile.Invalid);
            bool okYearApart = Keyed(yearApart, out var keyYearApart);
            Expect(okYearApart && keyYearApart == keyDeepNext && yearApart.DateStringAt(yearApart.ticksAbs) == deepNext.DateStringAt(deepNext.ticksAbs),
                $"repel days: ticks -1980000064 and -1976400192 render one date but keyed {keyDeepNext} and {keyYearApart}");
            // Only a repulse of a known faction groups at all.
            ChronicleEntry stranger = Repel(0, PlanetTile.Invalid);
            stranger.factionB = 987654321;
            Expect(!Page_News.RepelGroupKey(stranger, out _), "repel days: a repulse of an unknown faction was keyed");
            stranger.factionB = -1;
            Expect(!Page_News.RepelGroupKey(stranger, out _), "repel days: a repulse with no faction was keyed");
        }

        /// <summary>20 Major entries far away (or placeless) and one Notable on the nearest town: the digest holds only the near one, in
        /// a stable order.</summary>
        private static void DigestRelevance()
        {
            ChronicleLog log = Chronicle;
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            log.PendingDigest.Clear();
            NewsRelevance.Context c = NewsRelevance.Build();
            Settlement far = null;
            for (int i = towns.Count - 1; i >= 0 && far == null; i--)
            {
                Settlement s = towns[i];
                if (Find.WorldGrid.ApproxDistanceInTiles(home, s.Tile) <= c.radius * 3f) break; // sorted: the rest are nearer
                if (!c.touchTowns.Contains(s.ID) && !c.touchFactions.Contains(s.Faction.loadID)) far = s;
            }
            // Without a far untouched town, placeless entries (relevance 0.4) stand in for the Majors.
            Log.Message(Tag + (far != null ? $"case 1: the Majors are on {far.Label}, {Find.WorldGrid.ApproxDistanceInTiles(home, far.Tile):F0} tiles out (near range {c.radius:F0})" : "case 1: no far untouched town: the Majors are placeless"));
            var majors = new List<ChronicleEntry>();
            for (int i = 0; i < 20; i++)
                majors.Add(far != null ? Rec(LWChronicleDefOf.LW_WarDeclared, $"far war {i}", far.Faction, far) : Rec(LWChronicleDefOf.LW_WarDeclared, $"nowhere war {i}"));
            Settlement near = towns[0];
            ChronicleEntry notable = Rec(LWChronicleDefOf.LW_LeaderChanged, "near ruler", near.Faction, near);
            Expect(log.PendingDigest.Count == 21, $"the digest queue holds {log.PendingDigest.Count} entries, expected 21");
            log.ForceDigest();
            Letter letter = Digest();
            string text = TextOf(letter);
            Expect(letter != null, "no digest was sent");
            Expect(text.Contains(notable.text), "the Notable entry on the nearest town was cut from the digest by 20 far Major ones");
            Expect(text.Split('•').Length - 1 == T.digestMaxLines, $"the digest has {text.Split('•').Length - 1} lines, expected {T.digestMaxLines}");
            Expect(text.Contains("LW_DigestMore".Translate(21 - T.digestMaxLines).Resolve()), "the digest does not say how many more events there are");
            Expect(letter != null && letter.lookTargets != null && letter.lookTargets.PrimaryTarget == notable.Target, "the digest letter does not point at its top entry");
            var all = log.entries.Where(e => e.text.StartsWith(Mark)).ToList();
            var forward = new List<ChronicleEntry>(all);
            var backward = new List<ChronicleEntry>(all);
            backward.Reverse();
            NewsRelevance.Sort(forward, NewsRelevance.Build());
            NewsRelevance.Sort(backward, NewsRelevance.Build());
            Expect(forward.SequenceEqual(backward), "sorting twice gave two orders");
            Expect(forward.Count > 0 && forward[0] == notable, "the near Notable entry is not the most relevant of the 21");
        }

        /// <summary>What caused a thing is told directly before it, though it weighs less; the rest keeps its order, and a ring of causes ends.</summary>
        private static void CauseFirst()
        {
            Settlement near = towns[0], far = towns[towns.Count - 1];
            ChronicleEntry cause = Rec(LWChronicleDefOf.LW_LeaderChanged, "cause", far.Faction, far);
            ChronicleEntry other = Rec(LWChronicleDefOf.LW_LeaderChanged, "other", near.Faction, near);
            ChronicleEntry effect = Rec(LWChronicleDefOf.LW_WarDeclared, "effect", near.Faction, near);
            NewsRelevance.Context c = NewsRelevance.Build();
            List<ChronicleEntry> Sorted()
            {
                var list = new List<ChronicleEntry> { effect, other, cause };
                NewsRelevance.Sort(list, c);
                return list;
            }
            List<ChronicleEntry> plain = Sorted();
            Expect(plain[0] == effect && plain[2] == cause, "the fixture's effect is not the first and its cause not the last without a link");
            effect.causeId = cause.id;
            List<ChronicleEntry> told = Sorted();
            Expect(told.Count == 3 && told[0] == cause && told[1] == effect && told[2] == other, $"told in the order {string.Join(", ", told.Select(e => e.text))}, expected the cause, its effect and the other");
            cause.causeId = effect.id;
            Expect(Sorted().Distinct().Count() == 3, "two entries that cause each other are lost or doubled");
        }

        /// <summary>The same entry on the same far tile: the one on a colonist's home town outranks the untouched one even recorded
        /// later, so the id does not decide.</summary>
        private static void Touch()
        {
            LivingWorldComponent comp = Comp;
            Pawn colonist = Neighbourhood.Home.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            Expect(colonist != null, "no colonist to come from a town");
            if (colonist == null) return;
            NewsRelevance.Context before = NewsRelevance.Build();
            Settlement untouched = towns.Last(s => !before.touchTowns.Contains(s.ID)); // the entries name no faction: only the town can
            // touch
            Settlement rooted = towns.Last(s => s != untouched && !before.touchTowns.Contains(s.ID));
            PlanetTile far = towns[towns.Count - 1].Tile;
            ChronicleEntry first = Rec(LWChronicleDefOf.LW_LeaderChanged, "untouched town", town: untouched, tile: far, silent: true);
            var root = new PawnRoot { pawn = colonist, settlementId = rooted.ID, settlementName = rooted.Label, factionId = rooted.Faction.loadID };
            comp.roots.Add(root);
            try
            {
                ChronicleEntry second = Rec(LWChronicleDefOf.LW_LeaderChanged, "colonist's home town", town: rooted, tile: far, silent: true);
                NewsRelevance.Context c = NewsRelevance.Build();
                Expect(NewsRelevance.Touches(second, c) && !NewsRelevance.Touches(first, c), "touch: the home town of a colonist is not told from an untouched one");
                Expect(NewsRelevance.Score(second, c) > NewsRelevance.Score(first, c), $"touch: scores {NewsRelevance.Score(second, c):F2} (home town) and {NewsRelevance.Score(first, c):F2} (untouched)");
                var list = new List<ChronicleEntry> { first, second };
                NewsRelevance.Sort(list, c);
                Expect(list[0] == second, "touch: the entry on the colonist's home town does not come first");
            }
            finally
            {
                comp.roots.Remove(root);
            }
        }

        /// <summary>No colony on the surface: distance counts for nothing, touching still does.</summary>
        private static void NoHome()
        {
            NewsRelevance.Context c = NewsRelevance.Build(PlanetTile.Invalid);
            ChronicleEntry Make(ChronicleEventDef def, bool player, PlanetTile tile) => new ChronicleEntry { id = 1, def = def, involvesPlayer = player, tile = tile };
            PlanetTile far = towns[towns.Count - 1].Tile;
            float touch = T.newsTouchFactor;
            (string what, ChronicleEntry e, float want)[] rows =
            {
                ("a minor entry", Make(LWChronicleDefOf.LW_SettlementGrew, false, far), 0.5f),
                ("a notable entry", Make(LWChronicleDefOf.LW_LeaderChanged, false, far), 1f),
                ("a major entry", Make(LWChronicleDefOf.LW_WarDeclared, false, far), T.newsMajorWeight),
                ("a major entry with no place", Make(LWChronicleDefOf.LW_WarDeclared, false, PlanetTile.Invalid), T.newsMajorWeight),
                ("a notable entry of the colony", Make(LWChronicleDefOf.LW_LeaderChanged, true, far), touch),
            };
            foreach ((string what, ChronicleEntry e, float want) in rows)
                Expect(Math.Abs(NewsRelevance.Score(e, c) - want) < 0.0001f, $"no home: {what} scores {NewsRelevance.Score(e, c):F3}, expected {want:F3}");
        }

        /// <summary>1 within the near range, a line to the far floor at three times it, the floor beyond; the unknown share for an entry
        /// with no place; the range is the neighbourhood's.</summary>
        private static void Proximity()
        {
            NewsRelevance.Context c = NewsRelevance.Build(home);
            float r = c.radius;
            Expect(Math.Abs(r - Neighbourhood.Radius(home, T.newsNearRange)) < 0.0001f, $"proximity: the near range is {r:F2}, the neighbourhood's is {Neighbourhood.Radius(home, T.newsNearRange):F2}");
            Expect(r >= T.newsNearRange && r <= Neighbourhood.MaxRadius, $"proximity: the near range {r:F2} is outside its bounds");
            float Want(float d) => d <= r ? 1f : d >= 3f * r ? T.newsFarFloor : 1f + (T.newsFarFloor - 1f) * (d - r) / (2f * r);
            var picked = new List<Settlement> { towns[0], towns[towns.Count - 1] };
            foreach (float k in new[] { 0.5f, 1.5f, 2f, 3f })
                picked.Add(towns.OrderBy(s => Math.Abs(Find.WorldGrid.ApproxDistanceInTiles(home, s.Tile) - k * r)).First());
            var scored = new List<(float d, float score)>();
            foreach (Settlement s in picked.Distinct())
            {
                float d = Find.WorldGrid.ApproxDistanceInTiles(home, s.Tile);
                var e = new ChronicleEntry { id = 1, def = LWChronicleDefOf.LW_LeaderChanged, tile = s.Tile };
                float score = NewsRelevance.Score(e, c);
                scored.Add((d, score));
                Expect(Math.Abs(score - Want(d)) < 0.0001f, $"proximity: an entry {d:F1} tiles out (range {r:F1}) scores {score:F3}, expected {Want(d):F3}");
            }
            scored.Sort((x, y) => x.d.CompareTo(y.d));
            for (int i = 1; i < scored.Count; i++) Expect(scored[i].score <= scored[i - 1].score + 0.0001f, "proximity: a farther entry scores higher than a nearer one");
            var placeless = new ChronicleEntry { id = 1, def = LWChronicleDefOf.LW_LeaderChanged };
            Expect(Math.Abs(NewsRelevance.Score(placeless, c) - T.newsUnknownProximity) < 0.0001f, "proximity: an entry with no place and no faction does not score the unknown share");
            // No tile: the faction's nearest town decides the distance.
            Faction f = towns[towns.Count - 1].Faction;
            var byFaction = new ChronicleEntry { id = 1, def = LWChronicleDefOf.LW_LeaderChanged, factionA = f.loadID };
            Expect(c.factionDistance.TryGetValue(f.loadID, out float fd) && Math.Abs(NewsRelevance.Score(byFaction, c) - Want(fd) * (c.touchFactions.Contains(f.loadID) ? T.newsTouchFactor : 1f)) < 0.0001f,
                "proximity: an entry with only a faction is not placed at the faction's nearest town");
            // The invariant that keeps a far Major below a near Notable.
            Expect(T.newsMajorWeight * T.newsFarFloor * T.newsTouchFactor < 1f, "proximity: newsMajorWeight × newsFarFloor × newsTouchFactor is not below 1");
        }

        /// <summary>A followed far faction's Notable entry: a letter of its own and no line in the next digest.</summary>
        private static void FollowLetter()
        {
            ChronicleLog log = Chronicle;
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            log.PendingDigest.Clear();
            ResetQuota();
            Faction f = FarFaction(), other = towns.First(s => s.Faction != f).Faction;
            Expect(Follows.Toggle(FollowKind.Faction, f.loadID, f.Name) && Follows.Is(FollowKind.Faction, f.loadID), "follow: a faction was not followed");
            ChronicleEntry elsewhere = Rec(LWChronicleDefOf.LW_LeaderChanged, "unfollowed news", other);
            ChronicleEntry followed = Rec(LWChronicleDefOf.LW_LeaderChanged, "followed news", f);
            Expect(log.PendingDigest.Contains(followed.id), "follow: the entry never reached the digest queue (the test is not testing)");
            log.FollowTick();
            List<Letter> own = LettersAbout(followed, digest: false);
            Expect(own.Count == 1 && own[0].Label.Resolve() == "LW_FollowLetterLabel".Translate(f.Name).Resolve(), $"follow: {own.Count} letters for the entry; label '{own.FirstOrDefault()?.Label.Resolve()}'");
            Expect(!log.PendingDigest.Contains(followed.id), "follow: the followed entry stays in the digest queue");
            Expect(log.PendingDigest.Contains(elsewhere.id), "follow: an unfollowed entry left the digest queue");
            log.ForceDigest();
            Expect(LettersAbout(elsewhere, digest: true).Count == 1, "follow: the unfollowed entry is not in the digest");
            Expect(LettersAbout(followed, digest: true).Count == 0, "follow: the followed entry is also in the digest");
            // The most specific key names the letter whatever the follow order: faction first, then its town.
            Settlement town = towns[towns.Count - 1];
            Follows.Toggle(FollowKind.Town, town.ID, town.Label);
            ChronicleEntry both = Rec(LWChronicleDefOf.LW_LeaderChanged, "news of a followed town of a followed faction", f, town);
            log.FollowTick();
            List<Letter> named = LettersAbout(both, digest: false);
            Expect(named.Count == 1 && named[0].Label.Resolve() == "LW_FollowLetterLabel".Translate(town.Label).Resolve(), $"follow: {named.Count} letters for a followed town's entry of a followed faction; label '{named.FirstOrDefault()?.Label.Resolve()}', expected the town's");
        }

        /// <summary>Four followed entries in a day: three letters, the fourth in the digest.</summary>
        private static void FollowQuota(ChronicleLog log, Faction f)
        {
            ResetQuota();
            int quota = T.followLettersPerDay;
            if (quota <= 0)
            {
                Log.Message(Tag + "quota SKIP: follow letters require a positive daily limit");
                Expect(false, "quota SKIP: follow letters require a positive daily limit");
                return;
            }
            var entries = new List<ChronicleEntry>();
            for (int i = 0; i <= quota; i++) entries.Add(Rec(LWChronicleDefOf.LW_LeaderChanged, $"followed news {i}", f));
            log.FollowTick();
            for (int i = 0; i < entries.Count; i++)
            {
                int count = LettersAbout(entries[i], digest: false).Count;
                Expect(count == (i < quota ? 1 : 0), $"quota: entry {i} of {entries.Count} got {count} letters");
                Expect(log.PendingDigest.Contains(entries[i].id) == (i >= quota), $"quota: entry {i} is {(log.PendingDigest.Contains(entries[i].id) ? "" : "not ")}in the digest queue");
            }
            Expect(log.followLettersToday == quota, $"quota: {log.followLettersToday} letters counted for the day");
            log.ForceDigest();
            Expect(LettersAbout(entries[quota], digest: true).Count == 1, "quota: the entry past the quota is not in the digest");
        }

        /// <summary>Following, then not: the entry goes back to the digest.</summary>
        private static void Unfollow()
        {
            ChronicleLog log = Chronicle;
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            log.PendingDigest.Clear();
            ResetQuota();
            Faction f = FarFaction();
            Follows.Toggle(FollowKind.Faction, f.loadID, f.Name);
            Expect(Follows.Toggle(FollowKind.Faction, f.loadID, f.Name) && !Follows.Is(FollowKind.Faction, f.loadID), "unfollow: the second toggle did not unfollow");
            ChronicleEntry e = Rec(LWChronicleDefOf.LW_LeaderChanged, "news of one no longer followed", f);
            log.FollowTick();
            Expect(LettersAbout(e, digest: false).Count == 0 && log.PendingDigest.Contains(e.id), "unfollow: news of an unfollowed faction got a letter or left the digest queue");
        }

        /// <summary>A followed person via the real path: the figure is built as <see cref="Figures.Register"/> does, without its prune
        /// (which would forget real figures at the cap); pawn and renown counter are put back after.</summary>
        private static void FollowFigure()
        {
            LivingWorldComponent comp = Comp;
            ChronicleLog log = Chronicle;
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            log.PendingDigest.Clear();
            ResetQuota();
            Settlement town = towns[towns.Count - 1];
            // forceGenerateNewPawn: the plain overload may reuse a free world pawn, which the cleanup would then discard.
            var request = new PawnGenerationRequest(town.Faction.RandomPawnKind(), town.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false);
            Pawn p = PawnGenerator.GeneratePawn(request);
            fixturePawnId = p.ThingID;
            Log.Message(Tag + $"temporary news pawn ID {fixturePawnId}");
            Find.WorldPawns.PassToWorld(p);
            int renowned = Careers.StatRenowned;
            var fig = new Figure
            {
                id = comp.NextId(),
                pawn = p,
                role = FigureRole.Merchant,
                factionId = town.Faction.loadID,
                homeId = town.ID,
                homeName = town.Label,
                name = p.Name?.ToStringFull ?? p.LabelShort,
                sinceTicks = SimClock.Now,
            };
            comp.figures.Add(fig);
            try
            {
                fig.visits = Careers.PrinceVisits;
                fig.renownTold = false;
                // Faction and home town first, the person last: the person names the letter.
                Follows.Toggle(FollowKind.Faction, town.Faction.loadID, town.Faction.Name);
                Follows.Toggle(FollowKind.Town, town.ID, town.Label);
                Follows.Toggle(FollowKind.Figure, fig.id, fig.name);
                Careers.TellRenown(fig);
                ChronicleEntry e = fig.deeds.Count > 0 ? log.Get(fig.deeds[fig.deeds.Count - 1]) : null;
                Expect(e != null && e.figures != null && e.figures.Contains(fig.id), "figure: the renown entry does not mention the figure");
                if (e == null) return;
                Expect(e.factionA == town.Faction.loadID && e.worldObjectId == town.ID, "figure: the renown entry does not carry the faction and the town (the label case is not testing)");
                Expect(log.PendingDigest.Contains(e.id), "figure: the renown entry never reached the digest queue (the test is not testing)");
                log.FollowTick();
                List<Letter> own = LettersAbout(e, digest: false);
                Expect(own.Count == 1 && own[0].Label.Resolve() == "LW_FollowLetterLabel".Translate(fig.name).Resolve(), $"figure: {own.Count} letters for the followed figure's entry (the faction and the town are followed too: the person names it); label '{own.FirstOrDefault()?.Label.Resolve()}'");
                Expect(!log.PendingDigest.Contains(e.id), "figure: the entry stays in the digest queue");
            }
            finally
            {
                comp.figures.Remove(fig);
                Careers.StatRenowned = renowned;
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
            }
        }

        /// <summary>Silent entries of a followed faction still get a follow letter; the colony's own, a minor one and another faction's
        /// get none; policy Off sends nothing.</summary>
        private static void FollowSilent()
        {
            ChronicleLog log = Chronicle;
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            log.PendingDigest.Clear();
            log.FollowTick(); // drains the candidates left by earlier cases
            ResetQuota();
            Faction f = FarFaction(), other = towns.First(s => s.Faction != f).Faction;
            Follows.Toggle(FollowKind.Faction, f.loadID, f.Name);
            ChronicleEntry silent = Rec(LWChronicleDefOf.LW_LeaderChanged, "silent succession of a followed faction", f, silent: true);
            ChronicleEntry elsewhere = Rec(LWChronicleDefOf.LW_LeaderChanged, "silent news of another faction", other, silent: true);
            ChronicleEntry own = Rec(LWChronicleDefOf.LW_LeaderChanged, "silent news of the colony and a followed faction", f, silent: true, player: true);
            ChronicleEntry minor = Rec(LWChronicleDefOf.LW_SettlementGrew, "silent minor news of a followed faction", f, silent: true);
            Expect(!log.PendingDigest.Contains(silent.id) && log.FollowCandidates.Contains(silent.id), "silent: a silent Notable entry is in the digest queue or not a follow candidate");
            Expect(!log.FollowCandidates.Contains(own.id) && !log.FollowCandidates.Contains(minor.id), "silent: the colony's own or a minor entry is a follow candidate");
            log.FollowTick();
            List<Letter> letters = LettersAbout(silent, digest: false);
            Expect(letters.Count == 1 && letters[0].Label.Resolve() == "LW_FollowLetterLabel".Translate(f.Name).Resolve(), $"silent: {letters.Count} letters for a silent entry of a followed faction; label '{letters.FirstOrDefault()?.Label.Resolve()}'");
            Expect(LettersAbout(elsewhere, digest: false).Count == 0 && LettersAbout(own, digest: false).Count == 0 && LettersAbout(minor, digest: false).Count == 0, "silent: a letter went out for another faction's, the colony's or a minor entry");
            Expect(log.FollowCandidates.Count == 0, $"silent: {log.FollowCandidates.Count} candidates left after the look");
            Expect(log.followLettersToday == 1, $"silent: {log.followLettersToday} letters counted against the day's quota, expected 1");
            log.ForceDigest();
            Expect(LettersAbout(silent, digest: true).Count == 0, "silent: the silent entry is in the digest");
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Off;
            int count = Find.LetterStack.LettersListForReading.Count;
            ChronicleEntry off = Rec(LWChronicleDefOf.LW_LeaderChanged, "silent news under policy Off", f, silent: true);
            log.FollowTick();
            Expect(Find.LetterStack.LettersListForReading.Count == count && LettersAbout(off, digest: false).Count == 0 && log.FollowCandidates.Count == 0, "silent: policy Off sent a letter or kept candidates");
        }

        /// <summary>Digest → All → Off → Digest — All: a letter for a followed entry that got none of its own, none beyond the own
        /// one; Off: nothing, and the queue is emptied by the daily check.</summary>
        private static void Policies()
        {
            ChronicleLog log = Chronicle;
            log.PendingDigest.Clear();
            ResetQuota();
            Faction f = FarFaction();
            Follows.Toggle(FollowKind.Faction, f.loadID, f.Name);
            string label = "LW_FollowLetterLabel".Translate(f.Name).Resolve();
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            ChronicleEntry d = Rec(LWChronicleDefOf.LW_LeaderChanged, "policy digest", f);
            log.FollowTick();
            Expect(LettersAbout(d, digest: false).Count == 1, "policy Digest: no follow letter");
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.All;
            ChronicleEntry plain = Rec(LWChronicleDefOf.LW_LeaderChanged, "policy all, no letter of its own", f);
            ChronicleEntry own = Rec(LWChronicleDefOf.LW_Famine, "policy all, a letter of its own", f);
            log.FollowTick();
            List<Letter> plainLetters = LettersAbout(plain, digest: false), ownLetters = LettersAbout(own, digest: false);
            Expect(plainLetters.Count == 1 && plainLetters[0].Label.Resolve() == label, $"policy All: {plainLetters.Count} letters for a followed entry with no letter of its own");
            Expect(ownLetters.Count == 1 && ownLetters[0].Label.Resolve() != label, $"policy All: {ownLetters.Count} letters for a followed entry with a letter of its own (it has its own, no follow letter)");
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Off;
            int letters = Find.LetterStack.LettersListForReading.Count;
            ChronicleEntry off = Rec(LWChronicleDefOf.LW_LeaderChanged, "policy off", f);
            log.FollowTick();
            Expect(Find.LetterStack.LettersListForReading.Count == letters && LettersAbout(off, digest: false).Count == 0, "policy Off: a letter was sent");
            log.PendingDigest.Add(off.id);
            log.DigestTick();
            Expect(log.PendingDigest.Count == 0, "policy Off: the digest queue was not emptied by the daily check");
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            ChronicleEntry again = Rec(LWChronicleDefOf.LW_LeaderChanged, "policy digest again", f);
            log.FollowTick();
            Expect(LettersAbout(again, digest: false).Count == 1, "policy Digest again: no follow letter");
        }

        /// <summary>Nothing followed with Notable news waiting: the digest letter still goes out (DigestTick has no followed check);
        /// ForceDigest keeps the case deterministic at any hour.</summary>
        private static void DigestUnfollowed()
        {
            LivingWorldComponent comp = Comp;
            ChronicleLog log = Chronicle;
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            Expect(comp.followed.Count == 0, "unfollowed digest: the case ran with a non-empty follow list");
            log.PendingDigest.Clear();
            ChronicleEntry war = Rec(LWChronicleDefOf.LW_WarDeclared, "unfollowed war", FarFaction());
            ChronicleEntry ruler = Rec(LWChronicleDefOf.LW_LeaderChanged, "unfollowed ruler", towns[0].Faction, towns[0]);
            Expect(log.PendingDigest.Contains(war.id) && log.PendingDigest.Contains(ruler.id),
                $"unfollowed digest: the queue holds [{string.Join(",", log.PendingDigest)}], expected the two new entries");
            int before = DigestLetterCount();
            log.ForceDigest();
            int after = DigestLetterCount();
            Log.Message(Tag + $"case 4g: 'World news' letters {before} -> {after}, nothing followed, digestDays {LivingWorldMod.Stored.digestDays}");
            Expect(after == before + 1, $"unfollowed digest: no digest letter went out ({before} -> {after})");
            Letter letter = Digest();
            string text = TextOf(letter);
            Expect(letter != null && text.Contains(war.text) && text.Contains(ruler.text), "unfollowed digest: the letter is not the digest of the two entries");
            Expect(!log.PendingDigest.Contains(war.id) && !log.PendingDigest.Contains(ruler.id), "unfollowed digest: the entries stayed in the queue");
        }

        /// <summary>The 'World news' letters the player has (unread stack plus archive, each counted once).</summary>
        private static int DigestLetterCount()
        {
            var seen = new HashSet<Letter>();
            int count = 0;
            void Count(IEnumerable<Letter> letters)
            {
                foreach (Letter l in letters)
                    if (seen.Add(l) && l.Label.Resolve() == DigestLabel) count++;
            }
            Count(Find.LetterStack.LettersListForReading);
            if (Find.Archive != null) Count(Find.Archive.ArchivablesListForReading.OfType<Letter>());
            return count;
        }

        /// <summary>A followed town razed through the real path: its entry is delivered and the Region page row dimmed with the label
        /// kept; it runs last, un-isolated, because the raze changes the world for good.</summary>
        private static void FollowRazed()
        {
            LivingWorldComponent comp = Comp;
            ChronicleLog log = Chronicle;
            int errors = AutoTest.ErrorCount;
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            log.PendingDigest.Clear();
            ResetQuota();
            // The world went through a save and reload since the hourly cases: look the towns up again.
            towns = comp.activeSettlements.Select(c => c.Settlement).Where(s => s != null && s.Faction != null && !s.Faction.IsPlayer && s.Spawned && !s.Destroyed).ToList();
            // Not a capital: a later ruler's-end entry on the same town would become the row's newest.
            Settlement victim = towns.LastOrDefault(s => !s.Faction.def.permanentEnemy && SettlementOps.CanFall(s)
                && SettlementOps.CapitalOf(s.Faction) != s && SettlementOps.SettlementCount(s.Faction) >= 3
                && s.GetComponent<CompSettlementLife>()?.Active == true && Tributaries.HeldFor(s) == null
                && !comp.roots.Any(r => r.settlementId == s.ID) && CanRebuildSite(s.Tile, s, s.Faction));
            Faction attacker = victim == null ? null : Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != victim.Faction && !x.IsPlayer && FactionState.IsSimulated(x) && !x.defeated && !Tributaries.IsClient(x));
            if (victim == null || attacker == null)
            {
                PlaceSkip("terminal lifecycle needs an isolated, razable town with a viable founder and attacker");
                return;
            }
            int id = victim.ID;
            string label = victim.Label;
            PlanetTile site = victim.Tile;
            Settlement origin = SettlementOps.CapitalOf(victim.Faction);
            Follows.Toggle(FollowKind.Town, id, label);
            CompSettlementLife life = victim.GetComponent<CompSettlementLife>();
            life.garrison = 0f;
            bool noFall = Battle.TestNoFall;
            int? testFall = Battle.TestFall;
            Battle.TestNoFall = false;
            Battle.TestFall = 1;
            try
            {
                AuditFChecks.HostileBattle(attacker, null, life, 1000000f);
            }
            finally
            {
                Battle.TestFall = testFall;
                Battle.TestNoFall = noFall;
            }
            Expect(victim.Destroyed, "razed: the forced attack did not raze the town");
            ChronicleEntry razed = log.entries.LastOrDefault(e => e.def == LWChronicleDefOf.LW_SettlementRazed && e.worldObjectId == id);
            Expect(razed != null, "razed: no raze entry was recorded");
            if (razed == null) return;
            log.FollowTick();
            List<Letter> own = LettersAbout(razed, digest: false);
            Expect(own.Count == 1 && own[0].Label.Resolve() == "LW_FollowLetterLabel".Translate(label).Resolve(), $"razed: {own.Count} letters for the raze of the followed town; label '{own.FirstOrDefault()?.Label.Resolve()}'");
            Expect(!log.PendingDigest.Contains(razed.id), "razed: the raze stays in the digest queue");
            var page = new Page_Region();
            page.Rebuild(log);
            Page_Region.FollowRow row = page.followRows.FirstOrDefault(r => r.key.kind == FollowKind.Town && r.key.id == id);
            Expect(row != null && !row.exists && row.newest == razed && row.key.label == label, "razed: the Region page's row of the razed town is not dimmed with its label and its raze entry");
            Expect(row != null && Follows.Matches(razed, row.key) && !Follows.Exists(row.key), "razed: matching is not by id alone, or the razed town still exists");
            CheckSiteLifecycle(site, id, origin, razed);
            Expect(AutoTest.ErrorCount == errors, $"razed: {AutoTest.ErrorCount - errors} errors logged by the raze and what follows it");
        }

        /// <summary>followMax things at most.</summary>
        private static void FollowCap()
        {
            LivingWorldComponent comp = Comp;
            int max = T.followMax;
            for (int i = 0; i < max; i++) Expect(Follows.Toggle(FollowKind.Figure, 900000 + i, "cap " + i), $"cap: follow number {i + 1} of {max} was refused");
            Expect(!Follows.Toggle(FollowKind.Faction, 99, "over the cap") && !Follows.Is(FollowKind.Faction, 99), $"cap: follow number {max + 1} was not refused");
            Expect(comp.followed.Count == max, $"cap: {comp.followed.Count} followed, expected {max}");
            Expect(Follows.Toggle(FollowKind.Figure, 900000, "cap 0") && comp.followed.Count == max - 1, "cap: unfollowing at the cap did not make room");
            Expect(Follows.Toggle(FollowKind.Faction, 99, "room again") && comp.followed.Count == max, "cap: following with room again was refused");
        }

        /// <summary>Minor entries over the cap: the deed-referenced one survives, the unprotected old ones are dropped, and a prune left
        /// over the cap by protection does not rerun until the class passes protected plus cap.</summary>
        private static void MinorRetention()
        {
            LivingWorldComponent comp = Comp;
            ChronicleLog log = Chronicle;
            T.newsProtectDays = -1;
            log.FollowTick();
            var existing = log.entries.Select(e => e.id).ToList();
            Figure fake = ProtectEverything(log);
            try
            {
                ChronicleEntry keep = Rec(LWChronicleDefOf.LW_SettlementGrew, "minor with a deed", silent: true);
                fake.deeds.Add(keep.id);
                ChronicleEntry own = Rec(LWChronicleDefOf.LW_SettlementGrew, "minor of the colony", silent: true, player: true); // nobody's
                // deed: only being the colony's keeps it
                int renown = Legends.Renown(comp);
                var lose = new List<ChronicleEntry>();
                for (int i = 0; i < 6; i++) lose.Add(Rec(LWChronicleDefOf.LW_SettlementGrew, $"minor of no one {i}", silent: true));
                log.FollowTick();
                T.maxMinorEntries = 1;
                int runs = log.PruneRuns;
                ChronicleEntry trigger = Rec(LWChronicleDefOf.LW_SettlementGrew, "minor that overflows", silent: true);
                Expect(log.PruneRuns == runs + 1, $"minor: {log.PruneRuns - runs} prunes ran at the overflow, expected 1");
                Expect(log.Get(keep.id) != null, "minor: the minor entry a figure's deeds point at was pruned");
                Expect(lose.All(e => log.Get(e.id) == null), "minor: an old minor entry nobody points at survived the prune");
                Expect(log.Get(trigger.id) != null, "minor: the entry just recorded was pruned");
                Expect(log.Get(own.id) != null && Legends.Renown(comp) == renown, $"minor: the colony's own minor entry was pruned (renown {renown} → {Legends.Renown(comp)})");
                Expect(existing.All(id => log.Get(id) != null), "minor: an entry held by a figure's deeds was pruned");
                // Hysteresis: no rerun until the class passes what protection holds plus the cap.
                int retry = log.minorRetryAbove;
                Expect(retry > T.maxMinorEntries && retry >= log.MinorCount, $"minor: no hysteresis after a prune left {log.MinorCount} minor entries over a cap of {T.maxMinorEntries} (retry above {retry})");
                int runs2 = log.PruneRuns;
                int gap = retry - log.MinorCount; // the cap: what protection holds is all that is left
                Expect(gap >= 1 && gap <= 8, $"minor: {gap} entries to the end of the hysteresis, expected a handful");
                for (int i = 0; i < Math.Min(gap, 8); i++) Rec(LWChronicleDefOf.LW_SettlementGrew, "minor inside the hysteresis", silent: true);
                Expect(log.PruneRuns == runs2, "minor: the protected set was built again inside the hysteresis");
                Rec(LWChronicleDefOf.LW_SettlementGrew, "minor past the hysteresis", silent: true);
                Expect(log.PruneRuns == runs2 + 1, "minor: no prune ran once the class passed the hysteresis");
                // A cap of nothing at all: a prune of one at least, nothing thrown.
                T.maxMinorEntries = 0;
                log.minorRetryAbove = 0;
                Rec(LWChronicleDefOf.LW_SettlementGrew, "minor at a cap of zero", silent: true);
            }
            finally
            {
                comp.figures.Remove(fake);
            }
        }

        /// <summary>The running renown is what a count of all entries gives: after recording, a direct change of the list, a removal and a rollback.</summary>
        private static void RenownCount()
        {
            LivingWorldComponent comp = Comp;
            ChronicleLog log = Chronicle;
            int lastId = log.entries.Count == 0 ? -1 : log.entries.Max(e => e.id);
            int Counted() => log.entries.Where(e => e.involvesPlayer).Sum(e => !e.def.renown ? 0 : e.def.importance == ChronicleImportance.Major ? 3 : e.def.importance == ChronicleImportance.Notable ? 2 : 1);
            void Same(string when) => Expect(Legends.Renown(comp) == Counted(), $"renown: {Legends.Renown(comp)} {when}, the entries give {Counted()}");
            try
            {
                Same("at the start");
                int before = Legends.Renown(comp);
                ChronicleEntry minor = Rec(LWChronicleDefOf.LW_SettlementGrew, "renown minor", silent: true, player: true);
                Rec(LWChronicleDefOf.LW_RulerVow, "renown notable", silent: true, player: true);
                Rec(LWChronicleDefOf.LW_WarDeclared, "renown major", silent: true, player: true);
                Rec(LWChronicleDefOf.LW_WarDeclared, "renown of others", silent: true);
                Rec(LWChronicleDefOf.LW_TollPaid, "a toll paid", silent: true, player: true); // no fame for that
                Rec(LWChronicleDefOf.LW_ColonistTaken, "a colonist carried off", silent: true, player: true); // no fame for that
                Expect(Legends.Renown(comp) == before + 6, $"renown: went from {before} to {Legends.Renown(comp)} by a minor, a notable and a major deed, expected +6");
                Same("after recording");
                log.entries.Remove(minor);
                Same("after an entry left the list directly");
                log.entries.Add(minor);
                log.RemoveEntries(new List<int> { minor.id });
                Same("after a removal");
            }
            finally { log.RollbackAfter(lastId); }
            Same("after the rollback");
        }

        /// <summary>A people whose towns are not in the daily lists yet (born today) has a source; one without any town has none.</summary>
        private static void SourceWithoutTown()
        {
            Expect(Comp.indexesBuilt, "source: the daily lists were never built");
            FactionState fs = Comp.factionStates.First(s => s.faction != null && s.settlements.Any(t => WorldParty.Owned(t.Settlement, s.faction)));
            PlanetTile near = fs.settlements.First(t => WorldParty.Owned(t.Settlement, fs.faction)).Settlement.Tile;
            int towns = fs.settlements.Count;
            fs.settlements.Clear();
            Expect(Bridge.PickSource(fs.faction, near, needStrength: false) != null, "source: a people born today, not in the lists yet, got no town");
            Expect(fs.settlements.Count == towns, $"source: {fs.settlements.Count} towns in the list after the question, expected {towns}");
            FactionState none = Comp.factionStates.FirstOrDefault(s => s.faction != null && !Find.WorldObjects.Settlements.Any(t => t.Faction == s.faction));
            if (none == null) Log.Message("[LivingWorld:test] news source: every people has a town, the case without one was not run");
            else Expect(Bridge.PickSource(none.faction, near, needStrength: false) == null, "source: a people without a town got one");
        }

        /// <summary>Notable and Major entries over their cap (lowered after recording, as a loaded log can be): Notables go before older
        /// Majors, the colony's entries stay, a pruned id reads as null.</summary>
        private static void MajorRetention()
        {
            LivingWorldComponent comp = Comp;
            ChronicleLog log = Chronicle;
            T.newsProtectDays = -1;
            log.FollowTick();
            var existing = log.entries.Select(e => e.id).ToList();
            Figure fake = ProtectEverything(log);
            string dir = Path.Combine(Path.GetTempPath(), "lw-news-" + Guid.NewGuid().ToString("N"));
            try
            {
                int e0 = log.MajorCount;
                const int players = 4, majorCount = 6;
                var own = new List<ChronicleEntry>();
                for (int i = 0; i < players; i++) own.Add(Rec(LWChronicleDefOf.LW_RulerVow, $"notable of the colony {i}", silent: true, player: true));
                var majors = new List<ChronicleEntry>();
                for (int i = 0; i < majorCount; i++) majors.Add(Rec(LWChronicleDefOf.LW_WarDeclared, $"major {i}", silent: true));
                int protectedCount = e0 + players + 1;
                int notableCount = (protectedCount + 6) / 3 + 6;
                var notables = new List<ChronicleEntry>();
                for (int i = 0; i < notableCount; i++) notables.Add(Rec(LWChronicleDefOf.LW_LeaderChanged, $"notable {i}", silent: true));
                log.FollowTick();
                int renown = Legends.Renown(comp);
                // A prune drops count − ¾ cap: this cap keeps every Notable and the two oldest Majors.
                int keepCount = protectedCount + majorCount - 2;
                int cap = (4 * keepCount + 2) / 3;
                T.maxMajorEntries = cap;
                Expect(log.MajorCount == e0 + players + majorCount + notableCount && log.MajorCount > cap, $"major: {log.MajorCount} entries and a cap of {cap} (the log is not over it)");
                ChronicleEntry trigger = Rec(LWChronicleDefOf.LW_LeaderChanged, "notable that overflows", silent: true);
                Expect(notables.All(e => log.Get(e.id) == null), "major: a Notable entry survived while older Major ones were there to go after it");
                Expect(log.Get(majors[0].id) == null && log.Get(majors[1].id) == null, "major: the oldest Major entries were not the ones dropped once the Notables were gone");
                Expect(majors.Skip(2).All(e => log.Get(e.id) != null), "major: more Major entries went than the prune had to drop");
                Expect(own.All(e => log.Get(e.id) != null), "major: an entry of the colony was pruned");
                Expect(existing.All(id => log.Get(id) != null) && log.Get(trigger.id) != null, "major: an entry held by a figure's deeds, or the one just recorded, was pruned");
                Expect(log.MajorCount == keepCount && log.MajorCount <= cap, $"major: {log.MajorCount} entries left, expected {keepCount} (cap {cap})");
                Expect(Legends.Renown(comp) == renown, $"major: renown changed from {renown} to {Legends.Renown(comp)} by a prune");
                Expect(log.Get(notables[0].id) == null, "major: a pruned id still reads as an entry");
                // The fake figure holds stale ids and no pawn: out of the way before the readers run.
                comp.figures.Remove(fake);
                new Page_Region().Rebuild(log);
                LegendsExport.Result exported = LegendsExport.Export(dir);
                Expect(File.Exists(exported.htmlPath) && File.Exists(exported.textPath), "major: the legends export wrote no files after a prune");
            }
            finally
            {
                comp.figures.Remove(fake);
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }

        /// <summary>The cap filled and a real Notable recorded: the prune runs inside Record, before the entry is announced or looked at,
        /// and the entry survives and is delivered (digest, or a letter when followed).</summary>
        private static void InFlight()
        {
            ChronicleLog log = Chronicle;
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            T.newsProtectDays = -1; // the scan rule alone
            log.FollowTick();
            log.PendingDigest.Clear();
            ResetQuota();
            Faction f = FarFaction();
            T.maxMajorEntries = log.MajorCount;
            int runs = log.PruneRuns;
            ChronicleEntry n = Rec(LWChronicleDefOf.LW_LeaderChanged, "notable at a full cap", f);
            Expect(log.PruneRuns == runs + 1, "in flight: no prune ran at the full cap (the test is not testing)");
            Expect(log.Get(n.id) != null, "in flight: the entry just recorded was pruned before it was delivered");
            Expect(log.PendingDigest.Contains(n.id), "in flight: the entry is not in the digest queue");
            log.ForceDigest();
            Expect(LettersAbout(n, digest: true).Count == 1, "in flight: the entry is not in the digest");
            Follows.Toggle(FollowKind.Faction, f.loadID, f.Name);
            log.FollowTick();
            T.maxMajorEntries = log.MajorCount;
            ChronicleEntry followed = Rec(LWChronicleDefOf.LW_LeaderChanged, "followed notable at a full cap", f);
            Expect(log.Get(followed.id) != null, "in flight: the followed entry was pruned before its letter");
            log.FollowTick();
            Expect(LettersAbout(followed, digest: false).Count == 1, "in flight: the followed entry got no letter");
        }

        /// <summary>An entry younger than newsProtectDays is kept (an older one, otherwise alike, is not), and so is the landing's at any age.</summary>
        private static void Young()
        {
            ChronicleLog log = Chronicle;
            T.newsProtectDays = -1;
            log.FollowTick();
            ChronicleEntry landing = Rec(LWChronicleDefOf.LW_StoryBegins, "the landing", silent: true);
            ChronicleEntry old = Rec(LWChronicleDefOf.LW_RulerVow, "old by the rules", silent: true);
            log.FollowTick();
            T.maxMajorEntries = 1;
            Rec(LWChronicleDefOf.LW_RulerVow, "first overflow", silent: true);
            Expect(log.Get(old.id) == null, "young: the control entry (no age protection) survived a cap of one");
            Expect(log.Get(landing.id) != null, "young: the landing's entry, which the report counts the years of history from, was pruned");
            T.newsProtectDays = 60;
            ChronicleEntry young = Rec(LWChronicleDefOf.LW_RulerVow, "young by the rules", silent: true);
            log.FollowTick();
            log.majorRetryAbove = 0;
            Rec(LWChronicleDefOf.LW_RulerVow, "second overflow", silent: true);
            Expect(log.Get(young.id) != null, "young: an entry younger than newsProtectDays was pruned");
        }

        /// <summary>What the protected set holds: deeds, the digest queue, the wars', tributaries' and revenges' entries.</summary>
        private static void ProtectedSources()
        {
            LivingWorldComponent comp = Comp;
            ChronicleLog log = Chronicle;
            var fake = new Figure { id = -777002, name = Mark };
            var war = new War { id = -777003, chronicleId = 900002 };
            var tribute = new TributaryRecord { chronicleId = 900003 };
            var revenge = new PendingRevenge { causeId = 900004 };
            fake.deeds.Add(900001);
            comp.figures.Add(fake);
            comp.wars.Add(war);
            comp.tributaries.Add(tribute);
            comp.revenge.Add(revenge);
            log.PendingDigest.Add(900005);
            try
            {
                HashSet<int> ids = log.ProtectedIds();
                string[] names = { "a figure's deed", "a war's entry", "a tributary's entry", "a revenge's cause", "the digest queue" };
                for (int i = 0; i < names.Length; i++) Expect(ids.Contains(900001 + i), $"protected: {names[i]} is not in the protected set");
            }
            finally
            {
                comp.figures.Remove(fake);
                comp.wars.Remove(war);
                comp.tributaries.Remove(tribute);
                comp.revenge.Remove(revenge);
            }
        }

        /// <summary>The page's lists rebuilt directly: an old only-entry still shows on its row, one entry on two rows shows on both, the
        /// near list filters, the order is stable, a newer entry extends the cached newest.</summary>
        private static void RegionPage()
        {
            ChronicleLog log = Chronicle;
            Faction f1 = FarFaction();
            Settlement t2 = towns.First(s => s.Faction != f1);
            Faction f2 = t2.Faction;
            Follows.Toggle(FollowKind.Faction, f1.loadID, f1.Name);
            Follows.Toggle(FollowKind.Faction, f2.loadID, f2.Name);
            Follows.Toggle(FollowKind.Town, t2.ID, t2.Label);
            // Old first: the page stops reading back at the first entry older than its days.
            ChronicleEntry old = Rec(LWChronicleDefOf.LW_LeaderChanged, "old news", f1, silent: true);
            old.ticksAbs -= (T.regionNearDays + 10) * GenDate.TicksPerDay;
            ChronicleEntry both = Rec(LWChronicleDefOf.LW_LeaderChanged, "news of a town and its faction", f2, t2, silent: true);
            // Tile-only: cannot be the newest entry of a followed faction or town, whoever owns the nearest town.
            ChronicleEntry nearNotable = Rec(LWChronicleDefOf.LW_LeaderChanged, "near notable", tile: towns[0].Tile, silent: true);
            ChronicleEntry minor = Rec(LWChronicleDefOf.LW_SettlementGrew, "minor of no one", silent: true);
            ChronicleEntry playerMinor = Rec(LWChronicleDefOf.LW_SettlementGrew, "minor of the colony", silent: true, player: true);
            T.regionMaxRows = 1000; // above the page's real cap, so the capped case below is meaningful
            var page = new Page_Region();
            page.Rebuild(log);
            Page_Region.FollowRow RowOf(FollowKind kind, int id) => page.followRows.FirstOrDefault(r => r.key.kind == kind && r.key.id == id);
            Expect(page.followRows.Count == 3 && page.followRows.All(r => r.exists), $"region: {page.followRows.Count} followed rows, expected 3 that exist");
            Expect(RowOf(FollowKind.Faction, f1.loadID)?.newest == old, "region: a followed faction's only entry, past the near days, is not on its row");
            Expect(RowOf(FollowKind.Faction, f2.loadID)?.newest == both && RowOf(FollowKind.Town, t2.ID)?.newest == both, "region: an entry that matches two followed keys is not on both rows");
            Expect(page.near.Contains(nearNotable) && page.near.Contains(both) && page.near.Contains(playerMinor), "region: the near list lacks a Notable entry or the colony's minor one");
            Expect(!page.near.Contains(minor) && !page.near.Contains(old), "region: the near list holds an untouched minor entry or one older than the days");
            var order = page.near.Select(e => e.id).ToList();
            page.Rebuild(log);
            Expect(order.SequenceEqual(page.near.Select(e => e.id)), "region: a second rebuild gave another order");
            T.regionMaxRows = 3;
            page.Rebuild(log);
            Expect(page.near.Count == Math.Min(3, order.Count) && page.near.Select(e => e.id).SequenceEqual(order.Take(3)), $"region: with room for 3 the list is {page.near.Count} rows, not the first 3 of the order");
            T.regionMaxRows = 1000;
            ChronicleEntry newer = Rec(LWChronicleDefOf.LW_LeaderChanged, "newer news", f1, silent: true);
            page.Rebuild(log);
            Expect(RowOf(FollowKind.Faction, f1.loadID)?.newest == newer, "region: a newer entry did not replace the cached newest");

            Expect(Follows.Toggle(FollowKind.Town, GhostTownId, GhostLabel), "region: could not follow the vanished town");
            page.Rebuild(log);
            Page_Region.FollowRow ghost = RowOf(FollowKind.Town, GhostTownId);
            Expect(ghost != null && !ghost.exists && ghost.newest == null && ghost.key.label == GhostLabel,
                "region: the vanished town's row is not dimmed with its label");
            Expect(ghost != null && Follows.Matches(new ChronicleEntry { worldObjectId = GhostTownId }, ghost.key),
                "region: matching a vanished town's entry fails");
        }

        /// <summary>Fill the quota in an isolated log and save the counters with the real faction follow and scan point.</summary>
        private static void BeforeSave()
        {
            if (!ran || towns == null) return;
            LivingWorldComponent comp = Comp;
            ChronicleLog log = comp.chronicle;
            Run("4b follow quota", () =>
            {
                LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
                Faction f = towns.LastOrDefault(town => town.Spawned && !town.Faction.defeated)?.Faction;
                if (f == null || (!Follows.Is(FollowKind.Faction, f.loadID) && !Follows.Toggle(FollowKind.Faction, f.loadID, f.Name)))
                {
                    Log.Message(Tag + "quota SKIP: no live, followable faction");
                    Expect(false, "quota SKIP: no live, followable faction");
                    return;
                }
                followedFactionId = f.loadID;
                WithQuotaFixture(fixture =>
                {
                    FollowQuota(fixture, f);
                    log.followDay = fixture.followDay;
                    log.followLettersToday = fixture.followLettersToday;
                });
                Expect(log.followDay == GenDate.DaysPassed, "save: the quota was not filled on the save day");
                RememberPlaceBeforeSave();
            });
            savedDay = log.followDay;
            savedLettersToday = log.followLettersToday;
            savedScanned = log.followScannedId;
            savedKeys = comp.followed.Select(k => (k.kind, k.id, k.label)).ToList();
        }

        /// <summary>After reload the real follow and scan point persist, and the spent quota sends same-day news to the digest.</summary>
        private static void AfterReload()
        {
            if (savedKeys == null) return;
            Run("5b follow list across the save", () =>
            {
                LivingWorldComponent comp = Comp;
                ChronicleLog log = comp.chronicle;
                var now = comp.followed.Select(k => (k.kind, k.id, k.label)).ToList();
                Expect(now.SequenceEqual(savedKeys), $"reload: the follow list changed across the save ({savedKeys.Count} keys, then {now.Count})");
                Expect(log.followDay == savedDay && log.followLettersToday == savedLettersToday, $"reload: the quota changed across the save (day {savedDay} → {log.followDay}, letters {savedLettersToday} → {log.followLettersToday})");
                Expect(log.followScannedId == savedScanned, $"reload: the scan point changed across the save ({savedScanned} → {log.followScannedId})");
                Faction f = comp.FactionById(followedFactionId);
                Expect(f != null && Follows.Is(FollowKind.Faction, followedFactionId), "reload: the followed faction is gone");
                if (f != null) WithQuotaFixture(fixture =>
                {
                    ChronicleEntry e = Rec(LWChronicleDefOf.LW_LeaderChanged, "news of the day of the reload", f);
                    fixture.FollowTick();
                    Expect(LettersAbout(e, digest: false).Count == 0 && fixture.PendingDigest.Contains(e.id)
                        && fixture.followScannedId == e.id && fixture.followLettersToday == savedLettersToday,
                        "reload: the filled quota did not send the scanned same-day entry to the digest");
                });
                CheckSavedPlace("after reload");
                AuditHalfwaySave();
            });
        }

        private static void AuditHalfwaySave()
        {
            string save = GenFilePaths.FilePathForSavedGame("LivingWorldAutotest");
            var markers = new List<string> { Mark, $"<id>{GhostTownId}</id>" };
            if (fixturePawnId != null) markers.AddRange(new[] { $">{fixturePawnId}<", $">Thing_{fixturePawnId}<" });
            if (fixtureOutpostId is int outpostId)
            {
                markers.Add($">WorldObject_{outpostId}<");
                // Other save objects, such as ideology precepts, have independent ID sequences.
                var objects = XDocument.Load(save).Descendants("worldObjects").Elements("li");
                Expect(objects.All(obj => (int?)obj.Element("ID") != outpostId), "reload: halfway save contains the fixture outpost");
            }
            string leaked = File.ReadLines(save).FirstOrDefault(line => markers.Any(marker => line.Contains(marker, StringComparison.Ordinal)));
            Expect(leaked == null, $"reload: halfway save contains fixture data: {leaked?.Trim()}");
        }

        private static IEnumerable<string> Final()
        {
            // Computed once: the raze and the removal case change the world for good, so they run only when no check follows this one.
            bool last = AutoTest.Checks.Count > 0 && AutoTest.Checks[AutoTest.Checks.Count - 1].Method == ((Func<IEnumerable<string>>)Final).Method;
            Run("5c next day", () =>
            {
                LivingWorldComponent comp = Comp;
                Faction f = comp.FactionById(followedFactionId);
                int today = GenDate.DaysPassed;
                Expect(savedDay >= 0 && today > savedDay, $"next day: the plan ended on day {today}, the save was on day {savedDay} (run it for more days)");
                Expect(f != null, "next day: the followed faction is gone");
                if (f == null || today <= savedDay) return;
                LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
                WithQuotaFixture(fixture =>
                {
                    fixture.followDay = savedDay;
                    fixture.followLettersToday = savedLettersToday;
                    ChronicleEntry e = Rec(LWChronicleDefOf.LW_LeaderChanged, "news of the next day", f);
                    fixture.FollowTick();
                    Expect(LettersAbout(e, digest: false).Count == 1 && fixture.followDay == today && fixture.followLettersToday == 1,
                        "next day: the quota did not start again with the day");
                });
            });
            Run("9 old saves", () =>
            {
                // A log as an old save loads it: nothing looked at, a digest line for an entry that is gone.
                var old = new ChronicleLog();
                for (int i = 5; i <= 7; i++) old.entries.Add(new ChronicleEntry { id = i, def = i == 7 ? LWChronicleDefOf.LW_SettlementGrew : LWChronicleDefOf.LW_LeaderChanged });
                old.PendingDigest.AddRange(new[] { 6, 99 });
                old.FollowCandidates.AddRange(new[] { 5, 98 });
                old.AfterLoad();
                Expect(old.FollowCandidates.SequenceEqual(new[] { 5 }), $"old save: the follow candidates are [{string.Join(",", old.FollowCandidates)}], expected [5]");
                Expect(old.followScannedId == 7, $"old save: the scan point is {old.followScannedId}, expected the last entry's id (7)");
                Expect(old.PendingDigest.SequenceEqual(new[] { 6 }), $"old save: the digest queue is [{string.Join(",", old.PendingDigest)}], expected [6]");
                Expect(old.MajorCount == 2 && old.MinorCount == 1, $"old save: counted {old.MajorCount} notable or major and {old.MinorCount} minor, expected 2 and 1");
                var fresh = new ChronicleLog();
                fresh.AfterLoad();
                Expect(fresh.followScannedId == 0 && fresh.followDay == -1 && fresh.followLettersToday == 0 && fresh.FollowCandidates.Count == 0, "old save: an empty log has follow state");
            });
            // Neither the raze nor the removal case may run before a check that reads the world after them.
            if (last) Run("5a follow a razed town (end of run)", FollowRazed);
            else problems.Add("news: 5a: this is not the last check (the raze would change the world for the checks after it), so it did not run");
            Run("10 prepare for removal", () =>
            {
                // Last: preparing this world for removal is irreversible.
                LivingWorldComponent comp = Comp;
                int errors = AutoTest.ErrorCount;
                Expect(last, "removal: this is not the last check (the case would switch off the world for the checks after it), so it did not run");
                if (!last) return;
                CheckSavedPlace("before removal");
                Expect(comp.followed.Count > 0, "removal: nothing is followed to clear");
                LivingWorldMod.PrepareForRemoval();
                Expect(comp.followed.Count == 0, $"removal: {comp.followed.Count} keys still followed after preparing the save for removal");
                CheckSavedPlace("prepared for removal", prepared: true);
                Expect(AutoTest.ErrorCount == errors, $"removal: {AutoTest.ErrorCount - errors} errors logged while preparing the save for removal");
            });
            Log.Message($"[LivingWorld:news] cases={cases}/{Expected}");
            if (cases != Expected) problems.Add($"news: {cases} of {Expected} cases ran (a case did not run: the plan is not wired, or the world had too few towns)");
            return problems;
        }
    }
}
