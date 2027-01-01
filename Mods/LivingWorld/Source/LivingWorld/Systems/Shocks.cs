using System;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Random fortunes and misfortunes of settlements: plague, blight, a great fair. Keeps the world from settling.</summary>
    public static class Shocks
    {
        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (!LivingWorldMod.Settings.simulateEconomy) return;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                Settlement st = s.Settlement;
                BiomeDef biome = st.Tile.Tile?.PrimaryBiome;
                float wet = biome == null ? 0.5f : Mathf.Clamp01(biome.plantDensity);
                float pollution = Pollution.TileValue(s);
                // Plague: crowded, wet places suffer most.
                if (Rand.Chance(PlagueChance(s, pace, wet, pollution)))
                {
                    Plague(comp, s, Rand.Range(0.08f, 0.18f), pollution);
                }
                // Blight: fields fail, food stores rot.
                else if (Rand.Chance(0.0004f * pace * (0.3f + wet)))
                {
                    s.stock[LWDefOf.LW_Food.index] *= 0.35f;
                    s.prosperity = Mathf.Clamp01(s.prosperity - 0.05f);
                    Record(comp, LWChronicleDefOf.LW_Blight, st, 0);
                }
                // The yearly fair: prosperous towns hold it in their harvest season and draw traders from all around.
                if (s.HoldsFairs && !s.FairOn && FactionState.Since(SimClock.Now, s.lastFairTicks) > GenDate.TicksPerDay * 30)
                {
                    Twelfth now = s.TwelfthNow;
                    Twelfth fair = s.FairTwelfth;
                    if (now == fair) StartFair(comp, s);
                    else if (now.NextTwelfth() == fair) AnnounceFair(comp, s, fair);
                }
            }
        }

        internal static void Plague(LivingWorldComponent comp, CompSettlementLife s, float share, float pollution)
        {
            if (Sickness.On)
            {
                Sickness.Begin(s, share, pollution: pollution);
                return;
            }
            float lost = Mathf.Min(s.population * share, Mathf.Max(0f, s.population - Tuning.T.minPopulation));
            s.population -= lost;
            s.prosperity = Mathf.Clamp01(s.prosperity - 0.12f);
            s.garrison *= 0.85f;
            Record(comp, LWChronicleDefOf.LW_Plague, s.Settlement, Mathf.RoundToInt(lost), pollution);
        }

        /// <summary>The daily plague chance after tile pollution.</summary>
        internal static float PlagueChance(CompSettlementLife s, float pace, float wet, float pollution)
        {
            float chance = Tuning.T.plagueChance * pace * (0.5f + s.Tier.order * 0.5f) * (0.5f + wet) * Pollution.PlagueFactor(s, pollution);
            return Sickness.On && Sickness.Nearby(s.Settlement) ? 2f * chance : chance;
        }

        public const float FairInviteRange = 20f;

        /// <summary>A week-long fair: the town prospers, and a friendly colony nearby is invited to come and trade.</summary>
        public static void StartFair(LivingWorldComponent comp, CompSettlementLife s)
        {
            Settlement st = s.Settlement;
            s.lastFairTicks = SimClock.Now;
            s.prosperity = Mathf.Clamp01(s.prosperity + 0.05f);
            s.recentTrade += s.population * 0.5f;
            // Game time stands still during the pre-landing history: a fair then is over by the time the colony lands.
            if (SimClock.InHistory) return;
            s.fairUntilTicks = Find.TickManager.TicksGame + GenDate.TicksPerDay * 7;
            st.trader?.TryDestroyStock(); // the fair's market: fresh goods for the next visitor
            // Fairs are yearly routine: only one near the colony makes the chronicle (and invites a friendly colony).
            Map home = Neighbourhood.Home;
            if (home == null || Find.WorldGrid.ApproxDistanceInTiles(home.Tile, st.Tile) > Neighbourhood.Radius(home.Tile, FairInviteRange)) return;
            Record(comp, LWChronicleDefOf.LW_GreatFair, st, 0);
            if (st.Faction.HostileTo(Faction.OfPlayer) || Sides.ShutTo(st.Faction)) return;
            Find.LetterStack.ReceiveLetter("LW_FairLabel".Translate(st.Label), (LivingWorldMod.Settings.marketPrices ? "LW_FairText" : "LW_Audit_FairOff")
                .Translate(st.Label.Named("SETTLEMENT"), st.Faction.NameColored.Named("FACTION"),
                GenDate.DateFullStringAt(GenTicks.TicksAbs, Find.WorldGrid.LongLatOf(st.Tile)).Named("DATE"), 7.Named("DAYS"), Mathf.RoundToInt((1f - FairPriceMultiplier(true)) * 100f).Named("PCT")), LetterDefOf.PositiveEvent, st, st.Faction);
        }

        /// <summary>Advance notice of a nearby friendly town's fair.</summary>
        private static void AnnounceFair(LivingWorldComponent comp, CompSettlementLife s, Twelfth fair)
        {
            Settlement st = s.Settlement;
            if (SimClock.InHistory || comp.preparedForRemoval || st?.Faction == null
                || FactionState.Since(SimClock.Now, s.fairNoticeTicks) < GenDate.TicksPerDay * 30 || st.Faction.HostileTo(Faction.OfPlayer)) return;
            Map home = Neighbourhood.Home;
            if (home == null || Find.WorldGrid.ApproxDistanceInTiles(home.Tile, st.Tile) > Neighbourhood.Radius(home.Tile, FairInviteRange)) return;
            s.fairNoticeTicks = SimClock.Now;

            int gameTicks = GenTicks.TicksGame;
            long absTicks = GenTicks.TicksAbs;
            Vector2 longLat = Find.WorldGrid.LongLatOf(st.Tile);
            if (ExpectedFairCheck(gameTicks, absTicks, comp.lastDailyTick, s.lastFairTicks, longLat.x, fair) is not long check || Sickness.ShutAt(s, check)) return;
            long openingAbs = absTicks + (check - gameTicks);
            ChronicleEventDef def = LWChronicleDefOf.LW_FairPlanned;
            comp.chronicle.RecordIfAvailable(def, def.text.Formatted(st.Label.Named("SETTLEMENT"), st.Faction.Name.Named("FACTION"),
                GenDate.DateFullStringAt(openingAbs, longLat).Named("DATE")).Resolve(), st.Faction, wo: st, fairOpeningTick: check);
        }

        internal static long? ExpectedFairCheck(int gameTicks, long absTicks, int lastDailyTick, int lastFairTicks, float longitude, Twelfth fair)
        {
            const int day = GenDate.TicksPerDay, twelfth = GenDate.TicksPerTwelfth, hour = GenDate.TicksPerHour;
            long localTicks = absTicks + GenDate.LocalTicksOffsetFromLongitude(longitude);
            long start = gameTicks + GenMath.PositiveMod((long)fair * twelfth - localTicks, GenDate.TicksPerYear);

            // WorldComponentTick checks hourly at phase 7 and requires a full day since the last daily step.
            long nextDaily = Math.Max(gameTicks + 1L, lastDailyTick < 0 ? 0 : lastDailyTick + (long)day);
            nextDaily += GenMath.PositiveMod(7 - nextDaily, hour);
            long eligible = Math.Max(nextDaily, Math.Max(start, lastFairTicks + 30L * day + 1));
            long check = eligible + GenMath.PositiveMod(nextDaily - eligible, day);
            return check < start + twelfth ? check : null;
        }

        /// <summary>Fair prices for the player: buy cheaper, sell dearer.</summary>
        public static float FairPriceMultiplier(bool playerBuys) => playerBuys ? 0.9f : 1.1f;

        internal static string PlagueText(Settlement s, int count, float pollution)
        {
            if (Dlc.Xenotypes && pollution >= Tuning.T.pollutionChronicle)
                return "LW_PlaguePollution".Translate(s.Label.Named("SETTLEMENT"), s.Faction.Name.Named("FACTION"), count.Named("COUNT")).Resolve();
            return LWChronicleDefOf.LW_Plague.text.Formatted(s.Label.Named("SETTLEMENT"), s.Faction.Name.Named("FACTION"), count.Named("COUNT")).Resolve();
        }

        private static void Record(LivingWorldComponent comp, ChronicleEventDef def, Settlement s, int count, float pollution = 0f)
        {
            string text = def == LWChronicleDefOf.LW_Plague ? PlagueText(s, count, pollution)
                : def.text.Formatted(s.Label.Named("SETTLEMENT"), s.Faction.Name.Named("FACTION"), count.Named("COUNT")).Resolve();
            comp.chronicle.Record(def, text, s.Faction, wo: s);
        }
    }
}
