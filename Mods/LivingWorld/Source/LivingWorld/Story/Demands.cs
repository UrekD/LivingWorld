using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>An ally at war asks the colony to destroy an enemy settlement.</summary>
    public class WarRequest : IExposable
    {
        public int askerId = -1;
        public int targetId = -1;
        public int enemyId = -1;
        public string targetName;
        public int reward;
        public int deadlineTicks;
        public bool done;

        public void ExposeData()
        {
            Scribe_Values.Look(ref askerId, "asker", -1);
            Scribe_Values.Look(ref targetId, "target", -1);
            Scribe_Values.Look(ref enemyId, "enemy", -1);
            Scribe_Values.Look(ref targetName, "targetName");
            Scribe_Values.Look(ref reward, "reward");
            Scribe_Values.Look(ref deadlineTicks, "deadline");
            Scribe_Values.Look(ref done, "done");
        }
    }

    /// <summary>The world asks things of the colony: allies at war want an enemy settlement destroyed (silver and
    /// friendship), and strong hostile neighbours demand tribute (pay for a truce or risk a reprisal).</summary>
    public static class Demands
    {
        public const float Range = 20f;
        /// <summary>Tests: range override for march and war-request town searches (null: normal).</summary>
        internal static float? TestRange;
        internal static float RangeFor(PlanetTile tile) => TestRange ?? Neighbourhood.Radius(tile, Range);
        private const int TributeDeadlineDays = 5; // time to sell something or to ask for peace

        public static void DailyCheck(LivingWorldComponent comp)
        {
            int now = Find.TickManager.TicksGame;
            foreach (WarRequest r in comp.warRequests)
            {
                // The town is gone or has changed hands (perhaps to the asker itself): the request lapses, no blame.
                if (r.done || (LivingWorldComponent.WorldObjectById(r.targetId) is Settlement t && t.Faction != null && (r.enemyId < 0 || t.Faction.loadID == r.enemyId))) continue;
                r.done = true;
                if (comp.FactionById(r.askerId) is Faction a) MessageLines.Send("LW_WarRequestMoot".Translate(a.Name, r.targetName), MessageTypeDefOf.NeutralEvent);
            }
            foreach (WarRequest r in comp.warRequests)
                if (!r.done && now > r.deadlineTicks && comp.FactionById(r.askerId) is Faction asker && !asker.defeated)
                {
                    // A favour asked is no debt: the ally only says that the time is up.
                    MessageLines.Send("LW_WarRequestExpired".Translate(asker.Name, r.targetName), MessageTypeDefOf.NeutralEvent);
                }
            comp.warRequests.RemoveAll(r => r.done || now > r.deadlineTicks);
            WithdrawTribute(onlyUnbacked: true);
            Map home = Neighbourhood.Home;
            if (home == null) return;
            if (comp.warRequests.Count == 0 && now - comp.lastWarRequestTick > GenDate.TicksPerDay * 15 && Rand.Chance(0.15f)) TryWarRequest(comp, home, now);
            if (TributeDue(comp, now) && Rand.Chance(0.06f)) TryTributeDemand(comp, home, now);
        }

        /// <summary>Thirty days between two demands, and as many after the landing: a young colony could not pay. None where no raid would back it up: the difficulty sends none, or danger is "as vanilla".</summary>
        internal static bool TributeDue(LivingWorldComponent comp, int now) =>
            Revenge.Allowed && now - Mathf.Max(comp.lastTributeTick, 0) > GenDate.TicksPerDay * 30;

        internal static bool Requested(LivingWorldComponent comp, int targetId)
        {
            foreach (WarRequest r in comp.warRequests)
                if (!r.done && r.targetId == targetId && Find.TickManager.TicksGame <= r.deadlineTicks) return true;
            return false;
        }

        private static void TryWarRequest(LivingWorldComponent comp, Map home, int now)
        {
            bool TryPair(Faction a, Faction b)
            {
                // The asker is friendly with the colony, the enemy hostile to it (so the colony can attack).
                Faction asker = a.PlayerGoodwill >= 40 && b.HostileTo(Faction.OfPlayer) ? a : b.PlayerGoodwill >= 40 && a.HostileTo(Faction.OfPlayer) ? b : null;
                if (asker == null || asker.HostileTo(Faction.OfPlayer)) return false;
                Faction enemy = asker == a ? b : a;
                Settlement target = null;
                float best = RangeFor(home.Tile);
                foreach (Settlement s in Find.WorldObjects.Settlements)
                {
                    if (s.Faction != enemy || !SettlementOps.CanFall(s) || Requested(comp, s.ID)) continue;
                    float d = Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile);
                    if (d < best)
                    {
                        best = d;
                        target = s;
                    }
                }
                if (target == null) return false;
                var req = new WarRequest
                {
                    askerId = asker.loadID,
                    targetId = target.ID,
                    enemyId = enemy.loadID,
                    targetName = target.Label,
                    reward = Mathf.RoundToInt(Mathf.Clamp(StorytellerUtility.DefaultThreatPointsNow(home) * 2f, 400f, 4000f) / 50f) * 50,
                    deadlineTicks = now + GenDate.TicksPerDay * 30,
                };
                comp.warRequests.Add(req);
                comp.lastWarRequestTick = now;
                Find.LetterStack.ReceiveLetter("LW_WarRequestLabel".Translate(asker.Name), "LW_WarRequestText".Translate(asker.NameColored.Named("ASKER"), enemy.NameColored.Named("ENEMY"),
                    target.Label.Named("TARGET"), req.reward.Named("REWARD"), 30.Named("DAYS")), LetterDefOf.NeutralEvent, target, asker);
                return true;
            }

            foreach (War w in comp.wars)
            {
                if (!w.Active) continue;
                Faction a = comp.FactionById(w.factionA), b = comp.FactionById(w.factionB);
                if (a != null && b != null && TryPair(a, b)) return;
            }
            for (int i = 0; i < comp.factionStates.Count; i++)
            {
                Faction a = comp.factionStates[i].faction;
                for (int j = i + 1; j < comp.factionStates.Count; j++)
                {
                    Faction b = comp.factionStates[j].faction;
                    if (a == null || b == null || a == b || !Diplomacy.Diplomatic(a) || !Diplomacy.Diplomatic(b)
                        || Diplomacy.ActiveWar(comp, a, b) != null || !Diplomacy.AtOdds(comp, a, b)) continue;
                    if (TryPair(a, b)) return;
                }
            }
        }

        /// <summary>The colony destroyed a settlement: was it something an ally asked for (and still held by the enemy)?</summary>
        public static void Notify_SettlementDestroyed(int settlementId, Faction victim)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (WarRequest r in comp.warRequests.ToArray())
            {
                if (r.done || r.targetId != settlementId) continue;
                r.done = true;
                Faction asker = comp.FactionById(r.askerId);
                Map home = Neighbourhood.Home;
                // Taken by someone else meanwhile (perhaps the asker itself): no reward for that.
                if (asker == null || asker.defeated || home == null || victim == null || victim == asker ||
                    Find.TickManager.TicksGame > r.deadlineTicks || (r.enemyId >= 0 && victim.loadID != r.enemyId)) continue;
                asker.TryAffectGoodwillWith(Faction.OfPlayer, 25, reason: LWHistoryDefOf.LW_FoughtOurEnemies);
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = r.reward;
                Commissions.DropPay(new List<Thing> { silver }, DropCellFinder.TradeDropSpot(home), home, asker);
                ChronicleEventDef def = LWChronicleDefOf.LW_WarRequestDone;
                comp.chronicle.Record(def, def.text.Formatted(r.targetName.Named("TARGET"), asker.Name.Named("ASKER"), r.reward.Named("REWARD")).Resolve(), Faction.OfPlayer, asker);
            }
        }

        /// <summary>A request to destroy the target town for the asker (a ruler's audience, …); paid on success.</summary>
        public static WarRequest AddWarRequest(Faction asker, Settlement target, int reward, int days)
        {
            var req = new WarRequest
            {
                askerId = asker.loadID, targetId = target.ID, enemyId = target.Faction?.loadID ?? -1, targetName = target.Label, reward = reward,
                deadlineTicks = Find.TickManager.TicksGame + GenDate.TicksPerDay * days,
            };
            LivingWorldComponent.Instance.warRequests.Add(req);
            return req;
        }

        /// <summary>Test hooks.</summary>
        public static void ForceWarRequest(Faction asker, Settlement target)
        {
            LivingWorldComponent.Instance.warRequests.Add(new WarRequest
            {
                askerId = asker.loadID, targetId = target.ID, enemyId = target.Faction.loadID, targetName = target.Label, reward = 500,
                deadlineTicks = Find.TickManager.TicksGame + GenDate.TicksPerDay * 30,
            });
        }

        /// <summary>Silver the colony could hand over: unforbidden silver lying on the home map (no trade beacon needed).</summary>
        public static int ColonySilver(Map map)
        {
            int n = 0;
            foreach (Thing t in map.listerThings.ThingsOfDef(ThingDefOf.Silver))
                if (t.Spawned && !t.IsForbidden(Faction.OfPlayer)) n += t.stackCount;
            return n;
        }

        public static void TakeColonySilver(Map map, int amount) => TakeColonySilverCounted(map, amount);

        // Same order and split/destroy loop. Only the new caller requires evidence of every destroyed piece.
        internal static int TakeColonySilverCounted(Map map, int amount) => TakeColonySilverCounted(map, amount, out _);

        // A return already made stands even on a short payment. Keep the verified part separate from the all-or-nothing receipt.
        internal static int TakeColonySilverCounted(Map map, int amount, out int counted)
        {
            counted = 0;
            bool ambiguous = false;
            foreach (Thing t in map.listerThings.ThingsOfDef(ThingDefOf.Silver).ToArray())
            {
                if (amount <= 0) break;
                if (!t.Spawned || t.Map != map || t.def != ThingDefOf.Silver || t.IsForbidden(Faction.OfPlayer)) continue;
                int take = Mathf.Min(amount, t.stackCount);
                if (take <= 0) { ambiguous = true; continue; }
                Thing part = t.SplitOff(take);
                bool exact = part.def == ThingDefOf.Silver && part.stackCount == take && !part.Spawned && part.holdingOwner == null;
                part.Destroy();
                // Thing.Destroy clears non-pawn stacks. The verified quantity belongs to the split above.
                if (exact && part.Destroyed && part.stackCount == 0) counted += take;
                else ambiguous = true;
                amount -= take;
            }
            return ambiguous ? -1 : counted;
        }

        internal static bool CanThreaten(Faction f, int origin) =>
            Hostages.EntryAllowed && Revenge.CanSchedule(f) && !f.defeated && f.HostileTo(Faction.OfPlayer)
            && !LivingWorldComponent.Instance.TributeTruce(f) && Neighbourhood.Home is { Disposed: false }
            && Commissions.IssuerTown(origin, f) != null && CeCompat.CanRaid(f)
            && IncidentWorkers.Read(IncidentDefOf.RaidEnemy) != null
            && !Find.Scenario.AllParts.Any(p => p is ScenPart_DisableIncident d && d.Incident == IncidentDefOf.RaidEnemy);

        internal static void WithdrawTribute(bool onlyUnbacked = false)
        {
            foreach (var demand in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_TributeDemand>().ToList())
            {
                if (onlyUnbacked && (demand.answered || CanThreaten(demand.faction, demand.homeId))) continue;
                demand.answered = true; // removal would otherwise count as refusal
                Find.LetterStack.RemoveLetter(demand);
            }
        }

        public static ChoiceLetter_TributeDemand ForceTribute(Faction f, Settlement near, int amount) =>
            SendTributeDemand(f, near, amount, timed: false);

        internal static ChoiceLetter_TributeDemand SendTributeDemand(Faction f, Settlement near, int amount, bool timed)
        {
            var letter = (ChoiceLetter_TributeDemand)LetterMaker.MakeLetter(LWLetterDefOf.LW_TributeDemand);
            letter.Label = "LW_TributeLabel".Translate(f.Name);
            letter.Text = TributeDemandText(f, near, amount, timed);
            if (timed)
            {
                letter.lookTargets = near;
                letter.relatedFaction = f;
            }
            letter.faction = f;
            letter.amount = amount;
            letter.homeId = near.ID;
            if (timed) letter.StartTimeout(GenDate.TicksPerDay * TributeDeadlineDays);
            Find.LetterStack.ReceiveLetter(letter);
            return letter;
        }

        private static TaggedString TributeDemandText(Faction faction, Settlement origin, int amount, bool timed)
        {
            var issuer = faction.NameColored.Named("FACTION");
            var town = origin.Label.Named("ORIGIN");
            var silver = amount.Named("AMOUNT");
            var reprisal = Revenge.MinDelayDays.Named("MINDAYS");
            return timed
                ? "LW_TributeDemandTimedText".Translate(silver, TributeDeadlineDays.Named("DAYS"), town, issuer, reprisal)
                : "LW_TributeDemandUntimedText".Translate(silver, town, issuer, reprisal);
        }

        // Apply the floor before vanilla clamps the points. Dividing the result fails at low or zero threat scales.
        internal static float TributePoints(Map home)
        {
            Difficulty difficulty = Find.Storyteller.difficulty;
            float scale = difficulty.threatScale;
            if (scale >= 1f) return StorytellerUtility.DefaultThreatPointsNow(home);
            try
            {
                difficulty.threatScale = 1f;
                return StorytellerUtility.DefaultThreatPointsNow(home);
            }
            finally { difficulty.threatScale = scale; }
        }

        private static void TryTributeDemand(LivingWorldComponent comp, Map home, int now)
        {
            float colonyPoints = TributePoints(home);
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || !f.HostileTo(Faction.OfPlayer) || fs.settlements.Count == 0) continue;
                bool bully = f.def.permanentEnemy || fs.TraitFactor(t => t.warPropensity) > 1.3f;
                if (!bully || fs.strength < colonyPoints * 2.5f || comp.TributeTruce(f)) continue;
                Settlement near = Bridge.NearestSettlement(f, home.Tile);
                if (near == null || Find.WorldGrid.ApproxDistanceInTiles(near.Tile, home.Tile) > Neighbourhood.Radius(home.Tile, Range)) continue;
                int amount = Mathf.RoundToInt(Mathf.Clamp(home.wealthWatcher.WealthTotal * 0.02f, 200f, 3000f) / 50f) * 50;
                if (!CanThreaten(f, near.ID)) continue;
                comp.lastTributeTick = now;
                SendTributeDemand(f, near, amount, timed: true);
                return;
            }
        }
    }

    /// <summary>Pay tribute from the colony's stores or refuse and risk a reprisal.</summary>
    public class ChoiceLetter_TributeDemand : ChoiceLetter
    {
        public Faction faction;
        public int amount;
        public int homeId = -1;
        /// <summary>Paid or refused; a letter that times out or is dismissed unanswered counts as a refusal.</summary>
        public bool answered;

        public override bool CanDismissWithRightClick => false;

        private bool Live => Demands.CanThreaten(faction, homeId);

        public void Refuse()
        {
            if (answered) return;
            answered = true;
            if (Live) Revenge.Schedule(faction, homeId, -1);
        }

        public override void Removed()
        {
            base.Removed();
            if (!answered) Refuse();
        }

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly || answered || !Live)
                {
                    yield return Option_Close;
                    yield break;
                }
                Map home = Neighbourhood.Home;
                var pay = new DiaOption("LW_TributePay".Translate(amount))
                {
                    action = () =>
                    {
                        if (answered || ArchivedOnly || TimeoutPassed) return;
                        var comp = LivingWorldComponent.Instance;
                        if (Live && comp.ExistingStateFor(faction) is FactionState fs)
                        {
                            Map current = Neighbourhood.Home;
                            if (current == null || current != home || current.Disposed)
                            {
                                answered = true;
                                VisitorPleas.Resolve(this, OfferResult.Moot, () => "LW_Moot_Colony".Translate().Resolve());
                                return;
                            }
                            if (Demands.ColonySilver(current) < amount)
                            {
                                MessageLines.Send("LW_TributeNoSilver".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                                return;
                            }
                            Demands.TakeColonySilver(current, amount);
                            fs.treasury += amount;
                            comp.SetTributeTruce(faction, Find.TickManager.TicksGame + GenDate.TicksPerQuadrum);
                        }
                        answered = true;
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                if (home == null || Demands.ColonySilver(home) < amount) pay.Disable("LW_TributeNoSilver".Translate());
                yield return pay;
                yield return new DiaOption("LW_TributeRefuse".Translate())
                {
                    action = () =>
                    {
                        if (answered || ArchivedOnly) return;
                        Refuse();
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return Option_Postpone;
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref faction, "faction");
            Scribe_Values.Look(ref amount, "amount");
            Scribe_Values.Look(ref homeId, "homeId", -1);
            Scribe_Values.Look(ref answered, "answered");
        }
    }

    [DefOf]
    public static class LWLetterDefOf
    {
        public static LetterDef LW_TributeDemand;
        public static LetterDef LW_RansomOffer;
        public static LetterDef LW_RulerAudience;
        public static LetterDef LW_VisitorPlea;
        public static LetterDef LW_Commission;
        public static LetterDef LW_TributaryWar;
        public static LetterDef LW_TributaryThreat;
        public static LetterDef LW_CallHome;
        public static LetterDef LW_BountyHandOver;
        public static LetterDef LW_FirstRun;
        public static LetterDef LW_WardOffer;
        public static LetterDef LW_TakenRansom;

        static LWLetterDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWLetterDefOf));
    }
}
