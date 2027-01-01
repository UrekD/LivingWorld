using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Xml;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The Reeve (specs/storyteller-reeve.md): an optional storyteller whose threat side is Cassandra's verbatim and
    /// whose commerce side follows the colony's real connectedness. Under its def exactly one thing scales commerce:
    /// <see cref="StorytellerComp_LW_Commerce"/>; <see cref="Neighbours"/>' daily check stands down (the gate in
    /// <see cref="OwnsCommerce"/>) so a caravan is never scaled twice. The connectedness scalar reads state that already
    /// exists — the town score Neighbours computes, road joining, trade links, wars near by — and invents nothing: no roll,
    /// no letter, no chronicle row happens to raise it. It is a weight, never a motive. Without a war near by the rate never falls below what the
    /// same colony would see under Cassandra with Living World, and never below Cassandra's own (<see cref="VisitsPerYear"/>).
    /// </summary>
    public static partial class Reeve
    {
        internal const string DefName = "LW_Reeve";
        private const int MaxTowns = 1024, MaxFactions = 64;

        // The cache: the ties of each colony, counted at most once a game day. The comp yields slots per
        // incident interval; its sources (roads, links, wars, pacts) change on the day scale, so a daily refresh keeps
        // the read cost off the tick without letting the schedule see a faster-moving number. Deterministic: the same
        // ticks read the same state, and the cache is keyed by the game day. It is not saved: a load counts them afresh for the rest of that day.
        private static readonly Dictionary<int, (int Day, Ties Ties)> tiesByHome = new Dictionary<int, (int, Ties)>();

        /// <summary>The Reeve's def, null when this build does not have it.</summary>
        internal static StorytellerDef Def => DefDatabase<StorytellerDef>.GetNamedSilentFail(DefName);

        internal static bool Is(StorytellerDef def) => def != null && def.defName == DefName;

        // ---- The save ------------------------------------------------------------------------
        // A game without the mod cannot load a storyteller it has no def of. So the game's own field always says Cassandra in a file,
        // and the component's key lw_reeve says that The Reeve is chosen (written only then). Two hooks see to it, and each does it alone: Cassandra stands in while the
        // storyteller is written, and our name is exchanged where the saver writes the value itself, whatever another mod did to the def in between.
        // The game saves the storyteller before the world, so the component can see in the same save what both did. What they note is the writer of the file:
        // every save has its own, so a save that broke off cannot vouch for the next one.

        private static readonly AccessTools.FieldRef<ScribeSaver, XmlWriter> WriterOf = AccessTools.FieldRefAccess<ScribeSaver, XmlWriter>("writer");
        /// <summary>The save in which Cassandra last stood in, in which she still did when the storyteller was written, and in which the storyteller's def was seen going into the file.</summary>
        private static XmlWriter stoodIn, held, written;
        /// <summary>What went into <see cref="written"/> is a name that a game without the mod can read.</summary>
        private static bool clean;
        /// <summary>Saves in which nobody vouched for the storyteller's name, so that the player was asked to save again (tests).</summary>
        internal static int UnsafeSaves;

        internal static void ResetStatics()
        {
            tiesByHome.Clear();
            addedVisits.Clear();
            stoodIn = held = written = null;
        }

        /// <summary>Before the game writes the storyteller: Cassandra stands in. True when there is a def to put back.
        /// The live comps are not touched: the game builds them only from <c>Notify_DefChanged</c> and on a load.</summary>
        internal static bool StandIn(Storyteller teller)
        {
            if (Scribe.mode != LoadSaveMode.Saving) return false;
            Unstick(teller);
            if (!Is(teller.def)) return false;
            stoodIn = WriterOf(Scribe.saver);
            teller.def = StorytellerDefOf.Cassandra;
            return true;
        }

        internal static void PutBack(Storyteller teller)
        {
            if (teller.def != StorytellerDefOf.Cassandra) return; // another mod chose in between: its def stays, and only the value that was written can vouch for the file
            held = stoodIn;
            teller.def = Def;
        }

        /// <summary>The finalizer stayed silent and left Cassandra in the running game: her def with our comps, which no choice of the player gives. The Reeve goes back.</summary>
        private static bool Unstick(Storyteller teller)
        {
            if (teller?.def != StorytellerDefOf.Cassandra || Def is not { } reeve || !teller.storytellerComps.Any(c => c is StorytellerComp_LW_Commerce)) return false;
            teller.def = reeve;
            return true;
        }

        /// <summary>The value on its way into the file. Another mod's data may have a def of the same name, so only the storyteller's own field counts. True: it is that, and <see cref="Written"/> is to see what became of it.</summary>
        internal static bool Writing(string label, ref string value)
        {
            if (label != "def" || Scribe.mode != LoadSaveMode.Saving) return false;
            if (value != DefName && (stoodIn == null || value != StorytellerDefOf.Cassandra.defName) || !StorytellersOwn()) return false;
            value = StorytellerDefOf.Cassandra.defName;
            return true;
        }

        /// <summary>The storyteller's own method is writing: under the saver and the two Scribe calls of a def nothing else is on the stack before it, no patch of another mod either. Asked
        /// for the two names alone, so a few times in a save; it needs nothing of the first hook.</summary>
        private static bool StorytellersOwn()
        {
            foreach (StackFrame frame in new StackTrace().GetFrames())
            {
                MethodBase method = Harmony.GetOriginalMethodFromStackframe(frame) ?? frame.GetMethod();
                System.Type type = method?.DeclaringType;
                if (type == null || type == typeof(Reeve) || type == typeof(Patch_ScribeSaver_WriteElement_Reeve) || type == typeof(ScribeSaver)
                    || type == typeof(Scribe_Values) || type == typeof(Scribe_Defs)) continue;
                return type == typeof(Storyteller) && method.Name == nameof(Storyteller.ExposeData);
            }
            return false;
        }

        /// <summary>The saver is done with the storyteller's def. Another mod's prefix after ours can have changed the value again, or kept the saver from writing it: what counts is
        /// the value the saver had in the end.</summary>
        internal static void Written(string value, bool ran)
        {
            written = WriterOf(Scribe.saver);
            clean = ran && value != DefName;
        }

        /// <summary>
        /// The component's turn in the same save: takes down the choice, and is the second look at both hooks. One that stayed silent is put on again; the file is right all the same.
        /// The value that went into the file decides; only when nobody saw it the first hook's word counts. When nothing vouches for this file the player is asked to save again. A prepared save keeps no choice, also when The Reeve is chosen again in it.
        /// </summary>
        internal static void Notify_Saving(LivingWorldComponent comp)
        {
            Storyteller teller = Find.Storyteller;
            XmlWriter file = WriterOf(Scribe.saver);
            bool stuck = Unstick(teller), stood = stoodIn == file, seen = written == file, safe = seen ? clean : stood && (stuck || held == file);
            stoodIn = held = written = null;
            comp.lw_reeve = Is(teller?.def) && !comp.preparedForRemoval;
            if (!Is(teller?.def)) return;
            if (!stood) HookGuard.StorytellerSaved(HookGuard.StorytellerSave, "the storyteller was written without our prefix");
            else if (stuck) HookGuard.StorytellerSaved(HookGuard.StorytellerSave, "our finalizer did not put The Reeve back; the component did");
            if (!seen) HookGuard.StorytellerSaved(HookGuard.StorytellerValue, "our prefix did not see the storyteller's def go into the file");
            if (safe) return;
            UnsafeSaves++;
            LongEventHandler.ExecuteWhenFinished(() =>
            {
                if (Current.ProgramState == ProgramState.Playing && Current.Game != null)
                    MessageLines.Send("LW_Reeve_SaveAgain".Translate(), MessageTypeDefOf.CautionInput, historical: false);
            });
        }

        /// <summary>A loaded game, before its first tick: the choice the component kept goes back to the game, when the file has the Cassandra we wrote and the save is not prepared.
        /// Another storyteller in it was chosen since. A save of an older build names our def itself.</summary>
        internal static void Notify_Loaded(LivingWorldComponent comp)
        {
            if (!comp.lw_reeve || comp.preparedForRemoval || Find.Storyteller is not { } teller || teller.def != StorytellerDefOf.Cassandra || Def is not { } reeve) return;
            teller.def = reeve;
            teller.Notify_DefChanged();
        }

        /// <summary>The save is prepared for a game without the mod: Cassandra takes over in the running game too.</summary>
        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            comp.lw_reeve = false;
            if (Find.Storyteller is not { } teller || !Is(teller.def)) return;
            teller.def = StorytellerDefOf.Cassandra;
            teller.Notify_DefChanged();
            MessageLines.Send("LW_Reeve_Leaves".Translate(StorytellerDefOf.Cassandra.LabelCap), MessageTypeDefOf.NeutralEvent, historical: false);
        }

        // ---- An invited relative ---------------------------------------------------------------

        private static readonly AccessTools.FieldRef<Storyteller, int> LastIncident = AccessTools.FieldRefAccess<Storyteller, int>("lastIncidentTick");

        /// <summary>The slot is spent: what the game's own method notes after an incident, beside the map's history, which the dispatch has written. Randy spaces the incidents in orbit by it.</summary>
        internal static void Sent(Storyteller teller) => LastIncident(teller) = GenTicks.TicksGame;

        /// <summary>
        /// The daily check of <see cref="Neighbours"/> also sends an invited relative on the way (<see cref="Neighbours.SendFrom"/>), and it stands down here. So a visitor slot of
        /// ours takes the booking that waits, whatever town it is from, through the same dispatch with the same tests: three days without other groups, six since the last visit the mod
        /// sent. Only a slot of the home they visit: the days since its last group were counted there. Committed: the slot is spent. Declined: an ordinary group comes. Unbound: a party left without the booking, and no second one follows.
        /// </summary>
        internal static InviteSend SendInvited(FiringIncident fi)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (fi?.source is not StorytellerComp_LW_Commerce || fi.def != IncidentDefOf.VisitorGroup || fi.parms?.target is not Map home || !OwnsCommerce(comp)
                || Invitations.Current is not { state: InviteState.Pending } booked || Invitations.LiveTown(booked.townId) is not { } from) return InviteSend.Declined;
            int now = Find.TickManager.TicksGame;
            return Bridge.CanSendVisitors(from.Settlement.Faction) && Invitations.TryGetSlot(from, home, now, out Invitation inv, out Map childHome) && childHome == home
                ? Neighbours.SendInvitation(inv, from, home, childHome, now, comp.lastNeighbourVisitTick, null) : InviteSend.Declined;
        }

        // ---- The commerce rate ---------------------------------------------------------------

        /// <summary>The gate: The Reeve owns the commerce rate while its def is active, the simulation is ready, we are
        /// not in history, the component is live and its history did not break off (the world is half made then, and never simulated). <see cref="Neighbours.Check"/> returns before its rolls when this
        /// is true, so under the Reeve Neighbours makes no daily roll at all (spec section 4).</summary>
        internal static bool OwnsCommerce(LivingWorldComponent comp) =>
            OwnsCommerce(Find.Storyteller?.def, comp, SimClock.InHistory, LivingWorldStartup.SimulationReady && !WorldHistory.Failed);

        /// <summary>The gate with every term injectable, for the checks' truth table.</summary>
        internal static bool OwnsCommerce(StorytellerDef def, LivingWorldComponent comp, bool inHistory, bool simulationReady) =>
            Is(def) && simulationReady && !inHistory
            && comp != null && comp.historyDone && comp.CanAllocate && !comp.preparedForRemoval && !comp.historyFailed;

        /// <summary>
        /// One town as the rate reads it, apart from the world: a copy with a term changed answers "what if" for the checks, the plan
        /// reeve-odds and the Region page, and nothing in the game moves. <paramref name="Trades"/>: its faction can send a caravan of traders. <paramref name="War"/>: it is at war
        /// with a faction that has a town in reach too.
        /// </summary>
        internal readonly record struct TownTerms(CompSettlementLife Town, int FactionId, int Goodwill, float Fame, float TradeFactor, float Distance,
            bool Fair, bool Pact, bool Road, bool War = false, bool Link = false, bool Trades = false)
        {
            /// <summary>
            /// The town's arrival score — the very expression <see cref="Neighbours"/> takes its daily chance from, so the daily
            /// check and the comp's connectedness cannot drift.
            /// </summary>
            internal float Score(float range) =>
                // Goodwill (neutral towns come now and then, friends often), the colony's name there, the town's
                // trade and how close it is; a fair and a road and a pact each multiply it up.
                0.12f * ((Goodwill + 50f) / 125f) * (0.5f + Mathf.Max(0f, Fame)) * TradeFactor * Mathf.Clamp01(1.3f - Distance / range) * (Fair ? 2f : 1f)
                     * (Pact ? 1.5f : 1f)
                     * (Road ? Tuning.T.roadNeighbourFactor : 1f);

            /// <summary>The same for a caravan of traders alone: a town at war near by sends fewer.</summary>
            internal float TradeScore(float range) => Score(range) * (War ? WarShare : 1f);
        }

        /// <summary>What a war near by leaves of the traders and the ties of a town in it.</summary>
        internal static float WarShare => 1f - Mathf.Clamp01(Tuning.T.reeveWarPenalty);

        /// <summary>The terms the score reads, for a colony at <paramref name="at"/>. The pact state is passed in: the daily check gives
        /// <c>StateFor</c> (as before), the comp's probe gives <c>ExistingStateFor</c> (never creates inside a loop).</summary>
        internal static TownTerms Terms(CompSettlementLife s, FactionState state, PlanetTile at, bool road, int now)
        {
            Faction f = s.Settlement.Faction;
            return new TownTerms(s, f.loadID, f.PlayerGoodwill, s.fame, s.Tier.tradeFactor, Find.WorldGrid.ApproxDistanceInTiles(at, s.Settlement.Tile),
                s.FairOn, state?.tradePactUntil > now, road);
        }

        /// <summary>One town's arrival score now, for the daily check of <see cref="Neighbours"/>.</summary>
        internal static float TownScore(CompSettlementLife s, FactionState state, Map home, float range, int now) =>
            Terms(s, state, home.Tile, Roads.Connected(home, s.Settlement), now).Score(range);

        /// <summary>The colony's ties, counted once a game day; missing data is no ties, which is Cassandra's rate. So is a home off the planet's surface: distances to towns
        /// mean nothing in orbit.</summary>
        internal static Ties TiesOfDay(Map home)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (home == null || !Neighbourhood.OnSurface(home) || comp == null || Tuning.T == null) return default;
            int day = Find.TickManager.TicksGame / GenDate.TicksPerDay;
            if (tiesByHome.TryGetValue(home.uniqueID, out var cached) && cached.Day == day) return cached.Ties;
            Ties ties = GatherTies(comp, home, Neighbourhood.Radius(home.Tile, Neighbours.Range));
            // The town index is empty until the first tick after a load: that answer must not stand for the day.
            if (comp.indexesBuilt) tiesByHome[home.uniqueID] = (day, ties);
            return ties;
        }

        /// <summary>The ties the rate went by today, when it did: only looked up, nothing is counted for the asking (the census).</summary>
        internal static bool CountedToday(Map home, out Ties ties)
        {
            bool found = tiesByHome.TryGetValue(home.uniqueID, out var cached) && cached.Day == Find.TickManager.TicksGame / GenDate.TicksPerDay;
            ties = found ? cached.Ties : default;
            return found;
        }

        /// <summary>The ties of a colony, as counted: what the rate reads and what the Region page explains.</summary>
        internal struct Ties
        {
            /// <summary>The towns' scores: the best, all of them, and those of towns whose faction can send traders.</summary>
            public float bestScore, scoreSum, tradeScore;
            /// <summary>Of <see cref="tradeScore"/>, the towns that are in no war near by.</summary>
            public float peaceScore;
            /// <summary>What the colony's renown makes of the daily chance (<see cref="Neighbours.Renown"/>).</summary>
            public float renown;
            /// <summary>What the towns, roads and links add up to for the connectedness, before the target; what belongs to a faction at war near by counts less.</summary>
            public float strength;
            public int towns, roadTowns, linkFactions, warTowns;

            /// <summary>Sums up towns, of the world or made up: pure arithmetic.</summary>
            internal static Ties Of(List<TownTerms> towns, float range, float renown)
            {
                LivingWorldTuningDef t = Tuning.T;
                var ties = new Ties { renown = renown };
                var seenFactions = new HashSet<int>();
                foreach (TownTerms town in towns)
                {
                    float score = town.Score(range);
                    ties.towns++;
                    ties.bestScore = Mathf.Max(ties.bestScore, score);
                    ties.scoreSum += score;
                    if (town.Trades) ties.tradeScore += score;
                    if (town.Trades && !town.War) ties.peaceScore += score;
                    if (town.Road) ties.roadTowns++;
                    if (town.War) ties.warTowns++;
                    bool link = seenFactions.Add(town.FactionId) && town.Link;
                    if (link) ties.linkFactions++;
                    // War weakens the ties to the towns it touches. It takes nothing from the others, so one more town never lowers the sum.
                    ties.strength += ((t.reeveScoreTarget > 0f ? score / t.reeveScoreTarget : 0f) + (town.Road ? t.reeveRoadTerm : 0f) + (link ? t.reeveLinkTerm : 0f))
                        * (town.War ? WarShare : 1f);
                }
                return ties;
            }

            /// <summary>The connectedness, 0 to 1.</summary>
            internal readonly float Factor(LivingWorldTuningDef t) => t.reeveConnectednessTarget > 0f ? Mathf.Clamp01(strength / t.reeveConnectednessTarget) : 0f;
        }

        /// <summary>The ties of a colony now; the towns that count go to <paramref name="towns"/> when it is given. More towns or factions than it reads: no ties.</summary>
        internal static Ties GatherTies(LivingWorldComponent comp, Map home, float range, List<TownTerms> towns = null) => GatherTies(comp, home, range, towns, out _);

        /// <summary>The same; <paramref name="overflow"/> tells no ties because there are too many towns to read from no ties because there is nobody.</summary>
        internal static Ties GatherTies(LivingWorldComponent comp, Map home, float range, List<TownTerms> towns, out bool overflow)
        {
            towns ??= new List<TownTerms>();
            // The road reach belongs to a colony's map; a tile alone has none.
            overflow = !TryGather(comp, home.Tile, home, range, s => Roads.Connected(home, s), towns);
            return overflow ? default : Ties.Of(towns, range, Neighbours.Renown(comp));
        }

        /// <summary>Lists the towns that count for a colony at <paramref name="at"/>, which need not be the tile of <paramref name="home"/> (the map the
        /// groups would be sent to, for the game's own test of a sender); <paramref name="joined"/> says whether a town has a road to it. Nothing is written and nothing
        /// rolled. Towns on another layer than the colony's do not count. False, and no towns: more towns or factions in reach than it reads, friendly or not, which is
        /// Cassandra's rate.</summary>
        internal static bool TryGather(LivingWorldComponent comp, PlanetTile at, Map home, float range, System.Func<Settlement, bool> joined, List<TownTerms> towns)
        {
            towns.Clear();
            int now = Find.TickManager.TicksGame;
            var able = new Dictionary<int, bool>();
            var factions = new Dictionary<int, (bool War, bool Link, bool Trades)>();
            if (!TryReach(comp, at, range, out List<CompSettlementLife> reach)) return false;
            List<War> wars = WarsInReach(comp.wars, reach);
            foreach (CompSettlementLife s in reach)
            {
                if (!Neighbours.Eligible(s, at, home, range, able)) continue;
                Faction f = s.Settlement.Faction;
                if (!factions.TryGetValue(f.loadID, out var of)) factions[f.loadID] = of = FactionTerms(comp, f, home, wars);
                towns.Add(Terms(s, comp.ExistingStateFor(f), at, joined(s.Settlement), now) with { War = of.War, Link = of.Link, Trades = of.Trades });
            }
            return true;
        }

        /// <summary>The towns in reach, by distance alone. False: too many, or of too many factions. Counted before anybody asks an incident worker who can be sent, as that costs far
        /// more than a distance and another mod may have made it slow.</summary>
        internal static bool TryReach(LivingWorldComponent comp, PlanetTile at, float range, out List<CompSettlementLife> reach, int maxTowns = MaxTowns, int maxFactions = MaxFactions)
        {
            reach = new List<CompSettlementLife>();
            var factions = new HashSet<int>();
            PlanetLayer layer = at.Layer;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                if (!s.Active || s.Settlement.Tile.Layer != layer || Find.WorldGrid.ApproxDistanceInTiles(at, s.Settlement.Tile) > range) continue;
                if (reach.Count >= maxTowns || factions.Add(s.Settlement.Faction.loadID) && factions.Count > maxFactions) return false;
                reach.Add(s);
            }
            return true;
        }

        /// <summary>The towns in reach that do not count now, but would with better relations; none when there are more in reach than <see cref="TryGather"/> reads. The game does not
        /// say whether an enemy could send traders: having any is taken for it.</summary>
        internal static List<TownTerms> ColdTowns(LivingWorldComponent comp, PlanetTile at, Map home, float range)
        {
            var cold = new List<TownTerms>();
            int now = Find.TickManager.TicksGame;
            var factions = new Dictionary<int, (bool Able, bool War, bool Link)>();
            if (!TryReach(comp, at, range, out List<CompSettlementLife> reach)) return cold;
            List<War> wars = WarsInReach(comp.wars, reach);
            foreach (CompSettlementLife s in reach)
            {
                Faction f = s.Settlement.Faction;
                if (f.IsPlayer || !f.HasGoodwill || f.def.permanentEnemy || f.PlayerGoodwill >= 0 && !f.HostileTo(Faction.OfPlayer) || Sickness.Shut(s)) continue;
                if (!factions.TryGetValue(f.loadID, out var of))
                {
                    bool able = Neighbours.CanSendAnyone(f, home);
                    var (war, link, _) = able ? FactionTerms(comp, f, home, wars) : default;
                    factions[f.loadID] = of = (able, war, link);
                }
                if (of.Able) cold.Add(Terms(s, comp.ExistingStateFor(f), at, road: false, now) with { War = of.War, Link = of.Link, Trades = !f.def.caravanTraderKinds.NullOrEmpty() });
            }
            return cold;
        }

        /// <summary>The terms all towns of a faction share: it is in one of the wars near by, it trades with other factions, it can send traders.</summary>
        private static (bool War, bool Link, bool Trades) FactionTerms(LivingWorldComponent comp, Faction f, Map home, List<War> wars) =>
            (wars.Exists(w => w.Involves(f.loadID)), HasTradeLink(comp, f), Neighbours.CanSendTraders(f, home));

        private static bool HasTradeLink(LivingWorldComponent comp, Faction f)
        {
            foreach (PairValue p in comp.tradeLinks)
                if (p.value > 0f && (p.a == f.loadID || p.b == f.loadID)) return true;
            return false;
        }

        /// <summary>The wars near by: live, and both sides have a town in reach, friendly to us or not. A war with somebody far away keeps nobody from the road to us.</summary>
        internal static List<War> WarsInReach(List<War> wars, List<CompSettlementLife> reach)
        {
            var near = new HashSet<int>();
            foreach (CompSettlementLife s in reach) near.Add(s.Settlement.Faction.loadID);
            return WarsBetween(wars, near);
        }

        internal static List<War> WarsBetween(List<War> wars, HashSet<int> factions) =>
            wars.FindAll(w => w.Active && factions.Contains(w.factionA) && factions.Contains(w.factionB));

        /// <summary>
        /// The visits a year that stand in for the daily check of <see cref="Neighbours"/>, from the same scores and the same chance. Its exact split is
        /// <see cref="Neighbours.PerYear"/>, but that is no rate to earn: one more town without merchants makes merchants a smaller share of the same visits, so a new
        /// friend would lower the traders. Here each kind counts the towns that can send it. As the visits grow ever slower with the score, that is never less
        /// than the exact split, and the same when all the towns are of one kind. Towns in a war near by send <see cref="WarShare"/> of their traders, unless the peaceful
        /// ones alone bring more: so one more town never lowers it either. Their visitors come as before.
        /// </summary>
        internal static float NeighbourVisits(bool traders, Ties ties)
        {
            float Visits(float score) => Neighbours.VisitsPerYear(Mathf.Min(ties.bestScore, score), ties.renown);
            return traders ? Neighbours.TraderShare * Mathf.Max(Visits(ties.peaceScore), WarShare * Visits(ties.tradeScore))
                : (1f - Neighbours.TraderShare) * Visits(ties.bestScore) + Neighbours.TraderShare * Visits(ties.scoreSum - ties.tradeScore);
        }

        /// <summary>
        /// The traders or groups of visitors that come in a year for a colony's ties, as many as the storyteller means to send. <paramref name="friends"/> is the game's ally fraction.
        /// Two scales meet here. Cassandra's is thinned by it: of her 5 traders a year, 3 to 5 come. The daily check's is not: its visits come in full.
        /// So the floor is her thinned rate plus those visits: what the colony would see under her with Living World. (The check also keeps three days
        /// away from her own groups. That is left out, so the floor is a little high.) The connectedness leads from the floor up to the thinned ceiling. The floor
        /// may be above that, but never above the ceiling itself. No ties: her number exactly. A war near by lowers the connectedness and the traders in the floor, never below her thinned rate.
        /// </summary>
        internal static float VisitsPerYear(bool traders, Ties ties, float friends, LivingWorldTuningDef t)
        {
            if (friends <= 0f) return 0f; // no faction has anybody to send
            float cassandra = traders ? t.reeveCommerceTradersPerYear : t.reeveCommerceVisitorsPerYear;
            float ceiling = Mathf.Max(cassandra, traders ? t.reeveCommerceMaxTradersPerYear : t.reeveCommerceMaxVisitorsPerYear);
            float floor = Mathf.Min(ceiling, friends * cassandra + NeighbourVisits(traders, ties));
            return Mathf.Lerp(floor, Mathf.Max(floor, friends * ceiling), ties.Factor(t));
        }

        private static readonly SimpleCurve FriendsCurve = (SimpleCurve)AccessTools.Field(typeof(StorytellerUtility), "AllyIncidentFractionFromAllyFraction").GetValue(null);

        /// <summary>The game's ally fraction (<see cref="StorytellerUtility.AllyIncidentFraction"/>, 0 for its -1) as it would be with <paramref name="thawed"/> no longer an enemy; null: as it is.</summary>
        internal static float FriendsIf(Faction thawed)
        {
            int friendly = 0, all = 0;
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (f.Hidden || f.IsPlayer || f.temporary) continue;
                if (f.def.CanEverBeNonHostile) all++;
                if (f == thawed || !f.HostileTo(Faction.OfPlayer)) friendly++;
            }
            return friendly == 0 ? 0f : FriendsCurve.Evaluate(friendly / Mathf.Max(all, 1f));
        }

        // ---- The dates ---------------------------------------------------------------------------
        // The game draws the dates of a whole year from a seed, the number of them and the spacing, at every interval anew, and asks only whether one falls on now.
        // Another number or spacing gives other dates, so a rate that moves would skip visits or repeat them. Therefore Cassandra's visits keep her numbers and so her very dates,
        // and what the ties add comes from a second draw: every interval has a fixed number of its own, and it brings a visit when that is below the chance of today.

        /// <summary>The storyteller asks once in 1000 ticks.</summary>
        internal const int IntervalTicks = 1000;
        private const float IntervalsPerDay = GenDate.TicksPerDay / (float)IntervalTicks;
        /// <summary>The window Cassandra's dates are drawn in: a whole year.</summary>
        internal const float CycleDays = 60f;

        /// <summary>
        /// The least days between any visit of a slot and an added one. Her own spacing fills half her year at most (5 traders, 6 days apart); 12 traders do not fit in
        /// a year like that. So with more visits a year they keep to that half: at Cassandra's rate it is her spacing.
        /// </summary>
        internal static float SpacingDays(float minSpacingDays, float perYear) =>
            perYear <= 0f ? minSpacingDays : Mathf.Min(minSpacingDays, 0.5f * CycleDays / perYear);

        /// <summary>
        /// The chance of one interval to add a visit, so that <paramref name="wanted"/> come in a year of which <paramref name="hers"/> are Cassandra's. An interval counts
        /// only when no visit came in the last <paramref name="spacing"/> days: after each, that takes (e^(hers x spacing) - 1) / hers days on average, her dates taken as random.
        /// The chance is higher by as much. (With the spacing of <see cref="SpacingDays"/> the days between never use up the year.)
        /// </summary>
        internal static float ExtraChance(float wanted, float hers, float spacing)
        {
            float extra = (wanted - hers) / CycleDays, own = hers / CycleDays;
            if (extra <= 0f) return 0f;
            float full = Mathf.Exp(own * spacing), closed = own > 0f ? (full - 1f) / own : spacing;
            return Mathf.Clamp01(extra * full / Mathf.Max(0.01f, 1f - extra * closed) / IntervalsPerDay);
        }
    }

    /// <summary>The game's field never holds our def in a save (<see cref="Reeve.StandIn"/>). Every way to save, autosaves and "save and quit" too, comes through here.
    /// The finalizer puts the def back also when saving throws.</summary>
    [HarmonyPatch(typeof(Storyteller), nameof(Storyteller.ExposeData))]
    public static class Patch_Storyteller_ExposeData_Reeve
    {
        public static void Prefix(Storyteller __instance, out bool __state) => __state = Reeve.StandIn(__instance);

        public static void Finalizer(Storyteller __instance, bool __state)
        {
            if (__state) Reeve.PutBack(__instance);
        }
    }

    /// <summary>The second hook, at the value itself: it needs nothing of the first (<see cref="Reeve.Writing"/>). Every value of a save comes through here, so it asks for the label first.
    /// The finalizer sees the value after every other prefix (<see cref="Reeve.Written"/>).</summary>
    [HarmonyPatch(typeof(ScribeSaver), nameof(ScribeSaver.WriteElement))]
    public static class Patch_ScribeSaver_WriteElement_Reeve
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(string elementName, ref string value, out bool __state) => __state = Reeve.Writing(elementName, ref value);

        public static void Finalizer(string value, bool __state, bool __runOriginal)
        {
            if (__state) Reeve.Written(value, __runOriginal);
        }
    }

    /// <summary>A visitor slot of The Reeve that an invited relative takes. Here and not in the comp: the game's own forecast of incidents asks the comps too, and nobody may set out for that.</summary>
    [HarmonyPatch(typeof(Storyteller), nameof(Storyteller.TryFire))]
    public static class Patch_Storyteller_TryFire_Reeve
    {
        public static bool Prefix(Storyteller __instance, FiringIncident fi, ref bool __result)
        {
            InviteSend sent = Reeve.SendInvited(fi);
            if (sent == InviteSend.Declined) return true;
            __result = sent == InviteSend.Committed;
            if (__result) Reeve.Sent(__instance);
            return false;
        }
    }

    /// <summary>The commerce comp's properties: Cassandra's FactionInteraction shape (incident, spacing, danger, wealth,
    /// ally scope) so the two slots keep their positions and the parity check stays a diff (spec section 5).</summary>
    public class StorytellerCompProperties_LW_Commerce : StorytellerCompProperties
    {
        public IncidentDef incident;
        /// <summary>Cassandra's own rate: what the slot falls back to outside the gate, also when there is no tuning to read.</summary>
        public float baseIncidentsPerYear;
        public float minSpacingDays;
        public StoryDanger minDanger;
        public bool fullAlliesOnly;
        public float minWealth;

        public StorytellerCompProperties_LW_Commerce()
        {
            compClass = typeof(StorytellerComp_LW_Commerce);
        }
    }

    /// <summary>
    /// The commerce comp: the skeleton of <c>StorytellerComp_FactionInteraction</c> (danger/wealth gates, the ally
    /// fraction and its shutdown, <c>GenerateParms</c>, <c>CanFireNow</c>, the comp-index salt) with one difference —
    /// between Cassandra's own dates the colony's ties add visits (<see cref="Reeve.VisitsPerYear"/>, <see cref="Reeve.ExtraChance"/>).
    /// Outside the gate (the simulation is not ready, the save is prepared for removal) it is Cassandra's comp to the number: never a silent gap.
    /// Under another def the game does not build this comp at all, and Neighbours goes on beside that storyteller.
    /// </summary>
    public class StorytellerComp_LW_Commerce : StorytellerComp
    {
        private StorytellerCompProperties_LW_Commerce Props => (StorytellerCompProperties_LW_Commerce)props;

        public override IEnumerable<FiringIncident> MakeIntervalIncidents(IIncidentTarget target)
        {
            Map map = target as Map;
            if ((Props.minDanger != StoryDanger.None && (map == null || (int)map.dangerWatcher.DangerRating < (int)Props.minDanger))
                || (Props.minWealth > 0f && (map == null || map.wealthWatcher.WealthTotal < Props.minWealth)))
            {
                yield break;
            }
            // The ally shutdown stays (spec section 5): a world with no visible non-hostile faction yields zero.
            float allyFraction = StorytellerUtility.AllyIncidentFraction(Props.fullAlliesOnly);
            if (allyFraction <= 0f)
            {
                yield break;
            }
            int incCount = CassandraCount(target, allyFraction);
            // What her dates bring on their own is hers. An added visit needs a colony with ties, and the last visit long enough ago.
            bool added = incCount == 0 && ExtraNow(target, VisitsPerYear(map, Reeve.OwnsCommerce(LivingWorldComponent.Instance), allyFraction), allyFraction,
                target.StoryState.lastFireTicks.TryGetValue(Props.incident, out int last) ? last : null);
            if (added) incCount = 1;
            for (int i = 0; i < incCount; i++)
            {
                IncidentParms parms = GenerateParms(Props.incident.category, target);
                if (Props.incident.Worker.CanFireNow(parms))
                {
                    if (added) Reeve.MarkAdded(parms);
                    yield return new FiringIncident(Props.incident, this, parms);
                }
            }
        }

        private int Slot => Find.Storyteller.storytellerComps.IndexOf(this);

        /// <summary>How many visits Cassandra's own dates bring at this interval: her comp's call with her numbers, whatever the ties are.</summary>
        internal int CassandraCount(IIncidentTarget target, float allyFraction) => IncidentCycleUtility.IncidentCountThisInterval(target, Slot,
            Props.minDaysPassed, Reeve.CycleDays, 0f, Props.minSpacingDays, Props.baseIncidentsPerYear, Props.baseIncidentsPerYear, allyFraction);

        /// <summary>
        /// The ties add a visit at this interval, for <paramref name="wanted"/> visits a year in all. Its draw depends on the world, the target, the slot and the interval alone, so
        /// it is the same after a reload, and a higher number a year only adds to the intervals that would do. <paramref name="lastVisit"/>: the last one that really came, of either kind.
        /// </summary>
        internal bool ExtraNow(IIncidentTarget target, float wanted, float allyFraction, int? lastVisit)
        {
            float spacing = Reeve.SpacingDays(Props.minSpacingDays, wanted), chance = Reeve.ExtraChance(wanted, allyFraction * Props.baseIncidentsPerYear, spacing);
            int now = Find.TickManager.TicksGame;
            if (chance <= 0f || now - lastVisit < spacing * GenDate.TicksPerDay) return false;
            // The complement of the slot: no comp draws its dates from it.
            return Rand.ValueSeeded(Gen.HashCombineInt(Find.World.info.persistentRandomValue, target.ConstantRandSeed, ~Slot, now / Reeve.IntervalTicks)) < chance;
        }

        /// <summary>The visits a year the slot means to send now. Outside the gate (<paramref name="owns"/> false) they are Cassandra's own, read from the def alone.</summary>
        internal float VisitsPerYear(Map map, bool owns, float allyFraction)
        {
            bool traders = Props.incident == IncidentDefOf.TraderCaravanArrival;
            if (!owns || !traders && Props.incident != IncidentDefOf.VisitorGroup) return allyFraction * Props.baseIncidentsPerYear;
            return Reeve.VisitsPerYear(traders, Reeve.TiesOfDay(map), allyFraction, Tuning.T); // SimulationReady (in the gate) guarantees a tuning def
        }

        public override string ToString()
        {
            return base.ToString() + " (" + Props.incident.defName + ")";
        }
    }
}