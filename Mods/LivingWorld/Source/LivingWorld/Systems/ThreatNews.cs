using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// What the player hears and sees of <see cref="TownThreats"/>, and of which towns (specs/town-threats.md, section 3): a letter or one line at the first sign, one line
    /// at the end, and in between the mark on the world map, a row on the Region page and a line on the town's tab. All of them take their words from here.
    /// </summary>
    internal static class ThreatNews
    {
        private const int SignSeed = 0x4c570bba, EndSeed = 0x4c570bbb, HelpSeed = 0x4c570bbf;
        /// <summary>A town that drove the attackers back lost more than this share of its soldiers: the end says what the fight cost.</summary>
        internal const float DearVictory = 0.15f;

        /// <summary>Tests: the colony was told of a first sign (the threat, its town, by a letter or by one line).</summary>
        internal static Action<TownThreat, CompSettlementLife, bool> TestSign;

        // ---- Whom it concerns ------------------------------------------------------------------------------------

        /// <summary>The key of why the colony is told of a threat to this town, or null: it holds the town, follows it or its faction, or a friend's town is near one of its homes. Never a town of its enemies.</summary>
        internal static string Reason(Settlement town)
        {
            if (Tuning.T == null || SimClock.InHistory || town?.Faction is not { IsPlayer: false } f || f.HostileTo(Faction.OfPlayer)) return null;
            if (Tributaries.HeldFor(town) != null) return "LW_Threat_Held";
            string reason = Sieges.TownReason(town, anyHome: true);
            // A siege alert says "which you follow" for both; here only for the town itself.
            return reason == "LW_SiegeAlert_Followed" && !Follows.Is(FollowKind.Town, town.ID) ? "LW_Threat_FollowedFaction" : reason;
        }

        /// <summary>The mark and the Region row: every town near a home of the colony and every followed or held one, friend or enemy.</summary>
        internal static bool Shown(Settlement town) =>
            town != null && (TownThreats.NearColony(town.Tile) || Follows.Is(FollowKind.Town, town.ID) || town.Faction != null && Follows.Is(FollowKind.Faction, town.Faction.loadID)
                || Tributaries.HeldFor(town) != null);

        /// <summary>The open threats that are shown, with their towns (at most <see cref="TownThreats.MaxOpen"/>).</summary>
        internal static IEnumerable<(TownThreat threat, CompSettlementLife town)> ShownNow()
        {
            if (SimClock.InHistory || !TownThreats.Enabled || LivingWorldComponent.Instance is not { preparedForRemoval: false, lw_townThreats: { } list }) yield break;
            // Asked at every repaint: a town that is gone must not have the index of all objects built again each tick, as TownThreats.Town would.
            foreach (TownThreat r in list)
                if ((LivingWorldComponent.InspectObjectById(r.townId) as Settlement)?.GetComponent<CompSettlementLife>() is { Active: true } life && Shown(life.Settlement)) yield return (r, life);
        }

        // ---- The words -------------------------------------------------------------------------------------------

        internal static string Attackers(TownThreat r)
        {
            if (r.kind == TownThreatKind.Insects) return "LW_Threat_Insects".Translate().Resolve();
            if (r.kind == TownThreatKind.Mechanoids) return "LW_Threat_Mechanoids".Translate().Resolve();
            return DefDatabase<PawnKindDef>.GetNamedSilentFail(r.animal ?? "") is { } animal
                ? "LW_Threat_Manhunters".Translate(animal.GetLabelPlural().Named("ANIMALS")).Resolve() : "LW_Threat_ManhuntersAny".Translate().Resolve();
        }

        /// <summary>"Mad wargs near Oakford", in the fight "Mad wargs attack Oakford", and "Oakford is safe" when the attackers are beaten or driven off and the colony's people are still there.</summary>
        internal static string Headline(TownThreat r, Settlement town) =>
            (HelpMaps.VisitOf(r) is { } visit && HelpMaps.Safe(visit) ? "LW_Threat_Safe" : r.phase == TownThreatPhase.Warning ? "LW_Threat_Near" : "LW_Threat_Attack").Translate(Attackers(r).Named("ATTACKERS"), town.Label.Named("TOWN")).Resolve().CapitalizeFirst();

        /// <summary>The tick the state changes next: the attack, then the end of the fight.</summary>
        internal static int NextTick(TownThreat r) => r.phase == TownThreatPhase.Warning ? r.fightTick : r.endTick;

        /// <summary>"attack in 20 hours", in the fight "fight ends in 31 hours", and while the colony's people are in the town that they are: its fight waits for them.</summary>
        internal static string State(TownThreat r, int now) => HelpMaps.VisitOf(r) is { } visit
            ? (visit.result == HelpResult.Open ? "LW_Threat_HelpFighting" : "LW_Threat_HelpStill").Translate().Resolve()
            : (r.phase == TownThreatPhase.Warning ? "LW_Threat_AttackIn" : "LW_Threat_EndsIn").Translate(OpenMatters.Left(NextTick(r) - now).Named("LEFT")).Resolve();

        /// <summary>What is left of the defence the town began the fight with, in percent; it falls to the end. -1 before the fight.</summary>
        internal static int DefenceLeft(TownThreat r, int now) =>
            r.phase == TownThreatPhase.Fight && r.defence > 0f ? Mathf.RoundToInt(100f * Mathf.Clamp01(r.DefenceAt(now) / r.defence) * (1f - r.wentDefence)) : -1;

        /// <summary>How the town stands: before the fight how full its garrison is, in the fight what is left of its defence. Null while the colony's people are there: its map shows it.</summary>
        internal static string Strength(TownThreat r, CompSettlementLife town, int now) => HelpMaps.VisitOf(r) != null ? null
            : (DefenceLeft(r, now) is >= 0 and int left ? "LW_Threat_Defence".Translate((left / 100f).ToStringPercent().Named("SHARE"))
                : "LW_Threat_Garrison".Translate(Mathf.Clamp01(TownMaps.RawStrength(town)).ToStringPercent().Named("SHARE"))).Resolve();

        /// <summary>All of it: the town's tab and the tooltip of the mark.</summary>
        internal static string Line(TownThreat r, CompSettlementLife town, int now) => Headline(r, town.Settlement) + ": " + State(r, now) + Note(r, town, now);

        /// <summary>" · garrison at 90% of full strength", or nothing.</summary>
        internal static string Note(TownThreat r, CompSettlementLife town, int now) => Strength(r, town, now) is { } strength ? " · " + strength : "";

        /// <summary>What the Region page has to follow besides: how the colony's visit there stands and whether the attackers are beaten, -2 while it is in another town, -1 when it is in none.</summary>
        internal static int HelpState(TownThreat r) => HelpMaps.VisitOf(r) is { } visit ? (int)visit.result + (HelpMaps.Safe(visit) ? 100 : 0) : HelpMaps.OpenTown(LivingWorldComponent.Instance) != null ? -2 : -1;

        /// <summary>
        /// Whether the colony can go there and join in, and whether a caravan from home would come before the fight ends: a paragraph of the letter, or in <paramref name="brief"/> words for the
        /// row. Null when there is nothing to offer: for insects and mechanoids, a town that cannot be helped, and while the colony's people are there.
        /// </summary>
        internal static string Offer(TownThreat r, Settlement town, int now, bool brief)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (HelpMaps.Refusal(comp, town, now, slot: false) != null) return null;
            if (HelpMaps.OpenTown(comp) is { } other)
                return brief ? null : "LW_Threat_Offer_Slot".Translate(town.Label.Named("TOWN"), other.Label.Named("OTHER")).Resolve();
            CaravanEta.Estimate e = CaravanEta.FromHome(town.Tile);
            NamedArgument left = OpenMatters.Left(r.endTick - now).Named("LEFT");
            if (!e.Valid) return brief ? null : "LW_Threat_Offer_NoHome".Translate(left).Resolve();
            if (!e.reachable) return (brief ? "LW_Matter_CaravanNoWay" : "LW_Threat_Offer_NoWay").Translate().Resolve();
            bool inTime = CaravanEta.InTime(e.ticks, r.endTick - now);
            return (brief ? inTime ? "LW_Matter_CaravanInTime" : "LW_Matter_CaravanLate" : inTime ? "LW_Threat_Offer" : "LW_Threat_Offer_Late")
                .Translate(e.home.Parent.Label.Named("COLONY"), OpenMatters.Left(e.ticks).Named("CARAVAN"), left).Resolve();
        }

        /// <summary>The line on the tab of every threatened town, or null.</summary>
        internal static string TownLine(CompSettlementLife town) =>
            town != null && TownThreats.Enabled && TownThreats.Of(LivingWorldComponent.Instance, town.parent.ID) is { } r ? Line(r, town, Find.TickManager.TicksGame) : null;

        /// <summary>The letter of a first sign: who and when, what the town can lose, and what the player can do about it.</summary>
        internal static (string label, string text) Letter(TownThreat r, Settlement town, string reason)
        {
            string sign = r.kind switch
            {
                TownThreatKind.Manhunters => "LW_Threat_Sign_Manhunters",
                TownThreatKind.Insects => "LW_Threat_Sign_Insects",
                _ => "LW_Threat_Sign_Mechanoids",
            };
            string text = sign.Translate(Attackers(r).Named("ATTACKERS"), town.Label.Named("TOWN"), reason.Translate(town.Faction.Name.Named("DEFENDER")).Named("REASON")).Resolve().CapitalizeFirst();
            List<Pawn> formers = Figures.FormersOf(town);
            if (formers.Count > 0) text += " " + ("LW_Threat_Former" + (formers.Count == 1 ? "_One" : "")).Translate(formers.Select(p => p.LabelShort).ToCommaList(useAnd: true).Named("NAMES")).Resolve();
            text += "\n\n" + "LW_Threat_Times".Translate(OpenMatters.Left(r.fightTick - r.startTick).Named("WARNING"), OpenMatters.Left(r.endTick - r.fightTick).Named("FIGHT")).Resolve()
                + "\n\n" + "LW_Threat_Stake".Translate().Resolve();
            if (Offer(r, town, Find.TickManager.TicksGame, brief: false) is { } offer) text += "\n\n" + offer;
            if (LivingWorldMod.Settings.marketPrices && !Sides.ShutTo(town.Faction)) text += "\n\n" + "LW_Threat_SellFood".Translate().Resolve();
            return (Headline(r, town), text + "\n\n" + "LW_Threat_Where".Translate(town.Label.Named("TOWN")).Resolve());
        }

        /// <summary>What the fight took: "7 people, 52% of its soldiers and 31% of its food", each share of what the town had when it began. Null when it took nothing worth a word.</summary>
        internal static string Losses(TownThreat r)
        {
            var parts = new List<string>();
            int people = Mathf.RoundToInt(r.LostPeople);
            if (people > 0) parts.Add(CountLabel.Of("LW_Count_People", people));
            Share("LW_Threat_Soldiers", r.LostGarrisonShare);
            Share("LW_Threat_Food", r.LostFoodShare);
            return parts.Count == 0 ? null : parts.ToCommaList(useAnd: true);

            void Share(string key, float share)
            {
                if (share >= 0.005f) parts.Add(key.Translate(share.ToStringPercent().Named("SHARE")).Resolve());
            }
        }

        /// <summary>
        /// How it ended and what it cost, in one line; after a victory only when it was dear. What the player gets for food there is told only when the loss raised it above
        /// the usual price (never with market prices off: the factor is 1), and that a town the player holds pays less tribute only when its next payment is less.
        /// </summary>
        internal static string Result(TownThreat r, CompSettlementLife town, bool won)
        {
            string losses = won && !(r.LostGarrisonShare > DearVictory) ? null : Losses(r);
            string text = ((won ? "LW_Threat_Won" : "LW_Threat_Lost") + (losses == null ? "" : "_Cost")).Translate(town.Settlement.Label.Named("TOWN"), Attackers(r).Named("ATTACKERS"),
                (losses ?? "").Named("LOSSES")).Resolve();
            if (won) return text;
            if (r.LostFood > 0f && !Sides.ShutTo(town.Settlement.Faction))
            {
                CommodityDef food = LWDefOf.LW_Food;
                float factor = MarketTrade.PlayerFactorAt(town, food, playerBuys: false);
                string price = factor.ToString("F1");
                if (factor > 1.05f && price != MarketTrade.SellFactorBefore(town, food, r.LostFood).ToString("F1")) text += " " + "LW_Threat_FoodPrice".Translate(price.Named("FACTOR")).Resolve();
            }
            return SmallerTribute(r, town) ? text + " " + "LW_Threat_Tribute".Translate().Resolve() : text;
        }

        /// <summary>The lost fight made the next tribute of a held town smaller: the estimate of now against the one with the lost people and the lost prosperity put back.</summary>
        private static bool SmallerTribute(TownThreat r, CompSettlementLife town)
        {
            if (Tributaries.HeldFor(town.Settlement) is not { } held) return false;
            int after = Tributaries.EstimateNextPayment(held, out GoodsPick _);
            (float population, float prosperity) = (town.population, town.prosperity);
            try
            {
                town.population += r.LostPeople;
                town.prosperity += TownThreats.TuningOf(r.kind).prosperity;
                return after < Tributaries.EstimateNextPayment(held, out GoodsPick _);
            }
            finally
            {
                (town.population, town.prosperity) = (population, prosperity);
            }
        }

        // ---- The news --------------------------------------------------------------------------------------------

        /// <summary>The first sign: a letter, or one silent line when the day's letter or the day's alerts are used up. Nothing more is sent before the end.</summary>
        internal static void Notify_Started(TownThreat r, CompSettlementLife town) => Tell("town threat news: ", Gen.HashCombineInt(SignSeed, r.id), () =>
        {
            Settlement s = town.Settlement;
            if (Reason(s) is not { } reason) return;
            bool letter = Sieges.TakeThreatLetterSlot(GenDate.DaysPassed);
            if (letter)
            {
                (string label, string text) = Letter(r, s, reason);
                Find.LetterStack.ReceiveLetter(label, text, LetterDefOf.NegativeEvent, s, s.Faction);
            }
            else MessageLines.Send(Headline(r, s) + ": " + State(r, r.startTick) + ".", s, MessageTypeDefOf.SilentInput);
            r.told = true;
            TestSign?.Invoke(r, town, letter);
        });

        /// <summary>
        /// The fight is over: one line to a colony that was told of the first sign or was there, unless the town is its own or its enemy's by now. After a victory it had a good share in, the
        /// town's thanks stand in its place (<see cref="HelpMaps.Thank"/>); a town that is in other hands or an enemy's by then has none, and the player is told why. When the colony attacks the
        /// town itself, the threat ends there and then, and the player is told so, of an enemy's town too when they saw its mark. A threat that ends in another way (the town gone, the setting off,
        /// the colony turned on the town from within) has nothing to tell.
        /// </summary>
        /// <param name="visit">The colony's visit that ended it, if one did.</param>
        internal static void Notify_Ended(TownThreat r, CompSettlementLife town, string why, HelpMap visit = null)
        {
            if (why == "attacked" && town != null && !SimClock.InHistory && (r.told || Shown(town.Settlement)))
                Tell("town threat gone: ", Gen.HashCombineInt(EndSeed, r.id), () =>
                    MessageLines.Send("LW_Threat_Gone".Translate(Attackers(r).Named("ATTACKERS"), town.Settlement.Label.Named("TOWN")).Resolve(), town.Settlement, MessageTypeDefOf.NeutralEvent));
            if (town == null || !(r.told || r.visited) || SimClock.InHistory || why is not ("won" or "lost") || town.Settlement.Faction is not { IsPlayer: false } f) return;
            bool won = why == "won", hostile = f.HostileTo(Faction.OfPlayer), earned = won && HelpMaps.Earned(visit);
            if (hostile && !earned) return;
            Tell("town threat result: ", Gen.HashCombineInt(EndSeed, r.id), () =>
            {
                Settlement s = town.Settlement;
                NamedArgument name = s.Label.Named("TOWN"), attackers = Attackers(r).Named("ATTACKERS"), defender = f.Name.Named("DEFENDER");
                if (hostile || earned && f.loadID != visit.ownerId)
                {
                    MessageLines.Send((hostile ? "LW_Help_NoThanks_Hostile" : "LW_Help_NoThanks").Translate(name, attackers, defender).Resolve(), s, MessageTypeDefOf.NeutralEvent);
                    return;
                }
                if (earned) HelpMaps.Thank(visit, r, town, Attackers(r));
                else
                {
                    // The town's soldiers were gone, and the colony's people did the rest, but too little of the whole for thanks.
                    string text = won && visit is { result: HelpResult.Fallen, damageByColony: > 0f } && Losses(r) is { } losses
                        ? "LW_Help_Fallen_Won".Translate(name, attackers, losses.Named("LOSSES")).Resolve() : Result(r, town, won);
                    MessageLines.Send(text, s, won ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.NegativeEvent);
                }
                ChronicleEventDef def = earned ? LWChronicleDefOf.LW_ColonySavedTown : won ? LWChronicleDefOf.LW_ThreatHeld : LWChronicleDefOf.LW_ThreatLost;
                LivingWorldComponent.Instance.chronicle.RecordIfAvailable(def, def.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), s.Label.Named("SETTLEMENT"), attackers, defender).Resolve(),
                    earned ? Faction.OfPlayer : f, earned ? f : null, s, involvesPlayer: earned, silent: true);
            });
        }

        /// <summary>How the fight on the help map came out, told to the people who are still on it; the end is told when the map is closed.</summary>
        internal static void Notify_HelpJudged(HelpMap visit, Map map)
        {
            if (map.Parent is not Settlement town || TownThreats.Of(LivingWorldComponent.Instance, town.ID) is not { } r || r.id != visit.threatId) return;
            bool held = visit.result == HelpResult.Held || visit.driven;
            string key = held ? "LW_Help_Held" : visit.result switch
            {
                HelpResult.Fallen => HelpMaps.Standing(visit, map).attackers > 0 ? "LW_Help_Fallen" : "LW_Help_Fallen_Both",
                HelpResult.Left => "LW_Help_Left",
                _ => null, // the game tells of the enmity itself
            };
            if (key == null) return;
            Tell("help map result: ", Gen.HashCombineInt(Gen.HashCombineInt(HelpSeed, r.id), Find.TickManager.TicksGame), () => MessageLines.Send(key.Translate(town.Label.Named("TOWN"), Attackers(r).Named("ATTACKERS")).Resolve(),
                new TargetInfo(visit.rect.CenterCell, map), held ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.NegativeEvent));
        }

        /// <summary>A message draws its id from the game's random numbers, and a sound its grain: in a scope of their own, seeded by the threat (and the tick, where one can bring two) so that no two messages get the same id. Never throws.</summary>
        internal static void Tell(string what, int seed, Action news)
        {
            Rand.PushState(seed);
            try
            {
                news();
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce(what + e, 0x4c570bbc);
            }
            finally
            {
                Rand.PopState();
            }
        }
    }
}
