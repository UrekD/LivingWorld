using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Wars between NPC factions: settlements with men to spare send war bands against enemy settlements in reach;
    /// battles are abstract (strength × fortification × luck) and end in a repulse, plunder, capture or razing.
    /// </summary>
    public static class Military
    {
        public const float MaxRaidRange = 16f;
        private static readonly List<CompSettlementLife> near = new List<CompSettlementLife>();
        /// <summary>Tests and balance gates (game time only, never saved): bands launched as parties, battles fought at once for want of room, expedition days a faction skipped for having three bands out.</summary>
        public static int StatLiveParties, StatLiveInstant, StatFactionCapSkips;

        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (!LivingWorldMod.Settings.simulateWarfare) return;
            foreach (FactionState fs in comp.factionStates)
            {
                if (fs.faction == null || fs.faction.defeated || fs.settlements.Count == 0) continue;
                // A bandit camp never stops the town's own expeditions.
                if (PartyBudget.CountOf(LWPartyDefOf.LW_WarBand, fs.faction) - PartyBudget.CountOf(LWPartyDefOf.LW_WarBand, fs.faction, Camps.Camp) >= 3)
                {
                    if (!SimClock.InHistory) StatFactionCapSkips++;
                    continue;
                }
                // About one expedition every two weeks for an ordinary faction at war.
                float eagerness = 0.07f * pace * fs.TraitFactor(t => t.warPropensity) * (1f - 0.6f * fs.warWeariness);
                if (!Rand.Chance(eagerness)) continue;
                CompSettlementLife from = null, target = null;
                foreach (CompSettlementLife s in fs.settlements)
                {
                    // Indexes are daily: skip towns lost or destroyed earlier today.
                    if (!s.Active || s.Settlement.Faction != fs.faction) continue;
                    if (!HasSurplus(s, fs)) continue;
                    if (from != null && s.garrison <= from.garrison) continue;
                    CompSettlementLife t = PickTarget(comp, fs, s);
                    if (t == null) continue;
                    from = s;
                    target = t;
                }
                if (from != null)
                {
                    if (Claims.ClaimantOf(target) == fs.factionId) Claims.StatBands++;
                    Attack(comp, fs, from, target, from.garrison * Rand.Range(0.4f, 0.6f));
                }
            }
        }

        /// <summary>The town has men to spare: the garrison threshold a war band (and a bandit camp) is drawn from. Pure.</summary>
        internal static bool HasSurplus(CompSettlementLife s, FactionState fs) =>
            !Sickness.Shut(s) && s.garrison >= 120f && s.garrison >= SettlementEconomy.TargetGarrison(s, fs) * 0.6f;

        internal static CompSettlementLife PickTarget(LivingWorldComponent comp, FactionState fs, CompSettlementLife from)
        {
            CompSettlementLife best = null;
            float bestW = 0f;
            PlanetTile tile = from.Settlement.Tile;
            comp.spatial.Near(tile, MaxRaidRange, near);
            foreach (CompSettlementLife t in near)
            {
                if (!t.Active || Sickness.Shut(t) || HeldByThreat(t)) continue;
                Faction tf = t.Settlement.Faction;
                if (tf == fs.faction || !fs.faction.HostileTo(tf)) continue;
                if (RecentlyFought(t, fs)) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(tile, t.Settlement.Tile);
                if (d > MaxRaidRange) continue;
                float w = TargetWeight(fs, t, d);
                if (w > bestW && Find.WorldReachability.CanReach(tile, t.Settlement.Tile))
                {
                    bestW = w;
                    best = t;
                }
            }
            return best;
        }

        /// <summary>A recent fight keeps a town out of NPC target choice unless the claimant or an ongoing siege exempts it.</summary>
        private static bool RecentlyFought(CompSettlementLife t, FactionState fs)
        {
            if (Tuning.Inert || Tuning.T.raidRestDays <= 0 || t.lastFightTicks == FactionState.Never) return false;
            if (Claims.ClaimantOf(t) == fs.factionId || MilitaryAid.UnderSiege(t.Settlement)) return false;
            return FactionState.Since(SimClock.Now, t.lastFightTicks) < (long)Tuning.T.raidRestDays * GenDate.TicksPerDay;
        }

        /// <summary>How much a band of <paramref name="fs"/> wants <paramref name="t"/>, <paramref name="d"/> tiles away. Pure.</summary>
        internal static float TargetWeight(FactionState fs, CompSettlementLife t, float d)
        {
            float w = (t.prosperity + 0.3f) * (1f + t.Stock(LWDefOf.LW_Food) / 500f) / ((t.garrison + 60f) * Mathf.Pow(d + 3f, 1.5f));
            if (fs.GoalAgainst(t.Settlement.Faction)) w *= 2f; // the ruler's sworn enemy
            if (Claims.ClaimantOf(t) == fs.factionId) w *= Tuning.T.reclaimTargetFactor; // a town the faction wants back
            return w;
        }

        internal static bool CanAttack(Faction attacker, CompSettlementLife target) =>
            attacker is { defeated: false } && FactionState.IsSimulated(attacker)
            && Find.FactionManager.AllFactionsListForReading.Contains(attacker)
            && !Sickness.Shut(target) && target?.Settlement is { } town && WorldParty.Owned(town, town.Faction)
            && town.Faction != attacker && attacker.HostileTo(town.Faction);

        internal static bool CanLaunchBand(Faction attacker, CompSettlementLife from, CompSettlementLife target) =>
            !Sickness.Shut(from) && WorldParty.Owned(from?.Settlement, attacker) && CanAttack(attacker, target);

        /// <summary>Animals, insects or mechanoids fight at the town and there is no room for a band that could wait for the end: it is no target today. Never in history.</summary>
        internal static bool HeldByThreat(CompSettlementLife target) => TownThreats.HoldsBattle(target?.Settlement) && !PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_WarBand);

        public static void Attack(LivingWorldComponent comp, FactionState fs, CompSettlementLife from, CompSettlementLife target, float strength) =>
            LaunchBand(comp, fs, from, target, strength, withRider: true);

        /// <summary>
        /// Sends part of a town's garrison against another town: a war band on the map, or (no room for one) the battle at once with the
        /// survivors home again and the loot in the treasury. Either way the caller gets what happened.
        /// </summary>
        public static BandLaunch LaunchBand(LivingWorldComponent comp, FactionState fs, CompSettlementLife from, CompSettlementLife target, float strength, bool withRider = false)
        {
            if (!CanLaunchBand(fs?.faction, from, target) || HeldByThreat(target)) return default;
            bool travel = PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_WarBand);
            from.garrison -= strength;
            if (travel)
            {
                WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_WarBand, fs.faction, from.Settlement, target.Settlement);
                if (Testing.BalanceCounters.On) Testing.BalanceCounters.Launch(fs.faction, target, p.ID);
                p.strength = strength;
                p.strengthPaid = strength;
                if (withRider) Riders.Assign(p, from.Settlement);
                Tributaries.Notify_Marching(p, target); // a held town under threat may be defended
                Sieges.Notify_Marching(p, target); // a friend's or followed town under threat is announced
                Abroad.Notify_Threat(p, target); // a colonist from the town may ask to go and defend it
                if (!SimClock.InHistory) StatLiveParties++;
                return new BandLaunch { party = p };
            }
            // No room on the map: the battle happens at once and the survivors are home again.
            if (!SimClock.InHistory) StatLiveInstant++;
            BattleResult r = Battle.Resolve(fs.faction, from.Settlement, target, strength);
            from.garrison += r.attackerSurvivors;
            FactionState home = comp.StateFor(fs.faction);
            if (home != null) home.treasury += r.loot;
            return new BandLaunch { instant = true, result = r };
        }
    }

    /// <summary>What <see cref="Military.LaunchBand"/> did: the band that set out, or (<see cref="instant"/>) the battle already fought.</summary>
    public struct BandLaunch
    {
        public WorldParty party;
        public bool instant;
        public BattleResult result;
    }

    public struct BattleResult
    {
        public bool attackerWon;
        public float attackerSurvivors;
        public float loot;
        public float[] plunder;
        public bool captured, razed;
    }

    public static class Battle
    {
        /// <summary>Test switch: the raze/capture roll is skipped, so a won attack only plunders (used by TownMapChecks).</summary>
        internal static bool TestNoFall;
        /// <summary>Test switch: the fall roll of a won attack is not rolled but forced (1: razed, 2: captured); null: the real roll.</summary>
        internal static int? TestFall;
        /// <summary>Tests: the defence of the last <see cref="Resolve"/>, after its dice and the colony's arms (not saved, in no checksum).</summary>
        internal static float LastDefence;

        /// <summary>
        /// The chance an attack beats the defence when its strength is <paramref name="ratio"/> times the defence (both before the dice): P(U1·ratio &gt; U2)
        /// for U1, U2 independent uniform on the 0.75..1.25 that <see cref="Resolve"/> multiplies both sides by. Exact, no sampling.
        /// </summary>
        public static float WinChance(float ratio)
        {
            const float a = 0.75f, b = 1.25f;
            if (ratio <= 0f) return 0f;
            if (ratio > 1f) return 1f - WinChance(1f / ratio); // the two dice are alike, so the mirrored match gives the rest
            if (ratio <= a / b) return 0f;
            float w = (b - a) * (b - a);
            return Mathf.Clamp01((ratio * b * b / 2f + a * a / (2f * ratio) - a * b) / w);
        }

        /// <summary>Test switch: a won attack that could take the town takes it (no raze or capture roll), so a test can force a conquest.</summary>
        internal static bool TestForceCapture;

        /// <summary>How hard a lost attack hit the town (0..1): 0.35 at an even match, 0.85 at twice the defence, 1 when it was captured.</summary>
        public static float SackSeverity(float ratio, bool captured) => captured ? 1f : Mathf.Clamp01(0.35f + 0.5f * (ratio - 1f));

        /// <summary>An attack on a settlement. Applies everything to the defender and the war; returns what the attacker keeps.</summary>
        public static BattleResult Resolve(Faction attacker, Settlement origin, CompSettlementLife target, float strength, int balancePartyId = -1)
        {
            if (Testing.BalanceCounters.On) Testing.BalanceCounters.Attack(attacker, target, balancePartyId);
            if (!Military.CanAttack(attacker, target))
                return new BattleResult { attackerSurvivors = strength, plunder = new float[Commodities.Count] };
            if (!Tuning.Inert) target.lastFightTicks = SimClock.Now;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Settlement ts = target.Settlement;
            Faction defender = ts.Faction;
            FactionState fa = comp.StateFor(attacker), fd = comp.StateFor(defender);
            float att = strength * Rand.Range(0.75f, 1.25f) * (fa?.TraitFactor(t => t.militarization) ?? 1f) * KnowHow.BattleFactor(attacker);
            float hills = ts.Tile.Tile?.hilliness >= Hilliness.LargeHills ? 1.2f : 1f;
            float def = (target.garrison + 10f) * target.Tier.fortification * hills * Rand.Range(0.75f, 1.25f) * KnowHow.BattleFactor(defender);
            // The colony's arms in the town (after both dice are drawn): 1 when there are none, the setting is off or the owner changed.
            float arms = ArmsTrade.UseInBattle(target);
            if (arms != 1f) def *= arms;
            float guard = Abroad.DefenceFactor(target); // colonists home from abroad to defend it
            if (guard != 1f) def *= guard;
            LastDefence = def;
            War war = defender != null ? Diplomacy.ActiveWar(comp, attacker, defender) : null;
            var r = new BattleResult { plunder = new float[Commodities.Count] };
            List<int> survivorKnown = null;
            HistoryTotals.Battles++;
            if (attacker.def == FactionDefOf.Empire) HistoryTotals.BattlesEmpire++;
            ChronicleEventDef ce;
            string text;
            if (att > def)
            {
                r.attackerWon = true;
                r.attackerSurvivors = strength * Mathf.Clamp(1f - 0.5f * def / att, 0.3f, 0.95f);
                bool? capital = Tuning.Inert ? null : SettlementOps.IsCapital(ts); // before the battle takes its people: a town hardly larger than the next would not be the largest after it
                float lost = target.garrison * Rand.Range(0.7f, 0.9f);
                target.garrison -= lost;
                float left = target.population * (1f - Rand.Range(0.03f, 0.1f));
                target.population = Tuning.Inert ? left : Mathf.Max(Tuning.T.minPopulation, left);
                target.prosperity = Mathf.Clamp01(target.prosperity - 0.15f);
                target.unrest = Mathf.Clamp01(target.unrest + 0.1f);
                for (int i = 0; i < target.stock.Length; i++)
                {
                    float take = target.stock[i] * Rand.Range(0.15f, 0.35f);
                    target.stock[i] -= take;
                    r.plunder[i] = take;
                }
                if (fd != null)
                {
                    r.loot = fd.treasury * 0.08f;
                    fd.treasury -= r.loot;
                    if (Testing.BalanceCounters.On) Testing.BalanceCounters.Silver("loot", r.loot);
                    Diplomacy.AddGrudge(fd, attacker, 15f, "LW_Grudge_Plundered".Translate(ts.Label).Resolve());
                }
                war?.AddScore(attacker.loadID, lost + 50f);
                float ratio = att / def;
                bool marauder = attacker.def.permanentEnemy || (fa != null && fa.TraitFactor(t => t.tradeVolume) < 0.5f);
                if (!TestNoFall && SettlementOps.CanFall(ts) && ratio > 1.5f && !Tributaries.IsClient(attacker)) // a free town's army never takes a town
                {
                    float razeChance = marauder ? 0.22f : 0.03f; // with raidRestDays a town is stormed about a quarter as often; measured: as many fall in 30 years as before the rule
                    // Big factions overreach: each town beyond the typical size makes holding a new one harder.
                    float overreach = fa == null ? 1f : 1f / (1f + 0.15f * Mathf.Max(0f, fa.settlements.Count - LivingWorldComponent.Instance.initialAvgSettlements));
                    float captureChance = attacker.def.permanentEnemy ? 0f : 0.35f * (fa?.TraitFactor(t => t.expansion) ?? 1f) * Mathf.Clamp01(ratio - 1.4f) * overreach;
                    if (TestForceCapture) r.captured = true;
                    else if (TestFall != null)
                    {
                        r.razed = TestFall == 1;
                        r.captured = TestFall == 2;
                    }
                    else if (Rand.Chance(razeChance)) r.razed = true;
                    else if (Rand.Chance(captureChance)) r.captured = true;
                }
                // Capture the known ids before the fall hooks can kill or move a figure.
                if (r.razed || r.captured)
                    survivorKnown = Survivors.Enabled ? Survivors.SnapshotKnown(ts, defender) : new List<int>();
                // A razed town is gone; a captured one keeps its comp, so the new owner's town shows the scars.
                if (!r.razed) target.Notify_Sacked(SackSeverity(ratio, r.captured));
                if (r.razed)
                {
                    ce = LWChronicleDefOf.LW_SettlementRazed;
                    text = ce.text.Formatted(attacker.Name.Named("ATTACKER"), ts.Label.Named("SETTLEMENT"), defender.Name.Named("DEFENDER")).Resolve();
                    comp.chronicle.Record(ce, text, attacker, defender, ts, causeId: war?.chronicleId ?? -1);
                    HistoryTotals.Razes++;
                    Roots.Notify(ts, HomeNews.Razed, colonyDidIt: true, survivorIds: survivorKnown);
                    Survivors.Notify_SettlementFell(ts, attacker, defender, true, survivorKnown);
                    Kin.TellFled(ts, survivorKnown);
                    if (!Survivors.LastLaunchSucceeded) Refugees.Notify_Disaster(ts, razed: true);
                    SettlementOps.Raze(ts, attacker, FallCause.Razed, capital);
                }
                else if (r.captured)
                {
                    bool reclaimed = Claims.ClaimantOf(target) == attacker.loadID; // before anything changes hands
                    ce = reclaimed ? LWChronicleDefOf.LW_SettlementReclaimed : LWChronicleDefOf.LW_SettlementCaptured;
                    text = ce.text.Formatted(attacker.Name.Named("ATTACKER"), ts.Label.Named("SETTLEMENT"), defender.Name.Named("DEFENDER")).Resolve();
                    comp.chronicle.Record(ce, text, attacker, defender, ts, causeId: war?.chronicleId ?? -1);
                    HistoryTotals.Captures++;
                    // Part of the war band stays as the new garrison.
                    target.garrison = r.attackerSurvivors * 0.6f;
                    r.attackerSurvivors *= 0.4f;
                    Roots.Notify(ts, HomeNews.Conquered);
                    Faiths.Notify_Capturing(target);
                    if (reclaimed) Claims.Notify_Reclaimed(target, attacker);
                    SettlementOps.Capture(ts, attacker, ownershipFirst: false, capital);
                    Faiths.Notify_Conquered(target, attacker, holyWar: false); // holy wars come with the war's own record
                    Peoples.Notify_Conquered(target, attacker);
                }
                else
                {
                    ce = LWChronicleDefOf.LW_SettlementPlundered;
                    text = ce.text.Formatted(attacker.Name.Named("ATTACKER"), ts.Label.Named("SETTLEMENT"), defender.Name.Named("DEFENDER"),
                        (origin?.Label ?? "?").Named("ORIGIN")).Resolve();
                    comp.chronicle.Record(ce, text, attacker, defender, ts, causeId: war?.chronicleId ?? -1);
                    Roots.Notify(ts, HomeNews.Plundered);
                }
            }
            else
            {
                r.attackerSurvivors = strength * Rand.Range(0.1f, 0.5f);
                target.garrison = Mathf.Max(0f, target.garrison - att * Rand.Range(0.2f, 0.5f));
                war?.AddScore(defender.loadID, strength - r.attackerSurvivors + 30f);
                ce = LWChronicleDefOf.LW_AttackRepelled;
                text = ce.text.Formatted(defender.Name.Named("DEFENDER"), ts.Label.Named("SETTLEMENT"), attacker.Name.Named("ATTACKER")).Resolve();
                comp.chronicle.Record(ce, text, defender, attacker, ts, causeId: war?.chronicleId ?? -1);
            }
            if (fa != null) fa.warWeariness = Mathf.Clamp01(fa.warWeariness + (r.attackerWon ? 0.01f : 0.04f));
            if (fd != null) fd.warWeariness = Mathf.Clamp01(fd.warWeariness + (r.attackerWon ? 0.05f : 0.01f));
            Tributaries.Notify_Attacked(target, attacker, r);
            Abroad.Notify_Battle(ts.ID, r.attackerWon, attacker, defender);
            if (r.captured) Survivors.Notify_SettlementFell(ts, attacker, defender, false, survivorKnown);
            if (Testing.BalanceCounters.On) Testing.BalanceCounters.Battle(attacker, target, r);
            return r;
        }
    }
}
