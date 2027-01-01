using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>Reliefs of one war's (or one attacker-defender pair's) sieges the colony was credited for: the cap on thanks (see <see cref="Sieges.Credit"/>).</summary>
    public class SiegeCredit : IExposable
    {
        public int schemaVersion = 1, warId = -1, attackerId = -1, defenderId = -1, count, lastTick;

        public void ExposeData()
        {
            Scribe_Values.Look(ref schemaVersion, "schema", 1);
            Scribe_Values.Look(ref warId, "war", -1);
            Scribe_Values.Look(ref attackerId, "attacker", -1);
            Scribe_Values.Look(ref defenderId, "defender", -1);
            Scribe_Values.Look(ref count, "count");
            Scribe_Values.Look(ref lastTick, "last");
        }
    }

    /// <summary>
    /// The gizmos of a colony caravan on or next to a besieging camp (<see cref="Sieges.ReliefGizmos"/>), at a bandit camp (<see cref="Camps.AttackGizmos"/>) and at a town attacked by animals
    /// (<see cref="HelpMaps.Gizmos"/>). Saves nothing.
    /// </summary>
    public class CompSiegeRelief : WorldObjectComp
    {
        public override IEnumerable<Gizmo> GetGizmos() => SiegeCompInjector.Ready(parent?.def) ? Sieges.ReliefGizmos(parent as Caravan).Concat(Camps.AttackGizmos(parent as Caravan)).Concat(HelpMaps.Gizmos(parent as Caravan)) : Array.Empty<Gizmo>();
    }

    /// <summary>Adds <see cref="CompSiegeRelief"/> to every Caravan-class world object def.</summary>
    public static class SiegeCompInjector
    {
        internal static readonly WorldCompSetup Setup = new(typeof(Caravan), typeof(CompSiegeRelief));
        internal static bool Ready(WorldObjectDef def) => Setup.Ready(def) && Tuning.T != null;
        public static void Inject() => Setup.Inject(DefDatabase<WorldObjectDef>.AllDefsListForReading);
    }

    /// <summary>What a war band is doing about a town, in the words the player reads (see <see cref="Sieges.StateOf"/>). Never saved.</summary>
    public enum SiegeState : byte { None, Marching, Camped, Waiting, Overdue, Fighting, Changed }

    /// <summary>
    /// War bands that reach a village or bigger camp before its walls for a day or two (the town's food drains meanwhile) and storm them when the window
    /// ends, instead of fighting at once. The colony hears of a march on a friend's town, and a caravan of its own on or next to the camp can attack it
    /// (the interception's encounter map): a camp broken that way lifts the siege, and the saved town's faction remembers who did it. Live game time only:
    /// history makes no parties, so none of this runs there. Nothing here draws a random number.
    /// </summary>
    public static class Sieges
    {
        /// <summary>Test counters, never reset.</summary>
        public static int StatBegun, StatResolved, StatAbandoned, StatReliefs, StatBroken, StatHeld, StatNoCredit,
                          StatAlerts, StatAlertsSuppressed, StatCampMessages, StatAlertsShort, StatOverdueNotices;
        /// <summary>Tests: the text of the last march alert, whether it was the one-line form, and the text of the last overdue notice.</summary>
        internal static string LastAlertText;
        internal static bool LastAlertShort;
        internal static string LastNoticeText;
        /// <summary>Tests: this town counts as having a map.</summary>
        internal static int TestBusyTownId = -1;
        /// <summary>Tests: as if a long event were queued.</summary>
        internal static bool TestEventPending;

        public static bool Active => LivingWorldMod.Settings.sieges && Tuning.T != null;

        /// <summary>Once one relief has queued its encounter, nothing else can start until it has run.</summary>
        internal static bool ReliefBlocked => LongEventHandler.AnyEventNowOrWaiting || TestEventPending;

        private static readonly Dictionary<int, int> alertLast = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> campLast = new Dictionary<int, int>();
        /// <summary>Bands the colony was told are overdue (once per band per load).</summary>
        private static readonly HashSet<int> overdueNoticed = new HashSet<int>();
        /// <summary>A storm is under way (<see cref="End"/> with no new siege allowed): the arrival code may not begin another siege.</summary>
        private static bool resolving;
        private static readonly List<PlanetTile> neighbours = new List<PlanetTile>();

        // ---- Windows ---------------------------------------------------------------------------------------------

        /// <summary>How long a band camps before this town (0: no siege here, the setting is off or the town is below the smallest tier).</summary>
        public static int WindowTicks(CompSettlementLife town)
        {
            if (!Active || town == null) return 0;
            LivingWorldTuningDef t = Tuning.T;
            int order = town.Tier.order;
            if (order < t.siegeMinTier) return 0;
            return Mathf.RoundToInt((t.siegeBaseHours + t.siegeHoursPerTier * (order - t.siegeMinTier)) * GenDate.TicksPerHour);
        }

        /// <summary>As <see cref="WindowTicks(CompSettlementLife)"/>; 0 also for a band the colony hired (the contract's arrival keeps its own path).</summary>
        public static int WindowTicks(WorldParty band, CompSettlementLife town) => HiredBands.ContractOf(band) != null ? 0 : WindowTicks(town);

        private static int CampHours(int ticks) => Mathf.CeilToInt(ticks / (float)GenDate.TicksPerHour);

        // ---- March alerts ----------------------------------------------------------------------------------------

        /// <summary>A band was launched against a town (a battle with no room for a band is fought at once and never gets here): a friend's or followed town gets a message.</summary>
        public static void Notify_Marching(WorldParty band, CompSettlementLife target)
        {
            if (!Active || SimClock.InHistory || band == null || target == null || band.Destroyed) return;
            try
            {
                Marching(band, target);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("siege alert: " + e, 0x4c570b02);
            }
        }

        private static void Marching(WorldParty band, CompSettlementLife target)
        {
            Settlement town = target.Settlement;
            string reason = AlertReason(town, band.Faction);
            if (reason == null) return;
            int now = Find.TickManager.TicksGame;
            if (GapHolds(alertLast, town.ID, now))
            {
                StatAlertsSuppressed++;
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!AlertLeft(comp, GenDate.DaysPassed))
            {
                StatAlertsSuppressed++;
                return;
            }
            comp.alertsToday++;
            alertLast[town.ID] = now;
            int window = WindowTicks(band, target);
            int stormIn = Mathf.Max(band.TicksToArrive() + window, TownThreats.HeldUntil(town) - now);
            CaravanEta.Estimate e = CaravanEta.FromHome(town.Tile);
            bool inTime = e.Valid && e.reachable && CaravanEta.InTime(e.ticks, stormIn);
            bool followed = reason == "LW_SiegeAlert_Followed";
            StatAlerts++;
            if (e.Valid && !inTime && !followed)
            {
                // A friend's town no caravan could reach in time: one line, no alarm (the march stays on the Region page).
                TaggedString one = e.reachable
                    ? "LW_SiegeAlert_Short".Translate(band.Faction.Name.Named("FACTION"), town.Label.Named("TOWN"), DefenderName(town).Named("DEFENDER"), e.home.Parent.Label.Named("COLONY"))
                    : "LW_SiegeAlert_ShortNoWay".Translate(band.Faction.Name.Named("FACTION"), town.Label.Named("TOWN"), DefenderName(town).Named("DEFENDER"));
                LastAlertText = one.Resolve();
                LastAlertShort = true;
                StatAlertsShort++;
                SendAlert(one, MessageTypeDefOf.NeutralEvent);
                return;
            }
            TaggedString text = "LW_SiegeAlert".Translate(band.Faction.Name.Named("FACTION"), BandSize.Word(band.strength).Named("STRENGTH"), town.Label.Named("TOWN"),
                reason.Translate(town.Faction.Name.Named("DEFENDER")).Named("REASON"), band.TicksToArrive().ToStringTicksToPeriod().Named("ETA"));
            int wait = stormIn - band.TicksToArrive(); // the camp's window, or longer when a threat holds the town
            if (wait > 0) text += "LW_SiegeAlert_Window".Translate(CampHours(wait).Named("HOURS"));
            text += Riders.AlertClause(band);
            text += CaravanClause(e, stormIn);
            LastAlertText = text.Resolve();
            LastAlertShort = false;
            SendAlert(text, MessageTypeDefOf.ThreatSmall);

            void SendAlert(TaggedString body, MessageTypeDef type)
            {
                var message = new Message(body, type, new LookTargets(band));
                MessageLines.Send(message, historical: inTime); // kept in the history only while the colony could still act on it
                if (Messages.IsLive(message)) band.DiscloseMarch(town);
            }
        }

        /// <summary>The sentence on whether a caravan of the colony could come in time for a storm in <paramref name="stormIn"/> ticks (empty when the colony has no home to send one from).</summary>
        private static TaggedString CaravanClause(CaravanEta.Estimate e, int stormIn)
        {
            if (!e.Valid) return "";
            if (!e.reachable) return "LW_SiegeAlert_NoWay".Translate();
            string colony = e.home.Parent.Label, caravan = e.ticks.ToStringTicksToPeriod(allowSeconds: false);
            if (CaravanEta.InTime(e.ticks, stormIn)) return "LW_SiegeAlert_Caravan".Translate(colony.Named("COLONY"), caravan.Named("CARAVAN"));
            return "LW_SiegeAlert_TooFar".Translate(colony.Named("COLONY"), caravan.Named("CARAVAN"), stormIn.ToStringTicksToPeriod(allowSeconds: false).Named("STORM"));
        }

        /// <summary>The key of why the colony hears of a march of this faction's band on this town, or null (side-effect free).</summary>
        internal static string AlertReason(Settlement town, Faction bandFaction) => Active ? Reason(town, bandFaction) : null;

        /// <summary><see cref="AlertReason"/> without the setting: what the Region page and the overdue notice ask (a camp outlives the setting).</summary>
        private static string Reason(Settlement town, Faction bandFaction)
        {
            if (Tuning.T == null || SimClock.InHistory || town == null || bandFaction == null || !bandFaction.HostileTo(Faction.OfPlayer)) return null;
            Faction d = town.Faction;
            if (d == null || d.IsPlayer || d.HostileTo(Faction.OfPlayer)) return null;
            if (Tributaries.HeldFor(town) != null) return null; // A5's threat letter covers the march
            return TownReason(town);
        }

        /// <summary>
        /// The town's part of why the colony hears of what happens there: followed, or a friend's town near its home. For threats (<see cref="ThreatNews.Reason"/>) near any
        /// of its homes. The callers leave out held and hostile towns.
        /// </summary>
        internal static string TownReason(Settlement town, bool anyHome = false)
        {
            Faction d = town.Faction;
            if (Follows.Is(FollowKind.Town, town.ID) || Follows.Is(FollowKind.Faction, d.loadID)) return "LW_SiegeAlert_Followed";
            if (d.PlayerRelationKind != FactionRelationKind.Ally && !(d.HasGoodwill && d.PlayerGoodwill >= Tuning.T.siegeAlertMinGoodwill)) return null;
            if (anyHome) return TownThreats.NearColony(town.Tile) ? "LW_SiegeAlert_Friend" : null;
            Map home = Neighbourhood.Home;
            if (home == null || !home.Tile.Valid || home.Tile.Layer != town.Tile.Layer) return null;
            return Find.WorldGrid.ApproxDistanceInTiles(home.Tile, town.Tile) <= Tuning.T.siegeAlertRange ? "LW_SiegeAlert_Friend" : null;
        }

        /// <summary>The colony hears of a camp (or the end of one) before this town: a friend's or followed town, or a held one.</summary>
        internal static bool CampRelevant(Settlement town, WorldParty band) =>
            Active && !SimClock.InHistory && town != null && band != null && band.Faction?.HostileTo(Faction.OfPlayer) == true
            && (AlertReason(town, band.Faction) != null || Tributaries.HeldFor(town) != null);

        /// <summary>
        /// The colony has a reason to be told of this band before this town, whatever the setting says: it is held by the colony and the band is hostile to
        /// its faction, or the band is hostile to the colony and the town is a friend's or followed (<see cref="CampRelevant"/> without the setting). Read-only.
        /// </summary>
        internal static bool Relevant(Settlement town, WorldParty band)
        {
            if (SimClock.InHistory || town == null || band == null || band.Faction == null) return false;
            if (Tributaries.HeldFor(town) != null) return town.Faction != null && band.Faction.HostileTo(town.Faction);
            return Reason(town, band.Faction) != null;
        }

        private static bool GapHolds(Dictionary<int, int> last, int townId, int now) =>
            last.TryGetValue(townId, out int at) && now - at < Mathf.RoundToInt(Tuning.T.siegeAlertGapHours * GenDate.TicksPerHour);

        /// <summary>The day's alerts are not used up yet; a new day starts its count. Kept in the save, so that a reload gives no second set.</summary>
        private static bool AlertLeft(LivingWorldComponent comp, int day)
        {
            if (comp.alertDay != day)
            {
                comp.alertDay = day;
                comp.alertsToday = 0;
            }
            return comp.alertsToday < Tuning.T.siegeAlertMaxPerDay;
        }

        /// <summary>A bandit camp message takes a slot of the day's alerts: at most one camp message a day, and none past the day's cap (<see cref="LivingWorldTuningDef.siegeAlertMaxPerDay"/>) shared with the march alerts.</summary>
        internal static bool TakeCampMessageSlot(int day)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!AlertLeft(comp, day) || comp.campMessageDay == day) return false;
            comp.campMessageDay = day;
            comp.alertsToday++;
            return true;
        }

        /// <summary>The letter of a threat to a town takes a slot of the day's alerts: at most one such letter a day, and none past the day's cap. The day's camp message keeps its own.</summary>
        internal static bool TakeThreatLetterSlot(int day)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!AlertLeft(comp, day) || comp.threatLetterDay == day) return false;
            comp.threatLetterDay = day;
            comp.alertsToday++;
            return true;
        }

        // ---- The window ------------------------------------------------------------------------------------------

        /// <summary>
        /// The war band reached its town: it camps before the walls (true) instead of fighting at once (false: the old path, with no window here, in history, hired,
        /// already camped, or a storm under way). While animals, insects or mechanoids fight at the town, every band camps (<see cref="TownThreats.HoldsBattle"/>).
        /// </summary>
        internal static bool TryBegin(WorldParty band, Settlement town, CompSettlementLife life)
        {
            if (resolving || band.Besieging || SimClock.InHistory) return false;
            int window = WindowTicks(band, life);
            bool held = TownThreats.HoldsBattle(town);
            if (window <= 0 && !held) return false;
            int now = Find.TickManager.TicksGame;
            int stormIn = Mathf.Max(window, TownThreats.HeldUntil(town) - now);
            band.siegeUntilTick = now + window;
            band.siegeFactionId = town.Faction.loadID;
            band.siegeDrainTick = now;
            band.siegeEngagedTick = -1;
            band.Tile = CampTile(town, band.Tile == town.Tile ? band.CameFrom : band.Tile);
            StatBegun++;
            Abroad.Notify_Threat(band, life); // a colonist from the town may ask to go and defend it
            SyncThreatLetters(band, now + stormIn);
            if (window > 0 && CampRelevant(town, band))
            {
                if (GapHolds(campLast, town.ID, now)) StatAlertsSuppressed++;
                else
                {
                    campLast[town.ID] = now;
                    StatCampMessages++;
                    TaggedString camp = "LW_SiegeCamp".Translate(band.Faction.Name.Named("FACTION"), BandSize.Word(band.strength).Named("STRENGTH"), town.Label.Named("TOWN"),
                        stormIn.ToStringTicksToPeriod().Named("ETA"));
                    camp += CaravanClause(CaravanEta.FromHome(town.Tile), stormIn);
                    MessageLines.Send(camp, new LookTargets(band), MessageTypeDefOf.ThreatSmall, historical: false);
                }
            }
            return true;
        }

        /// <summary>
        /// Where a band camps before a town: the tile it came from when that is a neighbour of the town, else the neighbour with the lowest tile id; the town's own tile
        /// when no neighbour qualifies. A neighbour, because vanilla makes no encounter map on a settlement's tile. Pure: no random numbers.
        /// </summary>
        internal static PlanetTile CampTile(Settlement town, PlanetTile cameFrom)
        {
            PlanetLayer layer = town.Tile.Layer;
            if (cameFrom.Valid && cameFrom.Layer == layer && layer.IsNeighbor(cameFrom, town.Tile) && CampOk(cameFrom, layer)) return cameFrom;
            neighbours.Clear();
            layer.GetTileNeighbors(town.Tile, neighbours);
            int best = -1;
            for (int i = 0; i < neighbours.Count; i++)
            {
                PlanetTile n = new PlanetTile(neighbours[i].tileId, layer);
                if ((best < 0 || n.tileId < best) && CampOk(n, layer)) best = n.tileId;
            }
            return best >= 0 ? new PlanetTile(best, layer) : town.Tile;
        }

        internal static bool CampOk(PlanetTile t, PlanetLayer layer)
        {
            if (!t.Valid || t.Layer != layer) return false;
            Tile tile = t.Tile;
            return Territory.Passable(tile) && !tile.WaterCovered && CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(t);
        }

        internal static bool MapBusy(Settlement town) => town.HasMap || town.ID == TestBusyTownId;

        // ---- Under siege -----------------------------------------------------------------------------------------

        /// <summary>
        /// A camped band's tick. Only this ends a siege. No exit that can reach <see cref="Battle.Resolve"/> runs while the town has a map.
        /// </summary>
        internal static void Step(WorldParty band, int now)
        {
            if (band.phase != PartyPhase.Outbound)
            {
                ClearSiege(band); // something outside turned the band back: it walks home, it does not storm
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (Tuning.T == null || LWDefOf.LW_Food == null)
            {
                // A live map battle still owns the survivors. EndRelief releases them when its lord leaves.
                if (band.siegeEngagedTick >= 0 && comp.contexts.Exists(c => c?.partyId == band.ID && c.defendedTownId >= 0
                    && Find.Maps.Exists(m => m.lordManager.lords.Exists(l => l.loadID == c.lordId)))) return;
                ClearSiege(band);
                band.TurnBack();
                return;
            }
            if (band.siegeEngagedTick >= 0)
            {
                if (HasReliefContext(comp, band) || now - band.siegeEngagedTick < Tuning.T.siegeEngagedTimeoutTicks)
                {
                    SyncThreatLetters(band, now + GenDate.TicksPerHour); // the storm waits for the fight: payment stays open (EndRelief syncs to the resumed deadline)
                    return;
                }
                Disengage(band, now); // the long event or the lord never came
            }
            if (PartyWorker_WarBand.RetireDefeated(band))
            {
                ClearSiege(band);
                band.Disband();
                return;
            }
            Settlement ts = band.Destination as Settlement;
            CompSettlementLife life = ts?.GetComponent<CompSettlementLife>();
            // No battle is possible: exactly the arrival code's own guards before Resolve (it reinforces or calls off). A hired band fights at a shut town too, so it waits like any other.
            if (ts == null || !ts.Spawned || band.Faction == null || ts.Faction == null || ts.Faction == band.Faction || !band.Faction.HostileTo(ts.Faction)
                || life == null || !life.Active || Sickness.Shut(life) && HiredBands.ContractOf(band) == null)
            {
                End(band, allowNewSiege: false);
                return;
            }
            bool held = TownThreats.HoldsBattle(ts);
            if (Active && !held && ts.Faction.loadID == band.siegeFactionId) Drain(band, life, now);
            else if (band.siegeDrainTick >= 0) band.siegeDrainTick = now; // switched off, or a threat fights there: the camp waits on the map, the time is not charged when sieges come back
            if (MapBusy(ts) || held)
            {
                // Whatever the setting and the owner: the storm waits for the map to go, or for the animals, insects or mechanoids at the town.
                if (now >= band.siegeUntilTick + Mathf.RoundToInt(Tuning.T.siegeMaxWaitHours * GenDate.TicksPerHour))
                {
                    ClearSiege(band);
                    StatAbandoned++;
                    if (HiredBands.ContractOf(band) is { } hire) HiredBands.CallOffOrVoid(band, hire, held ? "LW_Hire_Why_TargetThreat" : "LW_Hire_Why_TargetProtected");
                    if (CampRelevant(ts, band)) MessageLines.Send("LW_Siege_GaveUp".Translate(band.Faction.Name, ts.Label), new LookTargets(ts), MessageTypeDefOf.NeutralEvent);
                    band.TurnBack();
                }
                else
                {
                    SyncThreatLetters(band, now + GenDate.TicksPerHour);
                    if (!held) NoticeOverdue(band, ts, now);
                }
                return;
            }
            if (ts.Faction.loadID != band.siegeFactionId)
            {
                End(band, allowNewSiege: true);
                return;
            }
            if (!Active || now >= band.siegeUntilTick) End(band, allowNewSiege: false);
        }

        /// <summary>
        /// A camp is overdue (<see cref="SiegeState.Overdue"/>: it will storm the moment the colony's people leave the town's map): the colony hears of it once per band (the storm
        /// itself is unchanged). A camp whose town changed owner is not overdue in that sense (<see cref="SiegeState.Changed"/>) and is not told. Writes nothing but the set of bands told.
        /// </summary>
        private static void NoticeOverdue(WorldParty band, Settlement town, int now)
        {
            if (overdueNoticed.Contains(band.ID) || StateOf(band, now) != SiegeState.Overdue || !Relevant(town, band)) return;
            overdueNoticed.Add(band.ID);
            string text = "LW_Siege_OverdueNotice".Translate(band.Faction.Name.Named("FACTION"), BandSize.Word(band.strength).Named("STRENGTH"), CampPlace(band).Named("PLACE"),
                StatePhrase(band, now).StripTags().Named("STATE")).Resolve();
            LastNoticeText = text;
            StatOverdueNotices++;
            MessageLines.Send(text, new LookTargets(band), MessageTypeDefOf.ThreatSmall);
        }

        private static bool HasReliefContext(LivingWorldComponent comp, WorldParty band)
        {
            List<IncidentContext> list = comp?.contexts;
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
                if (list[i].partyId == band.ID && list[i].defendedTownId >= 0) return true;
            return false;
        }

        /// <summary>
        /// The band storms (or is called off, or reinforces) through the arrival code, unchanged: it re-checks everything and reaches the same
        /// <see cref="Battle.Resolve"/> call as an arrival without a window. With <paramref name="allowNewSiege"/> a town that changed hands to another enemy of the band gets a fresh siege.
        /// </summary>
        private static void End(WorldParty band, bool allowNewSiege)
        {
            ClearSiege(band);
            resolving = !allowNewSiege;
            try
            {
                if (band.kind.Worker.ArrivedAtDestination(band)) band.Disband();
            }
            finally
            {
                resolving = false;
            }
            StatResolved++;
        }

        internal static void ClearSiege(WorldParty band)
        {
            band.siegeUntilTick = band.siegeFactionId = band.siegeDrainTick = band.siegeEngagedTick = -1;
        }

        /// <summary>The colony's attack on the camp is over: the drain clock moves past the fight (the town's food is not charged for it afterwards).</summary>
        internal static void Disengage(WorldParty band, int now)
        {
            if (band.siegeEngagedTick >= 0 && band.siegeDrainTick >= 0) band.siegeDrainTick = Mathf.Min(now, band.siegeDrainTick + (now - band.siegeEngagedTick));
            band.siegeEngagedTick = -1;
        }

        /// <summary>The camp eats into the town's food: its share per day, for the time since the last charge (each camped band on its own clock).</summary>
        private static void Drain(WorldParty band, CompSettlementLife life, int now)
        {
            if (band.siegeDrainTick < 0) band.siegeDrainTick = now;
            int dt = now - band.siegeDrainTick;
            if (dt < GenDate.TicksPerHour) return;
            int food = LWDefOf.LW_Food.index;
            if (life.stock != null && food >= 0 && food < life.stock.Length) life.stock[food] *= Mathf.Pow(1f - Tuning.T.siegeFoodDrainPerDay, dt / (float)GenDate.TicksPerDay);
            band.siegeDrainTick = now;
        }

        /// <summary>The unanswered threat letters of this band last until the tick it really storms, so the colony can pay for defenders until then.</summary>
        internal static void SyncThreatLetters(WorldParty band, int untilTick)
        {
            List<Letter> letters = Find.LetterStack.LettersListForReading;
            for (int i = 0; i < letters.Count; i++)
                if (letters[i] is ChoiceLetter_TributaryThreat t && t.bandId == band.ID && !t.answered && t.TimeoutActive && t.disappearAtTick < untilTick)
                    t.disappearAtTick = untilTick;
        }

        // ---- Attacking the camp ----------------------------------------------------------------------------------

        internal static IEnumerable<Gizmo> ReliefGizmos(Caravan caravan)
        {
            if (!Active || caravan == null || !caravan.IsPlayerControlled || !caravan.Spawned) yield break;
            int count = CountCamps(caravan);
            for (int k = 0; k < count; k++)
            {
                WorldParty band = NthCamp(caravan, k); // a scan each, so no buffer is held across the yields
                if (band == null || band.Destination is not Settlement town || band.Faction == null) continue;
                string strength = BandSize.Word(band.strength);
                TaggedString desc = "LW_Siege_GizmoDesc".Translate(band.Faction.Name.Named("FACTION"), strength.Named("STRENGTH"), town.Label.Named("TOWN"), CampPlace(band).Named("PLACE"),
                    StatePhrase(band, Find.TickManager.TicksGame).StripTags().Named("STATE"), BandSize.Share(BrokenLine(band.strength), band.strength).Named("LINE"));
                if (Creditable(band, town)) desc += "\n\n" + (CreditUsedUp(band, town) ? "LW_Siege_GizmoNoCredit" : "LW_Siege_GizmoCredit").Translate(DefenderName(town).Named("DEFENDER"));
                WorldParty b = band;
                var cmd = new Command_Action
                {
                    defaultLabel = count == 1 ? "LW_Siege_Gizmo".Translate(town.Label) : "LW_Siege_GizmoOf".Translate(town.Label, band.Faction.Name, strength),
                    defaultDesc = desc,
                    icon = Settlement.AttackCommand,
                    groupable = false,
                    action = () => StartRelief(caravan, b),
                };
                string why = CannotRelieve(caravan, band);
                if (why != null) cmd.Disable(why);
                yield return cmd;
            }
        }

        private static string DefenderName(Settlement town) => town.Faction?.Name ?? "?";

        /// <summary>How many camps this caravan can see.</summary>
        private static int CountCamps(Caravan caravan)
        {
            int n = 0;
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty band = WorldParty.All[i];
                if (band.Besieging && !band.Destroyed && Near(caravan, band)) n++;
            }
            return n;
        }

        /// <summary>The camp this caravan can see that comes <paramref name="k"/>th in <see cref="WorldParty.All"/> order.</summary>
        private static WorldParty NthCamp(Caravan caravan, int k)
        {
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty band = WorldParty.All[i];
                if (band.Besieging && !band.Destroyed && Near(caravan, band) && k-- == 0) return band;
            }
            return null;
        }

        /// <summary>The caravan is on the camp or next to it (or the town): a hostile camp before a spawned town, on the caravan's layer.</summary>
        internal static bool Near(Caravan caravan, WorldParty band)
        {
            if (band.Faction?.HostileTo(Faction.OfPlayer) != true || band.Destination is not Settlement town || !town.Spawned) return false;
            PlanetLayer layer = caravan.Tile.Layer;
            if (layer != band.Tile.Layer || layer != town.Tile.Layer) return false;
            return layer.IsNeighborOrSame(caravan.Tile, band.Tile) || layer.IsNeighborOrSame(caravan.Tile, town.Tile);
        }

        /// <summary>Why this caravan cannot attack the camp now (null: it can).</summary>
        internal static string CannotRelieve(Caravan caravan, WorldParty band)
        {
            if (ReliefBlocked) return "LW_Siege_Busy".Translate().Resolve();
            if (band.siegeEngagedTick >= 0) return "LW_Siege_Engaged".Translate().Resolve();
            if (band.Destination is Settlement helped && HelpMaps.Protects(helped)) return "LW_Siege_HelpMap".Translate(helped.Label.Named("TOWN")).Resolve();
            if (Camps.EngagedNear(caravan)) return "LW_Camp_Engaged".Translate().Resolve(); // one fight per tile
            if (!CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(caravan.Tile))
                return (band.Destination is { } town && caravan.Tile == town.Tile ? "LW_Siege_InsideWalls" : "LW_Siege_NoField").Translate(CampPlace(band)).Resolve();
            List<Pawn> pawns = caravan.PawnsListForReading;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (caravan.IsOwner(p) && p.RaceProps.Humanlike && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent)) return null;
            }
            return "LW_Siege_NoFighters".Translate().Resolve();
        }

        /// <summary>The share of a band's strength the colony must leave standing for the camp to hold: below it (or this minimum) the siege is broken.</summary>
        internal static float BrokenLine(float before) => Mathf.Max(Tuning.T.siegeBrokenMin, Tuning.T.siegeBrokenShare * before);

        /// <summary>Broken: in panic flight, or fewer left than the line (the share's float noise, a thousandth of a point, does not tip it).</summary>
        internal static bool Broken(float before, float remaining, bool routed) => routed || remaining < BrokenLine(before) - 0.001f;

        /// <summary>The colony's caravan falls on the camp (the interception's encounter, with the band left standing). False: refused or nobody to meet.</summary>
        internal static bool StartRelief(Caravan caravan, WorldParty band)
        {
            if (!Active || caravan == null || band == null || band.Destroyed || !band.Besieging || band.Destination is not Settlement town || !caravan.Spawned || !Near(caravan, band))
            {
                if (Testing.AutoTest.Active) LWLog.Message($"[siege] relief refused: active {Active}, caravan {caravan != null && caravan.Spawned}, band {band?.Label} camped {band?.Besieging} near {caravan != null && band != null && Near(caravan, band)}");
                return false;
            }
            string why = CannotRelieve(caravan, band);
            if (why != null)
            {
                MessageLines.Send(why, MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            if (Interception.Encounter(band, caravan, relieved: town)) return true;
            if (Testing.AutoTest.Active) LWLog.Message($"[siege] relief of {band.Label}: no group could be made to meet the caravan");
            MessageLines.Send("LW_Siege_NoBattle".Translate(town.Label), MessageTypeDefOf.RejectInput, historical: false);
            return false;
        }

        // ---- The fight's end -------------------------------------------------------------------------------------

        /// <summary>The relief's lord is gone (called from <see cref="Bridge.Notify_LordRemoved"/>, once: the context is removed first).</summary>
        public static void Notify_ReliefEnded(IncidentContext ctx, Lord lord)
        {
            try
            {
                WorldParty band = null;
                for (int i = 0; i < WorldParty.All.Count; i++)
                    if (WorldParty.All[i].ID == ctx.partyId)
                    {
                        band = WorldParty.All[i];
                        break;
                    }
                float held = 0f;
                foreach (Pawn p in lord.ownedPawns)
                    if (!p.Dead) held += p.kindDef?.combatPower ?? 40f; // the pawns standing when the map closed (after teardown nobody is spawned)
                bool routed = lord.CurLordToil is LordToil_PanicFlee;
                Map map = lord.Map;
                var colonists = new List<Pawn>();
                if (map != null) colonists.AddRange(map.mapPawns.FreeColonistsSpawned);
                if (colonists.Count == 0 && map != null && map.Tile.Valid)
                    foreach (Caravan c in Find.WorldObjects.Caravans)
                    {
                        if (!c.IsPlayerControlled || c.Tile != map.Tile) continue;
                        foreach (Pawn p in c.PawnsListForReading)
                            if (p.IsFreeColonist) colonists.Add(p);
                    }
                EndRelief(band, ctx, held, colonists, routed);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("siege relief end: " + e, 0x4c570b03);
            }
        }

        /// <summary>
        /// What is left of the camp after the colony's attack, and what follows: broken, the band goes home with what is left and the colony is thanked (capped);
        /// otherwise the siege goes on with the survivors.
        /// </summary>
        internal static void EndRelief(WorldParty band, IncidentContext ctx, float heldPower, List<Pawn> colonists, bool routed)
        {
            if (band == null || band.Destroyed)
            {
                if (Testing.AutoTest.Active) LWLog.Message($"[siege] relief ended with no band (party {ctx?.partyId})");
                return;
            }
            int now = Find.TickManager.TicksGame;
            Disengage(band, now);
            float before = band.strength;
            float gen = ctx.generatedPower;
            if (gen <= 0f)
            {
                if (Testing.AutoTest.Active) LWLog.Message($"[siege] relief of {band.Label}: the group's power was not measured, the siege goes on");
                return;
            }
            float remaining = before * Mathf.Clamp01((ctx.exitedPower + heldPower) / gen);
            band.strength = remaining;
            band.strengthPaid = Mathf.Min(band.strengthPaid, remaining); // a later call-off must not bring the dead back
            if (Tuning.T == null || LWDefOf.LW_Food == null)
            {
                ClearSiege(band);
                if (remaining < 5f) band.Disband();
                else if (band.phase == PartyPhase.Outbound) band.TurnBack();
                return;
            }
            Settlement town = band.Destination as Settlement;
            if (!Broken(before, remaining, routed))
            {
                if (!band.Besieging)
                {
                    if (Testing.AutoTest.Active) LWLog.Message($"[siege] relief of {band.Label}: the band left the camp during the fight, nothing held");
                    return;
                }
                band.siegeUntilTick = Mathf.Max(band.siegeUntilTick, now + Mathf.RoundToInt(Tuning.T.siegeResumeHours * GenDate.TicksPerHour));
                int storms = Mathf.Max(band.siegeUntilTick, HeldUntil(band));
                SyncThreatLetters(band, storms);
                StatHeld++;
                if (town != null && CampRelevant(town, band))
                    MessageLines.Send("LW_Siege_Holds".Translate(band.Faction.Name, town.Label, BandSize.Share(remaining, before),
                        Mathf.Max(0, storms - now).ToStringTicksToPeriod()), new LookTargets(town), MessageTypeDefOf.NeutralEvent);
                return;
            }
            StatBroken++;
            Credit(band, town, before, remaining, colonists);
            ClearSiege(band);
            if (remaining < 5f) band.Disband();
            else band.TurnBack();
        }

        // ---- Credit ----------------------------------------------------------------------------------------------

        /// <summary>The colony broke this siege: the saved town's faction thanks it, the world remembers, the people who fought have a deed. Capped per war.</summary>
        private static void Credit(WorldParty band, Settlement town, float before, float remaining, List<Pawn> colonists)
        {
            Faction attacker = band.Faction, defender = town?.Faction;
            string attackerName = attacker?.Name ?? "?", townLabel = town?.Label ?? "?";
            if (!Creditable(band, town))
            {
                MessageLines.Send("LW_Siege_BrokenQuiet".Translate(attackerName, townLabel), town != null ? new LookTargets(town) : LookTargets.Invalid, MessageTypeDefOf.NeutralEvent);
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            LivingWorldTuningDef t = Tuning.T;
            War war = Diplomacy.ActiveWar(comp, attacker, defender);
            SiegeCredit c = CreditFor(comp, attacker, defender, war, create: true);
            if (c.count >= t.siegeCreditsPerWar)
            {
                StatNoCredit++;
                MessageLines.Send("LW_Siege_BrokenNoCredit".Translate(attackerName, townLabel, defender.Name), new LookTargets(town), MessageTypeDefOf.NeutralEvent);
                return;
            }
            c.count++;
            c.lastTick = Find.TickManager.TicksGame;
            defender.TryAffectGoodwillWith(Faction.OfPlayer, t.siegeReliefGoodwill, canSendMessage: true, canSendHostilityLetter: false, reason: LWHistoryDefOf.LW_BrokeOurSiege, lookTarget: town);
            CompSettlementLife life = town.GetComponent<CompSettlementLife>();
            if (life != null && life.Active) life.fame = Mathf.Clamp01(life.fame + t.siegeReliefFame);
            war?.AddScore(defender.loadID, before - remaining + t.siegeReliefScoreBonus);
            ChronicleEventDef def = LWChronicleDefOf.LW_ColonyBrokeSiege;
            comp.chronicle.Record(def, def.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), townLabel.Named("SETTLEMENT"), attackerName.Named("ATTACKER"), defender.Name.Named("DEFENDER")).Resolve(),
                Faction.OfPlayer, attacker, town, involvesPlayer: true, silent: true, causeId: war?.chronicleId ?? -1);
            if (colonists != null)
                Legends.AddEvent(colonists, "LW_Deed_BrokeSiege".Translate(townLabel).Resolve());
            Find.LetterStack.ReceiveLetter("LW_SiegeBroken_Label".Translate(townLabel.Named("TOWN")),
                "LW_SiegeBroken_Text".Translate(attackerName.Named("ATTACKER"), townLabel.Named("TOWN"), BandSize.Share(remaining, before).Named("REMAINING"),
                    defender.Name.Named("DEFENDER")), LetterDefOf.PositiveEvent, new LookTargets(town), defender);
        }

        /// <summary>The town's owner would thank the colony for breaking this camp: still the one besieged and no enemy of the colony, and the band is one.</summary>
        private static bool Creditable(WorldParty band, Settlement town)
        {
            Faction attacker = band.Faction, defender = town?.Faction;
            return defender != null && !defender.IsPlayer && !defender.HostileTo(Faction.OfPlayer) && attacker != null && attacker.HostileTo(Faction.OfPlayer)
                && defender.loadID == band.siegeFactionId;
        }

        /// <summary>No more thanks for breaking a <see cref="Creditable"/> camp: the faction has thanked the colony as often as the cap allows in this war.</summary>
        private static bool CreditUsedUp(WorldParty band, Settlement town)
        {
            Faction attacker = band.Faction, defender = town.Faction;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            SiegeCredit c = CreditFor(comp, attacker, defender, Diplomacy.ActiveWar(comp, attacker, defender), create: false);
            return c != null && c.count >= Tuning.T.siegeCreditsPerWar;
        }

        /// <summary>The ledger entry of this war (by war id), or of this attacker and defender when there is no war record; made when asked.</summary>
        internal static SiegeCredit CreditFor(LivingWorldComponent comp, Faction attacker, Faction defender, War war, bool create)
        {
            if (comp == null || attacker == null || defender == null) return null;
            int w = war?.id ?? -1;
            List<SiegeCredit> list = comp.siegeCredits;
            for (int i = 0; i < list.Count; i++)
            {
                SiegeCredit c = list[i];
                if (w >= 0 ? c.warId == w : c.warId < 0 && c.attackerId == attacker.loadID && c.defenderId == defender.loadID) return c;
            }
            if (!create) return null;
            var made = new SiegeCredit { warId = w, attackerId = attacker.loadID, defenderId = defender.loadID };
            list.Add(made);
            return made;
        }

        /// <summary>Drops the entries of wars that are gone or over, and pair-keyed ones not touched for <see cref="LivingWorldTuningDef.siegeCreditWindowDays"/>.</summary>
        internal static void PruneCredits(LivingWorldComponent comp, int now)
        {
            List<SiegeCredit> list = comp.siegeCredits;
            long window = (long)Tuning.T.siegeCreditWindowDays * GenDate.TicksPerDay;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                SiegeCredit c = list[i];
                bool keep;
                if (c.warId >= 0)
                {
                    keep = false;
                    for (int j = 0; j < comp.wars.Count; j++)
                        if (comp.wars[j].id == c.warId)
                        {
                            keep = comp.wars[j].Active;
                            break;
                        }
                }
                else keep = now - c.lastTick <= window;
                if (!keep) list.RemoveAt(i);
            }
        }

        /// <summary>The daily step (game time only).</summary>
        public static void DailyCheck(LivingWorldComponent comp) => PruneCredits(comp, Find.TickManager.TicksGame);

        // ---- Player-facing lines ---------------------------------------------------------------------------------

        /// <summary>The inspect line of a camped band (null for any other).</summary>
        public static string InspectLine(WorldParty band)
        {
            if (band == null || !band.Besieging) return null;
            return "LW_Siege_Inspect".Translate(band.Destination is Settlement town ? town.Label : "?", StatePhrase(band, Find.TickManager.TicksGame).StripTags()).Resolve();
        }

        private const int TownLineMax = 3;

        /// <summary>
        /// The inspect lines of a town with camps before it (one per camped band in <see cref="WorldParty.All"/> order, at most three, then a count of the rest; null when
        /// none). Whatever the setting says: a camp outlives it. Formatting only.
        /// </summary>
        public static string TownLine(CompSettlementLife life)
        {
            if (life == null) return null;
            int now = Find.TickManager.TicksGame, shown = 0, more = 0;
            var sb = new System.Text.StringBuilder();
            foreach (WorldParty band in LivingWorldComponent.Instance?.PartiesFor(life.parent.ID, now) ?? WorldParty.All)
            {
                if (!band.Besieging || band.Destroyed || band.destinationId != life.parent.ID) continue;
                if (shown >= TownLineMax)
                {
                    more++;
                    continue;
                }
                if (shown++ > 0) sb.Append('\n');
                sb.Append("LW_Siege_TownLine".Translate(band.Faction?.Name ?? "?", BandSize.Word(band.strength), CampPlace(band), StatePhrase(band, now).StripTags()).Resolve());
            }
            if (shown == 0) return null;
            if (more > 0) sb.Append('\n').Append("LW_Region_MattersMore".Translate(more).Resolve());
            return sb.ToString();
        }

        // ---- Siege state words -----------------------------------------------------------------------------------

        /// <summary>What this band is doing about its town (see <see cref="SiegeState"/>): the one place that decides, for every line and row that tells the player.</summary>
        public static SiegeState StateOf(WorldParty band, int now)
        {
            if (band == null || band.Destroyed || band.kind != LWPartyDefOf.LW_WarBand) return SiegeState.None;
            if (band.Besieging)
            {
                if (band.siegeEngagedTick >= 0) return SiegeState.Fighting;
                if (band.Destination is not Settlement town) return SiegeState.Camped;
                if (OwnerChanged(band, town))
                {
                    // The old deadline no longer means anything (Step ends this camp at its next step, or once the map is free). Only a hostile new owner and no window to camp
                    // through leaves a storm: the arrival code fights at once.
                    if (!HostileTo(band, town) || WindowTicks(band, town.GetComponent<CompSettlementLife>()) > 0) return SiegeState.Changed;
                    return TownThreats.HoldsBattle(town) ? SiegeState.Waiting : MapBusy(town) ? SiegeState.Overdue : SiegeState.Camped;
                }
                if (TownThreats.HoldsBattle(town)) return SiegeState.Waiting; // also with the map on which the colony helps
                if (!MapBusy(town)) return SiegeState.Camped;
                return Active && now < band.siegeUntilTick ? SiegeState.Waiting : SiegeState.Overdue;
            }
            return band.phase == PartyPhase.Outbound && band.Destination is Settlement ? SiegeState.Marching : SiegeState.None;
        }

        /// <summary>The town is no longer held by the faction the camp was set against (<see cref="WorldParty.siegeFactionId"/>): <see cref="Step"/> ends the camp and arrives afresh.</summary>
        internal static bool OwnerChanged(WorldParty band, Settlement town) => town.Faction?.loadID != band.siegeFactionId;

        /// <summary>The band's faction is an enemy of the town's owner (<see cref="Step"/>'s own test before it lets a camp go on).</summary>
        private static bool HostileTo(WorldParty band, Settlement town) =>
            band.Faction != null && town.Faction != null && town.Faction != band.Faction && band.Faction.HostileTo(town.Faction);

        /// <summary>The tick the band storms (or arrives and then storms): Marching arrival plus the camp's window; Camped and Waiting the deadline (Camped with sieges off: now, <see cref="Step"/> storms next); -1 otherwise.</summary>
        public static int StormTick(WorldParty band, int now)
        {
            switch (StateOf(band, now))
            {
                case SiegeState.Marching:
                    return Mathf.Max(now + band.TicksToArrive() + WindowTicks(band, (band.Destination as Settlement)?.GetComponent<CompSettlementLife>()), HeldUntil(band));
                case SiegeState.Camped:
                    return OnOwnClock(band) ? Mathf.Max(now, band.siegeUntilTick) : now;
                case SiegeState.Waiting:
                    return Mathf.Max(band.siegeUntilTick, HeldUntil(band));
                default:
                    return -1;
            }
        }

        private static int HeldUntil(WorldParty band) => TownThreats.HeldUntil(band.Destination as Settlement);

        /// <summary>The camp's own deadline still rules: sieges are on and its town is still held by the owner it was set against (else <see cref="Step"/> storms or ends it next step).</summary>
        private static bool OnOwnClock(WorldParty band) => Active && !(band.Destination is Settlement town && OwnerChanged(band, town));

        /// <summary>The state in words, without the place (null for a band that is neither marching nor camped on a town). Its periods are coloured: a text that takes it up strips the tags, or it colours them again.</summary>
        public static string StatePhrase(WorldParty band, int now)
        {
            SiegeState state = StateOf(band, now);
            Settlement town = band?.Destination as Settlement;
            string label = town?.Label ?? "?";
            switch (state)
            {
                case SiegeState.Marching:
                {
                    int wait = StormTick(band, now) - now - band.TicksToArrive();
                    string eta = band.TicksToArrive().ToStringTicksToPeriod();
                    return (wait > 0 ? "LW_SiegeState_MarchingWindow".Translate(eta.Named("ETA"), CampHours(wait).Named("HOURS"))
                        : "LW_SiegeState_Marching".Translate(eta.Named("ETA"))).Resolve();
                }
                case SiegeState.Camped:
                    return StormPhrase("LW_SiegeState_Camped", OnOwnClock(band) ? band.siegeUntilTick - now : 0, label);
                case SiegeState.Waiting when TownThreats.HoldsBattle(town):
                    return StormPhrase("LW_SiegeState_WaitingThreat", StormTick(band, now) - now, label);
                case SiegeState.Waiting:
                    return StormPhrase("LW_SiegeState_Waiting", band.siegeUntilTick - now, label);
                case SiegeState.Overdue:
                {
                    int giveUp = band.siegeUntilTick + Mathf.RoundToInt(Tuning.T.siegeMaxWaitHours * GenDate.TicksPerHour) - now;
                    return "LW_SiegeState_Overdue".Translate(label.Named("TOWN"), Mathf.Max(0, giveUp).ToStringTicksToPeriod().Named("GIVEUP")).Resolve();
                }
                case SiegeState.Fighting:
                    return "LW_SiegeState_Fighting".Translate().Resolve();
                case SiegeState.Changed:
                {
                    if (!HostileTo(band, town)) return "LW_SiegeState_ChangedOff".Translate(label.Named("TOWN")).Resolve();
                    string afresh = "LW_SiegeState_ChangedCamp".Translate(label.Named("TOWN"), (WindowTicks(band, town.GetComponent<CompSettlementLife>()) / GenDate.TicksPerHour).Named("HOURS")).Resolve();
                    if (!MapBusy(town)) return afresh;
                    int giveUp = band.siegeUntilTick + Mathf.RoundToInt(Tuning.T.siegeMaxWaitHours * GenDate.TicksPerHour) - now;
                    return afresh + "LW_SiegeState_ChangedWait".Translate(label.Named("TOWN"), Mathf.Max(0, giveUp).ToStringTicksToPeriod().Named("GIVEUP")).Resolve();
                }
                default:
                    return null;
            }
        }

        /// <summary>The storm after this many ticks; with less than a second left (the camp's next step does it) the key's own words without a time.</summary>
        private static string StormPhrase(string key, int ticks, string town) =>
            (ticks < GenTicks.TicksPerRealSecond ? (key + "Now").Translate(town.Named("TOWN"))
                : key.Translate(ticks.ToStringTicksToPeriod().Named("ETA"), town.Named("TOWN"))).Resolve();

        /// <summary>Where the camp lies in words: "north-east of {town}", or "on {town}'s own tile" when the band had no neighbour tile to camp on.</summary>
        public static string CampPlace(WorldParty band)
        {
            if (band == null || band.Destination is not Settlement town) return "?";
            if (band.Tile == town.Tile) return "LW_Siege_CampOnTown".Translate(town.Label.Named("TOWN")).Resolve();
            if (!band.Tile.Valid || band.Tile.Layer != town.Tile.Layer) return town.Label;
            return "LW_Siege_CampPlace".Translate(DirectionWord(town.Tile, band.Tile).Named("DIR"), town.Label.Named("TOWN")).Resolve();
        }

        /// <summary>The compass word for the way from one tile to another of the same layer.</summary>
        internal static string DirectionWord(PlanetTile from, PlanetTile to) =>
            Find.WorldGrid.GetDirection8WayFromTo(from, to) switch
            {
                Direction8Way.North => "LW_Dir_North".Translate().Resolve(),
                Direction8Way.NorthEast => "LW_Dir_NorthEast".Translate().Resolve(),
                Direction8Way.East => "LW_Dir_East".Translate().Resolve(),
                Direction8Way.SouthEast => "LW_Dir_SouthEast".Translate().Resolve(),
                Direction8Way.South => "LW_Dir_South".Translate().Resolve(),
                Direction8Way.SouthWest => "LW_Dir_SouthWest".Translate().Resolve(),
                Direction8Way.West => "LW_Dir_West".Translate().Resolve(),
                _ => "LW_Dir_NorthWest".Translate().Resolve(),
            };

        // ---- Lifecycle -------------------------------------------------------------------------------------------

        public static void ResetStatics()
        {
            alertLast.Clear();
            campLast.Clear();
            // The constructor of a loaded world comes through here before its save is read: the day's alerts it holds stay.
            if (LivingWorldComponent.Instance is { } comp) (comp.alertDay, comp.alertsToday, comp.campMessageDay, comp.threatLetterDay) = (-1, 0, -1, -1);
            resolving = false;
            neighbours.Clear();
            overdueNoticed.Clear();
            LastAlertText = null;
            LastAlertShort = false;
            LastNoticeText = null;
            CaravanEta.ResetStatics();
            TestBusyTownId = -1;
            TestEventPending = false;
        }

        /// <summary>Camped bands are parties and are destroyed by the caller: only the statics are left.</summary>
        public static void Notify_PreparedForRemoval(LivingWorldComponent comp) => ResetStatics();
    }
}
