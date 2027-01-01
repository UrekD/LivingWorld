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
    /// a choice of answers. Silence counts as no.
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
                if (meals.Sum(t => t.stackCount) < Meals) return;
                if (Testing.AutoTest.Active) LWLog.Message("[pleas] colony meals: " + string.Join(", ", meals.Select(t => $"{t.def.defName}x{t.stackCount}@{t.def.BaseMarketValue:F1}")));
                Send(PleaKind.BuyFood, lord, ctx, null, FoodPrice(meals));
            }
            else if (story == HomeStory.War)
            {
                // The war is at their town: they would hire the colony's best fighter for a few days.
                // A contract starts from a settlement (see Hire): no offer to a gravship landed in orbit or on a site.
                Pawn fighter = map.Parent is Settlement ? Mercenaries.BestFighter(map) : null;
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

        /// <summary>The colony's meals, the cheapest first: the order in which visitors take them.</summary>
        internal static List<Thing> ColonyMeals(Map map)
        {
            var list = new List<Thing>();
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree))
                // Proper meals only (pemmican counts as a "meal" by preference but is a sliver of one).
                if (t.def.ingestible != null && t.def.ingestible.IsMeal && t.GetStatValue(StatDefOf.Nutrition) >= 0.5f && t.Spawned && !t.IsForbidden(Faction.OfPlayer) && !t.Position.Fogged(map))
                    list.Add(t);
            return list.OrderBy(t => t.def.BaseMarketValue).ToList();
        }

        /// <summary>The ten meals the visitors would take now.</summary>
        private static IEnumerable<(Thing meal, int count)> Taken(List<Thing> meals)
        {
            int left = Meals;
            foreach (Thing t in meals)
            {
                int take = Mathf.Min(left, t.stackCount);
                if (take <= 0) yield break;
                left -= take;
                yield return (t, take);
            }
        }

        /// <summary>What those ten are worth at base value, above the market.</summary>
        private static int FoodPrice(List<Thing> meals) =>
            Commissions.RoundPrice(Taken(meals).Sum(x => x.meal.def.BaseMarketValue * x.count) * PriceFactor);

        private static TaggedString PleaText(PleaKind kind, Faction f, string home, int silver, Pawn asker) =>
            ("LW_Plea_" + kind + "Text").Translate(f.NameColored.Named("FACTION"), (home ?? "?").Named("HOME"), Meals.Named("COUNT"),
                silver.Named("SILVER"), asker != null ? asker.Named("PAWN") : "?".Named("PAWN"));

        /// <summary>The visitors who asked, while one of them can still carry the food home to the town the letter is from.</summary>
        private static IncidentContext Carriers(ChoiceLetter_VisitorPlea l)
        {
            if (l.lookTargets == null) return null;
            foreach (GlobalTargetInfo target in l.lookTargets.targets)
                if (target.Thing is Pawn { Spawned: true, Dead: false, Downed: false } p && p.Map == l.map && p.Faction == l.faction
                    && Bridge.ContextOf(p.GetLord()) is { } ctx && ctx.originId == l.homeId) return ctx;
            return null;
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
            else letter.Text = PleaText(kind, f, ctx.originName, silver, asker);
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

        internal static OfferResult TryAccept(ChoiceLetter_VisitorPlea l, Pawn fighter = null)
        {
            if (l == null || !Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval ||
                l.map is not { Disposed: false } map || !Find.Maps.Contains(map) || !map.IsPlayerHome ||
                Commissions.IssuerTown(l.homeId, l.faction) is not Settlement town) return OfferResult.Moot;

            var home = town.GetComponent<CompSettlementLife>();
            if (l.kind == PleaKind.BuyFood)
            {
                if (Carriers(l) is not { } group) return OfferResult.Moot;
                List<Thing> meals = ColonyMeals(map);
                if (meals.Sum(t => t.stackCount) < Meals)
                {
                    MessageLines.Send("LW_Audit_Meals".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                    return OfferResult.Retry;
                }
                var fs = LivingWorldComponent.Instance.ExistingStateFor(l.faction);
                int price = FoodPrice(meals);
                if (fs == null || price <= 0 || !(fs.treasury >= price)) return OfferResult.Moot;
                if (price != l.silver)
                {
                    // Other meals are the cheapest ten now: the player agrees to the new price first.
                    l.silver = price;
                    l.Text = PleaText(l.kind, l.faction, town.Label, price, null);
                    MessageLines.Send("LW_Plea_BuyFoodPrice".Translate(price.Named("SILVER")), MessageTypeDefOf.RejectInput, historical: false);
                    return OfferResult.Retry;
                }
                if (!Commissions.PaySilver(map, l.silver))
                {
                    MessageLines.Send("LW_Audit_Room".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                    return OfferResult.Retry;
                }
                fs.treasury -= l.silver;
                foreach ((Thing meal, int count) in Taken(meals).ToList())
                {
                    group.lw_food += meal.def.BaseMarketValue * count / LWDefOf.LW_Food.silverPerUnit;
                    meal.SplitOff(count).Destroy();
                }
                home.fame = Mathf.Clamp(home.fame + 0.1f, -1f, 1f);
                return OfferResult.Done;
            }

            if (l.kind == PleaKind.Mercenary)
            {
                if (l.faction.HostileTo(Faction.OfPlayer)) return OfferResult.Moot;
                // Losing a candidate need not cost the colony the offer. Never dispatch from another map.
                fighter ??= l.asker;
                if (fighter?.Map != map || fighter.IsPrisoner)
                {
                    MessageLines.Send("LW_Travel_Offer".Translate(fighter?.LabelShort ?? "?"), MessageTypeDefOf.RejectInput, historical: false);
                    return OfferResult.Retry;
                }
                return Mercenaries.Hire(fighter, l.faction, town, l.silver) != null ? OfferResult.Done : OfferResult.Retry;
            }
            Pawn p = l.asker;
            if (p == null || p.Dead || !p.Spawned || p.Map != map || p.IsPrisoner) return OfferResult.Moot;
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
            if (l.kind == PleaKind.BuyFood && Carriers(l) == null) return "LW_Moot_Visitors".Translate().Resolve();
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

    public class ChoiceLetter_VisitorPlea : ChoiceLetter_Fighter
    {
        protected override Pawn Fighter => kind == PleaKind.Mercenary ? asker : null;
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
                var accept = new DiaOption(kind == PleaKind.BuyFood ? "LW_Plea_BuyFoodAccept".Translate(silver)
                    : kind == PleaKind.Mercenary ? "LW_Plea_MercenaryAccept".Translate(asker?.LabelShort ?? "?", silver)
                    : "LW_Plea_RefugeAccept".Translate(asker?.LabelShort ?? "?"))
                {
                    action = () => Answer(),
                    resolveTree = true,
                };
                if (kind == PleaKind.Mercenary && (ContractBlocker() ?? FighterBlocker(asker, map.mapPawns.FreeAdultColonistsSpawned) ?? DepartureBlocker()) is string reason)
                    accept.Disable(reason);
                yield return accept;
                if (kind == PleaKind.Mercenary)
                {
                    // Keep the letter paused underneath. Dismissing the menu leaves every answer available.
                    var choose = new DiaOption("LW_Plea_OtherFighter".Translate());
                    choose.action = () =>
                    {
                        if (ArchivedOnly || TimeoutPassed) return;
                        Find.WindowStack.Add(new FloatMenu(FighterOptions(choose.dialog)));
                    };
                    yield return choose;
                }
                yield return Option_Reject;
                yield return Option_Postpone;
            }
        }

        private void Answer(Pawn fighter = null, Window dialog = null)
        {
            if (ArchivedOnly || TimeoutPassed || dialog is { IsOpen: false }) return;
            var result = VisitorPleas.TryAccept(this, fighter);
            VisitorPleas.Resolve(this, result, () => VisitorPleas.MootReason(this));
            if (result != OfferResult.Retry) dialog?.Close();
        }

        private string ContractBlocker()
        {
            if (map is not { Disposed: false } || !Find.Maps.Contains(map) || !map.IsPlayerHome
                || Commissions.IssuerTown(homeId, faction) == null || faction.HostileTo(Faction.OfPlayer))
                return "LW_Moot_Because".Translate(VisitorPleas.MootReason(this).Named("REASON")).Resolve();
            return null;
        }

        private string FighterBlocker(Pawn pawn, ICollection<Pawn> adults)
        {
            if (pawn?.MapHeld != null && pawn.MapHeld != map) return "LW_Travel_Offer".Translate(pawn.LabelShort).Resolve();
            if (Mercenaries.HireBlocker(pawn, adults) is string key) return key.Translate(pawn?.LabelShort ?? "?").Resolve();
            return null;
        }

        private string DepartureBlocker() => map.Parent is Settlement ? PartyBudget.PlayerBlocker()
            : "LW_Moot_Because".Translate("LW_Moot_Colony".Translate().Named("REASON")).Resolve();

        private List<FloatMenuOption> FighterOptions(Window dialog)
        {
            if (ContractBlocker() is string reason) return [new FloatMenuOption(reason, null)];

            var adults = map.mapPawns.FreeAdultColonistsSpawned.ToHashSet();
            var rows = new List<(int chance, FloatMenuOption option)>();
            string unavailable = DepartureBlocker();
            foreach (Pawn pawn in map.mapPawns.FreeColonists.ToList())
            {
                string weapon = pawn.equipment?.Primary?.LabelNoCount ?? "LW_Fighter_Unarmed".Translate().Resolve();
                string label = "LW_Fighter_Equipment".Translate(pawn.LabelShort, weapon).Resolve();
                if ((FighterBlocker(pawn, adults) ?? unavailable) is string why)
                {
                    rows.Add((-1, new FloatMenuOption(label + "\n" + why, null)));
                    continue;
                }
                var risk = FighterRisk.For(pawn);
                rows.Add((risk.Unhurt, new FloatMenuOption(label + "\n" + risk.ContractOutlook.Resolve(), () => Answer(pawn, dialog))));
            }
            if (rows.Count == 0) return [new FloatMenuOption("LW_Travel_Gone".Translate(), null)];
            return rows.OrderByDescending(row => row.chance).Select(row => row.option).ToList();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref kind, "kind");
            Scribe_References.Look(ref faction, "faction");
            Scribe_References.Look(ref asker, "asker");
            Scribe_Values.Look(ref silver, "silver");
            Scribe_Values.Look(ref homeId, "home", -1);
            // The archive can outlive the colony that received the plea.
            Map savedMap = Scribe.mode == LoadSaveMode.Saving && !Find.Maps.Contains(map) ? null : map;
            Scribe_References.Look(ref savedMap, "map");
            if (Scribe.mode == LoadSaveMode.ResolvingCrossRefs) map = savedMap;
        }
    }
}
