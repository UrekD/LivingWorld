using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>What an open matter is about (the tie-break after the sort tick, in this order); never saved.</summary>
    public enum MatterKind : byte { Siege, Commission, Aid, Road, WarRequest, Hire, Envoy, Feud, Tribute, Purchase, Hostage, Arrival, Abroad, Bounty, WarDead, Invite, BanditCamp }

    internal readonly record struct TradeMatterKey(int TownId, CommodityDef Commodity);

    /// <summary>One line of the Region page's open matters: resolved text, the sort tick and where a click goes; never saved.</summary>
    public sealed class Matter
    {
        public MatterKind kind;
        /// <summary>Tie-breakers after the sort tick and the kind (a war request: target, asker, list index; else id and zeros).</summary>
        public int sortId, sortId2, sortId3;
        /// <summary>Siege rows only.</summary>
        public SiegeState siege;
        /// <summary>The first line, and the second (null: none; for a siege the state in words and the caravan clause),
        /// resolved when the list was built.</summary>
        public string what, due;
        /// <summary>The sort tick (absolute game ticks); -1: none (sorts last).</summary>
        public int dueTick = -1;
        public bool urgent;
        internal TradeMatterKey? tradeKey;
        internal string groupHeader;
        internal List<Matter> groupedAfter;
        /// <summary>Where a click goes; invalid when the thing it names is gone.</summary>
        public GlobalTargetInfo target;
    }

    /// <summary>Everything the colony has on its plate, derived from the authoritative records each time it is asked:
    /// nothing is stored or written, no state made, no number drawn, no id taken, and nothing dismisses a matter.</summary>
    public static class OpenMatters
    {
        /// <summary>The matters at tick <paramref name="now"/>, soonest first (no sort tick last); empty for a game prepared
        /// for removal; a new list each call, capped by the page.</summary>
        public static List<Matter> Build(int now)
        {
            var list = new List<Matter>();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || comp.preparedForRemoval) return list;
            AddSieges(list, now);
            AddCamps(list, now);
            AddCommissions(list, comp, now);
            AddPurchases(list, comp, now);
            AddAid(list, comp, now);
            AddRoad(list, now);
            AddWarRequests(list, comp, now);
            AddHires(list, comp, now);
            AddEnvoys(list, now);
            AddAbroad(list, now);
            AddArrivals(list, now);
            if (Invitations.MatterAt(now) is Matter invitation) list.Add(invitation);
            AddFeuds(list, comp);
            AddTributes(list, comp, now);
            AddHostages(list, comp, now);
            foreach (Matter m in Bounties.Matters(now)) list.Add(m);
            foreach (Matter m in WarDead.Matters(now)) list.Add(m);
            list.Sort(Compare);
            return list;
        }

        /// <summary>Keep the first action of each mixed trade group in its sorted position, followed by all its other actions.</summary>
        internal static List<Matter> BuildRegionUnits(int now)
        {
            List<Matter> sorted = Build(now);
            var grouped = new HashSet<Matter>();
            foreach (var actions in sorted.Where(m => m.tradeKey.HasValue).GroupBy(m => m.tradeKey.Value))
            {
                if (!actions.Any(m => m.kind == MatterKind.Aid) || !actions.Any(m => m.kind == MatterKind.Commission)) continue;
                Matter first = actions.First();
                TradeMatterKey key = actions.Key;
                first.groupHeader = "LW_Notices2_TradeMatters".Translate(
                    TownLabel(key.TownId, null).Named("TOWN"), key.Commodity.label.Named("GOOD")).Resolve();
                first.groupedAfter = actions.Skip(1).ToList();
                grouped.UnionWith(first.groupedAfter);
            }
            sorted.RemoveAll(grouped.Contains);
            return sorted;
        }

        private static TradeMatterKey? TradeKey(Settlement town, CommodityDef good) =>
            town is { Spawned: true, Destroyed: false, ID: >= 0 } && good != null ? new TradeMatterKey(town.ID, good) : null;

        /// <summary>The thing a click would jump to still exists.</summary>
        internal static bool Alive(GlobalTargetInfo t) => t.WorldObject is WorldParty party ? WorldParty.VisibleOnLayer(party)
            : t.HasWorldObject ? !t.WorldObject.Destroyed : t.HasThing && !t.Thing.Destroyed;

        private static int Compare(Matter a, Matter b)
        {
            if (a.dueTick != b.dueTick)
            {
                if (a.dueTick < 0) return 1;
                if (b.dueTick < 0) return -1;
                return a.dueTick.CompareTo(b.dueTick);
            }
            if (a.kind != b.kind) return a.kind.CompareTo(b.kind);
            if (a.sortId != b.sortId) return a.sortId.CompareTo(b.sortId);
            if (a.sortId2 != b.sortId2) return a.sortId2.CompareTo(b.sortId2);
            return a.sortId3.CompareTo(b.sortId3);
        }

        private static Matter Add(List<Matter> list, int now, MatterKind kind, int sortId, string what, int tick, string due, GlobalTargetInfo target, bool urgent = false, int sortId2 = 0, int sortId3 = 0)
        {
            var m = new Matter
            {
                kind = kind, sortId = sortId, sortId2 = sortId2, sortId3 = sortId3, what = what, dueTick = tick, due = due, target = target,
                urgent = urgent || (tick >= 0 && tick - now < GenDate.TicksPerDay),
            };
            list.Add(m);
            return m;
        }

        private static string Left(int ticks) => Mathf.Max(0, ticks).ToStringTicksToPeriod(allowSeconds: false);

        /// <summary>A deadline's second line: the time left, or that it has passed (its daily check has not ended it yet).</summary>
        private static string LeftLine(int deadline, int now) => deadline < now ? "LW_Matter_Overdue".Translate().Resolve() : "LW_Matter_Left".Translate(Left(deadline - now)).Resolve();

        private static string TownLabel(int id, string snapshot) => LivingWorldComponent.WorldObjectById(id) is Settlement s ? s.Label : snapshot ?? "?";

        private static GlobalTargetInfo TownTarget(int id) => LivingWorldComponent.WorldObjectById(id) is { } o ? new GlobalTargetInfo(o) : GlobalTargetInfo.Invalid;

        // ---- Sieges ----------------------------------------------------------------------------------------------

        internal static bool ShowMarch(WorldParty band) => !band.Destroyed && band.kind == LWPartyDefOf.LW_WarBand
            && band.phase == PartyPhase.Outbound && band.PublicGoal && band.Destination is Settlement town
            && (HiredBands.ContractOf(band) != null || Sieges.Relevant(town, band));

        private static void AddSieges(List<Matter> list, int now)
        {
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty band = WorldParty.All[i];
                if (!ShowMarch(band) || HiredBands.ContractOf(band) != null) continue;
                var town = (Settlement)band.Destination;
                SiegeState state = Sieges.StateOf(band, now);
                if (state == SiegeState.None) continue;
                string key = state == SiegeState.Marching ? "LW_Matter_March" : "LW_Matter_Siege";
                string what = key.Translate(band.Faction.Name.Named("FACTION"), Mathf.RoundToInt(band.strength).Named("STRENGTH"), town.Label.Named("TOWN")).Resolve();
                bool hurry = state == SiegeState.Overdue || state == SiegeState.Fighting;
                int tick = hurry ? now : Sieges.StormTick(band, now);
                string due = Sieges.StatePhrase(band, now);
                bool late = false;
                if (state == SiegeState.Changed) tick = -1; // nothing storms: the camp is over or begins again, and its next row says when
                if (!hurry && state != SiegeState.Changed)
                {
                    string clause = CaravanLine(town, state, tick - now, out late);
                    if (clause != null) due += " · " + clause;
                }
                Matter m = Add(list, now, MatterKind.Siege, band.ID, what, tick, due, new GlobalTargetInfo(band), urgent: hurry || late);
                m.siege = state;
            }
        }

        /// <summary>A bandit camp near a colony or a followed town: when it was seen camping and about how many (no route,
        /// no tile); reads only.</summary>
        private static void AddCamps(List<Matter> list, int now)
        {
            if (!Camps.Enabled) return;
            foreach (WorldParty band in Camps.RelevantCamps())
            {
                string what = "LW_Matter_Camp".Translate(band.Faction.Name.Named("FACTION"), Camps.Place(band.Tile).Named("PLACE"), Camps.DateOf(band.campSeenTick).Named("DATE")).Resolve();
                string due = band.campEngagedTick >= 0 ? "LW_Matter_CampFight".Translate().Resolve() : "LW_Matter_CampStrength".Translate(Camps.Approx(band.strength).Named("STRENGTH")).Resolve();
                Add(list, now, MatterKind.BanditCamp, band.ID, what, -1, due, new GlobalTargetInfo(band), urgent: band.campEngagedTick >= 0);
            }
        }

        /// <summary>The caravan clause of a siege row: null with no home to send one from; a verdict while marching or
        /// camped, none while waiting.</summary>
        private static string CaravanLine(Settlement town, SiegeState state, int stormIn, out bool late)
        {
            late = false;
            CaravanEta.Estimate e = CaravanEta.FromHome(town.Tile);
            if (!e.Valid) return null;
            if (!e.reachable)
            {
                late = true;
                return "LW_Matter_CaravanNoWay".Translate().Resolve();
            }
            NamedArgument colony = e.home.Parent.Label.Named("COLONY"), caravan = Left(e.ticks).Named("CARAVAN");
            if (state == SiegeState.Waiting) return "LW_Matter_Caravan".Translate(colony, caravan).Resolve();
            bool inTime = CaravanEta.InTime(e.ticks, stormIn);
            late = !inTime;
            return (inTime ? "LW_Matter_CaravanInTime" : "LW_Matter_CaravanLate").Translate(colony, caravan).Resolve();
        }

        // ---- Orders, requests, contracts -------------------------------------------------------------------------

        private static void AddCommissions(List<Matter> list, LivingWorldComponent comp, int now)
        {
            foreach (Figure f in comp.figures)
            {
                if (f.commissionDef == null) continue;
                Settlement town = LivingWorldComponent.WorldObjectById(f.homeId) as Settlement;
                string home = town?.Label ?? f.homeName ?? "?";
                string goods = f.commissionCount == 1
                    ? "LW_Notices_MattersSingleItem".Translate(f.commissionDef.label).Resolve()
                    : GenLabel.ThingLabel(f.commissionDef, null, f.commissionCount);
                string what = "LW_Notices2_MattersCommission".Translate((f.name ?? "?").Named("NAME"), home.Named("HOME"),
                    goods.Named("GOODS"), f.commissionPrice.Named("PRICE")).Resolve();
                Map map = Commissions.CollectionMap(f, f.commissionDef, f.commissionCount);
                if (map?.Parent is { } source) what += "LW_Notices2_MattersOnHand".Translate(
                    Commissions.CountOn(map, f.commissionDef).Named("COUNT"), source.Label.Named("MAP")).Resolve();
                int lapse = f.commissionDue + Commissions.DueDays * GenDate.TicksPerDay;
                int tick;
                string due;
                if (now < f.commissionDue)
                {
                    tick = f.commissionDue;
                    due = "LW_Matter_Due".Translate(Left(tick - now)).Resolve();
                }
                else
                {
                    tick = lapse;
                    due = now > lapse ? "LW_Matter_Overdue".Translate().Resolve() : "LW_Matter_Lapses".Translate(Left(lapse - now)).Resolve();
                }
                string route = RouteFor(f, town) switch
                {
                    Collection.Town => "LW_Notices2_MattersHandoverTown".Translate("LW_Handover_Label".Translate()).Resolve(),
                    Collection.Disabled => "LW_Notices_MattersFiguresOff".Translate("LW_Settings_Figures".Translate()).Resolve(),
                    Collection.Letter => "LW_Notices_MattersHandoverLetter".Translate().Resolve(),
                    Collection.AwaitReturn => "LW_Notices2_MattersHandoverReturn".Translate().Resolve(),
                    _ => "LW_Notices_MattersHandoverUnavailable".Translate().Resolve(),
                };
                GlobalTargetInfo target = f.pawn != null && f.pawn.Spawned ? new GlobalTargetInfo(f.pawn) : TownTarget(f.homeId);
                Add(list, now, MatterKind.Commission, f.id, what + " · " + route, tick, due, target, urgent: now > lapse)
                    .tradeKey = TradeKey(town, Commodities.Of(f.commissionDef));
            }
        }

        internal enum Collection { Unavailable, Disabled, Town, Letter, AwaitReturn }

        internal static Collection RouteFor(Figure f, Settlement town)
        {
            if (!f.Alive || town?.Faction is not { } owner || owner.loadID != f.factionId
                || !WorldParty.Owned(town, owner) || owner.HostileTo(Faction.OfPlayer)) return Collection.Unavailable;
            if (!LivingWorldMod.Settings.figures) return Collection.Disabled;
            // The town takes nothing before the merchant has left with the offer.
            if (GoodsOffers.SameVisit(f)) return Collection.AwaitReturn;
            if (town.Visitable && Find.WorldObjects.SettlementBases.Contains(town)) return Collection.Town;
            foreach (Letter letter in Find.LetterStack.LettersListForReading)
                if (letter is ChoiceLetter_Commission { delivery: true } delivery && delivery.figureId == f.id
                    && Commissions.IsCurrent(delivery, f)) return Collection.Letter;
            return Collection.AwaitReturn;
        }

        private static void AddPurchases(List<Matter> list, LivingWorldComponent comp, int now)
        {
            if (!PurchaseOrders.Active) return;
            foreach (PurchaseOrder o in comp.purchaseOrders)
            {
                if (PurchaseOrders.Validate(o, now) != null) continue;
                string what = "LW_Matter_Purchase".Translate((o.merchantName ?? "?").Named("NAME"), TownLabel(o.townId, o.townName).Named("HOME"), o.count.Named("COUNT"), o.thing.label.Named("THING"),
                    o.price.Named("PRICE")).Resolve();
                string due = "LW_Matter_PurchaseLapses".Translate(Left(o.expiresTick - now)).Resolve();
                Pawn merchant = Figures.ById(o.figureId)?.pawn;
                GlobalTargetInfo target = merchant != null && merchant.Spawned ? new GlobalTargetInfo(merchant) : TownTarget(o.townId);
                Add(list, now, MatterKind.Purchase, o.id, what, o.expiresTick, due, target);
            }
        }

        private static void AddAid(List<Matter> list, LivingWorldComponent comp, int now)
        {
            foreach (AidRequest r in comp.aidRequests)
            {
                if (!AidRequests.IsCurrent(r, now)) continue;
                Settlement town = LivingWorldComponent.WorldObjectById(r.settlementId) as Settlement;
                string separator = "LW_Notices_NumberDecimalSeparator".Translate().Resolve();
                var numbers = new NumberFormatInfo { NumberDecimalSeparator = separator.NullOrEmpty() ? "." : separator };
                float remaining = Mathf.Max(0f, r.wanted - r.delivered);
                string amount = remaining > 0f && remaining < 0.01f
                    ? "LW_Notices_AidSmallValue".Translate(0.01f.ToString("F2", numbers)).Resolve()
                    : remaining.ToString("0.##", numbers);
                bool pricing = LivingWorldMod.Settings.marketPrices;
                string what = "LW_Notices2_MattersAidNeed".Translate((town?.Label ?? r.settlementName ?? "?").Named("TOWN"),
                    (r.commodity?.label ?? "?").Named("GOOD"), amount.Named("AMOUNT")).Resolve();
                if (!pricing) what += " · " + "LW_Notices2_MattersAidPricesOff".Translate("LW_Settings_Markets".Translate()).Resolve();
                if (r.renewed) what = "LW_Notices2_MattersRenewed".Translate(what.Named("ACTION")).Resolve();
                Add(list, now, MatterKind.Aid, r.id, what, r.deadlineTicks, LeftLine(r.deadlineTicks, now),
                    TownTarget(r.settlementId), urgent: r.deadlineTicks < now).tradeKey = TradeKey(town, r.commodity);
            }
        }

        private static void AddRoad(List<Matter> list, int now)
        {
            RoadContract c = RoadContracts.Active ? RoadContracts.OpenContract() : null;
            if (c == null) return;
            string what = "LW_Matter_Road".Translate(c.payerName.Named("PAYER"), c.amount.Named("SILVER"), TownLabel(c.payerTownId, c.payerTownName).Named("A"),
                TownLabel(c.otherTownId, c.otherTownName).Named("B")).Resolve();
            Add(list, now, MatterKind.Road, 0, what, c.deadlineTick, LeftLine(c.deadlineTick, now), TownTarget(c.payerTownId), urgent: c.deadlineTick < now);
        }

        private static void AddWarRequests(List<Matter> list, LivingWorldComponent comp, int now)
        {
            for (int i = 0; i < comp.warRequests.Count; i++)
            {
                WarRequest r = comp.warRequests[i];
                if (r.done) continue;
                string what = "LW_Matter_WarRequest".Translate((comp.FactionById(r.askerId)?.Name ?? "?").Named("ASKER"), TownLabel(r.targetId, r.targetName).Named("TARGET"),
                    r.reward.Named("REWARD")).Resolve();
                Add(list, now, MatterKind.WarRequest, r.targetId, what, r.deadlineTicks, LeftLine(r.deadlineTicks, now), TownTarget(r.targetId), urgent: r.deadlineTicks < now, sortId2: r.askerId, sortId3: i);
            }
        }

        private static void AddHires(List<Matter> list, LivingWorldComponent comp, int now)
        {
            foreach (HireContract c in comp.hires)
            {
                if (c.phase != HirePhase.Marching) continue;
                WorldParty band = null;
                for (int i = 0; i < WorldParty.All.Count && band == null; i++)
                    if (WorldParty.All[i].ID == c.bandId && !WorldParty.All[i].Destroyed) band = WorldParty.All[i];
                if (band == null || !ShowMarch(band) || HiredBands.ContractOf(band) != c) continue;
                string what = "LW_Matter_Hire".Translate((comp.FactionById(c.hirerId)?.Name ?? c.hirerName ?? "?").Named("HIRER"), Mathf.RoundToInt(c.sentStrength).Named("STRENGTH"),
                    TownLabel(c.sourceId, c.sourceName).Named("SOURCE"), TownLabel(c.targetId, c.targetName).Named("TARGET")).Resolve();
                int tick = now + band.TicksToArrive();
                string due = "LW_Matter_Arrives".Translate(Left(tick - now)).Resolve();
                GlobalTargetInfo target = new GlobalTargetInfo(band);
                Add(list, now, MatterKind.Hire, c.id, what, tick, due, target);
            }
        }

        private static void AddEnvoys(List<Matter> list, int now)
        {
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty p = WorldParty.All[i];
                if (p.Destroyed || p.kind != LWPartyDefOf.LW_Envoy || p.Faction != Faction.OfPlayer || Abroad.Is(p)) continue;
                Add(list, now, MatterKind.Envoy, p.ID, PlayerDiplomacy.EnvoyStatus(p, openMatters: true), p.AwaitingPayment ? -1 : now + p.TicksToArrive(), null, new GlobalTargetInfo(p));
            }
        }

        /// <summary>Colonists abroad (Story/Abroad.cs): on the way, staying at the town, defending it, walking home.</summary>
        private static void AddAbroad(List<Matter> list, int now)
        {
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty p = WorldParty.All[i];
                if (p.Destroyed || p.kind != LWPartyDefOf.LW_Envoy || p.Faction != Faction.OfPlayer || !Abroad.Is(p)) continue;
                string what = Abroad.MatterText(p, now, out string due, out int dueTick);
                Add(list, now, MatterKind.Abroad, p.ID, what, dueTick, due, new GlobalTargetInfo(p));
            }
        }

        // ---- Arrivals waiting outside the colony ----------------------------------------------------------------------

        /// <summary>A merchant or visitor party held at the colony's door by enemies of theirs on the map
        /// (Incidents/ArrivalHolds.cs), until its wait runs out.</summary>
        private static void AddArrivals(List<Matter> list, int now)
        {
            if (!ArrivalHolds.Active) return;
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty p = WorldParty.All[i];
                if (!ArrivalHolds.IsWaiting(p) || Invitations.OwnsHeldMatter(p)) continue;
                string colony = (p.deferredParms?.target as Map)?.Parent?.Label ?? "?";
                string what = "LW_Matter_Arrival".Translate(p.Label.Named("GROUP"), colony.Named("COLONY"), ArrivalHolds.BlockerText(p).Named("BLOCKER")).Resolve().CapitalizeFirst();
                string due = "LW_Matter_ArrivalLeft".Translate(Left(p.holdUntilTick - now)).Resolve();
                Add(list, now, MatterKind.Arrival, p.ID, what, p.holdUntilTick, due, new GlobalTargetInfo(p));
            }
        }

        private static void AddFeuds(List<Matter> list, LivingWorldComponent comp)
        {
            foreach (Figure f in comp.figures)
            {
                if (!f.FeudOpen || !f.Alive) continue;
                string what = "LW_Matter_Feud".Translate(f.name.Named("NAME"), TownLabel(f.homeId, f.homeName).Named("HOME"), f.nemesisName.Named("NEMESIS"), (f.avenges ?? "?").Named("AVENGES")).Resolve();
                Add(list, 0, MatterKind.Feud, f.id, what, -1, null, TownTarget(f.homeId)); // a return is a chance, not a schedule
            }
        }

        private static void AddTributes(List<Matter> list, LivingWorldComponent comp, int now)
        {
            foreach (TributaryRecord r in comp.tributaries)
            {
                if (LivingWorldComponent.WorldObjectById(r.settlementId) is not Settlement town || Tributaries.HeldFor(town) != r || !Tributaries.Demanded(r, town)) continue;
                WorldParty convoy = null;
                for (int i = 0; i < WorldParty.All.Count && convoy == null; i++)
                {
                    WorldParty p = WorldParty.All[i];
                    if (!p.Destroyed && p.kind == LWPartyDefOf.LW_Tribute && p.recordId == r.id) convoy = p;
                }
                if (convoy != null)
                {
                    int tick = now + convoy.TicksToArrive();
                    Add(list, now, MatterKind.Tribute, r.id, "LW_Matter_TributeRoad".Translate(town.Label.Named("TOWN")).Resolve(), tick, "LW_Matter_Arrives".Translate(Left(tick - now)).Resolve(), new GlobalTargetInfo(convoy));
                }
                else
                {
                    int days = Tributaries.DaysToPayment(r), tick = now + days * GenDate.TicksPerDay;
                    string due = "LW_Matter_PaysIn".Translate(CountLabel.Days(days)).Resolve(), clause = Tributaries.GoodsClause(r);
                    if (clause != null) due += " · " + clause;
                    Add(list, now, MatterKind.Tribute, r.id, "LW_Matter_Tribute".Translate(town.Label.Named("TOWN")).Resolve(), tick, due, new GlobalTargetInfo(town));
                }
            }
        }

        // ---- Hostages ----------------------------------------------------------------------------------------------

        /// <summary>The hostage that counts for each faction: their town's war bands go elsewhere (when another town can
        /// send them), and when their people may come for them.</summary>
        private static void AddHostages(List<Matter> list, LivingWorldComponent comp, int now)
        {
            foreach (PrisonerRecord r in Hostages.Counting())
            {
                Faction f = comp.FactionById(r.factionId);
                string home = TownLabel(r.homeId, r.homeName);
                string what = (Hostages.ShieldWorks(f) ? "LW_Matter_Hostage" : "LW_Matter_HostageHeld").Translate(r.name.Named("NAME"), home.Named("HOME")).Resolve();
                int tick = -1;
                string due = null;
                bool urgent = false;
                if (Hostages.RescuePending(r))
                {
                    tick = now;
                    urgent = true;
                    due = "LW_Matter_HostageRescueAny".Translate(r.name.Named("NAME"), home.Named("HOME")).Resolve();
                }
                else if (Hostages.NextRescueTick(r) is int next and >= 0)
                {
                    tick = next;
                    due = next > now
                        ? "LW_Matter_HostageRescueIn".Translate(Left(next - now), r.name.Named("NAME"), home.Named("HOME")).Resolve()
                        : "LW_Matter_HostageRescueAny".Translate(r.name.Named("NAME"), home.Named("HOME")).Resolve();
                }
                GlobalTargetInfo target = r.pawn.Spawned ? new GlobalTargetInfo(r.pawn) : TownTarget(r.homeId);
                Add(list, now, MatterKind.Hostage, r.pawn.thingIDNumber, what, tick, due, target, urgent);
            }
        }
    }
}
