using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>A number attached to a faction pair (by loadID), e.g. recent trade between them.</summary>
    public class PairValue : IExposable
    {
        public int a, b;
        public float value;

        public void ExposeData()
        {
            Scribe_Values.Look(ref a, "a");
            Scribe_Values.Look(ref b, "b");
            Scribe_Values.Look(ref value, "v");
        }
    }

    /// <summary>
    /// NPC↔NPC relations: daily goodwill drift, war declarations, alliances and peace. The truth is vanilla goodwill
    /// (so pawns on maps agree); <see cref="War"/> records are reconciled against it every day.
    /// </summary>
    public static class Diplomacy
    {
        private static readonly Dictionary<long, float> driftCarry = new Dictionary<long, float>();
        /// <summary>Nearest settlement distance per faction pair, refreshed every 10 days (borders rarely move).</summary>
        private static readonly Dictionary<long, (float dist, int tick)> nearestCache = new Dictionary<long, (float, int)>();

        public static void ResetStatics()
        {
            driftCarry.Clear();
            nearestCache.Clear();
        }

        /// <summary>The goodwill at which vanilla's relation turns hostile (at or below it).</summary>
        private const int WarGoodwill = -75;

        public static long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        /// <summary>Can this pair's relation be changed by diplomacy (vanilla allows goodwill changes)?</summary>
        public static bool Diplomatic(Faction f) => f != null && f.HasGoodwill && !f.def.permanentEnemy && !f.defeated && !f.IsPlayer;

        /// <summary>Whether vanilla makes this pair hostile by birth.</summary>
        public static bool BornEnemy(Faction a, Faction b) =>
            a != null && b != null && (a.def.PermanentlyHostileTo(b.def) || b.def.PermanentlyHostileTo(a.def));

        /// <summary>An active war, or hostile enemies by birth: the pair still fights without a war record.</summary>
        public static bool AtOdds(LivingWorldComponent comp, Faction a, Faction b) =>
            comp != null && a != null && b != null &&
            (ActiveWar(comp, a, b) != null || BornEnemy(a, b) && a.HostileTo(b));

        public static War ActiveWar(LivingWorldComponent comp, Faction a, Faction b)
        {
            foreach (War w in comp.wars)
                if (w.Active && w.Between(a.loadID, b.loadID)) return w;
            return null;
        }

        public static float TradeBetween(LivingWorldComponent comp, Faction a, Faction b)
        {
            long k = Key(a.loadID, b.loadID);
            foreach (PairValue p in comp.tradeLinks)
                if (Key(p.a, p.b) == k) return p.value;
            return 0f;
        }

        public static void AddTrade(Faction a, Faction b, float value)
        {
            if (a == null || b == null || a == b) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            long k = Key(a.loadID, b.loadID);
            foreach (PairValue p in comp.tradeLinks)
                if (Key(p.a, p.b) == k)
                {
                    p.value += value;
                    return;
                }
            comp.tradeLinks.Add(new PairValue { a = a.loadID, b = b.loadID, value = value });
        }

        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            Reconcile(comp);
            StalematePeace(comp);
            if (LivingWorldMod.Settings.simulateDiplomacy)
            {
                Claims.Rebuild(comp);
                var states = new List<FactionState>();
                foreach (FactionState fs in comp.factionStates)
                    if (fs.faction != null && Diplomatic(fs.faction) && fs.settlements.Count > 0) states.Add(fs);
                for (int i = 0; i < states.Count; i++)
                    for (int j = i + 1; j < states.Count; j++)
                        PairDay(comp, states[i], states[j], pace);
            }
            // Contact affects learning even when diplomatic drift is switched off.
            foreach (PairValue p in comp.tradeLinks) p.value *= Mathf.Pow(0.97f, pace);
            comp.tradeLinks.RemoveAll(p => p.value < 1f);
        }

        /// <summary>War records follow the real relations: hostilities without a record get one, records without hostility end.</summary>
        private static void Reconcile(LivingWorldComponent comp)
        {
            foreach (War w in comp.wars)
            {
                if (!w.Active) continue;
                Faction a = comp.FactionById(w.factionA), b = comp.FactionById(w.factionB);
                if (a == null || b == null || a.defeated || b.defeated)
                {
                    Faction lost = a != null && a.defeated ? a : b != null && b.defeated ? b : a == null ? a : b;
                    string lostName = lost != null ? lost.Name.ToString() : "?";
                    // The reason is a live-era record only; the other eras stay silent.
                    string reason = SimClock.InHistory || Tuning.Inert ? null : "LW_WarEnd_Destroyed".Translate(lostName).Resolve();
                    EndWar(w, reason);
                }
                else if (!Tuning.Inert && BornEnemy(a, b))
                {
                    // Born enemies fight no war of their own. The record closes without a peace, an entry or a legend: the raids go on.
                    if (ColonyDeal(comp, w)) continue;
                    w.endTicks = SimClock.Now;
                    w.ended = true;
                    Sides.CallOffRaid(comp, w);
                }
                else if (!a.HostileTo(b)) EndWar(w, "LW_WarEnd_Relations".Translate().Resolve());
            }
            foreach (FactionState x in comp.livingStates)
            {
                if (x.faction == null || !Diplomatic(x.faction)) continue;
                foreach (FactionState y in comp.livingStates)
                {
                    if (y.faction == null || y.factionId <= x.factionId || !Diplomatic(y.faction) || !x.faction.HostileTo(y.faction)) continue;
                    if (BornEnemy(x.faction, y.faction)) continue;
                    if (ActiveWar(comp, x.faction, y.faction) != null) continue;
                    // First reconcile: old feuds from world generation. Later: hostility from outside (quests, other mods).
                    bool ancient = !comp.warsSeeded;
                    if (!ancient && RecentlyEndedBetween(comp, x.faction.loadID, y.faction.loadID)) continue;
                    StartWar(comp, x.faction, y.faction, ancient ? "LW_WarCause_Ancient".Translate().Resolve() : "LW_WarCause_Unknown".Translate().Resolve(), ancient, announce: !ancient, neutral: true);
                }
            }
            comp.warsSeeded = true;
        }

        /// <summary>A war that never fought ends in peace after <c>warStalemateDays</c> bloodless days, oldest first. A people that ended one this way lets
        /// <c>warStalemateRestDays</c> pass before the next, so a feud-ridden people does not make peace day after day.</summary>
        internal static void StalematePeace(LivingWorldComponent comp)
        {
            if (SimClock.InHistory || Tuning.Inert || Tuning.T == null || !LivingWorldMod.Settings.simulateDiplomacy) return;
            int days = Tuning.T.warStalemateDays;
            if (days <= 0) return;
            List<War> stale = new List<War>();
            var rested = new HashSet<int>();
            foreach (War w in comp.wars)
                if (FadedOut(w, days) && (long)SimClock.Now - w.endTicks < (long)Tuning.T.warStalemateRestDays * GenDate.TicksPerDay)
                {
                    rested.Add(w.factionA);
                    rested.Add(w.factionB);
                }
            foreach (War w in comp.wars)
            {
                if (!w.Active || w.battles != 0 || rested.Contains(w.factionA) || rested.Contains(w.factionB)) continue;
                if ((long)SimClock.Now - w.startTicks < (long)days * GenDate.TicksPerDay) continue;
                Faction a = comp.FactionById(w.factionA), b = comp.FactionById(w.factionB);
                if (a == null || b == null || a.IsPlayer || b.IsPlayer) continue;
                if (Tributaries.IsClient(a) || Tributaries.IsClient(b) || Tributaries.WasClient(a) || Tributaries.WasClient(b)) continue;
                if (w.causeKind == WarCauseKind.Legacy) w.causeKind = LegacyCause(comp, w);
                if (w.causeKind != WarCauseKind.Ordinary || comp.tributaries.Exists(r => r.reconquestWarId == w.id)) continue;
                // The colony has a paid band or an open bounty on this pair: its deal is not cut short.
                if (ColonyDeal(comp, w)) continue;
                if (Besieged(a) || Besieged(b) || MarchingAt(a, b)) continue;
                if (!CanMakePeace(a, b)) continue; // a pair that cannot be peaced must not block the wars behind it
                stale.Add(w);
            }
            stale.Sort((x, y) => x.startTicks != y.startTicks ? x.startTicks.CompareTo(y.startTicks) : x.id.CompareTo(y.id));
            // A pick MakePeace cannot complete (a refused goodwill flip) must not consume the day: go to the next oldest.
            foreach (War w in stale)
            {
                if (!comp.HasIds(1)) break; // MakePeace records the peace; without an ID it throws after ending the war
                MakePeace(comp, comp.FactionById(w.factionA), comp.FactionById(w.factionB), w);
                if (!w.Active) return;
            }
        }

        /// <summary>The war is over, and nobody had fought in it for as long as a bloodless war lasts.</summary>
        internal static bool FadedOut(War w, int days) => w.ended && w.battles == 0 && (long)w.endTicks - w.startTicks >= (long)days * GenDate.TicksPerDay;

        /// <summary>The colony has a paid band or an open bounty that rests on this war.</summary>
        private static bool ColonyDeal(LivingWorldComponent comp, War w) =>
            comp.hires.Exists(c => c.Active && w.Between(c.hirerId, c.enemyId)) || comp.bounties.Exists(b => w.Between(b.posterId, b.factionId));

        /// <summary>The pair's goodwill can be moved to peace at all: vanilla's own rule allows the change in both directions.</summary>
        private static bool CanMakePeace(Faction a, Faction b) =>
            Diplomatic(a) && Diplomatic(b) && !BornEnemy(a, b);

        /// <summary>A band of the pair is already marching at the other side's town: the war is being fought, like a siege.</summary>
        private static bool MarchingAt(Faction a, Faction b)
        {
            foreach (WorldParty p in WorldParty.All)
            {
                if (p.kind != LWPartyDefOf.LW_WarBand || p.phase != PartyPhase.Outbound || p.Destroyed || p.Faction == null) continue;
                if (p.Destination is not Settlement town) continue;
                if ((p.Faction == a && town.Faction == b) || (p.Faction == b && town.Faction == a)) return true;
            }
            return false;
        }

        // Old saves have only the rendered label. Only a recognised ordinary cause may make peace by timeout.
        private static WarCauseKind LegacyCause(LivingWorldComponent comp, War w)
        {
            if (comp.tributaries.Exists(r => r.reconquestWarId == w.id)) return WarCauseKind.Reconquest;
            if (FactionProfile.IsJoinWar(comp, w)) return WarCauseKind.Alliance;
            if (w.ancient) return WarCauseKind.Ordinary;
            if (w.cause.NullOrEmpty()) return WarCauseKind.Unrecognised;

            bool Matches(string key) => MatchesLabel(LanguageDatabase.defaultLanguage, key) || MatchesLabel(LanguageDatabase.activeLanguage, key);
            bool MatchesLabel(LoadedLanguage language, string key)
            {
                if (!language.TryGetTextFromKey(key, out TaggedString label)) return false;
                string template = label.ToString().Replace("{0}", "\u0001").Replace("{1}", "\u0001");
                int first = template.IndexOf('\u0001'), last = template.LastIndexOf('\u0001');
                if (first < 0) return w.cause == template;
                if (first == last) return FitsTemplate(w.cause, template);
                string middle = template.Substring(first + 1, last - first - 1);
                return w.cause.StartsWith(template.Substring(0, first), System.StringComparison.Ordinal)
                    && w.cause.EndsWith(template.Substring(last + 1), System.StringComparison.Ordinal)
                    && middle.Length > 0 && w.cause.Contains(middle);
            }

            if (Matches("LW_WarCause_PlayerCall")) return WarCauseKind.PlayerCall;
            if (Matches("LW_WarCause_Alliance")) return WarCauseKind.Alliance;
            if (Matches("LW_WarCause_Reconquest")) return WarCauseKind.Reconquest;
            return Matches("LW_WarCause_Unknown") || Matches("LW_WarCause_Border") || Matches("LW_WarCause_Land")
                || Matches("LW_WarCause_Escalation") || Matches("LW_WarCause_Grudge") || Matches("LW_WarCause_GrudgeBecause")
                || Matches("LW_WarCause_Rebellion") || Matches("LW_WarCause_Inherited") || Matches("LW_WarCause_OldWays")
                || Matches("LW_WarCause_Reclaim") || Matches("LW_WarCause_ReclaimMany") || Matches("LW_WarCause_Succession")
                || Matches("LW_WarCause_Usurper") || Matches("LW_WarCause_RulerVow")
                ? WarCauseKind.Ordinary : WarCauseKind.Unrecognised;
        }

        /// <summary>A band camps before one of the faction's towns: the war is being fought, however quietly.</summary>
        private static bool Besieged(Faction f)
        {
            foreach (WorldParty p in WorldParty.All)
                if (p.Besieging && p.siegeFactionId == f.loadID) return true;
            return false;
        }

        /// <summary>
        /// The drift two factions' primary ideoligions give them (0 when either has none): <see cref="Faiths.PairDrift"/>
        /// with the faith part on, otherwise +0.2 for the same ideoligion and −0.1 for another.
        /// </summary>
        internal static float FaithDrift(FactionState x, FactionState y)
        {
            Ideo ia = x.faction.ideos?.PrimaryIdeo, ib = y.faction.ideos?.PrimaryIdeo;
            if (ia == null || ib == null) return 0f;
            return Dlc.Faiths ? Faiths.PairDrift(x, y) : ia == ib ? 0.2f : -0.1f;
        }

        internal static void PairDay(LivingWorldComponent comp, FactionState x, FactionState y, float pace)
        {
            if (!comp.HasIds(2)) return; // drift itself can start an announced war
            Faction a = x.faction, b = y.faction;
            if (BornEnemy(a, b)) return;
            int gw = a.GoodwillWith(b);
            War war = ActiveWar(comp, a, b);
            // Natural rivalry: without reasons to be friends, neighbours drift apart.
            float drift = Rand.Range(-0.6f, 0.6f) - 0.1f;
            drift += NeighbourDrift(x, y);
            drift += Mathf.Min(0.5f, TradeBetween(comp, a, b) / 2000f);
            if (Mathf.Abs((int)KnowHow.Effective(a) - (int)KnowHow.Effective(b)) >= 2) drift -= 0.1f;
            drift += FaithDrift(x, y);
            drift -= GrudgeAgainst(x, b) * 0.02f + GrudgeAgainst(y, a) * 0.02f;
            if (CommonEnemy(comp, x, y)) drift += 0.4f;
            drift -= CoalitionDrift(comp, x, y);
            // Rulers' goals: a sworn enemy is pushed toward war, a ruler set on prosperity seeks good terms.
            if (x.GoalAgainst(b)) drift -= 0.3f;
            if (y.GoalAgainst(a)) drift -= 0.3f;
            if (Claims.Active) drift -= ClaimDrift(x, b) + ClaimDrift(y, a);
            if (x.goal == RulerGoalKind.Prosper) drift += 0.25f;
            if (y.goal == RulerGoalKind.Prosper) drift += 0.25f;
            drift -= 0.12f * (x.TraitFactor(t => t.warPropensity) + y.TraitFactor(t => t.warPropensity) - 2f);
            if (war != null) drift += -0.2f + 0.8f * (x.warWeariness + y.warWeariness);
            else if (gw > 60 && !CommonEnemy(comp, x, y)) drift -= 0.25f; // friendship fades without a reason
            FactionRelationKind before = a.RelationKindWith(b);
            ApplyDrift(a, b, drift * pace);
            gw = a.GoodwillWith(b);
            FactionRelationKind after = a.RelationKindWith(b);
            if (!Tuning.Inert && war != null && before == FactionRelationKind.Hostile && after != FactionRelationKind.Hostile)
            {
                // Closed at once, not by tomorrow's reconciliation: a war declared in between would be a second record of the same pair.
                EndWar(war, "LW_WarEnd_Relations".Translate().Resolve());
                war = null;
            }
            if (after != before)
            {
                // Relations crossed a threshold by themselves: friendship became alliance, tension became war.
                if (after == FactionRelationKind.Ally)
                {
                    ChronicleEventDef ad = LWChronicleDefOf.LW_AllianceFormed;
                    comp.chronicle.Record(ad, ad.text.Formatted(a.Name.Named("A"), b.Name.Named("B")).Resolve(), a, b);
                }
                else if (after == FactionRelationKind.Hostile && war == null && !RecentlyEndedBetween(comp, a.loadID, b.loadID))
                    war = StartWar(comp, a, b, "LW_WarCause_Escalation".Translate().Resolve(), ancient: false, announce: true, neutral: true);
            }
            if (!LivingWorldMod.Settings.simulateDiplomacy) return;
            if (war == null)
            {
                if (gw <= -40) ConsiderWar(comp, x, y, pace);
                else if (gw >= 45 && a.RelationKindWith(b) != FactionRelationKind.Ally && CommonEnemy(comp, x, y) && Rand.Chance(0.05f * pace))
                    Envoys.Send(comp, x, y, EnvoyMission.Alliance);
            }
            else ConsiderPeace(comp, war, x, y, pace);
        }

        /// <summary>
        /// Neighbours drift apart: lands that touch most, settlements close across water or mountains less, farther ones
        /// a little. Without borders (off, or no snapshot yet) the distance alone decides.
        /// </summary>
        private static float NeighbourDrift(FactionState x, FactionState y)
        {
            bool borders = Territory.Ready;
            if (borders && Territory.SharedBorder(x.faction, y.faction) > 0) return -0.4f;
            float near = NearestDistance(x, y);
            return near < 6f ? (borders ? -0.25f : -0.4f) : near < 12f ? -0.15f : 0f;
        }

        /// <summary>The parts of a goodwill point the pairs have gathered so far. Without them every load would take up to a point from each pair.</summary>
        internal static void ExposeCarry()
        {
            if (Scribe.mode != LoadSaveMode.Saving && Scribe.mode != LoadSaveMode.LoadingVars) return;
            Dictionary<long, float> carries = null;
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                carries = driftCarry.Where(c => Mathf.Abs(c.Value) >= 0.01f).ToDictionary(c => c.Key, c => c.Value);
                if (carries.Count == 0) return;
            }
            Scribe_Collections.Look(ref carries, "lw_driftCarry", LookMode.Value, LookMode.Value);
            if (Scribe.mode != LoadSaveMode.LoadingVars || carries == null) return;
            foreach ((long pair, float carry) in carries)
                if (!float.IsNaN(carry)) driftCarry[pair] = Mathf.Clamp(carry, -1f, 1f);
        }

        internal static void ApplyDrift(Faction a, Faction b, float amount)
        {
            long k = Key(a.loadID, b.loadID);
            driftCarry.TryGetValue(k, out float carry);
            carry += amount;
            int whole = (int)carry;
            if (whole < 0 && (Tributaries.IsClient(a) || Tributaries.IsClient(b)) && !a.HostileTo(b))
            {
                // A free town the colony holds never drifts into a war by itself: it stops short of hostility.
                int room = a.GoodwillWith(b) - (WarGoodwill + 1);
                if (-whole > room)
                {
                    whole = -Mathf.Max(0, room);
                    carry = whole; // nothing carries over: the step below takes it out again
                }
            }
            if (whole != 0)
            {
                a.TryAffectGoodwillWith(b, whole, canSendMessage: false, canSendHostilityLetter: false);
                carry -= whole;
            }
            driftCarry[k] = carry;
        }

        private static float NearestDistance(FactionState x, FactionState y)
        {
            long k = Key(x.factionId, y.factionId);
            int now = SimClock.Now;
            if (nearestCache.TryGetValue(k, out var cached) && (long)now - cached.tick < GenDate.TicksPerDay * 10 && now >= cached.tick) return cached.dist;
            float d = ComputeNearest(x, y);
            nearestCache[k] = (d, now);
            return d;
        }

        private static readonly List<CompSettlementLife> nearBuf = new List<CompSettlementLife>();

        /// <summary>Nearest distance between the factions' settlements, looked up in the spatial index (beyond its range = far).</summary>
        private static float ComputeNearest(FactionState x, FactionState y)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            float best = SpatialIndex.RangeTiles + 1f;
            FactionState small = x.settlements.Count <= y.settlements.Count ? x : y, other = small == x ? y : x;
            foreach (CompSettlementLife s in small.settlements)
            {
                comp.spatial.Near(s.Settlement.Tile, SpatialIndex.RangeTiles, nearBuf);
                foreach (CompSettlementLife t in nearBuf)
                {
                    if (t.Settlement.Faction != other.faction) continue;
                    float d = Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, t.Settlement.Tile);
                    if (d < best) best = d;
                }
            }
            return best;
        }

        public static float GrudgeAgainst(FactionState fs, Faction other)
        {
            float g = 0f;
            foreach (Grievance gr in fs.grievances)
                if (gr.otherFactionId == other.loadID) g += gr.amount;
            return g;
        }

        public static void AddGrudge(FactionState fs, Faction other, float amount, string reason)
        {
            if (fs == null || other == null) return;
            foreach (Grievance gr in fs.grievances)
                if (gr.otherFactionId == other.loadID)
                {
                    gr.amount += amount;
                    gr.reason = reason;
                    return;
                }
            fs.grievances.Add(new Grievance { otherFactionId = other.loadID, amount = amount, reason = reason, sinceTicks = SimClock.Now });
        }

        private static int shareStamp = int.MinValue, shareFaction = -1, shareTowns = -1, shareLiving;
        private static LivingWorldComponent shareComp;
        private static float shareValue;

        /// <summary>The faction holding the most towns and its share of all (cached for the tick). Anti-snowball: above <c>coalitionShare</c> it draws a coalition and its rebellions come sooner.</summary>
        internal static float TopTownShare(LivingWorldComponent comp, out int factionId)
        {
            int now = SimClock.Now;
            if (shareStamp != now || shareComp != comp || shareTowns != comp.activeSettlements.Count)
            {
                shareStamp = now;
                shareComp = comp;
                shareTowns = comp.activeSettlements.Count;
                int top = 0, total = comp.activeSettlements.Count;
                shareFaction = -1;
                shareLiving = 0;
                foreach (FactionState fs in comp.livingStates)
                {
                    if (fs.faction == null || fs.faction.defeated || fs.settlements.Count == 0) continue;
                    shareLiving++;
                    if (fs.settlements.Count > top)
                    {
                        top = fs.settlements.Count;
                        shareFaction = fs.factionId;
                    }
                }
                shareValue = total == 0 ? 0f : top / (float)total;
            }
            factionId = shareFaction;
            return shareValue;
        }

        /// <summary>The share of the towns above which the biggest faction draws a coalition: <c>coalitionShare</c>, or more in a world of few factions (<c>coalitionRelative</c> / living factions).</summary>
        internal static float CoalitionLimit(LivingWorldComponent comp)
        {
            TopTownShare(comp, out _);
            LivingWorldTuningDef t = Tuning.T;
            return t.coalitionRelative > 0f && shareLiving > 0 ? System.Math.Max(t.coalitionShare, t.coalitionRelative / shareLiving) : t.coalitionShare;
        }

        /// <summary>The daily goodwill drift of a pair when one of them holds more than <see cref="CoalitionLimit"/> of the towns: everyone else drifts away from it (its own term, not a bias inside the common-enemy test).</summary>
        internal static float CoalitionDrift(LivingWorldComponent comp, FactionState x, FactionState y)
        {
            if (Tuning.Inert || Tuning.T.coalitionDrift <= 0f) return 0f;
            float share = TopTownShare(comp, out int top);
            return share > CoalitionLimit(comp) && (x.factionId == top || y.factionId == top) ? Tuning.T.coalitionDrift : 0f;
        }

        private static bool CommonEnemy(LivingWorldComponent comp, FactionState x, FactionState y)
        {
            // Pirates are everyone's enemy: that unites nobody.
            foreach (FactionState z in comp.livingStates)
                if (z != x && z != y && z.faction != null && !z.faction.def.permanentEnemy && z.settlements.Count > 0
                    && x.faction.HostileTo(z.faction) && y.faction.HostileTo(z.faction)) return true;
            return false;
        }

        private static int WarsOf(LivingWorldComponent comp, Faction f)
        {
            int n = 0;
            foreach (War w in comp.wars)
                if (w.Active && w.Involves(f.loadID)) n++;
            return n;
        }

        /// <summary>The daily drift a claim adds against <paramref name="other"/>: none while the ruler's vow against it already gives its own.</summary>
        internal static float ClaimDrift(FactionState x, Faction other) => x.GoalAgainst(other) || !Claims.Against(x, other) ? 0f : Tuning.T.reclaimDrift;

        /// <summary>Tests: the drift carried for the pair (0 when none).</summary>
        internal static float CarryOf(Faction a, Faction b) => driftCarry.TryGetValue(Key(a.loadID, b.loadID), out float carry) ? carry : 0f;

        /// <summary>A war of this pair ended inside <c>warRedeclareDays</c>: the pair may not declare war again yet.</summary>
        private static bool RecentlyEndedBetween(LivingWorldComponent comp, int a, int b)
        {
            if (SimClock.InHistory || Tuning.Inert || Tuning.T == null || Tuning.T.warRedeclareDays <= 0) return false;
            long limit = (long)Tuning.T.warRedeclareDays * GenDate.TicksPerDay;
            foreach (War w in comp.wars)
                if (!w.Active && w.Between(a, b) && (long)SimClock.Now - w.endTicks < limit) return true;
            return false;
        }

        internal static void ConsiderWar(LivingWorldComponent comp, FactionState x, FactionState y, float pace)
        {
            FactionState agg = AggressorOf(comp, x, y, pace);
            if (agg == null) return; // two free towns of the colony's
            FactionState def = agg == x ? y : x;
            if (WarsOf(comp, agg.faction) >= 2) return;
            if (RecentlyEndedBetween(comp, agg.faction.loadID, def.faction.loadID)) return;
            if (!Rand.Chance(WarChance(agg, def, pace))) return;
            string cause = CauseFor(comp, agg, def, out bool reclaim);
            War w = DeclareWar(comp, agg.faction, def.faction, cause);
            if (w != null && reclaim)
            {
                Claims.StatReclaimWars++;
                if (Tributaries.IsClient(def.faction)) Claims.StatClientWars++;
            }
        }

        /// <summary>Who would declare a war between the pair (null: neither can). Pure.</summary>
        internal static FactionState AggressorOf(LivingWorldComponent comp, FactionState x, FactionState y, float pace)
        {
            // A free town the colony holds never starts a war (two of them never fight each other); the other side still can.
            bool xClient = Tributaries.IsClient(x.faction), yClient = Tributaries.IsClient(y.faction);
            if (xClient && yClient) return null;
            // Otherwise the more eager side decides.
            FactionState agg = xClient ? y : yClient ? x : x.TraitFactor(t => t.warPropensity) * (1f - x.warWeariness) >= y.TraitFactor(t => t.warPropensity) * (1f - y.warWeariness) ? x : y;
            if (Claims.Active && !xClient && !yClient)
            {
                // The side that claims the other's towns takes over, unless that would lower the chance of a war.
                bool xc = Claims.Against(x, y.faction), yc = Claims.Against(y, x.faction);
                FactionState c = xc == yc ? null : xc ? x : y;
                if (c != null && c != agg && WarsOf(comp, c.faction) < 2
                    && (WarsOf(comp, agg.faction) >= 2 || Mathf.Min(1f, WarChance(c, agg, pace)) >= Mathf.Min(1f, WarChance(agg, c, pace))))
                    agg = c;
            }
            return agg;
        }

        /// <summary>The chance per day that <paramref name="agg"/> declares war on <paramref name="def"/>, given a pair at -40 or worse. Pure.</summary>
        internal static float WarChance(FactionState agg, FactionState def, float pace)
        {
            float ratio = (agg.strength + 1f) / (def.strength + 1f);
            float chance = 0.03f * pace * agg.TraitFactor(t => t.warPropensity) * (1f - agg.warWeariness) * Mathf.Clamp(ratio, 0.3f, 2f);
            if (agg.GoalAgainst(def.faction)) chance *= 2f;
            else
            {
                if (Claims.Against(agg, def.faction)) chance *= Tuning.T.reclaimWarFactor;
                if (agg.goal == RulerGoalKind.Prosper) chance *= 0.5f;
            }
            return chance;
        }

        /// <summary>A grudge above this is a cause of war; a smaller one is not named as a reason (also by <see cref="ExplainWar"/>).</summary>
        internal const float GrudgeCauseMin = 20f;

        /// <summary>Why <paramref name="agg"/> goes to war with <paramref name="def"/> (a noun phrase); <paramref name="reclaim"/> when it is the return of towns. Pure.</summary>
        internal static string CauseFor(LivingWorldComponent comp, FactionState agg, FactionState def, out bool reclaim)
        {
            reclaim = false;
            if (agg.GoalAgainst(def.faction) && agg.faction.leader != null) return "LW_WarCause_RulerVow".Translate(agg.faction.leader.Name.ToStringShort, Rulers.GoalLabel(comp, agg)).Resolve();
            if (Claims.Against(agg, def.faction))
            {
                reclaim = true;
                return Claims.CauseLabel(agg.faction, def.faction);
            }
            return GrudgeAgainst(agg, def.faction) > GrudgeCauseMin ? GrudgeCause(agg, def.faction)
                : agg.TraitFactor(t => t.expansion) > 1.2f ? "LW_WarCause_Land".Translate().Resolve()
                : Territory.Ready && Territory.SharedBorder(agg.faction, def.faction) == 0 ? "LW_WarCause_Escalation".Translate().Resolve()
                : "LW_WarCause_Border".Translate().Resolve();
        }

        /// <summary>
        /// The grudge as a cause: with why, when the grievance's reason (stored as the text it was written in, not as a key)
        /// reads as something they did, in the third person: the plunder of a town. Any other reason keeps the plain label.
        /// </summary>
        internal static string GrudgeCause(FactionState agg, Faction def)
        {
            string why = agg.grievances.Find(g => g.otherFactionId == def.loadID)?.reason;
            if (IsThirdPersonReason(why)) return "LW_WarCause_GrudgeBecause".Translate(def.Name, why).Resolve();
            return "LW_WarCause_Grudge".Translate(def.Name).Resolve();
        }

        /// <summary>A grudge as the cause inside a sentence that names its enemy already ("declared war on X (...)"): without the name. Any other cause as it is.</summary>
        internal static string ToldCause(string cause, string enemy)
        {
            if (cause.NullOrEmpty()) return cause;
            if (cause == "LW_WarCause_Grudge".Translate(enemy).Resolve()) return "LW_WarCause_GrudgeTold".Translate().Resolve();
            string template = "LW_WarCause_GrudgeBecause".Translate(enemy, "\u0001").Resolve();
            if (!FitsTemplate(cause, template)) return cause;
            string why = cause.Substring(template.IndexOf("\u0001", System.StringComparison.Ordinal), cause.Length - template.Length + 1);
            return "LW_WarCause_GrudgeBecauseTold".Translate(why).Resolve();
        }

        /// <summary>The reason is a plunder: read as the translation of <c>LW_Grudge_Plundered</c> around its town. Pure;
        /// the translations are the production inputs, injected so the tests can give a template English does not have.</summary>
        internal static bool IsThirdPersonReason(string reason)
        {
            const string marker = "\u0001";
            return IsThirdPersonReason(reason, "LW_Grudge_Plundered".Translate(marker).Resolve(), "LW_Grudge_DeclaredWar".Translate().Resolve());
        }

        internal static bool IsThirdPersonReason(string reason, string template, string declared)
        {
            if (reason.NullOrEmpty() || template.NullOrEmpty()) return false;
            // The translated first-person declaration is rejected first: it can open with the plunder's own words.
            if (!declared.NullOrEmpty() && reason.StartsWith(declared, System.StringComparison.Ordinal)) return false;
            return FitsTemplate(reason, template);
        }

        /// <summary>Whether <paramref name="reason"/> fits the template's fixed sides around its \u0001 subject slot.</summary>
        private static bool FitsTemplate(string reason, string template)
        {
            int at = template.IndexOf("\u0001", System.StringComparison.Ordinal);
            if (at < 0) return false;
            string prefix = template.Substring(0, at), suffix = template.Substring(at + 1);
            if (prefix.Length == 0 && suffix.Length == 0) return false;
            bool head = prefix.Length == 0 || reason.Length > prefix.Length && reason.StartsWith(prefix, System.StringComparison.Ordinal);
            bool tail = suffix.Length == 0 || reason.Length > suffix.Length && reason.EndsWith(suffix, System.StringComparison.Ordinal);
            return head && tail;
        }

        public static War DeclareWar(LivingWorldComponent comp, Faction aggressor, Faction target, string cause) =>
            DeclareWar(comp, aggressor, target, cause, 0);

        internal static War DeclareWar(LivingWorldComponent comp, Faction aggressor, Faction target, string cause, int idsForCaller, WarCauseKind causeKind = WarCauseKind.Ordinary)
        {
            if (BornEnemy(aggressor, target)) return null;
            if (!comp.HasIds(2 + idsForCaller)) return null;
            // The Why? of the declaration: read before the goodwill changes, written after the roll that brought us here (Story/Why.cs). Reads only, no draw.
            WhyDraft why = ExplainWar(comp, aggressor, target, causeKind);
            aggressor.TryAffectGoodwillWith(target, aggressor.GoodwillToMakeHostile(target), canSendMessage: false, canSendHostilityLetter: false);
            if (!aggressor.HostileTo(target)) return null; // vanilla refused (quest lock, defeated, …)
            War w = StartWar(comp, aggressor, target, cause, ancient: false, announce: true);
            w.causeKind = causeKind;
            why.Commit(comp.chronicle.Get(w.chronicleId));
            AddGrudge(comp.StateFor(target), aggressor, 30f, "LW_Grudge_DeclaredWar".Translate().Resolve());
            // Allies of the attacked keep their word, depending on their honour.
            foreach (FactionState ally in comp.factionStates)
            {
                if (ally.faction == null || ally.faction == aggressor || ally.faction == target || !Diplomatic(ally.faction) || Tributaries.IsClient(ally.faction)) continue;
                if (ally.faction.RelationKindWith(target) != FactionRelationKind.Ally || ally.faction.HostileTo(aggressor)) continue;
                if (BornEnemy(ally.faction, aggressor)) continue;
                if (!comp.HasIds(2 + idsForCaller)) break;
                if (!Rand.Chance(0.5f * ally.TraitFactor(t => t.treatyKeeping))) continue;
                int allyGoodwill = ally.faction.GoodwillWith(aggressor); // for the Why?, before it changes
                ally.faction.TryAffectGoodwillWith(aggressor, ally.faction.GoodwillToMakeHostile(aggressor), canSendMessage: false, canSendHostilityLetter: false);
                if (!ally.faction.HostileTo(aggressor)) continue;
                War jw = StartWar(comp, ally.faction, aggressor, "LW_WarCause_Alliance".Translate(target.Name).Resolve(), ancient: false, announce: false);
                jw.causeKind = WarCauseKind.Alliance;
                ChronicleEventDef jd = LWChronicleDefOf.LW_JoinedWar;
                ChronicleEntry joined = comp.chronicle.Record(jd, jd.text.Formatted(ally.faction.Name.Named("ALLY"), target.Name.Named("FRIEND"), aggressor.Name.Named("ENEMY")).Resolve(),
                    ally.faction, aggressor, causeId: w?.chronicleId ?? -1);
                Why.Begin().Add(WhyKind.Alliance, target.loadID).Add(WhyKind.Goodwill, aggressor.loadID, v: allyGoodwill).Commit(joined);
                jw.chronicleId = w?.chronicleId ?? -1;
            }
            return w;
        }

        /// <summary>
        /// The facts of a declaration, in order of weight: the colony's call, the ruler's vow, the claim, the grudge with its written reason,
        /// the strength ratio, the goodwill. Pure reads of the states as they stand before the declaration; the facts that do not apply are left out
        /// (a fact that is missing reads as "not recorded", never as a reason made up afterwards).
        /// </summary>
        internal static WhyDraft ExplainWar(LivingWorldComponent comp, Faction aggressor, Faction target, WarCauseKind causeKind)
        {
            WhyDraft why = Why.Begin();
            if (causeKind == WarCauseKind.PlayerCall) why.Add(WhyKind.Call, Faction.OfPlayer.loadID);
            FactionState agg = comp.ExistingStateFor(aggressor), def = comp.ExistingStateFor(target);
            if (agg != null)
            {
                if (agg.GoalAgainst(target)) why.Add(WhyKind.Vow, target.loadID, agg.goalSince, (byte)agg.goal, Rulers.DisplayName(aggressor.leader));
                int claimed = Claims.CountNow(comp, aggressor, target);
                if (claimed > 0) why.Add(WhyKind.Claim, target.loadID, v: claimed);
                Grievance grudge = agg.grievances.Find(g => g.otherFactionId == target.loadID);
                if (grudge != null && grudge.amount > GrudgeCauseMin) why.Add(WhyKind.Grudge, target.loadID, grudge.sinceTicks, grudge.amount, grudge.reason);
                if (def != null) why.Add(WhyKind.Strength, target.loadID, v: (agg.strength + 1f) / (def.strength + 1f));
            }
            why.Add(WhyKind.Goodwill, target.loadID, v: aggressor.GoodwillWith(target));
            return why;
        }

        public static War StartWar(LivingWorldComponent comp, Faction a, Faction b, string cause, bool ancient, bool announce, bool neutral = false)
        {
            if (!comp.HasIds(announce ? 2 : 1)) return null;
            var w = new War
            {
                id = comp.NextId(),
                factionA = a.loadID,
                factionB = b.loadID,
                nameA = a.Name,
                nameB = b.Name,
                startTicks = SimClock.Now,
                cause = cause,
                causeKind = WarCauseKind.Ordinary,
                ancient = ancient,
            };
            comp.wars.Add(w);
            if (!SimClock.InHistory) WorldOverlay.Notify_WarsChanged();
            if (!ancient) HistoryTotals.WarsStarted++;
            if (announce)
            {
                // A start that names no aggressor (reconciliation, drifting relations) is recorded without a declarer.
                ChronicleEventDef def = neutral ? LWChronicleDefOf.LW_WarBegan : LWChronicleDefOf.LW_WarDeclared;
                w.chronicleId = comp.chronicle.Record(def, def.text.Formatted(a.Name.Named("A"), b.Name.Named("B"), ToldCause(cause, b.Name).Named("CAUSE")).Resolve(), a, b).id;
            }
            Tributaries.Notify_WarStarted(comp, w); // a held town's war is the colony's to answer for
            return w;
        }

        private static void ConsiderPeace(LivingWorldComponent comp, War war, FactionState x, FactionState y, float pace)
        {
            if (war.ancient && (long)SimClock.Now - war.startTicks < GenDate.TicksPerQuadrum) return;
            float days = ((long)SimClock.Now - war.startTicks) / (float)GenDate.TicksPerDay;
            if (days < 10f) return;
            float tired = x.warWeariness + y.warWeariness;
            float lopsided = Mathf.Clamp01(Mathf.Abs(war.score) / 2000f);
            float chance = (0.01f + 0.04f * tired + 0.03f * lopsided) * pace;
            if (x.GoalAgainst(y.faction) || y.GoalAgainst(x.faction)) chance *= 0.4f; // a sworn war is not ended lightly
            if (!Rand.Chance(chance) || !CanMakePeace(x.faction, y.faction)) return; // no envoy walks for a peace the game never allows
            // The side that is losing (or more tired) asks.
            FactionState asker = war.ScoreFor(x.factionId) < 0f || (war.score == 0f && x.warWeariness > y.warWeariness) ? x : y;
            FactionState other = asker == x ? y : x;
            Envoys.Send(comp, asker, other, EnvoyMission.Peace);
        }

        /// <summary>Peace between the pair: back to neutral, the loser pays, the record closes.</summary>
        public static void MakePeace(LivingWorldComponent comp, Faction asker, Faction other) =>
            MakePeace(comp, asker, other, ActiveWar(comp, asker, other));

        /// <summary>Peace closing the given record: the sweep passes its pick, so a duplicate of the pair cannot end instead.</summary>
        internal static void MakePeace(LivingWorldComponent comp, Faction asker, Faction other, War war, bool byEnvoy = false)
        {
            if (BornEnemy(asker, other)) return;
            int gw = asker.GoodwillWith(other);
            asker.TryAffectGoodwillWith(other, 5 - gw, canSendMessage: false, canSendHostilityLetter: false);
            if (asker.HostileTo(other)) return;
            FactionState sa = comp.StateFor(asker), so = comp.StateFor(other);
            string terms = "";
            if (war != null && sa != null && so != null && war.ScoreFor(asker.loadID) < -300f)
            {
                float tribute = sa.treasury * 0.25f;
                sa.treasury -= tribute;
                so.treasury += tribute;
                if (Testing.BalanceCounters.On) Testing.BalanceCounters.Silver("tribute", tribute);
                terms = "LW_PeaceTribute".Translate(asker.Name.Named("PAYER"), Mathf.RoundToInt(tribute).Named("SILVER")).Resolve();
            }
            if (sa != null) sa.warWeariness *= 0.5f;
            if (so != null) so.warWeariness *= 0.5f;
            if (war != null) EndWar(war, null);
            ChronicleEventDef def = LWChronicleDefOf.LW_PeaceMade;
            string account = def.text.Formatted(asker.Name.Named("A"), other.Name.Named("B"), terms.Named("TERMS")).Resolve()
                + (war != null ? ClosingSentence(comp, war, byEnvoy ? asker : null, other) : "");
            comp.chronicle.Record(def, account, asker, other, causeId: war?.chronicleId ?? -1);
        }

        public static void MakeAlliance(LivingWorldComponent comp, Faction a, Faction b)
        {
            int gw = a.GoodwillWith(b);
            if (gw < 80) a.TryAffectGoodwillWith(b, 80 - gw, canSendMessage: false, canSendHostilityLetter: false);
            if (a.RelationKindWith(b) != FactionRelationKind.Ally) return;
            ChronicleEventDef def = LWChronicleDefOf.LW_AllianceFormed;
            comp.chronicle.Record(def, def.text.Formatted(a.Name.Named("A"), b.Name.Named("B")).Resolve(), a, b);
        }

        /// <summary>Towns taken or razed in a war, from the chronicle entries that name its declaration as their cause (an entry the pruning took does not count).</summary>
        private static int TownsTaken(LivingWorldComponent comp, War w)
        {
            if (w.chronicleId < 0) return 0;
            int n = 0;
            foreach (ChronicleEntry e in comp.chronicle.entries)
                if (e.causeId == w.chronicleId && w.Between(e.factionA, e.factionB)
                    && (e.def == LWChronicleDefOf.LW_SettlementCaptured || e.def == LWChronicleDefOf.LW_SettlementRazed || e.def == LWChronicleDefOf.LW_SettlementReclaimed)) n++;
            return n;
        }

        /// <summary>Whether the end writes its chronicle entry: ancient wars record in the live era only.</summary>
        internal static bool WritesWarEnd(War w, string reason, bool inHistory, bool inert) =>
            reason != null && !(w.ancient && (inHistory || inert));

        public static void EndWar(War w, string reason)
        {
            if (!w.Active) return;
            w.endTicks = SimClock.Now;
            w.ended = true;
            if (!SimClock.InHistory) WorldOverlay.Notify_WarsChanged();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Sides.CallOffRaid(comp, w);
            // A milestone war (a town changed hands, or it ran for years) stays in the legends when its chronicle entries are pruned.
            if (!w.ancient && !Tuning.Inert && comp != null)
            {
                long years = ((long)w.endTicks - w.startTicks) / GenDate.TicksPerYear;
                int towns = TownsTaken(comp, w);
                if (towns > 0 || years >= Tuning.T.legendWarYears)
                    LegendRecords.Add(comp, LegendKind.War, comp.FactionById(w.factionA), comp.FactionById(w.factionB), detail: towns > 0 ? "towns:" + towns : "years:" + years,
                        nameA: w.nameA, nameB: w.nameB);
            }
            if (!WritesWarEnd(w, reason, SimClock.InHistory, Tuning.Inert)) return;
            ChronicleEventDef def = LWChronicleDefOf.LW_WarEnded;
            string ending = def.text.Formatted(w.nameA.Named("A"), w.nameB.Named("B"), reason.Named("REASON")).Resolve()
                + (reason == null ? "" : ClosingSentence(comp, w));
            comp.chronicle.RecordIfAvailable(def, ending,
                comp.FactionById(w.factionA), comp.FactionById(w.factionB), causeId: w.chronicleId);
        }

        /// <summary>One more sentence for an end entry: the towns taken or razed and the war's length, else whose envoy brought the peace. Empty when neither is recorded.</summary>
        private static string ClosingSentence(LivingWorldComponent comp, War w, Faction envoyOf = null, Faction other = null)
        {
            if (comp == null || Tuning.Inert || w.ancient) return "";
            var towns = new List<string>();
            foreach (string t in WarTitles.RecordedTowns(comp, w))
                if (!t.NullOrEmpty() && !towns.Contains(t)) towns.Add(t);
            if (towns.Count > 3) return "LW_WarEnd_Sentence_TookMany".Translate(towns.Count, w.DurationText(w.endTicks, shortForm: false)).Resolve();
            if (towns.Count > 0) return "LW_WarEnd_Sentence_Took".Translate(towns.ToCommaList(useAnd: true), w.DurationText(w.endTicks, shortForm: false)).Resolve();
            return envoyOf == null ? "" : "LW_WarEnd_Sentence_Envoys".Translate(envoyOf.Name, other.Name).Resolve();
        }
    }
}
