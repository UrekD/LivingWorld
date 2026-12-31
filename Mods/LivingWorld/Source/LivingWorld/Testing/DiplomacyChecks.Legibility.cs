using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Wave Q (specs/legibility.md), the siege block's five cases: the state words every surface shares (s21), the camp's tile in words (s22), march alerts with a caravan
    /// estimate (s23), the sieges among the open matters (s24) and a camp whose town changed owner (s25). They use the siege fixture (<c>sB</c>, <c>sT</c>, <c>Band</c>, <c>Camped</c>, <c>CaravanAt</c>, <c>Reliefs</c>).
    /// </summary>
    public static partial class DiplomacyChecks
    {
        /// <summary>Text as the player reads it: colour tags gone, and no case (a translated sentence passed through another translation is capitalised after a colon).</summary>
        private static string Plain(string text) => text == null ? null : ColoredText.StripTags(text).ToLowerInvariant();

        private static bool Has(string text, string part) => text != null && part != null && Plain(text).Contains(Plain(part));

        private static int Occurrences(string text, string part)
        {
            int n = 0, at = 0;
            text = Plain(text);
            part = Plain(part);
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(part)) return 0;
            while ((at = text.IndexOf(part, at, StringComparison.Ordinal)) >= 0)
            {
                n++;
                at += part.Length;
            }
            return n;
        }

        private static string Period(int ticks) => ticks.ToStringTicksToPeriod(allowSeconds: false);

        /// <summary>The band's state and its phrase on the three surfaces that read the clock themselves (the clock rule: the real <c>TicksGame</c>).</summary>
        private static void StateSurfaces(string c, string sub, WorldParty b, SiegeState expected, Caravan car, bool gizmo)
        {
            int now = Find.TickManager.TicksGame;
            SiegeState state = Sieges.StateOf(b, now);
            string phrase = Sieges.StatePhrase(b, now);
            SExpect(c, state == expected, $"({sub}) the state is {state}, expected {expected}");
            SExpect(c, !string.IsNullOrEmpty(phrase), $"({sub}) the state has no phrase");
            string inspect = Sieges.InspectLine(b), town = Sieges.TownLine(sT);
            SExpect(c, Has(inspect, phrase), $"({sub}) the band's inspect line '{inspect}' does not say '{phrase}'");
            SExpect(c, Has(town, phrase), $"({sub}) the town's line '{town}' does not say '{phrase}'");
            SExpect(c, !NestedTags.In(inspect) && !NestedTags.In(town), $"({sub}) a colour inside the same colour: '{inspect}' / '{town}'");
            if (!gizmo) return;
            List<Gizmo> gizmos = Reliefs(car);
            SExpect(c, gizmos.Count >= 1 && gizmos.Any(g => Has(((Command)g).defaultDesc, phrase)), $"({sub}) the relief gizmo does not say '{phrase}' ({gizmos.Count} gizmos: {string.Join(" | ", gizmos.Select(g => ((Command)g).defaultDesc))})");
        }

        // ---- s21 -----------------------------------------------------------------------------------------------------

        private static void SiegeStateWords()
        {
            const string c = "s21";
            // The world may have moved under the fixture (a day of NPC warfare runs between the fixture and here): the case stages its own
            // precondition — the town back with the owner it asserts on, E at war with it, a sendable FROM — or skips loudly (StagedCamped).
            WorldParty b = StagedCamped(200f, $"siege {c}");
            if (b == null) return;
            sBands.Add(b); // the case's clean-up disbands it (StagedCamped leaves kept bands to their caller)
            if (!SiegeHeld($"siege {c}", b)) return;
            Settlement town = sT.Settlement;
            int now = Find.TickManager.TicksGame, wait = Mathf.RoundToInt(Tuning.T.siegeMaxWaitHours * GenDate.TicksPerHour);
            // (a) a deadline an hour away: camped.
            Caravan car = CaravanAt(b.Tile);
            b.siegeUntilTick = now + GenDate.TicksPerHour;
            StateSurfaces(c, "a", b, SiegeState.Camped, car, gizmo: true);
            // (b) the colony's people hold the town's map: waiting.
            Sieges.TestBusyTownId = town.ID;
            StateSurfaces(c, "b", b, SiegeState.Waiting, car, gizmo: true);
            // (c) past the deadline with the map still held: overdue, told once, still camped.
            b.siegeUntilTick = now - 1;
            if (!SiegeHeld($"siege {c} (c)", b)) return;
            int notices = Sieges.StatOverdueNotices;
            Sieges.Step(b, now);
            SExpect(c, b.Besieging && !b.Destroyed, "(c) the camp stormed or left a town whose map was held");
            StateSurfaces(c, "c", b, SiegeState.Overdue, car, gizmo: true);
            string giveUp = (wait - 1).ToStringTicksToPeriod();
            SExpect(c, Has(Sieges.StatePhrase(b, now), giveUp), $"(c) the overdue phrase '{Sieges.StatePhrase(b, now)}' does not say when it gives up ('{giveUp}')");
            SExpect(c, Sieges.StatOverdueNotices == notices + 1 && Has(Sieges.LastNoticeText, Sieges.CampPlace(b)), $"(c) {Sieges.StatOverdueNotices - notices} notices (expected 1); the text '{Sieges.LastNoticeText}' must name '{Sieges.CampPlace(b)}'");
            Sieges.Step(b, now);
            SExpect(c, Sieges.StatOverdueNotices == notices + 1, $"(c) a second step sent {Sieges.StatOverdueNotices - notices} notices in all, expected 1");
            // (d) the setting off while the map is held: overdue (not waiting), and still listed.
            b.siegeUntilTick = now + GenDate.TicksPerHour;
            LivingWorldMod.Stored.sieges = false;
            StateSurfaces(c, "d", b, SiegeState.Overdue, car, gizmo: false);
            SExpect(c, OpenMatters.Build(now).Any(m => m.kind == MatterKind.Siege && m.target.WorldObject == b), "(d) with the setting off the open matters do not list the camp");
            // (z) no time left, but the camp's step has not come yet: no line counts "0 seconds", with the map free and with it held.
            LivingWorldMod.Stored.sieges = true;
            string zero = 0.ToStringTicksToPeriod().StripTags();
            b.siegeUntilTick = now + 1;
            StateSurfaces(c, "z, held", b, SiegeState.Waiting, car, gizmo: true);
            SExpect(c, !Has(Sieges.StatePhrase(b, now), zero), $"(z) waiting with no time left reads '{Sieges.StatePhrase(b, now)}'");
            Sieges.TestBusyTownId = -1;
            b.siegeUntilTick = now;
            StateSurfaces(c, "z", b, SiegeState.Camped, car, gizmo: true);
            SExpect(c, !Has(Sieges.StatePhrase(b, now), zero), $"(z) a camp with no time left reads '{Sieges.StatePhrase(b, now)}'");
            // (e) sieges on, the map gone, a deadline past: it storms at its first step.
            b.siegeUntilTick = now - 1;
            if (!SiegeHeld($"siege {c} (e)", b)) return;
            int battles = Battles();
            Sieges.Step(b, now);
            SExpect(c, Battles() == battles + 1 && !b.Besieging, $"(e) a camp past its deadline with no map to wait for fought {Battles() - battles} battles (expected 1), camped {b.Besieging}");
            // (f) a camp the colony is fighting: fighting, with the setting on and off. (No band in the guard: (e)'s storm may have ended this
            // case's band; the part needs the town and the relation, which the guard checks.)
            if (!SiegeHeld($"siege {c} (f)")) return;
            WorldParty f = Camped(150f);
            f.siegeEngagedTick = now;
            StateSurfaces(c, "f", f, SiegeState.Fighting, car, gizmo: true);
            LivingWorldMod.Stored.sieges = false;
            StateSurfaces(c, "f, setting off", f, SiegeState.Fighting, car, gizmo: false);
        }

        // ---- s22 -----------------------------------------------------------------------------------------------------

        private static void SiegeCampPlace()
        {
            const string c = "s22";
            Settlement town = sT.Settlement;
            WorldParty b = Camped(200f);
            foreach (string key in new[] { "LW_Dir_North", "LW_Dir_NorthEast", "LW_Dir_East", "LW_Dir_SouthEast", "LW_Dir_South", "LW_Dir_SouthWest", "LW_Dir_West", "LW_Dir_NorthWest" })
            {
                string word = key.Translate().Resolve();
                SExpect(c, word != key && word.Length >= 4 && word == word.ToLowerInvariant(), $"{key} reads '{word}': it must be our own lower-case word, not the key or an abbreviation");
            }
            Direction8Way dir = Find.WorldGrid.GetDirection8WayFromTo(town.Tile, b.Tile);
            string place = "LW_Siege_CampPlace".Translate(("LW_Dir_" + dir).Translate().Resolve().Named("DIR"), town.Label.Named("TOWN")).Resolve();
            SExpect(c, Sieges.CampPlace(b) == place, $"the camp's place reads '{Sieges.CampPlace(b)}', expected '{place}'");
            Caravan atCamp = CaravanAt(b.Tile);
            string line = Sieges.TownLine(sT);
            SExpect(c, Occurrences(line, place) == 1, $"the town's line '{line}' names the camp's place {Occurrences(line, place)} times, expected once ('{place}')");
            List<Gizmo> gizmos = Reliefs(atCamp);
            SExpect(c, gizmos.Count == 1 && Occurrences(((Command)gizmos[0]).defaultDesc, place) == 1,
                $"the gizmo's description names the place {(gizmos.Count == 1 ? Occurrences(((Command)gizmos[0]).defaultDesc, place) : -1)} times, expected once ('{place}')");
            // The reasons name it.
            List<Gizmo> inside = Reliefs(CaravanAt(town.Tile));
            string insideReason = "LW_Siege_InsideWalls".Translate(place).Resolve();
            SExpect(c, inside.Count == 1 && inside[0].Disabled && inside[0].disabledReason == insideReason && Has(insideReason, place), $"inside the town: reason '{(inside.Count == 1 ? inside[0].disabledReason : "none")}', expected '{insideReason}'");
            PlanetTile noField = PlanetTile.Invalid; // (a default PlanetTile is tile 0, a valid one)
            foreach (PlanetTile t in TileNeighbours(town.Tile).Concat(TileNeighbours(b.Tile)))
                if (!noField.Valid && t != town.Tile && t != b.Tile && !SiegeIsFieldTile(t)) noField = t;
            WorldObject taken = null;
            if (!noField.Valid)
            {
                // Every neighbour has room, as on most worlds: an abandoned settlement takes one of them (vanilla makes no battle map on top of it).
                foreach (PlanetTile t in TileNeighbours(town.Tile).Concat(TileNeighbours(b.Tile)))
                    if (!noField.Valid && t != town.Tile && t != b.Tile && !Find.World.Impassable(t)) noField = t;
                if (noField.Valid)
                {
                    taken = WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.AbandonedSettlement);
                    taken.Tile = noField;
                    taken.SetFaction(town.Faction);
                    Find.WorldObjects.Add(taken);
                }
            }
            try
            {
                if (noField.Valid)
                {
                    SExpect(c, !SiegeIsFieldTile(noField), $"the fixture's tile {noField} still has room for a battle");
                    List<Gizmo> beside = Reliefs(CaravanAt(noField));
                    string fieldReason = "LW_Siege_NoField".Translate(place).Resolve();
                    SExpect(c, beside.Count == 1 && beside[0].Disabled && beside[0].disabledReason == fieldReason && Has(fieldReason, place), $"on a tile with no room for a battle: reason '{(beside.Count == 1 ? beside[0].disabledReason : "none")}', expected '{fieldReason}'");
                }
                else Log.Message("[LivingWorld:test] siege: s22 SKIP no passable tile next to the camp or town (NoField not checked)");
            }
            finally
            {
                if (taken?.Spawned == true) taken.Destroy();
            }
            // A band that had no neighbour tile to camp on stands on the town's own tile.
            WorldParty onTown = Camped(120f);
            onTown.Tile = town.Tile;
            string own = "LW_Siege_CampOnTown".Translate(town.Label.Named("TOWN")).Resolve();
            SExpect(c, Sieges.CampPlace(onTown) == own, $"a camp on the town's own tile reads '{Sieges.CampPlace(onTown)}', expected '{own}'");
        }

        // ---- s23 -----------------------------------------------------------------------------------------------------

        private static string ColonyOf(CaravanEta.Estimate e) => e.home.Parent.Label;

        private static void SiegeCaravanAlerts()
        {
            const string c = "s23";
            Settlement town = sT.Settlement;
            LivingWorldTuningDef t = Tuning.T;
            // (a) fixture tuning (one tick per tile): in time, full form with the clause.
            Sieges.ResetStatics();
            Band(200f, sT);
            CaravanEta.Estimate e = CaravanEta.FromHome(town.Tile);
            SExpect(c, e.Valid && e.reachable, $"(a) the colony cannot send a caravan to {town.Label} (home {e.home != null}, reachable {e.reachable}): the case cannot show an estimate");
            string text = Sieges.LastAlertText ?? "";
            string inTime = e.Valid ? "LW_SiegeAlert_Caravan".Translate(ColonyOf(e).Named("COLONY"), Period(e.ticks).Named("CARAVAN")).Resolve() : "";
            SExpect(c, !Sieges.LastAlertShort && Has(text, inTime), $"(a) the alert reads '{text}' (short {Sieges.LastAlertShort}): the full form with '{inTime}'");
            // (b) a caravan that is always late: the short form, counted.
            Sieges.ResetStatics();
            t.caravanEtaTicksPerTile = 1e6f;
            int alerts = Sieges.StatAlerts, shorts = Sieges.StatAlertsShort, suppressed = Sieges.StatAlertsSuppressed;
            Band(200f, sT);
            string shortText = "LW_SiegeAlert_Short".Translate(hEnemy.Name.Named("FACTION"), town.Label.Named("TOWN"), sB.Name.Named("DEFENDER"), ColonyOf(e).Named("COLONY")).Resolve();
            SExpect(c, Sieges.LastAlertShort && Sieges.LastAlertText == shortText, $"(b) the alert reads '{Sieges.LastAlertText}' (short {Sieges.LastAlertShort}), expected the short form '{shortText}'");
            SExpect(c, Sieges.StatAlertsShort == shorts + 1 && Sieges.StatAlerts == alerts + 1, $"(b) short alerts {Sieges.StatAlertsShort - shorts} and alerts {Sieges.StatAlerts - alerts} more, expected 1 and 1");
            // (f) a full alert for the same town within the gap is suppressed, short or not.
            t.caravanEtaTicksPerTile = 1f;
            Band(200f, sT);
            SExpect(c, Sieges.StatAlerts == alerts + 1 && Sieges.StatAlertsSuppressed == suppressed + 1, $"(f) a second alert after a short one made {Sieges.StatAlerts - alerts - 1} more alerts and {Sieges.StatAlertsSuppressed - suppressed} suppressed, expected 0 and 1");
            // (c) the same, with the town followed: never downgraded, says it is too far.
            Sieges.ResetStatics();
            t.caravanEtaTicksPerTile = 1e6f;
            if (Follows.Toggle(FollowKind.Town, town.ID, town.Label))
            {
                WorldParty followed = Band(200f, sT);
                CaravanEta.Estimate far = CaravanEta.FromHome(town.Tile);
                int storm = followed.TicksToArrive() + Sieges.WindowTicks(followed, sT);
                string tooFar = "LW_SiegeAlert_TooFar".Translate(ColonyOf(far).Named("COLONY"), Period(far.ticks).Named("CARAVAN"), Period(storm).Named("STORM")).Resolve();
                SExpect(c, !Sieges.LastAlertShort && Has(Sieges.LastAlertText, tooFar), $"(c) a followed town's alert reads '{Sieges.LastAlertText}' (short {Sieges.LastAlertShort}): the full form with '{tooFar}'");
                Follows.Toggle(FollowKind.Town, town.ID, town.Label);
            }
            else problems.Add("siege s23: the case could not follow the town (the list is full)");
            // (d) no way over land: short, or (followed) the full form saying so.
            Sieges.ResetStatics();
            CaravanEta.TestUnreachable = true;
            shorts = Sieges.StatAlertsShort;
            Band(200f, sT);
            string noWay = "LW_SiegeAlert_ShortNoWay".Translate(hEnemy.Name.Named("FACTION"), town.Label.Named("TOWN"), sB.Name.Named("DEFENDER")).Resolve();
            SExpect(c, Sieges.LastAlertShort && Sieges.LastAlertText == noWay && Sieges.StatAlertsShort == shorts + 1, $"(d) with no way over land the alert reads '{Sieges.LastAlertText}', expected '{noWay}'");
            Sieges.ResetStatics();
            CaravanEta.TestUnreachable = true;
            if (Follows.Toggle(FollowKind.Town, town.ID, town.Label))
            {
                Band(200f, sT);
                SExpect(c, !Sieges.LastAlertShort && Has(Sieges.LastAlertText, "LW_SiegeAlert_NoWay".Translate().Resolve()), $"(d) a followed town with no way over land reads '{Sieges.LastAlertText}': the full form with the no-way clause");
                Follows.Toggle(FollowKind.Town, town.ID, town.Label);
            }
            // (e) no home to send a caravan from: the full form as before, with no clause.
            Sieges.ResetStatics();
            CaravanEta.TestNoHome = true;
            Band(200f, sT);
            string window = "LW_SiegeAlert_Window".Translate((Sieges.WindowTicks(sT) / GenDate.TicksPerHour).Named("HOURS")).Resolve();
            SExpect(c, !Sieges.LastAlertShort && Sieges.LastAlertText != null && Sieges.LastAlertText.EndsWith(window), $"(e) with no home the alert reads '{Sieges.LastAlertText}': the full form ending in '{window}'");
            // (g) the arithmetic.
            Sieges.ResetStatics();
            t.caravanEtaTicksPerTile = 7f;
            t.caravanEtaFactor = 1.95f;
            SExpect(c, CaravanEta.Ticks(10f) == (int)Math.Round(10.0 * 7f * 1.95f), $"(g) Ticks(10) is {CaravanEta.Ticks(10f)}, expected {(int)Math.Round(10.0 * 7f * 1.95f)}");
            SExpect(c, CaravanEta.Ticks(0f) == 0 && CaravanEta.Ticks(-5f) == 0, "(g) a zero or negative distance did not give 0 ticks");
            t.caravanEtaTicksPerTile = 1e6f;
            SExpect(c, CaravanEta.Ticks(1e4f) == int.MaxValue / 2, $"(g) Ticks(1e4) is {CaravanEta.Ticks(1e4f)}, expected the clamp {int.MaxValue / 2}");
            t.caravanEtaInTimeShare = 0.8f;
            SExpect(c, CaravanEta.InTime(800, 1000) && !CaravanEta.InTime(801, 1000), $"(g) InTime(800, 1000) {CaravanEta.InTime(800, 1000)}, InTime(801, 1000) {CaravanEta.InTime(801, 1000)}: expected true and false at share 0.8");
        }

        // ---- s24 -----------------------------------------------------------------------------------------------------

        private static List<Matter> SiegeRowsOf(int now, WorldParty band) =>
            OpenMatters.Build(now).Where(m => m.kind == MatterKind.Siege && m.target.HasWorldObject && m.target.WorldObject == band).ToList();

        private static void SiegeMatters()
        {
            const string c = "s24";
            // Stage the precondition the rows assert on (the town with its owner, E at war with it, a sendable FROM) or skip loudly.
            if (SiegeStage($"siege {c}") == null) return;
            if (!SiegeHeld($"siege {c}")) return;
            Settlement town = sT.Settlement;
            int now = Find.TickManager.TicksGame;
            // A marching band: one row, due when it will have camped and stormed.
            WorldParty m = Band(200f, sT);
            List<Matter> rows = SiegeRowsOf(now, m);
            SExpect(c, rows.Count == 1 && rows[0].siege == SiegeState.Marching, $"a marching band made {rows.Count} siege rows (state {(rows.Count > 0 ? rows[0].siege.ToString() : "-")}), expected 1 marching");
            if (rows.Count == 1)
            {
                int expected = now + m.TicksToArrive() + Sieges.WindowTicks(sT);
                SExpect(c, rows[0].dueTick == expected, $"the marching row is due at {rows[0].dueTick}, expected {expected} (arrival plus the camp's window)");
                SExpect(c, Has(rows[0].what, town.Label) && Has(rows[0].what, BandSize.Word(200f)), $"the row reads '{rows[0].what}': it must name the town and '{BandSize.Word(200f)}'");
            }
            // Camped: the phrase, due at the deadline.
            ArriveAt(m);
            if (!SiegeHeld($"siege {c} (camped)", m)) return;
            rows = SiegeRowsOf(now, m);
            SExpect(c, rows.Count == 1 && rows[0].siege == SiegeState.Camped && Has(rows[0].due, Sieges.StatePhrase(m, now)) && rows[0].dueTick == m.siegeUntilTick,
                $"a camped band made {rows.Count} rows; due '{(rows.Count > 0 ? rows[0].due : "-")}' at {(rows.Count > 0 ? rows[0].dueTick : -1)}, expected the phrase '{Sieges.StatePhrase(m, now)}' at {m.siegeUntilTick}");
            // A caravan that is in time, and one that is late (the late clause is urgent).
            CaravanEta.Estimate e = CaravanEta.FromHome(town.Tile);
            if (e.Valid && e.reachable && rows.Count == 1)
            {
                string inTime = "LW_Matter_CaravanInTime".Translate(ColonyOf(e).Named("COLONY"), Period(e.ticks).Named("CARAVAN")).Resolve();
                SExpect(c, Has(rows[0].due, inTime), $"the camped row reads '{rows[0].due}': it must carry '{inTime}'");
                Tuning.T.caravanEtaTicksPerTile = 1e6f;
                rows = SiegeRowsOf(now, m);
                SExpect(c, rows.Count == 1 && rows[0].urgent && Has(rows[0].due, "LW_Matter_CaravanLate".Translate(ColonyOf(e).Named("COLONY"), Period(CaravanEta.FromHome(town.Tile).ticks).Named("CARAVAN")).Resolve()),
                    $"with a caravan that is always late the camped row reads '{(rows.Count > 0 ? rows[0].due : "-")}' (urgent {(rows.Count > 0 && rows[0].urgent)}): it must say likely too late, in red");
                Tuning.T.caravanEtaTicksPerTile = 1f;
            }
            else problems.Add($"siege s24: the colony cannot send a caravan to {town.Label} (home {e.home != null}, reachable {e.reachable}): the caravan clauses were not checked");
            // Waiting: a caravan clause with no verdict.
            Sieges.TestBusyTownId = town.ID;
            rows = SiegeRowsOf(now, m);
            if (e.Valid && e.reachable && rows.Count == 1)
            {
                string plain = "LW_Matter_Caravan".Translate(ColonyOf(e).Named("COLONY"), Period(e.ticks).Named("CARAVAN")).Resolve();
                SExpect(c, rows[0].siege == SiegeState.Waiting && Has(rows[0].due, plain) && !Has(rows[0].due, "LW_Matter_CaravanInTime".Translate(ColonyOf(e).Named("COLONY"), Period(e.ticks).Named("CARAVAN")).Resolve()),
                    $"a waiting camp reads '{rows[0].due}' (state {rows[0].siege}): the phrase and '{plain}', no verdict");
            }
            // Overdue: first, urgent, no caravan clause, ahead of a dated row. A second march on the same town inside the alert gap is not announced
            // (Sieges.Marching suppresses it), so it makes no row of its own; the ordering control is a march announced separately.
            WorldParty later = Band(150f, sT);
            SExpect(c, SiegeRowsOf(now, later).Count == 0, $"the second march on {town.Label} inside the alert gap made a siege row: a march whose alert was suppressed must stay off the list");
            Sieges.ResetStatics();
            Sieges.TestBusyTownId = town.ID;
            WorldParty control = Band(150f, sT);
            if (!SiegeHeld($"siege {c} (overdue)", m)) return;
            m.siegeUntilTick = now - 1;
            rows = OpenMatters.Build(now);
            int overdueAt = rows.FindIndex(x => x.kind == MatterKind.Siege && x.target.HasWorldObject && x.target.WorldObject == m);
            int datedAt = rows.FindIndex(x => x.kind == MatterKind.Siege && x.target.HasWorldObject && x.target.WorldObject == control);
            SExpect(c, overdueAt >= 0 && datedAt >= 0 && overdueAt < datedAt, $"an overdue camp is at row {overdueAt}, a marching band at row {datedAt}: the overdue one must come first");
            if (overdueAt >= 0)
            {
                Matter row = rows[overdueAt];
                SExpect(c, row.siege == SiegeState.Overdue && row.dueTick == now && row.urgent && row.due == Sieges.StatePhrase(m, now), $"the overdue row: state {row.siege}, due {row.dueTick} (expected {now}), urgent {row.urgent}, line '{row.due}' (expected the phrase alone)");
                CaravanEta.TestNoHome = true;
                Matter noHome = SiegeRowsOf(now, m).FirstOrDefault();
                SExpect(c, noHome != null && noHome.dueTick == now && noHome.urgent && noHome.due == Sieges.StatePhrase(m, now), "with no home the overdue row changed");
                CaravanEta.TestNoHome = false;
            }
            Sieges.TestBusyTownId = -1;
            m.siegeUntilTick = now + GenDate.TicksPerHour;
            // A band the colony hired is not a siege of the colony's concern.
            var hire = new HireContract { id = hComp.NextId(), hirerId = sB.loadID, hirerName = sB.Name, targetId = town.ID, targetName = town.Label, phase = HirePhase.Marching, bandId = m.ID, sentStrength = 200f };
            hComp.hires.Add(hire);
            int recordWas = m.recordId;
            m.recordId = hire.id;
            try
            {
                SExpect(c, SiegeRowsOf(now, m).Count == 0, "a band the colony hired was listed as a siege");
            }
            finally
            {
                hComp.hires.Remove(hire);
                m.recordId = recordWas;
            }
        }

        // ---- s25 -----------------------------------------------------------------------------------------------------

        private static void SiegeOwnerWords()
        {
            const string c = "s25";
            // Stage the precondition (the town with the owner the case starts from, E at war with it) or skip loudly.
            if (SiegeStage($"siege {c}") == null) return;
            if (!SiegeHeld($"siege {c}")) return;
            Settlement town = sT.Settlement;
            Faction owner = town.Faction;
            string label = town.Label;
            if (!Follows.Toggle(FollowKind.Town, town.ID, label))
            {
                problems.Add("siege s25: the case could not follow the town (the list is full)");
                return;
            }
            int battles = Battles();
            // (d) More camps than the town's line shows: three lines and a count of the rest.
            var bands = new List<WorldParty>();
            for (int i = 0; i < 4; i++) bands.Add(Camped(100f + i));
            string[] lines = (Sieges.TownLine(sT) ?? "").Split('\n');
            string more = "LW_Region_MattersMore".Translate(1).Resolve();
            SExpect(c, lines.Length == 4 && lines.Take(3).All(l => Has(l, label) && !Has(l, more)) && Has(lines[3], more) && !Has(lines[3], label),
                $"(d) four camps before one town made {lines.Length} lines ('{string.Join(" / ", lines)}'), expected three camps and '{more}'");
            foreach (WorldParty x in bands) x.Disband();
            int hours = Sieges.WindowTicks(sT) / GenDate.TicksPerHour;
            string afresh = "LW_SiegeState_ChangedCamp".Translate(label.Named("TOWN"), hours.Named("HOURS")).Resolve();
            // (a) The town changed hands to another enemy of the band while the colony holds its map, past the old deadline: nothing storms when the map is gone, a fresh camp begins.
            // Every part turns the town over to B2 under a relation the case needs; each flip is proved first, so a phrase read under a relation the fixture could
            // not make is a loud skip and a camp a proved peace did not call off stays a failure of the product.
            if (!PairRelation(hEnemy, sB2, hostile: true, $"siege {c}: (a)")) return;
            WorldParty b = Camped(200f);
            if (!SiegeCamped($"siege {c} (a)", b)) return;
            Caravan car = CaravanAt(b.Tile);
            int now = Find.TickManager.TicksGame;
            Sieges.TestBusyTownId = town.ID;
            town.SetFaction(sB2);
            b.siegeUntilTick = now - 1;
            StateSurfaces(c, "a", b, SiegeState.Changed, car, gizmo: true);
            string phrase = Sieges.StatePhrase(b, now);
            SExpect(c, Has(phrase, afresh) && Has(phrase, "LW_SiegeState_ChangedWait".Translate(label.Named("TOWN"), (Mathf.RoundToInt(Tuning.T.siegeMaxWaitHours * GenDate.TicksPerHour) - 1).ToStringTicksToPeriod().Named("GIVEUP")).Resolve()),
                $"(a) the phrase '{phrase}' must say that {label} changed hands, that the band camps afresh for {hours} hours once the map is free, and when it gives up");
            SExpect(c, !Has(phrase, "storms") && !Has(phrase, "overdue"), $"(a) the phrase '{phrase}' still speaks of a storm or an overdue camp");
            SExpect(c, Sieges.StormTick(b, now) == -1, $"(a) a camp whose town changed hands storms at {Sieges.StormTick(b, now)}, expected no storm");
            List<Matter> rows = SiegeRowsOf(now, b);
            // The camp still belongs to the old owner until the siege restarts (WorldParty.PublicGoal): its row is gone while the town lies with the new owner.
            SExpect(c, rows.Count == 0, $"(a) the transition: {rows.Count} rows, state {(rows.Count > 0 ? rows[0].siege.ToString() : "-")}, expected none while the camp still belongs to the old owner");
            int notices = Sieges.StatOverdueNotices;
            Sieges.Step(b, now);
            Sieges.Step(b, now);
            SExpect(c, Battles() == battles && b.Besieging && b.siegeFactionId == owner.loadID, "(a) the camp changed or stormed while the map was held (Step's outcome is not this case's to change)");
            SExpect(c, Sieges.StatOverdueNotices == notices, $"(a) {Sieges.StatOverdueNotices - notices} overdue notices for a camp that will not storm (its town changed hands)");
            Sieges.TestBusyTownId = -1;
            Sieges.Step(b, now);
            int fresh = Find.TickManager.TicksGame;
            SExpect(c, Battles() == battles && b.Besieging && b.siegeFactionId == sB2.loadID && b.siegeUntilTick == fresh + hours * GenDate.TicksPerHour,
                $"(a) when the map was gone the band did not camp afresh against the new owner for {hours} hours (camped {b.Besieging}, faction {b.siegeFactionId}, until {b.siegeUntilTick - fresh}, battles {Battles() - battles})");
            rows = SiegeRowsOf(now, b);
            SExpect(c, rows.Count == 1 && rows[0].siege == SiegeState.Camped, $"(a) after the reset the row: {rows.Count} rows, state {(rows.Count > 0 ? rows[0].siege.ToString() : "-")}, expected the camp listed again against its new owner");
            // (b) The town changed hands to a faction the band is at peace with: the phrase says the camp is called off, and it is, at the next step, map or no map.
            town.SetFaction(owner);
            if (PairRelation(hEnemy, sB2, hostile: false, $"siege {c}: (b)"))
            {
                WorldParty p = Camped(200f);
                if (!SiegeCamped($"siege {c} (b)", p)) Sieges.TestBusyTownId = -1;
                else
                {
                Sieges.TestBusyTownId = town.ID;
                town.SetFaction(sB2);
                now = Find.TickManager.TicksGame;
                p.siegeUntilTick = now - 1;
                string off = "LW_SiegeState_ChangedOff".Translate(label.Named("TOWN")).Resolve();
                string stood = $"({hEnemy.Name} hostile to {sB2.Name} {hEnemy.HostileTo(sB2)}, goodwill {hEnemy.GoodwillWith(sB2)}, kind {hEnemy.RelationWith(sB2).kind}, town owner {town.Faction?.Name})";
                SExpect(c, Sieges.StateOf(p, now) == SiegeState.Changed && Has(Sieges.StatePhrase(p, now), off), $"(b) the state is {Sieges.StateOf(p, now)}, the phrase '{Sieges.StatePhrase(p, now)}': a camp before a town that went to the band's friend must say it is called off {stood}");
                SExpect(c, Has(Sieges.InspectLine(p), off) && Has(Sieges.TownLine(sT), off), $"(b) the inspect line or the town's line does not say the camp is called off {stood}");
                Sieges.Step(p, now);
                SExpect(c, Battles() == battles && !p.Besieging && p.phase == PartyPhase.Returning, $"(b) the camp the phrase called off did not end ({(p.Besieging ? "still camped" : "ended")}, phase {p.phase}, battles {Battles() - battles}) {stood}");
                }
            }
            // (c) A hamlet (no window to camp through) that changed hands to another enemy of the band: it does storm the moment the map is gone, and the phrase and the notice say so
            // even with the old deadline still ahead.
            Sieges.TestBusyTownId = -1;
            town.SetFaction(owner);
            if (!PairRelation(hEnemy, sB2, hostile: true, $"siege {c}: (c)")) return;
            WorldParty h = Camped(200f);
            if (!SiegeCamped($"siege {c} (c)", h)) return;
            Sieges.TestBusyTownId = town.ID;
            town.SetFaction(sB2);
            sT.population = 20f;
            now = Find.TickManager.TicksGame;
            h.siegeUntilTick = now + GenDate.TicksPerHour;
            StateSurfaces(c, "c", h, SiegeState.Overdue, car, gizmo: true);
            SExpect(c, Has(Sieges.StatePhrase(h, now), "LW_SiegeState_Overdue".Translate(label.Named("TOWN"), (Mathf.RoundToInt(Tuning.T.siegeMaxWaitHours * GenDate.TicksPerHour) + GenDate.TicksPerHour).ToStringTicksToPeriod().Named("GIVEUP")).Resolve()),
                $"(c) the phrase '{Sieges.StatePhrase(h, now)}' must be the overdue one (storms the moment the colony leaves) with the give-up time from the old deadline");
            notices = Sieges.StatOverdueNotices;
            Sieges.Step(h, now);
            SExpect(c, Sieges.StatOverdueNotices == notices + 1 && h.Besieging && Battles() == battles, $"(c) {Sieges.StatOverdueNotices - notices} notices for a camp that storms when the map is gone (expected 1), camped {h.Besieging}");
            Sieges.TestBusyTownId = -1;
            SExpect(c, Sieges.StateOf(h, now) == SiegeState.Camped && Sieges.StormTick(h, now) == now, $"(c) with the map gone the state is {Sieges.StateOf(h, now)} and the storm at {Sieges.StormTick(h, now) - now} ticks, expected camped and now (its first step storms)");
            Sieges.Step(h, now);
            SExpect(c, Battles() == battles + 1 && !h.Besieging, $"(c) the hamlet that changed hands did not storm at its first step with the map gone ({Battles() - battles} battles)");
        }
    }
}
