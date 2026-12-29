using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    internal enum OfferResult { Done, Retry, Moot }

    public enum PleaKind : byte { BuyFood, Refuge, Mercenary }

    /// <summary>
    /// Visitors act on their story: people from a starving town ask to buy food (meals, at a good price, paid by their
    /// faction), people from a sacked town ask that one of them may stay with the colony. A letter on the colony map with
    /// two answers; silence counts as no.
    /// </summary>
    public static class VisitorPleas
    {
        public const int Meals = 10;
        public const float PriceFactor = 1.5f;
        public static int StatPleas;

        /// <summary>Hourly, for each visiting group with a story: asks once, a few hours after arriving.</summary>
        public static void TryPlea(LivingWorldComponent comp, IncidentContext ctx, Lord lord)
        {
            if (ctx.pleaAsked || ctx.Fights || ctx.kind == ContextKind.Passing || Find.TickManager.TicksGame - ctx.createdTicks < GenDate.TicksPerHour * 3) return;
            var story = (HomeStory)ctx.story;
            if (story != HomeStory.Starving && story != HomeStory.Sacked && story != HomeStory.War) return;
            ctx.pleaAsked = true;
            if (!Rand.Chance(TestAlways ? 1f : 0.6f)) return;
            Map map = lord.Map;
            Faction f = lord.faction;
            if (story == HomeStory.Starving)
            {
                List<Thing> meals = ColonyMeals(map);
                int have = meals.Sum(t => t.stackCount);
                if (have < Meals) return;
                // Priced from the meals' base value (the cheapest kind the colony has), above the market.
                float price = meals.Min(t => t.def.BaseMarketValue) * Meals * PriceFactor;
                if (Testing.AutoTest.Active) LWLog.Message("[pleas] colony meals: " + string.Join(", ", meals.Select(t => $"{t.def.defName}x{t.stackCount}@{t.def.BaseMarketValue:F1}")));
                Send(PleaKind.BuyFood, lord, ctx, null, Commissions.RoundPrice(price));
            }
            else if (story == HomeStory.War)
            {
                // The war is at their town: they would hire the colony's best fighter for a few days.
                Pawn fighter = Mercenaries.BestFighter(map);
                if (fighter != null) Send(PleaKind.Mercenary, lord, ctx, fighter, Mercenaries.PayFor(map));
            }
            else
            {
                Pawn asker = lord.ownedPawns.Where(p => p.RaceProps.Humanlike && p.Spawned && !p.Downed && !p.mindState.wantsToTradeWithColony
                                                        && Figures.Of(p) == null && p.Faction?.leader != p && p.guest != null)
                    .OrderBy(p => p.ageTracker.AgeBiologicalYears).FirstOrDefault();
                if (asker != null) Send(PleaKind.Refuge, lord, ctx, asker, 0);
            }
        }

        /// <summary>Tests: every eligible group asks.</summary>
        public static bool TestAlways;

        /// <summary>The colony's meals, the cheapest first: visitors pay for the cheapest kind, and those are what they take.</summary>
        internal static List<Thing> ColonyMeals(Map map)
        {
            var list = new List<Thing>();
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree))
                // Proper meals only (pemmican counts as a "meal" by preference but is a sliver of one).
                if (t.def.ingestible != null && t.def.ingestible.IsMeal && t.GetStatValue(StatDefOf.Nutrition) >= 0.5f && t.Spawned && !t.IsForbidden(Faction.OfPlayer) && !t.Position.Fogged(map))
                    list.Add(t);
            return list.OrderBy(t => t.def.BaseMarketValue).ToList();
        }

        private static void Send(PleaKind kind, Lord lord, IncidentContext ctx, Pawn asker, int silver)
        {
            StatPleas++;
            var letter = (ChoiceLetter_VisitorPlea)LetterMaker.MakeLetter(LWLetterDefOf.LW_VisitorPlea);
            Faction f = lord.faction;
            letter.Label = ("LW_Plea_" + kind + "Label").Translate(ctx.originName);
            if (kind == PleaKind.Mercenary)
            {
                // How long the fighter is away, as the dispatch would estimate the walk (AwayDays): there and back,
                // the battle on arrival taking no day of its own. Three honest answers — unknown (no route),
                // under a day (a number exists, it is just below one) and whole days (one day stays singular).
                letter.Text = MercenaryText(AwayDays(lord, ctx, asker),
                    f.NameColored.Named("FACTION"), (ctx.originName ?? "?").Named("HOME"),
                    silver.Named("SILVER"), asker != null ? asker.Named("PAWN") : "?".Named("PAWN"));
            }
            else
            {
                var fac = f.NameColored.Named("FACTION");
                var home = (ctx.originName ?? "?").Named("HOME");
                var pa = asker != null ? asker.Named("PAWN") : "?".Named("PAWN");
                letter.Text = ("LW_Plea_" + kind + "Text").Translate(fac, home, Meals.Named("COUNT"), silver.Named("SILVER"), pa);
            }
            letter.lookTargets = asker != null ? new LookTargets(asker) : new LookTargets(lord.ownedPawns);
            letter.relatedFaction = f;
            letter.kind = kind;
            letter.faction = f;
            letter.asker = asker;
            letter.silver = silver;
            letter.homeId = ctx.originId;
            letter.map = lord.Map;
            letter.StartTimeout(GenDate.TicksPerDay);
            Find.LetterStack.ReceiveLetter(letter);
        }

        public static void Accept(ChoiceLetter_VisitorPlea l) => TryAccept(l);

        /// <summary>Days of the one-way walk, as the dispatch estimates it: <see cref="Abroad.PartyEta"/> is the
        /// straight-line estimate a launched party starts from (<see cref="WorldParty.TicksToArrive"/> at launch speed).
        /// The fighter is away that long there and the same back (the battle on arrival taking no day of its own).
        /// -1 when no honest number can be made (the home town cannot be resolved or reached); 0 when the walk is
        /// under a day — the number exists, it just rounds below one; otherwise the whole days.</summary>
        private static int AwayDays(Lord lord, IncidentContext ctx, Pawn asker)
        {
            if (asker?.MapHeld is not Map map || !map.Tile.Valid) return -1;
            if (Commissions.IssuerTown(ctx.originId, lord.faction) is not Settlement town || !town.Tile.Valid
                || town.Tile.Layer != map.Tile.Layer || !Find.WorldReachability.CanReach(map.Tile, town.Tile)) return -1;
            int days = Mathf.RoundToInt(Abroad.PartyEta(asker, town) / (float)GenDate.TicksPerDay);
            return days >= 1 ? days : 0;
        }

        /// <summary>The mercenary letter's answer about the trip, from the away estimate alone: -1 unknown
        /// (the NoRoute text), 0 under a day (the number exists, it is just below one), 1 singular ("~1 day",
        /// never "~1 days") and whole days plural (the round trip is twice the one-way walk).</summary>
        internal static string MercenaryText(int away, NamedArgument fac, NamedArgument home, NamedArgument silver, NamedArgument pa) =>
            away < 0 ? "LW_Plea_MercenaryTextNoRoute".Translate(fac, home, silver, pa)
            : away == 0 ? "LW_Plea_MercenaryTextShort".Translate(fac, home, silver, pa)
            : away == 1 ? "LW_Plea_MercenaryTextOne".Translate(fac, home, silver, pa)
            : "LW_Plea_MercenaryText".Translate(fac, home, silver, pa, (away * 2).Named("DAYS"), away.Named("GOING"), away.Named("BACK"));

        internal static OfferResult TryAccept(ChoiceLetter_VisitorPlea l)
        {
            if (l == null || !Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval ||
                l.map is not { Disposed: false } map || !Find.Maps.Contains(map) || !map.IsPlayerHome ||
                Commissions.IssuerTown(l.homeId, l.faction) is not Settlement town) return OfferResult.Moot;

            var home = town.GetComponent<CompSettlementLife>();
            if (l.kind == PleaKind.BuyFood)
            {
                List<Thing> meals = ColonyMeals(map);
                if (meals.Sum(t => t.stackCount) < Meals)
                {
                    MessageLines.Send("LW_Audit_Meals".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                    return OfferResult.Retry;
                }
                var fs = LivingWorldComponent.Instance.ExistingStateFor(l.faction);
                if (fs == null || l.silver <= 0 || !(fs.treasury >= l.silver)) return OfferResult.Moot;
                if (!Commissions.PaySilver(map, l.silver))
                {
                    MessageLines.Send("LW_Audit_Room".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                    return OfferResult.Retry;
                }
                fs.treasury -= l.silver;
                int left = Meals;
                foreach (Thing t in meals)
                {
                    int take = Mathf.Min(left, t.stackCount);
                    t.SplitOff(take).Destroy();
                    left -= take;
                    if (left == 0) break;
                }
                home.AddImport(LWDefOf.LW_Food, l.silver / PriceFactor / LWDefOf.LW_Food.silverPerUnit);
                home.fame = Mathf.Clamp(home.fame + 0.1f, -1f, 1f);
                return OfferResult.Done;
            }

            Pawn p = l.asker;
            if (p == null || p.Dead || !p.Spawned || p.Map != map || p.IsPrisoner) return OfferResult.Moot;
            if (l.kind == PleaKind.Mercenary)
            {
                if (p.Faction != Faction.OfPlayer || l.faction.HostileTo(Faction.OfPlayer)) return OfferResult.Moot;
                return Mercenaries.Hire(p, l.faction, town, l.silver) != null ? OfferResult.Done : OfferResult.Retry;
            }
            if (l.kind != PleaKind.Refuge || p.Faction != l.faction) return OfferResult.Moot;
            Roots.JoinRefugee(p, town);
            if (p.Faction != Faction.OfPlayer) return OfferResult.Retry;
            Legends.Add(p, "LW_Deed_Refuge".Translate(town.Label).Resolve());
            home.fame = Mathf.Clamp(home.fame + 0.15f, -1f, 1f);
            l.faction.TryAffectGoodwillWith(Faction.OfPlayer, 5, canSendMessage: false);
            MessageLines.Send("LW_Plea_RefugeJoined".Translate(p.Named("PAWN")), p, MessageTypeDefOf.PositiveEvent);
            return OfferResult.Done;
        }

        /// <summary>Why a plea can no longer be granted; asked after <see cref="TryAccept"/>, which changed nothing then. Null: no reason to name.</summary>
        internal static string MootReason(ChoiceLetter_VisitorPlea l)
        {
            if (l.map is not { Disposed: false } map || !Find.Maps.Contains(map) || !map.IsPlayerHome) return "LW_Moot_Colony".Translate().Resolve();
            if (Commissions.IssuerTown(l.homeId, l.faction) == null) return "LW_Moot_Town".Translate().Resolve();
            if (l.kind == PleaKind.BuyFood) return "LW_Moot_Silver".Translate().Resolve();
            if (l.kind == PleaKind.Mercenary && l.faction.HostileTo(Faction.OfPlayer)) return "LW_Moot_Hostile".Translate(l.faction.Name.Named("FACTION")).Resolve();
            return "LW_Moot_Asker".Translate((l.asker?.LabelShort ?? "?").Named("NAME")).Resolve();
        }

        internal static void Resolve(ChoiceLetter letter, OfferResult result, System.Func<string> why = null)
        {
            if (result == OfferResult.Retry) return;
            if (result == OfferResult.Moot)
                MessageLines.Send(why?.Invoke() is string reason ? "LW_Moot_Because".Translate(reason.Named("REASON")) : "LW_Audit_Moot".Translate(),
                    MessageTypeDefOf.RejectInput, historical: false);
            Find.LetterStack.RemoveLetter(letter);
        }
    }

    public class ChoiceLetter_VisitorPlea : ChoiceLetter
    {
        public PleaKind kind;
        public Faction faction;
        public Pawn asker;
        public int silver;
        public int homeId = -1;
        public Map map;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly || !Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval)
                {
                    yield return Option_Close;
                    yield break;
                }
                yield return new DiaOption(kind == PleaKind.BuyFood ? "LW_Plea_BuyFoodAccept".Translate(silver)
                    : kind == PleaKind.Mercenary ? "LW_Plea_MercenaryAccept".Translate(asker?.LabelShort ?? "?", silver)
                    : "LW_Plea_RefugeAccept".Translate(asker?.LabelShort ?? "?"))
                {
                    action = () =>
                    {
                        if (ArchivedOnly || TimeoutPassed) return;
                        VisitorPleas.Resolve(this, VisitorPleas.TryAccept(this), () => VisitorPleas.MootReason(this));
                    },
                    resolveTree = true,
                };
                yield return Option_Reject;
                yield return Option_Postpone;
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref kind, "kind");
            Scribe_References.Look(ref faction, "faction");
            Scribe_References.Look(ref asker, "asker");
            Scribe_Values.Look(ref silver, "silver");
            Scribe_Values.Look(ref homeId, "home", -1);
            Scribe_References.Look(ref map, "map");
        }
    }
}
